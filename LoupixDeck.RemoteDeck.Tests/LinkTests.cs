using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using LoupixDeck.LoupedeckDevice;
using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Models.Converter;
using LoupixDeck.Services.RemoteDeck;
using SkiaSharp;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>The device class, its link and what a client gets, without a network.</summary>
public sealed class LinkTests
{
    private const int KeySize = 180;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly RemoteDeckLink _link = new("id", RemoteDeckShape.Default);
    private readonly FakeClient _client = new();

    private static SKBitmap Filled(SKColor color, int width = KeySize, int height = KeySize)
    {
        SKBitmap bitmap = new(width, height);
        bitmap.Erase(color);
        return bitmap;
    }

    private void Draw(int index, SKColor color, bool show = true)
    {
        using SKBitmap bitmap = Filled(color);
        _link.Screen.Write(index, bitmap, 0, 0);
        if (show) _link.Show();
    }

    private static async Task Eventually(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(Patience);
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    /// <summary>Waits until a batch could have been sent.</summary>
    private static Task Settle() => Task.Delay(200);

    [Fact]
    public async Task NewClientGetsLayoutAndAllKeys()
    {
        Draw(0, SKColors.Red);
        Draw(5, SKColors.Blue);
        _link.Connect(_client, null);

        RemoteDeckMessage keys = await _client.NextKeys();
        RemoteDeckMessage layout = _client.Messages.First();
        Assert.Equal("layout", layout.Type);
        Assert.Equal((4, 3, 2, 180), (layout.Columns, layout.Rows, layout.Dials, layout.KeySize));
        Assert.Equal(1, keys.N);
        Assert.Equal([0, 5], keys.Keys.Select(k => k.Index));
        Assert.Equal(2, _client.Images.Count);

        using SKBitmap red = SKBitmap.Decode(_client.Images[keys.Keys[0].Image]);
        Assert.Equal(KeySize, red.Width);
        Assert.InRange(red.GetPixel(90, 90).Red, 240, 255);
        Assert.InRange(red.GetPixel(90, 90).Blue, 0, 15);

        FakeClient next = new();
        _link.Connect(next, null);
        Assert.Equal(2, (await next.NextKeys()).Keys.Count);
        Assert.Equal(2, next.Images.Count);
    }

    [Fact]
    public async Task OnlyChangedKeysAreSentAndKnownImagesOnlyOnce()
    {
        _link.Connect(_client, null);
        Draw(0, SKColors.Red);
        _client.Answer(_link, await _client.NextKeys());

        Draw(0, SKColors.Red);
        await Settle();
        Assert.False(_client.HasKeys);

        Draw(0, SKColors.Blue);
        _client.Answer(_link, await _client.NextKeys());
        Draw(0, SKColors.Red, false);
        Draw(1, SKColors.Red);
        RemoteDeckMessage back = await _client.NextKeys();
        Assert.Equal([0, 1], back.Keys.Select(k => k.Index));
        Assert.Equal(2, _client.ImageCount);
    }

    [Fact]
    public async Task WrittenKeysWaitForShow()
    {
        _link.Connect(_client, null);
        Draw(0, SKColors.Red, false);
        Draw(1, SKColors.Blue, false);
        await Settle();
        Assert.False(_client.HasKeys);

        _link.Show();
        Assert.Equal(2, (await _client.NextKeys()).Keys.Count);
    }

    [Fact]
    public async Task SlowClientGetsOnlyTheNewestImage()
    {
        _link.Connect(_client, null);
        Draw(0, new SKColor(1, 0, 0));
        RemoteDeckMessage first = await _client.NextKeys();
        Draw(0, new SKColor(2, 0, 0));
        await _client.NextKeys();

        for (byte i = 3; i < 40; i++)
            Draw(0, new SKColor(i, 0, 0));
        await Settle();
        Assert.False(_client.HasKeys);

        // An answer to something that was never sent opens nothing.
        _link.Receive(_client, new RemoteDeckMessage { Type = "shown", N = 99 });
        await Settle();
        Assert.False(_client.HasKeys);

        _client.Answer(_link, first);
        RemoteDeckMessage last = await _client.NextKeys();
        Assert.Equal(3, last.N);
        using SKBitmap shown = SKBitmap.Decode(_client.Images[last.Keys.Single().Image]);
        Assert.InRange(shown.GetPixel(90, 90).Red, 36, 42);
        Assert.Equal(3, _client.ImageCount);
    }

    [Fact]
    public async Task OldImagesAreForgottenButNeverShownOnes()
    {
        _link.Connect(_client, 1);
        Draw(11, SKColors.White);
        RemoteDeckMessage first = await _client.NextKeys();
        _client.Answer(_link, first);
        for (byte i = 0; i < 80; i++)
        {
            Draw(0, new SKColor(i, 0, 100));
            _client.Answer(_link, await _client.NextKeys());
        }

        await Settle();
        Assert.Equal(RemoteDeckLink.MinImageCache, _client.Images.Count);
        Assert.Contains(first.Keys.Single().Image, _client.Images.Keys);
    }

    [Fact]
    public async Task PressesArriveInOrderAndAreReleasedWithTheConnection()
    {
        ConcurrentQueue<(int, bool)> events = new();
        _link.Key += (index, down) => events.Enqueue((index, down));
        _link.Connect(_client, null);

        foreach ((int index, bool down) in ((int, bool)[])[(3, true), (3, true), (4, false), (12, true), (-1, true), (7, true), (3, false)])
            _link.Receive(_client, new RemoteDeckMessage { Type = "key", Index = index, Down = down });
        _link.Receive(_client, new RemoteDeckMessage { Type = "key" });
        _link.Receive(new FakeClient(), new RemoteDeckMessage { Type = "key", Index = 1, Down = true });
        Assert.True(_link.Disconnect(_client));

        await Eventually(() => events.Count >= 4);
        await Settle();
        Assert.Equal([(3, true), (7, true), (3, false), (7, false)], events);
    }

    [Fact]
    public async Task DeckStaysForAWhileAfterTheConnectionDropped()
    {
        RemoteDeckLinks links = new(TimeSpan.FromMilliseconds(400), static _ => RemoteDeckShape.Default);
        links.Connect("a", _client, null);
        Assert.Equal(["a"], links.AttachedIds);

        // Back in time: the first drop must not detach it later.
        links.Disconnect("a", _client);
        FakeClient next = new();
        links.Connect("a", next, null);
        links.Disconnect("a", _client);
        await Task.Delay(700);
        Assert.Equal(["a"], links.AttachedIds);

        int changes = 0;
        links.AttachedChanged += () => Interlocked.Increment(ref changes);
        links.Disconnect("a", next);
        Assert.Equal(["a"], links.AttachedIds);
        await Eventually(() => links.AttachedIds.Count == 0 && changes == 1);

        links.Connect("a", next, null);
        links.Detach("a");
        Assert.Empty(links.AttachedIds);
    }

    [Fact]
    public async Task HeldKeyIsReleasedByANewShape()
    {
        RemoteDeckShape shape = RemoteDeckShape.Default;
        RemoteDeckLinks links = new(TimeSpan.FromMilliseconds(100), _ => shape);
        RemoteDeckLink old = links.Connect("a", _client, null);
        Assert.Same(old, links.Get("a"));
        ConcurrentQueue<(int, bool)> events = new();
        old.Key += (index, down) => events.Enqueue((index, down));
        old.Receive(_client, new RemoteDeckMessage { Type = "key", Index = 3, Down = true });

        shape = new RemoteDeckShape(2, 2, 0);
        links.Replace("a");
        await Eventually(() => events.Count == 2);
        Assert.Equal([(3, true), (3, false)], events);
        Assert.Empty(links.AttachedIds);

        // Nothing of the old client counts any more.
        old.Receive(_client, new RemoteDeckMessage { Type = "key", Index = 1, Down = true });
        int sent = _client.Messages.Count;
        old.SetBrightness(0.3);
        FakeClient next = new();
        RemoteDeckLink current = links.Connect("a", next, null);
        Assert.NotSame(old, current);
        Assert.Equal((2, 2, 0), (next.Messages.First().Columns, next.Messages.First().Rows, next.Messages.First().Dials));
        links.Disconnect("a", _client);
        await Task.Delay(300);
        Assert.Equal(["a"], links.AttachedIds);
        Assert.Equal(2, events.Count);
        Assert.Equal(sent, _client.Messages.Count);
    }

    [Fact]
    public async Task DeviceHasTheShapeOfItsLink()
    {
        RemoteDeckLink link = new("id", new RemoteDeckShape(8, 8, 5));
        RemoteDeckDevice device = new(link);
        Assert.Equal((8, 8, 64, 5), (device.Columns, device.Rows, device.TouchButtonCount, device.RotaryCount));

        TaskCompletionSource<int> touched = new();
        device.OnTouch += (_, e) => touched.TrySetResult(e.ChangedTouch.Target.Key);
        link.Connect(_client, null);
        link.Receive(_client, new RemoteDeckMessage { Type = "key", Index = 63, Down = true });
        Assert.Equal(63, await touched.Task.WaitAsync(Patience));
    }

    [Fact]
    public async Task DeviceDrawsIntoTheScreen()
    {
        RemoteDeckDevice device = new(_link);
        Assert.True(device.IsConnected);

        using (SKBitmap key = Filled(SKColors.Red))
            await device.DrawTouchSlot(2, key);
        Assert.Equal([2], Drawn());

        // A picture of the whole panel, as a screensaver draws it, is cut into keys.
        using (SKBitmap panel = Filled(SKColors.Black, 720, 540))
        {
            using (SKCanvas canvas = new(panel))
            using (SKPaint paint = new() { Color = SKColors.Lime })
                canvas.DrawRect(SKRect.Create(180, 360, 180, 180), paint);
            await device.DrawScreen("center", panel);
        }

        Assert.Equal(12, Drawn().Length);
        KeyImage[] shown = _link.Screen.Shown;
        using (SKBitmap green = SKBitmap.Decode(shown[9].Encode()))
            Assert.InRange(green.GetPixel(2, 2).Green, 240, 255);
        Assert.Single(shown.Where((_, i) => i != 9).Select(k => k.Id).Distinct());

        using (SKBitmap text = device.RenderTextButton("Page"))
            await device.DrawTextButton(0, text);
        Assert.NotEqual(shown[0].Id, _link.Screen.Shown[0].Id);

        // Written without showing, then shown together.
        using (SKBitmap key = Filled(SKColors.Yellow))
            await device.DrawTouchSlot(4, key, false);
        Assert.Equal(shown[4].Id, _link.Screen.Shown[4].Id);
        await device.ShowCenter();
        Assert.NotEqual(shown[4].Id, _link.Screen.Shown[4].Id);

        int[] Drawn() => [.. _link.Screen.Shown.Select((image, i) => image == null ? -1 : i).Where(i => i >= 0)];
    }

    [Fact]
    public async Task PressesBecomeTouches()
    {
        RemoteDeckDevice device = new(_link);
        ConcurrentQueue<(Constants.TouchEventType, int)> touches = new();
        device.OnTouch += (_, e) => touches.Enqueue((e.EventType, e.ChangedTouch.Target.Key));
        _link.Connect(_client, null);

        List<(Constants.TouchEventType, int)> expected = [];
        for (int i = 0; i < 12; i++)
        {
            _link.Receive(_client, new RemoteDeckMessage { Type = "key", Index = i, Down = true });
            expected.Add((Constants.TouchEventType.TOUCH_START, i));
        }

        _link.Disconnect(_client);
        await Eventually(() => touches.Count == 24);
        Assert.Equal(expected, touches.Take(12));
        Assert.Equal(Enumerable.Range(0, 12), touches.Skip(12).Select(t => t.Item2).Order());
        Assert.All(touches.Skip(12), t => Assert.Equal(Constants.TouchEventType.TOUCH_END, t.Item1));

        device.Close();
        _link.Connect(_client, null);
        _link.Receive(_client, new RemoteDeckMessage { Type = "key", Index = 0, Down = true });
        await Settle();
        Assert.Equal(24, touches.Count);
    }

    [Fact]
    public async Task OtherCommandsAreAcknowledged()
    {
        RemoteDeckDevice device = new(_link);
        await device.SetBrightness(0.5).WaitAsync(TimeSpan.FromSeconds(1));
        (byte[] serial, string version) = device.GetInfo();
        Assert.Equal("id", Encoding.ASCII.GetString(serial));
        Assert.Equal("1.0.0", version);

        device.Reconnect();
        Assert.True(device.IsConnected);
        device.Close();
        Assert.False(device.IsConnected);
    }

    [Fact]
    public async Task BrightnessIsSentOnChangeAndToANewClient()
    {
        RemoteDeckDevice device = new(_link);
        _link.Connect(_client, null);
        Assert.Equal(["layout"], _client.Messages.Select(m => m.Type));

        await device.SetBrightness(0.5);
        await device.SetBrightness(0.5);
        Assert.Equal(["layout", "brightness"], _client.Messages.Select(m => m.Type));
        Assert.Equal(0.5, _client.Messages.Last().Level);
        await device.SetBrightness(1.7);
        Assert.Equal(1, _client.Messages.Last().Level);

        // Switched off while the client is away.
        _link.Disconnect(_client);
        await device.SetBrightness(0);
        Assert.Equal(1, _client.Messages.Last().Level);
        FakeClient next = new();
        _link.Connect(next, null);
        Assert.Equal(["layout", "brightness"], next.Messages.Select(m => m.Type));
        Assert.Equal(0, next.Messages.Last().Level);
    }

    [Fact]
    public void VibrationReachesOnlyAConnectedClient()
    {
        RemoteDeckDevice device = new(_link);
        device.Vibrate(Constants.VibrationPattern.Short);
        _link.Connect(_client, null);
        Assert.Equal(["layout"], _client.Messages.Select(m => m.Type));

        device.Vibrate(Constants.VibrationPattern.Short);
        Assert.Equal("vibrate", _client.Messages.Last().Type);
        Assert.Equal([new VibrationStep(20, 1)], _client.Messages.Last().Steps);
        device.Vibrate(Constants.VibrationPattern.Off);
        Assert.Equal("vibrate", _client.Messages.Last().Type);
        Assert.Empty(_client.Messages.Last().Steps);
    }

    private static DialValue Dial(int index, double? value, string label = "Volume", string text = null) =>
        new(index, label, value, text);

    private static void Dial(RemoteDeckLink link, IRemoteDeckSession client, int index, int? turn = null, bool? down = null) =>
        link.Receive(client, new RemoteDeckMessage { Type = "dial", Index = index, Turn = turn, Down = down });

    private static List<RemoteDeckMessage> DialMessages(FakeClient client) => [.. client.Messages.Where(m => m.Type == "dials")];

    [Fact]
    public async Task OnlyChangedDialsAreSent()
    {
        _link.Connect(_client, null);
        _link.SetDials([Dial(0, 0.1), Dial(1, 0.5, "Light", "50%")]);
        await Eventually(() => DialMessages(_client).Count == 1);
        Assert.Equal([Dial(0, 0.1), Dial(1, 0.5, "Light", "50%")], DialMessages(_client)[0].Values);

        _link.SetDials([Dial(0, 0.2), Dial(1, 0.5, "Light", "50%")]);
        await Eventually(() => DialMessages(_client).Count == 2);
        Assert.Equal([Dial(0, 0.2)], DialMessages(_client)[1].Values);

        _link.SetDials([Dial(0, 0.2), Dial(1, 0.5, "Light", "50%"), Dial(2, 0.5), Dial(-1, 0.5)]);
        await Settle();
        Assert.Equal(2, DialMessages(_client).Count);

        FakeClient next = new();
        _link.Connect(next, null);
        await Eventually(() => DialMessages(next).Count == 1);
        Assert.Equal("layout", next.Messages.First().Type);
        Assert.Equal([Dial(0, 0.2), Dial(1, 0.5, "Light", "50%")], DialMessages(next)[0].Values);
    }

    [Fact]
    public async Task DialFloodIsLimited()
    {
        _link.Connect(_client, null);
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 1; i <= 500; i++)
        {
            _link.SetDials([Dial(0, i / 500.0)]);
            while (watch.Elapsed.TotalMilliseconds < i / 5.0)
                Thread.SpinWait(50);
        }

        await Settle();
        Assert.InRange(DialMessages(_client).Count, 1, 6);
        Assert.Equal(1, DialMessages(_client)[^1].Values.Single().Value);
    }

