using System.Reflection;
using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Models;
using LoupixDeck.Registry;
using LoupixDeck.Services;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels;
using Newtonsoft.Json;
using SkiaSharp;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>The dialog for the wallpapers of a page, and its previews.</summary>
public sealed class WallpaperSettingsTests
{
    private static (TouchPageWallpaperSettingsViewModel, TouchButtonPage) Open(DeviceGeometry geometry,
        params string[] providers)
    {
        TouchButtonPage page = new(1) { Geometry = geometry };
        page.MainWallpaper.Fill.Enabled = true;
        TouchPageWallpaperSettingsViewModel dialog = new(null, null, geometry, new FakeProviders(providers));
        dialog.Initialize(page);
        return (dialog, page);
    }

    [Fact]
    public void RemoteDeckHasATargetPerOrientation()
    {
        (TouchPageWallpaperSettingsViewModel dialog, TouchButtonPage page) = Open(RemoteDeckShape.Default.Geometry);
        Assert.Equal((true, false, true), (dialog.HasOrientations, dialog.IsPanel, dialog.IsMainSelected));
        Assert.Equal("1080 × 2400", dialog.ActiveTargetSizeInfo);
        Assert.Equal((99, 220), (dialog.OrientationPreviewWidth, dialog.OrientationPreviewHeight));

        dialog.SelectLandscapeCommand.Execute(null);
        Assert.Equal("2400 × 1080", dialog.ActiveTargetSizeInfo);
        Assert.True(dialog.ShowsLandscapeFallback);
        Assert.True(dialog.SupportsVideo);
        Assert.False(dialog.IsSideSelected);
        dialog.WallpaperPositionX = 1200;
        dialog.WallpaperOpacity = 0.4;
        page.LandscapeWallpaper.AssetPath = "assets/a.png";
        Assert.False(dialog.ShowsLandscapeFallback);
        Assert.Equal((1200, 0), (page.LandscapeWallpaper.PositionX, page.MainWallpaper.PositionX));

        dialog.CancelCommand.Execute(null);
        Assert.True(page.LandscapeWallpaper.IsEmpty);
        Assert.True(page.MainWallpaper.Fill.Enabled);
    }

    [Fact]
    public void ResetEmptiesBothOrientations()
    {
        (TouchPageWallpaperSettingsViewModel dialog, TouchButtonPage page) = Open(RemoteDeckShape.Default.Geometry);
        page.LandscapeWallpaper.AssetPath = "assets/a.png";
        dialog.ResetCommand.Execute(null);
        Assert.Equal((true, true), (page.MainWallpaper.IsEmpty, page.LandscapeWallpaper.IsEmpty));
    }

    [Fact]
    public void UsbDeckKeepsItsTargets()
    {
        (TouchPageWallpaperSettingsViewModel dialog, TouchButtonPage page) = Open(DeviceGeometry.Default);
        Assert.Equal((false, true), (dialog.HasOrientations, dialog.IsPanel));
        Assert.Equal((-480, 480, -270, 270), (dialog.MinPositionX, dialog.MaxPositionX, dialog.MinPositionY, dialog.MaxPositionY));
        Assert.Equal("Main Wallpaper", dialog.ActiveTargetTitle);

        // A slot it cannot show stays untouched.
        page.LandscapeWallpaper.AssetPath = "assets/a.png";
        dialog.ResetCommand.Execute(null);
        Assert.Equal("assets/a.png", page.LandscapeWallpaper.AssetPath);
    }

    [Fact]
    public void PreviewHasTheShapeOfTheDisplayAndFollowsTheSlot()
    {
        using RemoteWallpaperPreview preview = new();
        WallpaperSlot slot = new();
        Assert.Null(preview.Get(slot, RemoteDisplay.Default, false));
        slot.Fill.Enabled = true;
        SKBitmap portrait = preview.Get(slot, RemoteDisplay.Default, false);
        Assert.Equal((270, 600), (portrait.Width, portrait.Height));
        Assert.Same(portrait, preview.Get(slot, RemoteDisplay.Default, false));
        slot.Opacity = 1;
        Assert.Equal(SKColors.Black, preview.Get(slot, RemoteDisplay.Default, false).GetPixel(5, 5));
        Assert.Equal(600, preview.Get(slot, RemoteDisplay.Default, true).Width);
    }

