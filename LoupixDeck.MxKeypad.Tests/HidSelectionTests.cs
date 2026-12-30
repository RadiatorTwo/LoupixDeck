using LoupixDeck.LoupedeckDevice.MxKeypad;

namespace LoupixDeck.MxKeypad.Tests;

/// <summary>
/// The device lists here are made up after what OpenLogi's Windows transport describes (one
/// node per collection, usages 1a02, 1a08 and 1a10 on page ff43) and after the single node of
/// Linux and macOS. The paths have the shape Windows gives HID collections; none was read from
/// a real keypad.
/// </summary>
public class HidSelectionTests
{
    private const string Guid = "{4d1e55b2-f16f-11cf-88cb-001111000030}";

    private static MxKeypadHidInterface Windows(int collection, int input, int output, uint? usage = null,
        string instance = "8&2a3b4c5d&0", string serial = "") =>
        new($@"\\?\hid#vid_046d&pid_c354&mi_00&col{collection:d2}#{instance}&{collection - 1:x4}#{Guid}",
            serial, input, output, usage is { } u ? [u] : null);

    private static List<MxKeypadHidInterface> WindowsKeypad(bool usages, string instance = "8&2a3b4c5d&0",
        string serial = "") =>
    [
        Windows(1, 7, 7, usages ? 0xff431a01 : null, instance, serial),
        Windows(2, 20, 20, usages ? MxKeypadHidSelection.HidppUsage : null, instance, serial),
        Windows(3, 64, 64, usages ? 0xff431a04 : null, instance, serial),
        Windows(4, 32, 32, usages ? MxKeypadHidSelection.EventsUsage : null, instance, serial),
        Windows(5, 0, 4095, usages ? MxKeypadHidSelection.ImagesUsage : null, instance, serial)
    ];

    [Fact]
    public void A_single_node_carries_everything()
    {
        MxKeypadHidInterface node = new("/dev/hidraw3", "", 32, 4095);

        MxKeypadHidRoles roles = MxKeypadHidSelection.Select([node]);

        Assert.Same(node, roles.Hidpp);
        Assert.Same(node, roles.Events);
        Assert.Same(node, roles.Images);
    }

    [Fact]
    public void A_single_node_that_cannot_take_an_image_is_not_used()
    {
        // What HidSharp may report on macOS when it finds no output element.
        Assert.Null(MxKeypadHidSelection.Select([new MxKeypadHidInterface("IOService:/keypad", "", 32, 0)]));
    }

    [Fact]
    public void The_collections_are_picked_by_their_usage()
    {
        List<MxKeypadHidInterface> nodes = WindowsKeypad(usages: true);

        MxKeypadHidRoles roles = MxKeypadHidSelection.Select(nodes);

        Assert.Same(nodes[1], roles.Hidpp);
        Assert.Same(nodes[3], roles.Events);
        Assert.Same(nodes[4], roles.Images);
    }

    [Fact]
    public void Without_usages_the_report_lengths_decide()
    {
        List<MxKeypadHidInterface> nodes = WindowsKeypad(usages: false);

        MxKeypadHidRoles roles = MxKeypadHidSelection.Select(nodes);

        Assert.Same(nodes[1], roles.Hidpp);
        Assert.Same(nodes[3], roles.Events);
        Assert.Same(nodes[4], roles.Images);
    }

    [Fact]
    public void The_usage_wins_over_a_misleading_length()
    {
        // An image collection that also lists its report as input must not become the one to read keys from.
        List<MxKeypadHidInterface> nodes =
        [
            Windows(1, 4095, 4095, MxKeypadHidSelection.ImagesUsage),
            Windows(2, 20, 20, MxKeypadHidSelection.HidppUsage),
            Windows(3, 32, 32, MxKeypadHidSelection.EventsUsage)
        ];

        MxKeypadHidRoles roles = MxKeypadHidSelection.Select(nodes);

        Assert.Same(nodes[1], roles.Hidpp);
        Assert.Same(nodes[2], roles.Events);
        Assert.Same(nodes[0], roles.Images);
    }

