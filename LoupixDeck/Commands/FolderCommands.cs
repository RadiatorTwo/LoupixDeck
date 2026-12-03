using Avalonia.Threading;
using LoupixDeck.Commands.Base;
using LoupixDeck.Services;
using LoupixDeck.Services.FolderNavigation;
using LoupixDeck.Services.Folders;

namespace LoupixDeck.Commands;

// ── Custom folders (issue #249) ──────────────────────────────────────────────────────
// Folder navigation changes bound editor state, so every command marshals onto the UI thread.

[Command(FolderCommand.OpenName, "Open Folder", "Folders",
    parameterTemplate: "({Folder})",
    parameterNames: ["Folder"],
    parameterTypes: [typeof(string)],
    Hidden = true,
    Description = "Open a folder of the active workspace")]
public class OpenFolderCommand(IPageManager pageManager) : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        if (parameters.Length != 1 || !Guid.TryParse(parameters[0], out var id))
        {
            Console.WriteLine($"Usage: {FolderCommand.OpenName}(folderId)");
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(() => pageManager.OpenFolder(id, FolderOpenMode.Push));
    }
}

[Command(FolderCommand.BackName, "Folder Back", "Folders",
    Description = "Close the innermost open folder")]
public class FolderBackCommand(IPageManager pageManager, IFolderNavigationService folderNav) : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        if (parameters.Length != 0)
        {
            Console.WriteLine("Invalid Parameter count");
            return Task.CompletedTask;
        }

        // A plugin folder (such as a device picker) is drawn over the page and any custom folder,
        // so it is the innermost one; its back key does the same.
        return Dispatcher.UIThread.InvokeAsync(() =>
            folderNav.IsActive ? folderNav.NavigateBack() : pageManager.FolderBack());
    }
}

[Command(FolderCommand.CloseName, "Close All Folders", "Folders",
    Description = "Close every open folder and return to the page")]
public class CloseFoldersCommand(IPageManager pageManager, IFolderNavigationService folderNav) : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        if (parameters.Length != 0)
        {
            Console.WriteLine("Invalid Parameter count");
            return Task.CompletedTask;
        }

        // Custom folders first, as Go to Home Workspace does: closing them also closes a plugin folder
        // open on top of one, onto the page rather than onto the custom folder.
        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            await pageManager.CloseFolders();
            if (folderNav.IsActive)
                await folderNav.ExitAll();
        });
    }
}
