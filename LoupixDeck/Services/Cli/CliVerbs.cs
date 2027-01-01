using System.Globalization;
using LoupixDeck.Controllers;
using LoupixDeck.Models;
using LoupixDeck.Models.Macros;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Companion;
using LoupixDeck.Services.Macros;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Cli;

/// <summary>
/// The words the CLI understands. Each stands for a command of the app, checks its arguments
/// and says what is wrong with them, which the command itself only writes to the log.
/// </summary>
internal static class CliVerbs
{
    private const string Pages = "Pages";
    private const string Profiles = "Profiles and workspaces";
    private const string Device = "Device";
    private const string Buttons = "Buttons";
    private const string MacroVerbs = "Macros";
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
        new(Pages, "page", "<number|name>", "Go to a touch page", static call =>
            Execute(call, "System.GotoPage", Text(TouchPage(call)))),
        new(Pages, "togglepage", "<number|name>", "Go to a touch page, or back from it when it is shown", static call =>
            Execute(call, "System.TogglePage", Text(TouchPage(call)))),
        new(Pages, "nextrotarypage", "[left|right]", "Go to the next dial page", static call =>
        {
            call.ExpectArguments(1, "nextrotarypage [left|right]");
            return Execute(call, "System.NextRotaryPage" + Suffix(Side(call, 0)));
        }),
        new(Pages, "previousrotarypage", "[left|right]", "Go to the previous dial page", static call =>
        {
            call.ExpectArguments(1, "previousrotarypage [left|right]");
            return Execute(call, "System.PreviousRotaryPage" + Suffix(Side(call, 0)));
        }),
        new(Pages, "rotarypage", "<number> [left|right]", "Go to a dial page", static call =>
        {
            call.ExpectArguments(2, "rotarypage <number> [left|right]");
            RotarySide side = Side(call, 1);
            IPageManager pages = call.Controller.PageManager;
            int count = side == RotarySide.Both ? pages.RotaryButtonPages.Count : pages.GetRotaryPages(side).Count;
            return Execute(call, "System.GotoRotaryPage" + Suffix(side), Text(PageNumber(call, count, "dial page")));
        }),
        new(Pages, "nextwheelpage", string.Empty, "Go to the next page of the centre wheel", static call =>
        {
            call.ExpectArguments(0, "nextwheelpage");
            WheelPages(call);
            return Execute(call, "System.NextWheelPage");
        }),
        new(Pages, "previouswheelpage", string.Empty, "Go to the previous page of the centre wheel", static call =>
        {
            call.ExpectArguments(0, "previouswheelpage");
            WheelPages(call);
            return Execute(call, "System.PreviousWheelPage");
        }),
        new(Pages, "wheelpage", "<number>", "Go to a page of the centre wheel", static call =>
        {
            call.ExpectArguments(1, "wheelpage <number>");
            return Execute(call, "System.GotoWheelPage", Text(PageNumber(call, WheelPages(call), "wheel page")));
        }),

        new(Profiles, "profile", "<name|id>", "Switch to a profile and open its home workspace", static call =>
        {
            Profile profile = Named(call.Config.Profiles, call.Rest(), "profile", static p => p.Id, static p => p.Name);
            return Execute(call, "System.ActivateProfile", profile.Id.ToString());
        }),
        new(Profiles, "lastprofile", string.Empty, "Switch back to the profile used before", static call =>
        {
            call.ExpectArguments(0, "lastprofile");
            if (call.Service<IWorkspaceActivationService>().LastProfileId == Guid.Empty)
                throw new CliException("there is no profile to go back to yet");

            return Execute(call, "System.LastProfile");
        }),
        new(Profiles, "workspace", "<name|id>", "Switch to a workspace of the active profile", static call =>
        {
            Workspace workspace = Named(call.Config.ActiveProfile?.Workspaces ?? [], call.Rest(), "workspace",
                static w => w.Id, static w => w.Name);
            return Execute(call, "System.GotoWorkspace", workspace.Id.ToString());
        }),
        Plain(Profiles, "nextworkspace", "Switch to the next workspace of the active profile", "System.NextWorkspace"),
        Plain(Profiles, "previousworkspace", "Switch to the previous workspace of the active profile", "System.PreviousWorkspace"),
        Plain(Profiles, "home", "Return to the home workspace of the active profile", "System.GoHomeWorkspace"),

