using LoupixDeck.PluginSdk;
using LoupixDeck.Services;
using LoupixDeck.Services.Animation;
using LoupixDeck.Services.FolderNavigation;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Services.Screensaver;
using static LoupixDeck.WallpaperProviderTests.Playback;

namespace LoupixDeck.WallpaperProviderTests;

/// <summary>A plugin's wallpaper on a deck: composed with the keys, and as a layer of a remote deck.</summary>
public sealed class PlaybackTests : IDisposable
{
    private const string Snow = "test.snow";

    private readonly List<FakeRenderer> _renderers = [];
    private Playback _deck;

    public void Dispose() => _deck?.Dispose();

    private Playback Deck(bool layered, Func<int, FakeRenderer> create = null)
    {
        _deck = new Playback(layered, new FakeProvider(Snow, () =>
        {
            lock (_renderers)
            {
                FakeRenderer renderer = create != null ? create(_renderers.Count) : Plain();
                _renderers.Add(renderer);
                return renderer;
            }
        }));
        _deck.Slot(0).PluginProviderId = Snow;
        return _deck;
    }

    /// <summary>Counts its frames and leaves the picture as it is.</summary>
    private static FakeRenderer Plain(Action<FullDisplaySurface> starting = null) => new()
    {
        Starting = starting ?? (static _ => { }),
        Rendering = static (call, _, _) => FullDisplayFrameResult.Frame(call)
    };

    private FakeRenderer[] Playing
    {
        get
        {
            lock (_renderers)
                return [.. _renderers.Where(static r => r.Rendered > 0 && !r.Stopped)];
        }
    }

    private static WallpaperAnimationManager Manager(Playback deck) => new(
        Nothing.But<IPageManager>(), Nothing.But<IDeviceService>(("get_Device", deck.Device)), deck.Config, deck.Scheduler,
        Nothing.But<IScreensaverManager>(), Nothing.But<IExclusiveModeService>(), Nothing.But<IFolderNavigationService>(),
        Nothing.But<IFullDisplayRenderService>(), Nothing.But<IServiceProvider>(), deck.Resolver, deck.Registry);

    // ───────── composed with the keys ─────────

    [Fact]
    public async Task A_provider_plays_behind_the_keys()
    {
        using WallpaperAnimationManager manager = Manager(Deck(layered: false));

        manager.Start();

        Assert.True(manager.IsPlaying);
        await Eventually(() => Playing.Length == 1 && Playing[0].Rendered >= 5);
        await Eventually(() => _deck.Slot(0).VideoStill != null);
    }

    [Fact]
    public async Task A_page_with_the_same_provider_keeps_it_running()
    {
        using WallpaperAnimationManager manager = Manager(Deck(layered: false));
        _deck.Slot(1).PluginProviderId = Snow;
        manager.Start();
        await Eventually(() => Playing.Length == 1);

        _deck.GoTo(1);
        manager.Refresh();

        Assert.Single(_renderers);
        Assert.False(_renderers[0].Stopped);
    }

    [Fact]
    public async Task A_page_with_another_background_stops_the_renderer()
    {
        using WallpaperAnimationManager manager = Manager(Deck(layered: false));
        manager.Start();
        await Eventually(() => Playing.Length == 1);

        _deck.Slot(1).Fill.Enabled = true;
        _deck.GoTo(1);
        manager.Refresh();

        Assert.False(manager.IsPlaying);
        Assert.True(_renderers[0].Stopped);
    }

    [Fact]
    public async Task Choosing_none_shows_the_wallpaper_below_and_not_the_last_frame()
    {
        using WallpaperAnimationManager manager = Manager(Deck(layered: false));
        manager.Start();
        await Eventually(() => _deck.Slot(0).VideoStill != null);

        _deck.Slot(0).PluginProviderId = null;

        Assert.False(manager.IsPlaying);
        Assert.Null(_deck.Slot(0).VideoStill);
    }

