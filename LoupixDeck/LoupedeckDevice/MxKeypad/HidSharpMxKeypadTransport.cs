using System.Collections.Concurrent;
using HidSharp;
using HidSharp.Reports;

namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>
/// The keypad over USB, through HidSharp.
///
/// It has run on a keypad under Windows. NOT VERIFIED ON HARDWARE under Linux and macOS.
/// What it builds on and where that comes from:
/// <list type="bullet">
/// <item>Windows needs one handle per collection, each for its own report, and reports arrive on
/// two of them: HID++ answers on one, the LCD keys and image answers on another (OpenLogi,
/// crates/openlogi-hid/src/transport/windows.rs). Every opened node that sends anything is
/// therefore read.</item>
/// <item>Linux (/dev/hidraw*) and macOS show a single node that takes every report (keydeck and
/// node-logitech-mx-creative-console open one handle by vendor and product id).</item>
/// <item>HidSharp writes a 4095 byte report in one piece. Its source has no smaller limit, but
/// on macOS it takes the longest report from the device's elements and may come out with 0
/// when it finds no output element; the keypad then cannot be used there.</item>
/// </list>
/// </summary>
public sealed class HidSharpMxKeypadTransport(string serial = null) : IMxKeypadTransport
{
    private const int WriteTimeoutMs = 2000;

    /// <summary>How long a read waits before it looks whether the transport was closed.</summary>
    private const int ReadPollMs = 500;

    /// <summary>An empty report in the inbox wakes a waiting <see cref="TryRead"/> when the keypad is gone.</summary>
    private static readonly byte[] Wake = [];

    private readonly BlockingCollection<byte[]> _inbox = [];
    private readonly List<HidStream> _streams = [];
    private HidStream _hidpp;
    private HidStream _events;
    private HidStream _images;
    private volatile Exception _failure;
    private volatile bool _disposed;

    /// <inheritdoc />
    public string Description { get; private set; } = "MX Creative Keypad";

    /// <summary>
    /// The HID nodes of every connected keypad. Empty when there is none; throws when the
    /// system's device list cannot be read at all.
    /// </summary>
    public static List<MxKeypadHidInterface> ListInterfaces() => Enumerate().Select(e => e.Info).ToList();

    /// <summary>
    /// Only the paths of those nodes, without asking the devices anything. For a watcher
    /// that has to notice a keypad being plugged in or pulled.
    /// </summary>
    public static List<string> ListPaths() =>
        DeviceList.Local.GetHidDevices(MxKeypadProtocol.VendorId, MxKeypadProtocol.ProductId)
            .Select(device => device.DevicePath)
            .ToList();

    /// <inheritdoc />
    public void Open()
    {
        List<(MxKeypadHidInterface Info, HidDevice Device)> found;
        try
        {
            found = Enumerate();
        }
        catch (Exception ex)
        {
            throw new MxKeypadTransportException(MxKeypadTransportError.Failed,
                $"The HID devices could not be listed: {ex.Message}", ex);
        }

        if (found.Count == 0)
            throw new MxKeypadTransportException(MxKeypadTransportError.NotFound, "No MX Creative Keypad is connected.");

        List<MxKeypadHidInterface> interfaces = found.Select(f => f.Info).ToList();
        MxKeypadHidRoles roles = MxKeypadHidSelection.Select(interfaces, serial);
        if (roles == null)
        {
            throw new MxKeypadTransportException(MxKeypadTransportError.Failed,
                "The keypad's HID nodes do not offer the reports this driver needs (20 bytes both ways, " +
                $"32 bytes in, 4095 bytes out). Found: {MxKeypadHidSelection.Describe(interfaces)}");
        }

        Console.WriteLine($"[MxKeypad] HID nodes: {MxKeypadHidSelection.Describe(interfaces)}");

        try
        {
            _hidpp = OpenNode(roles.Hidpp, found);
            _events = ReferenceEquals(roles.Events, roles.Hidpp) ? _hidpp : OpenNode(roles.Events, found);
            _images = ReferenceEquals(roles.Images, roles.Hidpp) ? _hidpp
                : ReferenceEquals(roles.Images, roles.Events) ? _events
                : OpenNode(roles.Images, found);
        }
        catch
        {
            Dispose();
            throw;
        }

        string serialNumber = MxKeypadHidSelection.SerialOf(interfaces);
        Description = string.IsNullOrEmpty(serialNumber)
            ? "MX Creative Keypad"
            : $"MX Creative Keypad {serialNumber}";

        foreach (HidStream stream in _streams)
        {
            int length = stream.Device.GetMaxInputReportLength();
            if (length <= 0)
                continue;

            new Thread(() => ReadLoop(stream, length)) { IsBackground = true, Name = "MxKeypad-Read" }.Start();
        }
    }

    /// <inheritdoc />
    public void Write(byte[] report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Length == 0)
            throw new ArgumentException("The report is empty.", nameof(report));

        HidStream stream = report[0] switch
        {
            MxKeypadProtocol.ImageReportId => _images,
            MxKeypadProtocol.EventReportId => _events,
            _ => _hidpp
        };
        if (stream == null || _disposed || _failure != null)
            throw Lost(_failure);

