using LoupixDeck.Models;
using LoupixDeck.Registry;
using LoupixDeck.Services;
using LoupixDeck.Services.RemoteDeck;
using Newtonsoft.Json;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>The wallpaper slot for landscape in pages, files and copies.</summary>
public sealed class LandscapeWallpaperTests
{
    private static readonly DeviceGeometry Remote = RemoteDeckShape.Default.Geometry;

    private static TouchButtonPage Page(DeviceGeometry geometry = null) => new(1) { Geometry = geometry ?? Remote };

    [Fact]
    public void EmptySlotIsNotWrittenAndOldFilesLoad()
    {
        TouchButtonPage page = Page();
        page.MainWallpaper.AssetPath = "assets/a.png";
        string json = JsonConvert.SerializeObject(page);
        Assert.DoesNotContain("LandscapeWallpaper", json);

        TouchButtonPage loaded = JsonConvert.DeserializeObject<TouchButtonPage>(json);
        Assert.True(loaded.LandscapeWallpaper.IsEmpty);

        // A generated background that is switched off keeps its colours.
        loaded.LandscapeWallpaper.Fill.Angle = 45;
        Assert.Contains("LandscapeWallpaper", JsonConvert.SerializeObject(loaded));
        loaded.LandscapeWallpaper.Clear();
        Assert.True(loaded.LandscapeWallpaper.IsEmpty);
        Assert.Equal("assets/a.png", loaded.MainWallpaper.AssetPath);

        int changes = 0;
        loaded.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(TouchButtonPage.WallpaperInvalidated) ? 1 : 0;
        loaded.LandscapeWallpaper.AssetPath = "assets/b.png";
        Assert.Equal(1, changes);

        loaded = JsonConvert.DeserializeObject<TouchButtonPage>(JsonConvert.SerializeObject(loaded));
        Assert.Equal("assets/b.png", loaded.LandscapeWallpaper.AssetPath);
        loaded.LandscapeWallpaper.VideoPath = "c.mp4";
        Assert.Equal("assets/b.png", loaded.LandscapeWallpaper.AssetPath);
    }

    [Fact]
    public void OnlyADeckThatTurnsUsesIt()
    {
        TouchButtonPage usb = Page(DeviceGeometry.Default);
        TouchButtonPage remote = Page();
        usb.LandscapeWallpaper.AssetPath = remote.LandscapeWallpaper.AssetPath = "assets/a.png";
        Assert.Equal((false, false), (usb.HasAnyWallpaper, usb.HasOwnBackground()));
        Assert.Equal((true, true), (remote.HasAnyWallpaper, remote.HasOwnBackground()));
        Assert.Contains("LandscapeWallpaper", JsonConvert.SerializeObject(usb));
        Assert.False(ButtonSnapshot.IsEmpty(usb));

        remote.LandscapeWallpaper.Clear();
        remote.LandscapeWallpaper.VideoPath = "a.mp4";
        Assert.Equal((false, true), (remote.HasAnyWallpaper, remote.HasOwnBackground()));
    }

    [Fact]
    public void BackgroundIsCopiedWithBothSlots()
    {
        TouchButtonPage source = Page();
        source.MainWallpaper.AssetPath = "assets/a.png";
        source.LandscapeWallpaper.AssetPath = "assets/b.png";
        source.LandscapeWallpaper.Opacity = 0.5;
        ButtonClipboardService clipboard = new();
        clipboard.CopyPageBackground(source);
        TouchButtonPage target = Page();
        clipboard.PasteBackgroundInto(target);
        Assert.Equal(("assets/a.png", "assets/b.png", 0.5),
            (target.MainWallpaper.AssetPath, target.LandscapeWallpaper.AssetPath, target.LandscapeWallpaper.Opacity));

        clipboard.CopyPageBackground(Page());
        clipboard.PasteBackgroundInto(target);
        Assert.True(target.LandscapeWallpaper.IsEmpty);
    }
}
