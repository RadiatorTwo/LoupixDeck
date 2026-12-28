using System.Collections.ObjectModel;
using LoupixDeck.Models;
using LoupixDeck.Services.History;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;

namespace LoupixDeck.Services.Mcp;

/// <summary>Which workspace a tool works on. It does not have to be the one the deck shows.</summary>
public sealed partial class DeckTools
{
    private const string WorkspaceHint = "Workspace to use without showing it, as Profile/Workspace, or a profile name for its home " +
                                         "workspace. Omit for the active one.";

    /// <summary>A workspace of a deck. The user may switch while a tool waits, so nothing here is remembered.</summary>
    private sealed record Deck(DeviceHost Host, Profile Profile, Workspace Workspace)
    {
        public bool IsShown => ReferenceEquals(Host.Controller.Config.ActiveWorkspace, Workspace);

        public bool Exists => Host.Controller.Config.Profiles.Contains(Profile) && Profile.Workspaces.Contains(Workspace);

        /// <summary>Goes before a place in a question to the user, who does not see that place on the deck.</summary>
        public string Prefix => IsShown ? string.Empty : $"{Profile.Name} / {Workspace.Name} / ";

        /// <summary>
        /// The page shown, or the one that will be when the workspace is activated. With a folder open it is the
        /// page behind the folder, which is the one the deck takes the wallpaper from.
        /// </summary>
        public TouchButtonPage CurrentPage => IsShown
            ? Workspace.CurrentPageLayout
            : Workspace.TouchButtonPages.ElementAtOrDefault(Workspace.StartupTouchPageIndex) ?? Workspace.TouchButtonPages.FirstOrDefault();

        /// <summary>The layout on the deck: a page of the open folder, or else <see cref="CurrentPage"/>.</summary>
        public TouchButtonPage ShownLayout => IsShown ? Workspace.CurrentTouchButtonPage : CurrentPage;

        public IWheelModeHost WheelHost => Workspace.IndependentWheelPages ? Workspace.WheelPages : ShownLayout;

        public ObservableCollection<RotaryButtonPage> DialPages(RotarySide side) => side switch
        {
            RotarySide.Left => Workspace.LeftRotaryButtonPages,
            RotarySide.Right => Workspace.RightRotaryButtonPages,
            _ => Workspace.RotaryButtonPages
        };

        /// <summary>Activating a workspace starts with its first dial page.</summary>
        public int CurrentDialPage(RotarySide side) => !IsShown ? 0 : side switch
        {
            RotarySide.Left => Workspace.CurrentLeftRotaryPageIndex,
            RotarySide.Right => Workspace.CurrentRightRotaryPageIndex,
            _ => Workspace.CurrentRotaryPageIndex
        };

        /// <summary>The page whose wallpapers are drawn on <paramref name="page"/>.</summary>
        public TouchButtonPage WallpaperPageOf(TouchButtonPage page) =>
            page.HasOwnBackground() || !Host.Controller.Config.InheritWallpaperFromPreviousPage
                ? page
                : TouchButtonPage.FindWallpaperSource(Workspace.TouchButtonPages, Workspace.TouchButtonPages.IndexOf(page)) ?? page;
    }

    private Deck FindDeck(string device, string workspace)
    {
        Deck deck = SearchDeck(device, workspace);
        McpCalls.ReportWorkspace($"{deck.Profile.Name}/{deck.Workspace.Name}{(deck.IsShown ? " (shown)" : " (not shown)")}");
        return deck;
    }

    private Deck SearchDeck(string device, string workspace)
    {
        DeviceHost host = FindDevice(device);
        LoupedeckConfig config = host.Controller.Config;
        if (string.IsNullOrWhiteSpace(workspace))
            return new Deck(host, config.ActiveProfile, config.ActiveWorkspace ?? throw new McpException("The deck is not ready."));

        string wanted = workspace.Trim();
        List<Deck> all = [.. config.Profiles.SelectMany(p => p.Workspaces.Select(w => new Deck(host, p, w)))];
        List<Deck> found = [.. all.Where(d => Same(WithoutSpaces($"{d.Profile.Name}/{d.Workspace.Name}"), WithoutSpaces(wanted)))];
        if (found.Count == 0)
            found = [.. all.Where(d => Same(d.Profile.Name, wanted) && d.Workspace == d.Profile.HomeWorkspace
                                       || d.Profile == config.ActiveProfile && Same(d.Workspace.Name, wanted))];
        return found.Count switch
        {
            1 => found[0],
            0 => throw new McpException($"There is no workspace '{workspace}'. There are: {string.Join(", ", all.Select(static d => $"{d.Profile.Name}/{d.Workspace.Name}"))}."),
            _ => throw new McpException($"'{workspace}' stands for more than one. Use Profile/Workspace, and rename one if both have the same name.")
        };

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static string WithoutSpaces(string text) => text.Replace(" / ", "/");
    }

    private const string ToWorkspaceHint = "Workspace of the keys to change, written like workspace. Omit for the same one. " +
                                           "Page and folder of those keys are then looked up there.";

    /// <summary>The workspace an edit goes to when it reads from <paramref name="deck"/>: that one, unless another is named.</summary>
    private Deck OpenTarget(Deck deck, string device, string toWorkspace)
    {
        if (string.IsNullOrWhiteSpace(toWorkspace))
            return deck;

        Deck other = OpenForEditing(device, toWorkspace);
        if (ReferenceEquals(other.Workspace, deck.Workspace))
            return deck;

        McpCalls.ReportWorkspace($"{deck.Profile.Name}/{deck.Workspace.Name} to {other.Profile.Name}/{other.Workspace.Name}" +
                                 $"{(other.IsShown ? " (shown)" : " (not shown)")}");
        return other;
    }

    /// <summary>Also makes a workspace that is not shown ready for edits and their undo step.</summary>
    private Deck OpenForEditing(string device, string workspace)
    {
        Deck deck = FindDeck(device, workspace);
        EnsureNoDialog();
        if (deck.IsShown)
            return deck;

        // A workspace gets its first pages when it is activated for the first time.
        IPageManager manager = deck.Host.Controller.PageManager;
        if (deck.Workspace.TouchButtonPages.Count == 0)
            AddFirst(deck.Workspace.TouchButtonPages, manager.CreateTouchPage());
        foreach (RotarySide side in SidesOf(deck.Host).Where(s => deck.DialPages(s).Count == 0))
            AddFirst(deck.DialPages(side), manager.CreateRotaryPage(side));
        deck.Host.Provider.GetRequiredService<IWorkspaceHistoryService>().TakeBaseline(deck.Profile, deck.Workspace);
        return deck;

        static void AddFirst<T>(ObservableCollection<T> pages, T page) where T : ButtonPageBase
        {
            page.Page = 1;
            pages.Add(page);
        }
    }
}
