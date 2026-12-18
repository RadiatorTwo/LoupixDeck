using LoupixDeck.Models;
using LoupixDeck.Services.FolderNavigation;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// Fits a config to the shape of its remote deck. A key keeps its row and column; one without a cell in
/// the new grid is parked in its page and returns when the grid has that cell again. Surplus keys, which an
/// import from a larger device leaves behind those of the grid, fill the cells that stay free.
/// </summary>
public static class ShapeFitter
{
    public static void Fit(LoupedeckConfig config, RemoteDeckShape shape)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(shape);

        // Configs from before the shape could be chosen do not name their grid.
        int oldColumns = Math.Max(config.GridColumns ?? RemoteDeckShape.Default.Columns, 1);
        int oldRows = config.GridRows ?? RemoteDeckShape.Default.Rows;
        bool gridChanged = oldColumns != shape.Columns || oldRows != shape.Rows;
        FolderGrid grid = FolderGrid.From(shape.Geometry);

        foreach (Workspace workspace in AllProfiles(config).SelectMany(static p => p?.Workspaces ?? []).Where(static w => w != null))
        {
            foreach (RotaryButtonPage page in workspace.RotaryButtonPages ?? [])
                PadDials(page, shape.Dials);

            if (gridChanged)
                FitKeys(workspace, oldColumns, oldRows, grid);
        }

        config.GridColumns = shape.Columns;
        config.GridRows = shape.Rows;
    }

    private static IEnumerable<Profile> AllProfiles(LoupedeckConfig config) =>
    [
        .. config.Profiles ?? [],
        .. config.CompanionLink?.OwnProfiles ?? [],
        .. config.ParkedCompanionProfiles?.Profiles ?? []
    ];

    private static void FitKeys(Workspace workspace, int oldColumns, int oldRows, FolderGrid grid)
    {
        foreach (TouchButtonPage page in workspace.TouchButtonPages ?? [])
            FitKeys(page, oldColumns, oldRows, grid, []);

        // The folders of a mirror are copies of the master's and are made anew from those.
        foreach (CustomFolder folder in workspace.EnumerateFolders().Where(static f => !f.IsMirror))
        {
            TouchButtonPage[] pages = [.. folder.Pages()];
            for (int i = 0; i < pages.Length; i++)
                FitKeys(pages[i], oldColumns, oldRows, grid, i < pages.Length - 1 ? [grid.BackSlotIndex, grid.NextSlotIndex] : [grid.BackSlotIndex]);
        }
    }

    /// <param name="page">The page to rearrange.</param>
    /// <param name="oldColumns">The columns its keys are counted by.</param>
    /// <param name="oldRows">The rows that had cells. Keys in further rows are surplus.</param>
    /// <param name="grid">The new grid.</param>
    /// <param name="covered">The cells with a navigation tile. A key there would move when its folder opens.</param>
    private static void FitKeys(TouchButtonPage page, int oldColumns, int oldRows, FolderGrid grid, int[] covered)
    {
        if (page == null)
            return;

        ParkedKey[] onPage = [.. page.TouchButtons.Select((key, i) => new ParkedKey { Row = i / oldColumns, Column = i % oldColumns, Button = key })];

        // The keys of the page come first, so a parked one never takes the place of a key in use.
        IEnumerable<ParkedKey> keys = onPage.Where(key => key.Row < oldRows).Concat(page.ParkedKeys).Where(IsUsed);

        TouchButton[] cells = new TouchButton[grid.GridSlots];
        List<ParkedKey> parked = [];
        foreach (ParkedKey key in keys)
        {
            int index = CellOf(key, grid);
            if (IsFree(index))
                cells[index] = key.Button;
            else
                parked.Add(key);
        }

        // A surplus key had no cell to return to, so any will do: the place where the editor showed it, the
        // one with its number, or the first free one. Without any, it stays surplus.
        List<TouchButton> surplus = [];
        foreach (ParkedKey key in onPage.Where(key => key.Row >= oldRows).Where(IsUsed))
        {
            int index = CellOf(key, grid);
            if (!IsFree(index))
                index = (key.Row * oldColumns) + key.Column;
            if (!IsFree(index))
                index = Enumerable.Range(0, cells.Length).FirstOrDefault(IsFree, -1);
            if (index >= 0)
                cells[index] = key.Button;
            else
                surplus.Add(key.Button);
        }

        page.TouchButtons.Clear();
        foreach (TouchButton key in cells.Concat(surplus))
        {
            int index = page.TouchButtons.Count;
            if (key != null)
                key.Index = index;
            page.TouchButtons.Add(key ?? new TouchButton(index));
        }

        page.ParkedKeys = parked;

        bool IsFree(int index) => index >= 0 && index < cells.Length && cells[index] == null && !covered.Contains(index);
    }

    private static bool IsUsed(ParkedKey key) => key?.Button != null && !ButtonSnapshot.IsEmpty(key.Button);

    /// <summary>The cell at the row and column of a key, or -1 when the grid has none there.</summary>
    private static int CellOf(ParkedKey key, FolderGrid grid) =>
        key.Row >= 0 && key.Row < grid.Rows && key.Column >= 0 && key.Column < grid.Columns
            ? (key.Row * grid.Columns) + key.Column
            : -1;

    /// <summary>Dials beyond those of the deck stay in the page, they are only not shown.</summary>
    private static void PadDials(RotaryButtonPage page, int dials)
    {
        if (page?.RotaryButtons == null)
            return;

        while (page.RotaryButtons.Count < dials)
            page.RotaryButtons.Add(new RotaryButton(page.RotaryButtons.Count, string.Empty, string.Empty));
    }
}
