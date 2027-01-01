using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;
using Avalonia.Media;
using Avalonia.Threading;
using LoupixDeck.Commands;
using LoupixDeck.Commands.Base;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Actions;
using LoupixDeck.Services.Animation;
using LoupixDeck.Services.AppLauncher;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.Companion;
using LoupixDeck.Services.History;
using LoupixDeck.Services.Macros;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.ActionPanel;
using LoupixDeck.ViewModels.FolderPanel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SkiaSharp;

namespace LoupixDeck.Services.Mcp;

/// <summary>The tools an AI agent gets. Everything that touches a deck runs on the UI thread, through the
/// same services as the main window, so edits are saved, drawn and undone the same way.</summary>
[McpServerToolType]
public sealed partial class DeckTools(IDeviceHostRegistry devices, IMcpApproval approval, McpUnseen unseen)
{
    public const string Instructions =
        "Reads and edits stream decks managed by LoupixDeck. Decks differ: list_devices tells the key grid and whether a " +
        "deck has dials, side strips, LED buttons, a wheel or vibration, so check it first. Everything is numbered from 1; keys " +
        "run left to right, top to bottom, dials top to bottom and left column first. Then read get_layout. Find commands with " +
        "list_commands and ready-made plugin actions (such as single lights or scenes) with list_actions. Change only the " +
        "parameters of an assigned command with get_parameters and set_parameters. Change several keys " +
        "with one set_buttons call, which is one undo step, and several layers with one edit_layers call. copy_look gives other keys the same look. Check the result with render_page. " +
        "Colours are written #RRGGBB, or #AARRGGBB with AA for how opaque they are. Shell, launch and macro commands, " +
        "macros, enabling a plugin and deleting a profile or workspace need the user's approval, so such a call may take up to two minutes.";

    /// <summary>The menu offers these with the profile or workspace filled in, so they are hidden there.</summary>
    private static readonly string[] IdCommands = ["System.ActivateProfile", "System.GotoWorkspace"];

    private const int MaxResults = 200;
    private const int MaxIcons = 50;
    private const string PathSeparator = " / ";

    /// <summary>A plugin gets five seconds for its menu; see <see cref="MenuTreeBuilder"/>.</summary>
    private static readonly TimeSpan MenuTimeout = TimeSpan.FromSeconds(6);

    // ───────── Reading ─────────

