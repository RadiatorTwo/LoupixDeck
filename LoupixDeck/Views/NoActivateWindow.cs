using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;

namespace LoupixDeck.Views;

/// <summary>
/// Keeps a window from taking the focus when it is clicked, so a deck on the screen sends keys to the app
/// in front instead of to itself, and does not count as the active app. Windows and X11; elsewhere the
/// window takes the focus as usual.
/// </summary>
public static partial class NoActivateWindow
{
    private const int GwlExStyle = -20;
    private const long WsExNoActivate = 0x08000000;

    // X11: flags of XWMHints and its layout up to the field that is set.
    private const long InputHint = 1;

    private static bool _reported;

    /// <summary>Applies it to an open window. False when the platform cannot.</summary>
    public static bool Apply(Window window)
    {
        if (window.TryGetPlatformHandle() is not { } handle)
            return Unsupported("the window has no native handle");

        try
        {
            if (OperatingSystem.IsWindows() && handle.HandleDescriptor == "HWND")
                return ApplyWindows(handle.Handle);
            if (OperatingSystem.IsLinux() && handle.HandleDescriptor == "XID")
                return ApplyX11(handle.Handle);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return Unsupported(ex.Message);
        }

        return Unsupported($"{handle.HandleDescriptor} windows are not supported");
    }

    private static bool Unsupported(string reason)
    {
        if (!_reported)
        {
            _reported = true;
            Console.WriteLine($"[DesktopDeck] The deck window takes the focus when clicked: {reason}.");
        }

        return false;
    }

    private static bool ApplyWindows(IntPtr hwnd)
    {
        // The window belongs to Avalonia; nothing here is released.
        long style = (long)GetWindowLongPtrW(hwnd, GwlExStyle);
        if ((style & WsExNoActivate) != 0)
            return true;

        Marshal.SetLastPInvokeError(0);
        IntPtr previous = SetWindowLongPtrW(hwnd, GwlExStyle, (IntPtr)(style | WsExNoActivate));
        return previous != IntPtr.Zero || Marshal.GetLastPInvokeError() == 0;
    }

    private static bool ApplyX11(IntPtr window)
    {
        // An own connection: properties of a window can be set from any client.
        IntPtr display = XOpenDisplay(IntPtr.Zero);
        if (display == IntPtr.Zero)
            return Unsupported("no X display");

        try
        {
            IntPtr hints = XAllocWMHints();
            if (hints == IntPtr.Zero)
                return Unsupported("XAllocWMHints failed");

            try
            {
                // Keep what the toolkit set, and only turn the input hint off.
                IntPtr current = XGetWMHints(display, window);
                if (current != IntPtr.Zero)
                {
                    XWMHints copy = Marshal.PtrToStructure<XWMHints>(current);
                    Marshal.StructureToPtr(copy, hints, false);
                    _ = XFree(current);
                }

                XWMHints value = Marshal.PtrToStructure<XWMHints>(hints);
                value.Flags |= (IntPtr)InputHint;
                value.Input = 0;
                Marshal.StructureToPtr(value, hints, false);
                _ = XSetWMHints(display, window, hints);
                _ = XFlush(display);
                return true;
            }
            finally
            {
                _ = XFree(hints);
            }
        }
        finally
        {
            _ = XCloseDisplay(display);
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [LibraryImport("libX11.so.6")]
    private static partial IntPtr XOpenDisplay(IntPtr displayName);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(IntPtr display);

    [LibraryImport("libX11.so.6")]
    private static partial IntPtr XAllocWMHints();

    [LibraryImport("libX11.so.6")]
    private static partial IntPtr XGetWMHints(IntPtr display, IntPtr window);

    [LibraryImport("libX11.so.6")]
    private static partial int XSetWMHints(IntPtr display, IntPtr window, IntPtr hints);

    [LibraryImport("libX11.so.6")]
    private static partial int XFree(IntPtr data);

    [LibraryImport("libX11.so.6")]
    private static partial int XFlush(IntPtr display);

    /// <summary>XWMHints of Xutil.h: <c>long flags; Bool input; int initial_state; Pixmap icon_pixmap;
    /// Window icon_window; int icon_x, icon_y; Pixmap icon_mask; XID window_group;</c></summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct XWMHints
    {
        public IntPtr Flags;
        public int Input;
        public int InitialState;
        public IntPtr IconPixmap;
        public IntPtr IconWindow;
        public int IconX;
        public int IconY;
        public IntPtr IconMask;
        public IntPtr WindowGroup;
    }
}
