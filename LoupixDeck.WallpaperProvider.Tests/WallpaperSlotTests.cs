using LoupixDeck.Models;
using LoupixDeck.Services;
using LoupixDeck.Services.RemoteDeck;
using Newtonsoft.Json;
using SkiaSharp;

namespace LoupixDeck.WallpaperProviderTests;

public class WallpaperSlotTests
{
    private const string Snow = "test.snow";

    private static WallpaperSlot RoundTrip(WallpaperSlot slot) =>
        JsonConvert.DeserializeObject<WallpaperSlot>(JsonConvert.SerializeObject(slot));

    [Fact]
    public void A_config_without_the_field_loads_as_before()
    {
        const string old = """{"AssetPath":"assets/wallpapers/a.png","Scaling":150,"PositionX":7,"Mirror":true,"Opacity":0.25}""";

        WallpaperSlot slot = JsonConvert.DeserializeObject<WallpaperSlot>(old);

        Assert.False(slot.HasPlugin);
        Assert.Null(slot.PluginProviderId);
        Assert.Equal(("assets/wallpapers/a.png", 150, 7, true, 0.25),
            (slot.AssetPath, slot.Scaling, slot.PositionX, slot.Mirror, slot.Opacity));
    }

    [Fact]
    public void The_provider_id_survives_saving_and_loading()
    {
        WallpaperSlot slot = RoundTrip(new WallpaperSlot { PluginProviderId = Snow });

        Assert.Equal(Snow, slot.PluginProviderId);
        Assert.True(slot.HasPlugin);
        Assert.True(slot.HasMotion);
    }

    [Fact]
    public void Clone_CopyFrom_and_Clear_cover_the_provider()
    {
        WallpaperSlot slot = new() { PluginProviderId = Snow };
        WallpaperSlot copy = new();
        copy.CopyFrom(slot);

        Assert.Equal(Snow, slot.Clone().PluginProviderId);
        Assert.Equal(Snow, copy.PluginProviderId);

        slot.Clear();
        Assert.Null(slot.PluginProviderId);
        Assert.True(slot.IsEmpty);
    }

    [Fact]
    public void A_slot_with_a_provider_is_not_empty() =>
        Assert.False(new WallpaperSlot { PluginProviderId = Snow }.IsEmpty);

    [Fact]
    public void Changing_the_provider_drops_the_still_and_raises_Changed()
    {
        WallpaperSlot slot = new() { PluginProviderId = Snow };
        using SKBitmap still = new(2, 2);
        slot.VideoStill = still;
        int changes = 0;
        slot.Changed += (_, _) => changes++;

        slot.PluginProviderId = "test.rain";

        Assert.Null(slot.VideoStill);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Choosing_a_provider_keeps_image_video_and_fill()
    {
        WallpaperSlot slot = new() { AssetPath = "a.png", VideoPath = "b.mp4" };
        slot.Fill.Enabled = true;

        slot.PluginProviderId = Snow;
        slot.PluginProviderId = null;

        Assert.Equal(("a.png", "b.mp4", true), (slot.AssetPath, slot.VideoPath, slot.Fill.Enabled));
    }

    [Fact]
    public void A_page_passes_the_background_of_its_provider_on()
    {
        TouchButtonPage first = new(1);
        first.MainWallpaper.PluginProviderId = Snow;

        Assert.True(first.HasOwnBackground());
        Assert.False(first.HasAnyWallpaper);
        Assert.Same(first, TouchButtonPage.FindWallpaperSource([first, new TouchButtonPage(1)], 1));

        first.MainWallpaper.PluginUnavailable = true;
        Assert.Null(TouchButtonPage.FindWallpaperSource([first, new TouchButtonPage(1)], 1));
    }

    [Fact]
    public void A_page_passes_its_clip_on()
    {
        TouchButtonPage image = new(1);
        image.MainWallpaper.AssetPath = "a.png";
        TouchButtonPage clip = new(1);
        clip.MainWallpaper.VideoPath = "b.mp4";

        Assert.Same(clip, TouchButtonPage.FindWallpaperSource([image, clip, new TouchButtonPage(1)], 2));
        Assert.Same(image, TouchButtonPage.FindWallpaperSource([clip, image, new TouchButtonPage(1)], 2));
    }

    [Fact]
    public void Landscape_uses_its_own_slot_when_it_has_a_provider()
    {
        TouchButtonPage page = new(1) { Geometry = RemoteDeckShape.Default.Geometry };
        page.MainWallpaper.AssetPath = "a.png";
        page.LandscapeWallpaper.PluginProviderId = Snow;

        Assert.Same(page.LandscapeWallpaper, RemoteWallpaperRenderer.SlotFor(page, landscape: true));
        Assert.True(page.HasOwnBackground());
    }

    [Fact]
    public void Pasting_a_page_background_on_the_wheel_drops_the_provider()
    {
        TouchButtonPage page = new(1);
        page.MainWallpaper.AssetPath = "a.png";
        page.MainWallpaper.PluginProviderId = Snow;
        ButtonClipboardService clipboard = new();
        RotaryButton wheel = new(0, string.Empty, string.Empty);

        clipboard.CopyPageBackground(page);
        clipboard.PasteBackgroundInto(wheel);

        Assert.Null(wheel.WheelBackground.PluginProviderId);
        Assert.Equal("a.png", wheel.WheelBackground.AssetPath);
    }
}