    [McpServerTool(Name = "list_devices", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the running decks and what each one has: key grid, dials, side strips, wheel, LED buttons, vibration.")]
    public Task<IReadOnlyList<DeviceSummary>> ListDevices() => OnUi<IReadOnlyList<DeviceSummary>>(() =>
    [
        .. devices.Hosts.Select(h =>
        {
            LoupedeckConfig config = h.Controller.Config;
            return new DeviceSummary(h.Device.ScopeKey, NameOf(h), h.IsPrimary, h.Controller.IsDeviceConnected,
                config.Geometry.Columns, config.Geometry.Rows, config.Geometry.KeySize, DialCount(h), HasStrips(h),
                HasWheel(h), config.SimpleButtons?.Count(static b => b != null) ?? 0, config.Geometry.HasVibration);
        })
    ]);

    [McpServerTool(Name = "get_layout", ReadOnly = true, OpenWorld = false)]
    [Description("Returns the profiles and workspaces of a deck, and the content of one workspace: touch pages, folders, " +
                 "dial pages and LED buttons. What is not listed is empty. A command with a problem does nothing when pressed. " +
                 "A state listed without commands has the same ones as its button. A dial without turning has the default settings for it. " +
                 "Narrow it down with page, key and folder when you need only a part. " +
                 "Icon sizes are percent of the key, label sizes pixels, x and y pixels from the centre of the key.")]
    public Task<DeckLayout> GetLayout(
        [Description("Only this touch page, or page of folder, without dials and LED buttons.")] int? page = null,
        [Description("Only this key.")] int? key = null,
        [Description("Only this folder, by name or id.")] string folder = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(() =>
    {
        Deck deck = FindDeck(device, workspace);
        DeviceHost host = deck.Host;
        LoupedeckConfig config = host.Controller.Config;
        Lookup lookup = LookupOf(deck);
        Workspace shown = deck.Workspace;
        bool part = page != null || key != null || folder != null;
        CustomFolder only = string.IsNullOrWhiteSpace(folder) ? null : FindFolder(deck, folder);
        if (page != null)
            FindPage(deck, page, folder, forEditing: false);
        return new DeckLayout(host.Device.ScopeKey, config.Geometry.Columns, config.Geometry.Rows,
            [
                .. config.Profiles.Select(p => new ProfileSummary(p.Id.ToString(), p.Name, p.Id == config.ActiveProfileId,
                    p.Id == config.StartupProfileId,
                    [
                        .. p.Workspaces.Select(w => new WorkspaceSummary(w.Id.ToString(), w.Name, w.Id == config.ActiveWorkspaceId,
                            w.Id == p.HomeWorkspaceId) { FolderBadges = w.ShowFolderBadges ? null : false })
                    ]))
            ],
            only != null ? [] : DescribePages(shown.TouchButtonPages, deck.IsShown ? shown.CurrentTouchPageIndex : -1, config, lookup, page, key),
            [
                .. shown.EnumerateFolders().Where(f => part ? f == only : true).Select(f => new FolderSummary(f.Id.ToString(), f.Name,
                    Folders.FolderTree.ParentOf(shown, f)?.Name, f.IsMirror, DescribePages([.. f.Pages()], deck.IsShown && f == shown.OpenFolder ? f.CurrentPageIndex : -1, config, lookup, page, key)))
            ],
            part ? null : DescribeDialPages(deck, lookup), part ? null : DescribeWheel(deck, lookup),
            part ? null : [
                .. (deck.Profile.SimpleButtons ?? []).Select((b, i) => (Button: b, Number: i + 1)).Where(static b => b.Button != null)
                    .Select(b => Describe(b.Button, b.Number, lookup))
            ])
        {
            FnLayer = part || host.Device.Info.DeviceType != typeof(LoupedeckDevice.Device.LoupedeckCtDevice) ? null : DescribeFnLayer(deck.Profile)
        };
    });

    private static IReadOnlyList<PageSummary> DescribePages(IReadOnlyList<TouchButtonPage> pages, int shown,
        LoupedeckConfig config, Lookup lookup, int? onlyPage = null, int? onlyKey = null) =>
    [
        .. pages.Select((page, index) => new PageSummary(index + 1, page.PageName, index == shown,
        [
            .. page.TouchButtons.Where(k => (onlyKey == null || k.Index == onlyKey - 1) && k.Index < config.Geometry.GridSlots && !IsEmpty(k)).Select(k => Describe(k, lookup))
        ], Describe(page.MainWallpaper), Describe(page.LeftWallpaper), Describe(page.RightWallpaper), Describe(page.LandscapeWallpaper))).Where(p => onlyPage == null || p.Page == onlyPage)
    ];

    [McpServerTool(Name = "list_commands", ReadOnly = true, OpenWorld = false)]
    [Description("Lists commands a control can run, built-in ones and those of plugins, with their parameters. " +
                 "Profile and Workspace parameters take an id from get_layout.")]
    public Task<SearchResult<CommandSummary>> ListCommands(
        [Description("Words to look for in name, group and description. Omit for all.")] string search = null,
        [Description("The kind of control the command is for.")] ControlKind control = ControlKind.Key,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        IServiceProvider services = host.Provider;
        ICommandParameterOptions options = services.GetRequiredService<ICommandParameterOptions>();
        ICommandRegistry registry = services.GetRequiredService<ICommandRegistry>();
        SearchResult<CommandSummary> found = Limit(registry.GetAll()
            .Where(c => c.Info != null && IsOffered(c) && WorksOn(host, c, TargetOf(control))
                        && Matches(search, c.CommandName, c.Info.DisplayName, c.Info.Group, c.Info.Description))
            .Select(c => new CommandSummary(c.CommandName, c.Info.DisplayName, c.Info.Group, WithHint(c.CommandName, c.Info.Description),
                c.Info.OwnerPluginId, GuardedCommands.Contains(registry, c.CommandName),
                [.. c.Info.Parameters.Select(p => Describe(p, options))])), MaxResults);
        if (found.Total > 0)
            return found;

        // Single lights or scenes are only among the actions, and agents tend to stop at this list.
        int actions = (await LoadActions(host, TargetOf(control))).Count(a => Matches(search, a.Path))
                      + (await LoadApps(host)).Count(a => Matches(search, a.Path));
        return actions == 0 ? found : found with { Hint = $"No command found, but list_actions has {actions} for this search." };
    });

    [McpServerTool(Name = "list_actions", ReadOnly = true, OpenWorld = false)]
    [Description("Lists ready-made actions from the command menu, including what plugins offer right now, for example each " +
                 "Home Assistant light or OBS scene, and the programs installed on the computer, under Applications. Pass a path as action. " +
                 "On a dial, an action without a command fills turn left, turn right and press at once. A program on a key brings its icon.")]
    public Task<SearchResult<ActionSummary>> ListActions(
        [Description("Words to look for in the path. Omit for all.")] string search = null,
        [Description("The kind of control the action is for.")] ControlKind control = ControlKind.Key,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        IReadOnlyList<(string Path, MenuEntry Entry)> actions = await LoadActions(host, TargetOf(control));
        IReadOnlyList<(string Path, InstalledApp App)> apps = await LoadApps(host);
        return Limit(actions.Where(a => Matches(search, a.Path))
            .Select(a => new ActionSummary(a.Path, a.Entry.IsCommandGroup ? null : a.Entry.Command, a.Entry.Description))
            .Concat(apps.Where(a => Matches(search, a.Path))
                .Select(a => new ActionSummary(a.Path, LaunchAppCommand.CommandName, $"Starts {a.App.Target}"))), MaxResults);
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
    [Description("Returns a picture of a touch page as the deck draws it, with its side strips on a deck " +
                 "that has them. On a page that is not shown, plugins are asked for their live content first; animations may be missing. " +
                 "A strip never shows what a plugin draws on it: a strip in the mode Plugin is drawn with its dials, which the answer says. " +
                 "Names the dials whose plugin gave no value to draw.")]
    public Task<IEnumerable<ContentBlock>> RenderPage(
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Folder name or id, to draw a page of that folder. Page then defaults to 1.")] string folder = null,
        [Description("States to draw instead of the ones shown, as key number and name of the state. The deck does not change; live values of plugins stay the current ones.")] Dictionary<string, string> states = null,
        [Description("Dial page to draw on the left strip. Omit for the one shown.")] int? leftDialPage = null,
        [Description("Dial page to draw on the right strip. Omit for the one shown.")] int? rightDialPage = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi<IEnumerable<ContentBlock>>(async () =>
    {
        Deck deck = FindDeck(device, workspace);
        DeviceHost host = deck.Host;
        LoupedeckConfig config = host.Controller.Config;
        TouchButtonPage target = FindPage(deck, page, folder, forEditing: false);
        if ((leftDialPage ?? rightDialPage) != null && !HasStrips(host))
            throw new McpException("This deck has no side strips.");
        LoupedeckDevice.Device.LoupedeckDevice hardware = host.Provider.GetRequiredService<IDeviceService>().Device
            ?? throw new McpException("The deck is not connected, so its page cannot be drawn.");

        TouchButtonPage background = deck.WallpaperPageOf(string.IsNullOrWhiteSpace(folder) ? target : deck.CurrentPage);
        // Only the page shown is kept up to date.
        if (states is { Count: > 0 } || !deck.IsShown || !ReferenceEquals(target, deck.ShownLayout))
            target = await PreviewOf(deck, target, states ?? []);

        List<(RotarySide Side, RotaryButtonPage Dials)> strips = StripsOf(deck, leftDialPage, rightDialPage);
        (Dictionary<RotaryButton, AdjustmentValue> values, List<int> silent) = await ReadDialValues(host, strips);

        using SKBitmap bitmap = BitmapHelper.RenderTouchPage(target, config, hardware, background);
        using SKBitmap whole = WithStrips(bitmap, config, background, strips, values);
        using SKData png = whole.Encode(SKEncodedImageFormat.Png, 100);
        List<ContentBlock> answer = [ImageContentBlock.FromBytes(png.ToArray(), "image/png")];
        if (silent.Count > 0)
            answer.Add(new TextContentBlock { Text = $"No value came from the plugin of dial {string.Join(", ", silent)}, so none is drawn." });
        foreach ((RotarySide side, RotaryButtonPage dials) in strips.Where(static s => s.Dials.StripMode == StripMode.PluginOverride))
            answer.Add(new TextContentBlock { Text = $"The {(side == RotarySide.Left ? "left" : "right")} strip shows a plugin on the deck. The picture shows its dials instead." });
        return answer;
    });

    /// <summary>A copy of <paramref name="page"/> with current live content, so that neither the deck nor the file changes.</summary>
    /// <param name="states">The state to show by key number.</param>
    private static async Task<TouchButtonPage> PreviewOf(Deck deck, TouchButtonPage page, Dictionary<string, string> states)
    {
        Dictionary<TouchButton, ButtonState> chosen = [];
        foreach ((string number, string name) in states)
        {
            TouchButton key = FindKey(deck, page, int.TryParse(number, out int parsed) ? parsed : throw new McpException($"'{number}' is not a key number."));
            chosen[key] = FindState(key, name);
        }

        TouchButtonPage preview = new(0);
        foreach (TouchButton key in page.TouchButtons)
        {
            TouchButton copy = new(key.Index) { RuntimeKey = key.RuntimeKey };
            ButtonSnapshot.Apply(ButtonSnapshot.Capture(key), copy);
            copy.FolderNavTile = key.FolderNavTile;
            copy.DisplayValue = key.DisplayValue;
            // The snapshot starts on the default state.
            if ((chosen.GetValueOrDefault(key) ?? key.ActiveState) is { } state)
                copy.SetActiveState(state.Id);
            preview.TouchButtons.Add(copy);
        }

        await deck.Host.Provider.GetRequiredService<IDynamicTextManager>().RenderOnce([.. preview.TouchButtons.Where(static k => !k.IsFolderNavTile)]);

        // What was not drawn anew keeps its picture. Only now, as the original may drop it at any time.
        foreach ((TouchButton key, TouchButton copy) in page.TouchButtons.Zip(preview.TouchButtons))
        {
            Dictionary<Guid, LayerBase> originals = key.States.SelectMany(static s => s.Layers).DistinctBy(static l => l.Id).ToDictionary(static l => l.Id);
            foreach (LayerBase layer in copy.Layers ?? [])
            {
                if (layer is PluginLayer { RenderedBitmap: null } live && originals.GetValueOrDefault(layer.Id) is PluginLayer drawn)
                    live.SetAnimationBitmap(drawn.RenderedBitmap);
                else if (layer is ImageLayer { CachedImage: null } picture && originals.GetValueOrDefault(layer.Id) is ImageLayer { CachedImage: { } loaded })
                    picture.SetResolvedImage(loaded);
            }
        }

        return preview;
    }

    // ───────── Editing ─────────

    [McpServerTool(Name = "set_button", Destructive = true, OpenWorld = false)]
    [Description("Changes one touch key and saves it. Give command, action or openFolder to replace what " +
                 "the key does, which also replaces its look; without them only the given parts of the look change. On a key with " +
                 "several states this edits the state shown, or the one named. Fonts, bold text and outlines are set with edit_layer.")]
    public async Task<KeySummary> SetButton(
        [Description("Key number, from 1.")] int key,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Folder name or id, to edit a key inside that folder. Page then defaults to 1.")] string folder = null,
        [Description("Command name from list_commands.")] string command = null,
        [Description("Values for the parameters of command, by name.")] Dictionary<string, string> parameters = null,
        [Description("Path from list_actions, instead of command.")] string action = null,
        [Description("Name or id of a folder the key opens, instead of command.")] string openFolder = null,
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
        [Description("Vibration of a press, by name from get_settings. Empty turns it off.")] string vibration = null,
        [Description("Run the command after the ones already there, instead of replacing them. The look stays.")] bool append = false,
        [Description("Name of the state to edit, when there are several. Omit for the state shown; * changes the look of all.")] string state = null,
        [Description(FnHint)] bool fn = false,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) =>
        (await SetButtons(
        [
            new KeyEdit
            {
                Key = key, Command = command, Parameters = parameters, Action = action, OpenFolder = openFolder, Label = label,
                Icon = icon, TextColor = textColor, IconColor = iconColor, BackgroundColor = backgroundColor, IconSize = iconSize,
                IconX = iconX, IconY = iconY, TextSize = textSize, TextX = textX, TextY = textY, Vibration = vibration,
                State = state, Append = append, Fn = fn
            }
        ], page, folder, workspace, device, layers: true))[0];

    [McpServerTool(Name = "set_buttons", Destructive = true, OpenWorld = false)]
    [Description("Changes several touch keys of one page like set_button, saved together as one undo step. All edits are checked " +
                 "before the first one is made. Returns the edited state of each key, with its commands only when they were changed " +
                 "and its layers only when asked for.")]
    public Task<IReadOnlyList<KeySummary>> SetButtons(
        [Description("The keys to change, each at most once.")] IReadOnlyList<KeyEdit> edits,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Folder name or id, to edit keys inside that folder. Page then defaults to 1.")] string folder = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null,
        [Description("Also return the layers of keys that have more than a label and an icon.")] bool layers = false) => OnUi<IReadOnlyList<KeySummary>>(async () =>
    {
        if (edits is not { Count: > 0 })
            throw new McpException("Give at least one key to change.");
        if (edits.Any(static e => e == null) || edits.Select(static e => e.Key).Distinct().Count() != edits.Count)
            throw new McpException("Each key can be changed only once per call.");

        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        LoupedeckConfig config = host.Controller.Config;
        int keySize = config.Geometry.KeySize;
        // Fixed before anything is awaited: the user may turn the page while a plugin or a question is pending.
        TouchButtonPage targetPage = FindPage(deck, page, folder);
        string place = PlaceOf(deck, targetPage);

        List<(KeyEdit Edit, TouchButton Key, ButtonState State, TouchKeyLook Look, Assignment Assignment)> planned = [];
        foreach (KeyEdit edit in edits)
        {
            TouchButton target = FindKey(deck, targetPage, edit.Key);
            TouchKeyLook look = edit.ToLook();
            if (look.FindError(keySize) is { } error)
                throw new McpException($"Key {edit.Key}: {error}");
            if (edit.State == AllStates && edit.Assigns)
                throw new McpException($"Key {edit.Key}: a command goes on one state. Name it.");
            if (edit.Append && !edit.Assigns)
                throw new McpException($"Key {edit.Key}: append needs a command.");
            if (edit.Fn)
            {
                EnsureFnLayer(host);
                if (edit.OpenFolder != null || !edit.Assigns)
                    throw new McpException($"Key {edit.Key}: {FnNeedsCommand}");
            }
            byte? vibration = VibrationOf(host, edit.Vibration);
            if (!edit.Assigns && vibration == null && look == new TouchKeyLook())
                throw new McpException($"Key {edit.Key}: nothing to change was given.");
            // Fixed as well: a press may switch the state in the meantime.
            foreach (ButtonState state in StatesOf(target, edit.State))
            {
                // A new command brings its own look, so only a restyled key can be checked beforehand.
                if ((!edit.Assigns || edit.Fn) && look.FindMissingPart(state) is { } missing)
                    throw new McpException($"Key {edit.Key} has no {missing} of its own to style{(target.States.Count > 1 ? $" in the state '{state.Name}'" : "")}. " +
                                           "If a plugin draws the key, change the parameters of its command instead.");

                Assignment assignment = edit.OpenFolder != null ? LinkTo(deck, targetPage, edit)
                    : RemovesFn(edit.Fn, edit.Command) ? null
                    : await Resolve(host, edit.Command, edit.Parameters, edit.Action, edit.Label, ButtonTargets.TouchButton);
                if (edit.Fn && assignment != null)
                    FnBindingOf(host, assignment);
                planned.Add((edit, target, state, look, assignment));
            }
        }

        foreach ((KeyEdit edit, _, _, _, Assignment assignment) in planned.Where(static p => p.Assignment != null))
            await Approve(host, Loc.Tr("Mcp_PlaceKey", place, edit.Key), assignment);

        // Plugins and questions may have taken a while.
        EnsureNoDialog();
        EnsureRunning(host);
        if (!deck.Exists || !deck.Workspace.EnumerateTouchLayouts().Contains(targetPage))
            throw new McpException("The page is gone. Nothing was changed.");
        if (planned.Any(static p => !p.Key.States.Contains(p.State)))
            throw new McpException("A key was changed meanwhile. Nothing was changed.");

        // A folder that is open refuses links to itself.
        Folders.ICustomFolderService folders = host.Provider.GetRequiredService<Folders.ICustomFolderService>();
        if (deck.IsShown && planned.Any(p => p.Assignment?.Folder is { } link && !folders.CanLink(link.Id)))
            await host.Controller.PageManager.CloseFolders();

        List<(TouchButton Key, ButtonState State, bool Assigned)> changed = [];
        foreach ((KeyEdit edit, TouchButton target, ButtonState planState, TouchKeyLook look, Assignment assignment) in planned)
        {
            ButtonState state = planState;
            if (edit.Fn)
                state.FnCommand = WithFn(state.FnCommand, assignment == null ? null : FnBindingOf(host, assignment), edit.Append);
            else if (assignment != null && !await AssignTo(host, assignment, target, state, edit.Append))
            {
                await Save(deck);
                throw new McpException($"The command cannot be put on key {edit.Key}, or a value is not usable. Edits before it in the " +
                                       "list were made; undo takes them back.");
            }

            // A command that manages the states may have replaced them.
            if (!target.States.Contains(state))
                state = target.ActiveState;
            changed.Add((target, state, assignment != null && !edit.Fn));
            look.ApplyTo(state, keySize);
            if (edit.Vibration != null)
            {
                state.VibrationEnabled = edit.Vibration.Length > 0;
                state.VibrationPattern = edit.Vibration.Length > 0 ? VibrationOf(host, edit.Vibration).Value : state.VibrationPattern;
            }
        }

        await Save(deck);
        Lookup lookup = LookupOf(deck);
        return [.. changed.DistinctBy(static c => c.Key).Select(c => Describe(c.Key, lookup, c.State, brief: true) with
        {
            Commands = c.Assigned ? Describe(c.State.Command, lookup) : null,
            Layers = layers ? DescribeOtherLayers(c.State) : null
        })];
    });

    [McpServerTool(Name = "clear_button", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Empties one touch key and saves it.")]
    public Task<string> ClearButton(
        [Description("Key number, from 1.")] int key,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Folder name or id, to clear a key inside that folder. Page then defaults to 1.")] string folder = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        ButtonContentReset.ClearTouchContent(FindKey(deck, FindPage(deck, page, folder), key));
        await Save(deck);
        return "Cleared.";
    });

    [McpServerTool(Name = "move_button", Destructive = true, OpenWorld = false)]
    [Description("Moves a touch key with its look, states and command to another key, also on another page. If the other key is in " +
                 "use, the two swap places. With copy, the other key is overwritten and the first one stays. " +
                 "Into another workspace each of the two workspaces gets its own undo step.")]
    public Task<string> MoveButton(
        [Description("Key number, from 1.")] int key,
        [Description("Number of the other key.")] int toKey,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Page of the other key. Omit for the same page.")] int? toPage = null,
        [Description("Folder of the first key, by name or id.")] string folder = null,
        [Description("Folder of the other key, by name or id. Omit for the same folder; empty for a touch page.")] string toFolder = null,
        [Description("Keep the first key and overwrite the other one.")] bool copy = false,
        [Description(WorkspaceHint)] string workspace = null,
        [Description(ToWorkspaceHint)] string toWorkspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        Deck other = OpenTarget(deck, device, toWorkspace);
        TouchButtonPage fromPage = FindPage(deck, page, folder);
        TouchButtonPage otherPage = other != deck ? FindPage(other, toPage, toFolder)
            : toPage == null && toFolder == null ? fromPage : FindPage(deck, toPage, toFolder ?? folder);
        TouchButton source = FindKey(deck, fromPage, key);
        TouchButton target = FindKey(other, otherPage, toKey);
        if (ReferenceEquals(source, target))
            throw new McpException("Both keys are the same.");
        if (ButtonSnapshot.IsEmpty(source))
            throw new McpException($"Key {key} is empty.");
        // A folder belongs to its workspace, and so does a key that opens it.
        if (other != deck && (copy ? [source] : new[] { source, target }).SelectMany(static k => k.States).Any(static s => Folders.FolderCommand.OpensFolder(s.Command)))
            throw new McpException("A key that opens a folder cannot go to another workspace. Nothing was changed.");

        string moved = ButtonSnapshot.Capture(source);
        string replaced = copy || ButtonSnapshot.IsEmpty(target) ? null : ButtonSnapshot.Capture(target);
        ButtonSnapshot.Apply(moved, target);
        if (replaced != null)
            ButtonSnapshot.Apply(replaced, source);
        else if (!copy)
            ButtonContentReset.ClearTouchContent(source);
        await Save(other);
        if (other != deck && !copy)
            await Save(deck);
        return copy ? "Copied." : replaced != null ? "Swapped." : "Moved.";
    });

    [McpServerTool(Name = "undo", Destructive = true, OpenWorld = false)]
    [Description("Undoes the latest edit of a deck's keys, dials, pages, folders, wallpapers or LED buttons, like Undo in the main " +
                 "window. That can be an edit the user made, or one in a workspace that is not shown. Settings, rules, macros, companions and whole profiles or workspaces are not covered.")]
    public Task<string> Undo(
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        IWorkspaceHistoryService history = host.Provider.GetRequiredService<IWorkspaceHistoryService>();
        EnsureNoDialog();
        if (!history.CanUndo)
            return "There is nothing to undo.";

        await history.Undo(show: false);
        return "Undone.";
    });

    [McpServerTool(Name = "redo", Destructive = true, OpenWorld = false)]
    [Description("Makes the edit again that undo took back last.")]
    public Task<string> Redo(
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        IWorkspaceHistoryService history = FindDevice(device).Provider.GetRequiredService<IWorkspaceHistoryService>();
        EnsureNoDialog();
        if (!history.CanRedo)
            return "There is nothing to redo.";

        await history.Redo(show: false);
        return "Done again.";
    });

    // ───────── Commands ─────────

    /// <summary>What goes on a control: the row the action panel would assign, and the value of a command
    /// that asks for it (a shell command line or a web address).</summary>
    /// <param name="Folder">The folder a key opens; Item is then only its command.</param>
    /// <param name="App">The program a control starts; Item is then only its command and name.</param>
    private sealed record Assignment(ActionPanelItemViewModel Item, string Value, CustomFolder Folder = null, InstalledApp App = null)
    {
        /// <summary>What the action panel would drag onto a control.</summary>
        public PanelItemViewModel Row => App != null ? new AppPanelItemViewModel(App) : Item;
    }

    private static ButtonTargets TargetOf(ControlKind control) => control switch
    {
        ControlKind.Dial => ButtonTargets.RotaryEncoder,
        ControlKind.Led => ButtonTargets.SimpleButton,
        _ => ButtonTargets.TouchButton
    };

    /// <summary>Finds what a command or an action stands for; null when neither is given.</summary>
    private static async Task<Assignment> Resolve(DeviceHost host, string command, Dictionary<string, string> parameters,
        string action, string label, ButtonTargets target)
    {
        if (command != null && action != null)
            throw new McpException("Give either command or action, not both.");
        if (command == null && parameters is { Count: > 0 })
            throw new McpException("parameters need a command.");
        if (action != null)
            return await FindApp(host, action) is { } app
                ? new Assignment(new ActionPanelItemViewModel(new MenuEntry(app.Name, LaunchAppCommand.CommandName)), null, App: app)
                : new Assignment(await FindAction(host, action, target), null);
        if (command == null)
            return null;

        (ActionPanelItemViewModel item, string value) = BuildCommand(host, command, parameters, label, target);
        return new Assignment(item, value);
    }

    private static Task<bool> Assign(IPanelAssignmentService service, Assignment assignment, LoupedeckButton target) =>
        assignment.Folder != null
            ? service.AssignAsync(new FolderNodeViewModel(assignment.Folder, null), target)
        : assignment.Value != null
            ? service.AssignAsync(assignment.Item, target, assignment.Value)
            : service.AssignAsync(assignment.Row, target);

    private const string AllStates = "*";

    /// <summary>The states an edit of the look is for: one, or all with <see cref="AllStates"/>.</summary>
    private static IReadOnlyList<ButtonState> StatesOf(StatefulButton button, string name) =>
        name == AllStates ? [.. button.States] : [StateOf(button, name)];

    private static ButtonState StateOf(StatefulButton button, string name) => name == null ? button.ActiveState : FindState(button, name);

    /// <summary>Puts a command on one state of a button. The state shown stays.</summary>
    private static async Task<bool> AssignTo(DeviceHost host, Assignment assignment, StatefulButton button, ButtonState state, bool append)
    {
        ButtonState shown = button.ActiveState;
        bool ignored = button.IgnoreRefresh;
        // The assignment works on the active state; nobody should see it change for a moment.
        button.IgnoreRefresh = true;
        try
        {
            button.SetActiveState(state.Id);
            IPanelAssignmentService service = host.Provider.GetRequiredService<IPanelAssignmentService>();
            if (!append)
                return await Assign(service, assignment, button);

            bool added = assignment.Folder != null
                ? await service.AppendAsync(new FolderNodeViewModel(assignment.Folder, null), button)
                : await service.AppendAsync(assignment.Row, button, assignment.Value);
            if (added)
                host.Provider.GetRequiredService<ICommandStateMaterializer>().Reconcile(button);
            return added;
        }
        finally
        {
            if (button.States.Contains(shown) && !button.HasCommandOwnedStates)
                button.SetActiveState(shown.Id);
            button.IgnoreRefresh = ignored;
            button.Refresh();
        }
    }

    /// <summary>The single command of an assignment, for a slot no button stands for (one gesture of a dial).</summary>
    private static CommandBinding BindingOf(DeviceHost host, Assignment assignment)
    {
        CommandBinding binding;
        if (assignment.App != null)
            binding = AppAssignment.BuildLaunchCommand(assignment.App);
        else if (assignment.Value == null)
            binding = CommandBinding.Of(host.Provider.GetRequiredService<ICommandBuilder>().CreateCallFromMenuEntry(assignment.Item.Entry));
        else if (PanelParameterPrompts.TryBuild(assignment.Item.Entry.Command, assignment.Value, out string built, out _))
            binding = built;
        else
            binding = null;

        return CommandBinding.IsNullOrEmpty(binding)
            ? throw new McpException("The command cannot be used, or a value is not usable. Nothing was changed.")
            : binding;
    }

    private const string FnHint = "Loupedeck CT: put the command on the fn layer, which runs while fn is on. The look stays. " +
                                  "An empty command removes it.";

    private const string FnNeedsCommand = "fn needs a command or an action. An empty command removes the one there.";

    /// <summary>Stops an edit of the fn layer on a deck that has no fn keys.</summary>
    private static void EnsureFnLayer(DeviceHost host)
    {
        if (host.Device.Info.DeviceType != typeof(LoupedeckDevice.Device.LoupedeckCtDevice))
            throw new McpException("This deck has no fn layer. Only the Loupedeck CT has fn keys.");
    }

    /// <summary>True for the edit that takes the fn command away.</summary>
    private static bool RemovesFn(bool fn, string command) => fn && command is { Length: 0 };

    /// <summary>The command of an assignment for the fn layer, which holds commands only and no look.</summary>
    private static CommandBinding FnBindingOf(DeviceHost host, Assignment assignment) =>
        assignment.Folder != null || assignment.Item.Entry.IsCommandGroup
            ? throw new McpException("The fn layer takes one command, not an action that fills several gestures.")
            : BindingOf(host, assignment);

    /// <summary>The fn commands after an edit; null without any, as the files leave them out then.</summary>
    private static CommandBinding WithFn(CommandBinding existing, CommandBinding binding, bool append) =>
        binding == null ? null
        : append ? new CommandBinding((existing ?? CommandBinding.Empty).Concat(binding))
        : binding;

    /// <summary>The commands of the fn layer, or null without any.</summary>
    private static IReadOnlyList<AssignedCommand> DescribeFn(CommandBinding commands, Lookup lookup) =>
        CommandBinding.IsNullOrEmpty(commands) ? null : Describe(commands, lookup);

    /// <summary>What the app shows next to a parameter rather than in the description of its command.</summary>
    private static readonly Dictionary<string, string> ParameterHints = new()
    {
        ["DynamicText.Clock"] = "Format is a .NET date and time format, such as HH:mm or dd.MM.yyyy."
    };

    private static string WithHint(string command, string description) => !ParameterHints.TryGetValue(command, out string hint) ? description
        : string.IsNullOrEmpty(description) ? hint : $"{description}. {hint}";

    /// <summary>Hidden commands are for tests, or the menu offers them filled in; those are among the actions.</summary>
    private static bool IsOffered(RegisteredCommand command) =>
        IdCommands.Contains(command.CommandName) || (!command.HiddenFromMenu && !command.Info.Hidden);

    /// <summary>The panel row for a command, and the value of one that asks for it.</summary>
    private static (ActionPanelItemViewModel Item, string Value) BuildCommand(DeviceHost host, string name,
        Dictionary<string, string> given, string label, ButtonTargets target)
    {
        ICommandRegistry registry = host.Provider.GetRequiredService<ICommandRegistry>();
        // Never pass an unknown name on: the command service would run it through the shell.
        if (registry.Get(name) is not { Info: { } info } registered)
            throw new McpException($"There is no command '{name}'. Use list_commands.");
        if (!IsOffered(registered))
            throw new McpException($"'{name}' cannot be assigned by name. See if list_actions has it.");
        if (!WorksOn(host, registered, target))
            throw new McpException($"'{name}' does not work on this control of this deck.");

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

        if (IdCommands.Contains(name) && !values.Values.All(static v => Guid.TryParse(v, out _)))
            throw new McpException($"'{name}' needs the id from get_layout, not a name.");

        string title = string.IsNullOrEmpty(label) ? info.DisplayName : label;
        return (new ActionPanelItemViewModel(new MenuEntry(title, name, null, values) { Icon = info.Icon }), null);
    }

    /// <summary>The same conditions as the command menu, see <see cref="CommandGroupMenuContributor"/>.</summary>
    private static bool WorksOn(DeviceHost host, RegisteredCommand command, ButtonTargets target)
    {
        LoupedeckDevice.Device.LoupedeckDevice hardware = host.Provider.GetRequiredService<IDeviceService>().Device;
        return command.SupportedTargets.HasFlag(target)
               && (!command.RequiresSideStrips || hardware?.HasSideStrips == true)
               && (!command.RequiresDialLabels || hardware is LoupedeckDevice.Device.LoupedeckLiveSDevice)
               && (!command.RequiresWheel || hardware?.HasWheel == true)
               && !CompanionCommandPolicy.IsBlocked(host.Provider.GetRequiredService<ICompanionCoordinator>(),
                   host.Device.ScopeKey, command.CommandName);
    }

    private static async Task<ActionPanelItemViewModel> FindAction(DeviceHost host, string path, ButtonTargets target)
    {
        MenuEntry entry = (await LoadActions(host, target)).FirstOrDefault(a => a.Path == path).Entry
            ?? throw new McpException($"There is no action '{path}'. Use list_actions.");
        ActionPanelItemViewModel item = new(entry);
        if (host.Provider.GetRequiredService<IPanelAssignmentService>().NeedsParameter(item, out _))
            throw new McpException($"This action needs a value. Use the command '{entry.Command}' with a parameter instead.");
        return item;
    }

    private const string AppsGroup = "Applications";

    /// <summary>The programs of the application picker, each with its path among the actions.</summary>
    private static async Task<IReadOnlyList<(string Path, InstalledApp App)>> LoadApps(DeviceHost host)
    {
        IReadOnlyList<InstalledApp> found = await host.Provider.GetRequiredService<IAppDiscoveryService>().GetAppsAsync(McpCalls.Cancellation);
        return NumberRepeats(host.Provider.GetRequiredService<ICustomAppStore>().Apps.Concat(found)
            .Where(static a => !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(a.Target))
            .DistinctBy(static a => a.Identity).OrderBy(static a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static a => (AppsGroup + PathSeparator + a.Name, a)));
    }

    /// <summary>The program an action path stands for, or null when it is not one.</summary>
    private static async Task<InstalledApp> FindApp(DeviceHost host, string path) =>
        path.StartsWith(AppsGroup + PathSeparator, StringComparison.Ordinal)
            ? (await LoadApps(host)).FirstOrDefault(a => a.Path == path).App
            : null;

    /// <summary>Two devices of a plugin can have the same name. Their paths get a number, or only the
    /// first one could ever be chosen.</summary>
    public static IReadOnlyList<(string Path, T Entry)> NumberRepeats<T>(IEnumerable<(string Path, T Entry)> actions)
    {
        HashSet<string> used = [];
        return
        [
            .. actions.Select(a =>
            {
                string path = a.Path;
                for (int i = 2; !used.Add(path); i++)
                    path = $"{a.Path} ({i})";
                return (path, a.Entry);
            })
        ];
    }

    /// <summary>The commands of the menu, each with its path.</summary>
    private static async Task<IReadOnlyList<(string Path, MenuEntry Entry)>> LoadActions(DeviceHost host, ButtonTargets target)
    {
        ObservableCollection<MenuEntry> groups = [];
        await host.Provider.GetRequiredService<IMenuTreeBuilder>().BuildInto(groups, target);

        // The groups of plugins fill in later, on this thread.
        long started = Environment.TickCount64;
        while (groups.Any(static g => g.IsLoading) && Environment.TickCount64 - started < MenuTimeout.TotalMilliseconds)
            await Task.Delay(50);

        ICommandRegistry registry = host.Provider.GetRequiredService<ICommandRegistry>();
        List<(string, MenuEntry)> actions = [];
        foreach (MenuEntry group in groups)
            Collect(group, group.Name);
        return NumberRepeats(actions);

        void Collect(MenuEntry entry, string path)
        {
            if (entry.IsCommandGroup
                    ? target == ButtonTargets.RotaryEncoder
                    : !string.IsNullOrEmpty(entry.Command) && registry.Contains(entry.Command))
                actions.Add((path, entry));
            foreach (MenuEntry child in entry.Children.ToList())
                Collect(child, path + PathSeparator + child.Name);
        }
    }

    /// <summary>Asks the user when an assignment holds a guarded command; throws when it is not allowed.</summary>
    /// <param name="place">Where the command goes, as the user knows it.</param>
    private async Task Approve(DeviceHost host, string place, Assignment assignment)
    {
        ICommandRegistry registry = host.Provider.GetRequiredService<ICommandRegistry>();
        IEnumerable<CommandBinding> bindings = assignment.Item.Entry.IsCommandGroup
            ? assignment.Item.Entry.RotaryGroup.Values
            : [BindingOf(host, assignment)];
        List<CommandCall> guarded =
            [.. bindings.Where(static b => b != null).SelectMany(static b => b).Where(c => GuardedCommands.Contains(registry, c.Name))];
        if (guarded.Count == 0)
            return;

        // The stored target is escaped and hard to read.
        IEnumerable<string> shown = assignment.App != null
            ? [$"{assignment.Item.Entry.Command}: {assignment.App.Name}", assignment.App.Target]
            : assignment.Value != null
            ? [$"{assignment.Item.Entry.Command}: {assignment.Value}"]
            : guarded.Select(static c => c.ToLegacyString());
        bool asked = await Ask(Loc.Tr("Mcp_ApprovalTitle"), "Mcp_ApprovalMessage", shown, NameOf(host), place);
        unseen.SetCommands(guarded.Select(static c => c.ToLegacyString()), seen: asked);
    }

    /// <summary>The pause that answers a question. Two kinds come in large numbers: assignments while an agent sets up a
    /// deck, and presses while it tries the deck out. What deletes or exports something is always asked, and so is a
    /// press that runs what the user was never shown.</summary>
    private static McpPause PauseOf(string messageKey) => messageKey switch
    {
        "Mcp_ApprovalMessage" or "Mcp_MacroCreateMessage" or "Mcp_MacroReplaceMessage" => McpPause.Assignments,
        "Mcp_PressMessage" => McpPause.Presses,
        _ => McpPause.None
    };

    /// <summary>Asks the user; throws unless they allow it. <paramref name="shown"/> is the last argument of the message, line by line.
    /// Everything has to be visible as it is: a name or value must neither look like text of the question nor push the rest off the screen.</summary>
    /// <returns>False when a pause allowed it, so the user has not seen <paramref name="shown"/>.</returns>
    private async Task<bool> Ask(string title, string messageKey, IEnumerable<string> shown, params string[] arguments)
    {
        string[] lines = [.. shown.Select(GuardedCommands.OnOneLine)];
        if (!lines.Concat(arguments).All(GuardedCommands.IsPlain))
            throw new McpException("This cannot be shown to the user for approval: a name or value in it has line breaks or other control " +
                                   "characters. It may be the name of the page, profile, workspace or folder. Nothing was changed.");
        string message = Loc.Tr(messageKey, [.. arguments, string.Join('\n', lines)]);
        if (!GuardedCommands.Fits(message))
            throw new McpException("This is too long to be shown to the user for approval. The whole question may have " +
                                   $"{GuardedCommands.MaxLines} lines of about {GuardedCommands.LineLength} characters. Nothing was changed.");
        McpAnswer answer = await approval.AskAsync(title, message, PauseOf(messageKey), McpCalls.Cancellation);
        if (answer == McpAnswer.Denied)
            throw new McpException("The user did not allow this. Nothing was changed.");
        return answer == McpAnswer.Allowed;
    }

    // ───────── Decks, pages and keys ─────────

    private DeviceHost FindDevice(string id) =>
        (string.IsNullOrWhiteSpace(id) ? devices.Primary : devices.Find(id))
        ?? throw new McpException(string.IsNullOrWhiteSpace(id) ? "No deck is running." : $"There is no running deck '{id}'. Use list_devices.");

    /// <summary>A touch page by number, or a page of <paramref name="folder"/>.</summary>
    private static TouchButtonPage FindPage(Deck deck, int? number, string folder = null, bool forEditing = true)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            ObservableCollection<TouchButtonPage> pages = deck.Workspace.TouchButtonPages;
            int index = number - 1 ?? pages.IndexOf(deck.CurrentPage);
            return pages.ElementAtOrDefault(index)
                   ?? throw new McpException(pages.Count == 0
                       ? "This workspace has no pages yet. They are made with the first edit."
                       : $"There is no page {index + 1}. The workspace has {pages.Count}.");
        }

        CustomFolder found = FindFolder(deck, folder);
        if (forEditing)
        {
            EnsureEditable(found);
            // Creates the layout of a folder that was never opened, and fits it to this deck.
            deck.Host.Controller.PageManager.FindFreeFolderKey(found);
        }

        return found.PageAt((number ?? 1) - 1)
               ?? throw new McpException(found.Layout == null
                   ? $"The folder '{found.Name}' is empty."
                   : $"There is no page {number} in the folder '{found.Name}'. It has {found.PageCount}.");
    }

