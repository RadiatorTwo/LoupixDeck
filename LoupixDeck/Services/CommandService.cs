using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Registry;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.Companion;

namespace LoupixDeck.Services;

public interface ICommandService
{
    /// <summary>
    /// Executes a command string. <paramref name="target"/> is the button type
    /// that triggered the call (or <see cref="ButtonTargets.None"/> when the
    /// origin is not a button — CLI, plugin-to-plugin chaining, etc.).
    /// Chained commands joined by <c>&amp;&amp;</c> all inherit this target.
    /// <paramref name="sourceIndex"/> identifies the originating control
    /// (rotary index, touch slot) when the target is an indexed source.
    /// <paramref name="ticks"/> carries the rotary delta for a turn (negative for a
    /// left turn); 0 means "not a turn" (a knob press, a button, the CLI). It only
    /// matters for an adjustment command on <see cref="ButtonTargets.RotaryEncoder"/>:
    /// a turn runs its ApplyAdjustment, a press its ApplyReset. Every other command
    /// ignores it and runs exactly as before.
    /// <paramref name="buttonKey"/> is the pressed button's runtime key
    /// (<c>StatefulButton.RuntimeKey</c>), forwarded to plugins as <c>CommandContext.ButtonKey</c>;
    /// null when no button triggered the call.
    /// </summary>
    Task ExecuteCommand(CommandBinding command, ButtonTargets target, int? sourceIndex = null, int ticks = 0,
        string buttonKey = null);

    /// <summary>
    /// Executes a command string in the legacy syntax, for callers that only have text: the CLI,
    /// IPC, <c>IPluginHost.ExecuteCommand(string)</c> and fixed internal strings. Reads it as
    /// <see cref="CommandBinding.FromLegacy"/> does, so it runs exactly as before.
    /// </summary>
    Task ExecuteCommand(string command, ButtonTargets target, int? sourceIndex = null, int ticks = 0,
        string buttonKey = null) =>
        ExecuteCommand(CommandBinding.FromLegacy(command), target, sourceIndex, ticks, buttonKey);

    /// <summary>
    /// The value an adjustment command wants shown on its dial — scale position plus display
    /// text — or null when <paramref name="command"/> is empty, not registered, not an
    /// adjustment command, or the plugin supplies no value. Called from the side-strip render
    /// path and by plugins that render a dial themselves, so it must stay cheap.
    /// </summary>
    AdjustmentValue? GetAdjustmentValue(CommandBinding command, int? sourceIndex = null);

    /// <summary>
    /// The id of the plugin that <see cref="GetAdjustmentValue"/> would ask, empty for a core command.
    /// Null when the command reports no value.
    /// </summary>
    string GetAdjustmentOwner(CommandBinding command);

    /// <summary>
    /// True when the command string resolves to a registered adjustment command, i.e.
    /// the rotary path drives it through ApplyAdjustment/ApplyReset. Lets the device
    /// controller decide whether a dial needs its indicator repainted after a turn.
    /// </summary>
    bool IsAdjustmentCommand(CommandBinding command);

    /// <summary>
    /// The repaint interval of a command that draws the wheel screen itself (zero = on demand),
    /// or null when <paramref name="command"/> is empty, not registered or not a wheel renderer.
    /// </summary>
    TimeSpan? GetWheelRenderInterval(CommandBinding command);

    /// <summary>
    /// Lets a wheel-renderer command draw the wheel screen onto <paramref name="canvas"/>. False when
    /// the command is not a wheel renderer, declines, or throws — the caller then draws the normal
    /// wheel look. Runs under <c>SkiaRenderGate.Sync</c>, like a plugin drawing a touch button.
    /// </summary>
    bool TryRenderWheel(CommandBinding command, int? sourceIndex, IRenderCanvas canvas, int size, string label,
        AdjustmentValue? value);

