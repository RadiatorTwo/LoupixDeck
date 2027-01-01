using System.Globalization;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Companion;
using LoupixDeck.Utils;
using Microsoft.Extensions.DependencyInjection;

namespace LoupixDeck.Services.Cli;

/// <summary>
/// The words the CLI understands. Each stands for a command of the app, checks its arguments
/// and says what is wrong with them, which the command itself only writes to the log.
/// </summary>
internal static class CliVerbs
{
    private const string Pages = "Pages";
    private const string Device = "Device";
    private const string Buttons = "Buttons";
    private const string Application = "Application";

    /// <summary>
    /// How long an answer waits for its command. One that takes longer, such as a macro, keeps
    /// running and the answer says so.
    /// </summary>
    private static readonly TimeSpan CommandWait = TimeSpan.FromSeconds(3);

    public static IReadOnlyList<CliVerb> All { get; } =
    [
        Plain(Pages, "nextpage", "Go to the next touch page", "System.NextPage"),
        Plain(Pages, "previouspage", "Go to the previous touch page", "System.PreviousPage"),
        new(Pages, "page", "<number>", "Go to a touch page", static call =>
        {
            call.ExpectArguments(1, "page <number>");
            int page = PageNumber(call, call.Controller.PageManager.TouchButtonPages.Count, "touch page");
            return Execute(call, "System.GotoPage", Text(page));
        }),
        Plain(Pages, "nextrotarypage", "Go to the next dial page", "System.NextRotaryPage"),
        Plain(Pages, "previousrotarypage", "Go to the previous dial page", "System.PreviousRotaryPage"),
        new(Pages, "rotarypage", "<number>", "Go to a dial page", static call =>
        {
            call.ExpectArguments(1, "rotarypage <number>");
            int page = PageNumber(call, call.Controller.PageManager.RotaryButtonPages.Count, "dial page");
            return Execute(call, "System.GotoRotaryPage", Text(page));
        }),

        Plain(Device, "on", "Turn the display and the lights back on", "System.DeviceOn"),
        Plain(Device, "off", "Turn the display and the lights off", "System.DeviceOff"),
        Plain(Device, "toggle-device", "Turn the display and the lights on or off", "System.DeviceToggle") with { Aliases = ["on-off"] },
        Plain(Device, "wakeup", "Reconnect the deck and turn it on", "System.DeviceWakeup"),

        new(Buttons, "updatebutton", "<index> <property>=<value>...",
            "Change a key of the shown page until the next restart (text, textColor, backColor, image, layer)", static call =>
            {
                if (call.Args.Count < 2 || !int.TryParse(call.Args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                    || call.Args.Skip(1).Any(static a => !a.Contains('=')))
                {
                    throw new CliException("Usage: updatebutton <index> text=<text> textColor=<color> backColor=<color> image=<file> layer=<name>");
                }

                return Execute(call, "System.UpdateButton", [.. call.Args]);
            }),
        new(Buttons, "removelayer", "<index> <layer>", "Remove a layer from a key of the shown page until the next restart", static call =>
        {
            if (call.Args.Count < 2 || !int.TryParse(call.Args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                throw new CliException("Usage: removelayer <index> <layer>");

            return Execute(call, "System.RemoveLayer", call.Args[0], call.Rest(1));
        }),

        Window("show", "Show the LoupixDeck window and bring it to the front", static window => window.ShowFromTray()),
        Window("hide", "Hide the LoupixDeck window", static window => window.MinimizeToTray()),
        Window("toggle", "Show the LoupixDeck window, or hide it when it is shown", static window => window.ToggleVisibility()),
        new(Application, "quit", string.Empty, "Quit LoupixDeck", static call =>
        {
            call.ExpectArguments(0, "quit");
            Quit();
            return Task.FromResult("OK: quitting");
        }) { NeedsDevice = false }
    ];

    private static readonly Dictionary<string, CliVerb> ByWord = All
        .SelectMany(static v => v.Aliases.Prepend(v.Name).Select(word => (Word: Normalize(word), Verb: v)))
        .ToDictionary(static e => e.Word, static e => e.Verb, StringComparer.Ordinal);

    /// <summary>
    /// The verb <paramref name="args"/> starts with, and the arguments for it. A number may be
    /// written onto the verb (<c>page3</c>), as the first versions of the CLI asked for.
    /// </summary>
    public static bool TryFind(IReadOnlyList<string> args, out CliVerb verb, out IReadOnlyList<string> rest)
    {
        string word = Normalize(args[0]);
        if (ByWord.TryGetValue(word, out verb))
        {
            rest = [.. args.Skip(1)];
            return true;
        }

        int digits = word.Length;
        while (digits > 0 && char.IsAsciiDigit(word[digits - 1]))
            digits--;
        if (digits > 0 && digits < word.Length && ByWord.TryGetValue(word[..digits], out verb))
        {
            rest = [word[digits..], .. args.Skip(1)];
            return true;
        }

        rest = null;
        return false;
    }

    /// <summary>Hyphens and underscores do not count, so <c>next-page</c> is <c>nextpage</c>.</summary>
    public static string Normalize(string word) =>
        word.Replace("-", string.Empty).Replace("_", string.Empty).ToLowerInvariant();

    /// <summary>Quits the app the way its own Quit does. Also used before the app is fully up.</summary>
    public static void Quit()
    {
        if (WindowHelper.GetMainWindow() is Views.MainWindow window)
            window.QuitApplication();
        else
            Environment.Exit(0);
    }

    /// <summary>
    /// Runs a chain of commands on the deck of <paramref name="call"/> and answers once they are
    /// through, or after <see cref="CommandWait"/> when they take longer.
    /// </summary>
    public static async Task<string> Execute(CliCall call, CommandBinding commands)
    {
        ICommandService service = call.Service<ICommandService>();
        ICompanionCoordinator companions = call.Service<ICompanionCoordinator>();
        string text = commands.ToLegacyString();

        // The command service skips these and only writes that to the log.
        if (commands.FirstOrDefault(c => CompanionCommandPolicy.IsBlocked(companions, call.Host.Device.ScopeKey, c.Name)) is { } blocked)
            throw new CliException($"'{blocked.Name}' was not run: the companion setup of this deck does not allow it");

        Task run = service.ExecuteCommand(commands, ButtonTargets.None);
        if (await Task.WhenAny(run, Task.Delay(CommandWait)) != run)
        {
            _ = run.ContinueWith(static failed => Console.WriteLine($"[CLI] command failed: {failed.Exception?.GetBaseException()}"),
                TaskContinuationOptions.OnlyOnFaulted);
            return $"OK: {text} (still running)";
        }

        try
        {
            await run;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[CLI] command failed: {ex}");
            throw new CliException($"{text} failed: {ex.Message}");
        }

        return $"OK: {text}";
    }

    private static Task<string> Execute(CliCall call, string command, params string[] parameters) =>
        Execute(call, CommandBinding.Of(CommandCall.Create(command, parameters)));

    /// <summary>A verb without arguments that runs one command.</summary>
    private static CliVerb Plain(string group, string name, string summary, string command) =>
        new(group, name, string.Empty, summary, call =>
        {
            call.ExpectArguments(0, name);
            return Execute(call, command);
        });

    /// <summary>A verb for the main window. It needs no deck: the window is there without one.</summary>
    private static CliVerb Window(string name, string summary, Action<Views.MainWindow> act) =>
        new(Application, name, string.Empty, summary, call =>
        {
            call.ExpectArguments(0, name);
            if (WindowHelper.GetMainWindow() is not Views.MainWindow window)
                throw new CliException("the window is not there yet");

            act(window);
            return Task.FromResult($"OK: {name}");
        }) { NeedsDevice = false };

    /// <summary>The first argument as a page number from 1 to <paramref name="count"/>.</summary>
    private static int PageNumber(CliCall call, int count, string what)
    {
        if (call.Args.Count == 0)
            throw new CliException($"which {what}? Give its number.");
        if (!int.TryParse(call.Args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int page))
            throw new CliException($"'{call.Args[0]}' is not a page number");
        if (page < 1 || page > count)
            throw new CliException($"there is no {what} {page}. There are {count}.");

        return page;
    }

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
}
