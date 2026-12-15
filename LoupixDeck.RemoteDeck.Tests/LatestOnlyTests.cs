using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

public sealed class LatestOnlyTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task RequestsDuringARunLeadToOneMore()
    {
        using SemaphoreSlim started = new(0);
        using SemaphoreSlim finish = new(0);
        int runs = 0;
        int atOnce = 0;
        LatestOnly latest = new(async () =>
        {
            Assert.Equal(1, Interlocked.Increment(ref atOnce));
            Interlocked.Increment(ref runs);
            started.Release();
            await finish.WaitAsync();
            Interlocked.Decrement(ref atOnce);
        });

        latest.Request();
        Assert.True(await started.WaitAsync(Patience));
        for (int i = 0; i < 100; i++)
            latest.Request();
        finish.Release();
        Assert.True(await started.WaitAsync(Patience));
        finish.Release();
        Assert.False(await started.WaitAsync(TimeSpan.FromMilliseconds(300)));
        Assert.Equal(2, runs);

        latest.Request();
        Assert.True(await started.WaitAsync(Patience));
        finish.Release();
    }

    [Fact]
    public async Task FailedRunDoesNotStopLaterOnes()
    {
        using SemaphoreSlim ran = new(0);
        LatestOnly latest = new(() =>
        {
            ran.Release();
            throw new InvalidOperationException("broken plugin");
        });

        for (int i = 0; i < 3; i++)
        {
            latest.Request();
            Assert.True(await ran.WaitAsync(Patience));
        }
    }

    [Fact]
    public async Task RequestReturnsWhileTheWorkBlocks()
    {
        using ManualResetEventSlim block = new();
        LatestOnly latest = new(() =>
        {
            block.Wait(Patience);
            return Task.CompletedTask;
        });

        await Task.Run(latest.Request).WaitAsync(TimeSpan.FromSeconds(2));
        block.Set();
    }
}
