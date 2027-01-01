using System.Diagnostics;
using LoupixDeck.Models;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Utils;
using SkiaSharp;

namespace LoupixDeck.Services.Animation;

/// <summary>
/// What plays in a wallpaper slot: a plugin's wallpaper (<see cref="ProviderId"/>) or a clip
/// (<see cref="VideoPath"/>). Two slots with the same key show the same thing, so playback goes on when a
/// page change leads from one to the other.
/// </summary>
public readonly record struct PlaybackKey(
    string ProviderId, string VideoPath, int VideoFps, BitmapHelper.ScalingOption Scaling, int Width, int Height);

/// <summary>
/// Decides what a wallpaper slot plays on a device and makes the frames for it. A plugin wins over a clip;
/// one that is missing or failed leaves the slot to what it holds besides, as if none were chosen.
/// </summary>
public sealed class WallpaperPlaybackResolver
{
    private readonly IWallpaperProviderRegistry _registry;
    private readonly IAnimationScheduler _scheduler;
    private readonly Func<bool> _hasFfmpeg;

    // Providers that could not draw and when, until the plugins change. Guards the last problem too.
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _failed = new(StringComparer.OrdinalIgnoreCase);
    private string _lastProblem;

    public WallpaperPlaybackResolver(IWallpaperProviderRegistry registry, IAnimationScheduler scheduler)
        : this(registry, scheduler, FfmpegDetector.IsAvailable)
    {
    }

    public WallpaperPlaybackResolver(IWallpaperProviderRegistry registry, IAnimationScheduler scheduler, Func<bool> hasFfmpeg)
    {
        _registry = registry;
        _scheduler = scheduler;
        _hasFfmpeg = hasFfmpeg;
        _registry.ProvidersChanged += () =>
        {
            lock (_gate)
                _failed.Clear();
        };
    }

    /// <summary>Notes on the slots of a page whether their plugins can draw, which decides whether the page has
    /// a background of its own. Returns true when that changed.</summary>
    public bool UpdateAvailability(TouchButtonPage page) =>
        UpdateAvailability(page?.MainWallpaper) | UpdateAvailability(page?.LandscapeWallpaper);

    /// <summary>The same for the page shown on a device and the ones it may inherit from.</summary>
    public bool UpdateAvailability(LoupedeckConfig config)
    {
        Workspace workspace = (config?.WallpaperMaster ?? config)?.ActiveWorkspace;
        bool changed = UpdateAvailability(workspace?.CurrentPageLayout);
        foreach (TouchButtonPage page in workspace?.TouchButtonPages.ToList() ?? [])
            changed |= UpdateAvailability(page);
        return changed;
    }

    /// <summary>
    /// The slot that plays while <paramref name="current"/> is shown with the background of
    /// <paramref name="source"/>. An inherited one only plays a plugin: a clip belongs to its own page. Null
    /// when nothing can play.
    /// </summary>
    /// <param name="slotOf">Picks the slot of a page that the device shows.</param>
    public static WallpaperSlot PlayingSlot(TouchButtonPage source, TouchButtonPage current,
        Func<TouchButtonPage, WallpaperSlot> slotOf)
    {
        WallpaperSlot slot = slotOf(source ?? current);
        return source == null || ReferenceEquals(source, current) || slot is { ShowsPlugin: true } ? slot : null;
    }

    private bool UpdateAvailability(WallpaperSlot slot)
    {
        if (slot == null)
            return false;

        bool unavailable = slot.HasPlugin && (IsFailed(slot) || _registry.Get(slot.PluginProviderId) == null);
        if (slot.PluginUnavailable == unavailable)
            return false;

        slot.PluginUnavailable = unavailable;
        // Its last frame must not stay over what the slot shows instead, here or on a page that inherits it.
        if (unavailable) slot.VideoStill = null;
        return true;
    }

    /// <summary>What the slot plays in this size, or null when it shows a still picture or nothing.</summary>
    public PlaybackKey? Resolve(WallpaperSlot slot, int width, int height)
    {
        if (slot is not { HasMotion: true })
            return null;

        if (slot.HasPlugin && !IsFailed(slot))
        {
            if (_registry.Get(slot.PluginProviderId) is { } provider)
                return new PlaybackKey(provider.Id, null, 0, default, width, height);

            Report($"no plugin provides '{slot.PluginProviderId}', showing the wallpaper below it.");
        }

        if (!slot.HasVideo)
            return null;

        if (!File.Exists(slot.VideoPath))
        {
            Report($"clip not found: {slot.VideoPath}");
            return null;
        }

        if (!_hasFfmpeg())
        {
            Report("ffmpeg not found on PATH, showing the still wallpaper.");
            return null;
        }

        return new PlaybackKey(null, slot.VideoPath, slot.VideoFps, slot.ScalingOption, width, height);
    }

    /// <summary>Makes the frames for a key and says how many of them to ask for per second. Null, and the
    /// provider counts as failed, when the plugin has no renderer. Resolving again then leads to what the slot
    /// holds besides.</summary>
    /// <param name="key">From <see cref="Resolve"/>.</param>
    /// <param name="firstFrame">What a plugin's wallpaper shows until it has drawn, or null for black.</param>
    public (IFrameStream Stream, int Fps)? Create(PlaybackKey key, byte[] firstFrame)
    {
        if (key.ProviderId == null)
        {
            int videoFps = WallpaperAnimationSource.ClampFps(key.VideoFps);
            return (new VideoFrameStream(key.VideoPath, key.Width, key.Height, videoFps, loop: true,
                WallpaperAnimationSource.Debug, "[Wallpaper]", key.Scaling), videoFps);
        }

        // Gone since the key was resolved, because its plugin is being unloaded. That is no failure.
        if (_registry.Get(key.ProviderId) is not { } provider)
            return null;

        try
        {
            if (provider.CreateRenderer() is { } renderer)
            {
                int limit = _scheduler.GlobalFpsLimit;
                int fps = renderer.TargetFps <= 0 ? limit : Math.Min(renderer.TargetFps, limit);
                return (new PluginFrameStream(renderer, key.Width, key.Height, fps, firstFrame), fps);
            }

            Console.WriteLine($"[Wallpaper] '{key.ProviderId}' has no wallpaper to show.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Wallpaper] '{key.ProviderId}' could not start: {ex.Message}");
        }

        MarkFailed(key.ProviderId);
        return null;
    }

    /// <summary>A still picture of the provider a key names, or null when it draws none. The caller owns it.</summary>
    public Task<SKBitmap> RenderPosterAsync(PlaybackKey key, CancellationToken token) =>
        _registry.Get(key.ProviderId) is { } provider
            ? PluginPosterFrame.RenderAsync(provider, key.Width, key.Height, token)
            : Task.FromResult<SKBitmap>(null);

    /// <summary>Leaves the provider out until the plugins change or the user chooses it again.</summary>
    public void MarkFailed(string providerId)
    {
        lock (_gate)
            _failed[providerId] = Stopwatch.GetTimestamp();
    }

    private bool IsFailed(WallpaperSlot slot)
    {
        lock (_gate)
            return _failed.TryGetValue(slot.PluginProviderId, out long failedAt) && failedAt >= slot.PluginChosenAt;
    }

    /// <summary>Logs a problem, but not again for every page change while it stays the same.</summary>
    private void Report(string problem)
    {
        lock (_gate)
        {
            if (problem == _lastProblem)
                return;
            _lastProblem = problem;
        }

        Console.WriteLine($"[Wallpaper] {problem}");
    }
}
