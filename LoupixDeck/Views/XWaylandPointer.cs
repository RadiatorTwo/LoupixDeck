using System.Runtime.InteropServices;

namespace LoupixDeck.Views;

/// <summary>How far XWayland can be trusted about the pointer.</summary>
public static partial class XWaylandPointer
{
    private const string LibX11 = "libX11.so.6";
    private const string LibXi = "libXi.so.6";
    private const int AllDevices = 0;
    private const int MasterPointer = 1;

    /// <summary>The device XWayland uses for movements that come without a distance.</summary>
    private const string AbsoluteDevice = "xwayland-pointer";

    /// <summary>
    /// Whether the pointer may long be elsewhere without XWayland telling. That is so after a movement of an
    /// absolute pointer, such as that of a virtual machine or a tablet: XWayland drops that it went to a
    /// window of a Wayland app. It is also so before the first movement over an X11 window: the pointer is
    /// said to be in the middle of the desktop then.
    /// </summary>
    public static unsafe bool MayBeElsewhere()
    {
        try
        {
            IntPtr display = XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero)
                return false;

            DeviceInfo* devices = null;
            try
            {
                // A client that does not say which version it speaks is not answered.
                (int major, int minor) = (2, 0);
                if (XIQueryVersion(display, ref major, ref minor) != 0)
                    return false;

                devices = XIQueryDevice(display, AllDevices, out int count);
                if (devices == null)
                    return false;

                ReadOnlySpan<DeviceInfo> all = new(devices, count);
                foreach (DeviceInfo master in all)
                {
                    if (master.Use != MasterPointer || master.ClassCount == 0)
                        continue;

                    // The master takes over what the device can do that moved it last.
                    int source = master.Classes[0]->SourceId;
                    if (source == master.DeviceId)
                        return true;

                    foreach (DeviceInfo device in all)
                    {
                        if (device.DeviceId == source)
                            return Marshal.PtrToStringUTF8(device.Name)?.StartsWith(AbsoluteDevice, StringComparison.Ordinal) == true;
                    }
                }

                return false;
            }
            finally
            {
                if (devices != null)
                    XIFreeDeviceInfo(devices);
                _ = XCloseDisplay(display);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [LibraryImport(LibX11)]
    private static partial IntPtr XOpenDisplay(IntPtr name);

    [LibraryImport(LibX11)]
    private static partial int XCloseDisplay(IntPtr display);

    [LibraryImport(LibXi)]
    private static partial int XIQueryVersion(IntPtr display, ref int major, ref int minor);

    [LibraryImport(LibXi)]
    private static unsafe partial DeviceInfo* XIQueryDevice(IntPtr display, int deviceId, out int count);

    [LibraryImport(LibXi)]
    private static unsafe partial void XIFreeDeviceInfo(DeviceInfo* info);

    /// <summary>XIDeviceInfo of XInput2.h.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DeviceInfo
    {
        public int DeviceId;
        public IntPtr Name;
        public int Use;
        public int Attachment;
        public int Enabled;
        public int ClassCount;
        public ClassInfo** Classes;
    }

    /// <summary>XIAnyClassInfo of XInput2.h.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ClassInfo
    {
        public int Type;
        public int SourceId;
    }
}
