using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Registry;
using LoupixDeck.Services.AppLauncher;
using LoupixDeck.Services.Commands;
using LoupixDeck.ViewModels.ActionPanel;
using SkiaSharp;

namespace LoupixDeck.Services.Actions;

/// <summary>
/// Writes a row from the main window's side panel onto a device button. The panel offers two kinds
/// of row — an installed application and a catalogue command — and three kinds of target, so this
/// is where the two are matched up.
/// </summary>
public interface IPanelAssignmentService
{
    /// <summary>
    /// True when <paramref name="item"/> can be put on <paramref name="target"/>. Commands declare
    /// the button types they support, and a target the command does not support is rejected here
    /// rather than silently writing a command the button can never run.
    /// </summary>
    bool CanAssign(PanelItemViewModel item, LoupedeckButton target);

    /// <summary>
    /// Puts <paramref name="item"/> on <paramref name="target"/>, replacing whatever was there.
    /// Returns false when nothing was written — an unsupported combination, or an application whose
    /// launch command could not be built. The caller owns saving and repainting.
    /// </summary>
    Task<bool> AssignAsync(PanelItemViewModel item, LoupedeckButton target);

    /// <summary>
    /// True when assigning <paramref name="item"/> needs a value typed by the user first (a shell
    /// command line, a web address). <paramref name="prompt"/> then names the question to ask.
    /// </summary>
    bool NeedsParameter(PanelItemViewModel item, out PanelParameterPrompt prompt);

    /// <summary>
    /// Like <see cref="AssignAsync(PanelItemViewModel, LoupedeckButton)"/>, for an item that
    /// <see cref="NeedsParameter"/> reported. Returns false and writes nothing when the value is not
    /// usable.
    /// </summary>
    Task<bool> AssignAsync(PanelItemViewModel item, LoupedeckButton target, string parameterValue);

    /// <summary>
    /// True when <paramref name="item"/> can go into one tap zone of a FreeDraw side strip: an
    /// application, or a single command a touch key can run.
    /// </summary>
    bool CanAssignToStripSegment(PanelItemViewModel item);

    /// <summary>
    /// Puts <paramref name="item"/> into tap zone <paramref name="segment"/> (0 top .. 2 bottom) of
    /// <paramref name="page"/>'s FreeDraw strip: the zone's command is replaced, and the item's icon
    /// is added to the strip canvas, centred in that zone. The other zones and every existing layer
    /// are left alone. <paramref name="parameterValue"/> is the value an item reported by
    /// <see cref="NeedsParameter"/> needs, and null otherwise. Returns false when nothing was written.
    /// </summary>
    Task<bool> AssignToStripSegmentAsync(PanelItemViewModel item, RotaryButtonPage page, int segment,
        string parameterValue = null);

    /// <summary>
    /// True when <paramref name="item"/> can be added to the end of <paramref name="target"/>'s
    /// command sequence: a single command (an application, a catalogue command or a folder) the
    /// target supports. A rotary group or a preset fills a whole dial and cannot be appended.
    /// </summary>
    bool CanAppend(PanelItemViewModel item, LoupedeckButton target);

    /// <summary>
    /// Adds <paramref name="item"/>'s command to the end of <paramref name="target"/>'s command
    /// sequence (issue #680). Layers, states and labels stay as they are. On a dial the sequence
    /// is the press action. <paramref name="parameterValue"/> is the value an item reported by
    /// <see cref="NeedsParameter"/> needs, and null otherwise. Returns false when nothing was written.
    /// </summary>
    Task<bool> AppendAsync(PanelItemViewModel item, LoupedeckButton target, string parameterValue = null);

    /// <summary>
    /// Like <see cref="AppendAsync"/>, for tap zone <paramref name="segment"/> of
    /// <paramref name="page"/>'s FreeDraw strip. The strip canvas is left alone.
    /// </summary>
    bool AppendToStripSegment(PanelItemViewModel item, RotaryButtonPage page, int segment,
        string parameterValue = null);
}