    /// <summary>
    /// The repaint interval of a command that draws its own touch-button image
    /// (<c>IDisplayImageCommand</c>), or null when <paramref name="command"/> is empty, not
    /// registered or draws no image.
    /// </summary>
    TimeSpan? GetImageRenderInterval(CommandBinding command);

    /// <summary>
    /// The state an image command should be drawn in outside a touch button (a side-strip
    /// segment), given the state it showed last (<paramref name="currentState"/>, null at first):
    /// what the command reports for that surface when it reports states (<c>IButtonStateCommand</c>),
    /// otherwise the current state, otherwise its first declared state. Null for a command that
    /// declares no states.
    /// </summary>
    string ResolveImageState(CommandBinding command, string currentState, string runtimeKey);

    /// <summary>
    /// Lets an image command (<c>IDisplayImageCommand</c>) draw its touch-button image onto
    /// <paramref name="canvas"/>, outside a touch button (a side-strip segment), with the same
    /// context a touch key gets: the binding's parameters and sequence, the state it is shown in
    /// and the surface's runtime key. False when the command draws no image, declines, or throws.
    /// The caller draws into a canvas of its own under <c>SkiaRenderGate.Sync</c>, like a plugin
    /// drawing a touch button.
    /// </summary>
    bool TryRenderImage(CommandBinding command, string stateName, string runtimeKey, IRenderCanvas canvas);

    /// <summary>
    /// True when the first chain part of <paramref name="command"/> is a registered command that
    /// handles wheel-screen input itself (<c>IWheelInputHandler</c>).
    /// </summary>
    bool IsWheelInputHandler(CommandBinding command);

    /// <summary>
    /// Offers a wheel-screen touch frame to a wheel input handler command. True when it claims the
    /// touch; false when the command is no handler, declines, or throws.
    /// </summary>
    bool TryHandleWheelTouch(CommandBinding command, int? sourceIndex, WheelTouch touch);

    /// <summary>
    /// Offers a wheel-screen swipe to a wheel input handler command. True when handled; false when the
    /// command is no handler, declines, or throws.
    /// </summary>
    bool TryHandleWheelSwipe(CommandBinding command, int? sourceIndex, WheelSwipeDirection direction);
}

public class CommandService : ICommandService
{
    private readonly ICommandRegistry _commandRegistry;
    private readonly ICommandRunner _commandRunner;
    private readonly IServiceProvider _deviceProvider;
    private readonly IDeviceRouter _router;

    private readonly ICompanionCoordinator _companions;
    private readonly ResolvedDevice _device;

    public CommandService(ICommandRegistry commandRegistry, ICommandRunner commandRunner,
        IServiceProvider deviceProvider, IDeviceRouter router, ICompanionCoordinator companions, ResolvedDevice device)
    {
        _commandRegistry = commandRegistry;
        _commandRunner = commandRunner;
        _deviceProvider = deviceProvider;
        _router = router;
        _companions = companions;
        _device = device;
    }

    public async Task ExecuteCommand(CommandBinding command, ButtonTargets target, int? sourceIndex = null, int ticks = 0,
        string buttonKey = null)
    {
        if (CommandBinding.IsNullOrEmpty(command))
            return;

        // Mark this device as the ambient target for the whole dispatch, so any
        // plugin host call made while a command runs (incl. nested/chained) reaches
        // THIS device's services (issue #116 phase 2). Flows across awaits.
        using var _routerScope = _router.Enter(_deviceProvider);

        // Per-page Pre/Post wraps and inline chains in a single button command
        // both run sequentially. Each part is dispatched as either a System or
        // shell command exactly like before. Note: this changes shell semantics
        // — we no longer rely on the shell's own && short-circuit, the second
        // part runs even if the first failed. Acceptable for the desk-control
        // commands this app targets. Splitting/dissecting is delegated to
        // CommandBinding/CommandCall so the command editor stays in lockstep.
        foreach (CommandCall call in command)
        {
            await ExecuteSingle(call, target, sourceIndex, ticks, buttonKey);
        }
    }

