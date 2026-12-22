using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Views;

/// <summary>Makes a window a dock of an X11 window manager, which reserves space through its struts. The
/// window manager also puts it below full screen windows.</summary>
public sealed partial class X11EdgeReservation(Window window) : ScreenEdgeReservation
{
    private const string LibX11 = "libX11.so.6";
    private const uint Button1Mask = 1 << 8;
    private const uint Button3Mask = 1 << 10;
    private const int PropModeReplace = 0;
    private const nuint XaAtom = 4;
    private const nuint XaCardinal = 6;

    // Of all decks: a window manager does not keep docks from covering each other.
    private static readonly Lock Gate = new();
    private static readonly Dictionary<X11EdgeReservation, (DeckDock Edge, PixelRect Bar)> Reserved = [];

    private IntPtr _xid;
    private (DeckDock Edge, PixelRect Bar, bool Overlay)? _applied;

    // Kept open, because the pointer is asked for many times a second.
    private readonly Lock _pointerGate = new();
    private IntPtr _pointerDisplay;
    private bool _noPointer;

    public override PixelRect Reserve(DeckDock edge, Screen screen, int thickness, bool overlay)
    {
        PixelRect bar;
        lock (Gate)
        {
            (DeckDock, PixelRect)? own = Reserved.TryGetValue(this, out (DeckDock Edge, PixelRect Bar) mine) ? mine : null;
            PixelRect area = DeckDockLayout.FreeArea(screen.Bounds, screen.WorkingArea, own,
                [.. Reserved.Where(r => r.Key != this).Select(static r => r.Value)]);
            bar = DeckDockLayout.Bar(edge, area, thickness);
            if (overlay)
                Reserved.Remove(this);
            else
                Reserved[this] = (edge, bar);
        }

        // Setting the same again would make the window manager report a new working area, and so on.
        if (_applied == (edge, bar, overlay))
            return bar;

        if (window.TryGetPlatformHandle() is not { HandleDescriptor: "XID" } handle)
            return bar;

        _xid = handle.Handle;
        _applied = (edge, bar, overlay);
        PixelRect[] screens = [.. window.Screens.All.Select(static s => s.Bounds)];
        WithDisplay(display =>
        {
            PixelSize desktop = new(XDisplayWidth(display, XDefaultScreen(display)), XDisplayHeight(display, XDefaultScreen(display)));
            // left, right, top, bottom, then start and end along each of these edges in the same order.
            nint[] strut = new nint[12];
            if (overlay)
            {
                // All zero: nothing is reserved.
            }
            else if (DeckDockLayout.Strut(edge, bar, desktop, screens) is { } reserved)
            {
                int side = edge switch
                {
                    DeckDock.Left => 0,
                    DeckDock.Right => 1,
                    DeckDock.Top => 2,
                    _ => 3
                };
                strut[side] = reserved.Width;
                strut[4 + (side * 2)] = reserved.Start;
                strut[5 + (side * 2)] = reserved.End;
            }
            else
            {
                Console.WriteLine("[DesktopDeck] Another screen lies behind this edge, so X11 can reserve no space for the deck.");
            }

            // The type first: a window manager keeps ordinary windows out of the reserved space.
            nint[] type = [(nint)XInternAtom(display, "_NET_WM_WINDOW_TYPE_DOCK", 0)];
            _ = XChangeProperty(display, _xid, XInternAtom(display, "_NET_WM_WINDOW_TYPE", 0), XaAtom, 32, PropModeReplace, type, 1);
            _ = XChangeProperty(display, _xid, XInternAtom(display, "_NET_WM_STRUT_PARTIAL", 0), XaCardinal, 32, PropModeReplace, strut, 12);
            _ = XChangeProperty(display, _xid, XInternAtom(display, "_NET_WM_STRUT", 0), XaCardinal, 32, PropModeReplace, strut, 4);
        });
        return bar;
    }

    public override void Release()
    {
        lock (_pointerGate)
        {
            if (_pointerDisplay != IntPtr.Zero)
                _ = XCloseDisplay(_pointerDisplay);
            _pointerDisplay = IntPtr.Zero;
        }

        lock (Gate)
            Reserved.Remove(this);

        if (_applied == null)
            return;

        _applied = null;

        // The type stays: a window that is docked no more is replaced by a new one.
        WithDisplay(display =>
        {
            _ = XDeleteProperty(display, _xid, XInternAtom(display, "_NET_WM_STRUT_PARTIAL", 0));
            _ = XDeleteProperty(display, _xid, XInternAtom(display, "_NET_WM_STRUT", 0));
        });
    }

    public override (PixelPoint Position, bool IsPressed)? Pointer()
    {
        lock (_pointerGate)
        {
            if (_noPointer)
                return null;

            try
            {
                if (_pointerDisplay == IntPtr.Zero)
                    _pointerDisplay = XOpenDisplay(IntPtr.Zero);
                if (_pointerDisplay == IntPtr.Zero)
                    return null;

                // Zero when the pointer is on another X screen.
                if (XQueryPointer(_pointerDisplay, XDefaultRootWindow(_pointerDisplay), out _, out _, out int x, out int y, out _, out _, out uint mask) == 0)
                    return null;

                return (new PixelPoint(x, y), (mask & (Button1Mask | Button3Mask)) != 0);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _noPointer = true;
                Console.WriteLine($"[DesktopDeck] Cannot hide the deck automatically: {ex.Message}");
                return null;
            }
        }
    }

    /// <summary>Uses an own connection: properties of a window can be set from any client.</summary>
    private static void WithDisplay(Action<IntPtr> action)
    {
        try
        {
            IntPtr display = XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero)
            {
                Console.WriteLine("[DesktopDeck] Cannot dock the deck: no X display.");
                return;
            }

            try
            {
                action(display);
            }
            finally
            {
                // Sends what is still queued.
                _ = XCloseDisplay(display);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Console.WriteLine($"[DesktopDeck] Cannot dock the deck: {ex.Message}");
        }
    }

    [LibraryImport(LibX11)]
    private static partial IntPtr XOpenDisplay(IntPtr name);

    [LibraryImport(LibX11)]
    private static partial int XCloseDisplay(IntPtr display);

    [LibraryImport(LibX11)]
    private static partial IntPtr XDefaultRootWindow(IntPtr display);

    [LibraryImport(LibX11)]
    private static partial int XQueryPointer(IntPtr display, IntPtr window, out IntPtr root, out IntPtr child,
        out int rootX, out int rootY, out int windowX, out int windowY, out uint mask);

    [LibraryImport(LibX11)]
    private static partial int XDefaultScreen(IntPtr display);

    [LibraryImport(LibX11)]
    private static partial int XDisplayWidth(IntPtr display, int screen);

    [LibraryImport(LibX11)]
    private static partial int XDisplayHeight(IntPtr display, int screen);

    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nuint XInternAtom(IntPtr display, string name, int onlyIfExists);

    /// <summary>With a format of 32, the data are C longs, not 32-bit values.</summary>
    [LibraryImport(LibX11)]
    private static partial int XChangeProperty(IntPtr display, IntPtr window, nuint property, nuint type, int format, int mode,
        [In] nint[] data, int count);

    [LibraryImport(LibX11)]
    private static partial int XDeleteProperty(IntPtr display, IntPtr window, nuint property);
}
