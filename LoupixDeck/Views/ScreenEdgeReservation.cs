using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using LoupixDeck.Services.Diagnostics.Linux;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Views;

/// <summary>
/// Reserves the space of a docked window at an edge of a screen, as the taskbar does, so that maximized
/// windows end at it. UI thread, except for <see cref="Release"/>.
/// </summary>
public abstract class ScreenEdgeReservation
{
    private static readonly string Session = OperatingSystem.IsLinux() ? LinuxSystemFacts.SessionType() : null;

    /// <summary>Whether windows can be docked here: on Windows, in an X11 session, and through XWayland where
    /// the compositor lets a window choose its place. macOS has no way to do it.</summary>
    public static bool IsSupported { get; } =
        OperatingSystem.IsWindows() || Session == "x11" || (Session == "wayland" && WaylandEdgeReservation.IsAvailable);

    /// <summary>Whether a docked window can make room for itself, so that maximized windows end at it.</summary>
    public static bool CanReserve { get; } = IsSupported && (Session != "wayland" || WaylandEdgeReservation.HonorsStruts);

    /// <summary>Whether a docked window must not ask to be on top. GNOME puts a dock above other windows and
    /// below full screen ones, but one that also asks for it covers those, too.</summary>
    public static bool IsOnTopByItself { get; } = Session == "wayland" && WaylandEdgeReservation.HonorsStruts;

    /// <summary>The space has to be reserved anew, because something else at the edges changed. Raised
    /// inside a window message, so a handler has to post its work.</summary>
    public event Action Invalidated;

    /// <summary>The reservation for a window, or null where <see cref="IsSupported"/> is false.</summary>
    public static ScreenEdgeReservation For(Window window)
    {
        if (!IsSupported)
            return null;

        if (OperatingSystem.IsWindows())
            return new WindowsEdgeReservation(window);

        return Session == "wayland" ? new WaylandEdgeReservation(window) : new X11EdgeReservation(window);
    }

    /// <summary>Reserves a bar along an edge of a screen, in place of what was reserved before. On Windows,
    /// the window has to be open.</summary>
    /// <param name="edge">The edge.</param>
    /// <param name="screen">The screen.</param>
    /// <param name="thickness">The thickness of the bar in screen pixels.</param>
    /// <param name="overlay">Reserves nothing: the bar gets its place, and lies over other windows there.</param>
    /// <returns>Where the window has to go.</returns>
    public abstract PixelRect Reserve(DeckDock edge, Screen screen, int thickness, bool overlay);

    /// <summary>Moves the open window into space that is reserved, where the toolkit cannot do it.</summary>
    /// <returns>False when the toolkit can.</returns>
    public virtual bool Move(PixelRect bar) => false;

    /// <summary>Where the pointer is on the screen and whether one of its buttons is held. Null when that
    /// is unknown.</summary>
    public abstract (PixelPoint Position, bool IsPressed)? Pointer();

    /// <summary>Whether the pointer is only known over windows of X11 apps, so that a hidden deck needs a
    /// trap to be called back.</summary>
    public virtual bool NeedsTrap => false;

    /// <summary>Puts out an invisible window that notices the pointer, or takes it away with null. Only
    /// where <see cref="NeedsTrap"/> is true.</summary>
    public virtual void SetTrap(PixelRect? place)
    {
    }

    /// <summary>A full screen app lies over the bar, as far as the system tells.</summary>
    public virtual bool IsCovered => false;

    /// <summary>Whether the window at a point of the screen is a full screen one, on whichever screen that
    /// is and whether or not it has the focus.</summary>
    public abstract bool IsFullscreenAt(PixelPoint point);

    /// <summary>Gives the space back, if any is reserved. Any thread.</summary>
    public abstract void Release();

    protected void RaiseInvalidated() => Invalidated?.Invoke();
}