    [Fact]
    public async Task DialsWaitForASlowClient()
    {
        _link.Connect(_client, null);
        Draw(0, SKColors.Red);
        RemoteDeckMessage first = await _client.NextKeys();
        Draw(0, SKColors.Blue);
        await _client.NextKeys();

        _link.SetDials([Dial(0, 0.1)]);
        _link.SetDials([Dial(0, 0.2)]);
        await Settle();
        Assert.Empty(DialMessages(_client));

        _client.Answer(_link, first);
        await Eventually(() => DialMessages(_client).Count == 1);
        Assert.Equal(0.2, DialMessages(_client)[0].Values.Single().Value);
    }

    [Fact]
    public async Task OddValuesAreTamed()
    {
        RemoteDeckLink link = new("id", new RemoteDeckShape(1, 1, 5));
        link.Connect(_client, null);
        link.SetDials([Dial(0, double.NaN), Dial(1, double.PositiveInfinity), Dial(2, 1.7), Dial(3, -2), Dial(4, 0.5, null)]);
        await Eventually(() => DialMessages(_client).Count == 1);
        Assert.Equal([null, null, 1, 0, 0.5], DialMessages(_client)[0].Values.Select(d => d.Value));
        Assert.Equal("", DialMessages(_client)[0].Values[4].Label);
    }

