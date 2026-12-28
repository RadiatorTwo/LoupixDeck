using LoupixDeck.Models;
using LoupixDeck.Services.Portable;

namespace LoupixDeck.Services.Folders;

/// <summary>What deleting a folder removes, for the confirmation dialog.</summary>
/// <param name="Subfolders">Folders below the deleted one.</param>
/// <param name="HasContent">True when the folder or a subfolder holds configured buttons or subfolders.</param>
/// <param name="Links">Buttons and wraps elsewhere in the workspace that open one of the removed folders.</param>
public sealed record FolderDeleteImpact(int Subfolders, bool HasContent, int Links);

/// <summary>
/// Edits the custom folder tree of the active workspace (issue #249). Like
/// <see cref="IProfileEditingService"/> it only changes the model; callers save the config.
/// </summary>
public interface ICustomFolderService
{
    /// <summary>Raised after any change to the tree of the active workspace (add, rename, delete, move).</summary>
    event Action StructureChanged;

    /// <summary>Adds a folder below <paramref name="parent"/>, or at the top level when it is null.</summary>
    /// <param name="workspace">Here and below: the workspace of the folder; null for the active one.</param>
    CustomFolder Create(CustomFolder parent, string name, Workspace workspace = null);

    /// <summary>
    /// Adds a copy of a <see cref="FolderSnapshot"/> below <paramref name="parent"/>, or at the top
    /// level when it is null (issue #535). The copy gets fresh ids, its layouts are fitted to this
    /// device, and links to folders this workspace does not have are removed.
    /// </summary>
    /// <param name="map">Old → new id of the pasted folders, for re-pointing a pasted button.</param>
    /// <returns>The new folder, or null when nothing was pasted.</returns>
    CustomFolder Paste(CustomFolder parent, string folderJson, out IReadOnlyDictionary<Guid, Guid> map);

    /// <summary>
    /// Adds a folder built elsewhere, such as a converted workspace (issue #606), at the top level of
    /// the active workspace. Links to folders this workspace does not have are removed.
    /// </summary>
    void AddTopLevel(CustomFolder folder);

    void Rename(CustomFolder folder, string name, Workspace workspace = null);

    FolderDeleteImpact GetDeleteImpact(CustomFolder folder);

    /// <summary>Removes the folder and its subtree, clears every link to them and closes them if open.</summary>
    Task Delete(CustomFolder folder, Workspace workspace = null);

    /// <summary>True when <paramref name="folder"/> may be moved below <paramref name="newParent"/> (null = top level).</summary>
    bool CanMove(CustomFolder folder, CustomFolder newParent, Workspace workspace = null);

    /// <summary>Moves the folder below <paramref name="newParent"/> at <paramref name="index"/> (clamped).</summary>
    bool Move(CustomFolder folder, CustomFolder newParent, int index, Workspace workspace = null);

    /// <summary>
    /// True when a button of the layout currently shown may open <paramref name="folderId"/>: the
    /// folder exists and is neither the open folder nor one it was opened from.
    /// </summary>
    /// <param name="anyWorkspace">Also allows a folder of a workspace that is not shown, for an edit in there.</param>
    bool CanLink(Guid folderId, bool anyWorkspace = false);
}

public sealed class CustomFolderService(LoupedeckConfig config, IPageManager pageManager, IDeviceService deviceService) : ICustomFolderService
{
    public event Action StructureChanged;

    public CustomFolder Create(CustomFolder parent, string name, Workspace workspace = null)
    {
        workspace ??= config.ActiveWorkspace;
        if (workspace == null) return null;

        var target = parent == null ? workspace.Folders : parent.Children;
        if (target == null) return null;

        CustomFolder folder = new() { Name = name?.Trim() ?? string.Empty };
        target.Add(folder);
        StructureChanged?.Invoke();
        return folder;
    }

    public CustomFolder Paste(CustomFolder parent, string folderJson, out IReadOnlyDictionary<Guid, Guid> map)
    {
        map = new Dictionary<Guid, Guid>();
        Workspace workspace = config.ActiveWorkspace;
        var target = parent == null ? workspace?.Folders : parent.Children;
        if (target == null) return null;

        CustomFolder folder;
        try
        {
            folder = FolderSnapshot.Instantiate(folderJson, out map);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[CustomFolderService] Paste failed, the folder snapshot could not be read: {ex}");
            return null;
        }

        if (folder == null) return null;

        // Pad each layout to this device's grid. Keys beyond it stay in the model, so nothing the
        // source device had is lost; the Back tile is placed when the folder opens.
        foreach (CustomFolder copy in folder.SelfAndDescendants())
        foreach (TouchButtonPage layout in copy.Pages())
            PortablePayloadNormalizer.Normalize(layout, deviceService.TouchButtonCount);

        target.Add(folder);

        // A link to a folder outside the copied tree only works when this workspace has that folder.
        FolderReferenceCleaner.CleanDangling(workspace, config.SimpleButtons);

        StructureChanged?.Invoke();
        return folder;
    }

    public void AddTopLevel(CustomFolder folder)
    {
        Workspace workspace = config.ActiveWorkspace;
        if (workspace?.Folders == null || folder == null) return;

        workspace.Folders.Add(folder);
        FolderReferenceCleaner.CleanDangling(workspace, config.SimpleButtons);
        StructureChanged?.Invoke();
    }

