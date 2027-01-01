using System.Text;
using LoupixDeck.Services.Updates;

namespace LoupixDeck.Services.Cli;

/// <summary>
/// The help of the CLI, written from the table of its words so it cannot fall behind them.
/// It needs no running app.
/// </summary>
internal static class CliHelp
{
    /// <summary>The help for the word <paramref name="args"/> starts with, or all of it.</summary>
    public static string For(IReadOnlyList<string> args) =>
        args.Count > 0 && CliVerbs.TryFind(args, out CliVerb verb, out _) ? One(verb) : Overview();

    private static string Overview()
    {
        int width = CliVerbs.All.Max(static v => v.Usage.Length);
        StringBuilder text = new();
        text.AppendLine($"LoupixDeck {AppVersion.Text ?? "unknown"}");
        text.AppendLine();
        text.AppendLine("Sends a command to the running LoupixDeck:");
        text.AppendLine("  LoupixDeck [--device <deck>] [--json] <command> [<argument>...]");
        text.AppendLine();
        text.AppendLine("  --device, -d <deck>  The deck the command is for: its id, serial number, model or");
        text.AppendLine("                       name, as \"devices\" lists them. Without it, the main deck.");
        text.AppendLine("  --json               Answer a list as JSON.");

        foreach (IGrouping<string, CliVerb> group in CliVerbs.All.GroupBy(static v => v.Group))
        {
            text.AppendLine();
            text.AppendLine(group.Key);
            foreach (CliVerb verb in group)
                text.AppendLine($"  {verb.Usage.PadRight(width)}  {verb.Summary}");
        }

        text.AppendLine();
        text.AppendLine("Every command id that \"commands\" lists works too, with its parameters after it:");
        text.AppendLine("  LoupixDeck System.SetTouchButtonState 1 Button3 On");
        text.AppendLine();
        text.Append("Exit code: 0 done, 1 refused or failed, 2 LoupixDeck is not running.");
        return text.ToString();
    }

    private static string One(CliVerb verb)
    {
        StringBuilder text = new();
        text.AppendLine($"LoupixDeck {verb.Usage}");
        // What a verb explains itself starts with its summary.
        text.Append("  " + (verb.Explain?.Invoke() ?? verb.Summary).Replace("\n", Environment.NewLine + "  "));
        if (verb.Details != null)
        {
            text.AppendLine();
            text.Append("  " + verb.Details.Replace("\n", Environment.NewLine + "  "));
        }

        if (verb.Aliases.Length > 0)
        {
            text.AppendLine();
            text.Append($"  Also: {string.Join(", ", verb.Aliases)}");
        }

        return text.ToString();
    }
}
