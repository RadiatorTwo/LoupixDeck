using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media;
using Avalonia.Threading;
using LoupixDeck.Commands;
using LoupixDeck.Commands.Base;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Actions;
using LoupixDeck.Services.Animation;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.Companion;
using LoupixDeck.Services.History;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.ActionPanel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SkiaSharp;

namespace LoupixDeck.Services.Mcp;

/// <summary>The tools an AI agent gets. Everything that touches a deck runs on the UI thread, through the
/// same services as the main window, so edits are saved, drawn and undone the same way.</summary>
[McpServerToolType]
public sealed class DeckTools(IDeviceHostRegistry devices, IMcpApproval approval)
{
    public const string Instructions =
        "Reads and edits the touch keys of a stream deck managed by LoupixDeck. Pages and keys are numbered from 1; " +
        "keys run left to right, top to bottom. Start with get_layout. Find commands with list_commands and ready-made " +
        "plugin actions (such as single lights or scenes) with list_actions. Check the result with render_page.";

    private const int MaxResults = 200;
    private const int MaxIcons = 50;
    private const string PathSeparator = " / ";
    private const string HiddenValue = "(hidden)";

    /// <summary>A plugin gets five seconds for its menu; see <see cref="MenuTreeBuilder"/>.</summary>
    private static readonly TimeSpan MenuTimeout = TimeSpan.FromSeconds(6);

    // ───────── Reading ─────────

