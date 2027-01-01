using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LoupixDeck.Controllers;
using LoupixDeck.Models;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.Macros;
using LoupixDeck.Services.Updates;

namespace LoupixDeck.Services.Cli;

/// <summary>
/// The CLI words that only tell: which decks run, what they show, and what there is to switch
/// to or to run. Each answers as text for a person or, with <c>--json</c>, as JSON for a script.
/// </summary>
internal static class CliQueries
{
    private const string Information = "Information";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static IReadOnlyList<CliVerb> All { get; } =
    [
        new(Information, "devices", string.Empty, "List the running decks", Devices) { NeedsDevice = false },
        new(Information, "status", string.Empty, "Show what the decks show right now", Status)
        {
            NeedsDevice = false,
            Details = "Profile, workspace, open folder, pages and brightness of every running deck; with --device, of that one."
        },
        new(Information, "pages", string.Empty, "List the touch pages of the shown workspace", Pages),
        new(Information, "profiles", string.Empty, "List the profiles and their workspaces", Profiles),
        new(Information, "macros", string.Empty, "List the macros", Macros),
        new(Information, "commands", "[<search>]", "List the command ids with their parameters", Commands)
        {
            Details = "Built-in commands and those of the enabled plugins. Every word of the search has to be in the\n"
                      + "id, name, group or description of a command."
        },
        new(Information, "help", "[<command>]", "Show this help, or the help for one command", null)
        {
            NeedsDevice = false,
            Aliases = ["h", "?", "/?"],
            Local = static (args, _) => CliHelp.For(args)
        },
        new(Information, "version", string.Empty, "Show the version of LoupixDeck", null)
        {
            NeedsDevice = false,
            Local = static (_, json) => json
                ? Json(new VersionEntry(AppVersion.Text ?? "unknown"))
                : $"LoupixDeck {AppVersion.Text ?? "unknown"}"
        }
    ];

    // ──────── Decks ────────

    private static Task<string> Devices(CliCall call)
    {
        call.ExpectArguments(0, "devices");
        DeviceEntry[] decks =
        [
            .. call.Devices.Hosts.Select(static h => new DeviceEntry(h.Device.ScopeKey, NameOf(h), h.Device.Info.Name, h.Device.Serial,
                h.IsPrimary, h.Controller.IsDeviceConnected, h.Controller.Config.Geometry.Columns, h.Controller.Config.Geometry.Rows))
        ];
        return Answer(call, decks, () => decks.Length == 0
            ? "No deck is running."
            : Table(
            [
                ["ID", "NAME", "STATE", "KEYS"],
                .. decks.Select(static d => new[]
                {
                    d.Id, d.Name, (d.Connected ? "connected" : "not connected") + (d.Main ? ", main deck" : string.Empty),
                    $"{Text(d.Columns)}x{Text(d.Rows)}"
                })
            ]));
    }

    private static Task<string> Status(CliCall call)
    {
        call.ExpectArguments(0, "status");
        IReadOnlyList<DeviceHost> hosts = call.DeviceGiven ? [call.Host] : call.Devices.Hosts;
        StatusEntry[] decks = [.. hosts.Select(Describe)];
        return Answer(call, decks, () => decks.Length == 0
            ? "No deck is running."
            : string.Join(Environment.NewLine + Environment.NewLine, decks.Select(Format)));
    }