    [Fact]
    public async Task TurnsArriveInOrder()
    {
        ConcurrentQueue<string> events = new();
        _link.Key += (index, down) => events.Enqueue($"key {index} {down}");
        _link.DialTurned += (index, steps) => events.Enqueue($"turn {index} {steps}");
        _link.DialPressed += (index, down) => events.Enqueue($"dial {index} {down}");
        _link.Connect(_client, null);

        Dial(_link, _client, 0, turn: 1);
        Dial(_link, _client, 0, turn: 1);
        _link.Receive(_client, new RemoteDeckMessage { Type = "key", Index = 1, Down = true });
        Dial(_link, _client, 1, turn: -100);
        foreach (int turn in (int[])[0, 101, -101, int.MinValue])
            Dial(_link, _client, 0, turn: turn);
        Dial(_link, _client, 2, turn: 1);
        Dial(_link, _client, -1, turn: 1);
        Dial(_link, _client, 2, down: true);
        Dial(_link, _client, 0);
        Dial(_link, _client, 1, down: false);
        Dial(_link, _client, 0, down: true);
        Dial(_link, _client, 0, turn: 100);
        Dial(_link, _client, 0, down: false);
        Dial(_link, new FakeClient(), 0, turn: 5);

        string[] expected = ["turn 0 1", "turn 0 1", "key 1 True", "turn 1 -100", "dial 0 True", "turn 0 100", "dial 0 False"];
        await Eventually(() => events.Count >= expected.Length);
        await Settle();
        Assert.Equal(expected, events);
    }

