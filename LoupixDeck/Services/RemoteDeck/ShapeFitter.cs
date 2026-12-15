using LoupixDeck.Models;
using LoupixDeck.Services.FolderNavigation;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// Fits a config to the shape of its remote deck. A key keeps its row and column; one without a cell in
/// the new grid is parked in its page and returns when the grid has that cell again.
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
                FitKeys(workspace, oldColumns, grid);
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

    private static void FitKeys(Workspace workspace, int oldColumns, FolderGrid grid)
    {
        foreach (TouchButtonPage page in workspace.TouchButtonPages ?? [])
            FitKeys(page, oldColumns, grid, []);

        // The folders of a mirror are copies of the master's and are made anew from those.
        foreach (CustomFolder folder in workspace.EnumerateFolders().Where(static f => !f.IsMirror))
        {
            TouchButtonPage[] pages = [.. folder.Pages()];
            for (int i = 0; i < pages.Length; i++)
                FitKeys(pages[i], oldColumns, grid, i < pages.Length - 1 ? [grid.BackSlotIndex, grid.NextSlotIndex] : [grid.BackSlotIndex]);
        }
    }

    /// <param name="page">The page to rearrange.</param>
    /// <param name="oldColumns">The columns its keys are counted by.</param>
    /// <param name="grid">The new grid.</param>
    /// <param name="covered">The cells with a navigation tile. A key there would move when its folder opens.</param>
    private static void FitKeys(TouchButtonPage page, int oldColumns, FolderGrid grid, int[] covered)
    {
        if (page == null)
            return;

        // The keys of the page come first, so a parked one never takes the place of a key in use.
        IEnumerable<ParkedKey> keys = page.TouchButtons
            .Select((key, i) => new ParkedKey { Row = i / oldColumns, Column = i % oldColumns, Button = key })
            .Concat(page.ParkedKeys)
            .Where(static key => key?.Button != null && !ButtonSnapshot.IsEmpty(key.Button));

        TouchButton[] cells = new TouchButton[grid.GridSlots];
        List<ParkedKey> parked = [];
        foreach (ParkedKey key in keys)
        {
            int index = (key.Row * grid.Columns) + key.Column;
            bool fits = key.Row >= 0 && key.Row < grid.Rows && key.Column >= 0 && key.Column < grid.Columns;
            if (fits && cells[index] == null && !covered.Contains(index))
            {
                key.Button.Index = index;
                cells[index] = key.Button;
            }
            else
            {
                parked.Add(key);
            }
        }

        page.TouchButtons.Clear();
        for (int i = 0; i < cells.Length; i++)
            page.TouchButtons.Add(cells[i] ?? new TouchButton(i));
        page.ParkedKeys = parked;
    }

    /// <summary>Dials beyond those of the deck stay in the page, they are only not shown.</summary>
    private static void PadDials(RotaryButtonPage page, int dials)
    {
        if (page?.RotaryButtons == null)
            return;

        while (page.RotaryButtons.Count < dials)
            page.RotaryButtons.Add(new RotaryButton(page.RotaryButtons.Count, string.Empty, string.Empty));
    }
}
