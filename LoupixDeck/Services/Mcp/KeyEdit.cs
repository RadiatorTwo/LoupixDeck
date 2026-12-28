using System.ComponentModel;
using Avalonia.Media;
using ModelContextProtocol;

namespace LoupixDeck.Services.Mcp;

/// <summary>One key of a <c>set_buttons</c> call; the same options as <c>set_button</c>.</summary>
public sealed record KeyEdit
{
    [Description("Key number, from 1.")]
    public required int Key { get; init; }

    [Description("Command name from list_commands.")]
    public string Command { get; init; }

    [Description("Name of the state to edit, on a key with several. Omit for the state shown; * changes the look of all.")]
    public string State { get; init; }

    [Description("Run the command after the ones the key already has, instead of replacing them. The look stays.")]
    public bool Append { get; init; }

    [Description("Values for the parameters of command, by name.")]
    public Dictionary<string, string> Parameters { get; init; }

    [Description("Path from list_actions, instead of command.")]
    public string Action { get; init; }

    [Description("Name or id of a folder the key opens, instead of command.")]
    public string OpenFolder { get; init; }

    [Description("Text on the key. Empty removes it.")]
    public string Label { get; init; }

    [Description("Icon id from search_icons. Empty removes it.")]
    public string Icon { get; init; }

    [Description("Text colour, such as #FFFFFF.")]
    public string TextColor { get; init; }

    [Description("Icon colour, such as #FFC107.")]
    public string IconColor { get; init; }

    [Description("Background colour, such as #202020.")]
    public string BackgroundColor { get; init; }

    [Description("Longer side of the icon in percent of the key, for example 60.")]
    public int? IconSize { get; init; }

    [Description("Pixels the icon sits right of the centre of the key; negative is left.")]
    public int? IconX { get; init; }

    [Description("Pixels the icon sits below the centre of the key; negative is above.")]
    public int? IconY { get; init; }

    [Description("Font size of the label in pixels.")]
    public int? TextSize { get; init; }

    [Description("Pixels the label sits right of the centre of the key; negative is left.")]
    public int? TextX { get; init; }

    [Description("Pixels the label sits below the centre of the key; negative is above.")]
    public int? TextY { get; init; }

    [Description("Vibration of a press, by name from get_settings. Empty turns it off.")]
    public string Vibration { get; init; }

    [Description("Loupedeck CT: put the command on the fn layer, which runs while fn is on. The look stays. An empty command removes it.")]
    public bool Fn { get; init; }

    internal bool Assigns => Command != null || Action != null || OpenFolder != null;

    internal TouchKeyLook ToLook()
    {
        if (!string.IsNullOrEmpty(Icon) && !TouchKeyLook.IsKnownIcon(Icon))
            throw new McpException($"There is no icon '{Icon}'. Use search_icons.");
        return new TouchKeyLook
        {
            Label = Label,
            Icon = Icon,
            TextColor = ParseColor(TextColor),
            IconColor = ParseColor(IconColor),
            BackColor = ParseColor(BackgroundColor),
            IconSize = IconSize,
            IconX = IconX,
            IconY = IconY,
            TextSize = TextSize,
            TextX = TextX,
            TextY = TextY
        };
    }

    internal static Color? ParseColor(string text) =>
        text == null ? null
        : Color.TryParse(text, out Color color) ? color
        : throw new McpException($"'{text}' is not a colour. Use a form like #FFC107, or #80FFC107 for a half transparent one.");
}