    private static TouchButton FindKey(Deck deck, TouchButtonPage page, int number)
    {
        LoupedeckConfig config = deck.Host.Controller.Config;
        int slots = config.Geometry.GridSlots;
        TouchButton key = (number >= 1 && number <= slots ? page.TouchButtons.FirstOrDefault(k => k.Index == number - 1) : null)
                          ?? throw new McpException($"There is no key {number}. The deck has {slots}.");

        // A folder draws its own tiles on these keys, so content there would never show.
        if (FolderOf(deck, page) is { } folder)
        {
            FolderNavigation.FolderGrid grid = deck.Host.Provider.GetRequiredService<FolderNavigation.IFolderNavigationService>().Grid;
            if (key.Index == grid.BackSlotIndex
                || (key.Index == grid.NextSlotIndex && !ReferenceEquals(folder.PageAt(folder.PageCount - 1), page)))
                throw new McpException($"Key {number} of this folder page leads back or to the next page and cannot be changed.");
        }

        return key;
    }

    private static CustomFolder FolderOf(Deck deck, TouchButtonPage page) =>
        deck.Workspace.EnumerateFolders().FirstOrDefault(f => f.Pages().Contains(page));

    private static string PlaceOf(Deck deck, TouchButtonPage page) => deck.Prefix +
        (FolderOf(deck, page) is { } folder ? $"{folder.Name} {folder.Pages().ToList().IndexOf(page) + 1}" : page.PageName);

