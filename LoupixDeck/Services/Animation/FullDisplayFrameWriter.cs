using System.Diagnostics;
using System.Runtime.InteropServices;
using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Registry;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Utils;
using SkiaSharp;

namespace LoupixDeck.Services.Animation;

/// <summary>
/// Shared full-display frame push path. Takes one raw BGRA panel (the continuous virtual panel
/// the wallpaper system assumes, sized by the device's geometry) and fans it out across every display of a device: unified
/// devices (Live S / Razer) take the whole frame on their single "center" buffer; the CT's
/// independent left/centre/right buffers each take their column. The CT knob screen is intentionally
/// not driven (its framebuffer needs big-endian conversion the device layer doesn't implement yet).
///
/// Factored out of <see cref="ScreensaverAnimationSource"/> so both the built-in screensaver and
/// plugin-provided full-display renderers share one battle-tested transfer path: a single atomic
/// full-screen blit + DRAW per frame (the no-tearing path), the Skia gate composite, and an idle
/// gate so <see cref="Dispose"/> never cuts a serial framebuffer write mid-stream (which would
/// desync the device protocol until a power-cycle).
///
/// A caller may also composite on top of the frame before it is sliced (the <c>overlay</c>
/// argument of <see cref="PushAsync"/>) — that is how content can sit above a full-display
/// animation without a second, tearing write.
///
/// A remote deck with layers can take the frames on a layer of its own instead of its key grid. They then
/// have the shape of its display, and one that it cannot take yet is dropped.
/// </summary>
public sealed class FullDisplayFrameWriter : IDisposable
{
    private readonly LoupedeckDevice.Device.LoupedeckDevice _device;

    // The continuous virtual panel the wallpaper system assumes, taken from the device:
    // its full width spanning the centre grid plus any side-strip columns.
    private readonly DeviceGeometry _geometry;
    private readonly List<DisplayTarget> _targets = [];

    private readonly bool _debug;
    private readonly string _logPrefix;

    // Set when the frames go to a layer of a remote deck.
    private readonly RemoteDeckLink _link;
    private readonly FrameLayer _layer;

    // Signaled while no frame is being pushed to the device. Dispose() waits on this so a
    // caller that closes the serial port right after (controller shutdown on app quit)
    // can't cut a full-screen framebuffer write mid-stream — that desyncs the device's
    // protocol and makes the next launch's handshake time out until a power-cycle.
    private readonly ManualResetEventSlim _idle = new(true);

    // The panel frame and one slice per segmented display, reused for every frame instead of being
    // allocated at up to 30 fps. The scheduler never renders a source's next frame before the
    // previous one is done, and a writer belongs to one source, so one set is enough. Guarded by
    // SkiaRenderGate.Sync, like the disposal flags below: a Dispose that gives up waiting on a
    // stuck push leaves releasing them to that push.
    private SKBitmap _frame;
    private SKBitmap[] _slices;
    private bool _pushing;
    private bool _disposed;

    public FullDisplayFrameWriter(
        LoupedeckDevice.Device.LoupedeckDevice device,
        bool debug = false,
        string logPrefix = "[FullDisplay]",
        FrameLayer? layer = null)
    {
        _device = device;
        _geometry = device.Geometry;
        _debug = debug;
        _logPrefix = logPrefix;
        (FrameWidth, FrameHeight) = (_geometry.PanelWidth, _geometry.PanelHeight);

        if (layer is { } target && device is RemoteDeckDevice { Link: { Layered: true } link })
        {
            _link = link;
            _layer = target;
            (FrameWidth, FrameHeight) = link.Display.FrameSize(link.IsLandscape);
            return;
        }

        BuildTargets();
    }

    /// <summary>Width of the frames <see cref="PushAsync"/> takes.</summary>
    public int FrameWidth { get; }

    /// <summary>Height of the frames <see cref="PushAsync"/> takes.</summary>
    public int FrameHeight { get; }

    /// <summary>Size of one BGRA frame.</summary>
    public int FrameBytes => FrameWidth * FrameHeight * 4;

    /// <summary>Whether the frames go to a layer of a remote deck, where they cover its whole display.</summary>
    public bool IsLayer => _link != null;

    /// <summary>How many displays this writer will push to. Zero means the device has no drawable
    /// display and the caller should abort cleanly.</summary>
    public int TargetCount => IsLayer ? 1 : _targets.Count;

