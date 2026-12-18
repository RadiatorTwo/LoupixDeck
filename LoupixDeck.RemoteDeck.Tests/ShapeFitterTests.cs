using LoupixDeck.Models;
using LoupixDeck.Models.Companion;
using LoupixDeck.Services;
using LoupixDeck.Services.FolderNavigation;
using LoupixDeck.Services.Folders;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>What happens to the keys and dials of a config when the grid of its device changes.</summary>
public sealed class ShapeFitterTests
{
    private static RemoteDeckShape Grid(int columns, int rows, int dials = 2) => new(columns, rows, dials);

    private static void SetKey(TouchButtonPage page, int index, string command) =>
        page.TouchButtons[index].Command = command;

    private static string CommandAt(TouchButtonPage page, int index) => page.TouchButtons[index].Command.LegacySource;

    /// <summary>A page with a different command on every key but those in <paramref name="free"/>.</summary>
    private static TouchButtonPage FullPage(string name, int keys = 12, params int[] free)
    {
        TouchButtonPage page = new(keys);
        for (int i = 0; i < keys; i++)
        {
            if (!free.Contains(i))
                SetKey(page, i, $"{name}{i}");
        }

        return page;
    }

    private static LoupedeckConfig ConfigWith(params TouchButtonPage[] pages)
    {
        LoupedeckConfig config = new();
        config.Profiles.Add(ProfileWith(pages));
        return config;
    }

    private static Profile ProfileWith(params TouchButtonPage[] pages)
    {
        Workspace workspace = new();
        foreach (TouchButtonPage page in pages)
            workspace.TouchButtonPages.Add(page);
        Profile profile = new();
        profile.Workspaces.Add(workspace);
        return profile;
    }

    private static LoupedeckConfig Reload(LoupedeckConfig config, out string json)
    {
        using TempDir dir = new();
        ConfigService service = new();
        service.SaveConfig(config, dir.File("config.json"));
        json = File.ReadAllText(dir.File("config.json"));
        return service.LoadConfig<LoupedeckConfig>(dir.File("config.json"));
    }

    private static TouchButtonPage FirstPage(LoupedeckConfig config) => config.Profiles[0].Workspaces[0].TouchButtonPages[0];

    [Fact]
    public void FolderWithOnlyParkedKeysIsNotEmpty()
    {
        LoupedeckConfig config = ConfigWith(new TouchButtonPage(12));
        CustomFolder folder = new() { Name = "Folder", Layout = new TouchButtonPage(12) };
        config.Profiles[0].Workspaces[0].Folders.Add(folder);
        CustomFolderService service = new(config, null, null);
        Assert.False(service.GetDeleteImpact(folder).HasContent);

        TouchButton key = new(3) { Command = "test" };
        folder.Layout.ParkedKeys = [new ParkedKey { Row = 0, Column = 3, Button = key }];
        Assert.True(service.GetDeleteImpact(folder).HasContent);
    }

    private static void AssertGrid(TouchButtonPage page, int keys)
    {
        Assert.Equal(keys, page.TouchButtons.Count);
        Assert.Equal(Enumerable.Range(0, keys), page.TouchButtons.Select(key => key.Index));
    }

    [Theory]
    [InlineData(0, 99, -3, 1, 8, 0)]
    [InlineData(null, null, null, 4, 3, 2)]
    [InlineData(8, 1, 7, 8, 1, 6)]
    public void ShapeStaysWithinTheLimits(int? columns, int? rows, int? dials, int wantColumns, int wantRows, int wantDials)
    {
        RemoteDeckShape shape = RemoteDeckShape.From(columns, rows, dials);
        Assert.Equal(new RemoteDeckShape(wantColumns, wantRows, wantDials), shape);
        Assert.Equal((wantColumns, wantRows, 180), (shape.Geometry.Columns, shape.Geometry.Rows, shape.Geometry.KeySize));
        Assert.Equal((wantColumns * 180, wantRows * 180), (shape.Geometry.PanelWidth, shape.Geometry.PanelHeight));
        Assert.Equal((true, true, false, 0), (shape.Geometry.PhysicalKeys, shape.Geometry.HasVibration,
            shape.Geometry.HasLedButtons, shape.Geometry.StripWidth));
    }