    [Fact]
    public async Task HeldDialIsReleased()
    {
        ConcurrentQueue<(int, bool)> events = new();
        _link.DialPressed += (index, down) => events.Enqueue((index, down));
        _link.Connect(_client, null);
        Dial(_link, _client, 1, down: true);
        Dial(_link, _client, 1, down: true);
        _link.Disconnect(_client);

        await Eventually(() => events.Count >= 2);
        await Settle();
        Assert.Equal([(1, true), (1, false)], events);
    }

    [Fact]
    public async Task DialsBecomeKnobs()
    {
        RemoteDeckLink link = new("id", new RemoteDeckShape(1, 1, 6));
        RemoteDeckDevice device = new(link);
        Assert.True(device.ShowsDialValues);
        ConcurrentQueue<(Constants.ButtonType, int)> turns = new();
        ConcurrentQueue<(Constants.ButtonType, Constants.ButtonEventType)> presses = new();
        device.OnRotate += (_, e) => turns.Enqueue((e.ButtonId, e.Delta));
        device.OnButton += (_, e) => presses.Enqueue((e.ButtonId, e.EventType));
        link.Connect(_client, null);
        for (int i = 0; i < 6; i++)
        {
            Dial(link, _client, i, turn: i - 10);
            Dial(link, _client, i, down: true);
            Dial(link, _client, i, down: false);
        }

        Constants.ButtonType[] knobs =
        [
            Constants.ButtonType.KNOB_TL, Constants.ButtonType.KNOB_CL, Constants.ButtonType.KNOB_BL,
            Constants.ButtonType.KNOB_TR, Constants.ButtonType.KNOB_CR, Constants.ButtonType.KNOB_BR
        ];
        await Eventually(() => presses.Count == 12);
        Assert.Equal(knobs.Select((knob, i) => (knob, i - 10)), turns);
        Assert.Equal(knobs.SelectMany(knob => ((Constants.ButtonType, Constants.ButtonEventType)[])
            [(knob, Constants.ButtonEventType.BUTTON_DOWN), (knob, Constants.ButtonEventType.BUTTON_UP)]), presses);

        device.SetDials([Dial(3, 0.5)]);
        await Eventually(() => DialMessages(_client).Count == 1);

        device.Close();
        Dial(link, _client, 0, turn: 1);
        Dial(link, _client, 0, down: true);
        await Settle();
        Assert.Equal((6, 12), (turns.Count, presses.Count));
    }

