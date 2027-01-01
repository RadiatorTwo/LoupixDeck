using Avalonia.Threading;
using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Models;
using LoupixDeck.Models.Extensions;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.FolderNavigation;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Services.Screensaver;
using LoupixDeck.Utils;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace LoupixDeck.Services.Animation;

/// <inheritdoc cref="IWallpaperAnimationManager"/>
/// <remarks>
/// Mirrors <see cref="ButtonAnimationManager"/>: it owns one <see cref="IAnimationSource"/> per
/// device on the central scheduler and never renders anything itself. It differs in what it
/// watches — the active page's main wallpaper slot rather than the page's layers — and in how hard
/// it yields, because a video wallpaper owns the whole panel rather than single keys: a screensaver,
/// a plugin full-display takeover, an exclusive grab of the touch grid and folder navigation all
/// pause it.
///
/// What plays is a clip or a plugin's wallpaper; <see cref="WallpaperPlaybackResolver"/> decides which.
/// "Clip" below stands for either. Playback is per page. Switching to a page whose wallpaper is a
/// still image (or none) tears the clip down, which also stops its ffmpeg process or the plugin's
/// renderer — a device only pays for a moving wallpaper on the pages that use one.
/// </remarks>
public sealed class WallpaperAnimationManager : IWallpaperAnimationManager, IDisposable
{
    private readonly IPageManager _pageManager;
    private readonly IDeviceService _deviceService;
    private readonly LoupedeckConfig _config;
    private readonly IAnimationScheduler _scheduler;
    private readonly IScreensaverManager _screensaver;
    private readonly IExclusiveModeService _exclusiveMode;
    private readonly IFolderNavigationService _folderNav;
    private readonly IFullDisplayRenderService _fullDisplay;

    // Resolves the device controller lazily: it depends on this manager, so it cannot be injected.
    private readonly IServiceProvider _deviceProvider;

    private readonly Lock _gate = new();
    private bool _started;
    private bool _disposed;
    private volatile bool _screensaverActive;

    private WallpaperAnimationSource _source;

    // Takes the place of everything here for a remote deck that draws its background by itself.
    private RemoteBackground _remote;

    // The slots we are subscribed to, and the clip identity we started for. A slot raises Changed
    // for every parameter including the opacity slider, so playback is only rebuilt when the clip
    // itself changed — the opacity is read live by the overlay on each frame.
    private List<WallpaperSlot> _watchedSlots = [];

    // The slot _playing belongs to, which may be an earlier page's.
    private WallpaperSlot _playingSlot;
    private PlaybackKey? _playing;

    private readonly WallpaperPlaybackResolver _resolver;
    private readonly IWallpaperProviderRegistry _providers;

    public WallpaperAnimationManager(
        IPageManager pageManager,
        IDeviceService deviceService,
        LoupedeckConfig config,
        IAnimationScheduler scheduler,
        IScreensaverManager screensaver,
        IExclusiveModeService exclusiveMode,
        IFolderNavigationService folderNav,
        IFullDisplayRenderService fullDisplay,
        IServiceProvider deviceProvider,
        WallpaperPlaybackResolver resolver,
        IWallpaperProviderRegistry providers)
    {
        _resolver = resolver;
        _providers = providers;
        _deviceProvider = deviceProvider;
        _pageManager = pageManager;
        _deviceService = deviceService;
        _config = config;
        _scheduler = scheduler;
        _screensaver = screensaver;
        _exclusiveMode = exclusiveMode;
        _folderNav = folderNav;
        _fullDisplay = fullDisplay;
    }

    public bool IsPlaying => _source != null;

    public bool CarriesStrips => _source is { IsActive: true };

    public event Action StripOwnerChanged;

    public byte[] LayerWallpaper => _remote?.Preview;

