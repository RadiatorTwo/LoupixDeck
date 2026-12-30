namespace LoupixDeck.Utils;

/// <summary>One hidraw node of a HID device, as sysfs describes it.</summary>
/// <param name="DevNode">The node, such as /dev/hidraw3.</param>
/// <param name="Vid">The vendor id, four lower case hex digits.</param>
/// <param name="Pid">The product id, four lower case hex digits.</param>
/// <param name="Serial">The serial number the device reports; empty when it reports none.</param>
/// <param name="Unit">
/// What the nodes of one physical device have in common. A device with several HID interfaces
/// gets one node for each, and they share this value.
/// </param>
public sealed record LinuxHidRawNode(string DevNode, string Vid, string Pid, string Serial, string Unit);

/// <summary>
/// Lists the hidraw nodes of this machine from sysfs, for the Linux diagnostics. Nothing is
/// opened: a device the app is talking to must not be disturbed by a diagnostic run.
/// </summary>
public static class LinuxHidRawNodes
{
    private const string ClassPath = "/sys/class/hidraw";

    /// <summary>Every hidraw node whose description can be read. Empty on other systems.</summary>
    public static IReadOnlyList<LinuxHidRawNode> List()
    {
        List<LinuxHidRawNode> nodes = [];

        try
        {
            if (!Directory.Exists(ClassPath))
            {
                return nodes;
            }

            foreach (string directory in Directory.EnumerateDirectories(ClassPath))
            {
                string name = Path.GetFileName(directory);

                try
                {
                    LinuxHidRawNode node = Parse($"/dev/{name}",
                        File.ReadAllText(Path.Combine(directory, "device", "uevent")));

                    if (node != null)
                    {
                        nodes.Add(node);
                    }
                }
                catch (Exception)
                {
                    // The device was unplugged while it was being read.
                }
            }
        }
        catch (Exception)
        {
            // sysfs is not readable here. The diagnostics then list no HID device.
        }

        return nodes;
    }

    /// <summary>
    /// Reads the uevent text of a HID device, the file "device/uevent" of its hidraw node. The
    /// kernel writes one KEY=value per line; HID_ID is "bus:vendor:product" in hex, each number
    /// padded with zeros, HID_UNIQ the serial number and HID_PHYS the port and the interface
    /// ("usb-0000:00:14.0-2/input1"). Returns null when the text names no vendor and product.
    /// </summary>
    public static LinuxHidRawNode Parse(string devNode, string uevent)
    {
        if (string.IsNullOrEmpty(uevent))
        {
            return null;
        }

        string id = null;
        string serial = string.Empty;
        string port = null;

        foreach (string line in uevent.Split('\n'))
        {
            string trimmed = line.Trim();
            int split = trimmed.IndexOf('=');

            if (split <= 0)
            {
                continue;
            }

            string value = trimmed[(split + 1)..].Trim();

            switch (trimmed[..split])
            {
                case "HID_ID":
                    id = value;
                    break;
                case "HID_UNIQ":
                    serial = value;
                    break;
                case "HID_PHYS":
                    port = value;
                    break;
            }
        }

        string[] parts = id?.Split(':');

        if (parts is not { Length: 3 })
        {
            return null;
        }

        string vid = LastFourHex(parts[1]);
        string pid = LastFourHex(parts[2]);

        if ((vid == null) || (pid == null))
        {
            return null;
        }

        // Without a port the node stands for itself: two of them are then never taken for one device.
        string unit = devNode;

        if (!string.IsNullOrEmpty(port))
        {
            int inputPart = port.LastIndexOf("/input", StringComparison.Ordinal);
            unit = inputPart > 0 ? port[..inputPart] : port;
        }

        return new LinuxHidRawNode(devNode, vid, pid, serial, unit);
    }

    private static string LastFourHex(string number)
    {
        if ((number.Length < 4) || !number.All(Uri.IsHexDigit))
        {
            return null;
        }

        return number[^4..].ToLowerInvariant();
    }
}