    [Fact]
    public void EveryEffectHasSteps()
    {
        Assert.Empty(RemoteVibration.Steps(Constants.VibrationPattern.Off));
        foreach (byte effect in VibrationPatternCatalog.All.Select(item => item.Value).Append((byte)0xfe))
        {
            IReadOnlyList<VibrationStep> steps = RemoteVibration.Steps(effect);
            Assert.InRange(steps.Count, 1, 32);
            Assert.InRange(steps.Sum(step => step.Ms), 1, 15_000);
            Assert.All(steps, step => Assert.True(step is { Ms: > 0, Strength: >= 0 and <= 1 }));
        }
    }

    private void Screen(IRemoteDeckSession client, int width = 1080, int height = 2400) =>
        _link.Receive(client, new RemoteDeckMessage { Type = "screen", Width = width, Height = height });

    private static EncodedWallpaper Picture(ulong id, int size = 70_000) =>
        new(id, [.. Enumerable.Range(0, size).Select(i => (byte)(i + (int)id))]);

    private static string Name(ulong id) => RemoteDeckProtocol.ImageId(id);

    private void SetWallpapers(EncodedWallpaper portrait, EncodedWallpaper landscape, RemoteDisplay? display = null) =>
        _link.SetWallpapers(new RemoteWallpapers(display ?? RemoteDisplay.Default, portrait, landscape));

