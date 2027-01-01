using System.Reflection;
using Avalonia.Media;
using LoupixDeck.Controllers;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services;
using LoupixDeck.Services.Animation;
using LoupixDeck.Services.FolderNavigation;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Services.Portable;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Services.Screensaver;
using LoupixDeck.Utils;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using static LoupixDeck.WallpaperProviderTests.Playback;

namespace LoupixDeck.WallpaperProviderTests;

/// <summary>What a page shows, and what happens around it, when its plugin is missing, new, late or changed.</summary>
public sealed class FallbackTests : IDisposable
{
    private Playback _deck;

    public void Dispose() => _deck?.Dispose();

    private Playback Deck(bool layered, params IWallpaperProvider[] providers) => _deck = new Playback(layered, providers);

    private static WallpaperAnimationManager Manager(Playback deck) => new(
        Nothing.But<IPageManager>(), Nothing.But<IDeviceService>(("get_Device", deck.Device)), deck.Config, deck.Scheduler,
        Nothing.But<IScreensaverManager>(), Nothing.But<IExclusiveModeService>(), Nothing.But<IFolderNavigationService>(),
        Nothing.But<IFullDisplayRenderService>(), Nothing.But<IServiceProvider>(), deck.Resolver, deck.Registry);

    private static FakeRenderer Grey(byte value) => new()
    {
        Rendering = (call, buffer, context) =>
        {
            buffer.AsSpan(0, context.Surface.Stride * context.Surface.Height).Fill(value);
            return FullDisplayFrameResult.Frame(call);
        }
    };

    private static FakeRenderer Silent() => new() { Rendering = static (_, _, _) => FullDisplayFrameResult.Skip() };

    /// <summary>The first page is red and the second one, which is shown, inherits it.</summary>
    private void ShowPageBelowRed()
    {
        WallpaperFill red = _deck.Slot(0).Fill;
        red.StartColor = red.EndColor = Colors.Red;
        red.Enabled = true;
        _deck.GoTo(1);
        Assert.True(Inherits);
    }

    private bool Inherits => ReferenceEquals(BitmapHelper.ResolveWallpaperSourcePage(_deck.Config), _deck.Config.TouchButtonPages[0]);

    // ───────── a page that inherited its background ─────────

    [Fact]
    public void A_missing_plugin_leaves_a_page_its_inherited_background()
    {
        Deck(layered: false);
        ShowPageBelowRed();
        using WallpaperAnimationManager manager = Manager(_deck);
        manager.Start();

        _deck.Slot(1).PluginProviderId = "test.gone";

        Assert.True(Inherits);
    }

    [Fact]
    public void A_plugin_that_goes_gives_the_inherited_background_back_and_returns_with_the_plugin()
    {
        Deck(layered: false);
        PluginsOnlyOf(out PluginsOnly plugins);
        ShowPageBelowRed();
        _deck.Slot(1).PluginProviderId = "test.snow";
        using WallpaperAnimationManager manager = Manager(_deck);
        manager.Start();
        Assert.False(Inherits);

        manager.StopPluginPlayback();
        LoadedPlugin plugin = plugins.Plugins[0];
        plugins.Plugins.Clear();
        _deck.Registry.Rebuild();
        Assert.True(Inherits);

        plugins.Plugins.Add(plugin);
        _deck.Registry.Rebuild();
        Assert.False(Inherits);
        Assert.True(manager.IsPlaying);
    }

    private void PluginsOnlyOf(out PluginsOnly plugins)
    {
        _deck.Dispose();
        _deck = new Playback(false, out plugins, new FakeProvider("test.snow", static () => Grey(50)));
    }

