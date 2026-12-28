using System.Runtime.InteropServices;
using Avalonia;

namespace LoupixDeck.Views;

/// <summary>
/// A transparent X11 window that is only there to get the pointer. XWayland knows where the pointer is
/// only while it is over an X11 window. It never takes the focus.
/// </summary>
public sealed partial class X11TrapWindow : IDisposable
{
    private const string LibX11 = "libX11.so.6";
    private const int TrueColor = 4;
    private const int InputOutput = 1;
    private const nuint CwBackPixel = 1 << 1;
    private const nuint CwBorderPixel = 1 << 3;
    private const nuint CwOverrideRedirect = 1 << 9;
    private const nuint CwColormap = 1 << 13;
    private const int PropModeReplace = 0;
    private const nuint XaAtom = 4;

    // The atoms of WM_HINTS, WM_NORMAL_HINTS and WM_SIZE_HINTS, which are fixed.
    private const nuint XaWmHints = 35;
    private const nuint XaWmNormalHints = 40;
    private const nuint XaWmSizeHints = 41;

    private IntPtr _display;

    private X11TrapWindow(IntPtr display) => _display = display;

    /// <summary>Shows one. Null when there is no X display or it has no transparent windows.</summary>
    /// <param name="place">Where, in screen pixels.</param>
    /// <param name="managed">Whether the window manager treats it as a dock, which puts it below full screen
    /// windows. Otherwise it goes exactly there, above everything.</param>
    public static X11TrapWindow Show(PixelRect place, bool managed)
    {
        // An own connection: closing it takes the window away.
        IntPtr display = XOpenDisplay(IntPtr.Zero);
        if (display == IntPtr.Zero)
            return null;

        if (XMatchVisualInfo(display, XDefaultScreen(display), 32, TrueColor, out VisualInfo visual) == 0)
        {
            _ = XCloseDisplay(display);
            return null;
        }

        IntPtr root = XDefaultRootWindow(display);
        // All pixels zero, which is fully transparent.
        SetWindowAttributes attributes = new()
        {
            OverrideRedirect = managed ? 0 : 1,
            Colormap = XCreateColormap(display, root, visual.Visual, 0)
        };
        IntPtr window = XCreateWindow(display, root, place.X, place.Y, (uint)place.Width, (uint)place.Height, 0, 32, InputOutput,
            visual.Visual, CwBackPixel | CwBorderPixel | CwOverrideRedirect | CwColormap, ref attributes);
        if (managed)
        {
            SetLongs(display, window, "_NET_WM_WINDOW_TYPE", XaAtom, [(nint)XInternAtom(display, "_NET_WM_WINDOW_TYPE_DOCK", 0)]);

            // USPosition, USSize, PMinSize and PMaxSize: it has this place and this size only.
            nint[] size = new nint[18];
            size[0] = 1 | 2 | 16 | 32;
            (size[1], size[2], size[3], size[4]) = (place.X, place.Y, place.Width, place.Height);
            (size[5], size[6], size[7], size[8]) = (place.Width, place.Height, place.Width, place.Height);
            _ = XChangeProperty(display, window, XaWmNormalHints, XaWmSizeHints, 32, PropModeReplace, size, size.Length);

            // InputHint with an input of 0: it takes no focus.
            nint[] hints = new nint[9];
            hints[0] = 1;
            _ = XChangeProperty(display, window, XaWmHints, XaWmHints, 32, PropModeReplace, hints, hints.Length);
        }

        _ = XMapWindow(display, window);
        _ = XFlush(display);
        return new X11TrapWindow(display);
    }

    public void Dispose()
    {
        if (_display != IntPtr.Zero)
            _ = XCloseDisplay(_display);
        _display = IntPtr.Zero;
    }

    private static void SetLongs(IntPtr display, IntPtr window, string property, nuint type, nint[] values) =>
        _ = XChangeProperty(display, window, XInternAtom(display, property, 0), type, 32, PropModeReplace, values, values.Length);

    [LibraryImport(LibX11)]
    private static partial IntPtr XOpenDisplay(IntPtr name);

    [LibraryImport(LibX11)]
    private static partial int XCloseDisplay(IntPtr display);

    [LibraryImport(LibX11)]
    private static partial int XDefaultScreen(IntPtr display);

    [LibraryImport(LibX11)]
    private static partial IntPtr XDefaultRootWindow(IntPtr display);

    [LibraryImport(LibX11)]
    private static partial int XMatchVisualInfo(IntPtr display, int screen, int depth, int visualClass, out VisualInfo info);

    [LibraryImport(LibX11)]
    private static partial nuint XCreateColormap(IntPtr display, IntPtr window, IntPtr visual, int alloc);

    [LibraryImport(LibX11)]
    private static partial IntPtr XCreateWindow(IntPtr display, IntPtr parent, int x, int y, uint width, uint height, uint borderWidth,
        int depth, uint windowClass, IntPtr visual, nuint valueMask, ref SetWindowAttributes attributes);

    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nuint XInternAtom(IntPtr display, string name, int onlyIfExists);

    /// <summary>With a format of 32, the data are C longs, not 32-bit values.</summary>
    [LibraryImport(LibX11)]
    private static partial int XChangeProperty(IntPtr display, IntPtr window, nuint property, nuint type, int format, int mode,
        [In] nint[] data, int count);

    [LibraryImport(LibX11)]
    private static partial int XMapWindow(IntPtr display, IntPtr window);

    [LibraryImport(LibX11)]
    private static partial int XFlush(IntPtr display);

    /// <summary>XVisualInfo of Xutil.h.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct VisualInfo
    {
        public IntPtr Visual;
        public nuint VisualId;
        public int Screen;
        public int Depth;
        public int Class;
        public nuint RedMask;
        public nuint GreenMask;
        public nuint BlueMask;
        public int ColormapSize;
        public int BitsPerRgb;
    }

    /// <summary>XSetWindowAttributes of Xlib.h.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SetWindowAttributes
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
}
