using LoupixDeck.LoupedeckDevice.MxKeypad;
using SkiaSharp;

namespace LoupixDeck.MxKeypad.Tests;

/// <summary>The simulated keypad has to be right before anything is tested against it.</summary>
public class FakeKeypadTests
{
    private static byte[] Read(FakeKeypad keypad)
    {
        Assert.True(keypad.TryRead(1000, out byte[] report));
        return report;
    }

    private static byte[] Jpeg(int width, int height, SKColor color)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(color);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    [Fact]
    public void Answers_a_feature_lookup()
    {
        using FakeKeypad keypad = new();
        keypad.Open();

        keypad.Write(MxKeypadProtocol.BuildFeatureLookup(MxKeypadProtocol.BrightnessFeature));

        MxKeypadMessage.HidppReply reply = Assert.IsType<MxKeypadMessage.HidppReply>(
            MxKeypadProtocol.Parse(Read(keypad)));
        Assert.Equal(15, reply.Parameters[0]);
    }

    [Fact]
    public void A_missing_feature_is_at_index_zero()
    {
        using FakeKeypad keypad = new();
        keypad.Features.Remove(MxKeypadProtocol.KeepAliveFeature);
        keypad.Open();

        keypad.Write(MxKeypadProtocol.BuildFeatureLookup(MxKeypadProtocol.KeepAliveFeature));

        Assert.Equal(0, Assert.IsType<MxKeypadMessage.HidppReply>(MxKeypadProtocol.Parse(Read(keypad))).Parameters[0]);
    }

    [Fact]
    public void Shows_an_image_from_several_packets_where_it_belongs()
    {
        using FakeKeypad keypad = new();
        keypad.Open();
        (int x, int y) = MxKeypadProtocol.KeyOrigin(4);

        // Noise does not compress, which makes the JPEG long enough for more than one packet.
        using SKBitmap noise = new(MxKeypadProtocol.KeySize, MxKeypadProtocol.KeySize);
        Random random = new(1);
        for (int py = 0; py < noise.Height; py++)
        {
            for (int px = 0; px < noise.Width; px++)
                noise.SetPixel(px, py, new SKColor((byte)random.Next(256), (byte)random.Next(256), 255));
        }

        using SKData data = noise.Encode(SKEncodedImageFormat.Jpeg, 100);
        byte[][] packets = MxKeypadProtocol.BuildImagePackets(x, y, noise.Width, noise.Height, data.ToArray());
        Assert.True(packets.Length > 1);

        foreach (byte[] packet in packets)
            keypad.Write(packet);

        for (int i = 1; i <= packets.Length; i++)
        {
            MxKeypadMessage.ImageAck ack = Assert.IsType<MxKeypadMessage.ImageAck>(MxKeypadProtocol.Parse(Read(keypad)));
            Assert.Equal(i, ack.Packet);
            Assert.True(ack.IsOk);
            Assert.Equal(i == packets.Length ? 1 : 0, ack.Pictures);
        }

        Assert.Empty(keypad.ProtocolErrors);
        FakeImage image = Assert.Single(keypad.Images);
        Assert.Equal((x, y, 118, 118), (image.X, image.Y, image.Width, image.Height));
        Assert.Equal(data.ToArray(), image.Jpeg);
        Assert.NotEqual(SKColors.Black, keypad.KeyColor(4));
        Assert.Equal(SKColors.Black, keypad.KeyColor(3));
    }

    [Fact]
    public void A_busy_screen_shows_nothing()
    {
        using FakeKeypad keypad = new() { BusyAnswers = 1 };
        keypad.Open();
        byte[] packet = MxKeypadProtocol.BuildImagePackets(23, 6, 118, 118, Jpeg(118, 118, SKColors.Red))[0];

        keypad.Write(packet);
        Assert.True(Assert.IsType<MxKeypadMessage.ImageAck>(MxKeypadProtocol.Parse(Read(keypad))).IsBusy);
        Assert.Equal(SKColors.Black, keypad.KeyColor(0));

        keypad.Write(packet);
        Assert.True(Assert.IsType<MxKeypadMessage.ImageAck>(MxKeypadProtocol.Parse(Read(keypad))).IsOk);
        Assert.True(keypad.KeyColor(0).Red > 200);
    }

    [Fact]
    public void Side_buttons_are_silent_until_diverted()
    {
        using FakeKeypad keypad = new();
        keypad.Open();

        keypad.HoldSideButtons(MxKeypadProtocol.LeftSideButton);
        Assert.Empty(Assert.IsType<MxKeypadMessage.SideButtons>(MxKeypadProtocol.Parse(Read(keypad))).Held);

        keypad.Write(MxKeypadProtocol.BuildSetReporting(11, MxKeypadProtocol.LeftSideButton, divert: true));
        Assert.IsType<MxKeypadMessage.HidppReply>(MxKeypadProtocol.Parse(Read(keypad)));
        keypad.HoldSideButtons(MxKeypadProtocol.LeftSideButton);

        Assert.Equal([MxKeypadProtocol.LeftSideButton],
            Assert.IsType<MxKeypadMessage.SideButtons>(MxKeypadProtocol.Parse(Read(keypad))).Held);
    }

    [Fact]
    public void Refuses_and_stays_silent_on_request()
    {
        using FakeKeypad keypad = new();
        keypad.RefusedIndices[15] = 0x05;
        keypad.SilentIndices.Add(4);
        keypad.Open();

        keypad.Write(MxKeypadProtocol.BuildSetBrightness(15, 50));
        MxKeypadMessage.HidppError error = Assert.IsType<MxKeypadMessage.HidppError>(
            MxKeypadProtocol.Parse(Read(keypad)));
        Assert.Equal((15, 2, 5), ((int)error.FeatureIndex, (int)error.Function, (int)error.Code));

        keypad.Write(MxKeypadProtocol.BuildKeepAlive(4, 10000));
        Assert.False(keypad.TryRead(50, out _));
    }

    [Fact]
    public void An_unplugged_keypad_is_gone_for_reads_and_writes()
    {
        using FakeKeypad keypad = new();
        keypad.Open();

        keypad.Unplug();

        Assert.Equal(MxKeypadTransportError.Lost,
            Assert.Throws<MxKeypadTransportException>(() => keypad.TryRead(1000, out _)).Error);
        Assert.Equal(MxKeypadTransportError.Lost,
            Assert.Throws<MxKeypadTransportException>(() => keypad.Write(new byte[20])).Error);
        Assert.Equal(MxKeypadTransportError.NotFound, Assert.Throws<MxKeypadTransportException>(keypad.Open).Error);

        keypad.Replug();
        keypad.Open();
        Assert.False(keypad.TryRead(10, out _));
    }

    [Fact]
    public async Task Unplugging_ends_a_read_that_is_waiting()
    {
        using FakeKeypad keypad = new();
        keypad.Open();

        Task<Exception> read = Task.Run(() => Record.Exception(() => keypad.TryRead(10000, out _)));
        await Task.Delay(50);
        keypad.Unplug();

        Assert.Same(read, await Task.WhenAny(read, Task.Delay(2000)));
        Assert.IsType<MxKeypadTransportException>(await read);
    }
}