    [Fact]
    public void A_keypad_without_an_image_collection_is_not_used()
    {
        List<MxKeypadHidInterface> nodes = WindowsKeypad(usages: false);
        nodes.RemoveAt(4);

        Assert.Null(MxKeypadHidSelection.Select(nodes));
    }

    [Fact]
    public void The_collections_of_one_keypad_share_a_key()
    {
        List<MxKeypadHidInterface> nodes = WindowsKeypad(usages: false);

        Assert.Single(nodes.Select(n => MxKeypadHidSelection.DeviceKey(n.Path)).Distinct());
        Assert.Single(MxKeypadHidSelection.GroupByKeypad(nodes));
    }

    [Fact]
    public void Two_keypads_are_told_apart()
    {
        List<MxKeypadHidInterface> first = WindowsKeypad(usages: false, "8&11111111&0", "AAA");
        List<MxKeypadHidInterface> second = WindowsKeypad(usages: false, "8&22222222&0", "BBB");
        List<MxKeypadHidInterface> all = [.. first, .. second];

        Assert.Equal(2, MxKeypadHidSelection.GroupByKeypad(all).Count);
        Assert.Same(first[1], MxKeypadHidSelection.Select(all).Hidpp);
        Assert.Same(second[1], MxKeypadHidSelection.Select(all, "bbb").Hidpp);
        Assert.Same(second[4], MxKeypadHidSelection.Select(all, "BBB").Images);
    }

    [Fact]
    public void An_unknown_serial_falls_back_to_the_first_keypad()
    {
        List<MxKeypadHidInterface> nodes = WindowsKeypad(usages: false, serial: "AAA");

        Assert.Same(nodes[1], MxKeypadHidSelection.Select(nodes, "ZZZ").Hidpp);
    }

    [Fact]
    public void Nodes_that_do_not_group_are_still_taken_together()
    {
        // Paths of a shape this driver does not expect: every node looks like its own device.
        List<MxKeypadHidInterface> nodes =
        [
            new("usb-a", "", 20, 20),
            new("usb-b", "", 32, 32),
            new("usb-c", "", 0, 4095)
        ];

        MxKeypadHidRoles roles = MxKeypadHidSelection.Select(nodes);

        Assert.Same(nodes[0], roles.Hidpp);
        Assert.Same(nodes[1], roles.Events);
        Assert.Same(nodes[2], roles.Images);
    }

    [Fact]
    public void Nothing_connected_selects_nothing()
    {
        Assert.Null(MxKeypadHidSelection.Select([]));
        Assert.Empty(MxKeypadHidSelection.GroupByKeypad([]));
    }

    [Fact]
    public void The_serial_comes_from_any_node_that_has_one()
    {
        Assert.Equal("ABC", MxKeypadHidSelection.SerialOf(
            [new MxKeypadHidInterface("a", "", 20, 20), new MxKeypadHidInterface("b", " ABC ", 32, 32)]));
        Assert.Equal("", MxKeypadHidSelection.SerialOf([new MxKeypadHidInterface("a", null, 20, 20)]));
    }

    [Fact]
    public void The_systems_device_list_can_be_read()
    {
        // Runs against the real device list of this machine, with or without a keypad: it shows
        // that HidSharp loads and lists devices here, and nothing about the keypad itself.
        Assert.NotNull(HidSharpMxKeypadTransport.ListInterfaces());
    }

    [Fact]
    public void The_description_lists_lengths_and_usages()
    {
        string text = MxKeypadHidSelection.Describe(
            [new MxKeypadHidInterface("a", "", 20, 20, [0xff431a02]), new MxKeypadHidInterface("b", "", 0, 4095)]);

        Assert.Equal("a (in 20, out 20, usage ff431a02); b (in 0, out 4095, usage unknown)", text);
    }
}
