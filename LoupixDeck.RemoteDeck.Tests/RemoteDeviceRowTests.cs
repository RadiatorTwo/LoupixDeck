using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.ViewModels.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

public sealed class RemoteDeviceRowTests
{
    private static RemoteDeviceInfo Info(int columns, int rows, int dials, bool connected = true) =>
        new("id", "Phone", false, connected, null, new RemoteDeckShape(columns, rows, dials));

    [Fact]
    public void ChoiceThatDiffersCanBeApplied()
    {
        RemoteDeviceRow row = new(Info(4, 3, 2));
        Assert.Equal((4, 3, 2), (row.Columns, row.Rows, row.Dials));
        Assert.False(row.HasNewShape);

        List<string> changed = [];
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        row.Dials = 6;
        Assert.True(row.HasNewShape);
        Assert.Contains(nameof(RemoteDeviceRow.HasNewShape), changed);
        Assert.Equal(new RemoteDeckShape(4, 3, 6), row.ChosenShape);

        row.Dials = 2;
        Assert.False(row.HasNewShape);
    }

    [Fact]
    public void RefreshKeepsAnOpenChoice()
    {
        RemoteDeviceRow row = new(Info(4, 3, 2));
        row.Columns = 8;
        row.Update(Info(4, 3, 2, connected: false));
        Assert.Equal(8, row.Columns);
        Assert.True(row.HasNewShape);
        Assert.False(row.IsConnected);

        row.Update(Info(8, 3, 2));
        Assert.False(row.HasNewShape);
    }

    [Fact]
    public void ColumnsOfADesktopDeckLimitTheRows()
    {
        RemoteDeviceRow row = new(Info(4, 8, 2) with { IsDesktop = true });
        Assert.Equal((40, 16), (row.ColumnChoices.Count, row.RowChoices.Count));

        row.Columns = 32;
        Assert.Equal(2, row.Rows);
        Assert.Equal([1, 2], row.RowChoices);

        row.Columns = 8;
        Assert.Equal((2, 8), (row.Rows, row.RowChoices.Count));

        row.Columns = 1;
        Assert.Equal((2, 40), (row.Rows, row.RowChoices.Count));

        RemoteDeviceRow phone = new(Info(1, 3, 2));
        Assert.Equal((8, 8), (phone.ColumnChoices.Count, phone.RowChoices.Count));
    }

    private static RemoteDeviceInfo Device(string id, bool desktop, bool removed = false) =>
        new(id, id, removed, false, null, RemoteDeckShape.Default) { IsDesktop = desktop };

    [Fact]
    public void PhoneListExcludesDesktopDecks()
    {
        RemoteDeviceInfo[] devices = [Device("phone", false), Device("desk", true), Device("gone", false, removed: true)];

        Assert.Equal(["phone"], RemoteDecksViewModel.Phones(devices).Select(d => d.Id));
        Assert.Equal(["desk"], RemoteDecksViewModel.DesktopDecks(devices).Select(d => d.Id));
    }

    [Fact]
    public void PairAsOptionsExcludeDesktopDecks()
    {
        RemoteDeviceInfo[] devices = [Device("phone", false), Device("desk", true), Device("gone", false, removed: true)];

        Assert.Equal(["phone", "gone"], RemoteDecksViewModel.TakeOverCandidates(devices).Select(d => d.Id));
    }

    [Fact]
    public void DesktopDeckNamesAreNumbered()
    {
        Assert.Equal("Desktop deck", RemoteDecksViewModel.NextDesktopName("Desktop deck", []));
        Assert.Equal("Desktop deck 2", RemoteDecksViewModel.NextDesktopName("Desktop deck", ["Desktop deck"]));
        Assert.Equal("Desktop deck 3", RemoteDecksViewModel.NextDesktopName("Desktop deck", ["Desktop deck", "Desktop deck 2", "Phone"]));
        Assert.Equal("Desktop deck", RemoteDecksViewModel.NextDesktopName("Desktop deck", ["Desktop deck 2"]));
    }

    [Fact]
    public void DesktopRowCarriesTopmostAndNoStatus()
    {
        RemoteDeviceRow row = new(new RemoteDeviceInfo("id", "Desk", false, false, null, RemoteDeckShape.Default) { IsDesktop = true, Topmost = true });

        Assert.True(row.IsDesktop);
        Assert.True(row.Topmost);
        Assert.Equal(string.Empty, row.StatusText);
    }

    [Fact]
    public void RefreshFollowsTheShapeWithoutAChoice()
    {
        RemoteDeviceRow row = new(Info(4, 3, 2));
        row.Update(Info(5, 4, 0));
        Assert.Equal((5, 4, 0), (row.Columns, row.Rows, row.Dials));
        Assert.False(row.HasNewShape);
    }
}