/// <inheritdoc cref="IPanelAssignmentService"/>
public sealed class PanelAssignmentService(
    ICommandBuilder commandBuilder,
    ICommandRegistry commandRegistry,
    ICommandStateMaterializer stateMaterializer,
    IAssetService assetService,
    IAppIconExtractor appIcons,
    IDeviceService deviceService,
    DeviceGeometry geometry,
    Folders.ICustomFolderService folders,
    IButtonStateService buttonStates = null) : IPanelAssignmentService
{
    private readonly DeviceGeometry _geometry = geometry ?? DeviceGeometry.Default;

    public bool CanAssign(PanelItemViewModel item, LoupedeckButton target)
    {
        ButtonTargets? kind = TargetKind(target);
        if (item == null || kind == null)
            return false;

        return item switch
        {
            // An application is a plain launch command, which every button type can run.
            AppPanelItemViewModel => true,
            // A rotary group fills a dial's three actions at once and means nothing anywhere else.
            ActionPanelItemViewModel { Entry.IsCommandGroup: true } => kind == ButtonTargets.RotaryEncoder,
            // Same for a preset, which is a rotary group the user named and saved.
            DialPresetPanelItemViewModel => kind == ButtonTargets.RotaryEncoder,
            // A custom folder (issue #249) opens on a key or an LED button, unless it is the folder
            // shown right now or one it was opened through, which would make a cycle.
            ViewModels.FolderPanel.FolderNodeViewModel folder =>
                kind is ButtonTargets.TouchButton or ButtonTargets.SimpleButton && folders.CanLink(folder.Folder.Id, anyWorkspace: true),
            ActionPanelItemViewModel action => Supports(action, kind.Value),
            _ => false
        };
    }

    public async Task<bool> AssignAsync(PanelItemViewModel item, LoupedeckButton target)
    {
        // A prompting command without its value would write the menu entry's name as the parameter.
        if (!CanAssign(item, target) || NeedsParameter(item, out _))
            return false;

        return item switch
        {
            AppPanelItemViewModel app => await AssignAppAsync(app, target),
            ActionPanelItemViewModel action => AssignAction(action, target),
            DialPresetPanelItemViewModel preset =>
                ApplyRotaryGroup(preset.Preset.ToRotaryGroup(), (RotaryButton)target, preset.Title),
            ViewModels.FolderPanel.FolderNodeViewModel folder =>
                ApplyCommand(Folders.FolderCommand.Build(folder.Folder.Id), folder.Folder.Name, "folder", target),
            _ => false
        };
    }

    public bool NeedsParameter(PanelItemViewModel item, out PanelParameterPrompt prompt)
    {
        prompt = item is ActionPanelItemViewModel { Entry.IsCommandGroup: false } action
            ? PanelParameterPrompts.For(action.Entry.Command)
            : null;
        return prompt != null;
    }

    public Task<bool> AssignAsync(PanelItemViewModel item, LoupedeckButton target, string parameterValue)
    {
        if (!CanAssign(item, target) || !NeedsParameter(item, out _)
            || item is not ActionPanelItemViewModel action
            || !PanelParameterPrompts.TryBuild(action.Entry.Command, parameterValue, out string command, out string label))
            return Task.FromResult(false);

        return Task.FromResult(ApplyCommand(command, label, action.SymbolId, target));
    }

    // ── Applications ───────────────────────────────────────────────────────

    private async Task<bool> AssignAppAsync(AppPanelItemViewModel item, LoupedeckButton target)
    {
        InstalledApp app = item.App;
        string command = AppAssignment.BuildLaunchCommand(app);
        if (string.IsNullOrEmpty(command))
            return false;

        if (target is not TouchButton touch)
            return AssignCommandOnly(command, app.Name, target);

        // Resolve and import the icon before the button is touched, so a failed extraction cannot
        // leave it half-applied — the same order the button editor's app assignment uses.
        string relative = await ImportIconAsync(app);

        SKBitmap icon = string.IsNullOrEmpty(relative) ? null : assetService.Load(relative);
        AppAssignment.ApplyToTouchButton(touch, app, relative, icon, replaceLayers: true, layerName: app.Name,
            keySizePx: _geometry.KeySize);

        ReconcileStates(touch);
        return true;
    }

    /// <summary>Extracts and imports <paramref name="app"/>'s icon. Returns its asset path, or null
    /// when there is none — the launch command works without it, so a failure is not fatal.</summary>
    private async Task<string> ImportIconAsync(InstalledApp app)
    {
        try
        {
            string iconFile = await appIcons.GetIconFileAsync(app);
            if (!string.IsNullOrEmpty(iconFile) && File.Exists(iconFile))
                return assetService.Import(iconFile);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ActionPanel] Icon for '{app.Name}' could not be imported: {ex.Message}");
        }

        return null;
    }

    // ── Side-strip tap zones ───────────────────────────────────────────────

    public bool CanAssignToStripSegment(PanelItemViewModel item) => item switch
    {
        AppPanelItemViewModel => true,
        // A tap zone runs one command chain; a rotary group or a preset fills a dial.
        ActionPanelItemViewModel { Entry.IsCommandGroup: true } => false,
        // The button editor offers a strip's tap zones the touch-key catalogue, so the panel does too.
        ActionPanelItemViewModel action => Supports(action, ButtonTargets.TouchButton),
        _ => false
    };

    public async Task<bool> AssignToStripSegmentAsync(PanelItemViewModel item, RotaryButtonPage page,
        int segment, string parameterValue = null)
    {
        if (page?.StripCanvas is not { } canvas || segment < 0 || segment >= RotaryButtonPage.StripSegmentCount
            || !CanAssignToStripSegment(item) || NeedsParameter(item, out _) != (parameterValue != null))
            return false;

        int width = _geometry.StripWidth;
        int height = _geometry.PanelHeight;
        int segmentHeight = height / RotaryButtonPage.StripSegmentCount;
        if (width <= 0 || segmentHeight <= 0)
            return false;

        // Layer positions are offsets from the canvas centre; this one is the zone's centre.
        int offsetY = (int)Math.Round(((segment + 0.5) * height / RotaryButtonPage.StripSegmentCount) - (height / 2.0));

        CommandBinding command;
        List<Models.Layers.LayerBase> layers;

        if (item is AppPanelItemViewModel appItem)
        {
            InstalledApp app = appItem.App;
            command = AppAssignment.BuildLaunchCommand(app);
            if (CommandBinding.IsNullOrEmpty(command))
                return false;

            string relative = await ImportIconAsync(app);
            layers = [];
            if (!string.IsNullOrEmpty(relative))
            {
                // Fitted against the canvas's short edge, which is what the renderer resolves.
                layers.Add(AppAssignment.CreateIconSymbol(app.Name, relative, assetService.Load(relative),
                    AppAssignment.IconScaleFor(AppAssignment.StripIconSizePx, Math.Min(width, height))));
            }
        }
        else
        {
            ActionPanelItemViewModel action = (ActionPanelItemViewModel)item;
            string label = action.Title;
            ButtonLayoutDescriptor layout = null;

            if (parameterValue != null)
            {
                if (!PanelParameterPrompts.TryBuild(action.Entry.Command, parameterValue, out string prompted, out label))
                    return false;
                command = prompted;
            }
            else
            {
                command = CommandBinding.Of(commandBuilder.CreateCallFromMenuEntry(action.Entry));
                layout = commandRegistry.Get(action.Entry.Command)?.Info?.ButtonLayout;
            }

            if (CommandBinding.IsNullOrEmpty(command))
                return false;

            layers = ActionAssignment.CreateLayers(label, action.SymbolId, width, segmentHeight, layout, assetService);
        }

        page.SetStripSegmentCommand(segment, command);

        foreach (Models.Layers.LayerBase layer in layers)
        {
            layer.PositionY += offsetY;
            canvas.Layers.Add(layer);
        }

        canvas.RewireLayerHandlers();
        return true;
    }

    // ── Appending to a sequence ────────────────────────────────────────────

    public bool CanAppend(PanelItemViewModel item, LoupedeckButton target) =>
        CanAssign(item, target) && IsSingleCommand(item);

    public Task<bool> AppendAsync(PanelItemViewModel item, LoupedeckButton target, string parameterValue = null)
    {
        if (!CanAppend(item, target) || !TryBuildCommand(item, parameterValue, out CommandBinding command))
            return Task.FromResult(false);

        target.Command = AppendToChain(target.Command, command);
        return Task.FromResult(true);
    }

    public bool AppendToStripSegment(PanelItemViewModel item, RotaryButtonPage page, int segment,
        string parameterValue = null)
    {
        if (page == null || segment < 0 || segment >= RotaryButtonPage.StripSegmentCount
            || !CanAssignToStripSegment(item) || !TryBuildCommand(item, parameterValue, out CommandBinding command))
            return false;

        page.SetStripSegmentCommand(segment, AppendToChain(page.GetStripSegmentCommand(segment), command));
        return true;
    }

    private static bool IsSingleCommand(PanelItemViewModel item) => item switch
    {
        AppPanelItemViewModel => true,
        ViewModels.FolderPanel.FolderNodeViewModel => true,
        ActionPanelItemViewModel { Entry.IsCommandGroup: false } => true,
        _ => false
    };

    /// <summary>
    /// Builds the command <paramref name="item"/> stands for, without touching any button.
    /// A prompting command needs <paramref name="parameterValue"/>; any other item must come
    /// without one.
    /// </summary>
    private bool TryBuildCommand(PanelItemViewModel item, string parameterValue, out CommandBinding command)
    {
        command = null;
        if (NeedsParameter(item, out _) != (parameterValue != null))
            return false;

        switch (item)
        {
            case AppPanelItemViewModel app:
                command = AppAssignment.BuildLaunchCommand(app.App);
                break;

            case ViewModels.FolderPanel.FolderNodeViewModel folder:
                command = Folders.FolderCommand.Build(folder.Folder.Id);
                break;

            case ActionPanelItemViewModel { Entry.IsCommandGroup: false } action:
                if (parameterValue != null)
                {
                    PanelParameterPrompts.TryBuild(action.Entry.Command, parameterValue, out string prompted, out _);
                    command = prompted;
                }
                else
                {
                    command = CommandBinding.Of(commandBuilder.CreateCallFromMenuEntry(action.Entry));
                }

                break;
        }

        return !CommandBinding.IsNullOrEmpty(command);
    }

    private static CommandBinding AppendToChain(CommandBinding chain, CommandBinding command) =>
        CommandBinding.IsNullOrEmpty(chain) ? command : chain.Append(command);

    // ── Catalogue commands ─────────────────────────────────────────────────

    private bool AssignAction(ActionPanelItemViewModel item, LoupedeckButton target)
    {
        if (item.Entry.RotaryGroup is { Count: > 0 } group)
            return ApplyRotaryGroup(group, (RotaryButton)target, item.Title);

        CommandBinding command = CommandBinding.Of(commandBuilder.CreateCallFromMenuEntry(item.Entry));
        if (command.IsEmpty)
            return false;

        ButtonLayoutDescriptor layout = commandRegistry.Get(item.Entry.Command)?.Info?.ButtonLayout;
        return ApplyCommand(command, item.Title, item.SymbolId, target, layout);
    }

    /// <summary>
    /// Writes a finished command: the layers it asks for (by default glyph and caption) on a touch
    /// key, command only elsewhere.
    /// </summary>
    private bool ApplyCommand(CommandBinding command, string label, string symbolId, LoupedeckButton target,
        ButtonLayoutDescriptor layout = null)
    {
        if (target is not TouchButton touch)
            return AssignCommandOnly(command, label, target);

        ActionAssignment.ApplyToTouchButton(touch, command, label, symbolId,
            _geometry.KeySize, _geometry.KeySize, layout, assetService);

        ReconcileStates(touch);
        return true;
    }

    /// <summary>
    /// Fills a dial's three actions from one catalogue entry. An action the group does not name
    /// leaves its slot as it was, which is what the button editor does with the same entry.
    /// </summary>
    private static bool ApplyRotaryGroup(IReadOnlyDictionary<RotaryAction, CommandBinding> group,
        RotaryButton dial, string label)
    {
        foreach ((RotaryAction action, CommandBinding command) in group)
        {
            switch (action)
            {
                case RotaryAction.CounterClockwise:
                    dial.RotaryLeftCommand = command;
                    break;
                case RotaryAction.Clockwise:
                    dial.RotaryRightCommand = command;
                    break;
                case RotaryAction.Press:
                    dial.Command = command;
                    break;
            }
        }

        dial.DisplayText = label ?? string.Empty;
        return true;
    }

    /// <summary>
    /// Assigns to a button that has no artwork of its own: an LED button, or a dial's press action.
    /// A dial also gets the name as its side-strip label, which is the only place its assignment is
    /// visible on the hardware.
    /// </summary>
    private bool AssignCommandOnly(CommandBinding command, string label, LoupedeckButton target)
    {
        switch (target)
        {
            case SimpleButton simple:
                simple.Command = command;
                ReconcileStates(simple);
                return true;

            case RotaryButton rotary:
                rotary.Command = command;
                rotary.DisplayText = label ?? string.Empty;
                return true;

            default:
                return false;
        }
    }

    // ── Shared ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates the states a newly assigned command declares, or hands back the ones the replaced
    /// command owned.
    /// </summary>
    /// <remarks>
    /// A released state set is kept when the new command brings no states of its own. The editor
    /// asks the user that question, but this path runs at the end of a drag or a click with no
    /// dialog in flight, and keeping the states is the answer that loses nothing — they stay as
    /// ordinary editable states.
    /// <para>
    /// When the new command declares states too, only the active state survives: it holds the
    /// layers the assignment just wrote. The other states carry the replaced command's artwork, and
    /// the new states would reuse them by position, so a status key's outage icon would turn up on
    /// another command's idle state.
    /// </para>
    /// </remarks>
    private void ReconcileStates(StatefulButton button)
    {
        if (stateMaterializer.Reconcile(button) == StateSyncResult.ReleaseRequested)
        {
            bool replacedByStates = DeclaresStates(button.Command);
            if (replacedByStates && button.ActiveState is { } active)
            {
                // Release keeps the first state, so move the freshly written one there.
                button.States.Move(button.States.IndexOf(active), 0);
            }

            stateMaterializer.Release(button, keepStates: !replacedByStates);
            stateMaterializer.Reconcile(button);
        }

        // Fresh states start on the first one; a command that reports per-button states knows
        // which one is right. (The button editor asks when it closes instead.)
        buttonStates?.RefreshState(button);
    }

    private bool DeclaresStates(CommandBinding boundCommand)
    {
        string name = boundCommand?.First?.Name;
        return !string.IsNullOrEmpty(name) && commandRegistry.Get(name) is { DeclaresStates: true };
    }

    private bool Supports(ActionPanelItemViewModel item, ButtonTargets kind)
    {
        RegisteredCommand command = commandRegistry.Get(item.Entry.Command);

        // A command the registry does not know cannot be validated; the command builder will
        // produce nothing for it, so let the assignment itself fail rather than guessing here.
        return command == null || command.SupportedTargets.HasFlag(kind);
    }

    /// <summary>
    /// The command-target flag a button corresponds to. A side display is not a key — its content
    /// lives on the rotary page's strip canvas — so it is deliberately not a panel drop target.
    /// </summary>
    private ButtonTargets? TargetKind(LoupedeckButton button) => button switch
    {
        TouchButton touch => IsSideDisplay(touch) ? null : ButtonTargets.TouchButton,
        SimpleButton => ButtonTargets.SimpleButton,
        RotaryButton => ButtonTargets.RotaryEncoder,
        _ => null
    };

    /// <summary>
    /// Slots 12 and 13 are the side displays on a device that has them, and an ordinary key on a
    /// device that does not — the same test the clipboard and drag machine use.
    /// </summary>
    private bool IsSideDisplay(TouchButton touch) =>
        (deviceService.Device?.HasSideStrips == true) &&
        touch.Index is LoupedeckDevice.Device.RazerStreamControllerDevice.LeftSideIndex
            or LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex;
}
