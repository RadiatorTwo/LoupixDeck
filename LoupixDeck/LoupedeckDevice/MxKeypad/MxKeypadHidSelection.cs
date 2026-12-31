using System.Text.RegularExpressions;

namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>One HID node of a keypad as the system lists it.</summary>
/// <param name="Path">The system's path of the node.</param>
/// <param name="Serial">The USB serial number, or empty.</param>
/// <param name="MaxInputLength">The longest report it sends, with the report id.</param>
/// <param name="MaxOutputLength">The longest report it takes, with the report id.</param>
/// <param name="Usages">Its top level usages as page &lt;&lt; 16 | usage, or null when unknown.</param>
public sealed record MxKeypadHidInterface(
    string Path,
    string Serial,
    int MaxInputLength,
    int MaxOutputLength,
    uint[] Usages = null);

/// <summary>Which node carries which kind of report. On Linux and macOS all three are the same.</summary>
public sealed record MxKeypadHidRoles(
    MxKeypadHidInterface Hidpp,
    MxKeypadHidInterface Events,
    MxKeypadHidInterface Images);

/// <summary>
/// Sorts the HID nodes the system lists for 046d:c354 into keypads, and picks the node for each
/// kind of report.
///
/// The Windows side has run on a keypad; the Linux and macOS side is NOT VERIFIED ON
/// HARDWARE. Windows shows one node per top level collection and each takes
/// only its own report; OpenLogi (crates/openlogi-hid/src/transport/windows.rs) names the
/// collections by usage on page 0xff43: 0x1a02 for the 20 byte HID++ reports, 0x1a08 for the
/// 32 byte reports with the LCD keys and 0x1a10 for the 4095 byte images. Linux has one hidraw
/// node, and macOS one device, for all of them. The usage is not always readable on Windows, so
/// the report lengths decide where it is missing.
/// </summary>
public static partial class MxKeypadHidSelection
{
    public const uint HidppUsage = 0xff431a02;
    public const uint EventsUsage = 0xff431a08;
    public const uint ImagesUsage = 0xff431a10;

    /// <summary>
    /// What the nodes of one keypad have in common. A Windows path names the collection and
    /// ends its instance in a number per collection; without those two the siblings are equal.
    /// Other paths stand for the whole device already.
    /// </summary>
    public static string DeviceKey(string path)
    {
        if (string.IsNullOrEmpty(path))
            return string.Empty;

        string[] parts = path.Split('#');
        if (parts.Length < 3)
            return path;

        string hardware = CollectionPart().Replace(parts[1], string.Empty);
        string instance = InstanceTail().Replace(parts[2], string.Empty);
        return $"{hardware}#{instance}".ToLowerInvariant();
    }

    /// <summary>The nodes of each connected keypad, in the order they were listed.</summary>
    public static IReadOnlyList<IReadOnlyList<MxKeypadHidInterface>> GroupByKeypad(
        IEnumerable<MxKeypadHidInterface> interfaces)
    {
        List<(string Key, List<MxKeypadHidInterface> Nodes)> groups = [];
        foreach (MxKeypadHidInterface node in interfaces)
        {
            string key = DeviceKey(node.Path);
            List<MxKeypadHidInterface> nodes = groups.FirstOrDefault(g => g.Key == key).Nodes;
            if (nodes == null)
            {
                nodes = [];
                groups.Add((key, nodes));
            }

            nodes.Add(node);
        }

        return groups.Select(g => (IReadOnlyList<MxKeypadHidInterface>)g.Nodes).ToList();
    }

