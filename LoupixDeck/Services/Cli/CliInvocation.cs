using LoupixDeck.Utils;

namespace LoupixDeck.Services.Cli;

/// <summary>
/// What a start of the executable is meant to do, judged by its arguments alone: start the
/// app, or send a command to the one that is running.
/// </summary>
internal sealed class CliInvocation
{
    /// <summary>The command was run.</summary>
    public const int Done = 0;

    /// <summary>The app refused the command, or could not be reached.</summary>
    public const int Failed = 1;

    /// <summary>There is no running app to send the command to.</summary>
    public const int NotRunning = 2;

    /// <summary>Switches of the app itself. They are never sent to a running instance.</summary>
    private static readonly string[] StartSwitches = ["--crashlog", "--firstchance"];

    private CliInvocation(IReadOnlyList<string> args)
    {
        Args = args;
    }

    /// <summary>The command and its arguments, as they are sent. Empty for a plain start.</summary>
    public IReadOnlyList<string> Args { get; }

    /// <summary>True when the arguments are a command for the running app.</summary>
    public bool IsCommand => Args.Count > 0 && LocalAnswer == null;

    /// <summary>
    /// The answer to a command the executable answers itself, such as <c>help</c>; null for
    /// every other one. It is the same whether an app runs or not.
    /// </summary>
    public string LocalAnswer { get; private init; }

    /// <summary>
    /// True for a command that starts the app when it is not running: <c>show</c>, which a
    /// shortcut may use to bring the window up either way. Any other command then only says so.
    /// </summary>
    public bool StartsApp { get; private init; }

    public static CliInvocation Read(string[] args)
    {
        List<string> command = [];
        for (int i = 0; i < (args?.Length ?? 0); i++)
        {
            string arg = args[i];
            if (arg == AppRestart.WaitArgument || arg.Equals(VirtualDevice.Argument, StringComparison.OrdinalIgnoreCase))
            {
                // Its value belongs to it.
                i++;
            }
            else if (!arg.StartsWith(VirtualDevice.Argument + "=", StringComparison.OrdinalIgnoreCase)
                     && !StartSwitches.Contains(arg, StringComparer.OrdinalIgnoreCase)
                     // macOS hands a program started from the Finder its process serial number.
                     && !arg.StartsWith("-psn_", StringComparison.Ordinal))
            {
                command.Add(arg);
            }
        }

        return new CliInvocation(command) { StartsApp = IsShow(command), LocalAnswer = AnswerLocally(command) };
    }

    /// <summary>The exit code for an answer of the running app.</summary>
    public static int ExitCodeOf(string answer) =>
        answer != null && answer.StartsWith("ERROR:", StringComparison.Ordinal) ? Failed : Done;

    private static string AnswerLocally(IReadOnlyList<string> command)
    {
        if (command.Count == 0 || !CliVerbs.TryFind(command, out CliVerb verb, out IReadOnlyList<string> rest) || verb.Local == null)
            return null;

        bool json = rest.Contains(CommandChannel.JsonOption, StringComparer.OrdinalIgnoreCase);
        return verb.Local([.. rest.Where(static a => !a.Equals(CommandChannel.JsonOption, StringComparison.OrdinalIgnoreCase))], json);
    }

    private static bool IsShow(IReadOnlyList<string> command)
    {
        if (command.Count == 0)
            return false;

        try
        {
            return CliVerbs.Normalize(CliRequest.Parse(CliRequest.Encode(command)).Args[0]) == "show";
        }
        catch (CliException)
        {
            return false;
        }
    }
}
