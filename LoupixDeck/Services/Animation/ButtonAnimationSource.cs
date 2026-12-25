using System.Collections.Concurrent;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Commands;
using LoupixDeck.Utils;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace LoupixDeck.Services.Animation;

/// <summary>
/// The single per-device <see cref="IAnimationSource"/> that drives every animated button on the
/// active page (issue #121). It unifies two kinds of animated content:
///
/// <list type="bullet">
///   <item><b>Animated image layers</b> — an <see cref="ImageLayer"/> with an
///         <see cref="ImageLayer.AnimatedAssetPath"/>, played back from a pre-decoded
///         <see cref="DecodedAnimation"/> (no runtime ffmpeg).</item>
///   <item><b>Animated plugin commands</b> — an <c>IAnimatedDisplayCommand</c> surfaced as a
///         <see cref="RegisteredCommand"/> with <see cref="RegisteredCommand.IsAnimatedImageCommand"/>,
///         drawn onto a <see cref="PluginLayer"/>.</item>
/// </list>
///
/// The entry list is supplied by <see cref="ButtonAnimationManager"/> (which scans the page); the
/// source never scans pages itself. Each tick it advances the current frame of every entry from the
/// shared scheduler clock, dirty-checks so a button is only re-rendered+pushed when its frame
/// actually changed, and pushes each changed button directly via
/// <see cref="LoupedeckDevice.Device.LoupedeckDevice.DrawTouchButton"/> — a single-button partial
/// update, never a full-display redraw. The scheduler's per-source in-flight guard means a slow tick
/// just lowers the rate instead of piling up.
///
/// While a video wallpaper is playing, that partial push would tear against the full-panel writes
/// driving the clip, so the changed key is handed to
/// <see cref="IWallpaperAnimationManager.TryRedirectButtonRedraw"/> instead and appears in the next
/// video frame's overlay. Animated buttons and an animated wallpaper therefore run together; the
/// keys just take the panel's frame rate.
/// </summary>
public sealed class ButtonAnimationSource : IAnimationSource, IDisposable
{
    // Image animations are capped well below the global limit: one key is small and re-rendering
    // takes the global Skia gate (a known cross-device bottleneck), so a higher rate buys nothing
    // visible while costing contention. Plugins request their own rate (still globally clamped).
    private const int ImageFps = 15;

    private readonly IDeviceService _deviceService;
    private readonly LoupedeckConfig _config;
    private readonly IDeviceRouter _router;
    private readonly IServiceProvider _deviceProvider;
    private readonly IWallpaperAnimationManager _wallpaper;

    // Signaled while no frame is being pushed. Dispose()/teardown waits on it so the serial port
    // is never closed mid framebuffer write (mirrors the screensaver source).
    private readonly System.Threading.ManualResetEventSlim _idle = new(true);

    private volatile Entry[] _entries = Array.Empty<Entry>();

    // A frame a plugin drew nothing new into is kept for the next tick instead of being freed, so a
    // plugin that only changes now and then does not cost an allocation every tick. A pushed frame
    // belongs to its layer. Only touched by the frame render, which never overlaps itself.
    private SKBitmap _spareFrame;
    private volatile bool _enabled;

    // The pre-rendered static parts of each key with exactly one animated layer, so a frame only
    // draws that layer anew. Replaced as a whole by SetEntries; read by the frame render.
    private volatile Dictionary<TouchButton, AnimatedKeyCache> _keyCaches = [];

    // Rescans run on the thread pool and may overlap; this keeps two rebuilds from both
    // subscribing a key or disposing a cache the other just kept.
    private readonly Lock _keyCacheGate = new();

    // The running playback of each ImageLayer.PlayOnTouch layer. Keyed by layer, not kept in the
    // entry, so a rescan in the middle of a playback does not cut it short.
    private readonly ConcurrentDictionary<ImageLayer, TouchPlayback> _touchPlaybacks = new();

    public ButtonAnimationSource(
        IDeviceService deviceService,
        LoupedeckConfig config,
        IDeviceRouter router,
        IServiceProvider deviceProvider,
        IWallpaperAnimationManager wallpaper)
    {
        _deviceService = deviceService;
        _config = config;
        _router = router;
        _deviceProvider = deviceProvider;
        _wallpaper = wallpaper;
    }

    public int TargetFps
    {
        get
        {
            var entries = _entries;
            var fps = 0;
            foreach (var e in entries)
            {
                if (!NeedsFrames(e)) continue;
                if (e.DesiredFps > fps) fps = e.DesiredFps;
            }

            return fps; // 0 ⇒ let the scheduler use its global limit
        }
    }

