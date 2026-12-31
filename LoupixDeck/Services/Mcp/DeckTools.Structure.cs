using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;
using LoupixDeck.Commands.Base;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Models.Portable;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.Companion;
using LoupixDeck.Services.Folders;
using LoupixDeck.Services.Macros;
using LoupixDeck.Services.Portable;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.ActionPanel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace LoupixDeck.Services.Mcp;

/// <summary>Pages, folders, profiles, workspaces and the states of a button.</summary>
public sealed partial class DeckTools
{
    [McpServerTool(Name = "edit_pages", Destructive = true, OpenWorld = false)]
    [Description("Shows, adds, duplicates, renames, moves or deletes a page. Add and Duplicate show the new " +
                 "page and number it: Add at the end, Duplicate right after the original. The last page cannot be deleted.")]
    public Task<IReadOnlyList<string>> EditPages(
        [Description("What to do.")] PageOperation operation,
        [Description("Touch, or the dial pages: Dial on a deck without side strips, LeftDial or RightDial on one with them.")] PageKind kind = PageKind.Touch,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("New name, for Add, Duplicate and Rename. Empty goes back to the number.")] string name = null,
        [Description("New position, for Move.")] int? position = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi<IReadOnlyList<string>>(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        IPageManager manager = host.Controller.PageManager;
        if (operation == PageOperation.Rename && name == null)
            throw new McpException("Rename needs a name.");
        if (operation == PageOperation.Move && position == null)
            throw new McpException("Move needs a position.");

        // The startup page is stored by index. It is looked up again after the pages changed.
        TouchButtonPage startup = deck.Workspace.TouchButtonPages.ElementAtOrDefault(deck.Workspace.StartupTouchPageIndex);

        if (!deck.IsShown)
        {
            if (operation == PageOperation.Show)
                throw new McpException("Only a page of the active workspace can be shown. Activate the workspace first.");
            IReadOnlyList<string> names = kind == PageKind.Touch
                ? EditHidden(deck.Workspace.TouchButtonPages, deck.Workspace.TouchButtonPages.IndexOf(deck.CurrentPage),
                    manager.CreateTouchPage, p => PageCloner.Clone(p, host.Provider.GetRequiredService<IDeviceService>().TouchButtonCount))
                : EditHidden(deck.DialPages(DialSideOf(host, kind)), deck.CurrentDialPage(DialSideOf(host, kind)),
                    () => manager.CreateRotaryPage(DialSideOf(host, kind)),
                    p => PageCloner.Clone(p, host.Provider.GetRequiredService<IDeviceService>().RotaryButtonCount, manager.SideRotaryButtonCount));
            KeepStartupPage();
            await Save(deck);
            return names;
        }

        if (kind == PageKind.Touch)
        {
            ObservableCollection<TouchButtonPage> pages = manager.TouchButtonPages;
            TouchButtonPage target = operation == PageOperation.Add ? null : FindPage(deck, page);
            int index = target == null ? -1 : pages.IndexOf(target);
            switch (operation)
            {
                case PageOperation.Show:
                    await manager.CloseFolders();
                    await manager.ApplyTouchPage(index);
                    break;
                case PageOperation.Add:
                    await manager.AddTouchButtonPage();
                    break;
                case PageOperation.Duplicate:
                    await manager.DuplicateTouchButtonPage(index);
                    break;
                case PageOperation.Move:
                    manager.CurrentTouchPageIndex = MovePage(pages, index, position.Value, manager.CurrentTouchPageIndex);
                    // The page shown may take its wallpaper from another page now.
                    await host.Controller.RedrawCurrentTouchPage();
                    break;
                case PageOperation.Delete:
                    EnsureNotLast(pages.Count);
                    if (index == manager.CurrentTouchPageIndex)
                    {
                        await manager.DeleteTouchButtonPage();
                        break;
                    }

                    // The page shown stays, and so does a folder open on it. The index goes first, so that it
                    // never points past the end of the list.
                    if (index < manager.CurrentTouchPageIndex)
                        manager.CurrentTouchPageIndex--;
                    pages.RemoveAt(index);
                    for (int i = 0; i < pages.Count; i++)
                        pages[i].Page = i + 1;
                    // The page shown may have taken its wallpaper from the deleted one.
                    await host.Controller.RedrawCurrentTouchPage();
                    break;
            }

            if (name != null && operation is PageOperation.Add or PageOperation.Duplicate or PageOperation.Rename)
                (operation == PageOperation.Rename ? target : manager.CurrentTouchButtonPage).Name = name ?? string.Empty;
            KeepStartupPage();
            await Save(deck);
            return [.. pages.Select(static p => p.PageName)];
        }

        RotarySide side = DialSideOf(host, kind);
        ObservableCollection<RotaryButtonPage> dialPages = manager.GetRotaryPages(side);
        RotaryButtonPage dialTarget = operation == PageOperation.Add ? null : FindDialPage(deck, side, page).Page;
        int dialIndex = dialTarget == null ? -1 : dialPages.IndexOf(dialTarget);
        switch (operation)
        {
            case PageOperation.Show:
                manager.ApplyRotaryPage(side, dialIndex);
                break;
            case PageOperation.Add:
                manager.AddRotaryButtonPage(side);
                break;
            case PageOperation.Duplicate:
                manager.DuplicateRotaryButtonPage(side, dialIndex);
                break;
            case PageOperation.Move:
                int current = MovePage(dialPages, dialIndex, position.Value, manager.GetCurrentRotaryPageIndex(side));
                switch (side)
                {
                    case RotarySide.Left: host.Controller.Config.CurrentLeftRotaryPageIndex = current; break;
                    case RotarySide.Right: host.Controller.Config.CurrentRightRotaryPageIndex = current; break;
                    default: manager.CurrentRotaryPageIndex = current; break;
                }

                break;
            case PageOperation.Delete:
                EnsureNotLast(dialPages.Count);
                RotaryButtonPage shownDials = manager.GetCurrentRotaryPage(side);
                manager.ApplyRotaryPage(side, dialIndex);
                manager.DeleteRotaryButtonPage(side);
                if (dialPages.IndexOf(shownDials) is var dialBack and >= 0)
                    manager.ApplyRotaryPage(side, dialBack);
                break;
        }

        if (name != null && operation is PageOperation.Add or PageOperation.Duplicate or PageOperation.Rename)
            (operation == PageOperation.Rename ? dialTarget : manager.GetCurrentRotaryPage(side)).Name = name ?? string.Empty;
        await Save(deck);
        return [.. dialPages.Select(static p => p.PageName)];

        // A deleted startup page leaves the start to the page that took its place.
        void KeepStartupPage()
        {
            ObservableCollection<TouchButtonPage> all = deck.Workspace.TouchButtonPages;
            int now = all.IndexOf(startup);
            deck.Workspace.StartupTouchPageIndex = now >= 0 ? now : Math.Clamp(deck.Workspace.StartupTouchPageIndex, 0, Math.Max(all.Count - 1, 0));
        }

        // The page manager works on what the deck shows.
        IReadOnlyList<string> EditHidden<T>(ObservableCollection<T> pages, int shownIndex, Func<T> create, Func<T, T> clone) where T : ButtonPageBase
        {
            int index = page - 1 ?? shownIndex;
            if (operation != PageOperation.Add && (index < 0 || index >= pages.Count))
                throw new McpException($"There is no page {index + 1}. There are {pages.Count}.");
            T edited = operation == PageOperation.Add ? create() : pages[index];
            switch (operation)
            {
                case PageOperation.Add:
                    pages.Add(edited);
                    break;
                case PageOperation.Duplicate:
                    edited = clone(edited);
                    pages.Insert(index + 1, edited);
                    break;
                case PageOperation.Move:
                    MovePage(pages, index, position.Value, shownIndex);
                    break;
                case PageOperation.Delete:
                    EnsureNotLast(pages.Count);
                    pages.RemoveAt(index);
                    break;
            }

            for (int i = 0; i < pages.Count; i++)
                pages[i].Page = i + 1;
            if (name != null && operation is PageOperation.Add or PageOperation.Duplicate or PageOperation.Rename)
                edited.Name = name ?? string.Empty;
            return [.. pages.Select(static p => p.PageName)];
        }
    });

    private static RotarySide DialSideOf(DeviceHost host, PageKind kind)
    {
        RotarySide side = kind switch
        {
            PageKind.LeftDial => RotarySide.Left,
            PageKind.RightDial => RotarySide.Right,
            _ => RotarySide.Both
        };
        return SidesOf(host).Contains(side) ? side
            : throw new McpException(DialCount(host) == 0 ? "This deck has no dials."
                : HasStrips(host) ? "On this deck the dial pages are LeftDial and RightDial." : "On this deck the dial pages are Dial.");
    }

    private static void EnsureNotLast(int count)
    {
        if (count <= 1)
            throw new McpException("The last page cannot be deleted. Clear its keys instead.");
    }

    /// <summary>Moves a page and returns where the page shown is afterwards.</summary>
    private static int MovePage<T>(ObservableCollection<T> pages, int from, int position, int current) where T : ButtonPageBase
    {
        EnsureRange(position, 1, pages.Count, "position");
        T shown = pages.ElementAtOrDefault(current);
        pages.Move(from, position - 1);
        for (int i = 0; i < pages.Count; i++)
            pages[i].Page = i + 1;
        return shown == null ? current : pages.IndexOf(shown);
    }

    [McpServerTool(Name = "edit_folder", Destructive = true, OpenWorld = false)]
    [Description("Creates, renames, moves, deletes, shows or closes a folder, or adds and deletes its pages. " +
                 "A folder is a page of keys behind a key; link one with openFolder of set_button. Deleting also empties the keys that open it. " +
                 "Badges shows or hides the folder mark on the keys that open a folder, for the whole workspace.")]
    public Task<string> EditFolder(
        [Description("What to do.")] FolderOperation operation,
        [Description("Folder name or id; for Create the name of the new one. Not needed for Close and Badges.")] string folder = null,
        [Description("New name, for Rename.")] string name = null,
        [Description("Folder to create it in or move it to, by name or id. Omit for the top level.")] string parent = null,
        [Description("Page of the folder, for DeletePage.")] int? page = null,
        [Description("For Badges: whether the keys that open a folder show the folder mark.")] bool? badges = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        if (badges != null != (operation == FolderOperation.Badges))
            throw new McpException(operation == FolderOperation.Badges ? "Give badges." : "badges is for the operation Badges.");
        ICustomFolderService folders = host.Provider.GetRequiredService<ICustomFolderService>();
        IPageManager manager = host.Controller.PageManager;
        CustomFolder within = string.IsNullOrWhiteSpace(parent) ? null : FindFolder(deck, parent);
        if (within != null)
            EnsureEditable(within);

        if (!deck.IsShown && operation is FolderOperation.Show or FolderOperation.Close)
            throw new McpException("Only a folder of the active workspace can be shown or closed. Activate the workspace first.");
        string result = "Done.";
        if (operation == FolderOperation.Badges)
        {
            deck.Workspace.ShowFolderBadges = badges.Value;
            // Only the keys of the page shown are drawn again; the others are when their page is shown.
            if (deck.IsShown)
                await host.Controller.RedrawCurrentTouchPage();
        }
        else if (operation == FolderOperation.Close)
        {
            await manager.CloseFolders();
        }
        else if (operation == FolderOperation.Create)
        {
            CustomFolder created = folders.Create(within, RequireName(folder), deck.Workspace) ?? throw new McpException("The folder could not be created.");
            result = created.Id.ToString();
        }
        else
        {
            CustomFolder target = FindFolder(deck, folder);
            if (operation != FolderOperation.Show)
                EnsureEditable(target);
            switch (operation)
            {
                case FolderOperation.Show:
                    await manager.OpenFolder(target.Id, FolderOpenMode.Tree);
                    break;
                case FolderOperation.Rename:
                    folders.Rename(target, RequireName(name), deck.Workspace);
                    break;
                case FolderOperation.Move:
                    if (!folders.Move(target, within, int.MaxValue, deck.Workspace))
                        throw new McpException("The folder cannot be moved there.");
                    break;
                case FolderOperation.Delete:
                    await folders.Delete(target, deck.Workspace);
                    break;
                case FolderOperation.AddPage when !deck.IsShown:
                    target.CurrentPageIndex = target.PageCount - 1;
                    manager.InsertFolderPage(target);
                    result = $"The folder has {target.PageCount} pages.";
                    break;
                case FolderOperation.AddPage:
                    await manager.OpenFolder(target.Id, FolderOpenMode.Tree);
                    await manager.GotoFolderPage(target.PageCount - 1);
                    await manager.AddFolderPage();
                    result = $"The folder has {target.PageCount} pages.";
                    break;
                case FolderOperation.DeletePage:
                    if (page is not { } number || number < 1 || number > target.PageCount)
                        throw new McpException($"Give a page from 1 to {target.PageCount}.");
                    EnsureNotLast(target.PageCount);
                    if (!deck.IsShown)
                    {
                        target.CurrentPageIndex = number - 1;
                        manager.RemoveFolderPage(target);
                        result = $"The folder has {target.PageCount} pages.";
                        break;
                    }

                    await manager.OpenFolder(target.Id, FolderOpenMode.Tree);
                    await manager.GotoFolderPage(number - 1);
                    await manager.DeleteFolderPage();
                    result = $"The folder has {target.PageCount} pages.";
                    break;
            }
        }

        await Save(deck);
        return result;
    });

    [McpServerTool(Name = "edit_profile", Destructive = true, OpenWorld = false)]
    [Description("Creates, renames, activates or deletes a profile, or makes it the one LoupixDeck starts with. Other tools " +
                 "can edit a profile that is not active, see their workspace parameter. Deleting needs the user's approval; undo does not cover this tool.")]
    public Task<string> EditProfile(
        [Description("What to do. Default is the profile LoupixDeck starts with.")] TreeOperation operation,
        [Description("Profile name; for Create the name of the new one.")] string profile,
        [Description("New name, for Rename.")] string name = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        EnsureNotCompanion(host);
        LoupedeckConfig config = host.Controller.Config;
        IProfileEditingService editing = host.Provider.GetRequiredService<IProfileEditingService>();
        if (operation == TreeOperation.Create)
        {
            string created = RequireName(profile);
            EnsureUnused(config.Profiles.Select(static p => p.Name), created);
            editing.AddProfile(created);
        }
        else
        {
            Profile target = FindProfile(host, profile);
            switch (operation)
            {
                case TreeOperation.Rename:
                    string renamed = RequireName(name);
                    EnsureUnused(config.Profiles.Where(p => p != target).Select(static p => p.Name), renamed);
                    target.Name = renamed;
                    break;
                case TreeOperation.Activate:
                    await host.Provider.GetRequiredService<IWorkspaceActivationService>().ActivateProfile(target.Id);
                    break;
                case TreeOperation.Default:
                    config.StartupProfileId = target.Id;
                    break;
                case TreeOperation.Delete:
                    if (!editing.CanRemoveProfile(target))
                        throw new McpException("The last profile cannot be deleted.");
                    await AskToDelete(host, Loc.Tr("Confirm_DeleteProfileMessage", target.Name),
                        CompanionImpact.ForProfile(Companions(host), host.Device.ScopeKey, target.Id));
                    if (!await editing.RemoveProfile(target))
                        throw new McpException("The profile could not be deleted.");
                    break;
            }
        }

        await Save(host);
        return "Done.";
    });

    [McpServerTool(Name = "edit_workspace", Destructive = true, OpenWorld = false)]
    [Description("Creates, renames, activates or deletes a workspace, a set of pages within a profile, or makes it the one its " +
                 "profile opens with. Deleting needs the user's approval; undo does not cover this tool.")]
    public Task<string> EditWorkspace(
        [Description("What to do. Default is the workspace its profile opens with.")] TreeOperation operation,
        [Description("Workspace name; for Create the name of the new one.")] string workspace,
        [Description("Profile the workspace belongs to. Omit for the active one.")] string profile = null,
        [Description("New name, for Rename.")] string name = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        EnsureNotCompanion(host);
        LoupedeckConfig config = host.Controller.Config;
        IProfileEditingService editing = host.Provider.GetRequiredService<IProfileEditingService>();
        Profile owner = FindProfile(host, profile);
        if (operation == TreeOperation.Create)
        {
            string created = RequireName(workspace);
            EnsureUnused(owner.Workspaces.Select(static w => w.Name), created);
            editing.AddWorkspace(owner, created);
        }
        else
        {
            Workspace target = FindWorkspace(owner, workspace);
            switch (operation)
            {
                case TreeOperation.Rename:
                    string renamed = RequireName(name);
                    EnsureUnused(owner.Workspaces.Where(w => w != target).Select(static w => w.Name), renamed);
                    target.Name = renamed;
                    break;
                case TreeOperation.Activate:
                    IWorkspaceActivationService activation = host.Provider.GetRequiredService<IWorkspaceActivationService>();
                    if (config.ActiveProfileId != owner.Id)
                        await activation.ActivateProfile(owner.Id);
                    await activation.ActivateWorkspace(target.Id);
                    break;
                case TreeOperation.Default:
                    owner.HomeWorkspaceId = target.Id;
                    break;
                case TreeOperation.Delete:
                    if (!editing.CanRemoveWorkspace(owner, target))
                        throw new McpException("The last workspace of a profile cannot be deleted.");
                    await AskToDelete(host, Loc.Tr("Confirm_DeleteWorkspaceMessage", target.Name),
                        CompanionImpact.ForWorkspace(Companions(host), host.Device.ScopeKey, target.Id));
                    if (!await editing.RemoveWorkspace(owner, target))
                        throw new McpException("The workspace could not be deleted.");
                    break;
            }
        }

        await Save(host);
        return "Done.";
    });

    [McpServerTool(Name = "edit_button_states", Destructive = true, OpenWorld = false)]
    [Description("Manages the states of a touch key or LED button. Each state has its own look and command, and a press can switch to " +
                 "another one, for example mute and unmute. Add creates an empty state and shows it; then set_button or set_led_button edits it. " +
                 "Reset sets when the button goes back to its default state.")]
    public Task<IReadOnlyList<StateSummary>> EditButtonStates(
        [Description("What to do.")] StateOperation operation,
        [Description("Key number, or LED button number with control Led.")] int number,
        [Description("Name of the state; for Add the name of the new one. Omit for the state shown.")] string state = null,
        [Description("New name, for Rename.")] string name = null,
        [Description("For AfterPress: Stay, Next, Previous, ResetToDefault or the name of a state.")] string afterPress = null,
        [Description("For Reset: go back to the default state when the page of the key is shown again. Off unless set.")] bool? resetOnPageChange = null,
        [Description("For Reset: start with the default state when LoupixDeck starts. On unless set; off keeps the state.")] bool? resetOnRestart = null,
        [Description("For Reset of an LED button: go back to the default state when another workspace is shown. Off unless set.")] bool? resetOnWorkspaceChange = null,
        [Description("Key or Led.")] StatefulControl control = StatefulControl.Key,
        [Description("Page number of a key. Omit for the page shown.")] int? page = null,
        [Description("Folder of a key, by name or id.")] string folder = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi<IReadOnlyList<StateSummary>>(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        StatefulButton target = control == StatefulControl.Led ? FindLed(deck, number) : FindKey(deck, FindPage(deck, page, folder), number);
        if (target.HasCommandOwnedStates && operation != StateOperation.Show)
            throw new McpException("The command of this button manages its states, so they cannot be changed.");

        if ((resetOnPageChange ?? resetOnRestart ?? resetOnWorkspaceChange) != null != (operation == StateOperation.Reset))
            throw new McpException(operation == StateOperation.Reset ? "Give resetOnPageChange, resetOnRestart or resetOnWorkspaceChange."
                : "resetOnPageChange, resetOnRestart and resetOnWorkspaceChange are for Reset.");

        if (resetOnPageChange != null && control == StatefulControl.Led)
            throw new McpException("An LED button is on no page. It takes resetOnRestart and resetOnWorkspaceChange.");
        if (resetOnWorkspaceChange != null && target is not SimpleButton)
            throw new McpException("resetOnWorkspaceChange is for an LED button. A key takes resetOnPageChange.");

        if (operation == StateOperation.Reset)
        {
            target.ResetOnPageChange = resetOnPageChange ?? target.ResetOnPageChange;
            target.ResetOnRestart = resetOnRestart ?? target.ResetOnRestart;
            if (target is SimpleButton led)
                led.ResetOnWorkspaceChange = resetOnWorkspaceChange ?? led.ResetOnWorkspaceChange;
        }
        else if (operation == StateOperation.Add)
        {
            string created = RequireName(state);
            EnsureUnused(target.States.Select(static s => s.Name), created);
            ButtonState added = new() { Name = created };
            target.States.Add(added);
            target.SetActiveState(added.Id);
        }
        else
        {
            ButtonState chosen = state == null ? target.ActiveState : FindState(target, state);
            switch (operation)
            {
                case StateOperation.Show:
                    target.SetActiveState(chosen.Id);
                    break;
                case StateOperation.Rename:
                    string renamed = RequireName(name);
                    EnsureUnused(target.States.Where(s => s != chosen).Select(static s => s.Name), renamed);
                    chosen.Name = renamed;
                    break;
                case StateOperation.Default:
                    target.DefaultStateId = chosen.Id;
                    break;
                case StateOperation.AfterPress:
                    ButtonState next = target.States.FirstOrDefault(s => string.Equals(s.Name, afterPress, StringComparison.OrdinalIgnoreCase));
                    StateTransitionKind kind = next != null ? StateTransitionKind.Specific : Parse<StateTransitionKind>(afterPress, "afterPress");
                    if (next == null && kind == StateTransitionKind.Specific)
                        throw new McpException("Give the name of the state instead of Specific.");
                    chosen.Transition ??= new StateTransition();
                    (chosen.Transition.Kind, chosen.Transition.TargetStateId) = (kind, next?.Id);
                    break;
                case StateOperation.Delete:
                    if (target.States.Count <= 1)
                        throw new McpException("The last state cannot be deleted.");
                    ButtonState shown = target.ActiveState == chosen ? target.States.First(s => s != chosen) : target.ActiveState;
                    target.SetActiveState(shown.Id);
                    if (target.DefaultStateId == chosen.Id)
                        target.DefaultStateId = shown.Id;
                    target.States.Remove(chosen);
                    foreach (StateTransition transition in target.States.Select(static s => s.Transition).Where(t => t?.TargetStateId == chosen.Id))
                        (transition.Kind, transition.TargetStateId) = (StateTransitionKind.Stay, null);
                    break;
            }
        }

        await Save(deck);
        return [.. target.States.Select(s => Describe(target, s))];
    });

    [McpServerTool(Name = "export_package", OpenWorld = false)]
    [Description("Saves a profile, workspace or touch page as a file that LoupixDeck can import, for a backup or another " +
                 "deck. It holds command lines and macros, so it needs the user's approval. Existing files are never overwritten.")]
    public Task<string> ExportPackage(
        [Description("What to save.")] PackageKind kind,
        [Description("Full path of the new file on the computer LoupixDeck runs on. The extension is added when missing.")] string path,
        [Description("Page number, for TouchPage. Omit for the page shown.")] int? page = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        LoupedeckConfig config = host.Controller.Config;
        EnsureLocalPath(path);
        string extension = "." + ProfilePackageFiles.Extension;
        string file = path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? path : path + extension;
        if (File.Exists(file) || !Directory.Exists(Path.GetDirectoryName(file)))
            throw new McpException("The file already exists, or its folder does not.");
        Profile profile = deck.Profile;
        TouchButtonPage touchPage = kind == PackageKind.TouchPage ? FindPage(deck, page) : null;
        await Ask(Loc.Tr("Mcp_ExportTitle"), "Mcp_ExportMessage", [file],
            kind switch { PackageKind.Profile => profile.Name, PackageKind.Workspace => deck.Workspace.Name, _ => touchPage.PageName });

        IProfilePackageService packages = host.Provider.GetRequiredService<IProfilePackageService>();
        ProfilePackageResult result = kind switch
        {
            PackageKind.Profile => await packages.ExportProfileAsync(profile, file),
            PackageKind.Workspace => await packages.ExportWorkspaceAsync(deck.Workspace, file),
            _ => await packages.ExportTouchPageAsync(touchPage, file)
        };
        return result.Success ? string.Join('\n', [file, .. result.Warnings]) : throw new McpException(result.Message);
    });

    [McpServerTool(Name = "import_package", Destructive = true, OpenWorld = false)]
    [Description("Adds what a file from export_package or from the export of LoupixDeck holds: a profile to the deck, a workspace to a " +
                 "profile, or a page to a workspace. Nothing is replaced. The file brings its own commands and macros, so it needs the " +
                 "user's approval. A macro whose name another macro already has comes in under a new name. Plugins it needs are not " +
                 "enabled; see list_plugins.")]
    public Task<string> ImportPackage(
        [Description("Full path of the file on the computer LoupixDeck runs on.")] string path,
        [Description("Name of the new profile, workspace or page. Omit for the one in the file.")] string name = null,
        [Description("Where a workspace or page goes: " + WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        EnsureLocalPath(path);
        if (!File.Exists(path))
            throw new McpException("There is no such file.");

        IProfilePackageService packages = host.Provider.GetRequiredService<IProfilePackageService>();
        ProfilePackageAnalysis analysis = await packages.InspectAsync(path);
        bool imported = false;
        try
        {
            if (!analysis.IsImportable)
                throw new McpException(analysis.BlockReason ?? "The file cannot be imported.");
            Models.Portable.PackageKind kind = analysis.Manifest.Kind;
            if (kind is Models.Portable.PackageKind.Profile or Models.Portable.PackageKind.Workspace)
                EnsureNotCompanion(host);

            // A different macro of the same name stays; the one of the file gets a name of its own.
            IMacroManager macros = host.Provider.GetRequiredService<IMacroManager>();
            Dictionary<string, string> renames = new(StringComparer.OrdinalIgnoreCase);
            foreach (PackageMacroStatus macro in analysis.ConflictingMacros)
            {
                // Brackets are not allowed in the name of a macro, so the names are those of the import dialog.
                string renamed = MacroManager.ImportedName(macro.Name);
                for (int i = 2; macros.Get(renamed) != null || renames.ContainsValue(renamed); i++)
                    renamed = MacroManager.ImportedName(macro.Name, i);
                renames[macro.Name] = renamed;
            }

            await Ask(Loc.Tr("Mcp_ImportTitle"), "Mcp_ImportMessage", [path, $"{kind}: {name ?? analysis.Manifest.Name}", .. GuardedContentOf(host, analysis)],
                NameOf(host));
            EnsureNoDialog();
            EnsureRunning(host);
            if (!deck.Exists)
                throw new McpException("The workspace is gone. Nothing was changed.");

            imported = true;
            ProfilePackageResult result = await packages.ImportAsync(analysis, new ProfilePackageImportOptions
            {
                Mode = PackageImportMode.AddAsCopy,
                NewName = name,
                TargetProfileId = deck.Profile.Id,
                TargetWorkspaceId = deck.Workspace.Id,
                MacroResolutions = renames.Keys.ToDictionary(static k => k, static _ => MacroConflictResolution.Rename, StringComparer.OrdinalIgnoreCase),
                MacroRenames = renames
            });
            if (!result.Success)
                throw new McpException(string.Join('\n', [result.Message, .. result.Warnings]));
            // A page went into a workspace that has an undo history.
            if (kind is Models.Portable.PackageKind.TouchPage or Models.Portable.PackageKind.RotaryPage)
                await Save(deck);
            return string.Join('\n', [result.Message, .. result.Warnings, .. renames.Select(static r => $"The macro '{r.Key}' of the file is now '{r.Value}'.")]);
        }
        finally
        {
            // The import itself removes what the file was unpacked to.
            if (!imported)
                packages.DiscardAnalysis(analysis);
        }
    });

    // ───────── Helpers ─────────

    private const int MaxImportLines = 6;
    private const int MaxImportLineLength = 60;

    /// <summary>What the user has to know of a file before it is imported: its commands that start programs, type or
    /// run macros, and its macros. Shortened, as a profile can hold hundreds.</summary>
    private static IReadOnlyList<string> GuardedContentOf(DeviceHost host, ProfilePackageAnalysis analysis)
    {
        ICommandRegistry registry = host.Provider.GetRequiredService<ICommandRegistry>();
        List<string> guarded = [];
        try
        {
            // The same file the import reads, so the question shows what would be imported.
            string file = ProfilePackageService.PayloadPathOf(analysis.StageDirectory, analysis.Manifest);
            guarded =
            [
                .. PortableCommandScanner.HarvestCommands(Newtonsoft.Json.Linq.JToken.Parse(File.ReadAllText(file ?? throw new IOException())))
                    .SelectMany(static b => b).Where(c => GuardedCommands.Contains(registry, c.Name)).Select(static c => c.ToLegacyString()).Distinct()
            ];
        }
        catch (Exception ex) when (ex is IOException or Newtonsoft.Json.JsonException or UnauthorizedAccessException)
        {
            guarded = ["?"];
        }

        List<string> lines = [.. guarded.Take(MaxImportLines).Select(static c => c.Length > MaxImportLineLength ? c[..MaxImportLineLength] + "…" : c)];
        if (guarded.Count > MaxImportLines)
            lines.Add($"… +{guarded.Count - MaxImportLines}");
        if (analysis.Macros.Count > 0)
            lines.Add($"{Loc.Tr("Mcp_ImportMacros")}: {string.Join(", ", analysis.Macros.Take(MaxImportLines).Select(static m => m.Name))}" +
                      $"{(analysis.Macros.Count > MaxImportLines ? $" … +{analysis.Macros.Count - MaxImportLines}" : "")}");
        return lines;
    }

    private static ICompanionCoordinator Companions(DeviceHost host) => host.Provider.GetRequiredService<ICompanionCoordinator>();

    private static void EnsureNotCompanion(DeviceHost host)
    {
        if (Companions(host).IsCompanion(host.Device.ScopeKey))
            throw new McpException("This deck is a companion and takes its profiles and rules from its master. Change them there.");
    }

    private async Task AskToDelete(DeviceHost host, string what, IReadOnlyList<CompanionLossEntry> losses)
    {
        IEnumerable<string> shown = losses.Count == 0 ? [what]
            : [what, Loc.Tr("Confirm_CompanionPagesLost"), .. losses.Select(static l => CompanionImpact.Describe([l]))];
        await Ask(Loc.Tr("Mcp_DeleteTitle"), "Mcp_DeleteMessage", shown, NameOf(host));
        EnsureNoDialog();
        EnsureRunning(host);
    }

    private static Profile FindProfile(DeviceHost host, string name) => name == null
        ? host.Controller.Config.ActiveProfile
        : FindNamed(host.Controller.Config.Profiles, name, static p => p.Name, static p => p.Id, "profile");

    private static Workspace FindWorkspace(Profile profile, string name) =>
        FindNamed(profile.Workspaces, name, static w => w.Name, static w => w.Id, "workspace");

    private static ButtonState FindState(StatefulButton button, string name) =>
        FindNamed(button.States, name, static s => s.Name, static s => s.Id, "state");

    private static CustomFolder FindFolder(Deck deck, string name) =>
        FindNamed(deck.Workspace.EnumerateFolders(), name, static f => f.Name, static f => f.Id, "folder");

    private static void EnsureEditable(CustomFolder folder)
    {
        if (folder.IsMirror)
            throw new McpException($"The folder '{folder.Name}' comes from the master of this companion deck. Change it there.");
    }

    private static string RequireName(string name) => string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)
        ? throw new McpException("Give a name.")
        : name.Trim();

    /// <summary>Names are how an agent refers to things, so it may not create two of the same.</summary>
    private static void EnsureUnused(IEnumerable<string> names, string name)
    {
        if (names.Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new McpException($"'{name}' already exists.");
    }

    /// <summary>A full path on this computer. Opening a network path would send the user's Windows
    /// credentials to that server.</summary>
    private static void EnsureLocalPath(string path)
    {
        if (!IsLocalPath(path))
            throw new McpException("Give a full path on the computer LoupixDeck runs on, not a network path.");
    }

    /// <summary>Windows takes both slashes, also mixed, so two of any kind start a network path.</summary>
    public static bool IsLocalPath(string path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
        && !(path.Length > 1 && path[0] is '\\' or '/' && path[1] is '\\' or '/');

    /// <summary>What makes a key open a folder.</summary>
    private static Assignment LinkTo(Deck deck, TouchButtonPage page, KeyEdit edit)
    {
        if (edit.Command != null || edit.Action != null)
            throw new McpException($"Key {edit.Key}: give only one of command, action and openFolder.");
        CustomFolder folder = FindFolder(deck, edit.OpenFolder);
        if (FolderOf(deck, page) is { } current && FolderTree.IsSelfOrDescendant(folder, current))
            throw new McpException($"Key {edit.Key} is inside the folder '{folder.Name}', so it cannot open it.");

        // OpenFolder is hidden from the command lists, so it is not looked up like a command of the agent.
        return new Assignment(new ActionPanelItemViewModel(new MenuEntry(folder.Name, FolderCommand.OpenName, null,
            new Dictionary<string, string> { ["Folder"] = folder.Id.ToString() })), null, folder);
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<PageOperation>))]
public enum PageOperation
{
    Show,
    Add,
    Duplicate,
    Rename,
    Move,
    Delete
}

[JsonConverter(typeof(JsonStringEnumConverter<PageKind>))]
public enum PageKind
{
    Touch,
    Dial,
    LeftDial,
    RightDial
}

[JsonConverter(typeof(JsonStringEnumConverter<FolderOperation>))]
public enum FolderOperation
{
    Create,
    Rename,
    Move,
    Delete,
    Show,
    Close,
    AddPage,
    DeletePage,
    Badges
}

[JsonConverter(typeof(JsonStringEnumConverter<TreeOperation>))]
public enum TreeOperation
{
    Create,
    Rename,
    Activate,
    Default,
    Delete
}

[JsonConverter(typeof(JsonStringEnumConverter<StateOperation>))]
public enum StateOperation
{
    Add,
    Rename,
    Show,
    Default,
    AfterPress,
    Reset,
    Delete
}

[JsonConverter(typeof(JsonStringEnumConverter<PackageKind>))]
public enum PackageKind
{
    Profile,
    Workspace,
    TouchPage
}
