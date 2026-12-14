using LoupixDeck.Commands.Base;
using LoupixDeck.PluginSdk;

namespace LoupixDeck.Services.Commands;

/// <summary>
/// A command as seen by the rest of the app, regardless of whether it originates
/// from a core <c>[Command]</c> class or from a plugin's <c>IPluginCommand</c>.
/// The <see cref="ICommandRegistry"/> unifies both sources into these entries.
/// </summary>
public sealed class RegisteredCommand
{
    /// <summary>Stable command identifier persisted in button assignments.</summary>
    public string CommandName { get; init; }

    /// <summary>UI/command-builder metadata for this command.</summary>
    public CommandInfo Info { get; init; }

    /// <summary>Button types this command may be assigned to.</summary>
    public ButtonTargets SupportedTargets { get; init; } = ButtonTargets.All;

    /// <summary>
    /// When true the command is not listed as a plain leaf in the selection
    /// menu — it is surfaced through a dynamic submenu instead (e.g. one entry
    /// per OBS scene). It stays registered and executable.
    /// </summary>
    public bool HiddenFromMenu { get; init; }

    /// <summary>
    /// When true the command is only listed in the selection menu for devices with
    /// separate side-display rotary areas (<c>HasSideStrips</c>). It stays registered
    /// and executable on all devices; this only gates menu visibility.
    /// </summary>
    public bool RequiresSideStrips { get; init; }

    /// <summary>When true the command is only listed in the selection menu for devices with dial
    /// labels (the Live S). It stays registered and executable on all devices.</summary>
    public bool RequiresDialLabels { get; init; }

    /// <summary>When true the command is only listed in the selection menu for devices with the
    /// centre wheel (the CT). It stays registered and executable on all devices.</summary>
    public bool RequiresWheel { get; init; }

    /// <summary>True when the command renders dynamic text onto a touch button.</summary>
    public bool IsDisplayCommand { get; init; }

    /// <summary>
    /// True when the command renders a dynamic image (plugin-supplied PNG) onto a touch
    /// button — adapted from an <c>IDisplayImageCommand</c>. The bytes are pushed onto a
    /// plugin-managed <see cref="LoupixDeck.Models.Layers.PluginLayer"/>; an optional
    /// <see cref="GetText"/> is drawn as an overlay. Mutually exclusive with
    /// <see cref="IsDisplayCommand"/> so the text-only path does not also fire.
    /// </summary>
    public bool IsImageDisplayCommand { get; init; }

    /// <summary>
    /// True when the command renders animated frames driven by the central animation scheduler —
    /// adapted from an <c>IAnimatedDisplayCommand</c>. Frames are pushed onto a plugin-managed
    /// <see cref="LoupixDeck.Models.Layers.PluginLayer"/> by the button-animation engine, not the
    /// <see cref="UpdateInterval"/> poll. Mutually exclusive with <see cref="IsDisplayCommand"/> and
    /// <see cref="IsImageDisplayCommand"/> so neither legacy path also fires on this command.
    /// </summary>
    public bool IsAnimatedImageCommand { get; init; }

    /// <summary>For animated image commands: the plugin's desired frame rate (clamped by the host).</summary>
    public int AnimatedTargetFps { get; init; }

    /// <summary>
    /// The button states this command declares, in order; empty when it declares none. A command
    /// with states owns the state set of every button it is assigned to (see
    /// <see cref="LoupixDeck.Services.Commands.ICommandStateMaterializer"/>).
    /// </summary>
    public IReadOnlyList<CommandStateInfo> States { get; init; } = [];

    /// <summary>True when the command brings its own button states along.</summary>
    public bool DeclaresStates => States.Count > 0;

    /// <summary>
    /// For commands that report the state of each button (adapted from an
    /// <c>IButtonStateCommand</c>): the state a button should show, or null to leave it. Arguments
    /// are the button's parameters, its kind, its current state name and its runtime key. Null for
    /// other commands. See <see cref="LoupixDeck.Services.IButtonStateService.RefreshStates"/>.
    /// </summary>
    public Func<string[], ButtonTargets, string, string, string> GetButtonState { get; init; }

    /// <summary>
    /// True when the command reports a value its touch button draws with its own indicator and
    /// value text layers — adapted from an <c>IValueDisplayCommand</c>. Independent of
    /// <see cref="IsDisplayCommand"/> and <see cref="IsImageDisplayCommand"/>: a command may be both,
    /// and the same poll serves both.
    /// </summary>
    public bool IsValueDisplayCommand { get; init; }

    /// <summary>
    /// For value display commands: the current value, or null for none. Arguments as for
    /// <see cref="GetText"/>. Null for other commands.
    /// </summary>
    public Func<string[], IReadOnlyList<SequenceCommand>, string, string, AdjustmentValue?> GetDisplayValue { get; init; }

    /// <summary>Poll interval for display and value display commands; ignored otherwise.</summary>
    public TimeSpan UpdateInterval { get; init; }