    [Fact]
    public async Task An_unloaded_plugin_is_stopped_at_once_and_its_last_frame_goes_with_it()
    {
        using WallpaperAnimationManager manager = Manager(Deck(layered: false));
        manager.Start();
        await Eventually(() => _deck.Slot(0).VideoStill != null);

        manager.StopPluginPlayback();

        Assert.True(_renderers[0].Stopped);
        Assert.False(manager.IsPlaying);
        Assert.Empty(_deck.Registry.Providers);

        // The plugin is still there: another one was unloaded.
        _deck.Registry.Rebuild();
        Assert.True(manager.IsPlaying);
        await Eventually(() => Playing.Length == 1);

        // Now this one goes.
        manager.StopPluginPlayback();
        _deck.Slot(0).PluginProviderId = "test.gone";
        _deck.Registry.Rebuild();
        Assert.False(manager.IsPlaying);
        Assert.Null(_deck.Slot(0).VideoStill);
    }

    [Fact]
    public void A_provider_without_a_renderer_leaves_the_page_as_it_was()
    {
        using WallpaperAnimationManager manager = Manager(Deck(layered: false, static _ => null));

        manager.Start();
        manager.Refresh();

        Assert.False(manager.IsPlaying);
        Assert.Single(_renderers);
    }

    // ───────── layer of a remote deck ─────────

    private RemoteBackground Background() =>
        new(_deck.Device, _deck.Config, _deck.Scheduler, static () => true, _deck.Resolver);

    [Fact]
    public async Task A_provider_plays_on_the_background_layer()
    {
        Deck(layered: true);
        using RemoteBackground background = Background();

        background.Refresh();

        await Eventually(() => !_deck.Client.Frames.IsEmpty && Playing.Length == 1);
        await Eventually(() => background.Preview != null);
    }

    [Fact]
    public async Task Turning_the_deck_restarts_the_provider_in_the_new_size()
    {
        ConcurrentSizes sizes = new();
        Deck(layered: true, _ => Plain(s => sizes.Add((s.Width, s.Height))));
        using RemoteBackground background = Background();
        background.Refresh();
        await Eventually(() => Playing.Length == 1);

        _deck.Screen(600, 300);
        background.Refresh();

        await Eventually(() => sizes.Any(static s => s.Width > s.Height) && Playing.Length == 1);
        Assert.Contains(sizes, static s => s.Width < s.Height);
    }

    private sealed class ConcurrentSizes : System.Collections.Concurrent.ConcurrentBag<(int Width, int Height)>;

    [Fact]
    public async Task A_failing_provider_shows_the_still_wallpaper_again()
    {
        Deck(layered: true, static _ => new FakeRenderer
        {
            Rendering = static (_, _, _) => throw new InvalidOperationException("no")
        });
        using RemoteBackground background = Background();
        background.Refresh();

        await Eventually(() => _deck.Resolver.Resolve(_deck.Slot(0), 1, 1) == null);

        int created = _renderers.Count;
        background.Refresh();
        await Task.Delay(100);
        Assert.Equal(created, _renderers.Count);
        Assert.Empty(Playing);
    }

    [Fact]
    public async Task StopPlugin_also_stops_a_preview_that_is_being_made()
    {
        // The second renderer is the one of the preview, and it never draws.
        Deck(layered: true, static index => index == 0
            ? Plain()
            : new FakeRenderer { Rendering = static (_, _, _) => FullDisplayFrameResult.Skip() });
        using RemoteBackground background = Background();
        background.Refresh();
        await Eventually(() => Playing.Length == 2);

        _deck.Registry.Clear();
        background.StopPlugin();

        Assert.All(_renderers, static r => Assert.True(r.Stopped));
    }

    [Fact]
    public async Task StopPlugin_stops_the_renderer_before_it_returns()
    {
        Deck(layered: true);
        using RemoteBackground background = Background();
        background.Refresh();
        await Eventually(() => Playing.Length == 1 && background.Preview != null);

        _deck.Registry.Clear();
        background.StopPlugin();

        Assert.All(_renderers, static r => Assert.True(r.Stopped));
    }
}