    private static StatusEntry Describe(DeviceHost host)
    {
        IDeviceController controller = host.Controller;
        LoupedeckConfig config = controller.Config;
        IPageManager pages = controller.PageManager;
        bool sides = pages.HasIndependentRotarySides;
        IWheelModeHost wheel = controller is LoupedeckLiveSController { WheelScreenSize: > 0 } ? pages.CurrentWheelHost : null;

        return new StatusEntry(host.Device.ScopeKey, NameOf(host), host.IsPrimary, controller.IsDeviceConnected, !controller.IsDeviceOff,
            config.Brightness, config.ActiveProfile?.Name, config.ActiveWorkspace?.Name, config.ActiveWorkspace?.OpenFolder?.Name,
            Position(pages.CurrentTouchPageIndex, pages.TouchButtonPages.Count, pages.CurrentTouchButtonPage?.Name),
            sides ? null : Position(pages.CurrentRotaryPageIndex, pages.RotaryButtonPages.Count, pages.CurrentRotaryButtonPage?.Name),
            sides ? Position(pages, RotarySide.Left) : null,
            sides ? Position(pages, RotarySide.Right) : null,
            wheel == null ? null : Position(wheel.WheelModeIndex, wheel.WheelModes.Count, null));
    }

    private static PagePosition Position(IPageManager pages, RotarySide side) =>
        Position(pages.GetCurrentRotaryPageIndex(side), pages.GetRotaryPages(side).Count, pages.GetCurrentRotaryPage(side)?.Name);

    /// <summary>A page as people count it, from 1. Null when there are no pages of that kind.</summary>
    private static PagePosition Position(int index, int count, string name) =>
        count == 0 ? null : new PagePosition(index + 1, count, string.IsNullOrWhiteSpace(name) ? null : name);

    private static string Format(StatusEntry deck)
    {
        List<string[]> rows =
        [
            ["Connected", deck.Connected ? "yes" : "no"],
            ["Display", (deck.DisplayOn ? "on" : "off") + $", brightness {Text(deck.Brightness)}%"],
            ["Profile", deck.Profile ?? "-"],
            ["Workspace", deck.Workspace ?? "-"]
        ];
        if (deck.Folder != null)
            rows.Add(["Folder", deck.Folder]);

        AddPage(rows, "Touch page", deck.TouchPage);
        AddPage(rows, "Dial page", deck.DialPage);
        AddPage(rows, "Left dial page", deck.LeftDialPage);
        AddPage(rows, "Right dial page", deck.RightDialPage);
        AddPage(rows, "Wheel page", deck.WheelPage);

        return $"{deck.Name} ({deck.Id}){(deck.Main ? ", main deck" : string.Empty)}{Environment.NewLine}{Table(rows, "  ")}";
    }

    private static void AddPage(List<string[]> rows, string label, PagePosition page)
    {
        if (page != null)
            rows.Add([label, $"{Text(page.Page)} of {Text(page.Pages)}" + (page.Name == null ? string.Empty : $" ({page.Name})")]);
    }

    // ──────── What there is to switch to ────────

    private static Task<string> Pages(CliCall call)
    {
        call.ExpectArguments(0, "pages");
        IPageManager pages = call.Controller.PageManager;
        PageEntry[] list =
        [
            .. pages.TouchButtonPages.Select((page, index) =>
                new PageEntry(index + 1, string.IsNullOrWhiteSpace(page.Name) ? null : page.Name, index == pages.CurrentTouchPageIndex))
        ];
        return Answer(call, list, () => list.Length == 0
            ? "This workspace has no touch pages."
            : Table([.. list.Select(static p => new[] { p.Shown ? "*" : string.Empty, Text(p.Page), p.Name ?? string.Empty })]));
    }

    private static Task<string> Profiles(CliCall call)
    {
        call.ExpectArguments(0, "profiles");
        LoupedeckConfig config = call.Config;
        ProfileEntry[] list =
        [
            .. config.Profiles.Select(p => new ProfileEntry(p.Id.ToString(), p.Name, p.Id == config.ActiveProfileId, p.Id == config.StartupProfileId,
            [
                .. p.Workspaces.Select(w => new WorkspaceEntry(w.Id.ToString(), w.Name,
                    p.Id == config.ActiveProfileId && w.Id == config.ActiveWorkspaceId, w.Id == p.HomeWorkspaceId))
            ]))
        ];
        return Answer(call, list, () =>
        {
            StringBuilder text = new();
            foreach (ProfileEntry profile in list)
            {
                text.Append(profile.Active ? "* " : "  ").Append(profile.Name).AppendLine(profile.Startup ? "  (startup)" : string.Empty);
                foreach (WorkspaceEntry workspace in profile.Workspaces)
                    text.Append(workspace.Active ? "    * " : "      ").Append(workspace.Name).AppendLine(workspace.Home ? "  (home)" : string.Empty);
            }

            return text.ToString().TrimEnd();
        });
    }

