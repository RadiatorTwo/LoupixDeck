using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Models;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Animation;

/// <summary>
/// The background of a remote deck that draws it behind its keys: wallpapers for both orientations, and
/// the clip of the page while there is one. Does nothing for a client without layers, whose keys have the
/// wallpaper in their images.
/// </summary>
/// <param name="device">The deck.</param>
/// <param name="config">Its pages.</param>
/// <param name="scheduler">Drives the clip.</param>
/// <param name="mayPlay">Asked before every frame: false while something else pauses the clip.</param>
public sealed class RemoteBackground(
    RemoteDeckDevice device, LoupedeckConfig config, IAnimationScheduler scheduler, Func<bool> mayPlay) : IDisposable
{
    private readonly RemoteWallpaperRenderer _renderer = new();
    private readonly RemoteWallpaperPreview _clipPreview = new();
    private readonly Lock _gate = new();
    private LayerVideoSource _video;
    private VideoKey? _playing;
    private string _lastProblem;
    private bool _disposed;

    private LatestOnly Updates => field ?? Interlocked.CompareExchange(ref field, new LatestOnly(Update), null) ?? field;

    private readonly record struct VideoKey(string Path, int Fps, BitmapHelper.ScalingOption Scaling, (int, int) Size);

    /// <summary>An encoded picture of the background in the current orientation, or null.</summary>
    public byte[] Preview { get; private set; }

    /// <summary>Raised on any thread.</summary>
    public event Action PreviewChanged;

    private void SetPreview(byte[] preview)
    {
        if (ReferenceEquals(Preview, preview))
            return;

        Preview = preview;
        PreviewChanged?.Invoke();
    }

    /// <summary>Brings the background in line with the page, the display and its orientation. Returns at once.</summary>
    public void Refresh() => Updates.Request();

    private Task Update()
    {
        RemoteDeckLink link = device.Link;
        if (!link.Layered)
        {
            StopVideo();
            SetPreview(null);
            return Task.CompletedTask;
        }

        RemoteDisplay display = link.Display;

        // A clip belongs to its own page, or to the one a companion follows; pages after it do not
        // inherit it, unlike a still picture.
        TouchButtonPage current = (config.WallpaperMaster ?? config).ActiveWorkspace?.CurrentPageLayout;
        bool landscape = link.IsLandscape;
        bool orientations = link.Geometry.HasOrientations;
        WallpaperSlot shown = RemoteWallpaperRenderer.SlotFor(current, landscape, orientations);
        bool plays = PlayVideo(shown, display.FrameSize(landscape));

        TouchButtonPage source = BitmapHelper.ResolveWallpaperSourcePage(config);
        EncodedWallpaper[] wallpapers = new EncodedWallpaper[2];
        Parallel.For(0, 2, i =>
        {
            // A deck that does not turn only ever shows the shape it reported.
            if (!orientations && i != (landscape ? 1 : 0))
                return;

            (int width, int height) = display.Size(i == 1);
            wallpapers[i] = _renderer.Get(RemoteWallpaperRenderer.SlotFor(source, i == 1, orientations), width, height);
        });
        link.SetWallpapers(new RemoteWallpapers(display, wallpapers[0], wallpapers[1]));
        SetPreview(plays ? ClipPreview(shown, display, landscape) : wallpapers[landscape ? 1 : 0]?.Webp);
        return Task.CompletedTask;
    }

    private SkiaSharp.SKBitmap _lastClipPicture;
    private byte[] _lastClipPreview;

    private byte[] ClipPreview(WallpaperSlot slot, RemoteDisplay display, bool landscape)
    {
        SkiaSharp.SKBitmap picture = _clipPreview.Get(slot, display, landscape);
        if (!ReferenceEquals(picture, _lastClipPicture))
        {
            _lastClipPicture = picture;
            _lastClipPreview = picture == null ? null : RemoteWallpaperRenderer.EncodeFrame(picture);
        }

        return _lastClipPreview;
    }

    /// <summary>Plays the clip of the slot, or ends the one that plays. False when there is none to play.</summary>
    private bool PlayVideo(WallpaperSlot slot, (int Width, int Height) size)
    {
        if (slot is not { HasVideo: true } || !IsPlayable(slot.VideoPath))
        {
            StopVideo();
            return false;
        }

        VideoKey key = new(slot.VideoPath, slot.VideoFps, slot.ScalingOption, size);
        lock (_gate)
        {
            if (_disposed)
                return false;

            if (_playing == key && _video is { IsActive: true } running)
            {
                running.SetOpacity(slot.Opacity);
                return true;
            }

            // The last frame of the old clip stays until the new one has its first.
            End();
            int fps = WallpaperAnimationSource.ClampFps(slot.VideoFps);
            LayerVideoSource video = new(device, (width, height) => new VideoFrameStream(slot.VideoPath, width, height, fps,
                loop: true, logPrefix: "[Wallpaper]", scaling: slot.ScalingOption), fps, slot.Opacity, mayPlay);
            if (!video.Start())
            {
                video.Dispose();
                device.Link.ClearFrame(FrameLayer.Background);
                return false;
            }

            _video = video;
            _playing = key;
            scheduler.Register(video);
            return true;
        }
    }

    private bool IsPlayable(string path)
    {
        string problem = !File.Exists(path) ? $"clip not found: {path}"
            : !FfmpegDetector.IsAvailable() ? "ffmpeg not found on PATH, showing the still wallpaper."
            : null;
        if (problem != null && problem != _lastProblem)
            Console.WriteLine($"[Wallpaper] {problem}");
        _lastProblem = problem;
        return problem == null;
    }

    private void StopVideo()
    {
        lock (_gate)
            End();
        device.Link.ClearFrame(FrameLayer.Background);
    }

    /// <summary>Ends the clip and keeps its last frame on the display. Under the gate.</summary>
    private void End()
    {
        if (_video == null)
            return;

        scheduler.Unregister(_video);
        _video.Dispose();
        _video = null;
        _playing = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            End();
        }
    }
}
