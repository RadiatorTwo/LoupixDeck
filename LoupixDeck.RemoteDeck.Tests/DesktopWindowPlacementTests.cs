using Avalonia;
using Avalonia.Controls;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Views;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>Where the window of a desktop deck opens.</summary>
public sealed class DesktopWindowPlacementTests
{
    private static readonly PixelRect Main = new(0, 0, 1920, 1080);
    private static readonly PixelRect Second = new(1920, 0, 1280, 800);
    private static readonly PixelSize DefaultSize = new(520, 420);

    private static DesktopWindowState Saved(double? x, double? y, double? width, double? height) =>
        DesktopWindowState.Default with { X = x, Y = y, Width = width, Height = height };

    [Fact]
    public void WindowPlacementKeepsVisibleRect() =>
        Assert.Equal(new PixelRect(100, 100, 500, 400), DesktopWindowPlacement.Fit(Saved(100, 100, 500, 400), [Main], DefaultSize));

    [Fact]
    public void WindowPlacementKeepsRectOnSecondScreen() =>
        Assert.Equal(new PixelRect(2000, 50, 500, 400), DesktopWindowPlacement.Fit(Saved(2000, 50, 500, 400), [Main, Second], DefaultSize));

    [Fact]
    public void WindowPlacementFallsBackToPrimary() =>
        // The second screen is gone: centred on the first one, with the size it had.
        Assert.Equal(new PixelRect(710, 340, 500, 400), DesktopWindowPlacement.Fit(Saved(2000, 50, 500, 400), [Main], DefaultSize));

    [Fact]
    public void WindowPlacementAcceptsMostlyVisibleRect() =>
        // 300 of 500 pixels wide are on the screen.
        Assert.Equal(new PixelRect(1620, 100, 500, 400), DesktopWindowPlacement.Fit(Saved(1620, 100, 500, 400), [Main], DefaultSize));

    [Fact]
    public void WindowPlacementWithoutSavedPositionCentres() =>
        Assert.Equal(new PixelRect(700, 330, 520, 420), DesktopWindowPlacement.Fit(DesktopWindowState.Default, [Main], DefaultSize));

    [Fact]
    public void WindowPlacementShrinksToTheScreen() =>
        Assert.Equal(new PixelRect(0, 0, 1920, 1080), DesktopWindowPlacement.Fit(Saved(5000, 0, 4000, 3000), [Main], DefaultSize));

    [Fact]
    public void WindowPlacementWithoutScreensKeepsSaved() =>
        Assert.Equal(new PixelRect(10, 20, 500, 400), DesktopWindowPlacement.Fit(Saved(10, 20, 500, 400), [], DefaultSize));

    [Theory]
    [InlineData(0, 0, WindowEdge.NorthWest)]
    [InlineData(15, 2, WindowEdge.NorthWest)]
    [InlineData(300, 2, WindowEdge.North)]
    [InlineData(599, 2, WindowEdge.NorthEast)]
    [InlineData(2, 50, WindowEdge.West)]
    [InlineData(595, 50, WindowEdge.East)]
    [InlineData(2, 99, WindowEdge.SouthWest)]
    [InlineData(300, 95, WindowEdge.South)]
    [InlineData(590, 95, WindowEdge.SouthEast)]
    [InlineData(10, 10, null)]
    [InlineData(300, 50, null)]
    public void WindowWithoutAFrameIsResizedAtItsEdges(double x, double y, WindowEdge? edge) =>
        Assert.Equal(edge, DesktopWindowPlacement.EdgeAt(new Point(x, y), new Size(600, 100)));
}