    public AdjustmentValue? GetAdjustmentValue(CommandBinding command, int? sourceIndex = null)
    {
        CommandCall part = FirstChainPart(command);
        if (part == null)
            return null;

        RegisteredCommand registered = _commandRegistry.Get(part.Name);
        if (registered is not { IsAdjustmentCommand: true } || registered.GetValue == null)
            return null;

        using var _routerScope = _router.Enter(_deviceProvider);
        return registered.GetValue(part.GetParameters(), sourceIndex);
    }

    public string GetAdjustmentOwner(CommandBinding command) =>
        FirstChainPart(command) is { } part
        && _commandRegistry.Get(part.Name) is { IsAdjustmentCommand: true, GetValue: not null } registered
            ? registered.Info?.OwnerPluginId ?? string.Empty
            : null;

    public bool IsAdjustmentCommand(CommandBinding command)
    {
        CommandCall part = FirstChainPart(command);
        if (part == null)
            return false;

        return _commandRegistry.Get(part.Name) is { IsAdjustmentCommand: true };
    }

    public TimeSpan? GetWheelRenderInterval(CommandBinding command) =>
        WheelRendererFor(command, out _) is { } registered ? registered.WheelRenderInterval : null;

    public bool TryRenderWheel(CommandBinding command, int? sourceIndex, IRenderCanvas canvas, int size, string label,
        AdjustmentValue? value)
    {
        RegisteredCommand registered = WheelRendererFor(command, out CommandCall part);
        if (registered == null)
            return false;

        using var _routerScope = _router.Enter(_deviceProvider);
        return registered.RenderWheel(part.GetParameters(), sourceIndex, canvas, size,
            label, value);
    }

    public TimeSpan? GetImageRenderInterval(CommandBinding command) =>
        ImageRendererFor(command, out _) is { } registered ? registered.UpdateInterval : null;

