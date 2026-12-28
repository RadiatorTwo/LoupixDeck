using System.Globalization;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Services.Commands;
using LoupixDeck.ViewModels;
using LoupixDeck.Views;

namespace LoupixDeck.Services.Mcp;

/// <summary>Asks the user before an agent does something that needs their approval.</summary>
public interface IMcpApproval
{
    /// <summary>True when the user allowed it. Call on the UI thread.</summary>
    Task<bool> AskAsync(string title, string message);
}

/// <inheritdoc cref="IMcpApproval"/>
public sealed class McpApproval : IMcpApproval
{
    /// <summary>Nobody at the computer means no.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    /// <summary>How long the buttons ignore input after the question appears.</summary>
    private static readonly TimeSpan ArmingDelay = TimeSpan.FromSeconds(1.5);

    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public async Task<bool> AskAsync(string title, string message)
    {
        await _oneAtATime.WaitAsync();
        try
        {
            ConfirmDialogViewModel question = new();
            question.Configure(message, title, Loc.Tr("Mcp_ApprovalAllow"), Loc.Tr("Mcp_ApprovalDeny"));

            // No owner: the main window may sit in the tray.
            ConfirmDialog window = new(question)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ShowInTaskbar = true,
                ShowActivated = false,
                Topmost = true
            };

            // The question appears on top of whatever the user is doing. A click or Enter meant for
            // another window must not allow the command, so there is no default button and the
            // buttons start disabled.
            foreach (Button button in window.GetLogicalDescendants().OfType<Button>())
                button.IsDefault = false;
            Control content = (Control)window.Content;
            content.IsEnabled = false;
            using IDisposable arming = DispatcherTimer.RunOnce(() => content.IsEnabled = true, ArmingDelay);
            using IDisposable timeout = DispatcherTimer.RunOnce(window.Close, Timeout);
            window.Show();
            DialogResult result = await question.DialogResult.Task;
            return result.IsConfirmed;
        }
        finally
        {
            _oneAtATime.Release();
        }
    }
}

/// <summary>Which commands an agent may not assign on its own.</summary>
public static class GuardedCommands
{
    public const int MaxLength = 1200;
    public const int MaxLines = 20;

    /// <summary>Characters that surely fit on one line of the dialog.</summary>
    private const int LineLength = 45;

    /// <summary>The groups of the commands that start programs, type or run macros.</summary>
    private static readonly HashSet<string> Groups = new(StringComparer.Ordinal) { "Shell", "Macros", "User Macros" };

    /// <summary>True for a command of these groups, and for an unknown name: the command service runs
    /// that through the shell.</summary>
    public static bool Contains(ICommandRegistry registry, string commandName) =>
        registry.Get(commandName)?.Info is not { } info || Groups.Contains(info.Group ?? string.Empty);

    /// <summary>False when the dialog could not show the whole command as it is: too long, or with
    /// characters that are invisible or reorder the text.</summary>
    public static bool IsShowable(string command) =>
        command.Length <= MaxLength
        && command.Split('\n').Sum(static l => 1 + (l.Length / LineLength)) <= MaxLines
        && command.All(static c => c == '\n' || char.GetUnicodeCategory(c) is not (UnicodeCategory.Control
            or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));
}
