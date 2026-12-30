using LoupixDeck.Registry;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Diagnostics.Linux;

/// <summary>
/// One supported deck as the system currently sees it: the registry entry it matches, the
/// node it is reachable through, and its USB identity.
/// </summary>
/// <param name="Info">The registry entry for this VID/PID.</param>
/// <param name="DevNode">
/// The /dev/ttyACM* node udev reports for it. For a deck that is driven over USB HID
/// (<see cref="DeviceRegistry.DeviceInfo.IsHid"/>) one of its /dev/hidraw* nodes instead.
/// </param>
/// <param name="Serial">The raw serial. Never reaches a report unshortened.</param>
/// <param name="Aliases">
/// The /dev/serial/by-id links udev created for the same node. The app may have opened the deck
/// through any of them, so a lookup by port name has to know all of them.
/// </param>
internal sealed record LinuxDeckDevice(
    DeviceRegistry.DeviceInfo Info,
    string DevNode,
    string Vid,
    string Pid,
    string Serial,
    IReadOnlyList<string> Aliases)
{
    /// <summary>The instance part of a per-device check id. Carries no serial in clear text.</summary>
    public string InstanceKey
    {
        get
        {
            string serial = SerialNormalizer.ForFilename(Serial);

            return string.IsNullOrEmpty(serial)
                ? $"{Vid}-{Pid}-{Path.GetFileName(DevNode)}"
                : $"{Vid}-{Pid}-{serial}";
        }
    }

    /// <summary>Every path this deck can be opened through: its node and its udev links.</summary>
    public IEnumerable<string> PortNames => Aliases.Prepend(DevNode);

    /// <summary>What the user sees: the model, plus the shortened serial when there is one.</summary>
    public string Label => string.IsNullOrEmpty(Serial)
        ? Info.Name
        : $"{Info.Name} ({DiagnosticReportSanitizer.ShortenSerial(Serial)})";
}

/// <summary>
/// Finds the supported decks attached to this machine (issue #258 phase 2).
///
/// It reads what udev already knows through <see cref="SerialDeviceHelper"/> - the same source
/// the app itself resolves devices with - and, for the decks driven over USB HID, what sysfs
/// says about the hidraw nodes. It never opens a node. A deck the host has open must
/// not be disturbed by a diagnostic run.
/// </summary>
internal static class LinuxDeckDeviceFacts
{
    /// <summary>
    /// Every attached serial device whose VID/PID is in the device registry, and every attached
    /// HID device the registry lists as driven over HID.
    /// </summary>
    public static IReadOnlyList<LinuxDeckDevice> Enumerate()
    {
        List<LinuxDeckDevice> decks = [.. HidDecks(LinuxHidRawNodes.List())];

        foreach (SerialDeviceHelper.SerialDeviceInfo device in SerialDeviceHelper.ListSerialUsbDevices())
        {
            DeviceRegistry.DeviceInfo info = DeviceRegistry.GetDeviceByVidPid(device.Vid, device.Pid);

            if (info == null)
            {
                continue;
            }

            decks.Add(new LinuxDeckDevice(info, device.DevNode, device.Vid.ToLowerInvariant(),
                device.Pid.ToLowerInvariant(), device.NormalizedSerial,
                device.Aliases ?? []));
        }

        return decks
            .OrderBy(deck => deck.Info.Name, StringComparer.Ordinal)
            .ThenBy(deck => deck.DevNode, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The decks among <paramref name="nodes"/> that are driven over USB HID. Such a deck has a
    /// hidraw node for each of its HID interfaces; it is listed once, with the first of them.
    /// One udev rule sets the access for all of them, so one node answers for the others. A
    /// serial deck that also has a HID interface, like the Stream Controller X, is not listed
    /// here: its serial node already stands for it.
    /// </summary>
    internal static IEnumerable<LinuxDeckDevice> HidDecks(IEnumerable<LinuxHidRawNode> nodes)
    {
        foreach (IGrouping<string, LinuxHidRawNode> unit in nodes.GroupBy(node => node.Unit, StringComparer.Ordinal))
        {
            LinuxHidRawNode first = unit.OrderBy(node => node.DevNode, StringComparer.Ordinal).First();
            DeviceRegistry.DeviceInfo info = DeviceRegistry.GetDeviceByVidPid(first.Vid, first.Pid);

            if (info is not { IsHid: true })
            {
                continue;
            }

            string serial = unit.Select(node => node.Serial).FirstOrDefault(value => !string.IsNullOrEmpty(value));

            yield return new LinuxDeckDevice(info, first.DevNode, first.Vid, first.Pid, serial ?? string.Empty, []);
        }
    }

    /// <summary>
    /// The processes that currently hold <paramref name="devNode"/> open, by scanning the
    /// file descriptors under /proc. Only processes of this user are visible, so an empty list
    /// does not prove the node is free - <paramref name="restricted"/> says whether anything
    /// was unreadable.
    /// </summary>
    public static IReadOnlyList<(int Pid, string Name)> Holders(string devNode, out bool restricted)
    {
        List<(int, string)> holders = [];
        restricted = false;

        foreach (string directory in SafeEnumerate("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out int pid))
            {
                continue;
            }

            bool holds = false;

            try
            {
                foreach (string descriptor in Directory.EnumerateFileSystemEntries($"/proc/{pid}/fd"))
                {
                    if (ResolveLink(descriptor) == devNode)
                    {
                        holds = true;
                        break;
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                restricted = true;
                continue;
            }
            catch (Exception)
            {
                // The process ended while it was being read. Nothing to report about it.
                continue;
            }

            if (holds)
            {
                holders.Add((pid, ProcessName(pid)));
            }
        }

        return holders;
    }

    /// <summary>The comm value of a process, or "?" when it is gone or unreadable.</summary>
    private static string ProcessName(int pid)
    {
        try
        {
            return File.ReadAllText($"/proc/{pid}/comm").Trim();
        }
        catch (Exception)
        {
            return "?";
        }
    }

    private static string ResolveLink(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, true)?.FullName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static IEnumerable<string> SafeEnumerate(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path);
        }
        catch (Exception)
        {
            return [];
        }
    }
}