        MxKeypadTrace.Out(report);
        try
        {
            stream.Write(report, 0, report.Length);
        }
        catch (Exception ex)
        {
            throw Lost(ex);
        }
    }

    /// <inheritdoc />
    public bool TryRead(int timeoutMs, out byte[] report)
    {
        if (_disposed)
            throw Lost(null);

        // What arrived before the keypad went away is still handed out first.
        if (_inbox.TryTake(out report, Math.Max(0, timeoutMs)) && report.Length > 0)
            return true;

        report = null;
        if (_disposed || _failure != null)
            throw Lost(_failure);

        return false;
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (HidStream stream in _streams)
        {
            try
            {
                stream.Dispose();
            }
            catch
            {
                // Closing a device that is already gone.
            }
        }

        _inbox.Add(Wake);
    }

    private static List<(MxKeypadHidInterface Info, HidDevice Device)> Enumerate()
    {
        List<(MxKeypadHidInterface, HidDevice)> result = [];
        foreach (HidDevice device in DeviceList.Local.GetHidDevices(MxKeypadProtocol.VendorId, MxKeypadProtocol.ProductId))
        {
            result.Add((new MxKeypadHidInterface(
                device.DevicePath,
                Try(device.GetSerialNumber, string.Empty),
                Try(device.GetMaxInputReportLength, 0),
                Try(device.GetMaxOutputReportLength, 0),
                Try(() => ReadUsages(device), null)), device));
        }

        return result;
    }

    /// <summary>
    /// The top level usages. On Windows HidSharp rebuilds the report descriptor from what the
    /// system keeps of it and gives up on some devices, so this is allowed to fail.
    /// </summary>
    private static uint[] ReadUsages(HidDevice device)
    {
        ReportDescriptor descriptor = device.GetReportDescriptor();
        return descriptor.DeviceItems.SelectMany(item => item.Usages.GetAllValues()).Distinct().ToArray();
    }

    private static T Try<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch
        {
            return fallback;
        }
    }

    private HidStream OpenNode(MxKeypadHidInterface node, List<(MxKeypadHidInterface Info, HidDevice Device)> found)
    {
        HidDevice device = found.First(f => ReferenceEquals(f.Info, node)).Device;
        try
        {
            HidStream stream = device.Open();
            stream.ReadTimeout = ReadPollMs;
            stream.WriteTimeout = WriteTimeoutMs;
            _streams.Add(stream);
            return stream;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new MxKeypadTransportException(MxKeypadTransportError.AccessDenied, AccessDeniedText(node), ex);
        }
        catch (Exception ex) when (IsSharingViolation(ex))
        {
            throw new MxKeypadTransportException(MxKeypadTransportError.InUse,
                $"'{node.Path}' is in use by another program (Logi Options+ may hold the keypad).", ex);
        }
        catch (Exception ex) when (IsAccessDenied(ex))
        {
            throw new MxKeypadTransportException(MxKeypadTransportError.AccessDenied, AccessDeniedText(node), ex);
        }
        catch (Exception ex)
        {
            throw new MxKeypadTransportException(MxKeypadTransportError.Failed,
                $"'{node.Path}' could not be opened: {ex.Message}", ex);
        }
    }

    private static string AccessDeniedText(MxKeypadHidInterface node) =>
        OperatingSystem.IsLinux()
            ? $"Permission denied opening '{node.Path}'. Add the hidraw udev rule for 046d:c354 (see README) and " +
              "plug the keypad in again."
            : OperatingSystem.IsMacOS()
                ? $"macOS did not allow opening '{node.Path}'. Allow LoupixDeck under System Settings > Privacy & " +
                  "Security > Input Monitoring, and quit Logi Options+ if it is running."
                : $"Access denied opening '{node.Path}'. Another program may hold the keypad exclusively.";

    // ERROR_SHARING_VIOLATION and ERROR_ACCESS_DENIED as HRESULTs; HidSharp passes them on in its IOException.
    private static bool IsSharingViolation(Exception ex) => ex.HResult == unchecked((int)0x80070020);

    private static bool IsAccessDenied(Exception ex) => ex.HResult == unchecked((int)0x80070005);

    private void ReadLoop(HidStream stream, int length)
    {
        byte[] buffer = new byte[length];
        while (!_disposed)
        {
            int count;
            try
            {
                count = stream.Read(buffer, 0, buffer.Length);
            }
            catch (TimeoutException)
            {
                continue;
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    _failure = ex;
                    _inbox.Add(Wake);
                }

                return;
            }

            if (count <= 0)
                continue;

            byte[] report = buffer.AsSpan(0, count).ToArray();
            MxKeypadTrace.In(report);
            _inbox.Add(report);
        }
    }

    private MxKeypadTransportException Lost(Exception cause) =>
        new(MxKeypadTransportError.Lost,
            cause == null ? $"{Description} was closed." : $"{Description} is gone: {cause.Message}", cause);
}