    [Theory]
    [InlineData(99, 1, 40, 1)]
    [InlineData(40, 2, 40, 1)]
    [InlineData(32, 8, 32, 2)]
    [InlineData(9, 8, 9, 7)]
    [InlineData(8, 8, 8, 8)]
    [InlineData(1, 99, 1, 24)]
    [InlineData(2, 40, 2, 24)]
    [InlineData(3, 40, 3, 21)]
    [InlineData(4, 40, 4, 16)]
    public void DesktopDeckCanBeLong(int columns, int rows, int wantColumns, int wantRows)
    {
        Assert.Equal(Grid(wantColumns, wantRows), RemoteDeckShape.From(columns, rows, 2, desktop: true));
        Assert.Equal(Grid(Math.Min(columns, 8), Math.Min(rows, 8)), RemoteDeckShape.From(columns, rows, 2));
    }

    [Fact]
    public void ShrinkAndGrowBringsEveryKeyBack()
    {
        TouchButtonPage page = FullPage("key");
        TouchButton[] keys = [.. page.TouchButtons];
        LoupedeckConfig config = ConfigWith(page);

        foreach (RemoteDeckShape shape in (RemoteDeckShape[])[Grid(3, 2), Grid(8, 8), Grid(1, 1), Grid(4, 3)])
        {
            ShapeFitter.Fit(config, shape);
            AssertGrid(page, shape.Columns * shape.Rows);
            Assert.Equal((shape.Columns, shape.Rows), (config.GridColumns, config.GridRows));
            Assert.Equal(12, page.ParkedKeys.Count + page.TouchButtons.Count(key => !ButtonSnapshot.IsEmpty(key)));
        }

        Assert.Equal(keys, page.TouchButtons);
        Assert.Empty(page.ParkedKeys);
    }

    [Fact]
    public void ParkedKeysSurviveTheFile()
    {
        LoupedeckConfig config = ConfigWith(FullPage("key"));
        foreach (RemoteDeckShape shape in (RemoteDeckShape[])[Grid(3, 2), Grid(8, 8), Grid(1, 1), Grid(4, 3)])
        {
            ShapeFitter.Fit(config, shape);
            config = Reload(config, out _);
            AssertGrid(FirstPage(config), shape.Columns * shape.Rows);
        }

        TouchButtonPage page = FirstPage(config);
        Assert.Equal(Enumerable.Range(0, 12).Select(i => $"key{i}"), Enumerable.Range(0, 12).Select(i => CommandAt(page, i)));
        Assert.Empty(page.ParkedKeys);
    }

    [Fact]
    public void OtherConfigsDoNotGetTheNewFields()
    {
        Reload(ConfigWith(FullPage("key")), out string json);
        Assert.Contains("key11", json);
        Assert.DoesNotContain("ParkedKeys", json);
        Assert.DoesNotContain("GridColumns", json);
        Assert.DoesNotContain("GridRows", json);
    }

    [Fact]
    public void KeyKeepsRowAndColumn()
    {
        TouchButtonPage page = FullPage("key");
        ShapeFitter.Fit(ConfigWith(page), Grid(5, 3));
        AssertGrid(page, 15);
        Assert.Equal("key4", CommandAt(page, 5));
        Assert.True(ButtonSnapshot.IsEmpty(page.TouchButtons[4]));
        Assert.Equal("key11", CommandAt(page, 13));
    }

