using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Views;

/// <summary>Makes a window a dock of an X11 window manager, which reserves space through its struts. The
/// window manager also puts it below full screen windows.</summary>
public partial class X11EdgeReservation(Window window) : ScreenEdgeReservation
{
    private const string LibX11 = "libX11.so.6";
    private const uint Button1Mask = 1 << 8;
    private const uint Button3Mask = 1 << 10;
    private const int IsViewable = 2;
    private const uint AllDesktops = 0xFFFFFFFF;
    private const int PropModeReplace = 0;
    private const nuint CwOverrideRedirect = 1 << 9;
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

    /// <summary>What the panels leave free on a screen.</summary>
    protected virtual PixelRect WorkingAreaOf(Screen screen) => screen.WorkingArea;

    /// <summary>Whether the window goes to its place without being asked for by the window manager.</summary>
    protected virtual bool IsUnmanaged => false;

    public override PixelRect Reserve(DeckDock edge, Screen screen, int thickness, bool overlay)
    {
        PixelRect bar;
        lock (Gate)
        {
            (DeckDock, PixelRect)? own = Reserved.TryGetValue(this, out (DeckDock Edge, PixelRect Bar) mine) ? mine : null;
            PixelRect area = DeckDockLayout.FreeArea(screen.Bounds, WorkingAreaOf(screen), own,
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

            // Only looked at when the window appears.
            if (IsUnmanaged)
            {
                WindowOverride attributes = new() { OverrideRedirect = 1 };
                _ = XChangeWindowAttributes(display, _xid, CwOverrideRedirect, ref attributes);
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

    public override (PixelPoint Position, bool IsPressed)? Pointer() =>
        QueryPointer() is { } pointer ? (pointer.Position, pointer.IsPressed) : null;

    /// <summary>Asks the X server for the pointer.</summary>
    /// <returns>Where it is, whether a button is held, and whether it is over any window but the desktop.</returns>
    protected (PixelPoint Position, bool IsPressed, bool IsOverWindow)? QueryPointer()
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
                if (XQueryPointer(_pointerDisplay, XDefaultRootWindow(_pointerDisplay), out _, out IntPtr child, out int x, out int y, out _, out _, out uint mask) == 0)
                    return null;

                return (new PixelPoint(x, y), (mask & (Button1Mask | Button3Mask)) != 0, child != IntPtr.Zero);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _noPointer = true;
                Console.WriteLine($"[DesktopDeck] Cannot hide the deck automatically: {ex.Message}");
                return null;
            }
        }
    }

    /// <summary>Asks for the window that is on top there. A window may be gone before it is asked for, which
    /// the error handler of the toolkit ignores.</summary>
    public override bool IsFullscreenAt(PixelPoint point)
    {
        lock (_pointerGate)
        {
            // Opened by Pointer, which tells where to look.
            if (_noPointer || _pointerDisplay == IntPtr.Zero)
                return false;

            IntPtr display = _pointerDisplay;
            IntPtr root = XDefaultRootWindow(display);
            nuint stateAtom = XInternAtom(display, "_NET_WM_STATE", 0);
            nuint hiddenAtom = XInternAtom(display, "_NET_WM_STATE_HIDDEN", 0);
            nuint fullscreenAtom = XInternAtom(display, "_NET_WM_STATE_FULLSCREEN", 0);
            nuint desktopAtom = XInternAtom(display, "_NET_WM_DESKTOP", 0);
            nuint[] current = ReadLongs(display, root, XInternAtom(display, "_NET_CURRENT_DESKTOP", 0));

            // The topmost window is the last one.
            nuint[] windows = ReadLongs(display, root, XInternAtom(display, "_NET_CLIENT_LIST_STACKING", 0));
            for (int i = windows.Length - 1; i >= 0; i--)
            {
                IntPtr candidate = (IntPtr)windows[i];
                if (XGetWindowAttributes(display, candidate, out WindowAttributes attributes) == 0 || attributes.MapState != IsViewable ||
                    XTranslateCoordinates(display, candidate, root, 0, 0, out int x, out int y, out _) == 0 ||
                    !new PixelRect(x, y, attributes.Width, attributes.Height).ContainsExclusive(point))
                {
                    continue;
                }

                // Some window managers keep minimized windows and those of other workspaces mapped.
                nuint[] state = ReadLongs(display, candidate, stateAtom);
                nuint[] desktop = ReadLongs(display, candidate, desktopAtom);
                bool elsewhere = current.Length > 0 && desktop.Length > 0 && (uint)desktop[0] != AllDesktops && desktop[0] != current[0];
                if (elsewhere || state.Contains(hiddenAtom))
                    continue;

                return state.Contains(fullscreenAtom);
            }

            return false;
        }
    }

    /// <summary>A property with a format of 32, which Xlib returns as C longs.</summary>
    private static nuint[] ReadLongs(IntPtr display, IntPtr window, nuint property)
    {
        int status = XGetWindowProperty(display, window, property, 0, 1 << 16, 0, 0, out _, out int format, out nuint count, out _, out IntPtr data);
        if (data == IntPtr.Zero)
            return [];

        try
        {
            if (status != 0 || format != 32)
                return [];

            nuint[] values = new nuint[(int)count];
            for (int i = 0; i < values.Length; i++)
                values[i] = (nuint)Marshal.ReadIntPtr(data, i * IntPtr.Size);
            return values;
        }
        finally
        {
            _ = XFree(data);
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
    private static partial int XGetWindowAttributes(IntPtr display, IntPtr window, out WindowAttributes attributes);

    [LibraryImport(LibX11)]
    private static partial int XTranslateCoordinates(IntPtr display, IntPtr source, IntPtr destination, int sourceX, int sourceY,
        out int x, out int y, out IntPtr child);

    [LibraryImport(LibX11)]
    private static partial int XGetWindowProperty(IntPtr display, IntPtr window, nuint property, nint offset, nint length, int delete,
        nuint requestedType, out nuint actualType, out int actualFormat, out nuint count, out nuint bytesAfter, out IntPtr data);

    [LibraryImport(LibX11)]
    private static partial int XFree(IntPtr data);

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
    private static partial int XChangeWindowAttributes(IntPtr display, IntPtr window, nuint mask, ref WindowOverride attributes);

    [LibraryImport(LibX11)]
    private static partial int XDeleteProperty(IntPtr display, IntPtr window, nuint property);

    /// <summary>XSetWindowAttributes of Xlib.h, of which only one field is used.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowOverride
    {
        public nuint BackgroundPixmap;
        public nuint BackgroundPixel;
        public nuint BorderPixmap;
        public nuint BorderPixel;
        public int BitGravity;
        public int WinGravity;
        public int BackingStore;
        public nuint BackingPlanes;
        public nuint BackingPixel;
        public int SaveUnder;
        public nint EventMask;
        public nint DoNotPropagateMask;
        public int OverrideRedirect;
        public nuint Colormap;
        public nuint Cursor;
    }

    /// <summary>XWindowAttributes of Xlib.h.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowAttributes
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int BorderWidth;
        public int Depth;
        public IntPtr Visual;
        public IntPtr Root;
        public int Class;
        public int BitGravity;
        public int WinGravity;
        public int BackingStore;
        public nuint BackingPlanes;
        public nuint BackingPixel;
        public int SaveUnder;
        public nuint Colormap;
        public int MapInstalled;
        public int MapState;
        public nint AllEventMasks;
        public nint YourEventMask;
        public nint DoNotPropagateMask;
        public int OverrideRedirect;
        public IntPtr Screen;
    }
}
