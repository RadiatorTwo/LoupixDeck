using System.Globalization;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>A plugin that takes long to report a value holds back no other plugin and no label.</summary>
public sealed class DialValueReaderTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly ManualResetEventSlim _block = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<int, DialValue> _shown = [];
    private readonly DialValueReader _reader;

    public DialValueReaderTests() => _reader = new DialValueReader(dials =>
    {
        lock (_gate)
        {
            foreach (DialValue dial in dials)
                _shown[dial.Index] = dial;
        }
    });

    public void Dispose() => _block.Set();

    private static AdjustmentValue? Value(double value) => new AdjustmentValue(value, value.ToString(CultureInfo.InvariantCulture));

    private AdjustmentValue? Slow(double value)
    {
        _block.Wait(Patience);
        return Value(value);
    }

    private DialValue Shown(int index)
    {
        lock (_gate)
            return _shown.GetValueOrDefault(index);
    }

    private async Task WaitForValue(int index, double? value)
    {
        using CancellationTokenSource patience = new(Patience);
        while (Shown(index)?.Value != value)
            await Task.Delay(5, patience.Token);
    }

    [Fact]
    public async Task SlowPluginHoldsBackOnlyItsOwnValues()
    {
        _reader.Show([
            new DialSource("a", "Slow", "slow", () => Slow(0.1)),
            new DialSource("b", "Fast", "fast", () => Value(0.2)),
            new DialSource("c", "Plain", null, null)
        ]);

        Assert.Equal(["Slow", "Fast", "Plain"], Enumerable.Range(0, 3).Select(i => Shown(i).Label));
        await WaitForValue(1, 0.2);
        Assert.Null(Shown(0).Value);
        _block.Set();
        await WaitForValue(0, 0.1);
    }

    [Fact]
    public async Task OnePluginIsNeverAskedTwiceAtOnce()
    {
        int atOnce = 0;
        int most = 0;
        AdjustmentValue? Read()
        {
            most = Math.Max(most, Interlocked.Increment(ref atOnce));
            Thread.Sleep(10);
            Interlocked.Decrement(ref atOnce);
            return Value(0.5);
        }

        DialSource[] dials = [.. Enumerable.Range(0, 4).Select(i => new DialSource($"dial{i}", "", "plugin", Read))];
        for (int i = 0; i < 5; i++)
            _reader.Show(dials);
        for (int i = 0; i < dials.Length; i++)
            await WaitForValue(i, 0.5);
        Assert.Equal(1, most);
    }

    [Fact]
    public async Task LateValueDoesNotReachAnotherDial()
    {
        using ManualResetEventSlim reading = new();
        _reader.Show([new DialSource("a", "A", "slow", () => { reading.Set(); return Slow(0.1); })]);
        Assert.True(reading.Wait(Patience));
        _reader.Show([new DialSource("b", "B", "fast", () => Value(0.2))]);
        await WaitForValue(0, 0.2);

        // The second dial of the slow plugin is read after the late value has arrived.
        _reader.Show([
            new DialSource("b", "B", "fast", () => Value(0.2)),
            new DialSource("c", "C", "slow", () => Value(0.3))
        ]);
        _block.Set();
        await WaitForValue(1, 0.3);
        Assert.Equal(new DialValue(0, "B", 0.2, "0.2"), Shown(0));
    }

    [Fact]
    public async Task DialKeepsItsValueUntilTheNextOneIsRead()
    {
        _reader.Show([new DialSource("a", "Old", "plugin", () => Value(0.1))]);
        await WaitForValue(0, 0.1);
        _reader.Show([new DialSource("a", "New", "plugin", () => Slow(0.2))]);
        Assert.Equal(new DialValue(0, "New", 0.1, "0.1"), Shown(0));
        _block.Set();
        await WaitForValue(0, 0.2);

        _reader.Show([new DialSource("a", "New", null, null)]);
        Assert.Null(Shown(0).Value);
    }

    [Fact]
    public async Task FailedReadShowsNoValueAndStopsNothing()
    {
        _reader.Show([
            new DialSource("a", "A", "plugin", () => throw new InvalidOperationException("broken plugin")),
            new DialSource("b", "B", "plugin", () => Value(0.4))
        ]);
        await WaitForValue(1, 0.4);
        Assert.Equal(new DialValue(0, "A", null, null), Shown(0));
    }
}
