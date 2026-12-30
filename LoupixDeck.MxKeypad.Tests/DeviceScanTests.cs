using LoupixDeck.LoupedeckDevice.MxKeypad;
using LoupixDeck.Registry;
using LoupixDeck.Utils;

namespace LoupixDeck.MxKeypad.Tests;

/// <summary>
/// What the device scan makes of the system's HID list. The lists are written by hand after
/// what the references describe for each system; none was read from a real keypad.
/// </summary>
public class DeviceScanTests
{
    private const string WindowsA = @"\\?\hid#vid_046d&pid_c354&mi_00&col0{0}#8&2f1c3b5a&0&000{1}#{{4d1e55b2-f16f-11cf-88cb-001111000030}}";
    private const string WindowsB = @"\\?\hid#vid_046d&pid_c354&mi_00&col0{0}#9&11aa22bb&0&000{1}#{{4d1e55b2-f16f-11cf-88cb-001111000030}}";

    private static readonly DeviceRegistry.DeviceInfo Model = DeviceRegistry.GetDeviceByVidPid("046d", "c354");

    /// <summary>The three collections Windows shows for one keypad.</summary>
    private static List<MxKeypadHidInterface> Windows(string pattern, string serial) =>
    [
        new(string.Format(pattern, 1, 0), serial, 20, 20, [MxKeypadHidSelection.HidppUsage]),
        new(string.Format(pattern, 2, 1), serial, 32, 0, [MxKeypadHidSelection.EventsUsage]),
        new(string.Format(pattern, 3, 2), serial, 0, 4095, [MxKeypadHidSelection.ImagesUsage])
    ];

    /// <summary>The one node Linux and macOS show for it.</summary>
    private static MxKeypadHidInterface Single(string path, string serial) => new(path, serial, 4095, 4095);

    private static HidDeviceScan Scan(Func<IReadOnlyList<MxKeypadHidInterface>> list) => new(Model, list);

    [Fact]
    public void The_registry_marks_the_keypad_as_a_hid_device_and_nothing_else()
    {
        Assert.True(Model.IsHid);
        Assert.Equal([Model], DeviceRegistry.SupportedDevices.Where(d => d.IsHid));
        Assert.Same(Model, DeviceRegistry.SupportedDevices.Single(d => d.Slug == "mx-creative-keypad"));
    }

    [Fact]
    public void No_nodes_are_no_keypad()
    {
        Assert.Empty(Scan(() => []).Scan());
        Assert.Empty(Scan(() => null).Scan());
    }

    [Fact]
    public void The_collections_of_one_keypad_on_windows_are_one_device()
    {
        List<ResolvedDevice> found = Scan(() => Windows(WindowsA, "2504MK01")).Scan();

        ResolvedDevice device = Assert.Single(found);
        Assert.Same(Model, device.Info);
        Assert.Equal("2504MK01", device.Serial);
        Assert.Equal("mx-creative-keypad_2504mk01", device.ScopeKey);
    }

    [Fact]
    public void A_single_node_is_one_device()
    {
        ResolvedDevice device = Assert.Single(Scan(() => [Single("/sys/devices/pci0000:00/usb1/1-2/hidraw/hidraw3", "2504MK01")]).Scan());

        Assert.Equal("2504MK01", device.Serial);
    }

    [Fact]
    public void A_keypad_without_a_serial_number_is_the_model_alone()
    {
        ResolvedDevice device = Assert.Single(Scan(() => Windows(WindowsA, "")).Scan());

        Assert.Null(device.Serial);
        Assert.Equal("mx-creative-keypad", device.ScopeKey);
    }

    [Fact]
    public void Two_keypads_are_two_devices()
    {
        List<ResolvedDevice> found = Scan(() => [.. Windows(WindowsA, "AAA"), .. Windows(WindowsB, "BBB")]).Scan();

        Assert.Equal(["AAA", "BBB"], found.Select(d => d.Serial));
    }

    [Fact]
    public void Two_keypads_that_cannot_be_told_apart_are_one_entry()
    {
        // Both get the same config; the driver opens the first.
        List<ResolvedDevice> found = Scan(() => [.. Windows(WindowsA, ""), .. Windows(WindowsB, "")]).Scan();

        Assert.Single(found);
    }