    /// <summary>
    /// The connected keypads, each with its nodes: every group of nodes that offers all the
    /// reports. Where none does, the nodes are taken as one keypad: either its nodes did not
    /// group the way they are expected to, or it cannot be used, which opening it then says.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<MxKeypadHidInterface>> Keypads(
        IEnumerable<MxKeypadHidInterface> interfaces)
    {
        List<MxKeypadHidInterface> all = interfaces.Where(n => n != null).ToList();
        if (all.Count == 0)
            return [];

        List<IReadOnlyList<MxKeypadHidInterface>> complete =
            GroupByKeypad(all).Where(group => SelectRoles(group) != null).ToList();
        return complete.Count > 0 ? complete : [all];
    }

    /// <summary>The serial number of a keypad: the first one any of its nodes reports.</summary>
    public static string SerialOf(IEnumerable<MxKeypadHidInterface> keypad) =>
        keypad.Select(n => n.Serial).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? string.Empty;

    /// <summary>
    /// Picks the nodes of the keypad to open: the one with <paramref name="serial"/> when it is
    /// given and found, otherwise the first that can be used.
    /// </summary>
    /// <returns>Null when no listed keypad has a node for every kind of report.</returns>
    public static MxKeypadHidRoles Select(IEnumerable<MxKeypadHidInterface> interfaces, string serial = null)
    {
        List<MxKeypadHidInterface> all = interfaces.ToList();
        IReadOnlyList<IReadOnlyList<MxKeypadHidInterface>> keypads = GroupByKeypad(all);

        if (!string.IsNullOrWhiteSpace(serial))
        {
            IReadOnlyList<MxKeypadHidInterface> wanted = keypads.FirstOrDefault(k =>
                string.Equals(SerialOf(k), serial.Trim(), StringComparison.OrdinalIgnoreCase));
            MxKeypadHidRoles roles = wanted == null ? null : SelectRoles(wanted);
            if (roles != null)
                return roles;
        }

        foreach (IReadOnlyList<MxKeypadHidInterface> keypad in keypads)
        {
            MxKeypadHidRoles roles = SelectRoles(keypad);
            if (roles != null)
                return roles;
        }

        // The paths may not group the way they are expected to. With the nodes of one keypad
        // spread over several groups none of them is complete, but all of them together are.
        return keypads.Count > 1 ? SelectRoles(all) : null;
    }

    /// <summary>Picks the node for each kind of report among the nodes of one keypad.</summary>
    /// <returns>Null when a kind of report has no node that could carry it.</returns>
    public static MxKeypadHidRoles SelectRoles(IReadOnlyList<MxKeypadHidInterface> keypad)
    {
        if (keypad.Count == 0)
            return null;

        MxKeypadHidInterface hidpp;
        MxKeypadHidInterface events;
        MxKeypadHidInterface images;

        if (keypad.Count == 1)
        {
            hidpp = events = images = keypad[0];
        }
        else
        {
            hidpp = WithUsage(keypad, HidppUsage)
                    ?? keypad.FirstOrDefault(n => n.MaxOutputLength == MxKeypadProtocol.HidppReportLength)
                    ?? Smallest(keypad, n => n.MaxOutputLength >= MxKeypadProtocol.HidppReportLength
                                             && n.MaxInputLength >= MxKeypadProtocol.HidppReportLength,
                        n => n.MaxOutputLength);
            events = WithUsage(keypad, EventsUsage)
                     ?? keypad.FirstOrDefault(n => n.MaxInputLength == MxKeypadProtocol.EventReportLength)
                     ?? Smallest(keypad, n => n.MaxInputLength >= MxKeypadProtocol.EventReportLength,
                         n => n.MaxInputLength);
            images = WithUsage(keypad, ImagesUsage)
                     ?? keypad.FirstOrDefault(n => n.MaxOutputLength == MxKeypadProtocol.ImageReportLength)
                     ?? Smallest(keypad, n => n.MaxOutputLength >= MxKeypadProtocol.ImageReportLength,
                         n => n.MaxOutputLength);
        }

        if (hidpp == null || events == null || images == null)
            return null;
        if (hidpp.MaxOutputLength < MxKeypadProtocol.HidppReportLength
            || hidpp.MaxInputLength < MxKeypadProtocol.HidppReportLength
            || events.MaxInputLength < MxKeypadProtocol.EventReportLength
            || images.MaxOutputLength < MxKeypadProtocol.ImageReportLength)
            return null;

        return new MxKeypadHidRoles(hidpp, events, images);
    }

    /// <summary>One line per node, for the log when none could be used.</summary>
    public static string Describe(IEnumerable<MxKeypadHidInterface> interfaces) =>
        string.Join("; ", interfaces.Select(n =>
        {
            string usages = n.Usages == null ? "unknown" : string.Join(",", n.Usages.Select(u => $"{u:x8}"));
            return $"{n.Path} (in {n.MaxInputLength}, out {n.MaxOutputLength}, usage {usages})";
        }));

    private static MxKeypadHidInterface WithUsage(IEnumerable<MxKeypadHidInterface> keypad, uint usage) =>
        keypad.FirstOrDefault(n => n.Usages != null && n.Usages.Contains(usage));

    private static MxKeypadHidInterface Smallest(IEnumerable<MxKeypadHidInterface> keypad,
        Func<MxKeypadHidInterface, bool> fits, Func<MxKeypadHidInterface, int> size) =>
        keypad.Where(fits).OrderBy(size).FirstOrDefault();

    [GeneratedRegex("&col[0-9a-f]{2}", RegexOptions.IgnoreCase)]
    private static partial Regex CollectionPart();

    [GeneratedRegex("&[0-9a-f]{4}$", RegexOptions.IgnoreCase)]
    private static partial Regex InstanceTail();
}