    [Fact]
    public async Task ClientWithoutLayersGetsNoLayers()
    {
        SetWallpapers(Picture(1), Picture(2));
        _link.SetPages(3, 1);
        _link.SetFrame(FrameLayer.Cover, [1]);
        _link.Connect(_client, null);
        Draw(0, SKColors.Red, false);
        _link.Show(1);
        Screen(_client, 500, 900);

        Assert.Null((await _client.NextKeys()).Slide);
        await Settle();
        Assert.Equal(["layout", "keys"], _client.Messages.Select(m => m.Type));
        Assert.Empty(_client.Frames);
        Assert.False(_link.TakesFrame(FrameLayer.Cover));
        Assert.Equal(RemoteDisplay.Default, _link.Display);
    }

    [Fact]
    public async Task WallpapersAreSentOnceTheyAreNeeded()
    {
        SetWallpapers(Picture(1), Picture(2));
        _link.Connect(_client, null, true);
        await Settle();
        Assert.Empty(_client.Of("wallpaper"));

        Screen(_client);
        await Eventually(() => _client.Of("wallpaper").Count == 1);
        RemoteDeckMessage announced = _client.Of("wallpaper")[0];
        Assert.Equal((Name(1), Name(2)), (announced.Portrait, announced.Landscape));

        _link.Receive(_client, new RemoteDeckMessage { Type = "need", Images = [Name(2), "x"] });
        Assert.Equal([Name(2)], _client.Wallpapers.Keys);
        Assert.Equal(Picture(2).Webp, _client.Wallpapers[Name(2)]);

        // The client found its own copy damaged.
        _link.Receive(_client, new RemoteDeckMessage { Type = "need", Images = [Name(9), Name(1)] });
        Assert.Equal(Picture(1).Webp, _client.Wallpapers[Name(1)]);

        SetWallpapers(null, null);
        await Eventually(() => _client.Of("wallpaper").Count == 2);
        Assert.Equal((null, null), (_client.Of("wallpaper")[1].Portrait, _client.Of("wallpaper")[1].Landscape));
    }

    [Fact]
    public async Task NewClientLearnsThatThereIsNoWallpaper()
    {
        SetWallpapers(null, null);
        _link.Connect(_client, null, true);
        Screen(_client);
        await Eventually(() => _client.Of("wallpaper").Count == 1);
        _link.Receive(_client, new RemoteDeckMessage { Type = "need", Images = [] });
        SetWallpapers(null, null);
        await Settle();
        Assert.Single(_client.Of("wallpaper"));
    }

    [Fact]
    public async Task OnlyTheNewestWallpaperFollowsATransfer()
    {
        _client.HoldsWallpapers = true;
        _link.Connect(_client, null, true);
        Screen(_client);
        SetWallpapers(Picture(1), null);
        await Eventually(() => _client.Of("wallpaper").Count == 1);
        for (ulong i = 2; i < 20; i++)
            SetWallpapers(Picture(i), null);
        await Settle();
        Assert.Single(_client.Of("wallpaper"));

        _link.Receive(_client, new RemoteDeckMessage { Type = "need", Images = [Name(1)] });
        await Settle();
        Assert.Single(_client.Of("wallpaper"));
        _client.FinishWallpapers();
        await Eventually(() => _client.Of("wallpaper").Count == 2);
        Assert.Equal(Name(19), _client.Of("wallpaper")[1].Portrait);

        // Nothing missing: the next one needs no transfer.
        SetWallpapers(Picture(1), null);
        _link.Receive(_client, new RemoteDeckMessage { Type = "need", Images = [] });
        await Eventually(() => _client.Of("wallpaper").Count == 3);
        Assert.Single(_client.Wallpapers);
    }

    [Fact]
    public async Task WallpapersOfAnotherDisplaySizeWait()
    {
        int changes = 0;
        _link.DisplayChanged += () => Interlocked.Increment(ref changes);
        _link.Connect(_client, null, true);
        SetWallpapers(Picture(1), Picture(2));
        Screen(_client, 2000, 900);
        foreach ((int width, int height) in ((int, int)[])[(0, 900), (-5, 900), (900, 100_000), (239, 900)])
            Screen(_client, width, height);
        await Settle();
        Assert.Empty(_client.Of("wallpaper"));
        Assert.Equal((new RemoteDisplay(900, 2000), true, 1), (_link.Display, _link.IsLandscape, changes));

        SetWallpapers(Picture(3), null, _link.Display);
        await Eventually(() => _client.Of("wallpaper").Count == 1);
        Screen(_client, 900, 2000);
        await Eventually(() => changes == 2);
        Assert.False(_link.IsLandscape);
    }

