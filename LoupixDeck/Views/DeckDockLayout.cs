using Avalonia;
using Avalonia.Controls;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Views;

/// <summary>Where a docked desktop deck lies, in screen pixels.</summary>
public static class DeckDockLayout
{
    /// <summary>The largest key a deck gets when it is docked, before scaling.</summary>
    private const double MaxKeySize = 120;

    /// <summary>The space around the keys on both sides together, before scaling.</summary>
    private const double Padding = 16;

    private const double MinThickness = 32;

    /// <summary>A bar along the whole edge of an area.</summary>
    public static PixelRect Bar(DeckDock edge, PixelRect area, int thickness) => edge switch
    {
        DeckDock.Top => new PixelRect(area.X, area.Y, area.Width, thickness),
        DeckDock.Bottom => new PixelRect(area.X, area.Bottom - thickness, area.Width, thickness),
        DeckDock.Left => new PixelRect(area.X, area.Y, thickness, area.Height),
        DeckDock.Right => new PixelRect(area.Right - thickness, area.Y, thickness, area.Height),
        _ => throw new ArgumentOutOfRangeException(nameof(edge))
    };

    /// <summary>The thickness at which the keys fill the edge, unless they would get too large.</summary>
    public static int DefaultThickness(DeckDock edge, PixelSize screen, RemoteDeckShape shape, double scaling)
    {
        int rows = shape.Rows + (shape.Dials > 0 ? 1 : 0);
        bool horizontal = IsHorizontal(edge);
        double length = (horizontal ? screen.Width : screen.Height) - (Padding * scaling);
        double key = Math.Min(length / (horizontal ? shape.Columns : rows), MaxKeySize * scaling);
        double thickness = (key * (horizontal ? rows : shape.Columns)) + (Padding * scaling);
        return Clamp(edge, screen, thickness, scaling);
    }

    /// <summary>Keeps a bar usable, and at least half of the screen free.</summary>
    public static int Clamp(DeckDock edge, PixelSize screen, double thickness, double scaling)
    {
        double max = (IsHorizontal(edge) ? screen.Height : screen.Width) / 2.0;
        double min = Math.Min(MinThickness * scaling, max);
        return (int)Math.Round(Math.Clamp(thickness, min, max));
    }

    /// <summary>The thickness of a bar whose inner edge is dragged to a point.</summary>
    public static int ThicknessAt(DeckDock edge, PixelRect bar, PixelPoint point) => edge switch
    {
        DeckDock.Top => point.Y - bar.Y,
        DeckDock.Bottom => bar.Bottom - point.Y,
        DeckDock.Left => point.X - bar.X,
        _ => bar.Right - point.X
    };

    /// <summary>The edge a docked window is resized at, which is the one towards the middle of the screen,
    /// when a point of the window is on it.</summary>
    public static WindowEdge? InnerEdgeAt(DeckDock edge, Point point, Size size) => edge switch
    {
        DeckDock.Top when point.Y >= size.Height - DesktopWindowPlacement.EdgeWidth => WindowEdge.South,
        DeckDock.Bottom when point.Y < DesktopWindowPlacement.EdgeWidth => WindowEdge.North,
        DeckDock.Left when point.X >= size.Width - DesktopWindowPlacement.EdgeWidth => WindowEdge.East,
        DeckDock.Right when point.X < DesktopWindowPlacement.EdgeWidth => WindowEdge.West,
        _ => null
    };

    /// <summary>Whether a point is at the edge of the screen a bar is docked to, beside the bar. Not the
    /// outer edge of the bar, because the taskbar may lie in between.</summary>
    public static bool IsAtEdge(DeckDock edge, PixelRect bar, PixelRect screen, PixelPoint point)
    {
        const int Reach = 2;
        return Bar(edge, screen, Reach).Contains(point) && (IsHorizontal(edge)
            ? point.X >= bar.X && point.X < bar.Right
            : point.Y >= bar.Y && point.Y < bar.Bottom);
    }