    public string ResolveImageState(CommandBinding command, string currentState, string runtimeKey)
    {
        RegisteredCommand registered = ImageRendererFor(command, out CommandCall part);
        if (registered is not { DeclaresStates: true })
            return null;

        string wanted = null;
        if (registered.GetButtonState != null)
        {
            using var _routerScope = _router.Enter(_deviceProvider);
            try
            {
                wanted = registered.GetButtonState(part.GetParameters(), ButtonTargets.TouchButton, currentState,
                    runtimeKey);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Image command '{part.Name}' state failed: {ex.Message}");
            }
        }

        // Only a declared state counts; anything else keeps the current one, or starts in the first.
        foreach (string candidate in new[] { wanted, currentState })
        {
            LoupixDeck.Commands.Base.CommandStateInfo match = registered.States.FirstOrDefault(s =>
                string.Equals(s.Name, candidate, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                return match.Name;
        }

        return registered.States[0].Name;
    }

    public bool TryRenderImage(CommandBinding command, string stateName, string runtimeKey, IRenderCanvas canvas)
    {
        RegisteredCommand registered = ImageRendererFor(command, out CommandCall part);
        if (registered == null)
            return false;

        using var _routerScope = _router.Enter(_deviceProvider);
        try
        {
            return registered.RenderImage(part.GetParameters(), command.ToSequence(), stateName, runtimeKey, canvas);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Image command '{part.Name}' threw: {ex.Message}");
            return false;
        }
    }

    /// <summary>The image command the first chain part of <paramref name="command"/> resolves to, or null.</summary>
    private RegisteredCommand ImageRendererFor(CommandBinding command, out CommandCall part)
    {
        part = FirstChainPart(command);
        if (part == null)
            return null;

        return _commandRegistry.Get(part.Name) is { IsImageDisplayCommand: true, RenderImage: not null } registered
            ? registered
            : null;
    }

    public bool IsWheelInputHandler(CommandBinding command) => WheelInputHandlerFor(command, out _) != null;

    public bool TryHandleWheelTouch(CommandBinding command, int? sourceIndex, WheelTouch touch)
    {
        RegisteredCommand registered = WheelInputHandlerFor(command, out CommandCall part);
        if (registered == null)
            return false;

        using var _routerScope = _router.Enter(_deviceProvider);
        return registered.HandleWheelTouch(part.GetParameters(), sourceIndex, touch);
    }

    public bool TryHandleWheelSwipe(CommandBinding command, int? sourceIndex, WheelSwipeDirection direction)
    {
        RegisteredCommand registered = WheelInputHandlerFor(command, out CommandCall part);
        if (registered == null)
            return false;

        using var _routerScope = _router.Enter(_deviceProvider);
        return registered.HandleWheelSwipe(part.GetParameters(), sourceIndex, direction);
    }

    /// <summary>The wheel input handler the first chain part of <paramref name="command"/> resolves to, or null.</summary>
    private RegisteredCommand WheelInputHandlerFor(CommandBinding command, out CommandCall part)
    {
        part = FirstChainPart(command);
        if (part == null)
            return null;

        return _commandRegistry.Get(part.Name) is
            { HandleWheelTouch: not null, HandleWheelSwipe: not null } registered
            ? registered
            : null;
    }

    /// <summary>The wheel renderer the first chain part of <paramref name="command"/> resolves to, or null.</summary>
    private RegisteredCommand WheelRendererFor(CommandBinding command, out CommandCall part)
    {
        part = FirstChainPart(command);
        if (part == null)
            return null;

        return _commandRegistry.Get(part.Name) is { IsWheelRenderer: true, RenderWheel: not null } registered
            ? registered
            : null;
    }

    /// <summary>
    /// The first part of a (possibly chained) command string, or null when there is none.
    /// Only that part owns the dial: a wrap's pre/post commands are side actions, not the
    /// adjusted value.
    /// </summary>
    private static CommandCall FirstChainPart(CommandBinding command) => command?.First;

    private async Task ExecuteSingle(CommandCall call, ButtonTargets target, int? sourceIndex, int ticks,
        string buttonKey)
    {
        string cleanCommand = call.Name;

        // On a companion the master owns the profile and workspace. Checked here, where every command passes,
        // so no button, macro, CLI call or plugin can switch them on the companion.
        if (CompanionCommandPolicy.IsBlocked(_companions, _device.ScopeKey, cleanCommand))
        {
            Console.WriteLine($"[Companions] '{cleanCommand}' skipped: '{_device.ScopeKey}' is a companion.");
            return;
        }

        RegisteredCommand registered = _commandRegistry.Get(cleanCommand);
        if (registered != null)
        {
            string[] parameters = call.GetParameters(registered.Info);

            // An adjustment command bound to a dial is driven by the encoder, not by a
            // plain Execute: a turn applies the delta, a press resets. Any other target
            // (touch button, simple button, macro, CLI) falls through to Execute, so the
            // plugin's own Execute stays the single entry point everywhere else.
            if (registered is { IsAdjustmentCommand: true } && target == ButtonTargets.RotaryEncoder)
            {
                if (ticks != 0 && registered.ApplyAdjustment != null)
                {
                    await registered.ApplyAdjustment(parameters, sourceIndex, ticks);
                    return;
                }

                if (ticks == 0 && registered.ApplyReset != null)
                {
                    await registered.ApplyReset(parameters, sourceIndex);
                    return;
                }
            }

            await registered.Execute(parameters, target, sourceIndex, buttonKey);
        }
        else if (_commandRegistry.GetMissingPluginOwner(cleanCommand) is { } owner)
        {
            // A command of a plugin that is not available here is not a shell command: running it
            // through the shell would only fail (or worse, match a program). The binding stays in
            // the config and works again once the plugin is installed and enabled.
            Console.WriteLine(
                $"[Commands] '{cleanCommand}' belongs to plugin '{owner.PluginId}', which is not available - skipped.");
        }
        else
        {
            _commandRunner.EnqueueCommand(call.ToLegacyString());
        }
    }
}