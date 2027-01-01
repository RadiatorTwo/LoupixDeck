using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Models;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Animation;

/// <summary>
/// The background of a remote deck that draws it behind its keys: wallpapers for both orientations, and
/// the clip or the plugin's wallpaper of the page while there is one. Does nothing for a client without
/// layers, whose keys have the wallpaper in their images.
/// </summary>
/// <param name="device">The deck.</param>
/// <param name="config">Its pages.</param>
/// <param name="scheduler">Drives the clip.</param>
/// <param name="mayPlay">Asked before every frame: false while something else pauses the clip.</param>
/// <param name="resolver">Decides what plays and makes its frames.</param>
public sealed class RemoteBackground(
    RemoteDeckDevice device, LoupedeckConfig config, IAnimationScheduler scheduler, Func<bool> mayPlay,
    WallpaperPlaybackResolver resolver) : IDisposable
{
    private readonly RemoteWallpaperRenderer _renderer = new();
    private readonly RemoteWallpaperPreview _clipPreview = new();
    private readonly Lock _gate = new();
    private LayerVideoSource _video;
    private PlaybackKey? _playing;
    private bool _disposed;

    private LatestOnly Updates => field ?? Interlocked.CompareExchange(ref field, new LatestOnly(Update), null) ?? field;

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
        // inherit it, unlike a still picture or a plugin's.
        TouchButtonPage current = (config.WallpaperMaster ?? config).ActiveWorkspace?.CurrentPageLayout;
        bool landscape = link.IsLandscape;
        bool orientations = link.Geometry.HasOrientations;
        WallpaperSlot shown;
        PlaybackKey? playing;
        resolver.UpdateAvailability(config);
        do
        {
            shown = WallpaperPlaybackResolver.PlayingSlot(BitmapHelper.ResolveWallpaperSourcePage(config), current,
                page => RemoteWallpaperRenderer.SlotFor(page, landscape, orientations));
            playing = Play(shown, display.FrameSize(landscape), landscape && orientations);
        }
        // A plugin that could not start leaves the page to another slot or page.
        while (resolver.UpdateAvailability(config));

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
        byte[] still = wallpapers[landscape ? 1 : 0]?.Webp;
        SetPreview(playing is not { } key ? still
            : key.ProviderId != null ? PluginPreview(key) ?? still
            : ClipPreview(shown, display, landscape));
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

    // The picture of what the plugin draws. Under the gate.
    private PlaybackKey? _posterKey;
    private byte[] _poster;
    private CancellationTokenSource _posterStop;
    private Task _posterMaking = Task.CompletedTask;

    /// <summary>A picture of what the plugin draws, or null while it is made; then the background is brought
    /// in line again. The plugin decides how long that takes, so nothing waits for it.</summary>
    private byte[] PluginPreview(PlaybackKey key)
    {
        lock (_gate)
        {
            // Stopped since, because its plugin is being unloaded.
            if (_playing != key)
                return null;

            if (_posterKey != key)
            {
                ForgetPoster();
                _posterKey = key;
                _posterStop = new CancellationTokenSource();
                _posterMaking = MakePoster(key, _posterStop.Token);
            }

            return _poster;
        }
    }

    private async Task MakePoster(PlaybackKey key, CancellationToken token)
    {
        using SkiaSharp.SKBitmap picture = await resolver.RenderPosterAsync(key, token).ConfigureAwait(false);
        if (picture == null)
            return;

        byte[] encoded = RemoteWallpaperRenderer.EncodeFrame(picture);
        lock (_gate)
        {
            if (token.IsCancellationRequested)
                return;
            _poster = encoded;
        }

        Refresh();
    }

    /// <summary>Under the gate.</summary>
    private void ForgetPoster()
    {
        _posterStop?.Cancel();
        _posterStop = null;
        _posterKey = null;
        _poster = null;
    }

    /// <summary>Plays what moves in the slot, or ends what plays. Returns what plays now, or null.</summary>
    private PlaybackKey? Play(WallpaperSlot slot, (int Width, int Height) size, bool landscape)
    {
        if (resolver.Resolve(slot, size.Width, size.Height) is not { } key)
        {
            StopVideo();
            return null;
        }

        lock (_gate)
        {
            if (_disposed)
                return null;

            if (_playing == key && _video is { IsActive: true } running)
            {
                running.SetOpacity(slot.Opacity);
                return key;
            }

            // The last frame of the old clip stays until the new one has its first.
            End();
            LayerVideoSource video = new(device, (width, height) =>
                resolver.Create(key with { Width = width, Height = height }, StillFrame(slot, width, height, landscape)), slot.Opacity, mayPlay);
            if (!video.Start())
            {
                video.Dispose();
                // A plugin that cannot draw leaves the slot to what else it holds.
                if (key.ProviderId != null)
                    return Play(slot, size, landscape);

                device.Link.ClearFrame(FrameLayer.Background);
                return null;
            }

            if (key.ProviderId != null)
                video.Ended += () => OnPluginFailed(key.ProviderId);

            _video = video;
            _playing = key;
            scheduler.Register(video);
            return key;
        }
    }

    private void OnPluginFailed(string providerId)
    {
        resolver.MarkFailed(providerId);
        Refresh();
    }

    /// <summary>The picture below a plugin's wallpaper, which it covers once it has drawn. It may be an earlier
    /// page's. The dim is put on
    /// every frame, so it is left out here.</summary>
    private byte[] StillFrame(WallpaperSlot slot, int width, int height, bool landscape)
    {
        if (!slot.HasPlugin)
            return null;

        if (!slot.HasStill)
        {
            TouchButtonPage below = BitmapHelper.FindStillBelow(config);
            slot = RemoteWallpaperRenderer.SlotFor(below?.MainWallpaper,
                below?.LandscapeWallpaper is { HasStill: true } own ? own : null, landscape);
        }

        if (slot is not { HasStill: true })
            return null;

        WallpaperSlot undimmed = slot.Clone();
        undimmed.Opacity = 0;
        using SkiaSharp.SKBitmap picture = RemoteWallpaperRenderer.Render(undimmed, width, height);
        return FramePixels.From(picture);
    }

    /// <summary>Ends a plugin's wallpaper, and a preview of it, before this returns. Its last frame stays until
    /// the next <see cref="Refresh"/>.</summary>
    public void StopPlugin()
    {
        Task poster;
        lock (_gate)
        {
            if (_playing is { ProviderId: not null })
                End();
            ForgetPoster();
            poster = _posterMaking;
        }

        // Outside the gate, which it may need to finish. A plugin that hangs is not waited for.
        try
        {
            poster.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException ex)
        {
            Console.WriteLine($"[Wallpaper] preview failed: {ex.InnerException?.Message}");
        }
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
            ForgetPoster();
        }
    }
}
