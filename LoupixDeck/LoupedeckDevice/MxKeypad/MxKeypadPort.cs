namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>
/// What stands in the place of a serial port for a keypad. A USB HID device has no port: it is
/// found by its USB ids, and among several by its serial number. The name is only there
/// because every device carries one, in its config and in the log.
/// </summary>
public static class MxKeypadPort
{
    /// <summary>Tells these names from serial ports.</summary>
    public const string Scheme = "hid:";

    private const string Ids = "046d:c354";

    /// <summary>The name of the keypad with this serial number, or of the only one when it has none.</summary>
    public static string For(string serial) =>
        string.IsNullOrWhiteSpace(serial) ? Scheme + Ids : $"{Scheme}{Ids}:{serial.Trim()}";

    public static bool IsHidPort(string port) =>
        port != null && port.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>The serial number in a name made by <see cref="For"/>, or null: then any keypad is taken.</summary>
    public static string SerialOf(string port)
    {
        if (!IsHidPort(port))
            return null;

        string rest = port[Scheme.Length..];
        if (!rest.StartsWith(Ids, StringComparison.OrdinalIgnoreCase))
            return null;

        rest = rest[Ids.Length..].TrimStart(':').Trim();
        return rest.Length == 0 ? null : rest;
    }
}