    [Fact]
    public async Task OneFrameIsOnTheWayAndTheNewestFollows()
    {
        _link.Connect(_client, null, true);
        Assert.True(_link.TakesFrame(FrameLayer.Background));
        _link.SetFrame(FrameLayer.Background, [1]);
        await Eventually(() => _client.Frames.Count == 1);
        Assert.True(_link.TakesFrame(FrameLayer.Background));
        _link.SetFrame(FrameLayer.Background, [2]);
        Assert.False(_link.TakesFrame(FrameLayer.Background));
        _link.SetFrame(FrameLayer.Background, [3]);
        _link.SetFrame(FrameLayer.Cover, [4]);

        // Keys do not wait for frames.
        Draw(0, SKColors.Red);
        await _client.NextKeys();
        _link.Receive(_client, new RemoteDeckMessage { Type = "frame", N = 7 });
        await Settle();
        Assert.Single(_client.Frames);

        _link.Receive(_client, new RemoteDeckMessage { Type = "frame", N = 1 });
        await Eventually(() => _client.Frames.Count == 2);
        _link.Receive(_client, new RemoteDeckMessage { Type = "frame", N = 2 });
        await Eventually(() => _client.Frames.Count == 3);
        Assert.Equal([(0, 1, 1), (1, 2, 4), (0, 3, 3)], _client.Frames);

        // The end of a layer does not wait for an answer.
        _link.ClearFrame(FrameLayer.Cover);
        _link.ClearFrame(FrameLayer.Cover);
        await Eventually(() => _client.Of("clear").Count == 1);
        Assert.Equal("cover", _client.Of("clear")[0].Layer);

        // A new client gets what is still shown, and nothing about what is over.
        FakeClient next = new();
        _link.Connect(next, null, true);
        await Eventually(() => next.Frames.Count == 1);
        await Settle();
        Assert.Equal([(0, 1, 3)], next.Frames);
        Assert.Empty(next.Of("clear"));
    }

    [Fact]
    public async Task PagesAndTurns()
    {
        ConcurrentQueue<string> events = new();
        _link.PageTurned += turn => events.Enqueue($"page {turn}");
        _link.Woken += () => events.Enqueue("wake");
        _link.SetPages(1, 0);
        _link.Connect(_client, null, true);
        await Settle();
        Assert.Empty(_client.Of("pages"));

        _link.SetPages(4, 1);
        await Eventually(() => _client.Of("pages").Count == 1);
        _link.SetPages(0, 0);
        await Eventually(() => _client.Of("pages").Count == 2);
        Assert.Equal([(4, 1), (null, null)], _client.Of("pages").Select(m => (m.Count, m.Current)));

        foreach (int? turn in (int?[])[1, 2, 0, null, -1])
            _link.Receive(_client, new RemoteDeckMessage { Type = "page", Turn = turn });
        _link.Receive(_client, new RemoteDeckMessage { Type = "wake" });
        await Eventually(() => events.Count == 3);
        Assert.Equal(["page 1", "page -1", "wake"], events);
    }

    [Fact]
    public async Task PageChangeSlidesInOneBatch()
    {
        _link.Connect(_client, null, true);
        Draw(0, SKColors.Red);
        _client.Answer(_link, await _client.NextKeys());
        Draw(0, SKColors.Blue, false);
        Draw(3, SKColors.Blue, false);
        _link.Show(1);
        RemoteDeckMessage next = await _client.NextKeys();
        Assert.Equal((1, 2), (next.Slide, next.Keys.Count));
        _client.Answer(_link, next);

        // Both pages look the same, and the user still sees that the page changed.
        _link.Show(-1);
        RemoteDeckMessage same = await _client.NextKeys();
        Assert.Equal((-1, 0), (same.Slide, same.Keys.Count));
        _client.Answer(_link, same);

        Draw(0, SKColors.Red);
        Assert.Null((await _client.NextKeys()).Slide);
    }

    [Fact]
    public async Task AnotherVersionOfTheClientIsNoticed()
    {
        int changes = 0;
        _link.LayersChanged += () => Interlocked.Increment(ref changes);
        _link.Connect(_client, null, true);
        FakeClient same = new();
        _link.Connect(same, null, true);
        _link.Disconnect(same);
        await Settle();
        Assert.Equal((1, true), (changes, _link.Layered));
        _link.Connect(_client, null);
        await Eventually(() => changes == 2);
        Assert.False(_link.Layered);
    }

