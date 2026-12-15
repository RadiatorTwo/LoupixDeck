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

    /// <summary>Keeps what a client would get.</summary>
    private sealed class FakeClient : IRemoteDeckSession
    {
        private readonly ConcurrentQueue<RemoteDeckMessage> _keys = new();
        private int _imageCount;

        public ConcurrentQueue<RemoteDeckMessage> Messages { get; } = new();

        /// <summary>The images the client still knows.</summary>
        public ConcurrentDictionary<string, byte[]> Images { get; } = new();

        /// <summary>How many images were sent.</summary>
        public int ImageCount => Volatile.Read(ref _imageCount);

        public bool HasKeys => !_keys.IsEmpty;

        public void Send(RemoteDeckMessage message)
        {
            Messages.Enqueue(message);
            if (message.Type == "keys")
            {
                Assert.All(message.Keys, key => Assert.Contains(key.Image, Images.Keys));
                _keys.Enqueue(message);
            }

            foreach (string id in message.Images ?? [])
                Assert.True(Images.TryRemove(id, out _));
        }

        public void SendImage(byte[] message)
        {
            Assert.Equal(1, message[0]);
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
