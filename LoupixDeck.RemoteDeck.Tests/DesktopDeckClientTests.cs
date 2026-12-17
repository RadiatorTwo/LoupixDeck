using System.Collections.Concurrent;
using LoupixDeck.Services.RemoteDeck;
using SkiaSharp;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>The client of a desktop deck against a real link, without a network.</summary>
public sealed class DesktopDeckClientTests : IDisposable
{
    private const int KeySize = 180;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly RemoteDeckLink _link = new("id", RemoteDeckShape.Default);
    private readonly DesktopDeckClient _client;

    public DesktopDeckClientTests() => _client = new DesktopDeckClient(_link);

    public void Dispose()
    {
        _client.Dispose();
        _link.Close();
    }

    private void Draw(int index, SKColor color)
    {
        using SKBitmap bitmap = new(KeySize, KeySize);
        bitmap.Erase(color);
        _link.Screen.Write(index, bitmap, 0, 0);
        _link.Show();
    }

    private static async Task Eventually(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(Patience);
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    private SKColor ColorOf(int key)
    {
        byte[] webp = _client.ImageOf(key);
        if (webp == null)
            return SKColors.Empty;
        using SKBitmap bitmap = SKBitmap.Decode(webp);
        return bitmap.GetPixel(KeySize / 2, KeySize / 2);
    }

    private static bool IsRed(SKColor color) => color.Red >= 240 && color.Blue <= 15;

    private static bool IsBlue(SKColor color) => color.Blue >= 240 && color.Red <= 15;

    [Fact]
    public async Task ShowsDrawnKeys()
    {
        Draw(0, SKColors.Red);
        _link.Connect(_client, 256);

        await Eventually(() => _client.ImageOf(0) != null);
        Assert.True(IsRed(ColorOf(0)));
        Assert.Null(_client.ImageOf(1));
        Assert.Equal((4, 3, 2), (_client.Columns, _client.Rows, _client.Dials));
    }

    [Fact]
    public async Task RaisesChangedForNewKeys()
    {
        int changes = 0;
        _client.Changed += () => Interlocked.Increment(ref changes);
        _link.Connect(_client, 256);

        Draw(3, SKColors.Red);

        await Eventually(() => Volatile.Read(ref changes) > 0 && _client.ImageOf(3) != null);
    }

    [Fact]
    public async Task AnswersBatchesSoLaterDrawingArrives()
    {
        _link.Connect(_client, 256);
        Draw(0, SKColors.Red);
        await Eventually(() => IsRed(ColorOf(0)));

        // Without answers the link stops after two batches.
        foreach (SKColor color in new[] { SKColors.Green, SKColors.White, SKColors.Yellow, SKColors.Blue })
        {
            Draw(0, color);
            await Task.Delay(60);
        }

        await Eventually(() => IsBlue(ColorOf(0)));
    }

    [Fact]
    public async Task PressRaisesKeyOnLink()
    {
        ConcurrentQueue<(int, bool)> keys = new();
        _link.Key += (index, down) => keys.Enqueue((index, down));
        _link.Connect(_client, 256);

        _client.Press(5, true);
        _client.Press(5, false);

        await Eventually(() => keys.Count == 2);
        Assert.Equal([(5, true), (5, false)], keys);
    }

    [Fact]
    public async Task TurnAndDialPressReachLink()
    {
        ConcurrentQueue<string> events = new();
        _link.DialTurned += (index, steps) => events.Enqueue($"turn {index} {steps}");
        _link.DialPressed += (index, down) => events.Enqueue($"press {index} {down}");
        _link.Connect(_client, 256);

        _client.Turn(1, -3);
        _client.PressDial(0, true);
        _client.PressDial(0, false);

        await Eventually(() => events.Count == 3);
        Assert.Equal(["turn 1 -3", "press 0 True", "press 0 False"], events);
    }

    [Fact]
    public async Task ShowsDialValuesAndBrightness()
    {
        _link.Connect(_client, 256);
        Assert.Equal(1, _client.Brightness);

        _link.SetDials([new DialValue(1, "Vol", 0.5, "50%")]);
        _link.SetBrightness(0.3);

        await Eventually(() => _client.DialOf(1)?.Text == "50%" && _client.Brightness == 0.3);
        Assert.Equal("Vol", _client.DialOf(1).Label);
        Assert.Null(_client.DialOf(0));
    }

    [Fact]
    public async Task InputAfterDisposeIsIgnored()
    {
        ConcurrentQueue<int> keys = new();
        _link.Key += (index, _) => keys.Enqueue(index);
        _link.Connect(_client, 256);

        _client.Dispose();
        _client.Press(2, true);

        await Task.Delay(200);
        Assert.Empty(keys);
    }
}
