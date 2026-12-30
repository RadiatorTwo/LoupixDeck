using LoupixDeck.LoupedeckDevice.MxKeypad;

namespace LoupixDeck.MxKeypad.Tests;

public class TraceTests
{
    [Fact]
    public void A_request_is_shown_without_its_padding()
    {
        byte[] request = MxKeypadProtocol.BuildSetBrightness(15, 70);

        Assert.Equal("11 ff 0f 2b 00 46 ... (20 bytes)", MxKeypadTrace.Format(request));
    }

    [Fact]
    public void The_first_four_bytes_are_always_shown()
    {
        Assert.Equal("11 ff 0b 00 ... (20 bytes)", MxKeypadTrace.Format(new byte[20] { 0x11, 0xff, 0x0b, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
    }

    [Fact]
    public void An_image_is_cut_after_its_header()
    {
        byte[] jpeg = new byte[3000];
        Array.Fill(jpeg, (byte)0x5a);
        byte[] packet = MxKeypadProtocol.BuildImagePackets(23, 6, 118, 118, jpeg)[0];

        Assert.Equal(
            "14 ff 02 2b e1 01 00 01 00 00 17 00 06 00 76 00 76 00 0b b8 5a 5a 5a 5a ... (4095 bytes)",
            MxKeypadTrace.Format(packet));
    }

    [Fact]
    public void A_short_report_is_shown_whole()
    {
        Assert.Equal("13 ff 02 (3 bytes)", MxKeypadTrace.Format([0x13, 0xff, 0x02]));
        Assert.Equal(" (0 bytes)", MxKeypadTrace.Format([]));
    }
}
