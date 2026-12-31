using LoupixDeck.LoupedeckDevice.MxKeypad;

namespace LoupixDeck.MxKeypad.Tests;

/// <summary>
/// The expected bytes come from the tests, notes and recordings of other drivers, not from this
/// one, and each test names its source. "Recorded" means the source says it captured the bytes
/// from a keypad; "expected" means the bytes are what that driver's own tests expect. No keypad
/// was available here, so nothing in this file was checked against hardware.
/// </summary>
public class ProtocolTests
{
    private static byte[] Report(int length, params byte[] start)
    {
        byte[] report = new byte[length];
        start.CopyTo(report, 0);
        return report;
    }

    private static byte[] Jpeg(int length, byte fill = 0xaa)
    {
        byte[] jpeg = new byte[length];
        Array.Fill(jpeg, fill);
        return jpeg;
    }

    [Fact]
    public void A_small_image_is_one_packet()
    {
        // Expected: Julusian, core/src/__tests__/imageWriter.spec.ts, "a small image".
        byte[][] packets = MxKeypadProtocol.BuildImagePackets(23, 6, 118, 118, Jpeg(100));

        byte[] packet = Assert.Single(packets);
        Assert.Equal(4095, packet.Length);
        Assert.Equal(
            new byte[]
            {
                0x14, 0xff, 0x02, 0x2b, 0xe1, 0x01, 0x00, 0x01, 0x00, 0x00, 0x17, 0x00, 0x06, 0x00, 0x76, 0x00,
                0x76, 0x00, 0x00, 0x64
            },
            packet[..20]);
        Assert.Equal(0xaa, packet[20]);
        Assert.Equal(0xaa, packet[119]);
        Assert.Equal(0x00, packet[120]);
    }

    [Fact]
    public void The_header_matches_a_recorded_write()
    {
        // Recorded: mx-keypad, src/image.rs, a 1024 byte image on key 1.
        byte[] packet = Assert.Single(MxKeypadProtocol.BuildImagePackets(23, 6, 118, 118, Jpeg(1024)));

        Assert.Equal(
            new byte[]
            {
                0x14, 0xff, 0x02, 0x2b, 0xe1, 0x01, 0x00, 0x01, 0x00, 0x00, 0x17, 0x00, 0x06, 0x00, 0x76, 0x00,
                0x76, 0x00, 0x04, 0x00
            },
            packet[..20]);
    }

    [Fact]
    public void The_position_of_key_eight()
    {
        // Expected: mx-keypad, src/image.rs: bytes 9 to 12 are 00 b5 01 42 for key 8.
        (int x, int y) = MxKeypadProtocol.KeyOrigin(7);
        byte[] packet = MxKeypadProtocol.BuildImagePackets(x, y, 118, 118, Jpeg(10))[0];

        Assert.Equal(new byte[] { 0x00, 0xb5, 0x01, 0x42 }, packet[9..13]);
    }

    [Theory]
    // The panel layout of Julusian's models/definitions.ts: 118 px keys from 23/6, 158 apart.
    [InlineData(0, 23, 6)]
    [InlineData(2, 339, 6)]
    [InlineData(4, 181, 164)]
    [InlineData(8, 339, 322)]
    public void Keys_are_laid_out_row_by_row(int slot, int x, int y) =>
        Assert.Equal((x, y), MxKeypadProtocol.KeyOrigin(slot));

    [Fact]
    public void A_long_image_is_split_and_numbered()
    {
        // Expected: Julusian imageWriter.spec.ts: 10000 bytes give the parts a1 22 63.
        byte[][] packets = MxKeypadProtocol.BuildImagePackets(0, 0, 480, 480, Jpeg(10000));

        Assert.Equal(new byte[] { 0xa1, 0x22, 0x63 }, packets.Select(p => p[4]).ToArray());
        Assert.All(packets, p => Assert.Equal(4095, p.Length));
        Assert.All(packets, p => Assert.Equal(new byte[] { 0x14, 0xff, 0x02, 0x2b }, p[..4]));
    }