    /// <summary>
    /// Composites the per-display slices under the shared Skia gate, then pushes each to its
    /// display outside the gate (the device's pixel conversion takes the gate itself, and it can't
    /// be held across the awaited device I/O). <paramref name="bgra"/> is exactly one panel frame
    /// (the geometry's FrameBytes are read; the buffer may be larger when pooled).
    ///
    /// <paramref name="overlay"/> optionally draws on the assembled panel frame BEFORE it is
    /// sliced, which is what lets a caller put content on top of the frame — the animated
    /// wallpaper draws its dim, its side-slot images and the touch keys there — while keeping a
    /// single atomic blit + DRAW per display. It runs on the calling thread inside the shared Skia
    /// gate, so it must only draw: no blocking, no other locks, and no device I/O. It is also on
    /// the per-frame budget, which at 30 fps is what remains of ~33 ms after the ~27 ms the serial
    /// panel write costs — so blit prepared bitmaps here, never render layers or lay out text.
    ///
    /// <paramref name="shouldPush"/>, when given, is asked under the gate right before composing:
    /// returning false drops the frame. A caller whose permission to own the panel can be revoked
    /// while it waits for a frame uses it to keep that frame from landing over the new owner.
    /// Returns whether the frame was composed and sent.
    /// </summary>
    public async Task<bool> PushAsync(byte[] bgra, CancellationToken token, Action<SKCanvas> overlay = null,
        Func<bool> shouldPush = null)
    {
        if (IsLayer && !_link.TakesFrame(_layer)) return false;

        var draws = new List<(string Id, SKBitmap Bitmap)>(_targets.Count);

        lock (SkiaRenderGate.Sync)
        {
            if (_disposed) return false;
            if (shouldPush != null && !shouldPush()) return false;

            _frame ??= new SKBitmap(new SKImageInfo(FrameWidth, FrameHeight, SKColorType.Bgra8888, SKAlphaType.Opaque));
            _slices ??= new SKBitmap[_targets.Count];
            SKBitmap frame = _frame;

            // Copy exactly one frame: the buffer may be pooled (ArrayPool) so it can be larger
            // than one frame — never use bgra.Length here.
            Marshal.Copy(bgra, 0, frame.GetPixels(), FrameBytes);

            if (overlay != null)
            {
                // Draw on the whole panel before slicing, so a unified device and the CT's three
                // separate buffers see exactly the same composed image. Disposing the canvas
                // commits the pixels before anything below samples them.
                //
                // Contained on purpose: an exception escaping here would unwind past the disposal
                // in the finally below, leaking this frame's native pixels every time it threw.
                // A failed overlay costs its content for one frame, nothing else.
                try
                {
                    using var overlayCanvas = new SKCanvas(frame);
                    overlay(overlayCanvas);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"{_logPrefix} overlay threw: {ex.Message}");
                }
            }

            for (int i = 0; i < _targets.Count; i++)
            {
                DisplayTarget target = _targets[i];
                if (target.IsFullFrame)
                {
                    // The whole panel frame goes straight to the unified buffer.
                    draws.Add((target.DisplayId, frame));
                    continue;
                }

                // The slice is drawn over edge to edge, so nothing of the previous frame survives.
                SKBitmap slice = _slices[i] ??= new SKBitmap(new SKImageInfo(target.DestWidth, target.DestHeight,
                    SKColorType.Bgra8888, SKAlphaType.Opaque));
                using (var canvas = new SKCanvas(slice))
                {
                    canvas.DrawBitmap(frame, target.SrcRect,
                        new SKRect(0, 0, target.DestWidth, target.DestHeight),
                        SKSamplingOptions.Default, paint: null);
                }
                draws.Add((target.DisplayId, slice));
            }

            // Set last: a push that threw while composing never reached the device and holds
            // nothing, so Dispose may free the buffers.
            _pushing = true;
        }

