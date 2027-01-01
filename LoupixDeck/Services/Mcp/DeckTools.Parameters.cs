using System.ComponentModel;
using System.Globalization;
using LoupixDeck.Commands;
using LoupixDeck.Commands.Base;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Commands;
using LoupixDeck.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using CommandParameter = LoupixDeck.ViewModels.CommandParameter;

namespace LoupixDeck.Services.Mcp;

/// <summary>The parameters of a command that is already assigned, as on the Parameters tab of the button
/// editor: the same view model, so the forms of plugins behave the same.</summary>
public sealed partial class DeckTools
{
    [McpServerTool(Name = "get_parameters", ReadOnly = true, OpenWorld = false)]
    [Description("Returns the parameters of the commands on a key, dial or LED button with their values and choices, including the " +
                 "fields of a plugin's form. Change them with set_parameters.")]
    public Task<IReadOnlyList<CommandParameters>> GetParameters(
        [Description("Number of the key, dial or LED button.")] int number,
        [Description("Key, Dial or Led.")] ControlKind control = ControlKind.Key,
        [Description("For a dial: Press, TurnLeft, TurnRight or StripTap.")] DialGesture gesture = DialGesture.Press,
        [Description("Lists only choices of form fields with this text. Without it a field lists its first 15; totalChoices tells how many there are.")] string search = null,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Folder of a key, by name or id.")] string folder = null,
        [Description("Name of the state of a key or LED button, when there are several. Omit for the state shown.")] string state = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi<IReadOnlyList<CommandParameters>>(async () =>
    {
        Deck deck = FindDeck(device, workspace);
        DeviceHost host = deck.Host;
        CommandSlot slot = FindCommands(deck, control, number, gesture, page, folder, state);
        List<CommandParameters> commands = [];
        foreach (CommandCall call in slot.Commands)
            commands.Add(Describe(await OpenSegment(host, call), commands.Count + 1, search));
        return commands;
    });

    [McpServerTool(Name = "set_parameters", Destructive = true, OpenWorld = false)]
    [Description("Changes parameters of a command that is already on a key, dial or LED button and saves it. Its look, its other " +
                 "commands and the parameters not given stay. Returns the changed values and the fields that came up because of them; get_parameters lists everything.")]
    public Task<CommandParameters> SetParameters(
        [Description("Number of the key, dial or LED button.")] int number,
        [Description("New values of parameters, by name from get_parameters.")] Dictionary<string, string> parameters = null,
        [Description("New values of form fields, by name from get_parameters. They are set in this order, as a field can bring up others.")] Dictionary<string, string> fields = null,
        [Description("Which command to change when the control runs several, from 1.")] int command = 1,
        [Description("Key, Dial or Led.")] ControlKind control = ControlKind.Key,
        [Description("For a dial: Press, TurnLeft, TurnRight or StripTap.")] DialGesture gesture = DialGesture.Press,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Folder of a key, by name or id.")] string folder = null,
        [Description("Name of the state of a key or LED button, when there are several. Omit for the state shown.")] string state = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        if (parameters is not { Count: > 0 } && fields is not { Count: > 0 })
            throw new McpException("Give parameters or fields to change.");

        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        CommandSlot slot = FindCommands(deck, control, number, gesture, page, folder, state);
        if (control == ControlKind.Key)
            EnsureEditableKey(deck, page, folder);
        // Fixed before anything is awaited: a press may switch the state.
        if (slot.Owner is StatefulButton stateful)
            state = StateOf(stateful, state).Id.ToString();
        EnsureRange(command, 1, slot.Commands.Count, "command");
        CommandBinding before = slot.Commands;
        CommandSegment segment = await OpenSegment(host, before[command - 1]);
        if (!segment.IsKnown)
            throw new McpException("This is a command line without parameters. Assign a new one instead.");

        foreach ((string name, string value) in parameters ?? [])
        {
            CommandParameter parameter = segment.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new McpException($"'{segment.CommandName}' has no parameter '{name}'. It has: {string.Join(", ", segment.Parameters.Select(static p => p.Name))}.");
            if (parameter.IsForm)
                throw new McpException($"'{parameter.Name}' is a form. Use fields.");
            parameter.Value = Check(parameter, value ?? string.Empty);
        }

        foreach (CommandParameter form in segment.Parameters.Where(static p => p.IsForm))
            await form.RefreshFormAsync();
        HashSet<string> known = [.. segment.Parameters.SelectMany(static p => p.Fields).Select(static f => f.Name)];
        foreach ((string name, string value) in fields ?? [])
        {
            (CommandParameter form, ParameterFormField field) = segment.Parameters
                .SelectMany(static p => p.Fields.Select(f => (p, f))).FirstOrDefault(f => f.f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (field == null)
                throw new McpException($"There is no field '{name}' now. There are: {string.Join(", ", segment.Parameters.SelectMany(static p => p.Fields).Select(static f => f.Name))}.");
            field.Value = Check(field, value ?? string.Empty);
            // The change has already asked the plugin; its last answer counts, so wait for one here.
            await form.RefreshFormAsync(field.Name);
        }

        CommandBinding after = new(before.Select((c, i) => i == command - 1 ? segment.Call : c));
        ICommandRegistry registry = host.Provider.GetRequiredService<ICommandRegistry>();
        if (GuardedCommands.Contains(registry, segment.Call.Name))
        {
            bool asked = await Ask(Loc.Tr("Mcp_ApprovalTitle"), "Mcp_ApprovalMessage", [segment.Call.ToLegacyString()], NameOf(host), slot.Place);
            unseen.SetCommands([segment.Call.ToLegacyString()], seen: asked);
        }

        // The plugin or the user may have taken a while.
        EnsureNoDialog();
        EnsureRunning(host);
        if (!deck.Exists)
            throw new McpException("The workspace is gone. Nothing was changed.");
        CommandSlot now = FindCommands(deck, control, number, gesture, slot.Page, folder, state);
        if (!ReferenceEquals(now.Owner, slot.Owner) || !Equals(now.Commands, before))
            throw new McpException("The control was changed meanwhile. Nothing was changed.");
        slot.Set(after);
        if (slot.Owner is StatefulButton button)
            host.Provider.GetRequiredService<ICommandStateMaterializer>().Reconcile(button);
        if (slot.Owner is TouchButton touch)
            KeepLiveLayers(touch, before, after);
        await Save(deck);
        CommandParameters all = Describe(segment, command);
        return all with
        {
            Parameters =
            [
                .. all.Parameters.Select(p => p with { Choices = null, Fields = p.Fields == null ? null
                        : [.. p.Fields.Where(f => IsGiven(fields, f.Name) || !known.Contains(f.Name)).Select(static f => f with { Choices = null })] })
                    .Where(p => p.Fields is { Count: > 0 } || IsGiven(parameters, p.Name))
            ]
        };

        static bool IsGiven(Dictionary<string, string> given, string name) =>
            given?.Keys.Any(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) == true;
    });

    // ───────── Helpers ─────────

    /// <summary>What a command draws is tied to its parameters. Without this the layer would be replaced by a new one on top,
    /// losing its place, size and id. The old picture goes, as it shows the old parameters.</summary>
    private static void KeepLiveLayers(TouchButton key, CommandBinding before, CommandBinding after)
    {
        string oldOwner = PluginLayerKey.For(before);
        string newOwner = PluginLayerKey.For(after);
        if (oldOwner == null || oldOwner == newOwner)
            return;

        foreach (LayerBase layer in key.States.Where(s => PluginLayerKey.For(s.Command) == newOwner).SelectMany(static s => s.Layers)
                     .Where(l => l.OwnerKey == oldOwner).ToList())
        {
            layer.OwnerKey = newOwner;
            if (layer is PluginLayer drawn)
                drawn.RenderedBitmap = null;
        }
    }

    /// <summary>A field can offer hundreds, such as every device of a smart home.</summary>
    private const int MaxChoices = 15;

    /// <summary>The commands of one control and how a press runs them.</summary>
    /// <param name="Page">The page they are on, so that it can be found again after waiting.</param>
    private sealed record CommandSlot(LoupedeckButton Owner, CommandBinding Commands, Action<CommandBinding> Set, string Place, int? Page,
        ButtonTargets Target, int? Source = null, int Ticks = 0, string ButtonKey = null);

    private static CommandSlot FindCommands(Deck deck, ControlKind control, int number, DialGesture gesture, int? page, string folder,
        string state = null)
    {
        CommandSlot slot;
        switch (control)
        {
            case ControlKind.Dial when state != null:
                throw new McpException("A dial has no states.");
            case ControlKind.Dial:
                DialSlot found = FindDial(deck, number, page);
                RotaryButton dial = found.Button;
                (CommandBinding commands, Action<CommandBinding> set) = gesture switch
                {
                    DialGesture.Press => (dial.Command, (Action<CommandBinding>)(c => dial.Command = c)),
                    DialGesture.TurnLeft => (dial.RotaryLeftCommand, c => dial.RotaryLeftCommand = c),
                    DialGesture.TurnRight => (dial.RotaryRightCommand, c => dial.RotaryRightCommand = c),
                    DialGesture.StripTap => (dial.StripTapCommand, c => dial.StripTapCommand = c),
                    _ => throw new McpException("Use TurnLeft or TurnRight.")
                };
                slot = new CommandSlot(dial, commands, set, $"{PlaceOf(deck, found, number)}, {gesture}", found.PageNumber,
                    gesture == DialGesture.StripTap ? ButtonTargets.TouchButton : ButtonTargets.RotaryEncoder, number - 1,
                    gesture switch { DialGesture.TurnLeft => -1, DialGesture.TurnRight => 1, _ => 0 });
                break;
            case ControlKind.Led:
                SimpleButton led = FindLed(deck, number);
                slot = new CommandSlot(led, StateOf(led, state).Command, c => SetCommand(led, StateOf(led, state), c), deck.Prefix + Loc.Tr("Mcp_PlaceLed", number), null,
                    ButtonTargets.SimpleButton, ButtonKey: led.RuntimeKey);
                break;
            default:
                TouchButtonPage keys = FindPage(deck, page, folder, forEditing: false);
                TouchButton key = FindKey(deck, keys, number);
                slot = new CommandSlot(key, StateOf(key, state).Command, c => SetCommand(key, StateOf(key, state), c),
                    Loc.Tr("Mcp_PlaceKey", PlaceOf(deck, keys), number),
                    page ?? (string.IsNullOrWhiteSpace(folder) ? deck.Workspace.TouchButtonPages.IndexOf(keys) + 1 : 1),
                    ButtonTargets.TouchButton, ButtonKey: key.RuntimeKey);
                break;
        }

        return CommandBinding.IsNullOrEmpty(slot.Commands) ? throw new McpException("There is no command on it.") : slot;
    }

    private static void SetCommand(StatefulButton button, ButtonState state, CommandBinding commands)
    {
        // The button mirrors the command of the state shown.
        if (state == button.ActiveState)
            button.Command = commands;
        else
            state.Command = commands;
    }

    /// <summary>Refuses a key in a folder that belongs to the master of a companion deck.</summary>
    private static void EnsureEditableKey(Deck deck, int? page, string folder) => FindPage(deck, page, folder);

    /// <summary>The command as the button editor opens it, with its forms filled in.</summary>
    private static async Task<CommandSegment> OpenSegment(DeviceHost host, CommandCall call)
    {
        IServiceProvider services = host.Provider;
        CommandSegment segment = CommandSegment.Create(services.GetRequiredService<ICommandBuilder>(), null,
            services.GetRequiredService<ICommandRegistry>().Get(call.Name)?.Info, call,
            parameterOptions: services.GetRequiredService<ICommandParameterOptions>());
        foreach (CommandParameter form in segment.Parameters.Where(static p => p.IsForm))
            await form.RefreshFormAsync();
        return segment;
    }

    private static CommandParameters Describe(CommandSegment segment, int number, string search = null) => new(number,
        segment.IsKnown ? segment.CommandName : ShellCommand.CommandName, segment.IsKnown ? null : segment.ShellText,
    [
        .. segment.Parameters.Select(p => new ParameterValue(p.Name, p.IsForm ? "Form" : p.ParameterType.Name, p.IsForm ? null : p.Value,
            p.IsEnum ? [.. p.Options.Select(static o => new ChoiceSummary(o.Value, o.Label))] : null,
            p.IsForm
                ? [
                    .. p.Fields.Select(f => new FieldValue(f.Name, f.Label, f.Description, f.Kind.ToString(), f.Value, f.Required, f.Enabled,
                        f.IsChoice
                            ? [
                                .. f.Choices.Where(c => string.IsNullOrWhiteSpace(search) || c.Label.Contains(search, StringComparison.OrdinalIgnoreCase)
                                                        || c.Value.Contains(search, StringComparison.OrdinalIgnoreCase))
                                    .Take(string.IsNullOrWhiteSpace(search) ? MaxChoices : MaxResults).Select(static c => new ChoiceSummary(c.Value, c.Label))
                            ]
                            : null, f.IsChoice ? f.Choices.Count : null))
                ]
                : null))
    ]);

    /// <summary>The value as it is stored; throws when the editor would not offer it.</summary>
    private static string Check(CommandParameter parameter, string value)
    {
        if (parameter.IsEnum)
            return parameter.Options.FirstOrDefault(o => o.Value.Equals(value, StringComparison.OrdinalIgnoreCase))?.Value
                   ?? throw new McpException($"'{value}' is not a value of '{parameter.Name}'. See get_parameters.");
        if (parameter.ParameterType == typeof(string))
            return value;

        try
        {
            object converted = Convert.ChangeType(value, Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType, CultureInfo.InvariantCulture);
            return converted is bool ? converted.ToString() : value;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
        {
            throw new McpException($"'{value}' does not fit '{parameter.Name}', which is a {parameter.ParameterType.Name}.");
        }
    }

    private static string Check(ParameterFormField field, string value)
    {
        if (!field.Enabled)
            throw new McpException($"The field '{field.Name}' cannot be changed now.");
        if (value.Length == 0)
            return field.Required ? throw new McpException($"The field '{field.Name}' needs a value.") : value;
        if (field.IsChoice)
            return (field.Choices.FirstOrDefault(c => c.Value == value)
                    ?? (field.Choices.Where(c => c.Label.Equals(value, StringComparison.OrdinalIgnoreCase)).ToList() is [var byLabel] ? byLabel : null))?.Value
                   ?? throw new McpException($"'{value}' is not a choice of '{field.Name}'. See get_parameters.");
        if (field.IsCheck)
            return bool.TryParse(value, out bool check) ? check ? "true" : "false" : throw new McpException($"'{field.Name}' is true or false.");
        if (field.IsNumber || field.IsSlider)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number)
                || (field.Kind == FormFieldKind.Integer && number != Math.Floor(number)))
                throw new McpException($"'{field.Name}' is a number{(field.Kind == FormFieldKind.Integer ? " without decimals" : "")}.");
            EnsureRange(number, field.Minimum, field.Maximum, field.Name);
        }

        return value;
    }
}

/// <summary>Text is the command line of a shell command, which has no parameters.</summary>
public sealed record CommandParameters(int Command, string Name, string Text, IReadOnlyList<ParameterValue> Parameters);

public sealed record ParameterValue(string Name, string Type, string Value, IReadOnlyList<ChoiceSummary> Choices, IReadOnlyList<FieldValue> Fields);

public sealed record FieldValue(string Name, string Label, string Description, string Kind, string Value, bool Required, bool Enabled,
    IReadOnlyList<ChoiceSummary> Choices, int? TotalChoices);

public sealed record ChoiceSummary(string Value, string Label);
