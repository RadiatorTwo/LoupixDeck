using LoupixDeck.Utils;

namespace LoupixDeck.MxKeypad.Tests;

/// <summary>
/// The uevent texts here are written by hand after the format the kernel documents. None of
/// them was read from a device.
/// </summary>
public sealed class LinuxHidRawNodesTests
{
    private const string Keypad =
        "DRIVER=hid-generic\n" +
        "HID_ID=0003:0000046D:0000C354\n" +
        "HID_NAME=Logitech MX Creative Keypad\n" +
        "HID_PHYS=usb-0000:00:14.0-2/input1\n" +
        "HID_UNIQ=ABC123\n" +
        "MODALIAS=hid:b0003g0001v0000046Dp0000C354\n";

    [Fact]
    public void Vendor_and_product_are_the_last_four_digits_in_lower_case()
    {
        LinuxHidRawNode node = LinuxHidRawNodes.Parse("/dev/hidraw3", Keypad);

        Assert.Equal("/dev/hidraw3", node.DevNode);
        Assert.Equal("046d", node.Vid);
        Assert.Equal("c354", node.Pid);
        Assert.Equal("ABC123", node.Serial);
    }

    [Fact]
    public void The_interfaces_of_one_device_share_the_unit()
    {
        LinuxHidRawNode first = LinuxHidRawNodes.Parse("/dev/hidraw3", Keypad);
        LinuxHidRawNode second = LinuxHidRawNodes.Parse("/dev/hidraw4", Keypad.Replace("/input1", "/input2"));
        LinuxHidRawNode other = LinuxHidRawNodes.Parse("/dev/hidraw5", Keypad.Replace("14.0-2/", "14.0-3/"));

        Assert.Equal("usb-0000:00:14.0-2", first.Unit);
        Assert.Equal(first.Unit, second.Unit);
        Assert.NotEqual(first.Unit, other.Unit);
    }

    [Fact]
    public void A_device_without_a_serial_number_has_an_empty_one()
    {
        LinuxHidRawNode node = LinuxHidRawNodes.Parse("/dev/hidraw3", Keypad.Replace("HID_UNIQ=ABC123\n", "HID_UNIQ=\n"));

        Assert.Equal(string.Empty, node.Serial);
    }

    [Fact]
    public void Without_a_port_the_node_is_its_own_unit()
    {
        LinuxHidRawNode node = LinuxHidRawNodes.Parse("/dev/hidraw3", "HID_ID=0003:0000046D:0000C354\n");

        Assert.Equal("/dev/hidraw3", node.Unit);
    }

    [Fact]
    public void Windows_line_ends_are_read_too()
    {
        LinuxHidRawNode node = LinuxHidRawNodes.Parse("/dev/hidraw3", Keypad.Replace("\n", "\r\n"));

        Assert.Equal("c354", node.Pid);
        Assert.Equal("usb-0000:00:14.0-2", node.Unit);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("DRIVER=hid-generic\n")]
    [InlineData("HID_ID=0003:0000046D\n")]
    [InlineData("HID_ID=0003:0000046D:xyz\n")]
    [InlineData("HID_ID=0003:46D:C354\n")]
    public void A_text_without_vendor_and_product_gives_nothing(string uevent)
    {
        Assert.Null(LinuxHidRawNodes.Parse("/dev/hidraw3", uevent));
    }
}