    private void EnsureRunning(DeviceHost host)
    {
        if (!devices.Hosts.Contains(host))
            throw new McpException("The deck is gone. Nothing was changed.");
    }

    /// <summary>One item by name or id. Names are not unique, so an ambiguous one is refused.</summary>
    private static T FindNamed<T>(IEnumerable<T> items, string nameOrId, Func<T, string> name, Func<T, Guid> id, string kind)
    {
        List<T> all = [.. items];
        if (Guid.TryParse(nameOrId, out Guid wanted) && all.Where(i => id(i) == wanted).ToList() is [var byId])
            return byId;

        List<T> found = [.. all.Where(i => string.Equals(name(i), nameOrId?.Trim(), StringComparison.OrdinalIgnoreCase))];
        return found.Count switch
        {
            1 => found[0],
            0 => throw new McpException($"There is no {kind} '{nameOrId}'. There are: {string.Join(", ", all.Select(name))}."),
            _ => throw new McpException($"There are {found.Count} of '{nameOrId}'. Rename one {kind} first, or use an id if there is one.")
        };
    }

    private static T Parse<T>(string text, string parameter) where T : struct, Enum =>
        Enum.TryParse(text, true, out T value) && Enum.IsDefined(value)
            ? value
            : throw new McpException($"'{text}' is not a value of {parameter}. Use one of: {string.Join(", ", Enum.GetNames<T>())}.");