    [Fact]
    public void DesktopDeckIsEditedInTheSizeOfItsWindow()
    {
        RemoteDeckLink link = new("id", RemoteDeckShape.Default, orientations: false);
        Session session = new();
        link.Connect(session, null, layered: true);
        link.Receive(session, new RemoteDeckMessage { Type = "screen", Width = 1300, Height = 700 });
        TouchButtonPage page = new(1) { Geometry = link.Geometry };

        TouchPageWallpaperSettingsViewModel dialog = new(null, DeviceServiceWith(new RemoteDeckDevice(link)), link.Geometry, null);
        dialog.Initialize(page);

        Assert.Equal((true, false, false), (dialog.IsWindow, dialog.IsPanel, dialog.HasOrientations));
        Assert.Equal("1300 × 700", dialog.ActiveTargetSizeInfo);
        Assert.Equal((1300, 1300), (dialog.MaxPositionX, dialog.MaxPositionY));
        Assert.Equal((220, 118), (dialog.WindowPreviewWidth, dialog.WindowPreviewHeight));
        link.Close();
    }

    // ───────── Wallpapers of plugins ─────────

    private const string Snow = "test.snow";

    [Fact]
    public void ThePickerIsHiddenWithoutProviders()
    {
        Assert.False(Open(DeviceGeometry.Default).Item1.ShowPluginPicker);
        Assert.True(Open(DeviceGeometry.Default, Snow).Item1.ShowPluginPicker);
    }

    [Fact]
    public void ThePickerShowsForMainAndLandscapeButNotForSidesOrTheWheel()
    {
        (TouchPageWallpaperSettingsViewModel dialog, _) = Open(RemoteDeckShape.Default.Geometry, Snow);
        dialog.SelectLandscapeCommand.Execute(null);
        Assert.True(dialog.ShowPluginPicker);
        dialog.SelectLeftCommand.Execute(null);
        Assert.False(dialog.ShowPluginPicker);

        dialog.InitializeWheel(new RotaryButton(0, string.Empty, string.Empty), "Wheel", 240);
        Assert.False(dialog.ShowPluginPicker);
    }

    [Fact]
    public void ChoosingAProviderSetsTheSlotAndHidesTheOtherSettings()
    {
        (TouchPageWallpaperSettingsViewModel dialog, TouchButtonPage page) = Open(DeviceGeometry.Default, Snow, "test.rain");
        Assert.Equal([null, Snow, "test.rain"], dialog.PluginChoices.Select(static c => c.Id));
        Assert.Same(dialog.PluginChoices[0], dialog.SelectedPluginChoice);
        Assert.Equal((true, true), (dialog.ShowFillEditor, dialog.ShowFfmpegSetup));

        dialog.SelectedPluginChoice = dialog.PluginChoices[1];

        Assert.Equal(Snow, page.MainWallpaper.PluginProviderId);
        Assert.Equal((true, true, false, false, false), (dialog.HasActivePlugin, dialog.HasActiveContent, dialog.ShowFillEditor,
            dialog.ShowImageAdjustments, dialog.ShowVideoAdjustments));
        Assert.Equal("TEST.SNOW", dialog.SelectedMediaName);
        Assert.False(dialog.ShowFfmpegSetup);

        page.MainWallpaper.VideoPath = "clip.mp4";
        Assert.False(dialog.ShowVideoAdjustments);
    }

    [Fact]
    public void ChoosingNoneBringsThePreviousImageBack()
    {
        (TouchPageWallpaperSettingsViewModel dialog, TouchButtonPage page) = Open(DeviceGeometry.Default, Snow);
        page.MainWallpaper.AssetPath = "assets/a.png";
        dialog.SelectedPluginChoice = dialog.PluginChoices[1];

        // What the list does while its items are replaced is no choice.
        dialog.SelectedPluginChoice = null;
        Assert.Equal(Snow, page.MainWallpaper.PluginProviderId);

        dialog.SelectedPluginChoice = dialog.PluginChoices[0];
        Assert.Null(page.MainWallpaper.PluginProviderId);
        Assert.Equal((true, true, "a.png"), (dialog.HasActiveImage, dialog.ShowImageAdjustments, dialog.SelectedMediaName));
    }