        _idle.Reset();
        try
        {
            if (IsLayer)
            {
                // Away from the scheduler, and without the gate: nothing else touches this frame.
                byte[] encoded = await Task.Run(() => RemoteWallpaperRenderer.EncodeFrame(_frame), CancellationToken.None)
                    .ConfigureAwait(false);
                if (encoded == null) return false;
                _link.SetFrame(_layer, encoded);
                return true;
            }

            foreach (var draw in draws)
            {
                if (token.IsCancellationRequested) return false;
                // refresh:true — one atomic full-display FRAMEBUFF + DRAW per frame. A
                // framebuffer write WITHOUT a DRAW does not reliably present on the device
                // (the last DRAW'd page content stays visible), so the frame must be drawn.
                // A single full-screen blit + DRAW is the no-tearing path (same as
                // DrawTouchSlotsAtomic); only per-slot writes cause tearing.
                if (_debug)
                {
                    var ts = Stopwatch.GetTimestamp();
                    await _device.DrawScreen(draw.Id, draw.Bitmap, refresh: true).ConfigureAwait(false);
                    var ms = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
                    // Flag slow draws (a multi-second value means the FRAMEBUFF/DRAW ACK is
                    // timing out, not just slow serial throughput).
                    if (ms > 500)
                        Console.WriteLine($"{_logPrefix}[perf] slow DrawScreen('{draw.Id}'): {ms:F0} ms");
                }
                else
                {
                    await _device.DrawScreen(draw.Id, draw.Bitmap, refresh: true).ConfigureAwait(false);
                }
            }

            return true;
        }
        finally
        {
            lock (SkiaRenderGate.Sync)
            {
                _pushing = false;
                if (_disposed) ReleaseBuffers();
            }
            _idle.Set();
        }
    }

    /// <summary>
    /// Builds the slice targets from the device's displays. A unified device exposes a single
    /// 480-wide "center" buffer (the Razer's side strips are columns of it); the CT exposes
    /// independent narrower buffers that each map to a column of the panel.
    /// </summary>
    private void BuildTargets()
    {
        var (centerW, centerH) = _device.GetDisplaySize("center");
        if (centerW <= 0 || centerH <= 0) return;

        if (centerW >= _geometry.PanelWidth)
        {
            // Unified panel: push the full frame as-is (covers grid + any side columns).
            _targets.Add(DisplayTarget.Full("center", centerW, centerH));
            return;
        }

        // Segmented displays (CT): slice the continuous panel into its columns.
        int stripWidth = _geometry.StripWidth;
        AddSlice("left", 0, stripWidth);
        AddSlice("center", stripWidth, centerW);
        AddSlice("right", _geometry.PanelWidth - stripWidth, stripWidth);
        // "knob" (240×240) is deliberately omitted — see class summary.
    }

    private void AddSlice(string displayId, int srcX, int srcWidth)
    {
        var (w, h) = _device.GetDisplaySize(displayId);
        if (w <= 0 || h <= 0) return;
        _targets.Add(DisplayTarget.Slice(displayId, srcX, srcWidth, w, h, _geometry.PanelHeight));
    }

    /// <summary>Waits for any in-flight frame push to finish so the caller can safely close the
    /// serial port without cutting a write mid-stream, then releases the idle gate.</summary>
    public void Dispose()
    {
        try { _idle.Wait(1000); } catch { /* ignore */ }

        lock (SkiaRenderGate.Sync)
        {
            _disposed = true;
            if (!_pushing) ReleaseBuffers();
        }

        try { _idle.Dispose(); } catch { /* ignore */ }
    }

    /// <summary>Frees the reused frame buffers. Call under <see cref="SkiaRenderGate"/>.Sync.</summary>
    private void ReleaseBuffers()
    {
        _frame?.Dispose();
        _frame = null;

        if (_slices == null) return;
        foreach (SKBitmap slice in _slices)
            slice?.Dispose();
        _slices = null;
    }

    /// <summary>One display's slice of the panel: which buffer, the source rectangle in the
    /// panel frame, and the destination size (the display's own pixels).</summary>
    private sealed class DisplayTarget
    {
        public string DisplayId { get; private init; }
        public bool IsFullFrame { get; private init; }
        public SKRect SrcRect { get; private init; }
        public int DestWidth { get; private init; }
        public int DestHeight { get; private init; }

        public static DisplayTarget Full(string id, int width, int height) => new()
        {
            DisplayId = id,
            IsFullFrame = true,
            SrcRect = new SKRect(0, 0, width, height),
            DestWidth = width,
            DestHeight = height
        };

        public static DisplayTarget Slice(string id, int srcX, int srcWidth, int destWidth, int destHeight,
            int panelHeight) => new()
        {
            DisplayId = id,
            IsFullFrame = false,
            SrcRect = new SKRect(srcX, 0, srcX + srcWidth, panelHeight),
            DestWidth = destWidth,
            DestHeight = destHeight
        };
    }
}