    [Fact]
    public void Nodes_that_do_not_group_are_still_one_keypad()
    {
        // Paths this driver cannot sort into keypads: every node on its own, none complete.
        List<MxKeypadHidInterface> nodes =
        [
            new("odd-path-1", "2504MK01", 20, 20),
            new("odd-path-2", "2504MK01", 32, 0),
            new("odd-path-3", "2504MK01", 0, 4095)
        ];

        ResolvedDevice device = Assert.Single(Scan(() => nodes).Scan());
        Assert.Equal("2504MK01", device.Serial);
    }

    [Fact]
    public void A_keypad_that_lacks_a_node_is_listed_so_that_opening_it_can_say_why()
    {
        List<MxKeypadHidInterface> nodes = Windows(WindowsA, "2504MK01");
        nodes.RemoveAt(2);

        Assert.Single(Scan(() => nodes).Scan());
        Assert.Null(MxKeypadHidSelection.Select(nodes));
    }

    [Fact]
    public void An_incomplete_keypad_beside_a_complete_one_is_left_out()
    {
        List<MxKeypadHidInterface> nodes = [.. Windows(WindowsA, "AAA"), Windows(WindowsB, "BBB")[0]];

        Assert.Equal(["AAA"], Scan(() => nodes).Scan().Select(d => d.Serial));
    }

    [Fact]
    public void A_list_that_cannot_be_read_keeps_the_last_result()
    {
        bool fail = false;
        HidDeviceScan scan = Scan(() => fail ? throw new InvalidOperationException("no list") : Windows(WindowsA, "2504MK01"));

        Assert.Single(scan.Scan());
        fail = true;

        // Hot-plug takes a device down after two scans without it. A failing scan is not one.
        Assert.Equal("2504MK01", Assert.Single(scan.Scan()).Serial);
        Assert.Equal("2504MK01", Assert.Single(scan.Scan()).Serial);

        fail = false;
        Assert.Single(scan.Scan());
    }

    [Fact]
    public void A_list_that_can_never_be_read_is_no_keypad()
    {
        HidDeviceScan scan = Scan(() => throw new InvalidOperationException("no list"));

        Assert.Empty(scan.Scan());
        Assert.Empty(scan.Scan());
    }

    [Fact]
    public void A_serial_number_that_was_read_once_stays_with_the_plugged_in_keypad()
    {
        string serial = "2504MK01";
        List<MxKeypadHidInterface> nodes = null;
        HidDeviceScan scan = Scan(() => nodes ?? Windows(WindowsA, serial));

        Assert.Equal("mx-creative-keypad_2504mk01", Assert.Single(scan.Scan()).ScopeKey);

        // One scan cannot read it: the keypad must not become another device for that.
        serial = "";
        Assert.Equal("mx-creative-keypad_2504mk01", Assert.Single(scan.Scan()).ScopeKey);

        // Unplugged, and another keypad without a serial number on the same port.
        nodes = [];
        Assert.Empty(scan.Scan());
        nodes = null;
        Assert.Equal("mx-creative-keypad", Assert.Single(scan.Scan()).ScopeKey);
    }

    [Fact]
    public void An_unplugged_keypad_is_gone_from_the_next_scan()
    {
        List<MxKeypadHidInterface> nodes = Windows(WindowsA, "2504MK01");
        HidDeviceScan scan = Scan(() => nodes);

        Assert.Single(scan.Scan());
        nodes = [];
        Assert.Empty(scan.Scan());
        nodes = Windows(WindowsA, "2504MK01");
        Assert.Single(scan.Scan());
    }

    [Fact]
    public void The_systems_own_list_can_be_scanned()
    {
        // Whatever is connected to the machine the tests run on: it must not throw.
        List<ResolvedDevice> found = HidDeviceScan.ListConnected();

        Assert.All(found, d => Assert.Same(Model, d.Info));
        Assert.NotNull(HidSharpMxKeypadTransport.ListPaths());
    }

    [Fact]
    public void The_keypad_gets_a_hid_port_name()
    {
        ResolvedDevice device = Assert.Single(Scan(() => Windows(WindowsA, "2504MK01")).Scan());

        string port = HidPort.For(device.Info.VendorId, device.Info.ProductId, device.Serial);
        Assert.Equal("hid:046d:c354:2504MK01", port);
        Assert.Equal("2504MK01", HidPort.SerialOf(port));

        // And the driver finds the keypad with that serial number among two.
        List<MxKeypadHidInterface> both = [.. Windows(WindowsB, "OTHER"), .. Windows(WindowsA, "2504MK01")];
        MxKeypadHidRoles roles = MxKeypadHidSelection.Select(both, HidPort.SerialOf(port));
        Assert.Contains("8&2f1c3b5a", roles.Hidpp.Path);
    }
}
