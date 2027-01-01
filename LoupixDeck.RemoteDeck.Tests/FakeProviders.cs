using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Plugins;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>A registry with fixed wallpaper providers, whose titles are their ids in capitals.</summary>
internal sealed class FakeProviders(params string[] ids) : IWallpaperProviderRegistry
{
    public IReadOnlyList<IWallpaperProvider> Providers { get; } = [.. ids.Select(static id => new Provider(id))];

    public IWallpaperProvider Get(string id) =>
        Providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public void Rebuild()
    {
    }

    public void Clear()
    {
    }

    public event Action ProvidersChanged
    {
        add { }
        remove { }
    }

    private sealed class Provider(string id) : IWallpaperProvider
    {
        public string Id => id;
        public string Title => id.ToUpperInvariant();
        public IFullDisplayRenderer CreateRenderer() => null;
    }
}
