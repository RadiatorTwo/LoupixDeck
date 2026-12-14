using LoupixDeck.PluginSdk;

namespace LoupixDeck.Commands.Base;

public class CommandInfo
{
    public string CommandName { get; set; }
    public string DisplayName { get; set; }
    public string Group { get; set; }

    /// <summary>Optional MDI glyph shown next to the command in the picker; null falls back to the category icon.</summary>
    public string Icon { get; set; }

    /// <summary>Optional one-line subtitle shown under the command title in the picker.</summary>
    public string Description { get; set; }

    public string ParameterTemplate { get; set; }
    public bool Hidden { get; set; }
    public bool RequiresSideStrips { get; set; }
    public bool RequiresDialLabels { get; set; }
    public bool RequiresWheel { get; set; }
    public List<ParameterDescriptor> Parameters { get; set; } = [];

    /// <summary>See <see cref="CommandAttribute.LastParameterTakesRest"/>. False for plugin commands.</summary>
    public bool LastParameterTakesRest { get; set; }

    /// <summary>
    /// The button states this command brings along, in order. Empty for commands that leave
    /// states to the user (every core command, and every plugin command that declares none).
    /// </summary>
    public List<CommandStateInfo> States { get; set; } = [];

    /// <summary>
    /// The layers the command asks for when it is put on a touch button. Null keeps the standard
    /// icon-and-caption look, which is what every core command and every older plugin gets.
    /// </summary>
    public ButtonLayoutDescriptor ButtonLayout { get; set; }

    /// <summary>Id of the plugin that declared this command, so its texts are translated from the
    /// plugin's own strings files. Null for core commands.</summary>
    public string OwnerPluginId { get; set; }

    /// <summary>
    /// Describes the form of a form parameter (<see cref="ParameterDescriptor.IsForm"/>) for the given
    /// values. The second argument names the field the user just changed, or is null when the editor
    /// opens. Never throws; returns null when the command has no form or did not answer in time.
    /// Null for commands without a form parameter.
    /// </summary>
    public Func<ParameterFormRequest, string, Task<ParameterForm>> FormProvider { get; set; }
}

/// <summary>One state a command declares, mirroring the SDK's ButtonStateDescriptor.</summary>
/// <param name="Name">State name, persisted on the button and used to address the state.</param>
/// <param name="Description">Optional one-line explanation shown in the editor.</param>
/// <param name="Layout">Optional layers the state starts with on a touch button.</param>
public sealed record CommandStateInfo(string Name, string Description,
    LoupixDeck.PluginSdk.ButtonLayoutDescriptor Layout = null);