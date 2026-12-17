using System.Collections.Concurrent;
using LoupixDeck.Services.RemoteDeck;
using SkiaSharp;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>The client of a desktop deck with layers: its size, wallpaper, moving content and pages.</summary>
public sealed class DesktopDeckLayerTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly RemoteDeckLink _link = new("id", RemoteDeckShape.Default, orientations: false);
    private readonly DesktopDeckClient _client;

    public DesktopDeckLayerTests()
    {
        _client = new DesktopDeckClient(_link);
        _link.Connect(_client, DesktopDeckClient.ImageCache, layered: true);
    }

    public void Dispose()
    {
        _client.Dispose();
        _link.Close();
    }

    private static async Task Eventually(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(Patience);
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    private static EncodedWallpaper Wallpaper(ulong id, int size)
    {
        byte[] bytes = new byte[size];
        new Random((int)id).NextBytes(bytes);
        return new EncodedWallpaper(id, bytes);
    }

    private async Task Landscape()
    {
        _client.ReportScreen(1300, 700);
        await Eventually(() => _link.Display == new RemoteDisplay(700, 1300));
    }

    [Fact]
    public async Task ReportsItsScreen()
    {
        _client.ReportScreen(1300, 700);
        await Eventually(() => _link.Display == new RemoteDisplay(700, 1300) && _link.IsLandscape);

        _client.ReportScreen(500, 900);
        await Eventually(() => _link.Display == new RemoteDisplay(500, 900) && !_link.IsLandscape);

        _client.ReportScreen(100, 9000);
        await Eventually(() => _link.Display == new RemoteDisplay(240, 8192));
    }

    [Fact]
    public async Task ShowsTheWallpaperOfItsOrientation()
    {
        await Landscape();
        EncodedWallpaper portrait = Wallpaper(1, 10);
        EncodedWallpaper landscape = Wallpaper(2, 100_000);

        _link.SetWallpapers(new RemoteWallpapers(_link.Display, portrait, landscape));

        await Eventually(() => _client.Wallpaper?.SequenceEqual(landscape.Webp) == true);
    }

    [Fact]
    public async Task NoWallpaperShowsNone()
    {
        await Landscape();
        _link.SetWallpapers(new RemoteWallpapers(_link.Display, null, Wallpaper(2, 1000)));
        await Eventually(() => _client.Wallpaper != null);

        _link.SetWallpapers(new RemoteWallpapers(_link.Display, null, null));

        await Eventually(() => _client.Wallpaper == null);
    }

    [Fact]
    public async Task PieceAtZeroStartsOver()
    {
        // Fed straight to the client, which here plays the connection.
        _client.ReportScreen(1300, 700);
        EncodedWallpaper wallpaper = Wallpaper(7, 50_000);
        _client.Send(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Wallpaper, Landscape = RemoteDeckProtocol.ImageId(7) });
        _client.SendBinary(RemoteDeckProtocol.WriteWallpaper(7, wallpaper.Webp, 0, 32768));
        await Task.Delay(100);
        Assert.Null(_client.Wallpaper);

        _client.SendBinary(RemoteDeckProtocol.WriteWallpaper(7, wallpaper.Webp, 0, 32768));
        _client.SendBinary(RemoteDeckProtocol.WriteWallpaper(7, wallpaper.Webp, 32768, 50_000 - 32768));

        await Eventually(() => _client.Wallpaper?.SequenceEqual(wallpaper.Webp) == true);
    }

    [Fact]
    public async Task FramesAreShownAnsweredAndCleared()
    {
        await Landscape();
        byte[] first = [1, 2, 3];
        byte[] second = [4, 5, 6];

        _link.SetFrame(FrameLayer.Cover, first);
        await Eventually(() => _client.FrameOf(FrameLayer.Cover)?.SequenceEqual(first) == true);

        // Only sent once the first one was answered.
        _link.SetFrame(FrameLayer.Cover, second);
        await Eventually(() => _client.FrameOf(FrameLayer.Cover)?.SequenceEqual(second) == true);

        _link.ClearFrame(FrameLayer.Cover);
        await Eventually(() => _client.FrameOf(FrameLayer.Cover) == null);
        Assert.Null(_client.FrameOf(FrameLayer.Background));
    }

    [Fact]
    public async Task PagesAndSlideArrive()
    {
        _link.SetPages(3, 1);
        await Eventually(() => (_client.PageCount, _client.CurrentPage) == (3, 1));

        _link.SetPages(1, 0);
        await Eventually(() => _client.PageCount == 0);

        using SKBitmap key = new(180, 180);
        key.Erase(SKColors.Red);
        _link.Screen.Write(0, key, 0, 0);
        _link.Show(1);
        await Eventually(() => _client.Slide == (1, 1));
    }

    [Fact]
    public async Task TurnsAndWakesReachTheLink()
    {
        ConcurrentQueue<int> turns = new();
        int woken = 0;
        _link.PageTurned += turns.Enqueue;
        _link.Woken += () => Interlocked.Increment(ref woken);

        _client.TurnPage(1);
        _client.TurnPage(5);
        _client.Wake();

        await Eventually(() => Volatile.Read(ref woken) == 1);
        await Task.Delay(100);
        Assert.Equal([1], turns);
    }
}