    public bool IsActive
    {
        get
        {
            if (!_enabled) return false;
            foreach (var e in _entries)
                if (NeedsFrames(e)) return true;
            return false;
        }
    }

    /// <summary>
    /// Whether the entry still has frames to show. A play-on-touch layer without a running playback
    /// only has to get back to its first frame, so it costs no ticks while it waits for a touch.
    /// </summary>
    private bool NeedsFrames(Entry entry)
    {
        if (entry.Finished) return false;

        return entry is not ImageEntry { Layer.PlayOnTouch: true } image
               || image.LastPushedFrame != 0
               || _touchPlaybacks.ContainsKey(image.Layer);
    }

    /// <summary>Plays a <see cref="ImageLayer.PlayOnTouch"/> layer from its first frame; a playback
    /// that is still running starts over.</summary>
    public void PlayTouched(ImageLayer layer) => _touchPlaybacks[layer] = new TouchPlayback();

    /// <summary>Ends every playback started by a touch, e.g. because the page left the screen.</summary>
    public void StopTouchPlaybacks() => _touchPlaybacks.Clear();

    /// <summary>Replaces the set of animated buttons (called by the manager on page change/rescan).</summary>
    public void SetEntries(IReadOnlyList<Entry> entries)
    {
        lock (_keyCacheGate)
        {
            _entries = entries is { Count: > 0 } ? entries.ToArray() : Array.Empty<Entry>();
            RebuildKeyCaches();
        }
    }

    /// <summary>
    /// Gives each key with exactly one animated layer a cache of its static parts, kept across
    /// rescans for a key that keeps its layer, and drops the rest. A key with two animated layers
    /// is rendered in full: either one would be frozen in the other's cached parts.
    /// </summary>
    private void RebuildKeyCaches()
    {
        var old = _keyCaches;
        var next = new Dictionary<TouchButton, AnimatedKeyCache>();

        foreach (var group in _entries.Where(e => e.Button != null).GroupBy(e => e.Button))
        {
            var only = group.Count() == 1 ? group.First().AnimatedLayer : null;
            if (only == null) continue;

            // The frame render may still be reading the old dictionary, so it is left as it is.
            if (!old.TryGetValue(group.Key, out var cache))
            {
                cache = new AnimatedKeyCache();
                group.Key.ItemChanged += OnAnimatedKeyChanged;
            }

            next[group.Key] = cache;
        }

        _keyCaches = next;

        foreach (var (button, cache) in old)
        {
            if (next.ContainsKey(button)) continue;
            button.ItemChanged -= OnAnimatedKeyChanged;
            cache.Dispose();
        }
    }

    /// <summary>The key was edited or redrawn for another reason: its static parts are stale.</summary>
    private void OnAnimatedKeyChanged(object sender, EventArgs e)
    {
        if (sender is TouchButton button && _keyCaches.TryGetValue(button, out var cache))
            cache.Invalidate();
    }

    /// <summary>Pauses (false) or resumes (true) the whole source without unregistering it.</summary>
    public void SetEnabled(bool enabled) => _enabled = enabled;

    public async Task RenderFrameAsync(AnimationRenderContext context)
    {
        if (!_enabled) return;

        var entries = _entries;
        if (entries.Length == 0) return;

        var device = _deviceService.Device;
        if (device is not { IsConnected: true }) return;

        // A device switched off shows nothing; switching it back on repaints the page with the
        // layers' current frames, and the animation carries on from there.
        // A page slide paints the whole grid frame by frame; a key pushed between its frames
        // flickers. The slide repaints the page when it lands, and the animation carries on.
        var controller = _deviceProvider.GetService<Controllers.IDeviceController>();
        if (controller is { IsDeviceOff: true } or { TouchSlideInFlight: true }) return;

        var columns = device.Columns;
        // A set: a key with two animated entries (two animated image layers, or an image plus an
        // animated plugin command) changes once per tick, not once per entry.
        HashSet<TouchButton> dirty = null;

        // Plugin render callbacks may call back into the host — make this device the ambient target
        // (issue #116 phase 2), exactly as the dynamic-text manager does.
        using (_router.Enter(_deviceProvider))
        {
            foreach (var entry in entries)
            {
                if (!NeedsFrames(entry)) continue;

                // First time this entry renders: anchor its timeline to "now" so it starts at frame 0
                // even though the shared scheduler clock has been running since the source registered.
                if (entry.LastPushedFrame == long.MinValue && entry.StartElapsed == TimeSpan.Zero)
                    entry.StartElapsed = context.Elapsed;

                var entryElapsed = context.Elapsed - entry.StartElapsed;
                if (entryElapsed < TimeSpan.Zero) entryElapsed = TimeSpan.Zero;

                try
                {
                    var changed = entry switch
                    {
                        ImageEntry img => UpdateImageEntry(img, entryElapsed, context.Elapsed),
                        PluginEntry plugin => UpdatePluginEntry(plugin, entryElapsed, context),
                        _ => false
                    };

                    if (changed && entry.Button != null)
                        (dirty ??= []).Add(entry.Button);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"ButtonAnimationSource: entry render threw: {ex.Message}");
                }
            }
        }

