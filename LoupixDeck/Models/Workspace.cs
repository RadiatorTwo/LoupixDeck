using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;

namespace LoupixDeck.Models;

/// <summary>
/// A workspace groups the actual touch and rotary layouts (pages) for one area of a
/// <see cref="Profile"/> (issue #132). The page collections and their active-page
/// projections used to live directly on <see cref="LoupedeckConfig"/>; they were moved
/// here unchanged so that each profile can hold several independent workspaces. The old
/// root-level properties on <see cref="LoupedeckConfig"/> now forward to the active
/// workspace, so existing bindings and callers keep working.
/// </summary>
public partial class Workspace : ObservableObject
{
    public Workspace()
    {
        // The four page collections need setter-driven CollectionChanged wiring, so they
        // MUST be assigned via the generated setters (an inline `= new()` writes straight
        // to the backing field and skips the On…Changed hook). See the same gotcha
        // documented in LoupedeckConfig's constructor (bugs #775/#777).
        RotaryButtonPages = new();
        LeftRotaryButtonPages = new();
        RightRotaryButtonPages = new();
        TouchButtonPages = new();
        Folders = new();
        WheelPages = new();
    }

    /// <summary>Stable identity used by commands and context rules to target this workspace.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>User-assigned workspace name (e.g. "Scenes", "Audio Mixer").</summary>
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    /// <summary>
    /// Touch page to activate when this workspace becomes active. Per-workspace since #132
    /// (previously a single device-wide <c>StartupTouchPageIndex</c>).
    /// </summary>
    public int StartupTouchPageIndex { get; set; }

    // --- Shared / legacy rotary pages (devices without side strips) -----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RotaryPageLabel))]
    public partial ObservableCollection<RotaryButtonPage> RotaryButtonPages { get; set; }

