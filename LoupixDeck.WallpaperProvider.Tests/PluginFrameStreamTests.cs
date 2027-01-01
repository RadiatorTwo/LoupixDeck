using System.Diagnostics;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Animation;

namespace LoupixDeck.WallpaperProviderTests;

public class PluginFrameStreamTests
{
    private static readonly byte[] Seed = Enumerable.Repeat((byte)200, FakeRenderer.FrameBytes).ToArray();

    private static PluginFrameStream Start(FakeRenderer renderer, byte[] firstFrame = null)
    {
        PluginFrameStream stream = new(renderer, FakeRenderer.Width, FakeRenderer.Height, 30, firstFrame ?? Seed);
        Assert.True(stream.Start());
        return stream;
    }

    private static Task<VideoFrame> Read(PluginFrameStream stream) => stream.ReadFreshestAsync(CancellationToken.None);

    /// <summary>Reads like the scheduler does until a frame fits. The caller releases that one.</summary>
    private static async Task<VideoFrame> ReadUntil(PluginFrameStream stream, Func<VideoFrame, bool> fits)
    {
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(2))
        {
            VideoFrame frame = await Read(stream);
            if (fits(frame))
                return frame;

            stream.Release(frame);
            await Task.Delay(5);
        }

        throw new TimeoutException("No such frame within two seconds.");
    }

    private static async Task Until(Func<bool> condition)
    {
        long start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            Assert.True(Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(2), "Not within two seconds.");
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task First_read_returns_the_first_frame_before_the_renderer_drew()
    {
        using ManualResetEventSlim go = new();
        using PluginFrameStream stream = Start(new FakeRenderer { Starting = _ => go.Wait() });

        VideoFrame frame = await Read(stream);

        Assert.True(frame.HasFrame);
        Assert.False(frame.Repeat);
        Assert.Equal(Seed, frame.Buffer);
        stream.Release(frame);
        go.Set();
    }

    [Fact]
    public async Task Without_a_first_frame_it_starts_opaque_black()
    {
        using PluginFrameStream stream = new(new FakeRenderer { Active = false }, FakeRenderer.Width, FakeRenderer.Height, 30, null);
        stream.Start();

        VideoFrame frame = await Read(stream);

        Assert.Equal(FakeRenderer.FrameBytes, frame.Buffer.Length);
        Assert.All(frame.Buffer.Chunk(4), static pixel => Assert.Equal([0, 0, 0, 255], pixel));
    }

    [Fact]
    public async Task The_renderer_gets_the_size_of_the_display()
    {
        FullDisplaySurface surface = default;
        FakeRenderer renderer = new() { Starting = s => surface = s };
        using PluginFrameStream stream = Start(renderer);

        stream.Release(await ReadUntil(stream, _ => renderer.Rendered > 0));

        Assert.Equal((FakeRenderer.Width, FakeRenderer.Height, FakeRenderer.Width * 4), (surface.Width, surface.Height, surface.Stride));
        Assert.Equal(FullDisplayPixelFormat.Bgra8888, surface.PixelFormat);
    }

    [Fact]
    public async Task A_drawn_frame_is_returned_by_a_later_read()
    {
        using PluginFrameStream stream = Start(new FakeRenderer());

        VideoFrame frame = await ReadUntil(stream, static f => f.Buffer[0] == 3);

        Assert.False(frame.Repeat);
        Assert.All(frame.Buffer, static b => Assert.Equal(3, b));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Skip_or_the_same_frame_number_returns_the_last_frame_as_repeat(bool skip)
    {
        FakeRenderer renderer = new()
        {
            Rendering = (call, buffer, _) =>
            {
                buffer.AsSpan(0, FakeRenderer.FrameBytes).Fill((byte)call);
                return call == 1 || !skip ? FullDisplayFrameResult.Frame(7) : FullDisplayFrameResult.Skip();
            }
        };
        using PluginFrameStream stream = Start(renderer);
        stream.Release(await ReadUntil(stream, static f => f.Buffer[0] == 1));

        stream.Release(await ReadUntil(stream, _ => renderer.Rendered >= 4));
        VideoFrame frame = await Read(stream);

        Assert.True(frame.Repeat);
        Assert.Equal(1, frame.Buffer[0]);
    }

    [Fact]
    public async Task Nothing_is_rendered_while_nobody_reads()
    {
        FakeRenderer renderer = new();
        using PluginFrameStream stream = Start(renderer);
        stream.Release(await ReadUntil(stream, _ => renderer.Rendered >= 2));
        await Task.Delay(50);
        int before = renderer.Rendered;

        await Task.Delay(200);

        Assert.Equal(before, renderer.Rendered);
    }

    [Fact]
    public async Task The_buffer_being_read_is_not_written_until_released()
    {
        FakeRenderer renderer = new();
        using PluginFrameStream stream = Start(renderer);
        VideoFrame held = await ReadUntil(stream, static f => f.Buffer[0] is > 0 and < 200);
        byte[] before = [.. held.Buffer];

        for (int i = 0; i < 3; i++)
        {
            int rendered = renderer.Rendered;
            stream.RequestNext();
            await Until(() => renderer.Rendered > rendered);
        }

        await Task.Delay(20);
        Assert.Equal(before, held.Buffer);
        stream.Release(held);
    }

    [Fact]
    public async Task Time_stands_still_while_nobody_reads()
    {
        List<(TimeSpan Elapsed, TimeSpan Delta)> times = [];
        FakeRenderer renderer = new()
        {
            Rendering = (call, _, context) =>
            {
                lock (times)
                    times.Add((context.Elapsed, context.Delta));
                return FullDisplayFrameResult.Frame(call);
            }
        };
        using PluginFrameStream stream = Start(renderer);
        stream.Release(await ReadUntil(stream, _ => renderer.Rendered >= 2));
        await Task.Delay(600);
        int before = renderer.Rendered;
        stream.Release(await ReadUntil(stream, _ => renderer.Rendered > before));

        lock (times)
        {
            Assert.All(times, static t => Assert.True(t.Delta <= TimeSpan.FromMilliseconds(250)));
            Assert.Equal(TimeSpan.FromMilliseconds(250), times.Max(static t => t.Delta));
            Assert.Equal(times.Aggregate(TimeSpan.Zero, static (sum, t) => sum + t.Delta), times[^1].Elapsed);
        }
    }

    [Fact]
    public async Task An_inactive_renderer_is_not_asked_for_frames()
    {
        FakeRenderer renderer = new() { Active = false };
        using PluginFrameStream stream = Start(renderer);
        for (int i = 0; i < 10; i++)
        {
            stream.Release(await Read(stream));
            await Task.Delay(10);
        }

        Assert.Equal(0, renderer.Rendered);

        renderer.Active = true;
        stream.Release(await ReadUntil(stream, static f => f.Buffer[0] == 1));
    }

    [Fact]
    public async Task After_the_final_frame_RenderFrame_is_not_called_again()
    {
        FakeRenderer renderer = new()
        {
            Rendering = static (_, buffer, _) =>
            {
                buffer.AsSpan(0, FakeRenderer.FrameBytes).Fill(9);
                return FullDisplayFrameResult.Final(1);
            }
        };
        using PluginFrameStream stream = Start(renderer);
        stream.Release(await ReadUntil(stream, static f => f.Buffer[0] == 9));

        for (int i = 0; i < 10; i++)
        {
            VideoFrame frame = await Read(stream);
            Assert.True(frame.Repeat);
            Assert.False(frame.Ended);
            stream.Release(frame);
            await Task.Delay(10);
        }

        Assert.Equal(1, renderer.Rendered);
    }

    [Fact]
    public async Task A_throwing_OnStart_ends_the_stream()
    {
        using PluginFrameStream stream = Start(new FakeRenderer { Starting = static _ => throw new InvalidOperationException("no") });

        Assert.True((await ReadUntil(stream, static f => f.Ended)).Ended);
    }

    [Fact]
    public async Task Two_failures_in_a_row_do_not_end_the_stream()
    {
        FakeRenderer renderer = new()
        {
            Rendering = static (call, buffer, _) =>
            {
                if (call % 3 != 0)
                    throw new InvalidOperationException("no");
                buffer.AsSpan(0, FakeRenderer.FrameBytes).Fill((byte)call);
                return FullDisplayFrameResult.Frame(call);
            }
        };
        using PluginFrameStream stream = Start(renderer);

        VideoFrame frame = await ReadUntil(stream, static f => f.Ended || f.Buffer[0] == 6);

        Assert.False(frame.Ended);
    }

    [Fact]
    public async Task Three_failures_in_a_row_end_the_stream()
    {
        FakeRenderer renderer = new() { Rendering = static (_, _, _) => throw new InvalidOperationException("no") };
        using PluginFrameStream stream = Start(renderer);

        await ReadUntil(stream, static f => f.Ended);

        Assert.Equal(3, renderer.Rendered);
        await Until(() => renderer.Stopped);
    }

    [Fact]
    public async Task OnStop_runs_on_the_render_thread_after_the_last_frame()
    {
        FakeRenderer renderer = new();
        PluginFrameStream stream = Start(renderer);
        stream.Release(await ReadUntil(stream, _ => renderer.Rendered >= 2));

        stream.Dispose();

        Assert.True(renderer.Stopped);
        Assert.Equal("start", renderer.Calls[0]);
        Assert.Equal("stop", renderer.Calls[^1]);
        Assert.Single(renderer.Threads.Distinct());
        Assert.False((await Read(stream)).HasFrame);
    }

    [Fact]
    public async Task Dispose_returns_while_RenderFrame_blocks()
    {
        using ManualResetEventSlim go = new();
        FakeRenderer renderer = new()
        {
            Rendering = (_, _, _) =>
            {
                go.Wait();
                return FullDisplayFrameResult.Skip();
            }
        };
        PluginFrameStream stream = Start(renderer);
        stream.Release(await ReadUntil(stream, _ => renderer.Rendered > 0));

        long start = Stopwatch.GetTimestamp();
        stream.Dispose();

        Assert.InRange(Stopwatch.GetElapsedTime(start).TotalSeconds, 0, 1.5);
        Assert.False(renderer.Stopped);
        go.Set();
        await Until(() => renderer.Stopped);
    }
}