        if (dirty == null) return;

        _idle.Reset();
        try
        {
            // The keys are written without showing each one, then shown with a single DRAW: a
            // DRAW repaints the whole panel, so one per key costs N panel refreshes per tick.
            var written = false;
            foreach (var button in dirty)
            {
                if (context.CancellationToken.IsCancellationRequested) return;

                // A video wallpaper owns the whole panel, so the key goes into its overlay
                // instead: a partial write racing a full-panel push tears. With no clip
                // playing this is false and the partial push below runs exactly as before.
                if (_wallpaper.TryRedirectButtonRedraw(button.Index)) continue;

                // The page-name tile is up on this key; it repaints the key when it goes.
                if (_deviceService.IsShowingTemporaryText(button.Index)) continue;

                // A key with its static parts cached only draws its animated layer anew.
                var renderFull = true;
                if (_keyCaches.TryGetValue(button, out var cache) &&
                    entries.FirstOrDefault(e => ReferenceEquals(e.Button, button))?.AnimatedLayer is { } layer)
                {
                    BitmapHelper.RenderTouchButtonAroundLayer(button, _config, device.KeySize, device.KeySize,
                        device.GetWallpaperKeyRect(button.Index), layer, cache);
                    renderFull = false;
                }

                await device.DrawTouchButton(button, _config, refresh: renderFull, show: false).ConfigureAwait(false);
                written = true;
            }

            if (written) await device.ShowCenter().ConfigureAwait(false);
        }
        finally
        {
            _idle.Set();
        }
    }

    /// <summary>Advances an image entry; returns true when the displayed frame changed.</summary>
    private bool UpdateImageEntry(ImageEntry entry, TimeSpan elapsed, TimeSpan now)
    {
        var anim = entry.Anim;
        if (anim == null || anim.Frames.Length == 0) return false;

        bool onTouch = entry.Layer.PlayOnTouch;
        var index = onTouch ? TouchFrameIndex(entry, now) : anim.FrameIndexAt(elapsed);
        if (index == entry.LastPushedFrame) return false;

        entry.Layer.SetAnimationFrame(anim.Frames[index]);
        entry.LastPushedFrame = index;

        // One-shot (non-looping) image: stop once the last frame is shown.
        if (!onTouch && !anim.Loops && index >= anim.Frames.Length - 1)
            entry.Finished = true;

        return true;
    }

    /// <summary>The frame a play-on-touch layer shows at <paramref name="now"/> (scheduler clock):
    /// the first one while it waits for a touch and again once all loops were played.</summary>
    private int TouchFrameIndex(ImageEntry entry, TimeSpan now)
    {
        if (!_touchPlaybacks.TryGetValue(entry.Layer, out TouchPlayback playback)) return 0;

        TimeSpan start = playback.Start ??= now;
        TimeSpan played = now - start;
        double totalMs = (double)entry.Anim.TotalDurationMs * Math.Max(1, entry.Layer.TouchLoopCount);
        if (played.TotalMilliseconds < totalMs) return entry.Anim.FrameIndexAt(played);

        // Only this playback: a touch that arrived meanwhile has already put a new one in its place.
        _touchPlaybacks.TryRemove(new KeyValuePair<ImageLayer, TouchPlayback>(entry.Layer, playback));
        return 0;
    }

    /// <summary>Renders one plugin frame; returns true when a new frame was pushed.</summary>
    private bool UpdatePluginEntry(PluginEntry entry, TimeSpan elapsed, AnimationRenderContext context)
    {
        var render = entry.Command?.RenderAnimatedFrame;
        if (render == null) return false;

        // Read at render time — the active state may have changed since the entry was built.
        string stateName = entry.Command.DeclaresStates ? entry.Button?.ActiveState?.Name : null;

        var frameCtx = new AnimationFrameContext
        {
            FrameNumber = entry.FrameCounter,
            Elapsed = elapsed,
            Delta = context.Delta,
            EffectiveFps = context.EffectiveFps
        };

        int keySize = _config.EffectiveKeyCalibration.KeySize;
        SKBitmap bitmap = TakeSpareFrame(keySize);
        AnimationFrameInfo info;
        try
        {
            // Serialize with all other Skia work (font/glyph caches + the gated layer swap).
            lock (SkiaRenderGate.Sync)
            {
                using var canvas = new SKCanvas(bitmap);
                var rc = new SkiaRenderCanvas(canvas, keySize, keySize);
                info = render(entry.Parameters, entry.SequenceCommands, stateName, entry.Button?.RuntimeKey, rc, frameCtx);
                if (info.Drawn) canvas.Flush();
            }
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }

        entry.FrameCounter++;

        if (!info.Drawn)
        {
            // Plugin had nothing new this tick.
            KeepSpareFrame(bitmap);
            if (info.IsFinal) entry.Finished = true;
            return false;
        }

        // Dirty-check on the plugin's own frame number: identical frame ⇒ no device push.
        if (info.FrameNumber == entry.LastPushedFrame)
        {
            KeepSpareFrame(bitmap);
            if (info.IsFinal) entry.Finished = true;
            return false;
        }

        entry.Layer?.SetAnimationBitmap(bitmap);
        entry.LastPushedFrame = info.FrameNumber;
        if (info.IsFinal) entry.Finished = true;
        return true;
    }

    /// <summary>A cleared key-sized frame: the spare when it fits, a new one otherwise.</summary>
    private SKBitmap TakeSpareFrame(int keySize)
    {
        SKBitmap spare = _spareFrame;
        _spareFrame = null;
        if (spare != null && spare.Width == keySize && spare.Height == keySize)
        {
            // A new frame starts out empty; so does a reused one.
            spare.Erase(SKColors.Transparent);
            return spare;
        }

        spare?.Dispose();
        return new SKBitmap(keySize, keySize);
    }

    private void KeepSpareFrame(SKBitmap bitmap)
    {
        _spareFrame?.Dispose();
        _spareFrame = bitmap;
    }

    public void Dispose()
    {
        _enabled = false;
        try { _idle.Wait(1000); } catch { /* ignore */ }
        try { _idle.Dispose(); } catch { /* ignore */ }

        _spareFrame?.Dispose();
        _spareFrame = null;

        lock (_keyCacheGate)
        {
            var caches = _keyCaches;
            _keyCaches = [];
            foreach (var (button, cache) in caches)
            {
                button.ItemChanged -= OnAnimatedKeyChanged;
                cache.Dispose();
            }
        }
    }

    /// <summary>One playback of a play-on-touch layer.</summary>
    private sealed class TouchPlayback
    {
        /// <summary>Scheduler-clock offset of its first frame; null until that is rendered.</summary>
        public TimeSpan? Start { get; set; }
    }

    // ── entry types ───────────────────────────────────────────────────────────

    /// <summary>One animated button on the active page. Created by the manager.</summary>
    public abstract class Entry
    {
        public TouchButton Button { get; init; }

        /// <summary>Desired frame rate this entry contributes to the source's <see cref="TargetFps"/>.</summary>
        public int DesiredFps { get; init; }

        /// <summary>Scheduler-clock offset captured when this entry first rendered (frame-0 anchor).</summary>
        public TimeSpan StartElapsed { get; set; }

        /// <summary>Last frame index/number actually pushed; <see cref="long.MinValue"/> = never.</summary>
        public long LastPushedFrame { get; set; } = long.MinValue;

        /// <summary>True once a one-shot animation has shown its final frame (no more ticks).</summary>
        public bool Finished { get; set; }

        /// <summary>The layer this entry animates, or null when it has none.</summary>
        public abstract LayerBase AnimatedLayer { get; }
    }

    public sealed class ImageEntry : Entry
    {
        public required ImageLayer Layer { get; init; }
        public required DecodedAnimation Anim { get; init; }

        public override LayerBase AnimatedLayer => Layer;
    }

    public sealed class PluginEntry : Entry
    {
        public required RegisteredCommand Command { get; init; }
        public required string[] Parameters { get; init; }

        /// <summary>The button's full command sequence, forwarded to the plugin so it can compose
        /// from its siblings. Empty for single-command buttons.</summary>
        public IReadOnlyList<SequenceCommand> SequenceCommands { get; init; } = [];

        public required string OwnerKey { get; init; }

        /// <summary>The command's owner-keyed plugin layer, resolved by the manager on the UI thread
        /// (collection mutation is editor-bound, so it must not happen in the render loop).</summary>
        public required PluginLayer Layer { get; init; }

        /// <summary>Per-entry monotonic frame counter handed to the plugin.</summary>
        public long FrameCounter { get; set; }

        public override LayerBase AnimatedLayer => Layer;
    }
}