    private static void EnsureRange(double? value, double min, double max, string parameter)
    {
        if (value is { } given && !(given >= min && given <= max))
            throw new McpException(FormattableString.Invariant($"{parameter} has to be between {min} and {max}."));
    }

    /// <summary>An open editor holds the same key and would mix its changes with the agent's. Also stops a call whose access was taken
    /// back while it waited.</summary>
    private static void EnsureNoDialog()
    {
        McpCalls.Cancellation.ThrowIfCancellationRequested();
        if (WindowHelper.GetMainWindow()?.OwnedWindows.FirstOrDefault(static w => w is { IsVisible: true, IsDialog: true }) is { } dialog)
            throw new McpException($"The window '{dialog.Title}' is open in LoupixDeck and blocks edits. Ask the user to close it, then try again.");
    }

    /// <summary>Like <see cref="Save(DeviceHost)"/>. What is not shown needs its undo step recorded and nothing redrawn.</summary>
    private static async Task Save(Deck deck)
    {
        if (deck.IsShown)
        {
            await Save(deck.Host);
            return;
        }

        deck.Host.Provider.GetRequiredService<IWorkspaceHistoryService>().Capture(deck.Profile, deck.Workspace);
        await deck.Host.Controller.SaveConfigAsync();
    }

    /// <summary>Saves, which also records the undo step, and picks up new live content.</summary>
    private static async Task Save(DeviceHost host)
    {
        await host.Controller.SaveConfigAsync();
        host.Provider.GetRequiredService<IDynamicTextManager>().Rescan();
        host.Provider.GetRequiredService<IButtonAnimationManager>().Rescan();
        await host.Controller.RefreshSideStrips();
        if (HasWheel(host))
            host.Controller.ReloadWheel();
    }

