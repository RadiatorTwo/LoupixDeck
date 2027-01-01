using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Animation;
using SkiaSharp;

namespace LoupixDeck.WallpaperProviderTests;

public class PluginPostersTests
{
    private const string Snow = "test.snow";

    private static WallpaperSlot Slot(string id = Snow) => new() { PluginProviderId = id };

    private static FakeRenderer White(int[] created)
    {
        Interlocked.Increment(ref created[0]);
        return new FakeRenderer
        {
            Rendering = static (call, buffer, _) =>
            {
                Array.Fill(buffer, (byte)255);
                return FullDisplayFrameResult.Frame(call);
            }
        };
    }

    [Fact]
    public async Task A_poster_arrives_later_and_is_kept()
    {
        int[] created = [0];
        TaskCompletionSource arrived = new();
        using PluginPosters posters = new(PluginsOnly.Registry(new FakeProvider(Snow, () => White(created))), arrived.SetResult);

        Assert.Null(posters.Get(Slot(), FakeRenderer.Width, FakeRenderer.Height));
        Assert.Null(posters.Get(Slot(), FakeRenderer.Width, FakeRenderer.Height));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));

        SKBitmap poster = posters.Get(Slot(), FakeRenderer.Width, FakeRenderer.Height);
        Assert.Equal(SKColors.White, poster.GetPixel(0, 0));
        Assert.Same(poster, posters.Get(Slot(), FakeRenderer.Width, FakeRenderer.Height));
        Assert.Equal(1, created[0]);
    }

    [Fact]
    public void The_frame_shown_on_the_deck_is_copied_at_once()
    {
        int[] created = [0];
        WallpaperSlot slot = Slot();
        slot.VideoStill = new SKBitmap(FakeRenderer.Width, FakeRenderer.Height);
        slot.VideoStill.Erase(SKColors.Red);
        using PluginPosters posters = new(PluginsOnly.Registry(new FakeProvider(Snow, () => White(created))), static () => { });

        SKBitmap poster = posters.Get(slot, FakeRenderer.Width, FakeRenderer.Height);

        Assert.NotSame(slot.VideoStill, poster);
        slot.VideoStill.Erase(SKColors.Blue);
        Assert.Equal(SKColors.Red, poster.GetPixel(0, 0));
        Assert.Equal(0, created[0]);
    }

    [Fact]
    public void A_slot_without_a_known_provider_has_no_poster()
    {
        using PluginPosters posters = new(PluginsOnly.Registry(), static () => Assert.Fail("raised"));

        Assert.Null(posters.Get(Slot(), 4, 2));
        Assert.Null(posters.Get(Slot(null), 4, 2));
        Assert.Null(posters.Get(null, 4, 2));
        using PluginPosters none = new(null, static () => { });
        Assert.Null(none.Get(Slot(), 4, 2));
    }

    [Fact]
    public async Task Nothing_arrives_after_disposing()
    {
        FakeRenderer renderer = new() { Rendering = static (_, _, _) => FullDisplayFrameResult.Skip() };
        PluginPosters posters = new(PluginsOnly.Registry(new FakeProvider(Snow, () => renderer)), static () => Assert.Fail("raised"));
        posters.Get(Slot(), FakeRenderer.Width, FakeRenderer.Height);
        await Playback.Eventually(() => renderer.Rendered > 0);

        posters.Dispose();

        await Playback.Eventually(() => renderer.Stopped);
        Assert.Null(posters.Get(Slot(), FakeRenderer.Width, FakeRenderer.Height));
    }
}
