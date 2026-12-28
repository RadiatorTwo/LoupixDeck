using System.ComponentModel;
using System.Text.Json.Serialization;
using Avalonia.Media;
using LoupixDeck.Services.Commands;
using LoupixDeck.Commands.Base;
using LoupixDeck.Controllers;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.PluginSdk;
using LoupixDeck.Registry;
using LoupixDeck.Services.Actions;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.ActionPanel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SkiaSharp;

namespace LoupixDeck.Services.Mcp;

/// <summary>Dials, side strips, the wheel and LED buttons. No deck has to have any of them.</summary>
public sealed partial class DeckTools
{
    [McpServerTool(Name = "set_dial", Destructive = true, OpenWorld = false)]
    [Description("Changes one dial of the active workspace and saves it. A command goes to one gesture; an action without a command " +
                 "from list_actions fills turn left, turn right and press at once. What is not given stays. On a deck with a wheel, " +
                 "the number after the last dial is the wheel.")]
    public Task<DialSummary> SetDial(
        [Description("Dial number, from 1.")] int dial,
        [Description("Dial page. Decks with side strips count the pages of each side separately. Omit for the page shown.")] int? page = null,
        [Description("What the command is for. Turn sets both directions, for commands that adjust a value.")] DialGesture gesture = DialGesture.Press,
        [Description("Command name from list_commands (control Dial, or Key for StripTap).")] string command = null,
        [Description("Values for the parameters of command, by name.")] Dictionary<string, string> parameters = null,
        [Description("Path from list_actions with the same control, instead of command.")] string action = null,
        [Description("Name of the dial, shown on a strip or next to the dial. Empty removes it.")] string label = null,
        [Description("Side strip: icon id from search_icons. Empty removes it.")] string icon = null,
        [Description("Side strip: Bar or Arc.")] string indicator = null,
        [Description("Side strip: colour of the indicator and icon.")] string accentColor = null,
        [Description("Side strip: colour of the text.")] string textColor = null,
        [Description("Side strip: text size in pixels, 8 to 24.")] int? textSize = null,
        [Description("Side strip: show the current value.")] bool? showValue = null,
        [Description("Side strip: draw the tap command instead of the dial.")] bool? showTapCommand = null,
        [Description("Swap the turn directions.")] bool? invertTurn = null,
        [Description("Clicks needed for one step, 1 to 20.")] int? clicksPerStep = null,
        [Description("Steps for each click, 1 to 20.")] int? stepsPerClick = null,
        [Description("Repeat the step on a fast turn.")] bool? accelerate = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        DialSlot slot = FindDial(host, dial, page);
        bool onStrip = slot.Side != RotarySide.Both;
        if (!onStrip && (gesture == DialGesture.StripTap || icon != null || indicator != null || accentColor != null
                         || textColor != null || textSize != null || showValue != null || showTapCommand != null))
            throw new McpException("This dial has no side strip next to it, so it takes no tap command and no strip look.");
        if (!string.IsNullOrEmpty(icon) && !TouchKeyLook.IsKnownIcon(icon))
            throw new McpException($"There is no icon '{icon}'. Use search_icons.");
        EnsureRange(textSize, RotaryButton.MinStripTextSize, RotaryButton.MaxStripTextSize, "textSize");
        EnsureRange(clicksPerStep, 1, 20, "clicksPerStep");
        EnsureRange(stepsPerClick, 1, 20, "stepsPerClick");
        Color? accent = ParseColor(accentColor);
        Color? text = ParseColor(textColor);
        StripIndicatorStyle? style = indicator == null ? null : Parse<StripIndicatorStyle>(indicator, "indicator");

        Assignment assignment = await Resolve(host, command, parameters, action, label,
            gesture == DialGesture.StripTap ? ButtonTargets.TouchButton : ButtonTargets.RotaryEncoder);
        bool group = assignment?.Item.Entry.IsCommandGroup == true;
        if (assignment == null && label == null && icon == null && style == null && accent == null && text == null && textSize == null
            && showValue == null && showTapCommand == null && invertTurn == null && clicksPerStep == null && stepsPerClick == null
            && accelerate == null)
            throw new McpException("Nothing to change was given.");
        CommandBinding binding = assignment == null || group ? null : BindingOf(host, assignment);
        if (assignment != null)
            await Approve(host, PlaceOf(host, slot, dial), assignment);

        EnsureNoDialog();
        EnsureRunning(host);
        if (!ReferenceEquals(FindDial(host, dial, slot.PageNumber).Button, slot.Button))
            throw new McpException("The dial page is gone or another workspace is active. Nothing was changed.");

        RotaryButton target = slot.Button;
        if (group)
        {
            if (!await Assign(host.Provider.GetRequiredService<IPanelAssignmentService>(), assignment, target))
                throw new McpException("The action cannot be put on this dial. Nothing was changed.");
        }
        else if (binding != null)
        {
            switch (gesture)
            {
                case DialGesture.Press: target.Command = binding; break;
                case DialGesture.TurnLeft: target.RotaryLeftCommand = binding; break;
                case DialGesture.TurnRight: target.RotaryRightCommand = binding; break;
                case DialGesture.Turn: target.RotaryLeftCommand = target.RotaryRightCommand = binding; break;
                case DialGesture.StripTap: target.StripTapCommand = binding; break;
            }

            if (string.IsNullOrEmpty(target.DisplayText))
                target.DisplayText = assignment.Item.Title;
        }

        target.DisplayText = label ?? target.DisplayText;
        if (icon != null)
            target.StripIcon = icon.Length == 0 ? null : icon;
        target.StripIndicator = style ?? target.StripIndicator;
        target.StripAccentColor = accent ?? target.StripAccentColor;
        target.StripTextColor = text ?? target.StripTextColor;
        target.StripTextSize = textSize ?? target.StripTextSize;
        target.StripShowValue = showValue ?? target.StripShowValue;
        if (showTapCommand is { } tapLook)
            target.StripLook = tapLook ? StripSegmentLook.TapCommand : StripSegmentLook.Dial;
        target.InvertTurn = invertTurn ?? target.InvertTurn;
        target.DetentsPerStep = clicksPerStep ?? target.DetentsPerStep;
        target.StepsPerDetent = stepsPerClick ?? target.StepsPerDetent;
        target.Accelerate = accelerate ?? target.Accelerate;
        await Save(host);
        return Describe(dial, target, host.Provider.GetRequiredService<ICommandRegistry>());
    });

    [McpServerTool(Name = "clear_dial", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Removes the commands and the look of one dial (or the wheel) and saves it.")]
    public Task<string> ClearDial(
        [Description("Dial number, from 1.")] int dial,
        [Description("Dial page. Omit for the page shown.")] int? page = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        ButtonContentReset.ClearRotaryContent(FindDial(host, dial, page).Button);
        await Save(host);
        return "Cleared.";
    });

    [McpServerTool(Name = "set_strip_mode", Destructive = true, OpenWorld = false)]
    [Description("Chooses what the touch strip beside the dials shows on one dial page: the dials, three free tap zones " +
                 "(see set_strip_zone) or a plugin. Nothing of the other modes is lost.")]
    public Task<string> SetStripMode(
        [Description("Left or Right.")] DeckSide side,
        [Description("What the strip shows.")] StripContent mode,
        [Description("For Plugin: id of the strip from list_plugins.")] string plugin = null,
        [Description("Dial page of that side. Omit for the page shown.")] int? page = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        RotaryButtonPage target = FindStripPage(host, side, page);
        if (mode == StripContent.Plugin)
        {
            string id = plugin ?? target.StripPluginId;
            target.StripPluginId = host.Provider.GetRequiredService<ISideStripProviderRegistry>().Get(id ?? string.Empty)?.Id
                                   ?? throw new McpException($"There is no strip plugin '{id}'. Use list_plugins.");
        }
        else if (plugin != null)
        {
            throw new McpException("plugin is only for the mode Plugin.");
        }

        if (mode == StripContent.TapZones)
            EnsureCanvas(host, target, side);
        target.StripMode = ModeOf(mode);
        await Save(host);
        return "Changed.";
    });

    [McpServerTool(Name = "set_strip_zone", Destructive = true, OpenWorld = false)]
    [Description("Puts a command with its icon and label on one of the three tap zones of a side strip, replacing what is there. " +
                 "Switches the strip to TapZones.")]
    public Task<IReadOnlyList<ZoneSummary>> SetStripZone(
        [Description("Left or Right.")] DeckSide side,
        [Description("Zone, 1 at the top to 3 at the bottom.")] int zone,
        [Description("Command name from list_commands.")] string command = null,
        [Description("Values for the parameters of command, by name.")] Dictionary<string, string> parameters = null,
        [Description("Path from list_actions, instead of command.")] string action = null,
        [Description("Text on the zone.")] string label = null,
        [Description("Text colour.")] string textColor = null,
        [Description("Icon colour.")] string iconColor = null,
        [Description("Empty the zone; then give no command.")] bool clear = false,
        [Description("Dial page of that side. Omit for the page shown.")] int? page = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        RotaryButtonPage target = FindStripPage(host, side, page);
        EnsureRange(zone, 1, RotaryButtonPage.StripSegmentCount, "zone");
        Color? text = ParseColor(textColor);
        Color? tint = ParseColor(iconColor);
        Assignment assignment = await Resolve(host, command, parameters, action, label, ButtonTargets.TouchButton);
        if (clear == (assignment != null))
            throw new McpException("Give a command or an action, or set clear.");
        if (assignment != null)
        {
            BindingOf(host, assignment);
            await Approve(host, Loc.Tr("Mcp_PlaceZone", target.PageName, Loc.Tr(side == DeckSide.Left ? "Mcp_Left" : "Mcp_Right"), zone), assignment);
        }

        EnsureNoDialog();
        EnsureRunning(host);
        if (!host.Controller.PageManager.GetRotaryPages(SideOf(side)).Contains(target))
            throw new McpException("The dial page is gone or another workspace is active. Nothing was changed.");

        TouchButton canvas = EnsureCanvas(host, target, side);
        DeviceGeometry geometry = host.Controller.Config.Geometry;
        double height = (double)geometry.PanelHeight / RotaryButtonPage.StripSegmentCount;
        double centre = (zone - 0.5) * height - (geometry.PanelHeight / 2.0);
        List<LayerBase> old = [.. canvas.Layers.Where(l => l is TextLayer or SymbolLayer && Math.Abs(l.PositionY - centre) < height / 2)];
        if (assignment != null)
        {
            HashSet<LayerBase> before = [.. canvas.Layers];
            if (!await host.Provider.GetRequiredService<IPanelAssignmentService>()
                    .AssignToStripSegmentAsync(assignment.Item, target, zone - 1, assignment.Value))
                throw new McpException("The command cannot be put on a strip.");
            foreach (LayerBase layer in canvas.Layers.Where(l => !before.Contains(l)))
            {
                if (layer is TextLayer caption && text is { } textValue)
                    caption.TextColor = textValue;
                if (layer is SymbolLayer symbol && tint is { } tintValue)
                    symbol.Tint = tintValue;
            }
        }
        else
        {
            target.SetStripSegmentCommand(zone - 1, null);
        }

        foreach (LayerBase layer in old)
            canvas.Layers.Remove(layer);
        canvas.RewireLayerHandlers();
        target.StripMode = StripMode.FreeDraw;
        await Save(host);
        return DescribeZones(target, host.Provider.GetRequiredService<ICommandRegistry>());
    });

    [McpServerTool(Name = "set_led_button", Destructive = true, OpenWorld = false)]
    [Description("Changes the command and colour of one LED button (the round or square buttons below the keys) and saves it.")]
    public Task<LedSummary> SetLedButton(
        [Description("Button number from get_layout.")] int button,
        [Description("Command name from list_commands (control Led).")] string command = null,
        [Description("Values for the parameters of command, by name.")] Dictionary<string, string> parameters = null,
        [Description("Path from list_actions (control Led), instead of command.")] string action = null,
        [Description("Colour of the light. #000000 is off.")] string color = null,
        [Description("Remove the command and the colour first.")] bool clear = false,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        SimpleButton target = FindLed(host, button);
        Color? light = ParseColor(color);
        Assignment assignment = await Resolve(host, command, parameters, action, null, ButtonTargets.SimpleButton);
        if (assignment == null && light == null && !clear)
            throw new McpException("Nothing to change was given.");
        if (assignment != null)
        {
            BindingOf(host, assignment);
            await Approve(host, Loc.Tr("Mcp_PlaceLed", button), assignment);
        }

        EnsureNoDialog();
        EnsureRunning(host);
        if (!ReferenceEquals(FindLed(host, button), target))
            throw new McpException("Another profile is active now. Nothing was changed.");
        if (clear)
            ButtonContentReset.ClearSimpleContent(target);
        if (assignment != null && !await Assign(host.Provider.GetRequiredService<IPanelAssignmentService>(), assignment, target))
            throw new McpException("The command cannot be put on this button.");
        target.ButtonColor = light ?? target.ButtonColor;
        await Save(host);
        return Describe(target, button, host.Provider.GetRequiredService<ICommandRegistry>());
    });

    // ───────── Finding them ─────────

    /// <param name="Side">Both for a deck without side strips, and for the wheel.</param>
    /// <param name="PageNumber">Null for the wheel, which has no dial pages.</param>
    private sealed record DialSlot(RotaryButton Button, RotaryButtonPage Page, RotarySide Side, int? PageNumber);

    private static bool HasStrips(DeviceHost host) => host.Controller.PageManager.HasIndependentRotarySides;

    private static bool HasWheel(DeviceHost host) => host.Provider.GetRequiredService<IDeviceService>().Device?.HasWheel == true;

    private static int DialCount(DeviceHost host) => HasStrips(host)
        ? 2 * host.Controller.PageManager.SideRotaryButtonCount
        : host.Provider.GetRequiredService<IDeviceService>().RotaryButtonCount;

    private static IReadOnlyList<RotarySide> SidesOf(DeviceHost host) =>
        HasStrips(host) ? [RotarySide.Left, RotarySide.Right] : DialCount(host) > 0 ? [RotarySide.Both] : [];

    private static RotarySide SideOf(DeckSide side) => side == DeckSide.Left ? RotarySide.Left : RotarySide.Right;

    /// <summary>The number of the first dial on a page of that side.</summary>
    private static int FirstDialOf(DeviceHost host, RotarySide side) =>
        side == RotarySide.Right ? host.Controller.PageManager.SideRotaryButtonCount + 1 : 1;

    private static DialSlot FindDial(DeviceHost host, int number, int? page)
    {
        int count = DialCount(host);
        if (HasWheel(host) && number == count + 1)
        {
            if (page != null)
                throw new McpException("The wheel has no dial pages; it belongs to the touch page or workspace. Omit page.");
            return new DialSlot(host.Controller.Config.CurrentWheelHost?.Wheel
                                ?? throw new McpException("The wheel is not ready."), null, RotarySide.Both, null);
        }

        if (count == 0)
            throw new McpException("This deck has no dials.");
        if (number < 1 || number > count)
            throw new McpException($"There is no dial {number}. The deck has {count}{(HasWheel(host) ? $", and {count + 1} is the wheel" : "")}.");

        RotarySide side = !HasStrips(host) ? RotarySide.Both
            : number < FirstDialOf(host, RotarySide.Right) ? RotarySide.Left : RotarySide.Right;
        (RotaryButtonPage found, int foundNumber) = FindDialPage(host, side, page);
        RotaryButton dial = found.RotaryButtons.ElementAtOrDefault(number - FirstDialOf(host, side))
                            ?? throw new McpException($"The page has no dial {number}.");
        return new DialSlot(dial, found, side, foundNumber);
    }

    private static (RotaryButtonPage Page, int Number) FindDialPage(DeviceHost host, RotarySide side, int? number)
    {
        IPageManager manager = host.Controller.PageManager;
        IReadOnlyList<RotaryButtonPage> pages = manager.GetRotaryPages(side);
        int index = number - 1 ?? manager.GetCurrentRotaryPageIndex(side);
        return index >= 0 && index < pages.Count
            ? (pages[index], index + 1)
            : throw new McpException($"There is no dial page {index + 1}. There are {pages.Count}.");
    }

    private static RotaryButtonPage FindStripPage(DeviceHost host, DeckSide side, int? page) => HasStrips(host)
        ? FindDialPage(host, SideOf(side), page).Page
        : throw new McpException("This deck has no side strips.");

    private static SimpleButton FindLed(DeviceHost host, int number)
    {
        SimpleButton[] buttons = host.Controller.Config.SimpleButtons ?? [];
        return buttons.ElementAtOrDefault(number - 1)
               ?? throw new McpException(buttons.Any(static b => b != null)
                   ? $"There is no LED button {number}. See get_layout."
                   : "This deck has no LED buttons.");
    }

    private static TouchButton EnsureCanvas(DeviceHost host, RotaryButtonPage page, DeckSide side)
    {
        page.StripCanvas ??= new TouchButton(side == DeckSide.Left
            ? LoupedeckDevice.Device.RazerStreamControllerDevice.LeftSideIndex
            : LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex);
        // Redraws the strip when its picture changes; it does nothing on a page that is not shown.
        (host.Controller as LoupedeckLiveSController)?.RegisterStripCanvas(page);
        return page.StripCanvas;
    }

    private static string PlaceOf(DeviceHost host, DialSlot slot, int number) =>
        slot.Page == null ? Loc.Tr("Mcp_PlaceWheel") : Loc.Tr("Mcp_PlaceDial", slot.Page.PageName, number);

    private static StripMode ModeOf(StripContent content) => content switch
    {
        StripContent.TapZones => StripMode.FreeDraw,
        StripContent.Plugin => StripMode.PluginOverride,
        _ => StripMode.Segmented
    };

    // ───────── Describing them ─────────

    private static IReadOnlyList<DialPageSummary> DescribeDialPages(DeviceHost host, ICommandRegistry registry) =>
    [
        .. SidesOf(host).SelectMany(side => host.Controller.PageManager.GetRotaryPages(side).Select((page, index) =>
            new DialPageSummary(side == RotarySide.Both ? null : side.ToString(), index + 1, page.PageName,
                index == host.Controller.PageManager.GetCurrentRotaryPageIndex(side),
                side == RotarySide.Both ? null : page.StripMode switch
                {
                    StripMode.FreeDraw => nameof(StripContent.TapZones),
                    StripMode.PluginOverride => $"{nameof(StripContent.Plugin)} {page.StripPluginId}",
                    _ => nameof(StripContent.Dials)
                },
                [.. page.RotaryButtons.Select((d, i) => Describe(i + FirstDialOf(host, side), d, registry)).Where(static d => !d.IsEmpty)],
                side == RotarySide.Both ? null : DescribeZones(page, registry),
                page.StripCanvas?.Layers is { Count: > 0 } ? DescribeLayers(page.StripCanvas) : null)))
    ];

    private static DialSummary DescribeWheel(DeviceHost host, ICommandRegistry registry) =>
        HasWheel(host) && host.Controller.Config.CurrentWheelHost?.Wheel is { } wheel ? Describe(DialCount(host) + 1, wheel, registry) : null;

    private static DialSummary Describe(int number, RotaryButton dial, ICommandRegistry registry) => new(number, dial.DisplayText,
        Describe(dial.Command, registry), Describe(dial.RotaryLeftCommand, registry), Describe(dial.RotaryRightCommand, registry),
        Describe(dial.StripTapCommand, registry));

    private static IReadOnlyList<ZoneSummary> DescribeZones(RotaryButtonPage page, ICommandRegistry registry) =>
    [
        .. Enumerable.Range(0, RotaryButtonPage.StripSegmentCount)
            .Select(i => new ZoneSummary(i + 1, Describe(page.GetStripSegmentCommand(i), registry))).Where(static z => z.Commands.Count > 0)
    ];

    private static LedSummary Describe(SimpleButton button, int number, ICommandRegistry registry) =>
        new(number, button.Id.ToString(), button.ButtonColor.ToString(), Describe(button.Command, registry),
            button.States.Count > 1 ? [.. button.States.Select(s => Describe(button, s))] : null);

    /// <summary>Draws the strips of the current dial pages into the picture of a touch page.</summary>
    private static SKBitmap WithStrips(SKBitmap page, DeviceHost host)
    {
        LoupedeckConfig config = host.Controller.Config;
        SKBitmap whole = page.Copy();
        if (!HasStrips(host))
            return whole;

        lock (SkiaRenderGate.Sync)
        {
            using SKCanvas canvas = new(whole);
            foreach (RotarySide side in SidesOf(host))
            {
                if (host.Controller.PageManager.GetCurrentRotaryPage(side) is not { } dials)
                    continue;
                int width = config.Geometry.StripWidth;
                int height = config.Geometry.PanelHeight;
                using SKBitmap strip = dials is { StripMode: StripMode.FreeDraw, StripCanvas: { } drawn }
                    ? BitmapHelper.RenderStripCanvas(drawn, config, width, height, side)
                    : BitmapHelper.RenderRotaryStrip(dials, config, width, height, side);
                canvas.DrawBitmap(strip, side == RotarySide.Left ? 0 : config.Geometry.PanelWidth - width, 0);
            }
        }

        return whole;
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<DialGesture>))]
public enum DialGesture
{
    Press,
    TurnLeft,
    TurnRight,
    Turn,
    StripTap
}

[JsonConverter(typeof(JsonStringEnumConverter<DeckSide>))]
public enum DeckSide
{
    Left,
    Right
}

[JsonConverter(typeof(JsonStringEnumConverter<StripContent>))]
public enum StripContent
{
    Dials,
    TapZones,
    Plugin
}

/// <summary>Side and Strip are null on a deck without side strips. Zones are what TapZones runs.</summary>
public sealed record DialPageSummary(string Side, int Page, string Name, bool Shown, string Strip, IReadOnlyList<DialSummary> Dials,
    IReadOnlyList<ZoneSummary> Zones, IReadOnlyList<LayerSummary> StripLayers);

public sealed record DialSummary(int Dial, string Label, IReadOnlyList<AssignedCommand> Press, IReadOnlyList<AssignedCommand> TurnLeft,
    IReadOnlyList<AssignedCommand> TurnRight, IReadOnlyList<AssignedCommand> StripTap)
{
    internal bool IsEmpty => string.IsNullOrEmpty(Label) && Press.Count + TurnLeft.Count + TurnRight.Count + StripTap.Count == 0;
}

public sealed record ZoneSummary(int Zone, IReadOnlyList<AssignedCommand> Commands);
