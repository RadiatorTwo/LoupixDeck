using System.Reflection;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Plugins;

namespace LoupixDeck.WallpaperProviderTests;

internal sealed class FakeProvider(string id, Func<IFullDisplayRenderer> create = null) : IWallpaperProvider
{
    public string Id => id;
    public string Title => $"Title of {id}";
    public IFullDisplayRenderer CreateRenderer() => create != null ? create() : new FakeRenderer();
}

/// <summary>A plugin manager that has nothing but a list of plugins.</summary>
public class PluginsOnly : DispatchProxy
{
    public List<LoadedPlugin> Plugins { get; } = [];

    protected override object Invoke(MethodInfo targetMethod, object[] args) =>
        targetMethod?.Name == "get_Plugins" ? Plugins : throw new NotSupportedException(targetMethod?.Name);

    internal static WallpaperProviderRegistry Registry(params IWallpaperProvider[] providers) => Registry(out _, providers);

    internal static WallpaperProviderRegistry Registry(out PluginsOnly plugins, params IWallpaperProvider[] providers)
    {
        IPluginManager manager = Create<IPluginManager, PluginsOnly>();
        plugins = (PluginsOnly)(object)manager;
        plugins.Plugins.Add(new LoadedPlugin { Status = PluginLoadStatus.Loaded, WallpaperProviders = providers });
        WallpaperProviderRegistry registry = new(manager);
        registry.Rebuild();
        return registry;
    }
}
