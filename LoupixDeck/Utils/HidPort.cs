namespace LoupixDeck.Utils;

/// <summary>
/// What stands in the place of a serial port for a USB HID device. Such a device has no port:
/// it is found by its USB ids, and among several of a kind by its serial number. The name is
/// only there because every device carries one, in its config and in the log.
/// </summary>
public static class HidPort
{
    /// <summary>Tells these names from serial ports.</summary>
    public const string Scheme = "hid:";

    /// <summary>
    /// The name of the device with these USB ids: <c>hid:046d:c354</c>, followed by
    /// <c>:serial</c> for one that is told apart by its serial number.
    /// </summary>
    public static string For(string vendorId, string productId, string serial = null)
    {
        string ids = $"{Scheme}{vendorId?.Trim().ToLowerInvariant()}:{productId?.Trim().ToLowerInvariant()}";
        return string.IsNullOrWhiteSpace(serial) ? ids : $"{ids}:{serial.Trim()}";
    }

    public static bool IsHidPort(string port) =>
        port != null && port.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>The serial number in a name made by <see cref="For"/>, or null: then any device of the kind is taken.</summary>
    public static string SerialOf(string port)
    {
        if (!IsHidPort(port))
            return null;

        // hid:<vendor>:<product>[:<serial>], and a serial number may hold colons of its own.
        string[] parts = port[Scheme.Length..].Split(':', 3);
        if (parts.Length < 3)
            return null;

        string serial = parts[2].Trim();
        return serial.Length == 0 ? null : serial;
    }
}