    public void Rename(CustomFolder folder, string name, Workspace workspace = null)
    {
        if (folder == null) return;

        string oldName = folder.Name;
        string newName = name?.Trim() ?? string.Empty;
        if (oldName == newName) return;

        folder.Name = newName;

        // Folder buttons carry the name as a text layer. Follow the rename where that text still
        // is the old name; a label the user rewrote is theirs and stays.
        workspace ??= config.ActiveWorkspace;
        foreach (TouchButtonPage layout in workspace?.EnumerateTouchLayouts() ?? [])
        foreach (TouchButton button in layout.AllKeys())
        foreach (ButtonState state in button.States ?? [])
        {
            if (state == null || !FolderCommand.ReferencedFolders(state.Command).Contains(folder.Id)) continue;
            foreach (Models.Layers.TextLayer text in state.Layers?.OfType<Models.Layers.TextLayer>() ?? [])
                if (text.Text == oldName)
                    text.Text = newName;
        }

        StructureChanged?.Invoke();
    }

    public FolderDeleteImpact GetDeleteImpact(CustomFolder folder)
    {
        if (folder == null) return new FolderDeleteImpact(0, false, 0);

        List<CustomFolder> removed = [.. folder.SelfAndDescendants()];
        HashSet<Guid> ids = [.. removed.Select(static f => f.Id)];

        bool hasContent = folder.Children is { Count: > 0 } ||
                          removed.Any(f => f.Pages().Any(p => p.ParkedKeys.Count > 0 ||
                              p.TouchButtons.Any(b => b != null && !b.IsFolderNavTile && !ButtonSnapshot.IsEmpty(b))));

        int links = 0;
        Workspace workspace = config.ActiveWorkspace;
        HashSet<TouchButtonPage> removedLayouts = [.. removed.SelectMany(static f => f.Pages())];
        foreach (TouchButtonPage layout in workspace?.EnumerateTouchLayouts() ?? [])
        {
            if (removedLayouts.Contains(layout)) continue;
            links += layout.AllKeys().Count(b => b.States?.Any(s => FolderCommand.ReferencedFolders(s?.Command).Any(ids.Contains)) == true);
        }

        links += config.SimpleButtons?.Count(b => b?.States?.Any(s => FolderCommand.ReferencedFolders(s?.Command).Any(ids.Contains)) == true) ?? 0;

        return new FolderDeleteImpact(removed.Count - 1, hasContent, links);
    }

    public async Task Delete(CustomFolder folder, Workspace workspace = null)
    {
        workspace ??= config.ActiveWorkspace;
        var siblings = FolderTree.SiblingsOf(workspace, folder);
        if (siblings == null) return;

        HashSet<Guid> ids = [.. folder.SelfAndDescendants().Select(static f => f.Id)];

        // Leave the removed folders first, so the grid never shows a layout that is gone.
        int keep = workspace.FolderPath.TakeWhile(f => !ids.Contains(f.Id)).Count();
        if (keep < workspace.FolderPath.Count && ReferenceEquals(workspace, config.ActiveWorkspace))
            await pageManager.NavigateFolderDepth(keep);

        siblings.Remove(folder);
        FolderReferenceCleaner.Clean(workspace, ids, config.Profiles.FirstOrDefault(p => p.Workspaces.Contains(workspace))?.SimpleButtons);
        StructureChanged?.Invoke();
    }

    public bool CanMove(CustomFolder folder, CustomFolder newParent, Workspace workspace = null)
    {
        workspace ??= config.ActiveWorkspace;
        if (folder == null || FolderTree.SiblingsOf(workspace, folder) == null) return false;
        return newParent == null || (!FolderTree.IsSelfOrDescendant(folder, newParent) &&
                                     FolderTree.SiblingsOf(workspace, newParent) != null);
    }

    public bool Move(CustomFolder folder, CustomFolder newParent, int index, Workspace workspace = null)
    {
        workspace ??= config.ActiveWorkspace;
        if (!CanMove(folder, newParent, workspace)) return false;

        var source = FolderTree.SiblingsOf(workspace, folder);
        var target = newParent == null ? workspace.Folders : newParent.Children;

        int oldIndex = source.IndexOf(folder);
        if (ReferenceEquals(source, target))
        {
            // Removing first shifts every later position down by one.
            int adjusted = Math.Clamp(index > oldIndex ? index - 1 : index, 0, target.Count - 1);
            if (adjusted == oldIndex) return false;
            target.Move(oldIndex, adjusted);
        }
        else
        {
            source.RemoveAt(oldIndex);
            target.Insert(Math.Clamp(index, 0, target.Count), folder);
        }

        // An open path stays valid: it records how the user got there, and every folder in it still exists.
        StructureChanged?.Invoke();
        return true;
    }

    public bool CanLink(Guid folderId, bool anyWorkspace = false)
    {
        Workspace workspace = config.ActiveWorkspace;
        if (FolderTree.Find(workspace, folderId) == null)
            return anyWorkspace && config.Profiles.SelectMany(static p => p.Workspaces).Any(w => FolderTree.Find(w, folderId) != null);
        return workspace.FolderPath.All(f => f.Id != folderId);
    }
}
