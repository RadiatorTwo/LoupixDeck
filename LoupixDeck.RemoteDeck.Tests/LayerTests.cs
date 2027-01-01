using System.Collections.Concurrent;
using Avalonia.Media;
using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Animation;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Utils;
using SkiaSharp;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>What LoupixDeck draws for a client that puts wallpaper, keys and cover together itself.</summary>
public sealed class LayerTests : IDisposable
{
    private const string Picture = "assets/halves.png";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly RemoteDeckLink _link = new("id", RemoteDeckShape.Default);
    private readonly LoupedeckConfig _config = new();
    private readonly Workspace _workspace = new();
    private readonly AnimationScheduler _scheduler = new();

    // Red on the left, blue on the right.
    private readonly SKBitmap _picture = new(200, 100);

    private WallpaperPlaybackResolver Resolver => new(new NoProviders(), _scheduler);

    private sealed class NoProviders : IWallpaperProviderRegistry
    {
        public IReadOnlyList<IWallpaperProvider> Providers => [];
        public IWallpaperProvider Get(string id) => null;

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
    }

    public LayerTests()
    {
        using (SKCanvas canvas = new(_picture))
        {
            canvas.Clear(SKColors.Blue);
            using SKPaint red = new() { Color = SKColors.Red };
            canvas.DrawRect(SKRect.Create(100, 100), red);
        }

        _picture.SetImmutable();
        BitmapHelper.AssetResolver = path => path == Picture ? _picture : null;

        Profile profile = new();
        profile.Workspaces.Add(_workspace);
        _config.Profiles.Add(profile);
        _config.ActiveProfileId = profile.Id;
        _config.ActiveWorkspaceId = _workspace.Id;
        for (int i = 0; i < 2; i++)
            _workspace.TouchButtonPages.Add(new TouchButtonPage(12) { Geometry = RemoteDeckShape.Default.Geometry });
        _workspace.CurrentTouchPageIndex = 0;
    }

    public void Dispose()
    {
        _scheduler.Dispose();
        BitmapHelper.AssetResolver = null;
    }

    private TouchButtonPage First => _workspace.TouchButtonPages[0];