    /// <summary>Whether a point is close to the edge of the screen a bar is docked to, beside the bar, where
    /// another screen adjoins. Nothing stops the pointer there, so the reach is larger and goes on into the
    /// other screen.</summary>
    /// <param name="edge">The edge the bar is docked to.</param>
    /// <param name="bar">The bar.</param>
    /// <param name="screen">The bounds of the screen of the bar.</param>
    /// <param name="screens">The bounds of all screens.</param>
    /// <param name="scaling">The scaling of the screen of the bar.</param>
    /// <param name="point">The point.</param>
    public static bool IsAtSharedEdge(DeckDock edge, PixelRect bar, PixelRect screen, IReadOnlyList<PixelRect> screens,
        double scaling, PixelPoint point)
    {
        // Small on the own screen: scroll bars and close buttons of maximized windows are there.
        const double InnerReach = 12;
        // Large enough for a pointer that was meant to stop at the edge and went too far.
        const double OuterReach = 80;

        // How far the point is beyond the edge: 0 is the first pixel of the other screen.
        (int beyond, PixelPoint across) = edge switch
        {
            DeckDock.Top => (screen.Y - 1 - point.Y, new PixelPoint(point.X, screen.Y - 1)),
            DeckDock.Bottom => (point.Y - screen.Bottom, new PixelPoint(point.X, screen.Bottom)),
            DeckDock.Left => (screen.X - 1 - point.X, new PixelPoint(screen.X - 1, point.Y)),
            _ => (point.X - screen.Right, new PixelPoint(screen.Right, point.Y))
        };
        bool beside = IsHorizontal(edge)
            ? point.X >= bar.X && point.X < bar.Right
            : point.Y >= bar.Y && point.Y < bar.Bottom;

        // The other screen may adjoin only a part of the edge.
        return beside && beyond >= -InnerReach * scaling && beyond < OuterReach * scaling &&
            screens.Any(s => s.ContainsExclusive(across));
    }

    /// <summary>Where an invisible window has to be that notices the pointer at the outer edge of a hidden bar.
    /// It takes the clicks there, so it is no larger than needed.</summary>
    /// <param name="edge">The edge the bar is docked to.</param>
    /// <param name="bar">The bar.</param>
    /// <param name="screen">The bounds of the screen of the bar.</param>
    /// <param name="screens">The bounds of all screens.</param>
    /// <param name="scaling">The scaling of the screen of the bar.</param>
    public static PixelRect Trap(DeckDock edge, PixelRect bar, PixelRect screen, IReadOnlyList<PixelRect> screens, double scaling)
    {
        const int AtEnd = 2;
        // Larger where nothing stops the pointer, which is at a panel or another screen.
        const double InTheWay = 5;

        PixelRect beyond = edge switch
        {
            DeckDock.Top => new PixelRect(bar.X, screen.Y - 1, bar.Width, 1),
            DeckDock.Bottom => new PixelRect(bar.X, screen.Bottom, bar.Width, 1),
            DeckDock.Left => new PixelRect(screen.X - 1, bar.Y, 1, bar.Height),
            _ => new PixelRect(screen.Right, bar.Y, 1, bar.Height)
        };
        bool stops = Bar(edge, screen, 1).Intersects(bar) && !screens.Any(s => s.Intersects(beyond));
        return Bar(edge, bar, stops ? AtEnd : (int)Math.Ceiling(InTheWay * scaling));
    }

    /// <summary>The part of a screen its panels leave free, from what the compositor says in coordinates of its
    /// own. X11 windows see the same screens, enlarged by one factor and starting at zero.</summary>
    /// <param name="screen">The bounds of the screen.</param>
    /// <param name="screens">The bounds of all screens.</param>
    /// <param name="areas">Each screen with its free part, as the compositor sees them.</param>
    /// <returns>Null when the screen is not among them.</returns>
    public static PixelRect? FreePart(PixelRect screen, IReadOnlyList<PixelRect> screens, IReadOnlyList<(PixelRect Screen, PixelRect Free)> areas)
    {
        if (areas.Count == 0 || screens.Count == 0)
            return null;

        PixelRect seen = screens.Aggregate(static (a, b) => a.Union(b));
        PixelRect told = areas.Select(static a => a.Screen).Aggregate(static (a, b) => a.Union(b));
        if (told.Width <= 0 || told.Height <= 0)
            return null;

        double factor = (double)seen.Width / told.Width;
        foreach ((PixelRect from, PixelRect free) in areas)
        {
            PixelPoint center = new(
                seen.X + (int)((from.X + (from.Width / 2.0) - told.X) * factor),
                seen.Y + (int)((from.Y + (from.Height / 2.0) - told.Y) * factor));
            if (!screen.ContainsExclusive(center))
                continue;

            // By the space that is taken at each side, so that rounding leaves no gap at a side without a panel.
            return Sides(
                screen.X + (int)Math.Ceiling((free.X - from.X) * factor),
                screen.Y + (int)Math.Ceiling((free.Y - from.Y) * factor),
                screen.Right - (int)Math.Ceiling((from.Right - free.Right) * factor),
                screen.Bottom - (int)Math.Ceiling((from.Bottom - free.Bottom) * factor));
        }

        return null;
    }

