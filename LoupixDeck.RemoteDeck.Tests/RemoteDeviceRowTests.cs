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
    public void RefreshFollowsTheShapeWithoutAChoice()
    {
        RemoteDeviceRow row = new(Info(4, 3, 2));
        row.Update(Info(5, 4, 0));
        Assert.Equal((5, 4, 0), (row.Columns, row.Rows, row.Dials));
        Assert.False(row.HasNewShape);
    }
}