    [Fact]
    public void FolderTilesParkInsteadOfMoving()
    {
        // On 4 x 3, Back is on key 8 and Next on key 11 of every page but the last.
        CustomFolder nested = new() { Layout = FullPage("nested", 12, 8) };
        CustomFolder folder = new() { Layout = FullPage("first", 12, 8, 11), ExtraPages = [FullPage("second", 12, 8)] };
        folder.Children.Add(nested);
        LoupedeckConfig config = ConfigWith();
        config.Profiles[0].Workspaces[0].Folders.Add(folder);
        CustomFolder unopened = new();
        config.Profiles[0].Workspaces[0].Folders.Add(unopened);
        TouchButtonPage[] pages = [folder.Layout, folder.ExtraPages[0], nested.Layout];
        TouchButton[][] before = [.. pages.Select(page => page.TouchButtons.ToArray())];

        ShapeFitter.Fit(config, Grid(4, 2));

        FolderGrid grid = FolderGrid.From(Grid(4, 2).Geometry);
        foreach (TouchButtonPage page in pages)
        {
            AssertGrid(page, 8);
            Assert.True(ButtonSnapshot.IsEmpty(page.TouchButtons[grid.BackSlotIndex]));
        }

        Assert.True(ButtonSnapshot.IsEmpty(pages[0].TouchButtons[grid.NextSlotIndex]));
        Assert.Equal("second7", CommandAt(pages[1], grid.NextSlotIndex));
        Assert.Equal("nested7", CommandAt(pages[2], grid.NextSlotIndex));

        ShapeFitter.Fit(config, Grid(4, 3));
        for (int p = 0; p < pages.Length; p++)
        {
            AssertGrid(pages[p], 12);
            Assert.Empty(pages[p].ParkedKeys);
            foreach (TouchButton key in before[p].Where(key => !ButtonSnapshot.IsEmpty(key)))
                Assert.Same(key, pages[p].TouchButtons[Array.IndexOf(before[p], key)]);
        }

        Assert.Null(unopened.Layout);
    }

    [Fact]
    public void OccupiedCellKeepsTheParkedKey()
    {
        TouchButtonPage page = FullPage("key");
        LoupedeckConfig config = ConfigWith(page);
        ShapeFitter.Fit(config, Grid(4, 2));

        // A key waits for a cell that has another one by now.
        page.ParkedKeys.Add(new ParkedKey { Row = 1, Column = 3, Button = new TouchButton(7) { Command = "late" } });
        ShapeFitter.Fit(config, Grid(4, 3));
        Assert.Equal("key7", CommandAt(page, 7));
        Assert.Equal("key11", CommandAt(page, 11));
        ParkedKey parked = Assert.Single(page.ParkedKeys);
        Assert.Equal((1, 3, "late"), (parked.Row, parked.Column, parked.Button.Command.LegacySource));
    }

    [Fact]
    public void SurplusKeysOfAnImportFillTheNewCells()
    {
        // 14 keys on a deck of 8 x 1: the editor shows the surplus ones, the deck does not.
        TouchButtonPage page = FullPage("key", 14, 2);
        LoupedeckConfig config = ConfigWith(page);
        (config.GridColumns, config.GridRows) = (8, 1);
        TouchButton[] before = [.. page.TouchButtons];

        // Too few cells: the others stay surplus, also over a restart, and come along with the next change.
        ShapeFitter.Fit(config, Grid(10, 1));
        AssertGrid(page, 13);
        Assert.Empty(page.ParkedKeys);
        Assert.Equal("key10", CommandAt(page, 2));
        config = Reload(config, out _);
        ShapeFitter.Fit(config, Grid(14, 1));
        AssertGrid(FirstPage(config), 14);
        Assert.Equal(13, FirstPage(config).TouchButtons.Count(key => !ButtonSnapshot.IsEmpty(key)));

        // Enough cells at once: every key keeps its number.
        TouchButtonPage wide = FullPage("key", 14, 2);
        LoupedeckConfig other = ConfigWith(wide);
        (other.GridColumns, other.GridRows) = (8, 1);
        ShapeFitter.Fit(other, Grid(14, 1));
        AssertGrid(wide, 14);
        Assert.Equal(before.Select((_, i) => i == 2 ? null : $"key{i}"),
            wide.TouchButtons.Select(key => ButtonSnapshot.IsEmpty(key) ? null : key.Command.LegacySource));
    }

