using System.Diagnostics;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Animation;
using SkiaSharp;

namespace LoupixDeck.WallpaperProviderTests;

public class PluginPosterFrameTests
{
    private static Task<SKBitmap> Render(FakeRenderer renderer) =>
        PluginPosterFrame.RenderAsync(new FakeProvider("test.snow", () => renderer), FakeRenderer.Width, FakeRenderer.Height,
            CancellationToken.None);

    [Fact]
    public async Task Poster_is_the_first_drawn_frame_and_the_renderer_is_stopped()
    {
        FakeRenderer renderer = new()
        {
            Rendering = static (call, buffer, _) =>
            {
                if (call < 3)
                    return FullDisplayFrameResult.Skip();
                for (int i = 0; i < FakeRenderer.FrameBytes; i += 4)
                    (buffer[i], buffer[i + 1], buffer[i + 2], buffer[i + 3]) = (10, 20, 30, 255);
                return FullDisplayFrameResult.Frame(call);
            }
        };

        using SKBitmap poster = await Render(renderer);

        Assert.Equal((FakeRenderer.Width, FakeRenderer.Height), (poster.Width, poster.Height));
        Assert.Equal(new SKColor(30, 20, 10), poster.GetPixel(1, 1));
        Assert.True(renderer.Stopped);
    }

    [Fact]
    public async Task Poster_is_null_when_nothing_is_drawn_within_a_second()
    {
        FakeRenderer renderer = new() { Rendering = static (_, _, _) => FullDisplayFrameResult.Skip() };
        long start = Stopwatch.GetTimestamp();

        Assert.Null(await Render(renderer));

        Assert.InRange(Stopwatch.GetElapsedTime(start).TotalSeconds, 0.9, 2);
        Assert.True(renderer.Stopped);
    }

    [Fact]
    public async Task Poster_is_null_when_the_plugin_has_no_renderer() =>
        Assert.Null(await PluginPosterFrame.RenderAsync(
            new FakeProvider("test.snow", static () => throw new InvalidOperationException("no")), 4, 2, CancellationToken.None));
}
