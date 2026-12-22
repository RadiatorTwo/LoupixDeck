using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Views;

/// <summary>Makes a window an application desktop toolbar ("appbar") of the Windows shell.</summary>
public sealed partial class WindowsEdgeReservation : ScreenEdgeReservation
{
    private const uint AbmNew = 0;
    private const uint AbmRemove = 1;
    private const uint AbmQueryPos = 2;
    private const uint AbmSetPos = 3;
    private const uint AbmActivate = 6;
    private const uint AbmWindowPosChanged = 9;

    // Sent by the shell in wParam of the callback message.
    private const int AbnPosChanged = 1;
    private const int AbnFullscreenApp = 2;

    private const uint WmActivate = 0x0006;
    private const uint WmWindowPosChanged = 0x0047;

    private const int VkLButton = 0x01;
    private const int VkRButton = 0x02;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;

    private static readonly IntPtr HwndTop = IntPtr.Zero;
    private static readonly IntPtr HwndBottom = 1;
    private static readonly IntPtr HwndTopmost = -1;

    private readonly Window _window;
    private readonly uint _callbackMessage = RegisterWindowMessageW("LoupixDeck.DesktopDeck.AppBar");

    // Broadcast when the shell starts anew: it knows none of its appbars then.
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    private readonly Lock _gate = new();

    // The window that is registered with the shell, or zero.
    private IntPtr _registered;
    private (DeckDock Edge, PixelRect Bar)? _reserved;
    private bool _covered;

    public WindowsEdgeReservation(Window window)
    {
        _window = window;
        Win32Properties.AddWndProcHookCallback(window, OnWindowMessage);
    }

    public override PixelRect Reserve(DeckDock edge, Screen screen, int thickness, bool overlay)
    {
        PixelRect wanted = DeckDockLayout.Bar(edge, screen.Bounds, thickness);
        if (_window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } handle)
            return wanted;

        lock (_gate)
        {
            // The shell has no way to give back only the space.
            if (overlay && _reserved != null)
                Release();

            // Also registered without space, to be told about full screen apps and the taskbar.
            AppBarData data = NewData(handle.Handle);
            if (_registered == IntPtr.Zero)
            {
                data.CallbackMessage = _callbackMessage;
                if (SHAppBarMessage(AbmNew, ref data) == 0)
                {
                    Console.WriteLine("[DesktopDeck] Windows did not accept the deck as a docked bar.");
                    return wanted;
                }

                _registered = handle.Handle;
                _reserved = null;
            }

            // The shell moves the bar away from the taskbar and other bars, and only at its outer edge.
            data.Edge = edge switch
            {
                DeckDock.Left => 0,
                DeckDock.Top => 1,
                DeckDock.Right => 2,
                _ => 3
            };
            data.Rect = NativeRect.From(wanted);
            _ = SHAppBarMessage(AbmQueryPos, ref data);
            PixelRect bar = DeckDockLayout.Bar(edge, data.Rect.ToPixelRect(), thickness);

            if (overlay)
                return bar;

            // Setting the same place again would notify the other bars for nothing.
            if (_reserved == (edge, bar))
                return bar;

            data.Rect = NativeRect.From(bar);
            _ = SHAppBarMessage(AbmSetPos, ref data);
            bar = data.Rect.ToPixelRect();
            _reserved = (edge, bar);
            return bar;
        }
    }

    /// <summary>Avalonia resizes with SetWindowPlacement, which keeps windows out of the reserved space, so
    /// the bar would jump below or beside itself.</summary>
    public override bool Move(PixelRect bar) =>
        _window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle &&
        SetWindowPos(handle.Handle, IntPtr.Zero, bar.X, bar.Y, bar.Width, bar.Height, SwpNoZOrder | SwpNoActivate);

    public override bool IsCovered => _covered;

    public override (PixelPoint Position, bool IsPressed)? Pointer()
    {
        if (!GetCursorPos(out NativePoint point))
            return null;

        bool pressed = GetAsyncKeyState(VkLButton) < 0 || GetAsyncKeyState(VkRButton) < 0;
        return (new PixelPoint(point.X, point.Y), pressed);
    }

    public override void Release()
    {
        lock (_gate)
        {
            if (_registered == IntPtr.Zero)
                return;

            AppBarData data = NewData(_registered);
            _registered = IntPtr.Zero;
            _reserved = null;
            _covered = false;
            _ = SHAppBarMessage(AbmRemove, ref data);
        }
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Not under the lock: these arrive while SHAppBarMessage runs, on the thread that holds it.
        if (_registered == IntPtr.Zero)
            return IntPtr.Zero;

        if (message == _callbackMessage)
        {
            handled = true;
            if (wParam == AbnPosChanged)
                RaiseInvalidated();
            else if (wParam == AbnFullscreenApp)
                MakeWayForFullscreen(hwnd, lParam != IntPtr.Zero);
        }
        else if (message == _taskbarCreated)
        {
            _registered = IntPtr.Zero;
            RaiseInvalidated();
        }
        else if (message is WmActivate or WmWindowPosChanged)
        {
            AppBarData data = NewData(hwnd);
            _ = SHAppBarMessage(message == WmActivate ? AbmActivate : AbmWindowPosChanged, ref data);
        }

        return IntPtr.Zero;
    }

    /// <summary>A full screen app covers the bar while it runs. Changes only the order of the windows, not
    /// what the user chose for the deck.</summary>
    private void MakeWayForFullscreen(IntPtr hwnd, bool fullscreen)
    {
        _covered = fullscreen;
        IntPtr after = fullscreen ? HwndBottom : _window.Topmost ? HwndTopmost : HwndTop;
        // Without the hidden owner a window without a taskbar button has: it keeps the window from getting
        // back above the others.
        _ = SetWindowPos(hwnd, after, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
    }

    private static AppBarData NewData(IntPtr hwnd) => new() { Size = (uint)Marshal.SizeOf<AppBarData>(), Window = hwnd };

    [LibraryImport("shell32.dll")]
    private static partial nuint SHAppBarMessage(uint message, ref AppBarData data);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out NativePoint point);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public static NativeRect From(PixelRect rect) => new() { Left = rect.X, Top = rect.Y, Right = rect.Right, Bottom = rect.Bottom };

        public readonly PixelRect ToPixelRect() => new(Left, Top, Right - Left, Bottom - Top);
    }

    /// <summary>APPBARDATA of shellapi.h.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public IntPtr Window;
        public uint CallbackMessage;
        public uint Edge;
        public NativeRect Rect;
        public IntPtr LParam;
    }
}
