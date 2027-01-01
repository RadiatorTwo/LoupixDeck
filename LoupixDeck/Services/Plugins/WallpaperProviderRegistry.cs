using LoupixDeck.PluginSdk;

namespace LoupixDeck.Services.Plugins;

/// <summary>
/// Flat lookup of the <see cref="IWallpaperProvider"/>s contributed by all currently loaded
/// plugins. Rebuilt from <see cref="IPluginManager.Plugins"/> at startup and on every plugin
/// enable/disable/install/remove, so the wallpaper dialog and the playing wallpaper resolve a stable,
/// current snapshot. Mirrors <see cref="IScreensaverProviderRegistry"/>.
/// </summary>
public interface IWallpaperProviderRegistry
{
    /// <summary>Immutable snapshot of all available providers.</summary>
    IReadOnlyList<IWallpaperProvider> Providers { get; }

    /// <summary>Resolves a provider by its <see cref="IWallpaperProvider.Id"/>
    /// (case-insensitive), or null when no provider with that id is loaded.</summary>
    IWallpaperProvider Get(string id);

    /// <summary>Rebuilds the snapshot from the loaded plugins.</summary>
    void Rebuild();

    /// <summary>Drops every provider without raising <see cref="ProvidersChanged"/>, so nothing holds or
    /// starts one while its plugin is unloaded. <see cref="Rebuild"/> brings back the ones that remain.</summary>
    void Clear();

    /// <summary>Raised after <see cref="Rebuild"/> swaps in a new snapshot.</summary>
    event Action ProvidersChanged;
}

/// <inheritdoc cref="IWallpaperProviderRegistry"/>
public sealed class WallpaperProviderRegistry : IWallpaperProviderRegistry
{
    private readonly IPluginManager _pluginManager;

    // Copy-on-write snapshot, mirroring PluginManager: readers always see a
    // consistent, immutable list/map, never a torn mid-rebuild state.
    private volatile IReadOnlyList<IWallpaperProvider> _providers = Array.Empty<IWallpaperProvider>();
    private volatile Dictionary<string, IWallpaperProvider> _byId =
        new(StringComparer.OrdinalIgnoreCase);

    public WallpaperProviderRegistry(IPluginManager pluginManager) => _pluginManager = pluginManager;

    public IReadOnlyList<IWallpaperProvider> Providers => _providers;

    public event Action ProvidersChanged;

    public IWallpaperProvider Get(string id) =>
        !string.IsNullOrEmpty(id) && _byId.TryGetValue(id, out var provider) ? provider : null;

    public void Rebuild()
    {
        var list = new List<IWallpaperProvider>();
        var map = new Dictionary<string, IWallpaperProvider>(StringComparer.OrdinalIgnoreCase);

        foreach (var plugin in _pluginManager.Plugins.Where(p => p.Status == PluginLoadStatus.Loaded))
        {
            foreach (var provider in plugin.WallpaperProviders)
            {
                if (provider == null || string.IsNullOrWhiteSpace(provider.Id))
                    continue;

                if (!map.TryAdd(provider.Id, provider))
                {
                    Console.WriteLine(
                        $"WallpaperProviderRegistry: duplicate provider id '{provider.Id}' ignored.");
                    continue;
                }

                list.Add(provider);
            }
        }

        _providers = list;
        _byId = map;
        ProvidersChanged?.Invoke();
    }

    public void Clear()
    {
        _providers = Array.Empty<IWallpaperProvider>();
        _byId = new Dictionary<string, IWallpaperProvider>(StringComparer.OrdinalIgnoreCase);
    }
}