    private static async Task Eventually(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(Patience);
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    private SKColor KeyBackground()
    {
        using SKBitmap key = BitmapHelper.RenderTouchButtonContent(new TouchButton(0), _config, 180, 180).Copy();
        return key.GetPixel(90, 90);
    }

    [Fact]
    public void KeysAreOnlyTransparentOnABackground()
    {
        _config.WallpaperIsLayer = true;
        Assert.Equal(255, KeyBackground().Alpha);

        First.MainWallpaper.AssetPath = Picture;
        Assert.Equal(0, KeyBackground().Alpha);
        First.MainWallpaper.Clear();
        First.LandscapeWallpaper.AssetPath = Picture;
        Assert.Equal(0, KeyBackground().Alpha);

        // The next page inherits it, unless that is switched off.
        _workspace.CurrentTouchPageIndex = 1;
        Assert.Equal(0, KeyBackground().Alpha);
        _config.InheritWallpaperFromPreviousPage = false;
        Assert.Equal(255, KeyBackground().Alpha);

        _config.WallpaperIsLayer = false;
        _workspace.CurrentTouchPageIndex = 0;
        Assert.Equal(255, KeyBackground().Alpha);
    }

    [Fact]
    public void GridKeepsTransparencyOnlyWithLayers()
    {
        RemoteDeckDevice device = new(_link);
        Assert.Equal(255, Corner());
        _link.Connect(new Client(), null, true);
        Assert.Equal(0, Corner());

        byte Corner()
        {
            using SKBitmap grid = BitmapHelper.ComposeTouchGrid(new SKBitmap[12], device);
            return grid.GetPixel(5, 5).Alpha;
        }
    }

    [Fact]
    public void WallpaperHasTheSizeAndSettingsOfItsSlot()
    {
        WallpaperSlot slot = new() { AssetPath = Picture, ScalingOption = BitmapHelper.ScalingOption.Stretch };
        using (SKBitmap plain = RemoteWallpaperRenderer.Render(slot, 1080, 2400))
        {
            Assert.Equal((1080, 2400), (plain.Width, plain.Height));
            Assert.Equal((SKColors.Red, SKColors.Blue), (plain.GetPixel(10, 1200), plain.GetPixel(1070, 1200)));
        }

        slot.Mirror = true;
        slot.Opacity = 0.5;
        using (SKBitmap dimmed = RemoteWallpaperRenderer.Render(slot, 1080, 2400))
        {
            SKColor left = dimmed.GetPixel(10, 1200);
            Assert.Equal((0, 255), (left.Red, left.Alpha));
            Assert.InRange(left.Blue, 126, 130);
        }

        // What the picture does not cover is black, and the slot keeps no picture of this size.
        slot.ScalingOption = BitmapHelper.ScalingOption.Fit;
        using (SKBitmap fitted = RemoteWallpaperRenderer.Render(slot, 1080, 2400))
            Assert.Equal(SKColors.Black, fitted.GetPixel(540, 10));
        Assert.Null(slot.Baked);

        slot.AssetPath = "assets/missing.png";
        Assert.Null(RemoteWallpaperRenderer.Render(slot, 1080, 2400));
        Assert.Null(RemoteWallpaperRenderer.Render(new WallpaperSlot(), 1080, 2400));
    }

    [Fact]
    public void LandscapeFallsBackToThePortraitPictureAndFillsTheScreen()
    {
        WallpaperSlot portrait = First.MainWallpaper;
        portrait.AssetPath = Picture;
        portrait.Scaling = 40;
        portrait.PositionX = 100;
        portrait.Opacity = 0.3;
        portrait.Mirror = true;

        Assert.Same(portrait, RemoteWallpaperRenderer.SlotFor(First, false));
        WallpaperSlot landscape = RemoteWallpaperRenderer.SlotFor(First, true);
        Assert.Equal((Picture, 100, 0, 0.3, true, BitmapHelper.ScalingOption.Fill),
            (landscape.AssetPath, landscape.Scaling, landscape.PositionX, landscape.Opacity, landscape.Mirror, landscape.ScalingOption));
        Assert.Equal(40, portrait.Scaling);

        First.LandscapeWallpaper.VideoPath = "clip.mp4";
        Assert.Same(First.LandscapeWallpaper, RemoteWallpaperRenderer.SlotFor(First, true));

        // A phone can follow a USB deck, whose landscape slot nobody sees there.
        First.Geometry = Registry.DeviceGeometry.Default;
        Assert.False(RemoteWallpaperRenderer.SlotFor(First, true).HasVideo);
    }

    [Fact]
    public void SameWallpaperHasTheSameId()
    {
        RemoteWallpaperRenderer renderer = new();
        WallpaperSlot slot = new() { AssetPath = Picture };
        EncodedWallpaper first = renderer.Get(slot, 270, 600);
        Assert.Same(first, renderer.Get(slot.Clone(), 270, 600));
        Assert.Equal(first.Id, new RemoteWallpaperRenderer().Get(slot, 270, 600).Id);
        slot.PositionY = 20;
        Assert.NotEqual(first.Id, renderer.Get(slot, 270, 600).Id);
        using SKBitmap decoded = SKBitmap.Decode(first.Webp);
        Assert.Equal((270, 600), (decoded.Width, decoded.Height));

        // A file that comes back later is not remembered as missing.
        slot.AssetPath = "assets/missing.png";
        Assert.Null(renderer.Get(slot, 270, 600));
        BitmapHelper.AssetResolver = _ => _picture;
        Assert.NotNull(renderer.Get(slot, 270, 600));
    }

    [Fact]
    public async Task BackgroundFollowsThePageAndTheDisplay()
    {
        RemoteDeckDevice device = new(_link);
        using RemoteBackground background = new(device, _config, _scheduler, static () => true, Resolver);
        First.MainWallpaper.Fill.Enabled = true;
        First.MainWallpaper.Fill.StartColor = First.MainWallpaper.Fill.EndColor = Colors.Red;
        Client client = new();
        _link.Connect(client, null, true);
        _link.Receive(client, new RemoteDeckMessage { Type = "screen", Width = 300, Height = 600 });
        background.Refresh();
        await Eventually(() => client.Of("wallpaper").Count == 1);
        Assert.NotNull(client.Of("wallpaper")[0].Portrait);
        Assert.NotNull(client.Of("wallpaper")[0].Landscape);
        _link.Receive(client, new RemoteDeckMessage { Type = "need", Images = [] });

        _config.InheritWallpaperFromPreviousPage = false;
        _workspace.CurrentTouchPageIndex = 1;
        background.Refresh();
        await Eventually(() => client.Of("wallpaper").Count == 2);
        Assert.Equal((null, null), (client.Of("wallpaper")[1].Portrait, client.Of("wallpaper")[1].Landscape));
    }

    [Fact]
    public void DeckWithoutOrientationsKeepsItsSettingsInLandscape()
    {
        First.Geometry = RemoteDeckShape.Default.Geometry with { HasOrientations = false };
        WallpaperSlot portrait = First.MainWallpaper;
        portrait.AssetPath = Picture;
        portrait.Scaling = 40;
        portrait.PositionX = 100;

        Assert.Same(portrait, RemoteWallpaperRenderer.SlotFor(First, true, deckHasOrientations: false));
        Assert.Same(portrait, RemoteWallpaperRenderer.SlotFor(First, false, deckHasOrientations: false));

        // A phone that follows the pages of such a deck still fills its landscape screen.
        Assert.Equal(BitmapHelper.ScalingOption.Fill, RemoteWallpaperRenderer.SlotFor(First, true, deckHasOrientations: true).ScalingOption);
    }

    [Fact]
    public async Task DeckWithoutOrientationsGetsOneWallpaperOfItsSize()
    {
        RemoteDeckLink link = new("id", RemoteDeckShape.Default, orientations: false);
        foreach (TouchButtonPage page in _workspace.TouchButtonPages)
            page.Geometry = link.Geometry;
        RemoteDeckDevice device = new(link);
        using RemoteBackground background = new(device, _config, _scheduler, static () => true, Resolver);
        // Fit leaves black bars, which the fallback of landscape would fill.
        First.MainWallpaper.AssetPath = Picture;
        First.MainWallpaper.ScalingOption = BitmapHelper.ScalingOption.Fit;
        Client client = new();
        link.Connect(client, null, true);
        link.Receive(client, new RemoteDeckMessage { Type = "screen", Width = 1300, Height = 700 });
        background.Refresh();

        await Eventually(() => client.Of("wallpaper").Count == 1);
        RemoteDeckMessage announced = client.Of("wallpaper")[0];
        Assert.Null(announced.Portrait);
        Assert.NotNull(announced.Landscape);

        link.Receive(client, new RemoteDeckMessage { Type = "need", Images = [announced.Landscape] });
        await Eventually(() => !client.WallpaperPieces.IsEmpty && client.WallpaperPieces.Sum(static piece => piece.Length - 17) ==
            (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(client.WallpaperPieces.First().AsSpan(9)));
        byte[] webp = [.. client.WallpaperPieces.SelectMany(static piece => piece[17..])];
        using SKBitmap decoded = SKBitmap.Decode(webp);
        Assert.Equal((1300, 700), (decoded.Width, decoded.Height));
        Assert.True(decoded.GetPixel(650, 5).Red < 20 && decoded.GetPixel(650, 5).Blue < 20);
        Assert.True(decoded.GetPixel(10, 350).Red > 200);
        link.Close();
    }

    [Fact]
    public async Task PageChangeIsSentAsOneSlide()
    {
        RemoteDeckDevice device = new(_link);
        Client client = new();
        _link.Connect(client, null, true);

        using SKBitmap key = new(180, 180);
        key.Erase(SKColors.Red);
        using SKBitmap grid = new(720, 540);
        grid.Erase(SKColors.Blue);

        device.BeginSlide(1);
        await device.DrawTouchSlot(0, key);
        await Task.Delay(150);
        Assert.Empty(client.Of("keys"));
        await device.DrawCenterGridRegion(grid);
        await Eventually(() => client.Of("keys").Count == 1);
        Assert.Equal((1, 12), (client.Of("keys")[0].Slide, client.Of("keys")[0].Keys.Count));
        device.EndSlide();

        // The page change came to nothing: what was drawn meanwhile still appears.
        device.BeginSlide(-1);
        await device.DrawTouchSlot(0, key);
        device.EndSlide();
        await Eventually(() => client.Of("keys").Count == 2);
        Assert.Null(client.Of("keys")[1].Slide);
    }

    [Fact]
    public async Task FramesCoverTheDisplayOnlyWithLayers()
    {
        RemoteDeckDevice device = new(_link);
        using (FullDisplayFrameWriter keys = new(device, layer: FrameLayer.Cover))
            Assert.Equal((false, 720, 540), (keys.IsLayer, keys.FrameWidth, keys.FrameHeight));

        Client client = new();
        _link.Connect(client, null, true);
        _link.Receive(client, new RemoteDeckMessage { Type = "screen", Width = 2400, Height = 1080 });
        using FullDisplayFrameWriter writer = new(device, layer: FrameLayer.Cover);
        Assert.Equal((true, 1, 1200, 540), (writer.IsLayer, writer.TargetCount, writer.FrameWidth, writer.FrameHeight));
        byte[] frame = new byte[writer.FrameBytes];
        Assert.True(await writer.PushAsync(frame, CancellationToken.None));
        await Eventually(() => client.Frames.Count == 1);
        using (SKBitmap decoded = SKBitmap.Decode(client.Frames.First()[10..]))
            Assert.Equal((1200, 540), (decoded.Width, decoded.Height));

        // One waits for the answer, and the next is not even made.
        Assert.True(await writer.PushAsync(frame, CancellationToken.None));
        Assert.False(await writer.PushAsync(frame, CancellationToken.None));

        // A plugin that takes the keys keeps them.
        using FullDisplayFrameWriter takeover = new(device);
        Assert.False(takeover.IsLayer);
    }

    [Fact]
    public async Task PluginFrameWaitsForTheDeck()
    {
        RemoteDeckDevice device = new(_link);
        Client client = new();
        _link.Connect(client, null, true);
        _link.Receive(client, new RemoteDeckMessage { Type = "screen", Width = 300, Height = 600 });

        // Draws three frames and then has nothing new.
        using PluginFullDisplayAnimationSource source = new(device, new ThreeFrames(), layer: FrameLayer.Cover);
        Assert.True(source.Start());
        for (int i = 0; i < 4; i++)
            await source.RenderFrameAsync(default);
        // The link sends from its own thread.
        await Eventually(() => !client.Frames.IsEmpty);
        Assert.Single(client.Frames);
        for (int n = 1; n <= 2; n++)
        {
            _link.Receive(client, new RemoteDeckMessage { Type = "frame", N = n });
            await Eventually(() => _link.TakesFrame(FrameLayer.Cover));
            await source.RenderFrameAsync(default);
            await Eventually(() => client.Frames.Count == n + 1);
        }

        using SKBitmap last = SKBitmap.Decode(client.Frames.Last()[10..]);
        Assert.InRange(last.GetPixel(100, 100).Red, 180, 220);
    }

    private sealed class ThreeFrames : PluginSdk.IFullDisplayRenderer
    {
        private int _drawn;

        public int TargetFps => 30;

        public bool IsActive => true;

        public void OnStart(PluginSdk.FullDisplaySurface surface)
        {
        }

        public void OnStop()
        {
        }

        public PluginSdk.FullDisplayFrameResult RenderFrame(byte[] buffer, in PluginSdk.FullDisplayFrameContext frame)
        {
            if (_drawn == 3)
                return PluginSdk.FullDisplayFrameResult.Skip();
            _drawn++;
            Array.Fill(buffer, (byte)(_drawn == 3 ? 200 : 50));
            return PluginSdk.FullDisplayFrameResult.Frame(_drawn);
        }
    }

    private sealed class Client : IRemoteDeckSession
    {
        private readonly ConcurrentQueue<RemoteDeckMessage> _messages = new();

        public ConcurrentQueue<byte[]> Frames { get; } = new();

        /// <summary>The pieces of wallpapers, in the order they were sent.</summary>
        public ConcurrentQueue<byte[]> WallpaperPieces { get; } = new();

        public List<RemoteDeckMessage> Of(string type) => [.. _messages.Where(m => m.Type == type)];

        public void Send(RemoteDeckMessage message, SendLane lane = SendLane.Keys) => _messages.Enqueue(message);

        public void SendBinary(byte[] message, SendLane lane = SendLane.Keys, Action sent = null)
        {
            if (message[0] == 3)
                Frames.Enqueue(message);
            else if (message[0] == 2)
                WallpaperPieces.Enqueue(message);
            // The link calls this inside its lock, and the callback takes it again.
            if (sent != null)
                _ = Task.Run(sent);
        }
    }
}
