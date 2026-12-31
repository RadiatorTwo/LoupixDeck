using System.Collections.ObjectModel;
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
    [Description("Changes one dial and saves it. A command goes to one gesture; an action without a command " +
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
        [Description("Run the command after the ones the gesture already has, instead of replacing them.")] bool append = false,
        [Description("Loupedeck CT: put the command on the fn layer of the gesture, which runs while fn is on. An empty command removes it.")] bool fn = false,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        DialSlot slot = FindDial(deck, dial, page);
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

        bool removeFn = RemovesFn(fn, command);
        if (fn)
        {
            EnsureFnLayer(host);
            if (command == null && action == null)
                throw new McpException(FnNeedsCommand);
        }

        Assignment assignment = removeFn ? null : await Resolve(host, command, parameters, action, label,
            gesture == DialGesture.StripTap ? ButtonTargets.TouchButton : ButtonTargets.RotaryEncoder);
        bool group = assignment?.Item.Entry.IsCommandGroup == true;
        if (fn && assignment != null)
            FnBindingOf(host, assignment);
        if (assignment == null && !removeFn && label == null && icon == null && style == null && accent == null && text == null && textSize == null
            && showValue == null && showTapCommand == null && invertTurn == null && clicksPerStep == null && stepsPerClick == null
            && accelerate == null)
            throw new McpException("Nothing to change was given.");
        CommandBinding binding = assignment == null || group ? null : BindingOf(host, assignment);
        if (append && binding == null)
            throw new McpException("append needs a single command.");
        if (assignment != null)
            await Approve(host, PlaceOf(deck, slot, dial), assignment);

        EnsureNoDialog();
        EnsureRunning(host);
        if (!deck.Exists || !ReferenceEquals(FindDial(deck, dial, slot.PageNumber).Button, slot.Button))
            throw new McpException("The dial page is gone. Nothing was changed.");

        RotaryButton target = slot.Button;
        if (group)
        {
            if (!await Assign(host.Provider.GetRequiredService<IPanelAssignmentService>(), assignment, target))
                throw new McpException("The action cannot be put on this dial. Nothing was changed.");
        }
        else if (fn)
        {
            switch (gesture)
            {
                case DialGesture.Press: target.FnCommand = WithFn(target.FnCommand, binding, append); break;
                case DialGesture.TurnLeft: target.FnRotaryLeftCommand = WithFn(target.FnRotaryLeftCommand, binding, append); break;
                case DialGesture.TurnRight: target.FnRotaryRightCommand = WithFn(target.FnRotaryRightCommand, binding, append); break;
                case DialGesture.Turn:
                    target.FnRotaryLeftCommand = WithFn(target.FnRotaryLeftCommand, binding, append);
                    target.FnRotaryRightCommand = WithFn(target.FnRotaryRightCommand, binding, append);
                    break;
            }
        }
        else if (binding != null)
        {
            switch (gesture)
            {
                case DialGesture.Press: target.Command = With(target.Command); break;
                case DialGesture.TurnLeft: target.RotaryLeftCommand = With(target.RotaryLeftCommand); break;
                case DialGesture.TurnRight: target.RotaryRightCommand = With(target.RotaryRightCommand); break;
                case DialGesture.Turn:
                    target.RotaryLeftCommand = With(target.RotaryLeftCommand);
                    target.RotaryRightCommand = With(target.RotaryRightCommand);
                    break;
                case DialGesture.StripTap: target.StripTapCommand = With(target.StripTapCommand); break;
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
        await Save(deck);
        return Describe(dial, target, LookupOf(deck), onStrip);

        CommandBinding With(CommandBinding existing) => append ? new CommandBinding((existing ?? CommandBinding.Empty).Concat(binding)) : binding;
    });

    [McpServerTool(Name = "clear_dial", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Removes the commands and the look of one dial (or the wheel) and saves it.")]
    public Task<string> ClearDial(
        [Description("Dial number, from 1.")] int dial,
        [Description("Dial page. Omit for the page shown.")] int? page = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        ButtonContentReset.ClearRotaryContent(FindDial(deck, dial, page).Button);
        await Save(deck);
        return "Cleared.";
    });

    [McpServerTool(Name = "set_strip_mode", Destructive = true, OpenWorld = false)]
    [Description("Chooses what the touch strip beside the dials shows on one dial page: the dials, three free tap zones " +
                 "(see set_strip_zone) or a plugin. Only Dials shows the labels, icons and values of the dials. Nothing of the other modes is lost.")]
    public Task<string> SetStripMode(
        [Description("Left or Right.")] DeckSide side,
        [Description("What the strip shows.")] StripContent mode,
        [Description("For Plugin: id of the strip from list_plugins.")] string plugin = null,
        [Description("Dial page of that side. Omit for the page shown.")] int? page = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        RotaryButtonPage target = FindStripPage(deck, side, page);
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
            EnsureCanvas(deck, target, side);
        target.StripMode = ModeOf(mode);
        await Save(deck);
        return mode == StripContent.TapZones && !ShowsDials(target)
            ? "Changed. The strip no longer shows the labels, icons and values of its dials; the mode Dials does."
            : "Changed.";
    });

    [McpServerTool(Name = "set_strip_zone", Destructive = true, OpenWorld = false)]
    [Description("Puts a command with its icon and label on one of the three tap zones of a side strip, replacing what is there. " +
                 "Switches the strip to TapZones, which hides the labels, icons and values of the dials.")]
    public Task<IReadOnlyList<ZoneSummary>> SetStripZone(
        [Description("Left or Right.")] DeckSide side,
        [Description("Zone, 1 at the top to 3 at the bottom.")] int zone,
        [Description("Command name from list_commands.")] string command = null,
        [Description("Values for the parameters of command, by name.")] Dictionary<string, string> parameters = null,
        [Description("Path from list_actions, instead of command.")] string action = null,
        [Description("Text on the zone.")] string label = null,
        [Description("Text colour.")] string textColor = null,
        [Description("Icon colour. Without effect on a command that brings no icon.")] string iconColor = null,
        [Description("Empty the zone; then give no command.")] bool clear = false,
        [Description("Dial page of that side. Omit for the page shown.")] int? page = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        RotaryButtonPage target = FindStripPage(deck, side, page);
        EnsureRange(zone, 1, RotaryButtonPage.StripSegmentCount, "zone");
        Color? text = ParseColor(textColor);
        Color? tint = ParseColor(iconColor);
        Assignment assignment = await Resolve(host, command, parameters, action, label, ButtonTargets.TouchButton);
        if (clear == (assignment != null))
            throw new McpException("Give a command or an action, or set clear.");
        if (assignment != null)
        {
            BindingOf(host, assignment);
            await Approve(host, Loc.Tr("Mcp_PlaceZone", deck.Prefix + target.PageName, Loc.Tr(side == DeckSide.Left ? "Mcp_Left" : "Mcp_Right"), zone), assignment);
        }

        EnsureNoDialog();
        EnsureRunning(host);
        if (!deck.Exists || !deck.DialPages(SideOf(side)).Contains(target))
            throw new McpException("The dial page is gone. Nothing was changed.");

        TouchButton canvas = EnsureCanvas(deck, target, side);
        DeviceGeometry geometry = host.Controller.Config.Geometry;
        double height = (double)geometry.PanelHeight / RotaryButtonPage.StripSegmentCount;
        double centre = (zone - 0.5) * height - (geometry.PanelHeight / 2.0);
        List<LayerBase> old = [.. canvas.Layers.Where(l => l is TextLayer or SymbolLayer && Math.Abs(l.PositionY - centre) < height / 2)];
        if (assignment != null)
        {
            HashSet<LayerBase> before = [.. canvas.Layers];
            if (!await host.Provider.GetRequiredService<IPanelAssignmentService>()
                    .AssignToStripSegmentAsync(assignment.Row, target, zone - 1, assignment.Value))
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
        await Save(deck);
        return DescribeZones(target, LookupOf(deck));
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
        [Description("Run the command after the ones already there, instead of replacing them. The look stays.")] bool append = false,
        [Description("Name of the state to edit, when there are several. Omit for the state shown.")] string state = null,
        [Description(FnHint)] bool fn = false,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        SimpleButton target = FindLed(deck, button);
        Color? light = ParseColor(color);
        if (state != null && clear)
            throw new McpException("clear removes every state, so do not give one.");
        if (append && command == null && action == null)
            throw new McpException("append needs a command.");
        // Fixed before anything is awaited: a press may switch the state.
        ButtonState edited = StateOf(target, state);
        bool removeFn = RemovesFn(fn, command);
        if (fn)
        {
            EnsureFnLayer(host);
            if (clear || (command == null && action == null))
                throw new McpException(FnNeedsCommand);
            // An fn key without a command of its own is what turns the layer on.
            if (target.Id is LoupedeckDevice.Constants.ButtonType.CT_FN_L or LoupedeckDevice.Constants.ButtonType.CT_FN_R && CommandBinding.IsNullOrEmpty(target.Command))
                throw new McpException("This is an fn key. It takes an fn command only once it has a command of its own.");
        }

        Assignment assignment = removeFn ? null : await Resolve(host, command, parameters, action, null, ButtonTargets.SimpleButton);
        if (assignment == null && !removeFn && light == null && !clear)
            throw new McpException("Nothing to change was given.");
        if (assignment != null)
        {
            _ = fn ? FnBindingOf(host, assignment) : BindingOf(host, assignment);
            await Approve(host, deck.Prefix + Loc.Tr("Mcp_PlaceLed", button), assignment);
        }

        EnsureNoDialog();
        EnsureRunning(host);
        if (!deck.Exists || !ReferenceEquals(FindLed(deck, button), target))
            throw new McpException("The button is gone. Nothing was changed.");
        if (!target.States.Contains(edited))
            throw new McpException("The button was changed meanwhile. Nothing was changed.");
        if (clear)
        {
            ButtonContentReset.ClearSimpleContent(target);
            edited = target.ActiveState;
        }

        if (fn)
            edited.FnCommand = WithFn(edited.FnCommand, assignment == null ? null : FnBindingOf(host, assignment), append);
        else if (assignment != null && !await AssignTo(host, assignment, target, edited, append))
            throw new McpException("The command cannot be put on this button.");
        if (!target.States.Contains(edited))
            edited = target.ActiveState;
        edited.LedColor = light ?? edited.LedColor;
        await Save(deck);
        return Describe(target, button, LookupOf(deck), edited);
    });

    [McpServerTool(Name = "set_fn_layer", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Loupedeck CT: changes how the fn keys of a profile work and saves it. Only the given options change. The fn keys are the " +
                 "LED buttons without a command; what the controls run while fn is on is set with fn of set_button, set_dial and set_led_button. " +
                 "Returns the previous options, because undo does not cover them: to go back, set those again. get_layout tells the current ones.")]
    public Task<FnLayerSummary> SetFnLayer(
        [Description("True keeps fn on until an fn key is pressed again; false only while one is held.")] bool? latch = null,
        [Description("Colour of the LED buttons with an fn command while fn is on. The others go dark.")] string ledColor = null,
        [Description("While fn is on, an LED button without an fn command does nothing instead of running its own command.")] bool? skipUnbound = null,
        [Description("Pressing both fn keys together keeps fn on and stops the swipes on the wheel, until both are pressed together again.")] bool? chordLock = null,
        [Description("Profile name. Omit for the active profile.")] string profile = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        EnsureFnLayer(host);
        EnsureNotCompanion(host);
        Profile target = FindProfile(host, profile);
        Color? light = ParseColor(ledColor);
        if (latch == null && light == null && skipUnbound == null && chordLock == null)
            throw new McpException("Nothing to change was given.");

        FnLayerSummary before = DescribeFnLayer(target);
        target.FnLatch = latch ?? target.FnLatch;
        target.FnLedColor = light ?? target.FnLedColor;
        target.FnSkipUnbound = skipUnbound ?? target.FnSkipUnbound;
        target.FnChordLock = chordLock ?? target.FnChordLock;
        await Save(host);
        return before;
    });

    private static FnLayerSummary DescribeFnLayer(Profile profile) =>
        new(profile.FnLatch, profile.FnLedColor.ToString(), profile.FnSkipUnbound, profile.FnChordLock);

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

    private static DialSlot FindDial(Deck deck, int number, int? page)
    {
        DeviceHost host = deck.Host;
        int count = DialCount(host);
        if (HasWheel(host) && number == count + 1)
        {
            if (page != null)
                throw new McpException("The wheel has no dial pages; it belongs to the touch page or workspace. Omit page.");
            return new DialSlot(deck.WheelHost?.Wheel
                                ?? throw new McpException("The wheel is not ready."), null, RotarySide.Both, null);
        }

        if (count == 0)
            throw new McpException("This deck has no dials.");
        if (number < 1 || number > count)
            throw new McpException($"There is no dial {number}. The deck has {count}{(HasWheel(host) ? $", and {count + 1} is the wheel" : "")}.");

        RotarySide side = !HasStrips(host) ? RotarySide.Both
            : number < FirstDialOf(host, RotarySide.Right) ? RotarySide.Left : RotarySide.Right;
        (RotaryButtonPage found, int foundNumber) = FindDialPage(deck, side, page);
        RotaryButton dial = found.RotaryButtons.ElementAtOrDefault(number - FirstDialOf(host, side))
                            ?? throw new McpException($"The page has no dial {number}.");
        return new DialSlot(dial, found, side, foundNumber);
    }

    private static (RotaryButtonPage Page, int Number) FindDialPage(Deck deck, RotarySide side, int? number)
    {
        ObservableCollection<RotaryButtonPage> pages = deck.DialPages(side);
        int index = number - 1 ?? deck.CurrentDialPage(side);
        return index >= 0 && index < pages.Count
            ? (pages[index], index + 1)
            : throw new McpException($"There is no dial page {index + 1}. There are {pages.Count}.");
    }

    private static RotaryButtonPage FindStripPage(Deck deck, DeckSide side, int? page) => HasStrips(deck.Host)
        ? FindDialPage(deck, SideOf(side), page).Page
        : throw new McpException("This deck has no side strips.");

    private static SimpleButton FindLed(Deck deck, int number)
    {
        SimpleButton[] buttons = deck.Profile.SimpleButtons ?? [];
        return buttons.ElementAtOrDefault(number - 1)
               ?? throw new McpException(buttons.Any(static b => b != null)
                   ? $"There is no LED button {number}. See get_layout."
                   : deck.IsShown ? "This deck has no LED buttons."
                   : "This profile has no LED buttons yet. They are made when it is shown for the first time.");
    }

    private static TouchButton EnsureCanvas(Deck deck, RotaryButtonPage page, DeckSide side)
    {
        page.StripCanvas ??= new TouchButton(side == DeckSide.Left
            ? LoupedeckDevice.Device.RazerStreamControllerDevice.LeftSideIndex
            : LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex);
        // Redraws the strip when its picture changes; it does nothing on a page that is not shown.
        (deck.Host.Controller as LoupedeckLiveSController)?.RegisterStripCanvas(page);
        return page.StripCanvas;
    }

    private static string PlaceOf(Deck deck, DialSlot slot, int number) => deck.Prefix + (
        slot.Page == null ? Loc.Tr("Mcp_PlaceWheel") : Loc.Tr("Mcp_PlaceDial", slot.Page.PageName, number));

    private static StripMode ModeOf(StripContent content) => content switch
    {
        StripContent.TapZones => StripMode.FreeDraw,
        StripContent.Plugin => StripMode.PluginOverride,
        _ => StripMode.Segmented
    };

    // ───────── Describing them ─────────

    private static IReadOnlyList<DialPageSummary> DescribeDialPages(Deck deck, Lookup lookup) =>
    [
        .. SidesOf(deck.Host).SelectMany(side => deck.DialPages(side).Select((page, index) =>
            new DialPageSummary(side == RotarySide.Both ? null : side.ToString(), index + 1, page.PageName,
                deck.IsShown && index == deck.CurrentDialPage(side),
                side == RotarySide.Both ? null : page.StripMode switch
                {
                    StripMode.FreeDraw => nameof(StripContent.TapZones),
                    StripMode.PluginOverride => $"{nameof(StripContent.Plugin)} {page.StripPluginId}",
                    _ => nameof(StripContent.Dials)
                },
                [.. page.RotaryButtons.Select((d, i) => (Dial: d, Number: i + FirstDialOf(deck.Host, side))).Where(static d => !ButtonSnapshot.IsEmpty(d.Dial))
                    .Select(d => Describe(d.Number, d.Dial, lookup, side != RotarySide.Both))],
                side == RotarySide.Both ? null : DescribeZones(page, lookup),
                page.StripCanvas?.Layers is { Count: > 0 } ? DescribeLayers(page.StripCanvas.ActiveState) : null)))
    ];

    private static DialSummary DescribeWheel(Deck deck, Lookup lookup) =>
        HasWheel(deck.Host) && deck.WheelHost?.Wheel is { } wheel ? Describe(DialCount(deck.Host) + 1, wheel, lookup, onStrip: false) : null;

    private static DialSummary Describe(int number, RotaryButton dial, Lookup lookup, bool onStrip) => new(number, dial.DisplayText,
        Describe(dial.Command, lookup), Describe(dial.RotaryLeftCommand, lookup), Describe(dial.RotaryRightCommand, lookup),
        Describe(dial.StripTapCommand, lookup),
        onStrip
            ? new StripLookSummary(dial.StripIcon, dial.StripIndicator.ToString(), dial.StripAccentColor.ToString(), dial.StripTextColor.ToString(),
                dial.StripTextSize, dial.StripShowValue, dial.StripLook == StripSegmentLook.TapCommand)
            : null,
        dial.InvertTurn || dial.Accelerate || dial.DetentsPerStep != 1 || dial.StepsPerDetent != 1
            ? new TurningSummary(dial.InvertTurn, dial.DetentsPerStep, dial.StepsPerDetent, dial.Accelerate)
            : null)
    {
        FnPress = DescribeFn(dial.FnCommand, lookup),
        FnTurnLeft = DescribeFn(dial.FnRotaryLeftCommand, lookup),
        FnTurnRight = DescribeFn(dial.FnRotaryRightCommand, lookup)
    };

    private static IReadOnlyList<ZoneSummary> DescribeZones(RotaryButtonPage page, Lookup lookup) =>
    [
        .. Enumerable.Range(0, RotaryButtonPage.StripSegmentCount)
            .Select(i => new ZoneSummary(i + 1, Describe(page.GetStripSegmentCommand(i), lookup))).Where(static z => z.Commands.Count > 0)
    ];

    private static LedSummary Describe(SimpleButton button, int number, Lookup lookup, ButtonState state = null)
    {
        ButtonState described = state ?? button.ActiveState;
        return new LedSummary(number, button.Id.ToString(), button.States.Count > 1 ? described.Name : null, described.LedColor.ToString(),
            Describe(described.Command, lookup), button.States.Count > 1
                ? [
                    .. button.States.Select(s => s == described ? Describe(button, s)
                        : Describe(button, s) with
                        {
                            Color = s.LedColor.ToString(), Commands = OtherCommands(s, described, lookup), FnCommands = DescribeFn(s.FnCommand, lookup)
                        })
                ]
                : null)
        {
            FnCommands = DescribeFn(described.FnCommand, lookup),
            ResetOnRestart = button.States.Count > 1 && !button.ResetOnRestart ? false : null,
            ResetOnWorkspaceChange = button.States.Count > 1 && button.ResetOnWorkspaceChange ? true : null
        };
    }

    /// <summary>The dial pages to draw on the strips: these, or the current ones. A workspace that was never shown may have none yet.</summary>
    private static List<(RotarySide Side, RotaryButtonPage Dials)> StripsOf(Deck deck, int? leftPage, int? rightPage) => !HasStrips(deck.Host) ? [] :
    [
        .. SidesOf(deck.Host).Where(s => deck.DialPages(s).Count > 0 || (s == RotarySide.Left ? leftPage : rightPage) != null)
            .Select(s => (s, FindDialPage(deck, s, s == RotarySide.Left ? leftPage : rightPage).Page))
    ];

    /// <summary>True when the strip of a page draws its dials: always but for tap zones without a layer for them.</summary>
    private static bool ShowsDials(RotaryButtonPage page) => page.StripMode != StripMode.FreeDraw
        || page.StripCanvas?.Layers?.Any(static l => l.Visible && BitmapHelper.ReadsDial(l)) == true;

    private static readonly TimeSpan DialValueTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Asks the plugins for the values the strips show, and tells the numbers of the dials that got none. Not to be done while
    /// drawing: a plugin may wait for something that draws.</summary>
    private static async Task<(Dictionary<RotaryButton, AdjustmentValue> Values, List<int> Silent)> ReadDialValues(DeviceHost host,
        List<(RotarySide Side, RotaryButtonPage Dials)> strips)
    {
        ICommandService commands = host.Provider.GetRequiredService<ICommandService>();
        var dials = strips.Where(static s => ShowsDials(s.Dials))
            .SelectMany(s => s.Dials.RotaryButtons.Select((d, i) => (Dial: d, Number: i + FirstDialOf(host, s.Side))))
            .Select(d => (d.Dial, d.Number, Commands: d.Dial.DialCommands().Where(c => commands.GetAdjustmentOwner(c) != null).ToList()))
            .Where(static d => d.Commands.Count > 0).ToList();

        var read = dials.Select(d => (d.Dial, d.Number, Value: Task.Run(() =>
        {
            try
            {
                return d.Commands.Select(c => commands.GetAdjustmentValue(c, d.Number - 1)).FirstOrDefault(static v => v != null);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"MCP: reading the value of dial {d.Number} failed: {ex.Message}");
                return null;
            }
        }))).ToList();
        await Task.WhenAny(Task.WhenAll(read.Select(static r => r.Value)), Task.Delay(DialValueTimeout));

        var known = read.Where(static r => r.Value.IsCompleted && r.Value.Result != null).ToList();
        return (known.ToDictionary(static r => r.Dial, static r => r.Value.Result.Value), [.. read.Except(known).Select(static r => r.Number)]);
    }

    /// <summary>Draws strips into the picture of a touch page, over the wallpapers of <paramref name="wallpaperPage"/>.</summary>
    private static SKBitmap WithStrips(SKBitmap page, LoupedeckConfig config, TouchButtonPage wallpaperPage,
        List<(RotarySide Side, RotaryButtonPage Dials)> strips, Dictionary<RotaryButton, AdjustmentValue> values)
    {
        SKBitmap whole = page.Copy();

        lock (SkiaRenderGate.Sync)
        {
            using SKCanvas canvas = new(whole);
            foreach ((RotarySide side, RotaryButtonPage dials) in strips)
            {
                int width = config.Geometry.StripWidth;
                int height = config.Geometry.PanelHeight;
                using SKBitmap strip = dials is { StripMode: StripMode.FreeDraw, StripCanvas: { } drawn }
                    ? BitmapHelper.RenderStripCanvas(drawn, config, width, height, side, drawBackground: false,
                        zone => new DialRenderContext(dials.RotaryButtons.ElementAtOrDefault(zone)?.DisplayText, ValueOf(zone)))
                    : BitmapHelper.RenderRotaryStrip(dials, config, width, height, side, valueFor: ValueOf, drawBackground: false);
                SKRect place = SKRect.Create(side == RotarySide.Left ? 0 : config.Geometry.PanelWidth - width, 0, width, height);
                WallpaperSlot own = side == RotarySide.Left ? wallpaperPage.LeftWallpaper : wallpaperPage.RightWallpaper;
                if (BitmapHelper.GetOrBakeSlot(own, width, height) is { } ownPicture)
                    DrawWallpaper(ownPicture, new SKRect(0, 0, ownPicture.Width, ownPicture.Height), own.Opacity);
                else if (BitmapHelper.GetOrBakeSlot(wallpaperPage.MainWallpaper, config.Geometry.PanelWidth, height) is { } main)
                    DrawWallpaper(main, place, wallpaperPage.MainWallpaper.Opacity);
                else if (dials is { StripMode: StripMode.FreeDraw, StripCanvas: { } empty })
                    using (SKPaint back = new() { Color = new SKColor(empty.BackColor.R, empty.BackColor.G, empty.BackColor.B, empty.BackColor.A) })
                        canvas.DrawRect(place, back);
                canvas.DrawBitmap(strip, place.Left, 0);

                AdjustmentValue? ValueOf(int index) =>
                    dials.RotaryButtons.ElementAtOrDefault(index) is { } dial && values.TryGetValue(dial, out AdjustmentValue value) ? value : null;

                void DrawWallpaper(SKBitmap picture, SKRect from, double darken)
                {
                    canvas.DrawBitmap(picture, from, place);
                    using SKPaint dim = new() { Color = new SKColor(0, 0, 0, (byte)(255 * darken)) };
                    canvas.DrawRect(place, dim);
                }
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
    IReadOnlyList<AssignedCommand> TurnRight, IReadOnlyList<AssignedCommand> StripTap, StripLookSummary StripLook, TurningSummary Turning)
{
    /// <summary>What the gestures run while fn is on. Only on a Loupedeck CT, and only when set.</summary>
    public IReadOnlyList<AssignedCommand> FnPress { get; init; }

    /// <inheritdoc cref="FnPress"/>
    public IReadOnlyList<AssignedCommand> FnTurnLeft { get; init; }

    /// <inheritdoc cref="FnPress"/>
    public IReadOnlyList<AssignedCommand> FnTurnRight { get; init; }
}

/// <summary>How a dial looks on the side strip; the names are those of set_dial.</summary>
public sealed record StripLookSummary(string Icon, string Indicator, string AccentColor, string TextColor, int TextSize, bool ShowValue,
    bool ShowTapCommand);

/// <summary>What a turn of a dial does with its clicks; null when nothing was changed.</summary>
public sealed record TurningSummary(bool InvertTurn, int ClicksPerStep, int StepsPerClick, bool Accelerate);

public sealed record ZoneSummary(int Zone, IReadOnlyList<AssignedCommand> Commands);

/// <summary>How the fn keys of a profile work, on a Loupedeck CT. See set_fn_layer.</summary>
public sealed record FnLayerSummary(bool Latch, string LedColor, bool SkipUnbound, bool ChordLock);
