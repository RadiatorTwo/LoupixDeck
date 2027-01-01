using LoupixDeck.Models;
using LoupixDeck.Services.Animation;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Utils;

namespace LoupixDeck.WallpaperProviderTests;

public sealed class WallpaperPlaybackResolverTests : IDisposable
{
    private const string Snow = "test.snow";

    private readonly string _clip = Path.GetTempFileName();
    private readonly AnimationScheduler _scheduler = new();

    public void Dispose()
    {
        _scheduler.Dispose();
        File.Delete(_clip);
    }

    private WallpaperPlaybackResolver Resolver(WallpaperProviderRegistry registry, bool ffmpeg = true) =>
        new(registry, _scheduler, () => ffmpeg);

    private static PlaybackKey? Resolve(WallpaperPlaybackResolver resolver, WallpaperSlot slot) => resolver.Resolve(slot, 480, 270);

    private WallpaperSlot Both => new() { PluginProviderId = Snow, VideoPath = _clip, VideoFps = 24 };

    [Fact]
    public void A_known_provider_wins_over_a_video()
    {
        PlaybackKey? key = Resolve(Resolver(PluginsOnly.Registry(new FakeProvider(Snow))), Both);

        Assert.Equal((Snow, null, 480, 270), (key?.ProviderId, key?.VideoPath, key?.Width, key?.Height));
    }

    [Fact]
    public void A_missing_provider_falls_back_to_the_video_or_nothing()
    {
        WallpaperPlaybackResolver resolver = Resolver(PluginsOnly.Registry());

        PlaybackKey? key = Resolve(resolver, Both);

        Assert.Equal((null, _clip, 24), (key?.ProviderId, key?.VideoPath, key?.VideoFps));
        Assert.Null(Resolve(resolver, new WallpaperSlot { PluginProviderId = Snow }));
        Assert.Null(Resolve(resolver, new WallpaperSlot()));
        Assert.Null(Resolve(resolver, null));
    }

    [Fact]
    public void A_video_needs_its_file_and_ffmpeg()
    {
        WallpaperSlot slot = new() { VideoPath = _clip };

        Assert.NotNull(Resolve(Resolver(PluginsOnly.Registry()), slot));
        Assert.Null(Resolve(Resolver(PluginsOnly.Registry(), ffmpeg: false), slot));
        slot.VideoPath += ".gone";
        Assert.Null(Resolve(Resolver(PluginsOnly.Registry()), slot));
    }

    [Fact]
    public void A_failed_provider_falls_back_until_the_providers_change()
    {
        WallpaperProviderRegistry registry = PluginsOnly.Registry(new FakeProvider(Snow));
        WallpaperPlaybackResolver resolver = Resolver(registry);

        WallpaperSlot slot = Both;

        resolver.MarkFailed(Snow);
        Assert.Equal(_clip, Resolve(resolver, slot)?.VideoPath);

        registry.Rebuild();
        Assert.Equal(Snow, Resolve(resolver, slot)?.ProviderId);
    }

    [Fact]
    public void Video_settings_do_not_change_the_key_of_a_provider()
    {
        WallpaperPlaybackResolver resolver = Resolver(PluginsOnly.Registry(new FakeProvider(Snow)));
        WallpaperSlot other = new()
        {
            PluginProviderId = Snow, VideoPath = "x.mp4", VideoFps = 12, ScalingOption = BitmapHelper.ScalingOption.Stretch
        };

        Assert.Equal(Resolve(resolver, Both), Resolve(resolver, other));
    }

    [Fact]
    public void A_different_size_changes_the_key()
    {
        WallpaperPlaybackResolver resolver = Resolver(PluginsOnly.Registry(new FakeProvider(Snow)));

        Assert.NotEqual(resolver.Resolve(Both, 480, 270), resolver.Resolve(Both, 270, 480));
    }

    [Fact]
    public void Every_Create_asks_the_provider_for_a_new_renderer()
    {
        List<FakeRenderer> renderers = [];
        WallpaperPlaybackResolver resolver = Resolver(PluginsOnly.Registry(new FakeProvider(Snow, () =>
        {
            renderers.Add(new FakeRenderer());
            return renderers[^1];
        })));
        PlaybackKey key = Resolve(resolver, Both).Value;

        using IFrameStream first = resolver.Create(key, null)?.Stream;
        using IFrameStream second = resolver.Create(key, null)?.Stream;

        Assert.NotNull(first);
        Assert.NotSame(first, second);
        Assert.Equal(2, renderers.Count);
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(1000, 30)]
    [InlineData(15, 15)]
    public void Frame_rate_is_clamped_to_the_host_limit(int wanted, int expected)
    {
        WallpaperPlaybackResolver resolver =
            Resolver(PluginsOnly.Registry(new FakeProvider(Snow, () => new FakeRenderer { TargetFps = wanted })));

        (IFrameStream stream, int fps) = resolver.Create(Resolve(resolver, Both).Value, null).Value;

        Assert.Equal(expected, fps);
        stream.Dispose();
    }

    [Fact]
    public void A_provider_that_is_being_unloaded_does_not_count_as_failed()
    {
        WallpaperProviderRegistry registry = PluginsOnly.Registry(new FakeProvider(Snow));
        WallpaperPlaybackResolver resolver = Resolver(registry);
        PlaybackKey key = Resolve(resolver, Both).Value;

        registry.Clear();
        Assert.Null(resolver.Create(key, null));
        Assert.Equal(_clip, Resolve(resolver, Both)?.VideoPath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_provider_without_a_renderer_counts_as_failed(bool throws)
    {
        WallpaperPlaybackResolver resolver = Resolver(PluginsOnly.Registry(new FakeProvider(Snow,
            () => throws ? throw new InvalidOperationException("no") : null)));

        WallpaperSlot slot = Both;

        Assert.Null(resolver.Create(Resolve(resolver, slot).Value, null));

        Assert.Equal(_clip, Resolve(resolver, slot)?.VideoPath);
    }
}