    [Fact]
    public void SurplusKeysNeverTakeTheCellOfAnotherKey()
    {
        // 15 keys of a 5 x 3 device on 4 x 3, then one more column.
        TouchButtonPage page = FullPage("key", 15);
        LoupedeckConfig config = ConfigWith(page);
        ShapeFitter.Fit(config, Grid(5, 3));
        AssertGrid(page, 15);
        Assert.Empty(page.ParkedKeys);
        Assert.Equal("key11", CommandAt(page, 13));
        Assert.Equal(["key12", "key13", "key14"], ((int[])[4, 9, 14]).Select(i => CommandAt(page, i)));

        // One more row shows them where the editor did.
        TouchButtonPage taller = FullPage("key", 15);
        ShapeFitter.Fit(ConfigWith(taller), Grid(4, 4));
        Assert.Equal("key14", CommandAt(taller, 14));
    }

    [Fact]
    public void EveryProfileIsFitted()
    {
        TouchButtonPage[] pages = [.. Enumerable.Range(0, 6).Select(i => FullPage($"p{i}-"))];
        LoupedeckConfig config = ConfigWith(pages[0], pages[1]);
        Workspace other = new();
        other.TouchButtonPages.Add(pages[2]);
        config.Profiles[0].Workspaces.Add(other);
        config.Profiles.Add(ProfileWith(pages[3]));
        config.CompanionLink = new CompanionLinkState { OwnProfiles = [ProfileWith(pages[4])] };
        config.ParkedCompanionProfiles = new ParkedCompanionProfiles { Profiles = [ProfileWith(pages[5])] };
        CustomFolder mirror = new() { Layout = FullPage("mirror", 15), IsMirror = true };
        other.Folders.Add(mirror);

        ShapeFitter.Fit(config, Grid(3, 2));

        Assert.All(pages, page => AssertGrid(page, 6));
        Assert.All(pages, page => Assert.Equal(6, page.ParkedKeys.Count));
        AssertGrid(mirror.Layout, 15);
        Assert.Empty(mirror.Layout.ParkedKeys);
    }

    [Fact]
    public void OldConfigIsFourByThree()
    {
        TouchButtonPage page = FullPage("key");
        LoupedeckConfig config = ConfigWith(page);
        config.Profiles[0].Workspaces[0].RotaryButtonPages.Add(new RotaryButtonPage(0));
        TouchButton[] keys = [.. page.TouchButtons];

        ShapeFitter.Fit(config, RemoteDeckShape.Default);
        Assert.Equal(keys, page.TouchButtons);
        Assert.Equal([0, 1], config.Profiles[0].Workspaces[0].RotaryButtonPages[0].RotaryButtons.Select(dial => dial.Index));

        LoupedeckConfig wider = ConfigWith(FullPage("key"));
        ShapeFitter.Fit(wider, Grid(5, 3));
        Assert.Equal("key8", CommandAt(FirstPage(wider), 10));
    }

    [Fact]
    public void DialsOnlyGrow()
    {
        RotaryButtonPage page = new(6);
        foreach (RotaryButton dial in page.RotaryButtons)
            dial.Command = $"dial{dial.Index}";
        LoupedeckConfig config = ConfigWith();
        config.Profiles[0].Workspaces[0].RotaryButtonPages.Add(page);
        RotaryButton[] dials = [.. page.RotaryButtons];

        ShapeFitter.Fit(config, Grid(4, 3, 1));
        Assert.Equal(dials, page.RotaryButtons);
    }

    [Fact]
    public void PageWithOnlyParkedKeysIsNotEmpty()
    {
        TouchButtonPage page = new(12);
        SetKey(page, 11, "far");
        ShapeFitter.Fit(ConfigWith(page), Grid(2, 2));
        Assert.Single(page.ParkedKeys);
        Assert.False(ButtonSnapshot.IsEmpty(page));
    }
}
