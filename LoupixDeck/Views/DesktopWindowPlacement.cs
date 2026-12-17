using Avalonia;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Views;

/// <summary>Where the window of a desktop deck opens, in screen pixels.</summary>
public static class DesktopWindowPlacement
{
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

    private static long VisibleArea(PixelRect rect, PixelRect screen)
    {
        PixelRect visible = rect.Intersect(screen);
        return (long)visible.Width * visible.Height;
    }
}
