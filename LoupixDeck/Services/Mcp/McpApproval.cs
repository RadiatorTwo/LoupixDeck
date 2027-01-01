using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Services.Commands;
using LoupixDeck.ViewModels;
using LoupixDeck.Views;

namespace LoupixDeck.Services.Mcp;

/// <summary>What the user can allow for a while, so that its questions are not asked one by one.</summary>
public enum McpPause
{
    /// <summary>The question is always asked.</summary>
    None,

    /// <summary>Assigning guarded commands and saving macros.</summary>
    Assignments,

    /// <summary>Pressing controls. Kept apart from <see cref="Assignments"/>: allowing one does not allow the other.</summary>
    Presses
}

/// <summary>How a question ended.</summary>
public enum McpAnswer
{
    Denied,

    /// <summary>The user read the question and allowed it.</summary>
    Allowed,

    /// <summary>A pause allowed it. The user has not seen what was asked.</summary>
    AllowedByPause
}

/// <summary>Asks the user before an agent does something that needs their approval.</summary>
public interface IMcpApproval
{
    /// <summary>Call on the UI thread.</summary>
    /// <param name="pause">The pause that answers the question. The question also offers to start it.</param>
    /// <param name="cancellation">Closes the question. The answer no longer counts then, and this throws.</param>
    Task<McpAnswer> AskAsync(string title, string message, McpPause pause = McpPause.None, CancellationToken cancellation = default);

    /// <summary>Until when the questions of <paramref name="pause"/> are answered with yes on their own; null when the user is asked.</summary>
    DateTimeOffset? PausedUntil(McpPause pause);

    /// <summary>Asks again from now on.</summary>
    void EndPause(McpPause pause);

    /// <summary>A pause began or was ended. Raised on any thread.</summary>
    event Action PauseChanged;
}

/// <inheritdoc cref="IMcpApproval"/>
public sealed class McpApproval : IMcpApproval
{
    /// <summary>The pauses the question offers, in minutes.</summary>
    private static readonly int[] Pauses = [10, 60];

    /// <summary>Nobody at the computer means no.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    /// <summary>How long the buttons ignore input after the question appears.</summary>
    private static readonly TimeSpan ArmingDelay = TimeSpan.FromSeconds(1.5);

    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly DateTimeOffset?[] _pausedUntil = new DateTimeOffset?[Enum.GetValues<McpPause>().Length];

    public DateTimeOffset? PausedUntil(McpPause pause) =>
        _pausedUntil[(int)pause] is { } until && until > DateTimeOffset.UtcNow ? until : null;

    public event Action PauseChanged;

    public void Pause(McpPause pause, TimeSpan duration) => SetPause(pause, DateTimeOffset.UtcNow + duration);

    public void EndPause(McpPause pause) => SetPause(pause, null);

    private void SetPause(McpPause pause, DateTimeOffset? until)
    {
        // Nothing pauses the questions that are always asked.
        if (pause == McpPause.None)
            return;

        _pausedUntil[(int)pause] = until;
        PauseChanged?.Invoke();
    }

    public async Task<McpAnswer> AskAsync(string title, string message, McpPause pause = McpPause.None, CancellationToken cancellation = default)
    {
        await _oneAtATime.WaitAsync(cancellation);
        try
        {
            // Only now: the question before this one may have started the pause.
            if (PausedUntil(pause) != null)
                return McpAnswer.AllowedByPause;

            ConfirmDialogViewModel question = new();
            question.Configure(message, title, Loc.Tr("Mcp_ApprovalAllow"), Loc.Tr("Mcp_ApprovalDeny"),
                alternatives: pause != McpPause.None ? [.. Pauses.Select(static m => Loc.Tr("Mcp_ApprovalPause", m))] : null);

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
            using CancellationTokenRegistration revoked = cancellation.Register(() => Dispatcher.UIThread.Post(window.Close));
            DialogResult result = await question.DialogResult.Task;
            // A click may have come just before the window closed.
            cancellation.ThrowIfCancellationRequested();
            if (result.IsConfirmed && question.ChosenAlternative >= 0)
                Pause(pause, TimeSpan.FromMinutes(Pauses[question.ChosenAlternative]));
            return result.IsConfirmed ? McpAnswer.Allowed : McpAnswer.Denied;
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
    /// <summary>Lines of a whole question that fit the dialog on a small screen.</summary>
    public const int MaxLines = 28;

    /// <summary>Narrow characters that surely fit on one line of the dialog.</summary>
    public const int LineLength = 45;

    /// <summary>Not offered to agents, but one the user assigned can be edited: it opens any file or address.</summary>
    private const string PlayVideo = "System.PlayVideo";

    /// <summary>The groups of the commands that start programs, type or run macros.</summary>
    private static readonly HashSet<string> Groups = new(StringComparer.Ordinal) { "Shell", "Macros", "User Macros" };

    /// <summary>True for a command of these groups, and for an unknown name: the command service runs
    /// that through the shell.</summary>
    public static bool Contains(ICommandRegistry registry, string commandName) =>
        registry.Get(commandName)?.Info is not { } info || commandName == PlayVideo || Groups.Contains(info.Group ?? string.Empty);

    /// <summary>A line break inside a value could pass for text of the question itself.</summary>
    public static string OnOneLine(string text) => text.ReplaceLineEndings(" ↵ ");

    /// <summary>False when a name or value has characters that are invisible, break the line or reorder the text.</summary>
    public static bool IsPlain(string text) =>
        text.EnumerateRunes().All(static r => Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control
            or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));

    /// <summary>False when the dialog could not show the whole question. Capitals and other scripts take up to twice the room.</summary>
    public static bool Fits(string message) =>
        message.Split('\n').Sum(static l => 1 + (l.Sum(static c => c > '\u024F' || char.IsUpper(c) ? 2 : 1) / LineLength)) <= MaxLines;
}