        Plain(Device, "on", "Turn the display and the lights back on", "System.DeviceOn"),
        Plain(Device, "off", "Turn the display and the lights off", "System.DeviceOff"),
        Plain(Device, "toggle-device", "Turn the display and the lights on or off", "System.DeviceToggle") with { Aliases = ["on-off"] },
        Plain(Device, "wakeup", "Reconnect the deck and turn it on", "System.DeviceWakeup"),
        new(Device, "brightness", "[<0-100>|up|down] [<step>]", "Set the display brightness, change it by a step, or show it", Brightness),

        new(Buttons, "updatebutton", "<index> <property>=<value>...", "Change a key of the shown page until the next restart", static call =>
        {
            if (call.Args.Count < 2 || !int.TryParse(call.Args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                || call.Args.Skip(1).Any(static a => !a.Contains('=')))
            {
                throw new CliException("Usage: updatebutton <index> text=<text> textColor=<color> backColor=<color> image=<file> layer=<name>");
            }

            return Execute(call, "System.UpdateButton", [.. call.Args]);
        })
        {
            Details = "The index counts the keys of the shown touch page from 0. Properties: text, textColor, backColor,\n"
                      + "image (a file; \"clear\" removes it) and layer (the layer the others are for). Nothing is saved,\n"
                      + "so a script may call this as often as it likes."
        },
        new(Buttons, "removelayer", "<index> <layer>", "Remove a layer from a key of the shown page until the next restart", static call =>
        {
            if (call.Args.Count < 2 || !int.TryParse(call.Args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                throw new CliException("Usage: removelayer <index> <layer>");

            return Execute(call, "System.RemoveLayer", call.Args[0], call.Rest(1));
        }) { Details = "The index counts the keys of the shown touch page from 0." },

        new(MacroVerbs, "macro", "<name>", "Run a macro", static call =>
            Execute(call, "System.Macro", FindMacro(call).Name)),
        new(MacroVerbs, "stopmacro", "<name>", "Stop a running macro", static call =>
            Execute(call, "System.StopMacro", FindMacro(call).Name)),
        Plain(MacroVerbs, "stopmacros", "Stop all running macros", "System.StopMacros"),

        .. CliTools.All,

        Window("show", "Show the LoupixDeck window and bring it to the front", static window => window.ShowFromTray())
            with { Details = "Starts LoupixDeck when it is not running. Every other command only says so then." },
        Window("hide", "Hide the LoupixDeck window", static window => window.MinimizeToTray()),
        Window("toggle", "Show the LoupixDeck window, or hide it when it is shown", static window => window.ToggleVisibility()),
        new(Application, "quit", string.Empty, "Quit LoupixDeck", static call =>
        {
            call.ExpectArguments(0, "quit");
            Quit();
            return Task.FromResult("OK: quitting");
        }) { NeedsDevice = false },

        .. CliQueries.All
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

    private static Task<string> Brightness(CliCall call)
    {
        const string usage = "brightness [<0-100>|up|down] [<step>]";
        call.ExpectArguments(2, usage);
        LoupedeckConfig config = call.Config;
        if (call.Args.Count == 0)
            return Task.FromResult($"{Text(config.Brightness)}%");

        string first = call.Args[0].ToLowerInvariant();
        if (first is "up" or "down")
        {
            string command = first == "up" ? "System.BrightnessUp" : "System.BrightnessDown";
            if (call.Args.Count == 1)
                return Execute(call, command);
            if (!int.TryParse(call.Args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int step) || step is < 1 or > 100)
                throw new CliException($"'{call.Args[1]}' is not a step from 1 to 100");

            return Execute(call, command, Text(step));
        }

        if (call.Args.Count > 1
            || !int.TryParse(first.TrimEnd('%'), NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value > 100)
        {
            throw new CliException($"Usage: {usage}");
        }

        // The controller watches this value and sends it to the deck, as it does for the slider.
        config.Brightness = value;
        return Task.FromResult($"OK: brightness {Text(value)}%");
    }

    /// <summary>The arguments as a touch page: its number, or its name when only one page has it.</summary>
    private static int TouchPage(CliCall call)
    {
        IList<TouchButtonPage> pages = call.Controller.PageManager.TouchButtonPages;
        string given = call.Rest();
        if (given.Length == 0)
            throw new CliException("which touch page? Give its number or name.");
        if (int.TryParse(given, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
            return InRange(number, pages.Count, "touch page");

        int[] named =
        [
            .. Enumerable.Range(1, pages.Count)
                .Where(n => string.Equals(pages[n - 1].Name, given, StringComparison.OrdinalIgnoreCase))
        ];
        return named.Length switch
        {
            1 => named[0],
            0 => throw new CliException($"there is no touch page named '{given}'"),
            _ => throw new CliException($"{named.Length} touch pages are named '{given}'. Give the number: {string.Join(", ", named)}.")
        };
    }

    /// <summary>The first argument as a page number from 1 to <paramref name="count"/>.</summary>
    private static int PageNumber(CliCall call, int count, string what)
    {
        if (call.Args.Count == 0)
            throw new CliException($"which {what}? Give its number.");
        if (!int.TryParse(call.Args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int page))
            throw new CliException($"'{call.Args[0]}' is not a page number");

        return InRange(page, count, what);
    }

    private static int InRange(int page, int count, string what)
    {
        if (count == 0)
            throw new CliException($"this deck has no {what}s");
        if (page < 1 || page > count)
            throw new CliException($"there is no {what} {page}. There are {count}.");

        return page;
    }

    /// <summary>
    /// The side named by the argument at <paramref name="index"/>; both when there is none. Only a
    /// deck with a dial column on each side pages them apart.
    /// </summary>
    private static RotarySide Side(CliCall call, int index)
    {
        if (call.Args.Count <= index)
            return RotarySide.Both;

        RotarySide side = call.Args[index].ToLowerInvariant() switch
        {
            "left" => RotarySide.Left,
            "right" => RotarySide.Right,
            _ => throw new CliException($"'{call.Args[index]}' is not a side. Write left or right.")
        };
        if (!call.Controller.PageManager.HasIndependentRotarySides)
            throw new CliException("this deck has one set of dial pages, not a left and a right one");

        return side;
    }

    /// <summary>What the commands for one side add to the name of the one for both.</summary>
    private static string Suffix(RotarySide side) => side switch
    {
        RotarySide.Left => "Left",
        RotarySide.Right => "Right",
        _ => string.Empty
    };

    /// <summary>How many pages the centre wheel has. Refuses a deck without one.</summary>
    private static int WheelPages(CliCall call)
    {
        if (call.Controller is not LoupedeckLiveSController { WheelScreenSize: > 0 })
            throw new CliException("this deck has no centre wheel");

        return call.Controller.PageManager.CurrentWheelHost?.WheelModes.Count ?? 0;
    }

    private static Macro FindMacro(CliCall call)
    {
        string name = call.Rest();
        if (name.Length == 0)
            throw new CliException("which macro? Give its name.");

        return call.Service<IMacroManager>().Get(name) ?? throw new CliException($"there is no macro '{name}'");
    }

    /// <summary>One of <paramref name="items"/> by id, or by name when only one has it.</summary>
    private static T Named<T>(IEnumerable<T> items, string given, string what, Func<T, Guid> idOf, Func<T, string> nameOf)
    {
        if (given.Length == 0)
            throw new CliException($"which {what}? Give its name or id.");

        T[] all = [.. items];
        if (Guid.TryParse(given, out Guid id) && all.Where(i => idOf(i) == id).ToArray() is [T byId])
            return byId;

        T[] named = [.. all.Where(i => string.Equals(nameOf(i), given, StringComparison.OrdinalIgnoreCase))];
        return named.Length switch
        {
            1 => named[0],
            0 => throw new CliException($"there is no {what} named '{given}'"),
            _ => throw new CliException(
                $"{named.Length} {what}s are named '{given}'. Give the id: {string.Join(", ", named.Select(i => idOf(i).ToString()))}.")
        };
    }

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
}
