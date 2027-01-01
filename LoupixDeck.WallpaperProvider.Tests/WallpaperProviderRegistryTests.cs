using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Plugins;

namespace LoupixDeck.WallpaperProviderTests;

public class WallpaperProviderRegistryTests
{
    [Fact]
    public void Provider_ids_are_found_case_insensitively()
    {
        FakeProvider snow = new("test.snow");
        WallpaperProviderRegistry registry = PluginsOnly.Registry(snow);

        Assert.Same(snow, registry.Get("TEST.Snow"));
        Assert.Null(registry.Get("test.rain"));
        Assert.Null(registry.Get(null));
    }

    [Fact]
    public void Duplicate_and_empty_ids_are_ignored()
    {
        FakeProvider first = new("test.snow");

        WallpaperProviderRegistry registry = PluginsOnly.Registry(first, new FakeProvider("Test.Snow"), new FakeProvider(" "), null);

        Assert.Equal<IWallpaperProvider>([first], registry.Providers);
    }

    [Fact]
    public void Plugins_that_are_not_loaded_contribute_nothing()
    {
        WallpaperProviderRegistry registry = PluginsOnly.Registry(out PluginsOnly plugins, new FakeProvider("test.snow"));
        plugins.Plugins[0].Status = PluginLoadStatus.Disabled;
        int changes = 0;
        registry.ProvidersChanged += () => changes++;

        registry.Rebuild();

        Assert.Empty(registry.Providers);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Clear_drops_every_provider_without_an_event()
    {
        WallpaperProviderRegistry registry = PluginsOnly.Registry(new FakeProvider("test.snow"));
        registry.ProvidersChanged += static () => Assert.Fail("raised");

        registry.Clear();

        Assert.Empty(registry.Providers);
        Assert.Null(registry.Get("test.snow"));
    }
}