    private static string NameOf(DeviceHost host) => host.Device.OwnName ?? host.Device.Info.Name;

    private static bool IsEmpty(TouchButton key) =>
        key.States.Count <= 1 && CommandBinding.IsNullOrEmpty(key.Command) && key.Layers is not { Count: > 0 } && !key.BackgroundEnabled;

    /// <param name="state">The state to describe; null for the one shown. The others are listed under States.</param>
    /// <param name="brief">Only names the other states.</param>
    private static KeySummary Describe(TouchButton key, Lookup lookup, ButtonState state = null, bool brief = false)
    {
        ButtonState described = state ?? key.ActiveState;
        return new KeySummary(key.Index + 1, key.States.Count > 1 ? described.Name : null, DescribeLabel(described), DescribeIcon(described),
            described.BackgroundEnabled ? described.BackColor.ToString() : null, Describe(described.Command, lookup),
            key.States.Count > 1
                ? [
                    .. key.States.Select(s => brief || s == described ? Describe(key, s) : Describe(key, s) with
                    {
                        Label = DescribeLabel(s), Icon = DescribeIcon(s), Color = s.BackgroundEnabled ? s.BackColor.ToString() : null,
                        Commands = OtherCommands(s, described, lookup), Layers = DescribeOtherLayers(s), Vibration = VibrationOf(s),
                        FnCommands = DescribeFn(s.FnCommand, lookup)
                    })
                ]
                : null,
            DescribeOtherLayers(described), VibrationOf(described))
        {
            FnCommands = DescribeFn(described.FnCommand, lookup),
            ResetOnPageChange = key.States.Count > 1 && key.ResetOnPageChange ? true : null,
            ResetOnRestart = key.States.Count > 1 && !key.ResetOnRestart ? false : null
        };
    }

