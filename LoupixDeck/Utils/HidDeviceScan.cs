using LoupixDeck.LoupedeckDevice.MxKeypad;
using LoupixDeck.Registry;

namespace LoupixDeck.Utils;

/// <summary>
/// Finds the connected devices of a model that is a USB HID device. They are on no serial
/// port, so <see cref="SerialDeviceHelper"/> never lists them; this is their half of the scan
/// behind <see cref="ActiveDeviceResolver"/> and hot-plug.
///
/// The scan runs again and again while the application is up, and a device that is missing
/// from two of them in a row is taken down. So it errs on the side of what it saw last: a list
/// that cannot be read keeps the last result, and a serial number that was read once stays
/// with its device while that is plugged in.
/// </summary>
public sealed class HidDeviceScan(
    DeviceRegistry.DeviceInfo model,
    Func<IReadOnlyList<MxKeypadHidInterface>> listNodes)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _serials = new(StringComparer.OrdinalIgnoreCase);
    private List<ResolvedDevice> _last = [];
    private string _lastError;

    /// <summary>The scan for the MX Creative Keypad, the only HID model so far.</summary>
    public static HidDeviceScan Keypad { get; } = new(
        DeviceRegistry.SupportedDevices.First(d => d.IsHid && d.DeviceType == typeof(LoupedeckDevice.Device.MxCreativeKeypadDevice)),
        HidSharpMxKeypadTransport.ListInterfaces);

    /// <summary>Every connected device of a HID model. Never throws.</summary>
    public static List<ResolvedDevice> ListConnected() => Keypad.Scan();

    /// <summary>The connected devices of this model, one entry per unit. Never throws.</summary>
    public List<ResolvedDevice> Scan()
    {
        IReadOnlyList<MxKeypadHidInterface> nodes;
        try
        {
            nodes = listNodes() ?? [];
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                // Said once per cause: the scan repeats every few hundred milliseconds at times.
                if (!string.Equals(ex.Message, _lastError, StringComparison.Ordinal))
                {
                    _lastError = ex.Message;
                    Console.WriteLine($"[HidScan] The HID devices could not be listed: {ex.Message}");
                }

                return [.. _last];
            }
        }

        lock (_gate)
        {
            _lastError = null;

            List<ResolvedDevice> found = [];
            HashSet<string> present = new(StringComparer.OrdinalIgnoreCase);
            foreach (IReadOnlyList<MxKeypadHidInterface> unit in MxKeypadHidSelection.Keypads(nodes))
            {
                string key = MxKeypadHidSelection.DeviceKey(unit[0].Path);
                present.Add(key);

                // The serial number decides which config a unit gets. One scan that fails to
                // read it must not turn the unit into a different one.
                string serial = MxKeypadHidSelection.SerialOf(unit);
                if (serial.Length > 0)
                    _serials[key] = serial;
                else
                    _serials.TryGetValue(key, out serial);

                ResolvedDevice device = new(model, string.IsNullOrEmpty(serial) ? null : serial);
                if (!found.Any(f => string.Equals(f.ScopeKey, device.ScopeKey, StringComparison.OrdinalIgnoreCase)))
                    found.Add(device);
            }

            foreach (string gone in _serials.Keys.Where(k => !present.Contains(k)).ToList())
                _serials.Remove(gone);

            _last = found;
            return [.. found];
        }
    }
}
