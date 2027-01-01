using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Utils;
using SkiaSharp;

namespace LoupixDeck.Services.Animation;

/// <summary>
/// The still pictures of plugins' wallpapers that one dialog shows. The plugin may take its time to draw,
/// so a picture that is not there yet arrives later. For one thread, the one that made it.
/// </summary>
/// <param name="registry">Where the providers are, or null when there are none.</param>
/// <param name="arrived">Called when a picture has arrived.</param>
public sealed class PluginPosters(IWallpaperProviderRegistry registry, Action arrived) : IDisposable
{
    // Null for a picture that is on its way, or that the plugin did not draw.
    private readonly Dictionary<(string Id, int Width, int Height), SKBitmap> _posters = [];
    private readonly CancellationTokenSource _closed = new();

    /// <summary>The picture for the provider of a slot, or null when it has none, its plugin is missing or
    /// the picture is not there yet. It belongs to this object.</summary>
    public SKBitmap Get(WallpaperSlot slot, int width, int height)
    {
        if (_closed.IsCancellationRequested || slot is not { HasPlugin: true } ||
            registry?.Get(slot.PluginProviderId) is not { } provider)
            return null;

        (string, int, int) key = (provider.Id, width, height);
        if (_posters.TryGetValue(key, out SKBitmap poster))
            return poster;

        poster = CopyOfShownFrame(slot, width, height);
        _posters[key] = poster;
        if (poster == null)
            _ = Load(provider, key, width, height);
        return poster;
    }

    /// <summary>What the deck shows right now. A copy, because the next frame is written over it.</summary>
    private static SKBitmap CopyOfShownFrame(WallpaperSlot slot, int width, int height)
    {
        lock (SkiaRenderGate.Sync)
            return slot.VideoStill is { } still && still.Width == width && still.Height == height ? still.Copy() : null;
    }

    private async Task Load(IWallpaperProvider provider, (string, int, int) key, int width, int height)
    {
        SKBitmap poster = await PluginPosterFrame.RenderAsync(provider, width, height, _closed.Token);
        if (poster == null)
            return;

        if (_closed.IsCancellationRequested)
        {
            poster.Dispose();
            return;
        }

        _posters[key] = poster;
        arrived();
    }

    public void Dispose()
    {
        _closed.Cancel();
        foreach (SKBitmap poster in _posters.Values)
            poster?.Dispose();
        _posters.Clear();
    }
}