    /// <summary>The name of the vibration of a press, or null without one.</summary>
    private static string VibrationOf(ButtonState state) => !state.VibrationEnabled
        ? null
        : Models.Converter.VibrationPatternCatalog.All.FirstOrDefault(p => p.Value == state.VibrationPattern)?.Name ?? state.VibrationPattern.ToString();

    private static LabelSummary DescribeLabel(ButtonState state) => TouchKeyLook.CaptionOf(state) is { } label
        ? new LabelSummary(label.Text, label.TextColor.ToString(), label.TextSize, label.PositionX, label.PositionY, IdOf(label),
            FontOf(label), label.Bold ? true : null, label.Italic ? true : null, OutlineOf(label)) : null;

    private static IconSummary DescribeIcon(ButtonState state) => TouchKeyLook.IconOf(state) is { } icon
        ? new IconSummary(icon.IsImageIcon ? null : icon.SymbolId, icon.IsTintable ? (icon.UseGradient ? icon.GradientStartColor : icon.Tint).ToString() : null,
            TouchKeyLook.SizeOf(icon), icon.PositionX, icon.PositionY, IdOf(icon), OutlineOf(icon)) : null;

    private static StateSummary Describe(StatefulButton button, ButtonState state) => new(state.Name,
        ReferenceEquals(state, button.ActiveState), ReferenceEquals(state, button.DefaultState),
        state.Transition?.Kind == StateTransitionKind.Specific
            ? button.States.FirstOrDefault(s => s.Id == state.Transition.TargetStateId)?.Name
            : state.Transition?.Kind.ToString());

    /// <summary>The commands of a state, or null when they are the same as those of the state described before it.</summary>
    private static IReadOnlyList<AssignedCommand> OtherCommands(ButtonState state, ButtonState described, Lookup lookup) =>
        (state.Command ?? CommandBinding.Empty).Equals(described.Command ?? CommandBinding.Empty) ? null : Describe(state.Command, lookup);

    private static IReadOnlyList<AssignedCommand> Describe(CommandBinding commands, Lookup lookup) =>
        [.. (commands ?? CommandBinding.Empty).Select(c => Describe(c, lookup))];

    private static AssignedCommand Describe(CommandCall call, Lookup lookup) =>
        !lookup.Registry.Contains(call.Name) ? new AssignedCommand(ShellCommand.CommandName, [call.ToLegacyString()])
        : new AssignedCommand(call.Name, call.GetParameters(lookup.Registry.Get(call.Name).Info), FindProblem(call, lookup));

    /// <summary>What describing a command needs. Page numbers are those of <paramref name="Workspace"/>.</summary>
    public sealed record Lookup(ICommandRegistry Registry, LoupedeckConfig Config, Workspace Workspace, IMacroManager Macros);

    private static Lookup LookupOf(Deck deck) => new(deck.Host.Provider.GetRequiredService<ICommandRegistry>(),
        deck.Host.Controller.Config, deck.Workspace, deck.Host.Provider.GetRequiredService<IMacroManager>());

    private static readonly string[] TouchPageCommands = ["System.GotoPage", "System.TogglePage"];
    private static readonly string[] DialPageCommands = ["System.GotoRotaryPage", "System.GotoRotaryPageLeft", "System.GotoRotaryPageRight"];
    private static readonly string[] MacroCommands = ["System.Macro", "System.StopMacro"];