    [McpServerTool(Name = "list_devices", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the running decks with their key grid.")]
    public Task<IReadOnlyList<DeviceSummary>> ListDevices() => OnUi<IReadOnlyList<DeviceSummary>>(() =>
    [
        .. devices.Hosts.Select(h =>
        {
            LoupedeckConfig config = h.Controller.Config;
            return new DeviceSummary(h.Device.ScopeKey, NameOf(h), h.IsPrimary, h.Controller.IsDeviceConnected,
                config.Geometry.Columns, config.Geometry.Rows);
        })
    ]);

    [McpServerTool(Name = "get_layout", ReadOnly = true, OpenWorld = false)]
    [Description("Returns the profiles and workspaces of a deck, and the touch pages of the active workspace with their " +
                 "assigned keys. Keys that are not listed are empty. Values of shell, launch and macro commands are hidden. " +
                 "Icon sizes are percent of the key, label sizes pixels, x and y pixels from the centre of the key.")]
    public Task<DeckLayout> GetLayout(
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(() =>
    {
        DeviceHost host = FindDevice(device);
        LoupedeckConfig config = host.Controller.Config;
        ICommandRegistry registry = host.Provider.GetRequiredService<ICommandRegistry>();
        return new DeckLayout(host.Device.ScopeKey, config.Geometry.Columns, config.Geometry.Rows,
            [
                .. config.Profiles.Select(p => new ProfileSummary(p.Name, p.Id == config.ActiveProfileId,
                    [.. p.Workspaces.Select(w => new WorkspaceSummary(w.Name, w.Id == config.ActiveWorkspaceId))]))
            ],
            [
                .. config.TouchButtonPages.Select((page, index) => new PageSummary(index + 1, page.PageName,
                    index == config.CurrentTouchPageIndex,
                    [
                        .. page.TouchButtons.Where(k => k.Index < config.Geometry.GridSlots && !IsEmpty(k))
                            .Select(k => Describe(k, registry))
                    ]))
            ]);
    });

    [McpServerTool(Name = "list_commands", ReadOnly = true, OpenWorld = false)]
    [Description("Lists commands a touch key can run, built-in ones and those of plugins, with their parameters.")]
    public Task<SearchResult<CommandSummary>> ListCommands(
        [Description("Words to look for in name, group and description. Omit for all.")] string search = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(() =>
    {
        DeviceHost host = FindDevice(device);
        IServiceProvider services = host.Provider;
        ICommandParameterOptions options = services.GetRequiredService<ICommandParameterOptions>();
        ICommandRegistry registry = services.GetRequiredService<ICommandRegistry>();
        return Limit(registry.GetAll()
            .Where(c => c.Info != null && !c.HiddenFromMenu && !c.Info.Hidden && WorksOnTouchKey(host, c)
                        && Matches(search, c.CommandName, c.Info.DisplayName, c.Info.Group, c.Info.Description))
            .Select(c => new CommandSummary(c.CommandName, c.Info.DisplayName, c.Info.Group, c.Info.Description,
                c.Info.OwnerPluginId, GuardedCommands.Contains(registry, c.CommandName),
                [.. c.Info.Parameters.Select(p => Describe(p, options))])), MaxResults);
    });

    [McpServerTool(Name = "list_actions", ReadOnly = true, OpenWorld = false)]
    [Description("Lists ready-made actions from the command menu, including what plugins offer right now, for example each " +
                 "Home Assistant light or OBS scene. Pass a path to set_button as action.")]
    public Task<SearchResult<ActionSummary>> ListActions(
        [Description("Words to look for in the path. Omit for all.")] string search = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        IReadOnlyList<(string Path, MenuEntry Entry)> actions = await LoadActions(FindDevice(device));
        return Limit(actions.Where(a => Matches(search, a.Path))
            .Select(a => new ActionSummary(a.Path, a.Entry.Command, a.Entry.Description)), MaxResults);
    });

    [McpServerTool(Name = "search_icons", ReadOnly = true, OpenWorld = false)]
    [Description("Finds Material Design icons for set_button by name, alias or tag.")]
    public SearchResult<string> SearchIcons([Description("For example: lightbulb")] string search)
    {
        if (string.IsNullOrWhiteSpace(search))
            throw new McpException("Give at least one word to look for.");

        // Names first, so "play" does not drown in everything tagged with it.
        return Limit(SymbolLibrary.FullIcons(SymbolFontLibrary.Mdi)
            .Where(i => Matches(search, [i.Id, i.DisplayName, .. i.Aliases, .. i.Tags]))
            .OrderByDescending(i => Matches(search, i.Id)).ThenBy(static i => i.Id.Length)
            .Select(static i => i.Id), MaxIcons);
    }

    [McpServerTool(Name = "render_page", ReadOnly = true, OpenWorld = false)]
    [Description("Returns a picture of a touch page as the deck draws it. Side strips are left out, and live plugin content " +
                 "may be missing on a page that is not shown.")]
    public Task<ImageContentBlock> RenderPage(
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(() =>
    {
        DeviceHost host = FindDevice(device);
        TouchButtonPage target = FindPage(host, page);
        LoupedeckDevice.Device.LoupedeckDevice hardware = host.Provider.GetRequiredService<IDeviceService>().Device
            ?? throw new McpException("The deck is not connected, so its page cannot be drawn.");

        using SKBitmap bitmap = BitmapHelper.RenderTouchPage(target, host.Controller.Config, hardware);
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return ImageContentBlock.FromBytes(png.ToArray(), "image/png");
    });

    // ───────── Editing ─────────

    [McpServerTool(Name = "set_button", Destructive = true, OpenWorld = false)]
    [Description("Changes one touch key of the active workspace and saves it. Give either command or action to replace what the " +
                 "key does, which also replaces its look; without both only the given parts of the look change. Shell, launch and " +
                 "macro commands need the user's approval in LoupixDeck, so the call may take up to two minutes.")]
    public Task<KeySummary> SetButton(
        [Description("Key number, from 1.")] int key,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Command name from list_commands.")] string command = null,
        [Description("Values for the parameters of command, by name.")] Dictionary<string, string> parameters = null,
        [Description("Path from list_actions, instead of command.")] string action = null,
        [Description("Text on the key. Empty removes it.")] string label = null,
        [Description("Icon id from search_icons. Empty removes it.")] string icon = null,
        [Description("Text colour, such as #FFFFFF.")] string textColor = null,
        [Description("Icon colour, such as #FFC107.")] string iconColor = null,
        [Description("Background colour, such as #202020.")] string backgroundColor = null,
        [Description("Longer side of the icon in percent of the key, for example 60.")] int? iconSize = null,
        [Description("Pixels the icon sits right of the centre of the key; negative is left.")] int? iconX = null,
        [Description("Pixels the icon sits below the centre of the key; negative is above.")] int? iconY = null,
        [Description("Font size of the label in pixels.")] int? textSize = null,
        [Description("Pixels the label sits right of the centre of the key; negative is left.")] int? textX = null,
        [Description("Pixels the label sits below the centre of the key; negative is above.")] int? textY = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        TouchKeyLook look = new()
        {
            Label = label,
            Icon = icon,
            TextColor = ParseColor(textColor),
            IconColor = ParseColor(iconColor),
            BackColor = ParseColor(backgroundColor),
            IconSize = iconSize,
            IconX = iconX,
            IconY = iconY,
            TextSize = textSize,
            TextX = textX,
            TextY = textY
        };
        if (!string.IsNullOrEmpty(icon) && !TouchKeyLook.IsKnownIcon(icon))
            throw new McpException($"There is no icon '{icon}'. Use search_icons.");
        if (command != null && action != null)
            throw new McpException("Give either command or action, not both.");
        if (command == null && parameters is { Count: > 0 })
            throw new McpException("parameters need a command.");
        if (command == null && action == null && look == new TouchKeyLook())
            throw new McpException("Nothing to change was given.");

        DeviceHost host = FindDevice(device);
        // Fixed before anything is awaited: the user may turn the page while a plugin or a question is pending.
        TouchButtonPage targetPage = FindPage(host, page);
        TouchButton target = FindKey(host, targetPage, key);
        int keySize = host.Controller.Config.Geometry.KeySize;
        if (look.FindError(keySize) is { } error)
            throw new McpException(error);
        // A new command brings its own look, so only a restyled key can be checked beforehand.
        if (command == null && action == null && look.FindMissingPart(target) is { } missing)
            throw new McpException($"Key {key} has no {missing} of its own to style. If a plugin draws the key, change the " +
                                   "parameters of its command instead.");
        EnsureNoDialog();

        if (command != null || action != null)
        {
            (ActionPanelItemViewModel item, string value) = command != null
                ? BuildCommand(host, command, parameters, label)
                : (await FindAction(host, action, label), null);
            await Approve(host, targetPage, key, item, value);

            // Both may have taken a while.
            EnsureNoDialog();
            if (!devices.Hosts.Contains(host) || !host.Controller.Config.TouchButtonPages.Contains(targetPage))
                throw new McpException("The page is gone or another workspace is active. Nothing was changed.");

            IPanelAssignmentService assignment = host.Provider.GetRequiredService<IPanelAssignmentService>();
            bool assigned = value != null
                ? await assignment.AssignAsync(item, target, value)
                : await assignment.AssignAsync(item, target);
            if (!assigned)
                throw new McpException("The command cannot be put on this key, or a value is not usable. Nothing was changed.");
        }

        look.ApplyTo(target, keySize);
        await Save(host);
        return Describe(target, host.Provider.GetRequiredService<ICommandRegistry>());
    });

    [McpServerTool(Name = "clear_button", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Empties one touch key of the active workspace and saves it.")]
    public Task<string> ClearButton(
        [Description("Key number, from 1.")] int key,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        TouchButton target = FindKey(host, FindPage(host, page), key);
        EnsureNoDialog();
        ButtonContentReset.ClearTouchContent(target);
        await Save(host);
        return "Cleared.";
    });

    [McpServerTool(Name = "undo", Destructive = true, OpenWorld = false)]
    [Description("Undoes the latest edit of a deck's layout, like Undo in the main window. That can be an edit the user made.")]
    public Task<string> Undo(
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        IWorkspaceHistoryService history = FindDevice(device).Provider.GetRequiredService<IWorkspaceHistoryService>();
        EnsureNoDialog();
        if (!history.CanUndo)
            return "There is nothing to undo.";

        await history.Undo();
        return "Undone.";
    });

    // ───────── Commands ─────────

    /// <summary>The panel row for a command, and the value of one that asks for it (a shell command line
    /// or a web address).</summary>
    private static (ActionPanelItemViewModel Item, string Value) BuildCommand(DeviceHost host, string name,
        Dictionary<string, string> given, string label)
    {
        ICommandRegistry registry = host.Provider.GetRequiredService<ICommandRegistry>();
        // Never pass an unknown name on: the command service would run it through the shell.
        if (registry.Get(name) is not { Info: { } info } registered)
            throw new McpException($"There is no command '{name}'. Use list_commands.");
        if (!WorksOnTouchKey(host, registered))
            throw new McpException($"'{name}' does not work on a touch key of this deck.");

        given ??= [];
        IPanelAssignmentService assignment = host.Provider.GetRequiredService<IPanelAssignmentService>();
        ActionPanelItemViewModel prompting = new(new MenuEntry(info.DisplayName, name) { Icon = info.Icon });
        if (assignment.NeedsParameter(prompting, out _))
        {
            if (given.Count != 1 || string.IsNullOrWhiteSpace(given.Values.First()))
                throw new McpException($"'{name}' needs exactly one parameter: the {(name == ShellCommand.CommandName ? "command line" : "web address")}.");
            return (prompting, given.Values.First());
        }

        Dictionary<string, string> named = new(given, StringComparer.OrdinalIgnoreCase);
        string unknown = named.Keys.FirstOrDefault(k => !info.Parameters.Any(p => p.Name.Equals(k, StringComparison.OrdinalIgnoreCase)));
        if (unknown != null)
        {
            string known = info.Parameters.Count == 0 ? "none" : string.Join(", ", info.Parameters.Select(static p => p.Name));
            throw new McpException($"'{name}' has no parameter '{unknown}'. Its parameters: {known}.");
        }

        // Every parameter is named, because the builder puts the entry's name into the first one otherwise.
        Dictionary<string, string> values = info.Parameters.ToDictionary(static p => p.Name, p =>
            named.TryGetValue(p.Name, out string value) ? value ?? string.Empty
            : p.DefaultValue ?? ParameterDefaults.GetDefaultValue(p.ParameterType)?.ToString() ?? string.Empty);
        foreach (ParameterDescriptor parameter in info.Parameters.Where(static p => p.ParameterType.IsEnum))
        {
            if (!Enum.TryParse(parameter.ParameterType, values[parameter.Name], true, out object parsed)
                || !Enum.IsDefined(parameter.ParameterType, parsed))
                throw new McpException($"'{values[parameter.Name]}' is not a value of '{parameter.Name}'. See list_commands.");
            values[parameter.Name] = parsed.ToString();
        }

        string title = string.IsNullOrEmpty(label) ? info.DisplayName : label;
        return (new ActionPanelItemViewModel(new MenuEntry(title, name, null, values) { Icon = info.Icon }), null);
    }

    /// <summary>The same conditions as the command menu, see <see cref="CommandGroupMenuContributor"/>.</summary>
    private static bool WorksOnTouchKey(DeviceHost host, RegisteredCommand command)
    {
        LoupedeckDevice.Device.LoupedeckDevice hardware = host.Provider.GetRequiredService<IDeviceService>().Device;
        return command.SupportedTargets.HasFlag(ButtonTargets.TouchButton)
               && (!command.RequiresSideStrips || hardware?.HasSideStrips == true)
               && (!command.RequiresDialLabels || hardware is LoupedeckDevice.Device.LoupedeckLiveSDevice)
               && (!command.RequiresWheel || hardware?.HasWheel == true)
               && !CompanionCommandPolicy.IsBlocked(host.Provider.GetRequiredService<ICompanionCoordinator>(),
                   host.Device.ScopeKey, command.CommandName);
    }

    private static async Task<ActionPanelItemViewModel> FindAction(DeviceHost host, string path, string label)
    {
        MenuEntry entry = (await LoadActions(host)).FirstOrDefault(a => a.Path == path).Entry
            ?? throw new McpException($"There is no action '{path}'. Use list_actions.");
        ActionPanelItemViewModel item = new(entry);
        if (host.Provider.GetRequiredService<IPanelAssignmentService>().NeedsParameter(item, out _))
            throw new McpException($"This action needs a value. Use the command '{entry.Command}' with a parameter instead.");
        return item;
    }

    /// <summary>The commands of the menu, each with its path.</summary>
    private static async Task<IReadOnlyList<(string Path, MenuEntry Entry)>> LoadActions(DeviceHost host)
    {
        ObservableCollection<MenuEntry> groups = [];
        await host.Provider.GetRequiredService<IMenuTreeBuilder>().BuildInto(groups, ButtonTargets.TouchButton);

        // The groups of plugins fill in later, on this thread.
        long started = Environment.TickCount64;
        while (groups.Any(static g => g.IsLoading) && Environment.TickCount64 - started < MenuTimeout.TotalMilliseconds)
            await Task.Delay(50);

        ICommandRegistry registry = host.Provider.GetRequiredService<ICommandRegistry>();
        List<(string, MenuEntry)> actions = [];
        foreach (MenuEntry group in groups)
            Collect(group, group.Name);
        return actions;

        void Collect(MenuEntry entry, string path)
        {
            if (!string.IsNullOrEmpty(entry.Command) && !entry.IsCommandGroup && registry.Contains(entry.Command))
                actions.Add((path, entry));
            foreach (MenuEntry child in entry.Children.ToList())
                Collect(child, path + PathSeparator + child.Name);
        }
    }

    private async Task Approve(DeviceHost host, TouchButtonPage page, int key, ActionPanelItemViewModel item, string value)
    {
        if (!GuardedCommands.Contains(host.Provider.GetRequiredService<ICommandRegistry>(), item.Entry.Command))
            return;

        string shown = value == null
            ? host.Provider.GetRequiredService<ICommandBuilder>().CreateCallFromMenuEntry(item.Entry)?.ToLegacyString() ?? item.Entry.Command
            : $"{item.Entry.Command}: {value}";
        if (!GuardedCommands.IsShowable(shown))
            throw new McpException($"The command cannot be shown to the user for approval. Keep it under {GuardedCommands.MaxLength} " +
                                   "characters and without control characters.");

        int number = host.Controller.Config.TouchButtonPages.IndexOf(page) + 1;
        if (!await approval.AskAsync(NameOf(host), $"{number}/{key}", shown))
            throw new McpException("The user did not allow this command. Nothing was changed.");
    }

    // ───────── Decks, pages and keys ─────────

    private DeviceHost FindDevice(string id) =>
        (string.IsNullOrWhiteSpace(id) ? devices.Primary : devices.Find(id))
        ?? throw new McpException(string.IsNullOrWhiteSpace(id) ? "No deck is running." : $"There is no running deck '{id}'. Use list_devices.");

    private static TouchButtonPage FindPage(DeviceHost host, int? number)
    {
        LoupedeckConfig config = host.Controller.Config;
        int index = number - 1 ?? config.CurrentTouchPageIndex;
        return index >= 0 && index < config.TouchButtonPages.Count
            ? config.TouchButtonPages[index]
            : throw new McpException($"There is no page {index + 1}. The workspace has {config.TouchButtonPages.Count}.");
    }

    private static TouchButton FindKey(DeviceHost host, TouchButtonPage page, int number)
    {
        int slots = host.Controller.Config.Geometry.GridSlots;
        return (number >= 1 && number <= slots ? page.TouchButtons.FirstOrDefault(k => k.Index == number - 1) : null)
               ?? throw new McpException($"There is no key {number}. The deck has {slots}.");
    }

    /// <summary>An open editor holds the same key and would mix its changes with the agent's.</summary>
    private static void EnsureNoDialog()
    {
        if (WindowHelper.GetMainWindow()?.OwnedWindows.Any(static w => w is { IsVisible: true, IsDialog: true }) == true)
            throw new McpException("A dialog is open in LoupixDeck. Ask the user to close it, then try again.");
    }

    /// <summary>Saves, which also records the undo step, and picks up new live content.</summary>
    private static async Task Save(DeviceHost host)
    {
        await host.Controller.SaveConfigAsync();
        host.Provider.GetRequiredService<IDynamicTextManager>().Rescan();
        host.Provider.GetRequiredService<IButtonAnimationManager>().Rescan();
    }

    private static string NameOf(DeviceHost host) => host.Device.OwnName ?? host.Device.Info.Name;

    private static bool IsEmpty(TouchButton key) =>
        CommandBinding.IsNullOrEmpty(key.Command) && key.Layers is not { Count: > 0 } && !key.BackgroundEnabled;

    private static KeySummary Describe(TouchButton key, ICommandRegistry registry) => new(key.Index + 1,
        TouchKeyLook.CaptionOf(key) is { } label
            ? new LabelSummary(label.Text, label.TextColor.ToString(), label.TextSize, label.PositionX, label.PositionY) : null,
        TouchKeyLook.IconOf(key) is { } icon
            ? new IconSummary(icon.IsImageIcon ? null : icon.SymbolId, icon.IsTintable ? icon.Tint.ToString() : null,
                TouchKeyLook.SizeOf(icon), icon.PositionX, icon.PositionY) : null,
        key.BackgroundEnabled ? key.BackColor.ToString() : null,
        [.. (key.Command ?? CommandBinding.Empty).Select(c => Describe(c, registry))]);

    /// <summary>A command line or a text to type may hold a password, so the values of guarded commands stay here.</summary>
    private static AssignedCommand Describe(CommandCall call, ICommandRegistry registry) =>
        !registry.Contains(call.Name) ? new AssignedCommand(ShellCommand.CommandName, [HiddenValue])
        : GuardedCommands.Contains(registry, call.Name) ? new AssignedCommand(call.Name, [HiddenValue])
        : new AssignedCommand(call.Name, call.GetParameters(registry.Get(call.Name).Info));

    private static ParameterSummary Describe(ParameterDescriptor parameter, ICommandParameterOptions options) => new(
        parameter.Name, parameter.IsForm ? "json" : parameter.ParameterType.Name, parameter.DefaultValue,
        parameter.ParameterType.IsEnum ? [.. options.For(parameter.ParameterType).Select(static o => o.Value)] : null);

    // ───────── Helpers ─────────

    private static Color? ParseColor(string text) =>
        text == null ? null
        : Color.TryParse(text, out Color color) ? color
        : throw new McpException($"'{text}' is not a colour. Use a form like #FFC107.");

    private static bool Matches(string search, params IEnumerable<string> texts) =>
        string.IsNullOrWhiteSpace(search)
        || search.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => texts.Any(t => t?.Contains(word, StringComparison.OrdinalIgnoreCase) == true));

    private static SearchResult<T> Limit<T>(IEnumerable<T> found, int max)
    {
        List<T> all = [.. found];
        return new SearchResult<T>(all.Count, [.. all.Take(max)]);
    }

    private static Task<T> OnUi<T>(Func<T> read) => Dispatcher.UIThread.InvokeAsync(read).GetTask();

    private static Task<T> OnUi<T>(Func<Task<T>> edit) => Dispatcher.UIThread.InvokeAsync(edit);
}

public sealed record DeviceSummary(string Id, string Name, bool Main, bool Connected, int Columns, int Rows);

public sealed record DeckLayout(string Device, int Columns, int Rows, IReadOnlyList<ProfileSummary> Profiles,
    IReadOnlyList<PageSummary> Pages);

public sealed record ProfileSummary(string Name, bool Active, IReadOnlyList<WorkspaceSummary> Workspaces);

public sealed record WorkspaceSummary(string Name, bool Active);

public sealed record PageSummary(int Page, string Name, bool Shown, IReadOnlyList<KeySummary> Keys);

public sealed record KeySummary(int Key, LabelSummary Label, IconSummary Icon, string Background,
    IReadOnlyList<AssignedCommand> Commands);

/// <summary>Size in pixels; X and Y from the centre of the key.</summary>
public sealed record LabelSummary(string Text, string Color, int Size, int X, int Y);

/// <summary>Size in percent of the key; X and Y in pixels from its centre. No id for a picture from an icon pack.</summary>
public sealed record IconSummary(string Id, string Color, int Size, int X, int Y);

public sealed record AssignedCommand(string Name, IReadOnlyList<string> Values);

public sealed record CommandSummary(string Name, string Title, string Group, string Description, string Plugin,
    bool NeedsApproval, IReadOnlyList<ParameterSummary> Parameters);

public sealed record ParameterSummary(string Name, string Type, string Default, IReadOnlyList<string> Options);

public sealed record ActionSummary(string Path, string Command, string Description);

/// <summary>The first results, and how many there are in total.</summary>
public sealed record SearchResult<T>(int Total, IReadOnlyList<T> Items);