    [Fact]
    public async Task A_failing_plugin_gives_the_inherited_background_back_on_a_remote_deck()
    {
        Deck(layered: true, new FakeProvider("test.bad", static () => new FakeRenderer
        {
            Rendering = static (_, _, _) => throw new InvalidOperationException("no")
        }));
        ShowPageBelowRed();
        _deck.Slot(1).PluginProviderId = "test.bad";
        using RemoteBackground background = new(_deck.Device, _deck.Config, _deck.Scheduler, static () => true, _deck.Resolver);

        background.Refresh();

        await Eventually(() => Inherits && background.Preview != null);
    }

    [Fact]
    public void Landscape_falls_back_to_portrait_while_its_plugin_is_missing()
    {
        Deck(layered: true);
        TouchButtonPage page = _deck.Config.TouchButtonPages[0];
        page.MainWallpaper.AssetPath = "a.png";
        page.LandscapeWallpaper.PluginProviderId = "test.gone";

        Assert.True(_deck.Resolver.UpdateAvailability(page));

        Assert.Equal("a.png", RemoteWallpaperRenderer.SlotFor(page, landscape: true).AssetPath);
        Assert.False(_deck.Resolver.UpdateAvailability(page));
    }

    [Fact]
    public void Pasting_over_a_missing_plugin_still_asks()
    {
        Deck(layered: false);
        TouchButtonPage page = _deck.Config.TouchButtonPages[0];
        page.MainWallpaper.PluginProviderId = "test.gone";
        _deck.Resolver.UpdateAvailability(page);

        Assert.False(page.HasOwnBackground());
        Assert.True(page.HoldsBackground);
    }

    [Fact]
    public void Until_the_plugin_has_drawn_the_inherited_background_shows()
    {
        Deck(layered: false);
        ShowPageBelowRed();

        byte[] frame = WallpaperAnimationManager.FirstFrame(_deck.Config, _deck.Slot(1), 40, 20);

        // BGRA
        Assert.Equal<byte>([0, 0, 255, 255], frame[..4]);
    }

    [Fact]
    public void A_key_shows_the_inherited_background_until_the_plugin_has_drawn()
    {
        Deck(layered: false, new FakeProvider("test.slow", static () => Silent()));
        ShowPageBelowRed();
        TouchButton key = _deck.Config.TouchButtonPages[1].TouchButtons[0];
        key.BackgroundEnabled = false;
        SKRectI area = new(100, 100, 190, 190);
        Assert.Equal(SKColors.Red, BitmapHelper.RenderTouchButtonContent(key, _deck.Config, 90, 90, area).GetPixel(45, 45));

        _deck.Slot(1).PluginProviderId = "test.slow";

        Assert.Equal(SKColors.Red, BitmapHelper.RenderTouchButtonContent(key, _deck.Config, 90, 90, area).GetPixel(45, 45));
    }

    // ───────── a page that inherits a plugin's background ─────────

    [Fact]
    public async Task A_page_without_a_background_goes_on_playing_the_one_of_an_earlier_page()
    {
        int created = 0;
        FakeRenderer renderer = Grey(50);
        Deck(layered: false, new FakeProvider("test.snow", () =>
        {
            created++;
            return renderer;
        }));
        _deck.Slot(0).PluginProviderId = "test.snow";
        using WallpaperAnimationManager manager = Manager(_deck);
        manager.Start();
        await Eventually(() => _deck.Slot(0).VideoStill != null || renderer.Rendered > 0);

        _deck.GoTo(1);
        manager.Refresh();

        Assert.True(Inherits);
        Assert.True(manager.IsPlaying);
        Assert.Equal((1, false), (created, renderer.Stopped));
    }

    [Fact]
    public void Pages_that_do_not_inherit_do_not_play_it()
    {
        Deck(layered: false, new FakeProvider("test.snow", static () => Grey(50)));
        _deck.Slot(0).PluginProviderId = "test.snow";
        using WallpaperAnimationManager manager = Manager(_deck);
        manager.Start();
        _deck.GoTo(1);

        _deck.Config.InheritWallpaperFromPreviousPage = false;
        manager.Refresh();
        Assert.False(manager.IsPlaying);

        _deck.Config.InheritWallpaperFromPreviousPage = true;
        _deck.Slot(1).Fill.Enabled = true;
        manager.Refresh();
        Assert.False(manager.IsPlaying);
    }