    public event Action LayerWallpaperChanged;

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
        }

        _pageManager.TouchLayoutChanged += OnTouchLayoutChanged;
        _screensaver.Started += OnScreensaverStarted;
        _screensaver.Stopped += OnScreensaverStopped;
        _exclusiveMode.StateChanged += OnTakeoverStateChanged;
        _folderNav.StateChanged += OnTakeoverStateChanged;
        _fullDisplay.Started += OnTakeoverStateChanged;
        _fullDisplay.Stopped += OnTakeoverStateChanged;
        _providers.ProvidersChanged += OnProvidersChanged;
        _deviceService.ClipKeyRedraw = RedirectTemporaryTextKey;
        if (_deviceService.Device is RemoteDeckDevice remote)
        {
            _remote = new RemoteBackground(remote, _config, _scheduler, IsDisplayFree, _resolver);
            _remote.PreviewChanged += () => LayerWallpaperChanged?.Invoke();
        }

        OnProvidersChanged();
    }

    /// <summary>Every page, because one is also drawn before it is shown: sliding in, or for a preview.</summary>
    private void OnProvidersChanged()
    {
        bool changed = false;
        foreach (TouchButtonPage page in _config?.Profiles?.SelectMany(static p => p.Workspaces)
                     .SelectMany(static w => w.TouchButtonPages).ToList() ?? [])
            changed |= _resolver.UpdateAvailability(page);

        Refresh();
        if (changed) RedrawPage();
    }

    public bool TryRedirectButtonRedraw(int index)
    {
        var source = _source;
        if (source is not { IsActive: true }) return false;

        source.InvalidateButton(index);
        _scheduler.RequestFrame(source);
        RefreshUiMirror(source, _config?.CurrentTouchButtonPage?.TouchButtons?.FindByIndex(index));
        return true;
    }

    /// <summary>
    /// <see cref="IDeviceService.ClipKeyRedraw"/>: while a clip plays, the page-name tile and the
    /// key it covered go into the clip's frames. Showing it only asks for a frame — the overlay
    /// draws the tile itself; taking it down re-renders the key, whose redraws were held back.
    /// </summary>
    private bool RedirectTemporaryTextKey(int index, bool showing)
    {
        var source = _source;
        if (source is not { IsActive: true }) return false;

        if (showing)
        {
            source.MarkOverlayDirty();
            _scheduler.RequestFrame(source);
            return true;
        }

        return TryRedirectButtonRedraw(index);
    }

    public bool TryRedirectPageRedraw()
    {
        var source = _source;
        if (source is not { IsActive: true }) return false;

        source.InvalidateAllButtons();
        _scheduler.RequestFrame(source);

        var buttons = _config?.CurrentTouchButtonPage?.TouchButtons;
        if (buttons != null)
        {
            foreach (var button in buttons) RefreshUiMirror(source, button);
        }

        return true;
    }

    public bool TryRedirectStripRedraw(RotarySide side, SKBitmap foreground)
    {
        var source = _source;
        if (source is not { IsActive: true })
        {
            foreground?.Dispose();
            return false;
        }

        source.SetStrip(side, foreground);
        _scheduler.RequestFrame(source);
        return true;
    }

    /// <summary>
    /// Re-renders one key's UI mirror (<see cref="TouchButton.RenderedImage"/>).
    ///
    /// The redirect above hands the key to the video overlay, which reaches the device but never
    /// touches that bitmap — only <c>DrawTouchButton</c> publishes it, and the redirect is what
    /// replaces that call. Without this the window keeps showing the key as it looked before the
    /// edit for as long as the clip plays, while the device already shows the new layers.
    ///
    /// The layers are rendered once, into the source's foreground cache, and the mirror is built
    /// from that same bitmap: the next video frame then blits it without drawing the layers again.
    /// </summary>
    private void RefreshUiMirror(WallpaperAnimationSource source, TouchButton button)
    {
        var device = _deviceService?.Device;
        if (button == null || device == null || _config == null) return;

        BitmapHelper.RenderTouchButtonOverForeground(button, _config, device.KeySize, device.KeySize,
            device.GetWallpaperKeyRect(button.Index), () => source.GetForeground(button));
    }

    private void OnTouchLayoutChanged() => Rebuild();

    public void Refresh()
    {
        lock (_gate)
        {
            if (!_started || _disposed) return;
        }

        Rebuild();
    }

    private void OnScreensaverStarted()
    {
        _screensaverActive = true;
        UpdateEnabled();
    }

    private void OnScreensaverStopped()
    {
        _screensaverActive = false;
        UpdateEnabled();
        RequestFrame();
    }

    private void OnTakeoverStateChanged()
    {
        UpdateEnabled();
        RequestFrame();
    }

    /// <summary>
    /// Fires for every slot parameter, so it only restarts playback when the clip identity changed.
    /// An opacity or scaling change needs nothing: the overlay reads those live per frame.
    /// </summary>
    private void OnWatchedSlotChanged(object sender, EventArgs e)
    {
        WallpaperSlot slot = FindPlayingSlot();
        if (_playing != null && ReferenceEquals(slot, _playingSlot) && Resolve(slot, _deviceService.Device) == _playing)
        {
            // A paused or single-frame clip sends no new frame on its own to show the change.
            RequestFrame();
            return;
        }

        // The fps and the fit are baked into ffmpeg's arguments at spawn, so either one changing
        // means a restart. Opacity is not: the overlay reads it live per frame.
        Rebuild();
    }

    /// <summary>
    /// Brings playback in line with the active page: starts the page's clip, or tears playback down
    /// when the page has none, cannot be played, or ffmpeg is unavailable — in which case the still
    /// wallpaper on the slot keeps rendering exactly as before.
    /// </summary>
    private void Rebuild()
    {
        if (_disposed) return;

        var availabilityChanged = _resolver.UpdateAvailability(_config);

        _remote?.Refresh();
        if (_config?.WallpaperIsLayer == true)
        {
            Stop();
            if (availabilityChanged) RedrawPage();
            return;
        }

        WatchSlots();

        var wasCarryingStrips = CarriesStrips;
        try
        {
            availabilityChanged |= RebuildCore();
        }
        finally
        {
            // A fresh source starts without strips, and a stopped one leaves the strips showing
            // the last video frame behind them: either way they need a redraw by their new owner.
            if (wasCarryingStrips || CarriesStrips) StripOwnerChanged?.Invoke();

            // Without its plugin the page shows an earlier page's background, and it may be drawn already.
            if (availabilityChanged) RedrawPage();
        }
    }

    /// <summary>
    /// A companion following its master's backgrounds (issue #665) plays the master's clip.
    /// An open folder has no background of its own, so the page it was opened from keeps
    /// playing (issue #706).
    /// </summary>
    private TouchButtonPage CurrentPage => (_config?.WallpaperMaster ?? _config)?.ActiveWorkspace?.CurrentPageLayout;

    /// <summary>The slot to play: the current page's, or the one whose plugin it inherits.</summary>
    private WallpaperSlot FindPlayingSlot() => WallpaperPlaybackResolver.PlayingSlot(
        BitmapHelper.ResolveWallpaperSourcePage(_config), CurrentPage, static page => page?.MainWallpaper);

    private PlaybackKey? Resolve(WallpaperSlot slot, LoupedeckDevice.Device.LoupedeckDevice device) => device == null
        ? null
        : _resolver.Resolve(slot, device.Geometry.PanelWidth, device.Geometry.PanelHeight);

    /// <returns>True when a plugin turned out not to be able to draw.</returns>
    private bool RebuildCore()
    {
        var device = _deviceService.Device;
        WallpaperSlot slot = FindPlayingSlot();
        PlaybackKey? wanted = Resolve(slot, device);

        // The new page plays the same clip the same way: keep it running and only bring the keys
        // over, rather than killing ffmpeg and decoding the clip into a fresh ring again.
        var running = _source;
        if (running is { IsRunning: true } && wanted != null && wanted == _playing &&
            ReferenceEquals(running.Device, device))
        {
            _playingSlot = slot;
            running.Retarget(slot);
            running.InvalidateAllButtons();
            UpdateEnabled();
            RequestFrame();
            return false;
        }

        Stop();

        if (device == null) return false;

        if (wanted is not { } key)
        {
            // A plugin or clip that cannot play must not leave its last frame over the slot's picture.
            if (slot is { HasMotion: true }) slot.VideoStill = null;
            return false;
        }

        if (_resolver.Create(key, key.ProviderId == null ? null : FirstFrame(_config, slot, key.Width, key.Height)) is not var (stream, fps))
        {
            // The plugin is out now, so this ends with what else the slot or an earlier page holds.
            bool changed = _resolver.UpdateAvailability(_config);
            return RebuildCore() || changed;
        }

        var source = new WallpaperAnimationSource(device, _config, slot, MayPushFrame,
            _deviceService.GetTemporaryTextTile, stream, fps, key);
        if (!source.Start())
        {
            source.Dispose();
            return false;
        }

        if (key.ProviderId != null) source.Ended += () => OnPluginFailed(key.ProviderId);

        _source = source;
        _playing = key;
        _playingSlot = slot;

        UpdateEnabled();
        _scheduler.Register(source);
        Console.WriteLine($"[Wallpaper] playing '{key.ProviderId ?? slot.VideoName ?? slot.VideoPath}' at {fps} fps.");
        return false;
    }

    /// <summary>What a plugin's wallpaper shows until it has drawn: its last frame on this page, or the
    /// picture below it, which may be an earlier page's. Without one the keys of a new page would wait for the plugin.</summary>
    public static byte[] FirstFrame(LoupedeckConfig config, WallpaperSlot slot, int width, int height)
    {
        lock (SkiaRenderGate.Sync)
        {
            if (slot.VideoStill is { } still && still.Width == width && still.Height == height)
                return FramePixels.From(still);
        }

        WallpaperSlot below = slot.HasStill ? slot : BitmapHelper.FindStillBelow(config)?.MainWallpaper;
        return FramePixels.From(BitmapHelper.GetOrBakeSlot(below, width, height));
    }

    /// <summary>The plugin gave up. Called on the render thread, which the source being stopped waits for,
    /// so the rest happens on the UI thread like every other change of the page.</summary>
    private void OnPluginFailed(string providerId)
    {
        _resolver.MarkFailed(providerId);
        Dispatcher.UIThread.Post(Refresh);
        RedrawPage();
    }

    private void RedrawPage() => Dispatcher.UIThread.Post(() =>
        _ = _deviceProvider.GetService<Controllers.IDeviceController>()?.RedrawCurrentTouchPage());

    public void StopPluginPlayback()
    {
        _providers.Clear();
        _remote?.StopPlugin();

        // Without telling the strips: redrawing them would attach their plugins again. The refresh after
        // the unload repaints the whole page.
        if (_playing is { ProviderId: not null }) Stop();
    }

    /// <summary>Listens to the current page and, when pages inherit, to all before it.</summary>
    private void WatchSlots()
    {
        LoupedeckConfig config = _config?.WallpaperMaster ?? _config;
        List<WallpaperSlot> slots = [CurrentPage?.MainWallpaper];
        if (config is { InheritWallpaperFromPreviousPage: true, TouchButtonPages: { } pages })
            slots.AddRange(pages.Take(config.CurrentTouchPageIndex + 1).Select(static page => page.MainWallpaper));
        Watch([.. slots.Where(static slot => slot != null).Distinct()]);
    }

    private void Watch(List<WallpaperSlot> slots)
    {
        foreach (WallpaperSlot slot in _watchedSlots.Except(slots)) slot.Changed -= OnWatchedSlotChanged;
        foreach (WallpaperSlot slot in slots.Except(_watchedSlots)) slot.Changed += OnWatchedSlotChanged;
        _watchedSlots = slots;
    }

    /// <summary>Unregisters and disposes the running source, which also kills its ffmpeg or stops its plugin.</summary>
    private void Stop()
    {
        var source = _source;
        _source = null;
        _playing = null;
        _playingSlot = null;

        if (source == null) return;

        try { _scheduler.Unregister(source); } catch { /* best effort */ }
        try { source.Dispose(); } catch { /* best effort */ }
    }

    /// <summary>
    /// Paused whenever something else owns the display. Stricter than the per-button animations'
    /// veto: those only stand back for the touch grid, while a video wallpaper writes the whole
    /// panel and so must also yield to a plugin full-display takeover.
    /// </summary>
    private void UpdateEnabled()
    {
        var enabled = IsDisplayFree();

        var wasCarryingStrips = CarriesStrips;
        _source?.SetEnabled(enabled);

        // Paused, the strips go back to being pushed on their own, with their background; resumed,
        // the overlay needs them again.
        if (wasCarryingStrips != CarriesStrips) StripOwnerChanged?.Invoke();
    }

    /// <summary>True while nothing else owns the display. Read live by the playing source before
    /// every frame, so a frame never lands over a takeover that has not reached
    /// <see cref="UpdateEnabled"/> yet.</summary>
    private bool IsDisplayFree() =>
        // A device switched off (by the user, a suspend or the monitors going dark) shows nothing,
        // so a frame pushed to it is serial bandwidth and ffmpeg work spent on a blank panel.
        // Switching it back on repaints the page, which hands the redraw to the clip again.
        _deviceProvider.GetService<Controllers.IDeviceController>()?.IsDeviceOff != true &&
        !_screensaverActive &&
        !_folderNav.IsActive &&
        !_fullDisplay.IsActive &&
        !_exclusiveMode.Owns(ExclusiveControlScope.TouchButtons);

    /// <summary>
    /// The source's live check before each frame: <see cref="IsDisplayFree"/>, and no touch page
    /// slide in flight. A clip kept playing across a page change would otherwise push frames
    /// between the slide's own. Kept out of <see cref="UpdateEnabled"/>, which nothing calls again
    /// when the slide lands: a vetoed frame leaves the overlay dirty, so the next tick pushes.
    /// </summary>
    private bool MayPushFrame() =>
        IsDisplayFree() &&
        _deviceProvider.GetService<Controllers.IDeviceController>()?.TouchSlideInFlight != true;

    private void RequestFrame()
    {
        var source = _source;
        if (source is not { IsActive: true }) return;

        source.MarkOverlayDirty();
        _scheduler.RequestFrame(source);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _pageManager.TouchLayoutChanged -= OnTouchLayoutChanged;
        _screensaver.Started -= OnScreensaverStarted;
        _screensaver.Stopped -= OnScreensaverStopped;
        _exclusiveMode.StateChanged -= OnTakeoverStateChanged;
        _folderNav.StateChanged -= OnTakeoverStateChanged;
        _fullDisplay.Started -= OnTakeoverStateChanged;
        _fullDisplay.Stopped -= OnTakeoverStateChanged;
        _providers.ProvidersChanged -= OnProvidersChanged;
        if (_deviceService.ClipKeyRedraw == RedirectTemporaryTextKey) _deviceService.ClipKeyRedraw = null;

        Watch([]);
        Stop();
        _remote?.Dispose();
    }
}