    [Fact]
    public async Task KeysOvertakeFramesAndWallpapers()
    {
        SendQueue queue = new();
        Outgoing[] messages = [.. Enumerable.Range(0, 7).Select(i => new Outgoing([(byte)i], default, null))];
        queue.Add(messages[0], SendLane.Wallpapers);
        queue.Add(messages[1], SendLane.Wallpapers);
        queue.Add(messages[2], SendLane.Frames);
        queue.Add(messages[3], SendLane.Keys);
        queue.Add(messages[4], SendLane.Keys);
        Assert.Equal([3, 4, 2, 0], await Take(4));

        queue.Add(messages[5], SendLane.Keys);
        queue.Complete();
        queue.Add(messages[6], SendLane.Keys);
        Assert.Equal([5], await Take(1));
        Assert.Null(await queue.TakeAsync(CancellationToken.None).WaitAsync(Patience));

        async Task<List<int>> Take(int count)
        {
            List<int> taken = [];
            while (count-- > 0)
                taken.Add((await queue.TakeAsync(CancellationToken.None)).Data[0]);
            return taken;
        }
    }

    [Fact]
    public void FramesKeepTheShapeOfTheDisplay()
    {
        Assert.Equal((540, 1200), RemoteDisplay.Default.FrameSize(false));
        Assert.Equal((1200, 540), RemoteDisplay.Default.FrameSize(true));
        Assert.Equal((2400, 1080), RemoteDisplay.Default.Size(true));
        Assert.Equal((320, 480), new RemoteDisplay(321, 481).FrameSize(false));
        Assert.Null(RemoteDisplay.From(1080, null));
    }

    /// <summary>Keeps what a client would get.</summary>
    private sealed class FakeClient : IRemoteDeckSession
    {
        private readonly ConcurrentQueue<RemoteDeckMessage> _keys = new();
        private readonly ConcurrentQueue<Action> _unsent = new();
        private int _imageCount;

        public ConcurrentQueue<RemoteDeckMessage> Messages { get; } = new();

        /// <summary>The images the client still knows.</summary>
        public ConcurrentDictionary<string, byte[]> Images { get; } = new();

        /// <summary>How many images were sent.</summary>
        public int ImageCount => Volatile.Read(ref _imageCount);

        public bool HasKeys => !_keys.IsEmpty;

        /// <summary>Frames in order, as layer, number and content.</summary>
        public ConcurrentQueue<(int Layer, int Number, int Content)> Frames { get; } = new();

        /// <summary>Received bytes of wallpapers by id.</summary>
        public ConcurrentDictionary<string, List<byte>> Wallpapers { get; } = new();

        /// <summary>Lets wallpapers wait until <see cref="FinishWallpapers"/>.</summary>
        public bool HoldsWallpapers { get; set; }

        public List<RemoteDeckMessage> Of(string type) => [.. Messages.Where(m => m.Type == type)];

        public void FinishWallpapers()
        {
            while (_unsent.TryDequeue(out Action sent))
                sent();
        }

        public void Send(RemoteDeckMessage message, SendLane lane = SendLane.Keys)
        {
            Assert.Equal(message.Type == "clear" ? SendLane.Frames : SendLane.Keys, lane);
            Messages.Enqueue(message);
            if (message.Type == "keys")
            {
                Assert.All(message.Keys, key => Assert.Contains(key.Image, Images.Keys));
                _keys.Enqueue(message);
            }

            foreach (string id in message.Images ?? [])
                Assert.True(Images.TryRemove(id, out _));
        }

        public void SendBinary(byte[] message, SendLane lane = SendLane.Keys, Action sent = null)
        {
            if (message[0] == 2)
            {
                Assert.Equal(SendLane.Wallpapers, lane);
                List<byte> received = Wallpapers.GetOrAdd(Convert.ToHexStringLower(message.AsSpan(1, 8)), static _ => []);
                int offset = BinaryPrimitives.ReadInt32BigEndian(message.AsSpan(13));
                if (offset == 0) received.Clear();
                Assert.Equal(received.Count, offset);
                received.AddRange(message[17..]);
                if (sent == null) return;
                Assert.Equal(BinaryPrimitives.ReadInt32BigEndian(message.AsSpan(9)), received.Count);
                if (HoldsWallpapers) _unsent.Enqueue(sent);
                else _ = Task.Run(sent);
                return;
            }

            if (message[0] == 3)
            {
                Assert.Equal(SendLane.Frames, lane);
                Frames.Enqueue((message[1], (int)BinaryPrimitives.ReadInt64BigEndian(message.AsSpan(2)), message[10]));
                return;
            }

            Assert.Equal((1, SendLane.Keys), (message[0], lane));
            Interlocked.Increment(ref _imageCount);
            Images[Convert.ToHexStringLower(message.AsSpan(1, 8))] = message[9..];
        }

        public async Task<RemoteDeckMessage> NextKeys()
        {
            RemoteDeckMessage message = null;
            await Eventually(() => _keys.TryDequeue(out message));
            return message;
        }

        public void Answer(RemoteDeckLink link, RemoteDeckMessage keys) =>
            link.Receive(this, new RemoteDeckMessage { Type = "shown", N = keys.N });
    }
}