    [Fact]
    public void Choosing_or_removing_the_plugin_on_the_earlier_page_shows_at_once()
    {
        Deck(layered: false, new FakeProvider("test.snow", static () => Grey(50)));
        _deck.GoTo(1);
        using WallpaperAnimationManager manager = Manager(_deck);
        manager.Start();
        Assert.False(manager.IsPlaying);

        _deck.Slot(0).PluginProviderId = "test.snow";
        Assert.True(manager.IsPlaying);

        _deck.Slot(1).Fill.Enabled = true;
        Assert.False(manager.IsPlaying);

        _deck.Slot(1).Fill.Enabled = false;
        Assert.True(manager.IsPlaying);

        _deck.Slot(0).PluginProviderId = null;
        Assert.False(manager.IsPlaying);
    }

    [Fact]
    public void An_inherited_plugin_that_cannot_draw_leaves_what_is_below_it()
    {
        Deck(layered: false, new FakeProvider("test.none", static () => null));
        ShowPageBelowRed();
        _deck.Slot(0).PluginProviderId = "test.none";
        using WallpaperAnimationManager manager = Manager(_deck);

        manager.Start();

        Assert.False(manager.IsPlaying);
        Assert.True(Inherits);
    }

    [Fact]
    public void A_page_without_a_background_draws_its_keys_on_the_clip_of_an_earlier_page()
    {
        Deck(layered: false);
        SKBitmap frame = new(_deck.Config.Geometry.PanelWidth, _deck.Config.Geometry.PanelHeight);
        frame.Erase(SKColors.Blue);
        _deck.Slot(0).VideoPath = "b.mp4";
        _deck.Slot(0).VideoStill = frame;
        _deck.GoTo(1);
        TouchButton key = _deck.Config.TouchButtonPages[1].TouchButtons[0];
        key.BackgroundEnabled = false;
        SKRectI area = new(100, 100, 190, 190);

        Assert.True(Inherits);
        Assert.Equal(SKColors.Blue, BitmapHelper.RenderTouchButtonContent(key, _deck.Config, 90, 90, area).GetPixel(45, 45));

        _deck.Config.InheritWallpaperFromPreviousPage = false;
        Assert.False(Inherits);
    }

    [Fact]
    public async Task A_remote_deck_plays_an_inherited_plugin()
    {
        FakeRenderer renderer = Grey(50);
        Deck(layered: true, new FakeProvider("test.snow", () => renderer));
        _deck.Slot(0).PluginProviderId = "test.snow";
        _deck.GoTo(1);
        using RemoteBackground background = new(_deck.Device, _deck.Config, _deck.Scheduler, static () => true, _deck.Resolver);

        background.Refresh();

        await Eventually(() => renderer.Rendered > 0);
    }

    // ───────── choosing again ─────────

    [Fact]
    public void Choosing_a_plugin_again_tries_it_again()
    {
        bool ready = false;
        Deck(layered: false, new FakeProvider("test.late", () => ready ? Grey(50) : null));
        using WallpaperAnimationManager manager = Manager(_deck);
        manager.Start();
        _deck.Slot(0).PluginProviderId = "test.late";
        Assert.False(manager.IsPlaying);

        ready = true;
        manager.Refresh();
        Assert.False(manager.IsPlaying);

        _deck.Slot(0).PluginProviderId = null;
        _deck.Slot(0).PluginProviderId = "test.late";
        Assert.True(manager.IsPlaying);
    }

    // ───────── from one plugin to another ─────────