    /// <summary>The part of a working area that is left for one more bar. The working area may or may not
    /// leave out the docked decks already, depending on when it was read.</summary>
    /// <param name="screen">The bounds of the screen.</param>
    /// <param name="workingArea">The working area of the screen.</param>
    /// <param name="own">The bar that is placed anew, if it has a place.</param>
    /// <param name="others">The bars of the other decks, on any screen.</param>
    public static PixelRect FreeArea(PixelRect screen, PixelRect workingArea, (DeckDock Edge, PixelRect Bar)? own,
        IReadOnlyList<(DeckDock Edge, PixelRect Bar)> others)
    {
        PixelRect area = workingArea;
        List<(DeckDock Edge, PixelRect Bar)> here = [.. others.Where(entry => screen.Intersects(entry.Bar))];
        List<(DeckDock Edge, PixelRect Bar)> given = [.. here];
        if (own is { } mine && screen.Intersects(mine.Bar))
            given.Add(mine);

        // Give back every bar the area leaves out. One may lie behind another, so go on until none is left.
        while (given.FindIndex(entry => LeavesOut(area, entry.Edge, entry.Bar)) is >= 0 and int index)
        {
            area = Extend(area, given[index].Edge, given[index].Bar);
            given.RemoveAt(index);
        }

        foreach ((DeckDock edge, PixelRect bar) in here)
        {
            if (area.Intersects(bar))
                area = CutOff(area, edge, bar);
        }

        return area;
    }

    /// <summary>What an X11 window reserves at an edge of the whole desktop: the width of the strip and
    /// where it starts and ends along that edge. Null when another screen lies between the bar and that
    /// edge, because the strip would cover it.</summary>
    /// <param name="edge">The edge the bar is docked to.</param>
    /// <param name="bar">The bar.</param>
    /// <param name="desktop">The size of the desktop over all screens.</param>
    /// <param name="screens">The bounds of all screens.</param>
    public static (int Width, int Start, int End)? Strut(DeckDock edge, PixelRect bar, PixelSize desktop, IReadOnlyList<PixelRect> screens)
    {
        PixelRect screen = screens.FirstOrDefault(s => s.Contains(bar.Center));
        PixelRect between = edge switch
        {
            DeckDock.Top => new PixelRect(bar.X, 0, bar.Width, bar.Bottom),
            DeckDock.Bottom => new PixelRect(bar.X, bar.Y, bar.Width, desktop.Height - bar.Y),
            DeckDock.Left => new PixelRect(0, bar.Y, bar.Right, bar.Height),
            _ => new PixelRect(bar.X, bar.Y, desktop.Width - bar.X, bar.Height)
        };
        if (screens.Any(s => s != screen && s.Intersects(between)))
            return null;

        return edge switch
        {
            DeckDock.Top => (between.Height, bar.X, bar.Right - 1),
            DeckDock.Bottom => (between.Height, bar.X, bar.Right - 1),
            _ => (between.Width, bar.Y, bar.Bottom - 1)
        };
    }

    public static bool IsHorizontal(DeckDock edge) => edge is DeckDock.Top or DeckDock.Bottom;

    /// <summary>Not only when the area ends exactly at the bar: a window manager may leave out more, and a
    /// bar that is not recognized would move further in each time.</summary>
    private static bool LeavesOut(PixelRect area, DeckDock edge, PixelRect bar)
    {
        bool beside = IsHorizontal(edge)
            ? bar.X < area.Right && bar.Right > area.X
            : bar.Y < area.Bottom && bar.Bottom > area.Y;
        return beside && edge switch
        {
            DeckDock.Top => area.Y >= bar.Bottom,
            DeckDock.Bottom => area.Bottom <= bar.Y,
            DeckDock.Left => area.X >= bar.Right,
            _ => area.Right <= bar.X
        };
    }

    private static PixelRect Extend(PixelRect area, DeckDock edge, PixelRect bar) => edge switch
    {
        DeckDock.Top => Sides(area.X, bar.Y, area.Right, area.Bottom),
        DeckDock.Bottom => Sides(area.X, area.Y, area.Right, bar.Bottom),
        DeckDock.Left => Sides(bar.X, area.Y, area.Right, area.Bottom),
        _ => Sides(area.X, area.Y, bar.Right, area.Bottom)
    };

    private static PixelRect CutOff(PixelRect area, DeckDock edge, PixelRect bar) => edge switch
    {
        DeckDock.Top => Sides(area.X, bar.Bottom, area.Right, area.Bottom),
        DeckDock.Bottom => Sides(area.X, area.Y, area.Right, bar.Y),
        DeckDock.Left => Sides(bar.Right, area.Y, area.Right, area.Bottom),
        _ => Sides(area.X, area.Y, bar.X, area.Bottom)
    };

    private static PixelRect Sides(int left, int top, int right, int bottom) =>
        new(left, top, Math.Max(right - left, 0), Math.Max(bottom - top, 0));
}