    partial void OnRotaryButtonPagesChanging(ObservableCollection<RotaryButtonPage> value) => RotaryButtonPages?.CollectionChanged -= OnRotaryPagesChanged;
    partial void OnRotaryButtonPagesChanged(ObservableCollection<RotaryButtonPage> value) => RotaryButtonPages?.CollectionChanged += OnRotaryPagesChanged;
    private void OnRotaryPagesChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        // Deleting a non-last page leaves CurrentRotaryPageIndex unchanged, so the
        // index-driven [NotifyPropertyChangedFor] never fires even though the page
        // at that index is now a different object. Re-evaluate the projection here.
        OnPropertyChanged(nameof(RotaryPageLabel));
        OnPropertyChanged(nameof(CurrentRotaryButtonPage));
    }

    [ObservableProperty]
    [JsonIgnore]
    [NotifyPropertyChangedFor(nameof(CurrentRotaryButtonPage))]
    [NotifyPropertyChangedFor(nameof(RotaryPageLabel))]
    public partial int CurrentRotaryPageIndex { get; set; } = -1;

    [JsonIgnore]
    public RotaryButtonPage CurrentRotaryButtonPage =>
        (RotaryButtonPages != null &&
         CurrentRotaryPageIndex >= 0 &&
         CurrentRotaryPageIndex < RotaryButtonPages.Count)
            ? RotaryButtonPages[CurrentRotaryPageIndex]
            : null;

    /// <summary>"current / total" label for the rotary pager (1-based).</summary>
    [JsonIgnore]
    public string RotaryPageLabel =>
        RotaryButtonPages is { Count: > 0 }
            ? $"{Math.Clamp(CurrentRotaryPageIndex + 1, 1, RotaryButtonPages.Count)} / {RotaryButtonPages.Count}"
            : "0 / 0";

    // --- Independent left/right rotary pages (devices with side strips) -------
    // Devices with side strips (Razer Stream Controller) page each dial column on
    // its own: LeftRotaryButtonPages / RightRotaryButtonPages each hold that side's
    // knobs (3 on the Razer, re-indexed 0-based per side). Devices without side
    // strips (Live S) leave these empty and keep using RotaryButtonPages (Both).

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LeftRotaryPageLabel))]
    public partial ObservableCollection<RotaryButtonPage> LeftRotaryButtonPages { get; set; }

    partial void OnLeftRotaryButtonPagesChanging(ObservableCollection<RotaryButtonPage> value) => LeftRotaryButtonPages?.CollectionChanged -= OnLeftRotaryPagesChanged;
    partial void OnLeftRotaryButtonPagesChanged(ObservableCollection<RotaryButtonPage> value) => LeftRotaryButtonPages?.CollectionChanged += OnLeftRotaryPagesChanged;
    private void OnLeftRotaryPagesChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(LeftRotaryPageLabel));
        OnPropertyChanged(nameof(CurrentLeftRotaryButtonPage));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RightRotaryPageLabel))]
    public partial ObservableCollection<RotaryButtonPage> RightRotaryButtonPages { get; set; }

    partial void OnRightRotaryButtonPagesChanging(ObservableCollection<RotaryButtonPage> value) => RightRotaryButtonPages?.CollectionChanged -= OnRightRotaryPagesChanged;
    partial void OnRightRotaryButtonPagesChanged(ObservableCollection<RotaryButtonPage> value) => RightRotaryButtonPages?.CollectionChanged += OnRightRotaryPagesChanged;
    private void OnRightRotaryPagesChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(RightRotaryPageLabel));
        OnPropertyChanged(nameof(CurrentRightRotaryButtonPage));
    }

    [ObservableProperty]
    [JsonIgnore]
    [NotifyPropertyChangedFor(nameof(CurrentLeftRotaryButtonPage))]
    [NotifyPropertyChangedFor(nameof(LeftRotaryPageLabel))]
    public partial int CurrentLeftRotaryPageIndex { get; set; } = -1;

    [ObservableProperty]
    [JsonIgnore]
    [NotifyPropertyChangedFor(nameof(CurrentRightRotaryButtonPage))]
    [NotifyPropertyChangedFor(nameof(RightRotaryPageLabel))]
    public partial int CurrentRightRotaryPageIndex { get; set; } = -1;

    [JsonIgnore]
    public RotaryButtonPage CurrentLeftRotaryButtonPage =>
        (LeftRotaryButtonPages != null &&
         CurrentLeftRotaryPageIndex >= 0 &&
         CurrentLeftRotaryPageIndex < LeftRotaryButtonPages.Count)
            ? LeftRotaryButtonPages[CurrentLeftRotaryPageIndex]
            : null;

    [JsonIgnore]
    public RotaryButtonPage CurrentRightRotaryButtonPage =>
        (RightRotaryButtonPages != null &&
         CurrentRightRotaryPageIndex >= 0 &&
         CurrentRightRotaryPageIndex < RightRotaryButtonPages.Count)
            ? RightRotaryButtonPages[CurrentRightRotaryPageIndex]
            : null;

    /// <summary>"current / total" label for the left rotary pager (1-based).</summary>
    [JsonIgnore]
    public string LeftRotaryPageLabel =>
        LeftRotaryButtonPages is { Count: > 0 }
            ? $"{Math.Clamp(CurrentLeftRotaryPageIndex + 1, 1, LeftRotaryButtonPages.Count)} / {LeftRotaryButtonPages.Count}"
            : "0 / 0";

    /// <summary>"current / total" label for the right rotary pager (1-based).</summary>
    [JsonIgnore]
    public string RightRotaryPageLabel =>
        RightRotaryButtonPages is { Count: > 0 }
            ? $"{Math.Clamp(CurrentRightRotaryPageIndex + 1, 1, RightRotaryButtonPages.Count)} / {RightRotaryButtonPages.Count}"
            : "0 / 0";

    // Strip rendering mode is per rotary page (see RotaryButtonPage.StripMode), not
    // global per side — each page on a column can independently be Segmented/FreeDraw.

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TouchPageLabel))]
    public partial ObservableCollection<TouchButtonPage> TouchButtonPages { get; set; }

    partial void OnTouchButtonPagesChanging(ObservableCollection<TouchButtonPage> value) => TouchButtonPages?.CollectionChanged -= OnTouchPagesChanged;
    partial void OnTouchButtonPagesChanged(ObservableCollection<TouchButtonPage> value) => TouchButtonPages?.CollectionChanged += OnTouchPagesChanged;
    private void OnTouchPagesChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(TouchPageLabel));
        OnPropertyChanged(nameof(CurrentTouchButtonPage));
    }

    [ObservableProperty]
    [JsonIgnore]
    [NotifyPropertyChangedFor(nameof(CurrentTouchButtonPage))]
    [NotifyPropertyChangedFor(nameof(TouchPageLabel))]
    public partial int CurrentTouchPageIndex { get; set; } = -1;

    /// <summary>
    /// The touch layout currently shown: the open folder's layout while a folder is open,
    /// otherwise the current page. Every renderer and editor binding reads this, so opening a
    /// folder swaps the grid everywhere without them knowing about folders.
    /// </summary>
    [JsonIgnore]
    public TouchButtonPage CurrentTouchButtonPage =>
        OpenFolder?.CurrentLayout ?? CurrentPageLayout;

    /// <summary>The current page, ignoring any open folder.</summary>
    [JsonIgnore]
    public TouchButtonPage CurrentPageLayout =>
        (TouchButtonPages != null &&
         CurrentTouchPageIndex >= 0 &&
         CurrentTouchPageIndex < TouchButtonPages.Count)
            ? TouchButtonPages[CurrentTouchPageIndex]
            : null;

    // --- CT centre wheel pages (issue #744) ------------------------------------

    /// <summary>
    /// Whether the CT centre wheel has pages of its own (<see cref="WheelPages"/>) instead of the
    /// wheel modes of each touch page. Off when absent, so a file written before this existed keeps
    /// its wheel on the touch pages; workspaces created since start with it on.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentWheelHost))]
    public partial bool IndependentWheelPages { get; set; }

    public bool ShouldSerializeIndependentWheelPages() => IndependentWheelPages;

    /// <summary>
    /// Whether the CT centre wheel shows the background of the touch page on screen, inherited
    /// one included, instead of the backgrounds of its own wheel modes (issue #760). Off when
    /// absent, so a file written before this existed keeps its wheel backgrounds; workspaces
    /// created since start with it on.
    /// </summary>
    [ObservableProperty]
    public partial bool WheelFollowsTouchBackground { get; set; }

    public bool ShouldSerializeWheelFollowsTouchBackground() => WheelFollowsTouchBackground;

    /// <summary>
    /// The wheel's own pages, used while <see cref="IndependentWheelPages"/> is on. Kept when the
    /// switch goes off, so switching back restores them.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentWheelHost))]
    public partial WheelPageSet WheelPages { get; set; }

    partial void OnWheelPagesChanged(WheelPageSet value)
    {
        // A file without the set (or with null) still gets one.
        if (value == null) WheelPages = new();
    }

    // Written while in use or holding something, so an untouched set adds nothing to the file.
    public bool ShouldSerializeWheelPages() =>
        IndependentWheelPages || WheelPages.WheelModes.Count > 1 || !Services.ButtonSnapshot.IsEmpty(WheelPages.Wheel);

    /// <summary>
    /// Owner of the CT centre wheel's pages: the workspace's own <see cref="WheelPages"/>, or the
    /// touch layout on screen, so the wheel follows the touch pages.
    /// </summary>
    [JsonIgnore]
    public IWheelModeHost CurrentWheelHost => IndependentWheelPages ? WheelPages : CurrentTouchButtonPage;

    /// <inheritdoc/>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        // The wheel host is derived from the touch layout; every path that moves the layout
        // (page index, folder open/close, page list edits) ends in this notification.
        if (e.PropertyName == nameof(CurrentTouchButtonPage) && !IndependentWheelPages)
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(CurrentWheelHost)));
    }

    /// <summary>"current / total" label for the touch pager (1-based).</summary>
    [JsonIgnore]
    public string TouchPageLabel =>
        TouchButtonPages is { Count: > 0 }
            ? $"{Math.Clamp(CurrentTouchPageIndex + 1, 1, TouchButtonPages.Count)} / {TouchButtonPages.Count}"
            : "0 / 0";

    // --- Custom folders (issue #249) -----------------------------------------

    /// <summary>Top-level user folders of this workspace. Omitted from the file while empty.</summary>
    [ObservableProperty]
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public partial ObservableCollection<CustomFolder> Folders { get; set; }

    public bool ShouldSerializeFolders() => Folders is { Count: > 0 };

    /// <summary>
    /// Whether keys opening a custom folder carry the small folder badge. Saved with the folders,
    /// and only when switched off, so files written before this existed keep showing the badge.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowFolderBadges { get; set; } = true;

    public bool ShouldSerializeShowFolderBadges() => !ShowFolderBadges;

    /// <summary>
    /// The folders opened from the current page, outermost first. Runtime only: a launch or a
    /// workspace switch always starts on a page. Replaced as a whole, never mutated, so the
    /// device read thread can read it without a lock.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<CustomFolder> FolderPath { get; private set; } = [];

    /// <summary>The innermost open folder, or null when a page is shown.</summary>
    [JsonIgnore]
    public CustomFolder OpenFolder => FolderPath.Count > 0 ? FolderPath[^1] : null;

    [JsonIgnore]
    public bool IsFolderOpen => FolderPath.Count > 0;

    /// <summary>"current / total" label for the pager of the open folder (1-based, issue #603).</summary>
    [JsonIgnore]
    public string FolderPageLabel =>
        OpenFolder is { } folder
            ? $"{Math.Clamp(folder.CurrentPageIndex + 1, 1, folder.PageCount)} / {folder.PageCount}"
            : "0 / 0";

    /// <summary>Refreshes the projections of the open folder's page after it changed.</summary>
    public void NotifyFolderPageChanged()
    {
        OnPropertyChanged(nameof(CurrentTouchButtonPage));
        OnPropertyChanged(nameof(FolderPageLabel));
    }

    /// <summary>Replaces the open-folder path and refreshes every projection that depends on it.</summary>
    public void SetFolderPath(IReadOnlyList<CustomFolder> path)
    {
        IReadOnlyList<CustomFolder> next = path is { Count: > 0 } ? path.ToArray() : [];
        if (FolderPath.Count == 0 && next.Count == 0) return;

        FolderPath = next;
        OnPropertyChanged(nameof(FolderPath));
        OnPropertyChanged(nameof(OpenFolder));
        OnPropertyChanged(nameof(IsFolderOpen));
        OnPropertyChanged(nameof(CurrentTouchButtonPage));
        OnPropertyChanged(nameof(FolderPageLabel));
    }

    /// <summary>Every folder of this workspace, depth first.</summary>
    public IEnumerable<CustomFolder> EnumerateFolders()
        => (Folders ?? []).Where(static f => f != null).SelectMany(static f => f.SelfAndDescendants());

    /// <summary>Every touch layout of this workspace: its pages, then every folder layout that exists.</summary>
    public IEnumerable<TouchButtonPage> EnumerateTouchLayouts()
    {
        foreach (TouchButtonPage page in TouchButtonPages ?? [])
            if (page != null)
                yield return page;

        foreach (CustomFolder folder in EnumerateFolders())
        foreach (TouchButtonPage layout in folder.Pages())
            yield return layout;
    }
}