    /// <summary>Why a press would do nothing: what it switches to, opens or runs is not there. Null when all is well.</summary>
    public static string FindProblem(CommandCall call, Lookup lookup)
    {
        string first = call.GetParameters().FirstOrDefault()?.Trim();
        if (IdCommands.Contains(call.Name))
        {
            bool toProfile = call.Name == IdCommands[0];
            bool found = Guid.TryParse(first, out Guid id)
                         && lookup.Config.Profiles.Any(p => toProfile ? p.Id == id : p.Workspaces.Any(w => w.Id == id));
            return found ? null : $"The {(toProfile ? "profile" : "workspace")} it switches to does not exist any more.";
        }

        if (TouchPageCommands.Contains(call.Name) || DialPageCommands.Contains(call.Name))
        {
            Workspace workspace = lookup.Workspace;
            int left = workspace.LeftRotaryButtonPages?.Count ?? 0;
            int right = workspace.RightRotaryButtonPages?.Count ?? 0;
            (string kind, int count) = call.Name switch
            {
                "System.GotoRotaryPage" => ("dial", workspace.RotaryButtonPages.Count),
                "System.GotoRotaryPageLeft" => ("left dial", left),
                "System.GotoRotaryPageRight" => ("right dial", right),
                _ => ("touch", workspace.TouchButtonPages.Count)
            };
            if (int.TryParse(first, out int page) && page >= 1 && page <= count)
                return null;

            // A deck with side strips pages each side on its own and has no pages for both.
            return count == 0 && kind == "dial" && left + right > 0
                ? "On this deck each side has its own dial pages. Use System.GotoRotaryPageLeft or System.GotoRotaryPageRight."
                : $"There is no {kind} page {first}. The workspace has {count}.";
        }

        if (call.Name == Folders.FolderCommand.OpenName)
            // An LED button belongs to the profile, so its folder may be one of another workspace.
            return Folders.FolderCommand.TryParse(call, out Guid folder)
                   && lookup.Config.Profiles.SelectMany(static p => p.Workspaces).Any(w => w.EnumerateFolders().Any(f => f.Id == folder))
                ? null
                : "The folder it opens does not exist any more.";

        if (MacroCommands.Contains(call.Name))
            return first != null && lookup.Macros.Get(first) != null ? null : $"There is no macro '{first}'.";

        return null;
    }

    private static ParameterSummary Describe(ParameterDescriptor parameter, ICommandParameterOptions options) => new(
        parameter.Name, parameter.IsForm ? "json" : parameter.ParameterType.Name, parameter.DefaultValue,
        parameter.ParameterType.IsEnum ? [.. options.For(parameter.ParameterType).Select(static o => o.Value)] : null);

    // ───────── Helpers ─────────

    private static Color? ParseColor(string text) => KeyEdit.ParseColor(text);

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

/// <summary>The kinds of controls that have states.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StatefulControl>))]
public enum StatefulControl
{
    Key,
    Led
}

/// <summary>The kinds of controls that take commands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ControlKind>))]
public enum ControlKind
{
    Key,
    Dial,
    Led
}

public sealed record DeviceSummary(string Id, string Name, bool Main, bool Connected, int Columns, int Rows, int KeySize,
    int Dials, bool SideStrips, bool Wheel, int LedButtons, bool Vibration);

public sealed record DeckLayout(string Device, int Columns, int Rows, IReadOnlyList<ProfileSummary> Profiles,
    IReadOnlyList<PageSummary> Pages, IReadOnlyList<FolderSummary> Folders, IReadOnlyList<DialPageSummary> DialPages,
    DialSummary Wheel, IReadOnlyList<LedSummary> LedButtons)
{
    /// <summary>How the fn keys of the profile work. Only on a Loupedeck CT.</summary>
    public FnLayerSummary FnLayer { get; init; }
}

public sealed record ProfileSummary(string Id, string Name, bool Active, bool Startup, IReadOnlyList<WorkspaceSummary> Workspaces);

public sealed record WorkspaceSummary(string Id, string Name, bool Active, bool Home)
{
    /// <summary>Only given, as false, when the keys that open a folder show no folder mark. See edit_folder.</summary>
    public bool? FolderBadges { get; init; }
}

/// <summary>Mirrored folders belong to the master of a companion deck and cannot be edited here.</summary>
public sealed record FolderSummary(string Id, string Name, string Parent, bool Mirrored, IReadOnlyList<PageSummary> Pages);

public sealed record LedSummary(int Button, string Name, string State, string Color, IReadOnlyList<AssignedCommand> Commands,
    IReadOnlyList<StateSummary> States)
{
    /// <summary>What a press runs while fn is on. Only on a Loupedeck CT, and only when set.</summary>
    public IReadOnlyList<AssignedCommand> FnCommands { get; init; }

    /// <summary>Only given, as false, when the button keeps its state while LoupixDeck is closed.</summary>
    public bool? ResetOnRestart { get; init; }

    /// <summary>Only given, as true, when the button goes back to its default state when another workspace is shown.</summary>
    public bool? ResetOnWorkspaceChange { get; init; }
}

public sealed record PageSummary(int Page, string Name, bool Shown, IReadOnlyList<KeySummary> Keys, WallpaperSummary Wallpaper,
    WallpaperSummary LeftWallpaper, WallpaperSummary RightWallpaper, WallpaperSummary LandscapeWallpaper);

/// <summary>Layers is only given when there is more than one label and one icon. See edit_layer. Vibration is only
/// given for a key that vibrates on a press. A key with several states goes back to the default one when LoupixDeck
/// starts, but not when its page is shown again; ResetOnPageChange and ResetOnRestart are only given when that is different.
/// FnCommands is what a press runs while fn is on, on a Loupedeck CT, and only given when set.</summary>
public sealed record KeySummary(int Key, string State, LabelSummary Label, IconSummary Icon, string Background,
    IReadOnlyList<AssignedCommand> Commands, IReadOnlyList<StateSummary> States, IReadOnlyList<LayerSummary> Layers,
    string Vibration = null)
{
    public IReadOnlyList<AssignedCommand> FnCommands { get; init; }
    public bool? ResetOnPageChange { get; init; }
    public bool? ResetOnRestart { get; init; }
}

/// <summary>One of several looks and commands of a key or LED button. AfterPress is what a press switches to. The look and
/// commands are given for the states the button itself does not describe already, commands only when they differ; Color is the background or the light.</summary>
public sealed record StateSummary(string Name, bool Shown, bool Default, string AfterPress, LabelSummary Label = null,
    IconSummary Icon = null, string Color = null, IReadOnlyList<AssignedCommand> Commands = null, IReadOnlyList<LayerSummary> Layers = null,
    string Vibration = null)
{
    public IReadOnlyList<AssignedCommand> FnCommands { get; init; }
}

/// <summary>Size in pixels; X and Y from the centre of the key. LayerId is for edit_layer.</summary>
public sealed record LabelSummary(string Text, string Color, int Size, int X, int Y, string LayerId, string Font = null, bool? Bold = null,
    bool? Italic = null, string Outline = null);

/// <summary>Size in percent of the key; X and Y in pixels from its centre. No id for a picture from an icon pack. LayerId is for edit_layer.</summary>
public sealed record IconSummary(string Id, string Color, int Size, int X, int Y, string LayerId, string Outline = null);

/// <summary>Problem tells why a press does nothing, when that is known.</summary>
public sealed record AssignedCommand(string Name, IReadOnlyList<string> Values, string Problem = null);

public sealed record CommandSummary(string Name, string Title, string Group, string Description, string Plugin,
    bool NeedsApproval, IReadOnlyList<ParameterSummary> Parameters);

public sealed record ParameterSummary(string Name, string Type, string Default, IReadOnlyList<string> Options);

public sealed record ActionSummary(string Path, string Command, string Description);

/// <summary>The first results, and how many there are in total.</summary>
public sealed record SearchResult<T>(int Total, IReadOnlyList<T> Items, string Hint = null);
