using LoupixDeck.LoupedeckDevice.MxKeypad;
using SkiaSharp;

namespace LoupixDeck.MxKeypad.Tests;

/// <summary>
/// The driver against the simulated keypad. This shows that the driver does what the references
/// describe, not that a real keypad agrees with them.
/// </summary>
public class SessionTests
{
    internal static readonly MxKeypadOptions Fast = new()
    {
        RequestTimeoutMs = 150,
        ImageAnswerTimeoutMs = 150,
        ImageIntervalMs = 5,
        BusyRetryDelayMs = 5,
        KeepAliveIntervalMs = 100,
        CloseTimeoutMs = 400,
        CombineKeys = true
    };

    internal static void WaitFor(Func<bool> done, string what, int timeoutMs = 5000)
    {
        long until = Environment.TickCount64 + timeoutMs;
        while (!done())
        {
            Assert.True(Environment.TickCount64 < until, $"Timed out waiting for: {what}");
            Thread.Sleep(5);
        }
    }

    internal static SKBitmap Solid(SKColor color, int size = MxKeypadProtocol.KeySize)
    {
        SKBitmap bitmap = new(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        bitmap.Erase(color);
        return bitmap;
    }

    internal static SKBitmap Noise(int seed, int size = MxKeypadProtocol.KeySize)
    {
        SKBitmap bitmap = new(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        Random random = new(seed);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
                bitmap.SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
        }

        return bitmap;
    }

    internal static void Paint(MxKeypadScreen screen, int slot, SKColor color)
    {
        using SKBitmap key = Solid(color);
        SKRectI rect = MxKeypadScreen.KeyRect(slot);
        screen.Write(key, SKRectI.Create(key.Width, key.Height), rect.Left, rect.Top);
    }

    internal static bool IsRed(SKColor c) => c.Red > 200 && c.Green < 70 && c.Blue < 70;

    internal static bool IsGreen(SKColor c) => c.Green > 200 && c.Red < 70 && c.Blue < 70;

    internal static bool IsBlue(SKColor c) => c.Blue > 200 && c.Red < 70 && c.Green < 70;

    internal static bool IsBlack(SKColor c) => c.Red < 30 && c.Green < 30 && c.Blue < 30;

    private static int ImageCount(FakeKeypad keypad) => keypad.Snapshot(k => k.Images.Count);

    /// <summary>Opens a session and waits until its first full drawing reached the keypad.</summary>
    private static MxKeypadSession Start(FakeKeypad keypad, MxKeypadScreen screen, MxKeypadOptions options = null)
    {
        MxKeypadSession session = new(keypad, screen, options ?? Fast);
        session.Open();
        WaitFor(() => !screen.HasChanges, "the first drawing");
        return session;
    }

    [Fact]
    public void Opening_finds_the_features_diverts_the_side_buttons_and_draws()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);

        List<byte[]> written = keypad.Snapshot(k => k.Written.Take(6).ToList());
        Assert.Equal(MxKeypadProtocol.BuildFeatureLookup(MxKeypadProtocol.KeysFeature), written[0]);
        Assert.Equal(MxKeypadProtocol.BuildFeatureLookup(MxKeypadProtocol.BrightnessFeature), written[1]);
        Assert.Equal(MxKeypadProtocol.BuildFeatureLookup(MxKeypadProtocol.KeepAliveFeature), written[2]);
        Assert.Equal(MxKeypadProtocol.BuildSetReporting(11, MxKeypadProtocol.LeftSideButton, true), written[3]);
        Assert.Equal(MxKeypadProtocol.BuildSetReporting(11, MxKeypadProtocol.RightSideButton, true), written[4]);
        Assert.Equal(MxKeypadProtocol.BuildKeepAlive(4, 10000), written[5]);

        Assert.Equal([MxKeypadProtocol.LeftSideButton, MxKeypadProtocol.RightSideButton],
            keypad.Snapshot(k => k.Diverted.Order().ToArray()));
        Assert.Empty(keypad.Snapshot(k => k.ProtocolErrors.ToList()));

