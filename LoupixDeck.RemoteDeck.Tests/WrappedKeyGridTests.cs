using Avalonia;
using LoupixDeck.Views.Controls;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>How the editor lays out the keys of a deck.</summary>
public sealed class WrappedKeyGridTests
{
    private static readonly Size Space = new(640, 480);

    [Fact]
    public void NarrowDeckLooksLikeTheDeck()
    {
        Rect[] cells = WrappedKeyGrid.Cells(12, 4, Space);
        Assert.Equal(new Rect(0, 0, 160, 160), cells[0]);
        Assert.Equal(new Rect(480, 320, 160, 160), cells[11]);
    }

    [Fact]
    public void LongRowWrapsAfterEightKeys()
    {
        Rect[] cells = WrappedKeyGrid.Cells(40, 40, Space);
        Assert.Equal(new Rect(0, 40, 80, 80), cells[0]);
        Assert.Equal(new Rect(560, 40, 80, 80), cells[7]);
        Assert.Equal(new Rect(0, 120, 80, 80), cells[8]);
        Assert.Equal(new Rect(560, 360, 80, 80), cells[39]);
    }

    [Fact]
    public void RowsOfAGroupStayTogether()
    {
        Rect[] cells = WrappedKeyGrid.Cells(32, 16, Space);
        // Key 16 is below key 0 on the deck; key 8 starts the second group.
        Assert.Equal((cells[0].X, cells[0].Bottom), (cells[16].X, cells[16].Y));
        Assert.Equal((cells[0].X, cells[16].Bottom + 16), (cells[8].X, cells[8].Y));
    }

    [Fact]
    public void LongColumnContinuesBesideAfterEightKeys()
    {
        Rect[] cells = WrappedKeyGrid.Cells(40, 1, Space);
        Assert.Equal(new Rect(138, 0, 60, 60), cells[0]);
        Assert.Equal(new Rect(138, 420, 60, 60), cells[7]);
        Assert.Equal(new Rect(214, 0, 60, 60), cells[8]);
        Assert.Equal(new Rect(442, 420, 60, 60), cells[39]);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 40)]
    [InlineData(2, 32)]
    [InlineData(3, 21)]
    [InlineData(4, 16)]
    [InlineData(5, 12)]
    [InlineData(6, 10)]
    [InlineData(7, 9)]
    [InlineData(8, 8)]
    [InlineData(9, 7)]
    [InlineData(16, 4)]
    [InlineData(32, 2)]
    [InlineData(40, 1)]
    public void EveryKeyHasItsOwnPlaceInside(int columns, int rows)
    {
        Rect[] cells = WrappedKeyGrid.Cells(columns * rows, columns, Space);
        Rect space = new Rect(Space).Inflate(0.01);
        Assert.All(cells, cell => Assert.True(cell.Width > 40 && space.Contains(cell)));
        for (int i = 0; i < cells.Length; i++)
        {
            for (int j = 0; j < i; j++)
                Assert.False(cells[i].Deflate(0.01).Intersects(cells[j].Deflate(0.01)));
        }
    }
}
