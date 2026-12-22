using Avalonia;
using Avalonia.Controls;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Views;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>Where a docked desktop deck lies.</summary>
public sealed class DeckDockLayoutTests
{
    private static readonly PixelRect Main = new(0, 0, 1920, 1080);
    private static readonly PixelRect Second = new(1920, 0, 1280, 1080);
    private static readonly PixelSize Desktop = new(3200, 1080);

    [Theory]
    [InlineData(DeckDock.Top, 0, 0, 1920, 100)]
    [InlineData(DeckDock.Bottom, 0, 980, 1920, 100)]
    [InlineData(DeckDock.Left, 0, 0, 100, 1080)]
    [InlineData(DeckDock.Right, 1820, 0, 100, 1080)]
    public void BarFillsTheEdge(DeckDock edge, int x, int y, int width, int height)
    {
        PixelRect bar = DeckDockLayout.Bar(edge, Main, 100);
        Assert.Equal(new PixelRect(x, y, width, height), bar);
        // Dragging the inner edge to where it is changes nothing.
        PixelPoint inner = edge switch
        {
            DeckDock.Top => new PixelPoint(5, 100),
            DeckDock.Bottom => new PixelPoint(5, 980),
            DeckDock.Left => new PixelPoint(100, 5),
            _ => new PixelPoint(1820, 5)
        };
        Assert.Equal(100, DeckDockLayout.ThicknessAt(edge, bar, inner));
    }

    [Fact]
    public void ManyColumnsFillTheEdgeAndFewStaySmall()
    {
        Assert.Equal(64, DeckDockLayout.DefaultThickness(DeckDock.Bottom, new PixelSize(1936, 1080), new RemoteDeckShape(40, 1, 0), 1));
        Assert.Equal(376, DeckDockLayout.DefaultThickness(DeckDock.Bottom, Main.Size, new RemoteDeckShape(5, 3, 0), 1));
        Assert.Equal(136, DeckDockLayout.DefaultThickness(DeckDock.Left, Main.Size, new RemoteDeckShape(1, 3, 2), 1));
        // Never more than half of the screen.
        Assert.Equal(540, DeckDockLayout.DefaultThickness(DeckDock.Top, Main.Size, new RemoteDeckShape(5, 20, 0), 1));
    }

    [Fact]
    public void OnlyTheInnerEdgeResizes()
    {
        Size size = new(1920, 100);
        Assert.Equal(WindowEdge.North, DeckDockLayout.InnerEdgeAt(DeckDock.Bottom, new Point(0, 2), size));
        Assert.Null(DeckDockLayout.InnerEdgeAt(DeckDock.Bottom, new Point(0, 98), size));
        Assert.Null(DeckDockLayout.InnerEdgeAt(DeckDock.None, new Point(0, 2), size));
    }

    [Fact]
    public void FreeAreaIsTheSameWhetherOrNotTheWorkingAreaLeavesOutTheBars()
    {
        PixelRect panel = new(0, 30, 1920, 1050);
        (DeckDock, PixelRect) own = (DeckDock.Bottom, new PixelRect(0, 900, 1920, 80));
        (DeckDock, PixelRect) other = (DeckDock.Bottom, new PixelRect(0, 980, 1920, 100));
        PixelRect expected = new(0, 30, 1920, 950);

        Assert.Equal(expected, DeckDockLayout.FreeArea(Main, panel, own, [other]));
        Assert.Equal(expected, DeckDockLayout.FreeArea(Main, new PixelRect(0, 30, 1920, 870), own, [other]));
        // Left out more than the bars take, as when the desktop is larger than its screens.
        Assert.Equal(expected, DeckDockLayout.FreeArea(Main, new PixelRect(0, 30, 1920, 800), own, [other]));
        // A bar on another screen.
        Assert.Equal(panel, DeckDockLayout.FreeArea(Main, panel, null, [(DeckDock.Bottom, new PixelRect(1920, 980, 1280, 100))]));
        Assert.Equal(panel, DeckDockLayout.FreeArea(Main, panel, null, [(DeckDock.Right, new PixelRect(3100, 0, 100, 1080))]));
    }