    [Fact]
    public void AMissingProviderStaysSelectedAndIsMarked()
    {
        TouchButtonPage page = new(1) { Geometry = DeviceGeometry.Default };
        page.MainWallpaper.PluginProviderId = "test.gone";
        TouchPageWallpaperSettingsViewModel dialog = new(null, null, DeviceGeometry.Default, new FakeProviders());

        dialog.Initialize(page);

        Assert.True(dialog.ShowPluginPicker);
        Assert.Equal("test.gone", dialog.SelectedPluginChoice.Id);
        // Without the app there are no translations, so the title is the key of its text.
        Assert.Equal("Wallpaper_Plugin_Missing", dialog.SelectedPluginChoice.Title);
        dialog.ConfirmCommand.Execute(null);
        Assert.Equal("test.gone", page.MainWallpaper.PluginProviderId);
    }

    [Fact]
    public void RemoveClearsOnlyTheProvider()
    {
        (TouchPageWallpaperSettingsViewModel dialog, TouchButtonPage page) = Open(DeviceGeometry.Default, Snow);
        page.MainWallpaper.AssetPath = "assets/a.png";
        dialog.SelectedPluginChoice = dialog.PluginChoices[1];

        dialog.RemoveCommand.Execute(null);
        Assert.Equal((null, "assets/a.png"), (page.MainWallpaper.PluginProviderId, page.MainWallpaper.AssetPath));
        Assert.Same(dialog.PluginChoices[0], dialog.SelectedPluginChoice);

        dialog.RemoveCommand.Execute(null);
        Assert.Null(page.MainWallpaper.AssetPath);
    }

    [Fact]
    public void CancelRestoresTheProvider()
    {
        TouchButtonPage page = new(1) { Geometry = DeviceGeometry.Default };
        page.MainWallpaper.PluginProviderId = Snow;
        TouchPageWallpaperSettingsViewModel dialog = new(null, null, DeviceGeometry.Default, new FakeProviders(Snow));
        dialog.Initialize(page);

        dialog.SelectedPluginChoice = dialog.PluginChoices[0];
        dialog.CancelCommand.Execute(null);

        Assert.Equal(Snow, page.MainWallpaper.PluginProviderId);
    }

    /// <summary>A device service that has nothing but <paramref name="device"/>.</summary>
    private static IDeviceService DeviceServiceWith(LoupedeckDevice.Device.LoupedeckDevice device)
    {
        IDeviceService service = DispatchProxy.Create<IDeviceService, DeviceOnly>();
        ((DeviceOnly)(object)service).Device = device;
        return service;
    }

    public class DeviceOnly : DispatchProxy
    {
        public LoupedeckDevice.Device.LoupedeckDevice Device { get; set; }

        protected override object Invoke(MethodInfo targetMethod, object[] args) =>
            targetMethod?.Name == "get_Device" ? Device
            : targetMethod?.ReturnType is { IsValueType: true } type && type != typeof(void) ? Activator.CreateInstance(type)
            : null;
    }

    private sealed class Session : IRemoteDeckSession
    {
        public void Send(RemoteDeckMessage message, SendLane lane = SendLane.Keys)
        {
        }

        public void SendBinary(byte[] message, SendLane lane = SendLane.Keys, Action sent = null)
        {
        }
    }

    [Fact]
    public void ListShowsLandscapeWhenItIsTheOnlyOne()
    {
        TouchButtonPage page = new(1) { Geometry = RemoteDeckShape.Default.Geometry };
        Assert.Null(page.Wallpaper);
        page.LandscapeWallpaper.Fill.Enabled = true;
        Assert.Equal(600, page.Wallpaper.Width);
        page.MainWallpaper.Fill.Enabled = true;
        Assert.Equal(600, page.Wallpaper.Height);
        Assert.Null(page.MainWallpaper.Baked);
        Assert.DoesNotContain("Preview", JsonConvert.SerializeObject(page));
    }
}