    [Fact]
    public async Task A_frame_of_the_plugin_before_is_not_kept_for_the_new_one()
    {
        Deck(layered: false, new FakeProvider("test.old", static () => Grey(50)));
        WallpaperSlot slot = _deck.Slot(0);
        slot.PluginProviderId = "test.old";
        PlaybackKey key = _deck.Resolver.Resolve(slot, _deck.Device.Geometry.PanelWidth, _deck.Device.Geometry.PanelHeight)!.Value;
        (IFrameStream stream, int fps) = _deck.Resolver.Create(key, null)!.Value;
        using WallpaperAnimationSource source = new(_deck.Device, _deck.Config, slot, static () => true, static _ => null, stream, fps, key);
        Assert.True(source.Start());
        _deck.Scheduler.Register(source);
        await Eventually(() => slot.VideoStill != null);

        // The source is still playing, as it is while a frame is on its way during the change.
        slot.PluginProviderId = "test.new";
        await Task.Delay(200);

        Assert.Null(slot.VideoStill);
        _deck.Scheduler.Unregister(source);
    }

    [Fact]
    public async Task The_picture_shown_until_the_plugin_has_drawn_is_not_taken_for_its_own()
    {
        FakeRenderer silent = Silent();
        Deck(layered: false, new FakeProvider("test.slow", () => silent));
        _deck.Slot(0).PluginProviderId = "test.slow";
        using WallpaperAnimationManager manager = Manager(_deck);
        manager.Start();

        await Eventually(() => silent.Rendered >= 5);

        Assert.Null(_deck.Slot(0).VideoStill);
    }

    // ───────── quitting ─────────

    [Fact]
    public async Task Shutting_a_device_down_stops_its_plugin()
    {
        FakeRenderer renderer = Grey(50);
        Deck(layered: false, new FakeProvider("test.snow", () => renderer));
        _deck.Slot(0).PluginProviderId = "test.snow";
        using WallpaperAnimationManager manager = Manager(_deck);
        manager.Start();
        await Eventually(() => renderer.Rendered > 0);

        Controller(manager).Shutdown();

        Assert.True(renderer.Stopped);
        Assert.False(manager.IsPlaying);
    }

    /// <summary>A controller around the manager, with services that do nothing and no device.</summary>
    private LoupedeckLiveSController Controller(IWallpaperAnimationManager manager)
    {
        ConstructorInfo constructor = typeof(LoupedeckLiveSController).GetConstructors().Single();
        MethodInfo nothing = typeof(Nothing).GetMethod(nameof(Nothing.But))!;
        object[] services = [.. constructor.GetParameters().Select(p =>
            p.ParameterType == typeof(IWallpaperAnimationManager) ? manager
            : p.ParameterType == typeof(LoupedeckConfig) ? _deck.Config
            : p.ParameterType.IsInterface
                ? nothing.MakeGenericMethod(p.ParameterType).Invoke(null, [Array.Empty<(string, object)>()])
                : null)];
        return (LoupedeckLiveSController)constructor.Invoke(services);
    }

    // ───────── sharing ─────────

    [Fact]
    public void An_exported_page_names_the_plugin_of_its_wallpaper()
    {
        LoadedPlugin weather = new()
        {
            Manifest = new PluginManifest { Id = "weather", Name = "Weather" },
            WallpaperProviders = [new FakeProvider("weather.sky")]
        };
        LoadedPlugin off = new() { Manifest = new PluginManifest { Id = "off", Name = "Off" } };

        Assert.Equal(["Weather"], Required("weather.sky"));
        // Switched off, so it has no providers now.
        Assert.Equal(["Off"], Required("off.sky"));
        Assert.Equal(["gone.sky"], Required("gone.sky"));
        Assert.Empty(Required(null));

        string[] Required(string provider)
        {
            TouchButtonPage page = new(1);
            page.MainWallpaper.PluginProviderId = provider;
            return [.. ProfilePackageService.CollectRequiredPlugins([weather, off], JObject.FromObject(page), []).Select(static p => p.Name)];
        }
    }
}