    [Fact]
    public void StrutReachesToTheEdgeOfTheDesktopUnlessAScreenIsBetween()
    {
        PixelRect bottom = new(0, 940, 1920, 100);
        Assert.Equal((140, 0, 1919), DeckDockLayout.Strut(DeckDock.Bottom, bottom, Desktop, [Main, Second]));
        PixelRect right = new(3100, 30, 100, 1050);
        Assert.Equal((100, 30, 1079), DeckDockLayout.Strut(DeckDock.Right, right, Desktop, [Main, Second]));
        PixelRect inner = new(1820, 0, 100, 1080);
        Assert.Null(DeckDockLayout.Strut(DeckDock.Right, inner, Desktop, [Main, Second]));
    }

    [Fact]
    public void TheEdgeIsThatOfTheScreenAndNotThatOfTheBar()
    {
        // Above a taskbar of 48 pixels.
        PixelRect bar = new(0, 932, 1920, 100);
        Assert.True(DeckDockLayout.IsAtEdge(DeckDock.Bottom, bar, Main, new PixelPoint(500, 1079)));
        Assert.False(DeckDockLayout.IsAtEdge(DeckDock.Bottom, bar, Main, new PixelPoint(500, 1031)));
        Assert.False(DeckDockLayout.IsAtEdge(DeckDock.Bottom, bar, Main, new PixelPoint(2000, 1079)));
        Assert.True(DeckDockLayout.IsAtEdge(DeckDock.Right, new PixelRect(3100, 0, 100, 1032), Second, new PixelPoint(3199, 5)));
        Assert.False(DeckDockLayout.IsAtEdge(DeckDock.Right, new PixelRect(3100, 0, 100, 1032), Second, new PixelPoint(3199, 1050)));
    }

    [Fact]
    public void ASharedEdgeReachesIntoTheOtherScreen()
    {
        PixelRect bar = new(1820, 0, 100, 1032);
        PixelRect[] screens = [Main, new PixelRect(1920, 0, 1280, 800)];
        bool At(int x, int y, double scaling = 1) =>
            DeckDockLayout.IsAtSharedEdge(DeckDock.Right, bar, Main, screens, scaling, new PixelPoint(x, y));

        Assert.False(At(1913, 5));
        Assert.True(At(1914, 5));
        Assert.True(At(1935, 5));
        Assert.False(At(1936, 5));
        Assert.True(At(1951, 5, 2));
        // Below the other screen.
        Assert.False(At(1919, 900));
        // An edge without another screen.
        Assert.False(DeckDockLayout.IsAtSharedEdge(DeckDock.Left, new PixelRect(0, 0, 100, 1080), Main, screens, 1, new PixelPoint(0, 5)));

        PixelRect left = new(1920, 0, 100, 800);
        Assert.True(DeckDockLayout.IsAtSharedEdge(DeckDock.Left, left, screens[1], screens, 1, new PixelPoint(1925, 5)));
        Assert.False(DeckDockLayout.IsAtSharedEdge(DeckDock.Left, left, screens[1], screens, 1, new PixelPoint(1926, 5)));
        Assert.True(DeckDockLayout.IsAtSharedEdge(DeckDock.Left, left, screens[1], screens, 1, new PixelPoint(1904, 5)));
        Assert.False(DeckDockLayout.IsAtSharedEdge(DeckDock.Left, left, screens[1], screens, 1, new PixelPoint(1903, 5)));
    }

    [Fact]
    public void DockIsStoredAndUnknownOrMissingValuesMeanFree()
    {
        using TempDir dir = new();
        string path = dir.File("remote-devices.json");
        RemoteDeviceStore store = new(path);
        string id = store.AddDesktop("Desk").Id;
        Assert.DoesNotContain("\"dock\"", File.ReadAllText(path));
        Assert.Equal(DeckDock.None, new RemoteDeviceStore(path).Devices.Single().Window.DockEdge);

        store.SetWindow(id, DesktopWindowState.Default with { DockEdge = DeckDock.Left, DockWidth = 90, DockAutoHide = true });
        DesktopWindowState window = new RemoteDeviceStore(path).Devices.Single().Window;
        Assert.Equal((DeckDock.Left, 90d, true, false), (window.DockEdge, window.DockWidth, window.DockAutoHide, window.DockOverlay));

        File.WriteAllText(path, File.ReadAllText(path).Replace("\"left\"", "\"middle\""));
        Assert.Equal(DeckDock.None, new RemoteDeviceStore(path).Devices.Single().Window.DockEdge);
    }
}
