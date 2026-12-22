using Avalonia;
using Avalonia.Controls;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Views;

/// <summary>Where the window of a desktop deck opens, in screen pixels, and where it is resized.</summary>
public static class DesktopWindowPlacement
{
    /// <summary>The width of an edge to resize at: the space around the keys, so it covers none of them.</summary>
    internal const double EdgeWidth = 8;

    /// <summary>How far a corner reaches along the edges.</summary>
    private const double CornerLength = 16;

    /// <summary>The saved place while at least half of the window is on a screen; otherwise the saved size,
    /// or <paramref name="defaultSize"/>, centred on the first screen and no larger than it.</summary>
    /// <param name="saved">What was stored for the window.</param>
    /// <param name="screens">The working areas of the screens, the primary one first.</param>
    /// <param name="defaultSize">The size of a window that has none stored.</param>
    public static PixelRect Fit(DesktopWindowState saved, IReadOnlyList<PixelRect> screens, PixelSize defaultSize)
    {
        PixelSize size = saved.Width is > 0 && saved.Height is > 0
            ? new PixelSize((int)Math.Round(saved.Width.Value), (int)Math.Round(saved.Height.Value))
            : defaultSize;

        if (saved is { X: { } x, Y: { } y })
        {
            PixelRect rect = new(new PixelPoint((int)Math.Round(x), (int)Math.Round(y)), size);
            long area = (long)size.Width * size.Height;
            if (screens.Count == 0 || screens.Any(screen => VisibleArea(rect, screen) * 2 >= area))
                return rect;
        }

        if (screens.Count == 0)
            return new PixelRect(size);

        PixelRect first = screens[0];
        PixelSize fitted = new(Math.Min(size.Width, first.Width), Math.Min(size.Height, first.Height));
        return new PixelRect(
            first.X + ((first.Width - fitted.Width) / 2),
            first.Y + ((first.Height - fitted.Height) / 2),
            fitted.Width,
            fitted.Height);
    }

    /// <summary>The edge or corner at a point of a window without a frame, or null inside of it.</summary>
    public static WindowEdge? EdgeAt(Point point, Size size)
    {
        bool onEdge = point.X < EdgeWidth || point.Y < EdgeWidth || point.X >= size.Width - EdgeWidth || point.Y >= size.Height - EdgeWidth;
        if (!onEdge)
            return null;

        // In a window too small for two corners, each gets half of the side.
        double cornerX = Math.Min(CornerLength, size.Width / 2);
        double cornerY = Math.Min(CornerLength, size.Height / 2);
        bool west = point.X < cornerX;
        bool east = point.X >= size.Width - cornerX;
        bool north = point.Y < cornerY;
        bool south = point.Y >= size.Height - cornerY;
        return (north, south, west, east) switch
        {
            (true, _, true, _) => WindowEdge.NorthWest,
            (true, _, _, true) => WindowEdge.NorthEast,
            (_, true, true, _) => WindowEdge.SouthWest,
            (_, true, _, true) => WindowEdge.SouthEast,
            (true, _, _, _) => WindowEdge.North,
            (_, true, _, _) => WindowEdge.South,
            (_, _, true, _) => WindowEdge.West,
            _ => WindowEdge.East
        };
    }

    private static long VisibleArea(PixelRect rect, PixelRect screen)
    {
        PixelRect visible = rect.Intersect(screen);
        return (long)visible.Width * visible.Height;
    }
}