    // ──────── What there is to run ────────

    private static Task<string> Macros(CliCall call)
    {
        call.ExpectArguments(0, "macros");
        string[] names = [.. call.Service<IMacroManager>().Macros.Select(static m => m.Name)];
        return Answer(call, names, () => names.Length == 0 ? "There are no macros." : string.Join(Environment.NewLine, names));
    }

    private static Task<string> Commands(CliCall call)
    {
        string[] words = [.. call.Args];
        CommandEntry[] list =
        [
            .. call.Service<ICommandRegistry>().GetAll()
                .Where(static c => c.Info != null)
                .Where(c => words.All(word => new[] { c.CommandName, c.Info.DisplayName, c.Info.Group, c.Info.Description }
                    .Any(text => text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true)))
                .Select(static c => new CommandEntry(c.CommandName, c.Info.DisplayName, c.Info.Group, c.Info.Description,
                    string.IsNullOrEmpty(c.Info.OwnerPluginId) ? null : c.Info.OwnerPluginId,
                    [.. (c.Info.Parameters ?? []).Select(static p => p.Name)]))
        ];
        return Answer(call, list, () => list.Length == 0
            ? $"No command matches '{call.Rest()}'."
            : Table(
            [
                ["COMMAND", "NAME", "GROUP"],
                .. list.Select(static c => new[]
                {
                    string.Join(' ', c.Parameters.Select(static p => $"<{p}>").Prepend(c.Command)), c.Name ?? string.Empty, c.Group ?? string.Empty
                })
            ]));
    }

    // ──────── Output ────────

    private static Task<string> Answer(CliCall call, object data, Func<string> text) =>
        Task.FromResult(call.Json ? Json(data) : text());

    private static string Json(object data) => JsonSerializer.Serialize(data, JsonOptions);

    /// <summary>Rows as columns of even width.</summary>
    private static string Table(IReadOnlyList<string[]> rows, string indent = "")
    {
        int[] widths = [.. Enumerable.Range(0, rows.Max(static r => r.Length)).Select(column => rows.Max(r => r[column].Length))];
        return string.Join(Environment.NewLine,
            rows.Select(row => (indent + string.Join("  ", row.Select((cell, column) => cell.PadRight(widths[column])))).TrimEnd()));
    }

    private static string NameOf(DeviceHost host) => host.Device.OwnName ?? host.Device.Info.Name;

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    private sealed record DeviceEntry(string Id, string Name, string Model, string Serial, bool Main, bool Connected, int Columns, int Rows);

    private sealed record PagePosition(int Page, int Pages, string Name);

    private sealed record StatusEntry(string Id, string Name, bool Main, bool Connected, bool DisplayOn, int Brightness, string Profile,
        string Workspace, string Folder, PagePosition TouchPage, PagePosition DialPage, PagePosition LeftDialPage, PagePosition RightDialPage,
        PagePosition WheelPage);

    private sealed record PageEntry(int Page, string Name, bool Shown);

    private sealed record ProfileEntry(string Id, string Name, bool Active, bool Startup, IReadOnlyList<WorkspaceEntry> Workspaces);

    private sealed record WorkspaceEntry(string Id, string Name, bool Active, bool Home);

    private sealed record CommandEntry(string Command, string Name, string Group, string Description, string Plugin, IReadOnlyList<string> Parameters);

    private sealed record VersionEntry(string Version);
}