    [Fact]
    public void Later_packets_carry_the_data_from_byte_five()
    {
        // Expected: mx-keypad, src/image.rs: 4075 + 4090 + 10 bytes are three packets.
        byte[] jpeg = new byte[4075 + 4090 + 10];
        for (int i = 0; i < jpeg.Length; i++)
            jpeg[i] = (byte)((i % 251) + 1);

        byte[][] packets = MxKeypadProtocol.BuildImagePackets(23, 6, 118, 118, jpeg);

        Assert.Equal(3, packets.Length);
        Assert.Equal(jpeg[..4075], packets[0][20..]);
        Assert.Equal(new byte[] { 0x14, 0xff, 0x02, 0x2b, 0x22 }, packets[1][..5]);
        Assert.Equal(jpeg[4075..(4075 + 4090)], packets[1][5..]);
        Assert.Equal(new byte[] { 0x14, 0xff, 0x02, 0x2b, 0x63 }, packets[2][..5]);
        Assert.Equal(jpeg[(4075 + 4090)..], packets[2][5..15]);
        Assert.All(packets[2][15..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void The_first_packet_holds_4075_bytes()
    {
        // Expected: keydeck, mx_keypad/protocol.rs: 4075 bytes are one packet, 4076 are two.
        Assert.Equal(new byte[] { 0xe1 },
            MxKeypadProtocol.BuildImagePackets(0, 0, 118, 118, Jpeg(4075)).Select(p => p[4]).ToArray());

        // Expected: Julusian buttonsLcd.spec.ts: two packets are numbered a1 62.
        Assert.Equal(new byte[] { 0xa1, 0x62 },
            MxKeypadProtocol.BuildImagePackets(0, 0, 118, 118, Jpeg(4076)).Select(p => p[4]).ToArray());
    }

    [Fact]
    public void The_length_takes_three_bytes()
    {
        // keydeck, docs/mx-keypad-protocol.md: the length has 24 bits. Julusian writes 16 bits
        // into the last two of the same three bytes, so both agree up to 65535.
        byte[] first = MxKeypadProtocol.BuildImagePackets(0, 0, 480, 480, Jpeg(0xea60))[0];

        Assert.Equal(new byte[] { 0x00, 0xea, 0x60 }, first[17..20]);
    }

    [Fact]
    public void An_image_of_more_than_fifteen_packets_is_refused()
    {
        // keydeck, mx_keypad/protocol.rs: at most 15 packets, which hold 61335 bytes.
        Assert.Equal(61335, MxKeypadProtocol.MaxImageBytes);
        Assert.Equal(15, MxKeypadProtocol.BuildImagePackets(0, 0, 480, 480, Jpeg(61335)).Length);
        Assert.Equal(0x6f, MxKeypadProtocol.BuildImagePackets(0, 0, 480, 480, Jpeg(61335))[14][4]);
        Assert.Throws<ArgumentException>(() => MxKeypadProtocol.BuildImagePackets(0, 0, 480, 480, Jpeg(61336)));
        Assert.Throws<ArgumentException>(() => MxKeypadProtocol.BuildImagePackets(0, 0, 480, 480, []));
    }

    [Fact]
    public void An_image_outside_the_panel_is_refused()
    {
        Assert.Throws<ArgumentException>(() => MxKeypadProtocol.BuildImagePackets(400, 0, 118, 118, Jpeg(10)));
        Assert.Throws<ArgumentException>(() => MxKeypadProtocol.BuildImagePackets(0, -1, 118, 118, Jpeg(10)));
    }

    [Fact]
    public void Reads_a_recorded_image_answer()
    {
        // Recorded: mx-keypad, src/image.rs and src/vendor.rs.
        MxKeypadMessage message = MxKeypadProtocol.Parse(Report(32, 0x13, 0xff, 0x02, 0x2b, 0xc1, 0x00, 0x01));

        MxKeypadMessage.ImageAck ack = Assert.IsType<MxKeypadMessage.ImageAck>(message);
        Assert.Equal(1, ack.Packet);
        Assert.True(ack.IsOk);
        Assert.Equal(1, ack.Pictures);
    }

    [Fact]
    public void Reads_the_answers_to_later_packets()
    {
        // Recorded: keydeck, mx_keypad/protocol.rs, "reads_real_answers". keydeck uses the
        // software id 0x0d, so its fourth byte is 2d; here it is the 2b of our own id.
        MxKeypadMessage.ImageAck shown = Assert.IsType<MxKeypadMessage.ImageAck>(
            MxKeypadProtocol.Parse(Report(32, 0x13, 0xff, 0x02, 0x2b, 0xc2, 0x00, 0x07)));
        Assert.Equal(2, shown.Packet);
        Assert.True(shown.IsOk);
        Assert.Equal(7, shown.Pictures);

        MxKeypadMessage.ImageAck busy = Assert.IsType<MxKeypadMessage.ImageAck>(
            MxKeypadProtocol.Parse(Report(32, 0x13, 0xff, 0x02, 0x2b, 0xc6, 0xfb, 0x03)));
        Assert.Equal(6, busy.Packet);
        Assert.True(busy.IsBusy);
        Assert.False(busy.IsOk);
        Assert.Equal(3, busy.Pictures);
    }

    [Fact]
    public void Tells_a_busy_screen_from_another_failure()
    {
        // Expected: Julusian imageWriter.spec.ts, "parses answers".
        Assert.True(Ack(0xc2, 0x00, 0x00).IsOk);
        Assert.True(Ack(0xc1, 0xfb, 0x00).IsBusy);

        MxKeypadMessage.ImageAck failed = Ack(0xc1, 0x05, 0x00);
        Assert.False(failed.IsOk);
        Assert.False(failed.IsBusy);
        return;

        static MxKeypadMessage.ImageAck Ack(byte part, byte status, byte pictures) =>
            Assert.IsType<MxKeypadMessage.ImageAck>(
                MxKeypadProtocol.Parse(Report(32, 0x13, 0xff, 0x02, 0x2b, part, status, pictures)));
    }

    [Fact]
    public void Reads_recorded_key_reports()
    {
        // Recorded: mx-keypad, src/input.rs: key 8 down, then everything up.
        Assert.Equal([8], Keys(0x13, 0xff, 0x02, 0x00, 0xc8, 0x01, 0x08));
        Assert.Equal([], Keys(0x13, 0xff, 0x02, 0x00, 0xc9, 0x01, 0x00));

        // Expected: Julusian hidpp.spec.ts, a button notification.
        Assert.Equal([5], Keys(0x13, 0xff, 0x02, 0x00, 0x00, 0x01, 0x05));
    }

    [Fact]
    public void Reads_several_held_keys()
    {
        // Expected: keydeck, mx_keypad/protocol.rs: keys 1 and 9 together.
        Assert.Equal([1, 9], Keys(0x13, 0xff, 0x02, 0x00, 0x00, 0x01, 0x01, 0x09));

        // Expected: mx-keypad, src/input.rs: an id that is no key is left out.
        Assert.Equal([2], Keys(0x13, 0xff, 0x02, 0x00, 0x00, 0x01, 0x02, 0x0c));
        Assert.Equal([3, 8], Keys(0x13, 0xff, 0x02, 0x00, 0x00, 0x01, 0x03, 0x08));

        // Nothing after the closing zero counts.
        Assert.Equal([4], Keys(0x13, 0xff, 0x02, 0x00, 0x00, 0x01, 0x04, 0x00, 0x06));
    }

    [Fact]
    public void Reads_the_side_buttons()
    {
        // Expected: keydeck, mx_keypad/protocol.rs: the right button down, then up.
        Assert.Equal([0x01a2], Side(0x11, 0xff, 0x0b, 0x00, 0x01, 0xa2));
        Assert.Equal([], Side(0x11, 0xff, 0x0b, 0x00));

        // Expected: mx-keypad, src/input.rs: both held.
        Assert.Equal([0x01a1, 0x01a2], Side(0x11, 0xff, 0x0b, 0x00, 0x01, 0xa1, 0x01, 0xa2));
    }

    [Fact]
    public void The_side_buttons_follow_the_feature_index_that_was_found()
    {
        byte[] report = Report(20, 0x11, 0xff, 0x0c, 0x00, 0x01, 0xa1);

        Assert.IsType<MxKeypadMessage.Unknown>(MxKeypadProtocol.Parse(report));
        Assert.Equal([0x01a1],
            Assert.IsType<MxKeypadMessage.SideButtons>(MxKeypadProtocol.Parse(report, keysIndex: 0x0c)).Held);
    }

    [Fact]
    public void Reads_an_error_answer()
    {
        // Expected: Julusian hidpp.spec.ts (code 07) and keydeck protocol.rs (code 05). No
        // reference has a recording of an error.
        MxKeypadMessage.HidppError error = Assert.IsType<MxKeypadMessage.HidppError>(
            MxKeypadProtocol.Parse(Report(20, 0x11, 0xff, 0xff, 0x0f, 0x2b, 0x07)));

        Assert.Equal(0x0f, error.FeatureIndex);
        Assert.Equal(2, error.Function);
        Assert.Equal(0x07, error.Code);

        // mx-keypad expects the same in a 7 byte report 0x10.
        Assert.IsType<MxKeypadMessage.HidppError>(
            MxKeypadProtocol.Parse([0x10, 0xff, 0xff, 0x0b, 0x3b, 0x05, 0x00]));
    }

    [Fact]
    public void An_error_for_another_program_is_not_ours()
    {
        Assert.IsType<MxKeypadMessage.Unknown>(
            MxKeypadProtocol.Parse(Report(20, 0x11, 0xff, 0xff, 0x0f, 0x2a, 0x07)));
    }

    [Fact]
    public void Reads_the_answer_to_a_request()
    {
        // Recorded: keydeck protocol.rs: the keys feature is at index 0x0b (there with id 0x0d).
        MxKeypadMessage.HidppReply reply = Assert.IsType<MxKeypadMessage.HidppReply>(
            MxKeypadProtocol.Parse(Report(20, 0x11, 0xff, 0x00, 0x0b, 0x0b)));

        Assert.Equal(0, reply.FeatureIndex);
        Assert.Equal(0, reply.Function);
        Assert.Equal(0x0b, reply.Parameters[0]);
        Assert.Equal(16, reply.Parameters.Length);
    }

    [Fact]
    public void Reads_the_display_state()
    {
        // Recorded: mx-keypad PROTOCOL.md saw 13 ff 02 10 c5 a0 after the first write; keydeck
        // names it the display state, with a0 for "active".
        MxKeypadMessage.DisplayState state = Assert.IsType<MxKeypadMessage.DisplayState>(
            MxKeypadProtocol.Parse(Report(32, 0x13, 0xff, 0x02, 0x10, 0xc5, 0xa0)));

        Assert.Equal(MxKeypadProtocol.DisplayStateActive, state.State);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x13 })]
    [InlineData(new byte[] { 0x13, 0xff, 0x02 })]
    // A key report cut off before its keys.
    [InlineData(new byte[] { 0x13, 0xff, 0x02, 0x00, 0xc8 })]
    // Not addressed to the device itself.
    [InlineData(new byte[] { 0x13, 0x01, 0x02, 0x00, 0xc8, 0x01, 0x08 })]
    // A report id the keypad does not use.
    [InlineData(new byte[] { 0x21, 0xff, 0x02, 0x00, 0xc8, 0x01, 0x08 })]
    // The key report without its marker byte.
    [InlineData(new byte[] { 0x13, 0xff, 0x02, 0x00, 0xc8, 0x00, 0x08 })]
    // An answer to a request of another program.
    [InlineData(new byte[] { 0x11, 0xff, 0x0f, 0x2a, 0x00, 0x32 })]
    // An error cut off before its code.
    [InlineData(new byte[] { 0x11, 0xff, 0xff, 0x0f, 0x2b })]
    public void What_it_does_not_know_is_ignored(byte[] report) =>
        Assert.IsType<MxKeypadMessage.Unknown>(MxKeypadProtocol.Parse(report));

    [Fact]
    public void Builds_the_feature_lookup()
    {
        // mx-keypad expects 10 ff 00 0b 1b 04 00 as a short report; here it is the same request
        // as a 20 byte report, like every request of Julusian's hidpp.ts.
        Assert.Equal(Report(20, 0x11, 0xff, 0x00, 0x0b, 0x1b, 0x04),
            MxKeypadProtocol.BuildFeatureLookup(MxKeypadProtocol.KeysFeature));
    }

    [Fact]
    public void Builds_the_divert_and_the_hand_back()
    {
        // Expected: mx-keypad, src/hidpp.rs, and Julusian's createDivertControlRequest.
        Assert.Equal(Report(20, 0x11, 0xff, 0x0b, 0x3b, 0x01, 0xa1, 0x03),
            MxKeypadProtocol.BuildSetReporting(0x0b, MxKeypadProtocol.LeftSideButton, divert: true));
        Assert.Equal(Report(20, 0x11, 0xff, 0x0b, 0x3b, 0x01, 0xa2, 0x03),
            MxKeypadProtocol.BuildSetReporting(0x0b, MxKeypadProtocol.RightSideButton, divert: true));
        Assert.Equal(Report(20, 0x11, 0xff, 0x0b, 0x3b, 0x01, 0xa2, 0x02),
            MxKeypadProtocol.BuildSetReporting(0x0b, MxKeypadProtocol.RightSideButton, divert: false));
    }

    [Fact]
    public void Builds_the_brightness()
    {
        // Expected: mx-keypad, src/hidpp.rs: 70 percent is 0f 2b 00 46.
        Assert.Equal(Report(20, 0x11, 0xff, 0x0f, 0x2b, 0x00, 0x46), MxKeypadProtocol.BuildSetBrightness(0x0f, 70));
        Assert.Equal(0x64, MxKeypadProtocol.BuildSetBrightness(0x0f, 100)[5]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void The_brightness_is_never_zero(int percent) =>
        Assert.Equal(1, MxKeypadProtocol.BuildSetBrightness(0x0f, percent)[5]);

    [Fact]
    public void The_brightness_stops_at_a_hundred() =>
        Assert.Equal(100, MxKeypadProtocol.BuildSetBrightness(0x0f, 250)[5]);

    [Fact]
    public void Builds_the_keep_alive()
    {
        // keydeck sends 11 ff 04 1d 27 10: function 1 with 10000 ms, and its own software id.
        Assert.Equal(Report(20, 0x11, 0xff, 0x04, 0x1b, 0x27, 0x10), MxKeypadProtocol.BuildKeepAlive(0x04, 10000));
        Assert.Equal(new byte[] { 0x27, 0x10 }, MxKeypadProtocol.BuildKeepAlive(0x04, 60000)[4..6]);
        Assert.Equal(new byte[] { 0x01, 0xf4 }, MxKeypadProtocol.BuildKeepAlive(0x04, 1)[4..6]);
    }

    [Fact]
    public void A_request_is_twenty_bytes_with_the_function_in_the_high_half()
    {
        // Expected: Julusian hidpp.ts, createHidppRequest.
        byte[] request = MxKeypadProtocol.BuildRequest(0x0f, 2, [0x00, 50]);

        Assert.Equal(Report(20, 0x11, 0xff, 0x0f, 0x2b, 0x00, 50), request);
        Assert.Throws<ArgumentOutOfRangeException>(() => MxKeypadProtocol.BuildRequest(0, 16, []));
        Assert.Throws<ArgumentException>(() => MxKeypadProtocol.BuildRequest(0, 0, new byte[17]));
    }

    private static int[] Keys(params byte[] start) =>
        Assert.IsType<MxKeypadMessage.LcdKeys>(MxKeypadProtocol.Parse(Report(32, start))).Held;

    private static int[] Side(params byte[] start) =>
        Assert.IsType<MxKeypadMessage.SideButtons>(MxKeypadProtocol.Parse(Report(20, start))).Held;
}
