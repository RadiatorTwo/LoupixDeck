using System.ComponentModel;
using System.Text.Json.Serialization;
using Avalonia.Media;
using LoupixDeck.Commands.Base;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Models.Converter;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Services.SystemPower;
using LoupixDeck.Utils;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SkiaSharp;

namespace LoupixDeck.Services.Mcp;

/// <summary>Wallpapers, the settings of a deck and what plugins offer.</summary>
public sealed partial class DeckTools
{
    private const string WallpaperFolder = "wallpapers";

    /// <summary>The clips the wallpaper and screensaver pickers take.</summary>
    private static readonly string[] VideoExtensions = [".mp4", ".webm", ".mov", ".mkv", ".m4v", ".avi"];

    [McpServerTool(Name = "set_wallpaper", Destructive = true, OpenWorld = false)]
    [Description("Changes the background of a touch page, a side strip or the wheel and saves it. Give an image, a video or colours " +
                 "to replace what is there; without them only the given options change. A Main wallpaper also covers the side strips " +
                 "unless they have their own.")]
    public Task<WallpaperSummary> SetWallpaper(
        [Description("Which screen. Left and Right are side strips; Landscape is for decks that can be turned.")] WallpaperSurface surface = WallpaperSurface.Main,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Full path of an image on the computer LoupixDeck runs on. It is copied.")] string image = null,
        [Description("Full path of a video, only for Main. It is played from there and needs ffmpeg.")] string video = null,
        [Description("One colour for a plain background, or two or three for a gradient.")] IReadOnlyList<string> colors = null,
        [Description("Linear or Radial, for a gradient.")] string gradient = null,
        [Description("Direction of a linear gradient in degrees, 0 to 360.")] double? angle = null,
        [Description("How the image fits: None, Fill, Fit, Stretch, Tile or Center.")] string scaling = null,
        [Description("Size of the image in percent, 10 to 500.")] int? size = null,
        [Description("Pixels to move the image right; negative is left.")] int? x = null,
        [Description("Pixels to move the image down; negative is up.")] int? y = null,
        [Description("Mirror the image.")] bool? mirror = null,
        [Description("How much to darken it in percent, 0 to 100, so that keys stay readable.")] int? darken = null,
        [Description("Remove the wallpaper with all its options first.")] bool clear = false,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        LoupedeckConfig config = host.Controller.Config;
        if ((image != null ? 1 : 0) + (video != null ? 1 : 0) + (colors != null ? 1 : 0) > 1)
            throw new McpException("Give only one of image, video and colors.");
        EnsureRange(size, 10, 500, "size");
        EnsureRange(angle, 0, 360, "angle");
        EnsureRange(darken, 0, 100, "darken");
        EnsureRange(x, -5000, 5000, "x");
        EnsureRange(y, -5000, 5000, "y");
        if (colors is { Count: 0 or > 3 })
            throw new McpException("Give one to three colours.");
        Color[] fill = colors?.Select(c => ParseColor(c) ?? throw new McpException("A colour is missing.")).ToArray();
        WallpaperFillMode? mode = gradient == null ? null : Parse<WallpaperFillMode>(gradient, "gradient");
        BitmapHelper.ScalingOption? fit = scaling == null ? null : Parse<BitmapHelper.ScalingOption>(scaling, "scaling");
        if (image != null)
            EnsureImage(image);
        if (video != null)
        {
            if (surface != WallpaperSurface.Main)
                throw new McpException("Only Main can play a video.");
            EnsureVideo(video);
        }

        TouchButtonPage target = surface == WallpaperSurface.Wheel ? null : FindPage(deck, page);
        if (surface is WallpaperSurface.Left or WallpaperSurface.Right && !HasStrips(host))
            throw new McpException("This deck has no side strips.");
        if (surface == WallpaperSurface.Landscape && !config.Geometry.HasOrientations)
            throw new McpException("This deck cannot be turned.");
        if (surface == WallpaperSurface.Wheel && !HasWheel(host))
            throw new McpException("This deck has no wheel.");
        if (surface == WallpaperSurface.Wheel && page != null)
            throw new McpException("The background of the wheel shown is changed. Omit page.");

        WallpaperSlot slot = surface switch
        {
            WallpaperSurface.Main => target.MainWallpaper ??= new WallpaperSlot(),
            WallpaperSurface.Left => target.LeftWallpaper ??= new WallpaperSlot(),
            WallpaperSurface.Right => target.RightWallpaper ??= new WallpaperSlot(),
            WallpaperSurface.Landscape => target.LandscapeWallpaper ??= new WallpaperSlot(),
            _ => FindDial(deck, DialCount(host) + 1, null).Button.WheelBackground
        };
        string asset = image == null ? null : host.Provider.GetRequiredService<IAssetService>().Import(image, WallpaperFolder);
        if (image != null && string.IsNullOrEmpty(asset))
            throw new McpException("The image could not be copied.");

        if (clear)
            slot.Clear();
        if (image != null || video != null || fill != null)
        {
            slot.AssetPath = asset;
            slot.VideoPath = video;
            // A plugin would hide what was just set.
            slot.PluginProviderId = null;
            slot.VideoName = video == null ? null : Path.GetFileName(video);
            // The fits that only make sense for an image would distort a clip.
            if (video != null && fit == null && slot.ScalingOption is not (BitmapHelper.ScalingOption.Fill or BitmapHelper.ScalingOption.Fit))
                fit = BitmapHelper.ScalingOption.Fit;
        }

        if (fill != null)
        {
            slot.Fill.Enabled = true;
            slot.Fill.Mode = fill.Length == 1 ? WallpaperFillMode.Solid : mode ?? WallpaperFillMode.Linear;
            slot.Fill.StartColor = fill[0];
            slot.Fill.EndColor = fill[^1];
            slot.Fill.UseMidColor = fill.Length == 3;
            if (fill.Length == 3)
                slot.Fill.MidColor = fill[1];
        }
        else if (mode is { } newMode)
        {
            slot.Fill.Mode = newMode;
        }

        slot.Fill.Angle = angle ?? slot.Fill.Angle;
        slot.ScalingOption = fit ?? slot.ScalingOption;
        slot.Scaling = size ?? slot.Scaling;
        slot.PositionX = x ?? slot.PositionX;
        slot.PositionY = y ?? slot.PositionY;
        slot.Mirror = mirror ?? slot.Mirror;
        slot.Opacity = darken / 100.0 ?? slot.Opacity;
        await Save(deck);
        if (deck.IsShown)
            await host.Controller.RedrawCurrentTouchPage();
        return Describe(slot);
    });

    [McpServerTool(Name = "get_settings", ReadOnly = true, OpenWorld = false)]
    [Description("Returns the settings of a deck: brightness, screensaver, vibration, page animations, and the names of the vibration patterns.")]
    public Task<SettingsResult> GetSettings(
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(() =>
    {
        DeviceHost host = FindDevice(device);
        return new SettingsResult(DeckSettings.Of(host.Controller.Config),
            host.Controller.Config.Geometry.HasVibration ? [.. VibrationPatternCatalog.All.Select(static p => p.Name)] : [],
            FfmpegDetector.IsAvailable());
    });

    [McpServerTool(Name = "set_settings", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes settings of a deck and saves them. Only the given ones change. Returns the previous settings, because " +
                 "undo does not cover them: to go back, set those again.")]
    public Task<DeckSettings> SetSettings(
        [Description("The settings to change.")] DeckSettings changes,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        LoupedeckConfig config = host.Controller.Config;
        if (changes == null || changes == new DeckSettings())
            throw new McpException("Nothing to change was given.");
        EnsureRange(changes.Brightness, 0, 100, "brightness");
        EnsureRange(changes.ScreensaverAfterSeconds, 5, 86400, "screensaverAfterSeconds");
        EnsureRange(changes.ScreensaverFps, 1, 60, "screensaverFps");
        EnsureRange(changes.TouchFlashStrength, 0, 100, "touchFlashStrength");
        EnsureRange(changes.DimBrightness, 0, 100, "dimBrightness");
        Color? flash = ParseColor(changes.TouchFlashColor);
        DisplaysOffAction? monitorsOff = changes.WhenMonitorsOff == null ? null : Parse<DisplaysOffAction>(changes.WhenMonitorsOff, "whenMonitorsOff");
        // What the desktop does not report cannot be turned on; the values there are can still be given back.
        if (changes.FollowMonitors == true && !config.TurnOffWithDisplays && !host.Provider.GetRequiredService<IDisplayStateService>().IsSupported)
            throw new McpException("This desktop does not report when the monitors turn off, so the deck cannot follow them.");
        if (changes.OffWhileLocked is { } locked && locked != config.TurnOffWhenLocked && !host.Provider.GetRequiredService<ISessionLockService>().IsSupported)
            throw new McpException("This desktop does not report when it is locked.");
        if (!config.Geometry.HasVibration && (changes.Vibration != null || changes.VibrationPattern != null))
            throw new McpException("This deck cannot vibrate.");
        byte? pattern = VibrationOf(host, changes.VibrationPattern);
        if (!string.IsNullOrEmpty(changes.ScreensaverVideo))
            EnsureVideo(changes.ScreensaverVideo);
        if (changes.ScreensaverVideo != null && changes.ScreensaverPlugin != null)
            throw new McpException("Give either screensaverVideo or screensaverPlugin.");
        string plugin = changes.ScreensaverPlugin == null ? null
            : host.Provider.GetRequiredService<IScreensaverProviderRegistry>().Get(changes.ScreensaverPlugin)?.Id
              ?? throw new McpException($"There is no screensaver '{changes.ScreensaverPlugin}'. Use list_plugins.");
        bool hasContent = plugin != null || !string.IsNullOrEmpty(changes.ScreensaverVideo)
            || (changes.ScreensaverVideo == null && !string.IsNullOrEmpty(
                config.ScreensaverSource == ScreensaverSourceKind.Plugin ? config.ScreensaverPluginId : config.ScreensaverVideoPath));
        if (changes.Screensaver == true && !hasContent)
            throw new McpException("The screensaver has nothing to show. Give screensaverVideo or screensaverPlugin too.");

        DeckSettings before = DeckSettings.Of(config);
        config.Brightness = changes.Brightness ?? config.Brightness;
        if (changes.ScreensaverVideo is { } clip)
        {
            config.ScreensaverVideoPath = clip.Length == 0 ? null : clip;
            config.ScreensaverVideoName = clip.Length == 0 ? null : Path.GetFileName(clip);
            config.ScreensaverSource = ScreensaverSourceKind.Video;
        }

        if (plugin != null)
        {
            config.ScreensaverPluginId = plugin;
            config.ScreensaverSource = ScreensaverSourceKind.Plugin;
        }

        config.ScreensaverIdleTimeoutSeconds = changes.ScreensaverAfterSeconds ?? config.ScreensaverIdleTimeoutSeconds;
        config.ScreensaverFps = changes.ScreensaverFps ?? config.ScreensaverFps;
        config.ScreensaverLoop = changes.ScreensaverLoop ?? config.ScreensaverLoop;
        config.ScreensaverWithDesktop = changes.ScreensaverWithDesktop ?? config.ScreensaverWithDesktop;
        config.ScreensaverEnabled = changes.Screensaver ?? config.ScreensaverEnabled;
        config.HapticEnabled = changes.Vibration ?? config.HapticEnabled;
        if (pattern is { } effect)
        {
            if (config.HapticSteps.Count == 0)
                config.HapticSteps.Add(new HapticStep());
            config.HapticSteps[0].Effect = effect;
        }

        config.TouchPageTransitionAnimationEnabled = changes.TouchPageAnimation ?? config.TouchPageTransitionAnimationEnabled;
        config.RotaryPageTransitionAnimationEnabled = changes.DialPageAnimation ?? config.RotaryPageTransitionAnimationEnabled;
        config.PageWrapEnabled = changes.PagesWrapAround ?? config.PageWrapEnabled;
        config.ShowPageNameOverlayEnabled = changes.ShowPageName ?? config.ShowPageNameOverlayEnabled;
        config.InheritWallpaperFromPreviousPage = changes.InheritWallpaper ?? config.InheritWallpaperFromPreviousPage;
        config.DitheringEnabled = changes.Dithering ?? config.DitheringEnabled;
        config.TouchFeedbackEnabled = changes.TouchFlash ?? config.TouchFeedbackEnabled;
        config.TouchFeedbackColor = flash ?? config.TouchFeedbackColor;
        config.TouchFeedbackOpacity = changes.TouchFlashStrength / 100.0 ?? config.TouchFeedbackOpacity;
        config.TouchPressShrinkEnabled = changes.TouchPressShrink ?? config.TouchPressShrinkEnabled;
        config.TouchSlidingPreventionEnabled = changes.OneKeyPerTouch ?? config.TouchSlidingPreventionEnabled;
        config.TurnOffWithDisplays = changes.FollowMonitors ?? config.TurnOffWithDisplays;
        config.DisplaysOffAction = monitorsOff ?? config.DisplaysOffAction;
        config.DisplaysOffDimBrightness = changes.DimBrightness ?? config.DisplaysOffDimBrightness;
        config.TurnOffWhenLocked = changes.OffWhileLocked ?? config.TurnOffWhenLocked;
        await Save(host);
        return before;
    });

    [McpServerTool(Name = "list_plugins", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the installed plugins with their state, and the side strips and screensavers they offer. " +
                 "Their commands are in list_commands and list_actions. A plugin is enabled for each deck, in the settings or with " +
                 "enable_plugin; the commands and actions of one that is not enabled are not offered on this deck.")]
    public Task<IReadOnlyList<PluginSummary>> ListPlugins(
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi<IReadOnlyList<PluginSummary>>(() =>
    {
        DeviceHost host = FindDevice(device);
        return [.. host.Provider.GetRequiredService<IPluginManager>().Plugins.Select(p => Describe(host, p))];
    });

    [McpServerTool(Name = "enable_plugin", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Enables or disables an installed plugin for one deck, which needs the user's approval. An enabled plugin offers its " +
                 "commands and actions on that deck. Controls that use a disabled one do nothing until it is enabled again. " +
                 "Plugins are installed and removed by the user.")]
    public Task<PluginSummary> EnablePlugin(
        [Description("Plugin id from list_plugins.")] string plugin,
        [Description("False disables it.")] bool enabled = true,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        if (string.IsNullOrWhiteSpace(plugin))
            throw new McpException("Give the id of the plugin from list_plugins.");
        LoadedPlugin found = Find();
        string id = found.Manifest.Id;
        if (IsEnabled(host, id) == enabled)
            return Describe(host, found);

        await Ask(Loc.Tr("Mcp_PluginTitle"), enabled ? "Mcp_PluginEnableMessage" : "Mcp_PluginDisableMessage",
            [$"{found.Manifest.Name} {found.Manifest.Version}", id], NameOf(host));
        EnsureNoDialog();
        EnsureRunning(host);

        IPluginReloadService reload = host.Provider.GetRequiredService<IPluginReloadService>();
        PluginActionResult result = enabled ? await reload.EnableAsync(id) : await reload.DisableAsync(id);
        if (!result.Success)
            throw new McpException(result.Message);
        return Describe(host, Find());

        // Loading and unloading replaces the entry.
        LoadedPlugin Find() =>
            host.Provider.GetRequiredService<IPluginManager>().Plugins
                .FirstOrDefault(p => string.Equals(p.Manifest?.Id, plugin?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new McpException($"There is no plugin '{plugin}'. Use list_plugins; a plugin that is missing there has to be installed by the user.");
    });

    // ───────── Helpers ─────────

    private static PluginSummary Describe(DeviceHost host, LoadedPlugin plugin) => new(
        plugin.Manifest?.Id, plugin.Manifest?.Name, plugin.Manifest?.Version, plugin.Status.ToString(), IsEnabled(host, plugin.Manifest?.Id),
        plugin.FailureReason,
        [.. plugin.SideStripProviders.Select(static s => new OfferSummary(s.Id, s.Title))],
        [.. plugin.ScreensaverProviders.Select(static s => new OfferSummary(s.Id, s.Title))]);

    /// <summary>Plugins are loaded once for all decks; each deck uses the ones enabled for it.</summary>
    private static bool IsEnabled(DeviceHost host, string pluginId) =>
        host.Controller.Config.EnabledPlugins?.Any(id => string.Equals(id, pluginId, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>The pattern of that name; null when none is asked for.</summary>
    private static byte? VibrationOf(DeviceHost host, string name)
    {
        if (name == null)
            return null;
        if (!host.Controller.Config.Geometry.HasVibration)
            throw new McpException("This deck cannot vibrate.");
        if (name.Length == 0)
            return 0;
        return VibrationPatternCatalog.All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value
               ?? throw new McpException($"There is no vibration '{name}'. Use one of: {string.Join(", ", VibrationPatternCatalog.All.Select(static p => p.Name))}.");
    }

    private static void EnsureImage(string path)
    {
        EnsureLocalPath(path);
        if (!File.Exists(path))
            throw new McpException("There is no such image file on the computer LoupixDeck runs on.");
        using SKCodec codec = SKCodec.Create(path);
        if (codec == null)
            throw new McpException("The file is not an image LoupixDeck can read. Use PNG, JPEG, WebP, GIF or BMP.");
    }

    private static void EnsureVideo(string path)
    {
        EnsureLocalPath(path);
        if (!File.Exists(path) || !VideoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new McpException($"There is no such video file. It has to be one of: {string.Join(' ', VideoExtensions)}.");
        // Linux allows it in names, but the path goes to ffmpeg in quotes.
        if (path.Contains('"'))
            throw new McpException("The path of a video must not contain quotation marks.");
        if (!FfmpegDetector.IsAvailable())
            throw new McpException("Videos need ffmpeg. The user can install it in LoupixDeck under Settings, Screensaver.");
    }

    private static WallpaperSummary Describe(WallpaperSlot slot) => slot == null || slot.IsEmpty ? null : new WallpaperSummary(
        slot.HasPlugin ? "Plugin" : slot.HasVideo ? "Video" : slot.HasImage ? "Image" : slot.HasFill ? slot.Fill.Mode.ToString() : "None",
        slot.HasMotion || slot.HasImage || !slot.HasFill ? null
            : slot.Fill.Mode == WallpaperFillMode.Solid ? [slot.Fill.StartColor.ToString()]
            : slot.Fill.UseMidColor ? [slot.Fill.StartColor.ToString(), slot.Fill.MidColor.ToString(), slot.Fill.EndColor.ToString()]
            : [slot.Fill.StartColor.ToString(), slot.Fill.EndColor.ToString()],
        slot.ScalingOption.ToString(), slot.Scaling, slot.PositionX, slot.PositionY, slot.Mirror, (int)Math.Round(slot.Opacity * 100));
}

[JsonConverter(typeof(JsonStringEnumConverter<WallpaperSurface>))]
public enum WallpaperSurface
{
    Main,
    Left,
    Right,
    Landscape,
    Wheel
}

/// <summary>Darken in percent; X and Y in pixels.</summary>
public sealed record WallpaperSummary(string Kind, IReadOnlyList<string> Colors, string Scaling, int Size, int X, int Y, bool Mirror, int Darken);

public sealed record SettingsResult(DeckSettings Settings, IReadOnlyList<string> VibrationPatterns, bool VideosWork);

/// <summary>The settings of a deck; as a change, null leaves one as it is.</summary>
public sealed record DeckSettings
{
    [Description("Percent, 0 to 100.")]
    public int? Brightness { get; init; }

    [Description("Whether the screensaver starts when the deck is not used.")]
    public bool? Screensaver { get; init; }

    [Description("Seconds without use before the screensaver starts.")]
    public int? ScreensaverAfterSeconds { get; init; }

    [Description("Full path of the video it plays, on the computer LoupixDeck runs on. Empty removes it. Needs ffmpeg.")]
    public string ScreensaverVideo { get; init; }

    [Description("Id of a plugin screensaver from list_plugins, instead of a video.")]
    public string ScreensaverPlugin { get; init; }

    [Description("Frames per second, 1 to 60.")]
    public int? ScreensaverFps { get; init; }

    [Description("Play the video again when it ends.")]
    public bool? ScreensaverLoop { get; init; }

    [Description("Also start it with the screensaver of the desktop.")]
    public bool? ScreensaverWithDesktop { get; init; }

    [Description("Vibrate on every touch.")]
    public bool? Vibration { get; init; }

    [Description("Name of the vibration, from get_settings.")]
    public string VibrationPattern { get; init; }

    [Description("Slide between touch pages.")]
    public bool? TouchPageAnimation { get; init; }

    [Description("Slide between dial pages.")]
    public bool? DialPageAnimation { get; init; }

    [Description("Go from the last page to the first.")]
    public bool? PagesWrapAround { get; init; }

    [Description("Show the name of a page for a moment after switching to it.")]
    public bool? ShowPageName { get; init; }

    [Description("A page without a wallpaper shows the one of the page before it.")]
    public bool? InheritWallpaper { get; init; }

    [Description("Smooth out colour steps.")]
    public bool? Dithering { get; init; }

    [Description("Flash a touch key when it is pressed.")]
    public bool? TouchFlash { get; init; }

    [Description("Colour of that flash.")]
    public string TouchFlashColor { get; init; }

    [Description("How much the flash covers the key, in percent, 0 to 100.")]
    public int? TouchFlashStrength { get; init; }

    [Description("Shrink what a touch key shows while it is pressed, like a button going down.")]
    public bool? TouchPressShrink { get; init; }

    [Description("While a finger is on the screen, take no further touch, so that sliding over keys presses only the first.")]
    public bool? OneKeyPerTouch { get; init; }

    [Description("Turn the deck off or dim it while the computer has its monitors off.")]
    public bool? FollowMonitors { get; init; }

    [Description("What followMonitors does: TurnOff or Dim.")]
    public string WhenMonitorsOff { get; init; }

    [Description("Brightness for Dim in percent, 0 to 100. Never brighter than brightness.")]
    public int? DimBrightness { get; init; }

    [Description("Keep the deck off while the computer is locked. Only controls set to run while the deck is off work then. Only macOS reports the lock, so elsewhere it cannot be changed.")]
    public bool? OffWhileLocked { get; init; }

    internal static DeckSettings Of(LoupedeckConfig config) => new()
    {
        Brightness = config.Brightness,
        Screensaver = config.ScreensaverEnabled,
        ScreensaverAfterSeconds = config.ScreensaverIdleTimeoutSeconds,
        ScreensaverVideo = config.ScreensaverSource == ScreensaverSourceKind.Video ? config.ScreensaverVideoPath ?? string.Empty : null,
        ScreensaverPlugin = config.ScreensaverSource == ScreensaverSourceKind.Plugin ? config.ScreensaverPluginId : null,
        ScreensaverFps = config.ScreensaverFps,
        ScreensaverLoop = config.ScreensaverLoop,
        ScreensaverWithDesktop = config.ScreensaverWithDesktop,
        Vibration = config.Geometry.HasVibration ? config.HapticEnabled : null,
        VibrationPattern = config.Geometry.HasVibration ? config.HapticSteps.FirstOrDefault()?.SelectedEffectItem.Name : null,
        TouchPageAnimation = config.TouchPageTransitionAnimationEnabled,
        DialPageAnimation = config.RotaryPageTransitionAnimationEnabled,
        PagesWrapAround = config.PageWrapEnabled,
        ShowPageName = config.ShowPageNameOverlayEnabled,
        InheritWallpaper = config.InheritWallpaperFromPreviousPage,
        Dithering = config.DitheringEnabled,
        TouchFlash = config.TouchFeedbackEnabled,
        TouchFlashColor = config.TouchFeedbackColor.ToString(),
        TouchFlashStrength = (int)Math.Round(config.TouchFeedbackOpacity * 100),
        TouchPressShrink = config.TouchPressShrinkEnabled,
        OneKeyPerTouch = config.TouchSlidingPreventionEnabled,
        FollowMonitors = config.TurnOffWithDisplays,
        WhenMonitorsOff = config.DisplaysOffAction.ToString(),
        DimBrightness = config.DisplaysOffDimBrightness,
        OffWhileLocked = config.TurnOffWhenLocked
    };
}

/// <summary>Enabled says whether this deck offers the commands of the plugin.</summary>
public sealed record PluginSummary(string Id, string Name, string Version, string Status, bool Enabled, string Problem,
    IReadOnlyList<OfferSummary> Strips, IReadOnlyList<OfferSummary> Screensavers);

public sealed record OfferSummary(string Id, string Title);