    /// <summary>
    /// True when the command is a rotary value adjustment — adapted from an
    /// <c>IAdjustmentCommand</c>. A turn of a dial it is bound to runs
    /// <see cref="ApplyAdjustment"/> instead of <see cref="Execute"/>, a knob press runs
    /// <see cref="ApplyReset"/>. Only the rotary path routes this way; every other target
    /// (touch button, macro, CLI) keeps calling <see cref="Execute"/>.
    /// </summary>
    public bool IsAdjustmentCommand { get; init; }

    /// <summary>
    /// For adjustment commands: applies a relative change. The second argument is the
    /// originating rotary index, the third the tick delta (negative for a left turn).
    /// Null for non-adjustment commands.
    /// </summary>
    public Func<string[], int?, int, Task> ApplyAdjustment { get; init; }

    /// <summary>
    /// For adjustment commands: resets the value (knob press). The second argument is the
    /// originating rotary index. Null for non-adjustment commands.
    /// </summary>
    public Func<string[], int?, Task> ApplyReset { get; init; }

    /// <summary>
    /// For adjustment commands: the current value for the dial indicator — scale position plus
    /// display text — or null for no indicator. The second argument is the rotary index being
    /// rendered. Null for non-adjustment commands.
    /// </summary>
    public Func<string[], int?, AdjustmentValue?> GetValue { get; init; }

    /// <summary>
    /// True when the command draws the CT's wheel screen itself — adapted from an
    /// <c>IWheelRenderer</c>. Independent of the display and adjustment classification: a wheel
    /// command typically adjusts a value and draws it.
    /// </summary>
    public bool IsWheelRenderer { get; init; }

    /// <summary>For wheel renderers: how often the wheel is repainted; zero repaints on demand only.</summary>
    public TimeSpan WheelRenderInterval { get; init; }

    /// <summary>
    /// For wheel renderers: draws the wheel screen onto a host canvas, returning true when drawn
    /// (false, or a plugin exception, → the normal wheel look). The arguments are the command
    /// parameters, the wheel's rotary index, the canvas, the screen size, the wheel mode's label and
    /// its current adjustment value. Null for other commands.
    /// </summary>
    public Func<string[], int?, LoupixDeck.PluginSdk.IRenderCanvas, int, string, AdjustmentValue?, bool> RenderWheel { get; init; }

    /// <summary>
    /// For wheel input handlers (<c>IWheelInputHandler</c>): offers a wheel-screen touch frame, returning
    /// true when the command claims the touch. The arguments are the command parameters and the wheel's
    /// rotary index. Null for other commands.
    /// </summary>
    public Func<string[], int?, WheelTouch, bool> HandleWheelTouch { get; init; }

    /// <summary>
    /// For wheel input handlers: offers a swipe across the wheel screen, returning true when handled.
    /// Null for other commands.
    /// </summary>
    public Func<string[], int?, WheelSwipeDirection, bool> HandleWheelSwipe { get; init; }

    /// <summary>
    /// Runs the command. The second argument is the button type that triggered
    /// the call — forwarded to <c>CommandContext.Target</c> on plugin commands;
    /// core commands ignore it. The third argument identifies the originating
    /// indexed control (rotary index, slot index) and is forwarded to
    /// <c>CommandContext.SourceIndex</c>; null for chained/CLI invocations. The fourth is the
    /// pressed button's runtime key (<c>StatefulButton.RuntimeKey</c>), forwarded to
    /// <c>CommandContext.ButtonKey</c>; null when no button triggered the call.
    /// </summary>
    public Func<string[], ButtonTargets, int?, string, Task> Execute { get; init; }

    /// <summary>
    /// For display commands: produces the current text. Null otherwise. The second argument is the
    /// button's full command sequence (empty for single-command buttons) — forwarded to
    /// <c>CommandContext.SequenceCommands</c> for plugin commands; core commands ignore it. The
    /// third is the name of the button state being rendered (null when the button has no
    /// command-declared states) — forwarded to <c>CommandContext.StateName</c>. The fourth is the
    /// rendered button's runtime key, forwarded to <c>CommandContext.ButtonKey</c>.
    /// </summary>
    public Func<string[], IReadOnlyList<SequenceCommand>, string, string, string> GetText { get; init; }

    /// <summary>
    /// For image display commands: draws the current button content onto a host canvas, returning
    /// true when drawn (false → leave the button unchanged). Null for non-image commands. The second
    /// argument is the button's full command sequence (empty for single-command buttons), the third
    /// the rendered state name and the fourth the button's runtime key (<c>CommandContext.ButtonKey</c>).
    /// </summary>
    public Func<string[], IReadOnlyList<SequenceCommand>, string, string, LoupixDeck.PluginSdk.IRenderCanvas, bool> RenderImage { get; init; }

    /// <summary>
    /// For animated image commands: draws one animation frame onto a host canvas for the given
    /// timing snapshot, returning whether it drew and whether the animation finished. Null otherwise.
    /// The second argument is the button's full command sequence (empty for single-command buttons),
    /// the third the rendered state name and the fourth the button's runtime key
    /// (<c>CommandContext.ButtonKey</c>).
    /// </summary>
    public Func<string[], IReadOnlyList<SequenceCommand>, string, string, LoupixDeck.PluginSdk.IRenderCanvas, AnimationFrameContext,
        AnimationFrameInfo> RenderAnimatedFrame { get; init; }
}