        // Everything is drawn once, as one image over all nine keys.
        FakeImage first = keypad.Snapshot(k => k.Images[0]);
        Assert.Equal((23, 6, 434, 434), (first.X, first.Y, first.Width, first.Height));
    }

    [Fact]
    public void The_indices_the_keypad_reports_are_used()
    {
        using FakeKeypad keypad = new();
        keypad.Features[MxKeypadProtocol.KeysFeature] = 12;
        keypad.Features[MxKeypadProtocol.BrightnessFeature] = 16;
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        List<(int, bool)> side = [];
        session.SideButtonChanged += (index, down) =>
        {
            lock (side)
                side.Add((index, down));
        };

        session.SetBrightness(40);
        keypad.HoldSideButtons(MxKeypadProtocol.RightSideButton);

        WaitFor(() => keypad.Snapshot(k => k.BrightnessValues.Contains(40)), "the brightness");
        WaitFor(() => { lock (side) return side.Count == 1; }, "the side button");
        Assert.Equal((1, true), side[0]);
        Assert.Contains(keypad.Snapshot(k => k.Written.ToList()), r => r[0] == 0x11 && r[2] == 12 && r[3] == 0x3b);
    }

    [Fact]
    public void A_keypad_that_does_not_answer_the_lookup_is_driven_with_the_known_indices()
    {
        using FakeKeypad keypad = new();
        keypad.SilentIndices.Add(0);
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);

        session.SetBrightness(55);

        WaitFor(() => keypad.Snapshot(k => k.BrightnessValues.Contains(55)), "the brightness");
        Assert.Equal(2, keypad.Snapshot(k => k.Diverted.Count));
        Assert.NotEmpty(keypad.Snapshot(k => k.KeepAlives.ToList()));
    }

    [Fact]
    public void A_refused_lookup_also_falls_back_to_the_known_indices()
    {
        using FakeKeypad keypad = new();
        keypad.RefusedIndices[0] = 0x02;
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);

        Assert.Equal(2, keypad.Snapshot(k => k.Diverted.Count));
    }

    [Fact]
    public void A_key_is_drawn_where_it_belongs()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        int before = ImageCount(keypad);

        Paint(screen, 5, SKColors.Red);
        screen.Show();

        WaitFor(() => !screen.HasChanges, "the key");
        Assert.Equal(before + 1, ImageCount(keypad));
        FakeImage image = keypad.Snapshot(k => k.Images[^1]);
        Assert.Equal((339, 164, 118, 118), (image.X, image.Y, image.Width, image.Height));
        Assert.True(IsRed(keypad.KeyColor(5)));
        for (int slot = 0; slot < 9; slot++)
        {
            if (slot != 5)
                Assert.True(IsBlack(keypad.KeyColor(slot)), $"key {slot}");
        }

        // The whole key and nothing beside it.
        Assert.True(IsRed(keypad.PixelAt(339, 164)));
        Assert.True(IsRed(keypad.PixelAt(339 + 117, 164 + 117)));
        Assert.True(IsBlack(keypad.PixelAt(338, 164)));
        Assert.True(IsBlack(keypad.PixelAt(339 + 118, 164 + 118)));
        Assert.Empty(keypad.Snapshot(k => k.ProtocolErrors.ToList()));
    }

    [Fact]
    public void Nothing_is_sent_before_it_is_shown()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        int before = ImageCount(keypad);

        Paint(screen, 2, SKColors.Red);
        Thread.Sleep(100);
        Assert.Equal(before, ImageCount(keypad));

        screen.Show();
        WaitFor(() => IsRed(keypad.KeyColor(2)), "the key");
    }

    [Fact]
    public void Keys_changed_together_go_out_as_one_image()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        int before = ImageCount(keypad);

        Paint(screen, 0, SKColors.Red);
        Paint(screen, 4, SKColors.Lime);
        Paint(screen, 3, SKColors.Blue);
        screen.Show();

        WaitFor(() => !screen.HasChanges, "the keys");
        Assert.Equal(before + 1, ImageCount(keypad));
        FakeImage image = keypad.Snapshot(k => k.Images[^1]);
        Assert.Equal((23, 6, 276, 276), (image.X, image.Y, image.Width, image.Height));
        Assert.True(IsRed(keypad.KeyColor(0)));
        Assert.True(IsGreen(keypad.KeyColor(4)));
        Assert.True(IsBlue(keypad.KeyColor(3)));
        Assert.True(IsBlack(keypad.KeyColor(1)));
    }

    [Fact]
    public void Single_keys_can_be_asked_for()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen, Fast with { CombineKeys = false });

        // The first drawing was nine images already.
        Assert.Equal(9, ImageCount(keypad));
        Paint(screen, 0, SKColors.Red);
        Paint(screen, 8, SKColors.Blue);
        screen.Show();

        WaitFor(() => !screen.HasChanges, "the keys");
        Assert.Equal(11, ImageCount(keypad));
        Assert.All(keypad.Snapshot(k => k.Images.ToList()), i => Assert.Equal((118, 118), (i.Width, i.Height)));
        Assert.True(IsRed(keypad.KeyColor(0)));
        Assert.True(IsBlue(keypad.KeyColor(8)));
    }

    [Fact]
    public void Only_the_newest_content_of_a_key_is_sent()
    {
        using FakeKeypad keypad = new() { MinImageIntervalMs = 20 };
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen, Fast with { ImageIntervalMs = 40 });
        int before = ImageCount(keypad);

        for (int i = 0; i < 200; i++)
        {
            Paint(screen, 6, i % 2 == 0 ? SKColors.Red : SKColors.Blue);
            screen.Show();
        }

        Paint(screen, 6, SKColors.Lime);
        screen.Show();

        WaitFor(() => !screen.HasChanges, "the key");
        Assert.True(IsGreen(keypad.KeyColor(6)));
        Assert.InRange(ImageCount(keypad) - before, 1, 20);
        Assert.Equal(0, keypad.Snapshot(k => k.BusyAnswered));
    }

    [Fact]
    public void A_busy_screen_gets_the_image_again()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        int before = ImageCount(keypad);
        keypad.Change(k => k.BusyAnswers = 3);

        Paint(screen, 1, SKColors.Red);
        screen.Show();

        WaitFor(() => !screen.HasChanges, "the key");
        Assert.True(IsRed(keypad.KeyColor(1)));
        Assert.Equal(3, keypad.Snapshot(k => k.BusyAnswered));
        Assert.Equal(before + 4, ImageCount(keypad));
    }

    [Fact]
    public void A_key_the_screen_never_takes_is_given_up()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen, Fast with { MaxBusyRetries = 3 });
        int before = ImageCount(keypad);
        keypad.Change(k => k.BusyAnswers = 1000);

        Paint(screen, 1, SKColors.Red);
        screen.Show();

        WaitFor(() => !screen.HasChanges, "giving up");
        Assert.Equal(before + 4, ImageCount(keypad));
        Thread.Sleep(60);
        Assert.Equal(before + 4, ImageCount(keypad));

        // A new change of the key is tried again.
        keypad.Change(k => k.BusyAnswers = 0);
        Paint(screen, 1, SKColors.Blue);
        screen.Show();
        WaitFor(() => IsBlue(keypad.KeyColor(1)), "the key");
    }

    [Fact]
    public void A_keypad_that_stays_busy_for_images_over_several_keys_gets_single_keys()
    {
        using FakeKeypad keypad = new() { MaxWidthAccepted = MxKeypadProtocol.KeySize };
        using MxKeypadScreen screen = new();
        Paint(screen, 0, SKColors.Red);
        Paint(screen, 8, SKColors.Blue);
        screen.Show();
        using MxKeypadSession session = new(keypad, screen, Fast with { MaxBusyRetries = 2 });
        session.Open();

        WaitFor(() => !screen.HasChanges, "the keys");
        Assert.Equal(3, keypad.Snapshot(k => k.BusyAnswered));
        List<FakeImage> shown = keypad.Snapshot(k => k.Images.Where(i => i.Shown).ToList());
        Assert.Equal(9, shown.Count);
        Assert.All(shown, i => Assert.Equal((118, 118), (i.Width, i.Height)));
        Assert.True(IsRed(keypad.KeyColor(0)));
        Assert.True(IsBlue(keypad.KeyColor(8)));

        // It stays with single keys for the rest of the connection.
        Paint(screen, 1, SKColors.Lime);
        Paint(screen, 2, SKColors.Lime);
        screen.Show();
        WaitFor(() => !screen.HasChanges, "two more keys");
        Assert.Equal(3, keypad.Snapshot(k => k.BusyAnswered));
        Assert.Equal(11, keypad.Snapshot(k => k.Images.Count(i => i.Shown)));
    }

    [Fact]
    public void An_image_too_long_for_the_keypad_is_split_into_keys()
    {
        // Noise does not compress: the panel as one image stays above the limit at every quality.
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using SKBitmap noise = Noise(7, MxKeypadProtocol.PanelSize);
        screen.Write(noise, SKRectI.Create(noise.Width, noise.Height), 0, 0);
        screen.Show();
        using MxKeypadSession session = new(keypad, screen, Fast with { JpegQuality = 100 });
        session.Open();

        WaitFor(() => !screen.HasChanges, "the keys", 15000);
        List<FakeImage> images = keypad.Snapshot(k => k.Images.ToList());
        Assert.Equal(9, images.Count);
        Assert.All(images, i => Assert.Equal((118, 118), (i.Width, i.Height)));
        Assert.All(images, i => Assert.InRange(i.Jpeg.Length, 1, MxKeypadProtocol.MaxImageBytes));
        Assert.Contains(images, i => i.Packets > 1);
        Assert.Equal(0, keypad.Snapshot(k => k.BusyAnswered));
        Assert.Empty(keypad.Snapshot(k => k.ProtocolErrors.ToList()));

        // Once everything is shown, keys are combined again.
        Paint(screen, 0, SKColors.Red);
        Paint(screen, 1, SKColors.Red);
        screen.Show();
        WaitFor(() => !screen.HasChanges, "two keys");
        Assert.Equal(276, keypad.Snapshot(k => k.Images[^1].Width));
    }

    [Fact]
    public void Images_keep_their_distance()
    {
        using FakeKeypad keypad = new() { MinImageIntervalMs = 30 };
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen, Fast with { ImageIntervalMs = 45 });

        for (int i = 0; i < 6; i++)
        {
            Paint(screen, i, SKColors.Red);
            screen.Show();
            WaitFor(() => !screen.HasChanges, "the key");
        }

        Assert.Equal(0, keypad.Snapshot(k => k.BusyAnswered));
    }

    [Fact]
    public void Held_keys_become_presses_and_releases()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        List<(int, bool)> keys = [];
        session.KeyChanged += (slot, down) =>
        {
            lock (keys)
                keys.Add((slot, down));
        };

        keypad.HoldKeys(1);
        keypad.HoldKeys(1, 9);
        keypad.HoldKeys(9);
        keypad.HoldKeys();

        WaitFor(() => { lock (keys) return keys.Count == 4; }, "the keys");
        Assert.Equal([(0, true), (8, true), (0, false), (8, false)], keys);
    }

    [Fact]
    public void The_side_buttons_are_reported_as_left_and_right()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        List<(int, bool)> side = [];
        session.SideButtonChanged += (index, down) =>
        {
            lock (side)
                side.Add((index, down));
        };

        keypad.HoldSideButtons(MxKeypadProtocol.LeftSideButton);
        keypad.HoldSideButtons(MxKeypadProtocol.LeftSideButton, MxKeypadProtocol.RightSideButton);
        keypad.HoldSideButtons();

        WaitFor(() => { lock (side) return side.Count == 4; }, "the side buttons");
        Assert.Equal([(0, true), (1, true), (0, false), (1, false)], side);
    }

    [Fact]
    public void Unplugging_releases_what_is_held_and_then_reports_the_loss()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        List<string> events = [];
        session.KeyChanged += (slot, down) => Add($"key {slot} {(down ? "down" : "up")}");
        session.SideButtonChanged += (index, down) => Add($"side {index} {(down ? "down" : "up")}");
        session.Lost += _ => Add("lost");

        keypad.HoldKeys(3);
        keypad.HoldSideButtons(MxKeypadProtocol.RightSideButton);
        WaitFor(() => { lock (events) return events.Count == 2; }, "the presses");
        keypad.Unplug();

        WaitFor(() => { lock (events) return events.Contains("lost"); }, "the loss");
        Assert.Equal(["key 2 down", "side 1 down", "key 2 up", "side 1 up", "lost"], events);
        return;

        void Add(string text)
        {
            lock (events)
                events.Add(text);
        }
    }

    [Fact]
    public void Closing_hands_the_side_buttons_back_and_is_no_loss()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        MxKeypadSession session = Start(keypad, screen);
        bool lost = false;
        List<(int, bool)> keys = [];
        session.Lost += _ => lost = true;
        session.KeyChanged += (slot, down) =>
        {
            lock (keys)
                keys.Add((slot, down));
        };
        keypad.HoldKeys(7);
        WaitFor(() => { lock (keys) return keys.Count == 1; }, "the press");

        session.Dispose();

        Assert.Equal([MxKeypadProtocol.LeftSideButton, MxKeypadProtocol.RightSideButton],
            keypad.Snapshot(k => k.Released.ToArray()));
        Assert.False(keypad.IsOpen);
        WaitFor(() => { lock (keys) return keys.Count == 2; }, "the release");
        Assert.Equal((6, false), keys[1]);
        Thread.Sleep(50);
        Assert.False(lost);
    }

    [Fact]
    public void The_brightness_is_sent_and_never_zero()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        Paint(screen, 4, SKColors.Red);
        screen.Show();
        WaitFor(() => IsRed(keypad.KeyColor(4)), "the key");

        session.SetBrightness(70);
        WaitFor(() => keypad.Snapshot(k => k.BrightnessValues.Contains(70)), "the brightness");

        // Off: the lowest brightness the keypad takes, and a black panel.
        session.SetBrightness(0);
        WaitFor(() => IsBlack(keypad.KeyColor(4)), "the black panel");
        Assert.Equal([70, 1], keypad.Snapshot(k => k.BrightnessValues.ToArray()));

        // A change while it is off is not shown.
        Paint(screen, 0, SKColors.Blue);
        screen.Show();
        Thread.Sleep(80);
        Assert.True(IsBlack(keypad.KeyColor(0)));

        session.SetBrightness(30);
        WaitFor(() => IsRed(keypad.KeyColor(4)) && IsBlue(keypad.KeyColor(0)), "the keys coming back");
        Assert.Equal([70, 1, 30], keypad.Snapshot(k => k.BrightnessValues.ToArray()));
        Assert.DoesNotContain(0, keypad.Snapshot(k => k.BrightnessValues.ToArray()));
    }

    [Fact]
    public void The_keep_alive_is_repeated()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);

        WaitFor(() => keypad.Snapshot(k => k.KeepAlives.Count >= 3), "three keep-alives");
        Assert.All(keypad.Snapshot(k => k.KeepAlives.ToList()), ms => Assert.Equal(10000, ms));
    }

    [Fact]
    public void A_refused_keep_alive_is_not_sent_again()
    {
        using FakeKeypad keypad = new();
        keypad.RefusedIndices[MxKeypadProtocol.KnownKeepAliveIndex] = 0x05;
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);

        Thread.Sleep(350);
        Paint(screen, 0, SKColors.Red);
        screen.Show();

        WaitFor(() => IsRed(keypad.KeyColor(0)), "the key");
        Assert.Single(keypad.Snapshot(k => k.Written.Where(r => r[0] == 0x11 && r[2] == 4).ToList()));
    }

    [Fact]
    public void A_keypad_without_keep_alive_gets_none()
    {
        using FakeKeypad keypad = new();
        keypad.Features.Remove(MxKeypadProtocol.KeepAliveFeature);
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);

        Thread.Sleep(250);
        Paint(screen, 0, SKColors.Red);
        screen.Show();

        WaitFor(() => IsRed(keypad.KeyColor(0)), "the key");
        Assert.Empty(keypad.Snapshot(k => k.KeepAlives.ToList()));
        Assert.DoesNotContain(keypad.Snapshot(k => k.Written.ToList()), r => r[0] == 0x11 && r[2] == 4);
    }

    [Fact]
    public void A_silent_keep_alive_is_no_reason_to_stop()
    {
        using FakeKeypad keypad = new();
        keypad.SilentIndices.Add(MxKeypadProtocol.KnownKeepAliveIndex);
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);

        Paint(screen, 8, SKColors.Red);
        screen.Show();

        WaitFor(() => IsRed(keypad.KeyColor(8)), "the key");
        WaitFor(() => keypad.Snapshot(k => k.Written.Count(r => r[0] == 0x11 && r[2] == 4) >= 2),
            "another keep-alive");
    }

    [Fact]
    public void Everything_is_drawn_again_when_the_display_becomes_active()
    {
        // keydeck: what is sent before the first keep-alive took effect is confirmed but not visible.
        using FakeKeypad keypad = new() { NeedsKeepAliveToShow = true };
        keypad.SilentIndices.Add(MxKeypadProtocol.KnownKeepAliveIndex);
        using MxKeypadScreen screen = new();
        Paint(screen, 4, SKColors.Red);
        screen.Show();
        using MxKeypadSession session = Start(keypad, screen);

        Assert.False(keypad.Snapshot(k => k.Images[^1].Shown));
        Assert.True(IsBlack(keypad.KeyColor(4)));

        // Now the keep-alive gets through, and the keypad reports its display active.
        keypad.Change(k => k.SilentIndices.Clear());

        WaitFor(() => IsRed(keypad.KeyColor(4)), "the redraw");
    }

    [Fact]
    public void Images_go_on_without_answers()
    {
        using FakeKeypad keypad = new() { SilentImages = true };
        using MxKeypadScreen screen = new();
        Paint(screen, 4, SKColors.Red);
        screen.Show();
        using MxKeypadSession session = new(keypad, screen, Fast with { MaxMissingAnswers = 2 });
        session.Open();

        WaitFor(() => !screen.HasChanges, "the first drawing");
        Assert.True(IsRed(keypad.KeyColor(4)));

        // From here on no image waits for an answer.
        int before = ImageCount(keypad);
        long start = Environment.TickCount64;
        for (int i = 0; i < 5; i++)
        {
            Paint(screen, 0, i % 2 == 0 ? SKColors.Blue : SKColors.Lime);
            screen.Show();
            WaitFor(() => !screen.HasChanges, "a key");
        }

        Assert.True(Environment.TickCount64 - start < 5 * Fast.ImageAnswerTimeoutMs);
        Assert.Equal(before + 5, ImageCount(keypad));
        Assert.True(IsBlue(keypad.KeyColor(0)));
    }

    [Fact]
    public void Reports_it_does_not_know_change_nothing()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        List<(int, bool)> keys = [];
        bool lost = false;
        session.Lost += _ => lost = true;
        session.KeyChanged += (slot, down) =>
        {
            lock (keys)
                keys.Add((slot, down));
        };

        keypad.Send();
        keypad.Send(0x13);
        keypad.Send(0x13, 0xff, 0x02, 0x00, 0xc8);
        keypad.Send(0x99, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07);
        keypad.Send(0x11, 0xff, 0xff, 0x00, 0x0b, 0x09);
        keypad.Send(0x13, 0xff, 0x02, 0x2b, 0xc9, 0x77, 0x00);
        keypad.Send(new byte[4095]);
        keypad.HoldKeys(2);

        WaitFor(() => { lock (keys) return keys.Count == 1; }, "the key");
        Paint(screen, 3, SKColors.Red);
        screen.Show();
        WaitFor(() => IsRed(keypad.KeyColor(3)), "the drawing");
        Assert.False(lost);
    }

    [Fact]
    public void A_failing_key_handler_does_not_stop_the_keys()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);
        int seen = 0;
        session.KeyChanged += (_, _) =>
        {
            Interlocked.Increment(ref seen);
            throw new InvalidOperationException("handler");
        };

        keypad.HoldKeys(1);
        keypad.HoldKeys();

        WaitFor(() => Volatile.Read(ref seen) == 2, "both events");
    }

    [Theory]
    [InlineData(MxKeypadTransportError.NotFound)]
    [InlineData(MxKeypadTransportError.AccessDenied)]
    [InlineData(MxKeypadTransportError.InUse)]
    public void A_keypad_that_cannot_be_opened_says_why(MxKeypadTransportError error)
    {
        using FakeKeypad keypad = new() { OpenError = error };
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = new(keypad, screen, Fast);

        Assert.Equal(error, Assert.Throws<MxKeypadTransportException>(session.Open).Error);
    }

    [Fact]
    public void A_region_larger_than_a_key_reaches_every_key_it_covers()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);

        // The whole panel in one write, as a page change draws it.
        using SKBitmap panel = Solid(SKColors.Blue, MxKeypadProtocol.PanelSize);
        screen.Write(panel, SKRectI.Create(panel.Width, panel.Height), 0, 0);
        screen.Show();

        WaitFor(() => !screen.HasChanges, "the panel");
        for (int slot = 0; slot < 9; slot++)
            Assert.True(IsBlue(keypad.KeyColor(slot)), $"key {slot}");
    }

    [Fact]
    public void A_part_of_a_bitmap_is_taken_from_where_it_was_asked()
    {
        using FakeKeypad keypad = new();
        using MxKeypadScreen screen = new();
        using MxKeypadSession session = Start(keypad, screen);

        // A bitmap that is red on the left and blue on the right; only the right half is drawn.
        using SKBitmap both = new(new SKImageInfo(236, 118, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (SKCanvas canvas = new(both))
        {
            canvas.Clear(SKColors.Red);
            using SKPaint blue = new() { Color = SKColors.Blue };
            canvas.DrawRect(SKRect.Create(118, 0, 118, 118), blue);
        }

        SKRectI rect = MxKeypadScreen.KeyRect(7);
        screen.Write(both, SKRectI.Create(118, 0, 118, 118), rect.Left, rect.Top);
        screen.Show();

        WaitFor(() => IsBlue(keypad.KeyColor(7)), "the key");
        Assert.True(IsBlack(keypad.KeyColor(6)));
        Assert.True(IsBlack(keypad.KeyColor(8)));
    }
}
