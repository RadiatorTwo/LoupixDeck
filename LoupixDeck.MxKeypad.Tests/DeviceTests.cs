using LoupixDeck.LoupedeckDevice;
using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.LoupedeckDevice.MxKeypad;
using LoupixDeck.Registry;
using LoupixDeck.Utils;
using SkiaSharp;
using static LoupixDeck.MxKeypad.Tests.SessionTests;

namespace LoupixDeck.MxKeypad.Tests;

/// <summary>
/// The device class as the application uses it, on the simulated keypad and as a virtual device.
/// </summary>
public class DeviceTests
{
    private static readonly string Port = HidPort.For("046d", "c354");
    private const int ReconnectMs = 60;

    private static MxCreativeKeypadDevice Start(FakeKeypad keypad, MxKeypadOptions options = null) =>
        new(Port, () => keypad, options ?? Fast, autoConnect: true, ReconnectMs);

    private static async Task Draw(MxCreativeKeypadDevice device, int slot, SKColor color)
    {
        using SKBitmap key = Solid(color, device.KeySize);
        await device.DrawTouchSlot(slot, key);
    }

    /// <summary>Records what the application would see of keys and buttons.</summary>
    private static List<string> Listen(MxCreativeKeypadDevice device)
    {
        List<string> events = [];
        device.OnTouch += (_, e) =>
        {
            if (!e.Began && e.EventType == Constants.TouchEventType.TOUCH_START)
                return;

            string what = e.EventType == Constants.TouchEventType.TOUCH_START ? "down" : "up";
            lock (events)
                events.Add($"key {e.ChangedTouch.Target.Key} {what}");
        };
        device.OnButton += (_, e) =>
        {
            string what = e.EventType == Constants.ButtonEventType.BUTTON_DOWN ? "down" : "up";
            lock (events)
                events.Add($"{e.ButtonId} {what}");
        };
        device.OnConnect += (_, _) =>
        {
            lock (events)
                events.Add("connected");
        };
        device.OnDisconnect += (_, _) =>
        {
            lock (events)
                events.Add("disconnected");
        };
        return events;
    }

    private static string[] Seen(List<string> events)
    {
        lock (events)
            return [.. events];
    }

    [Fact]
    public void The_registry_knows_the_keypad()
    {
        DeviceRegistry.DeviceInfo info = DeviceRegistry.GetDeviceByVidPid("046D", "C354");

        Assert.NotNull(info);
        Assert.Equal("MX Creative Keypad", info.Name);
        Assert.Equal("mx-creative-keypad", info.Slug);
        Assert.Equal(typeof(MxCreativeKeypadDevice), info.DeviceType);
        Assert.False(info.IsRemote);

        DeviceGeometry geometry = info.Geometry;
        Assert.Equal((3, 3, 9), (geometry.Columns, geometry.Rows, geometry.GridSlots));
        Assert.Equal((480, 480, 0), (geometry.PanelWidth, geometry.PanelHeight, geometry.StripWidth));
        Assert.True(geometry.PhysicalKeys);
        Assert.False(geometry.HasVibration);
        Assert.False(geometry.HasLedButtons);

        KeyGridCalibration grid = geometry.DefaultKeyCalibration;
        Assert.Equal((118, 158, 158, 82, 65),
            (grid.KeySize, grid.SpacingX, grid.SpacingY, grid.FirstCenterX, grid.FirstCenterY));
    }

    [Fact]
    public void The_device_service_can_create_it()
    {
        // The call of LoupedeckDeviceService.StartDevice, on a port that leads to no hardware.
        DeviceRegistry.DeviceInfo info = DeviceRegistry.GetDeviceByVidPid("046d", "c354");
        LoupedeckDevice.Device.LoupedeckDevice device = (LoupedeckDevice.Device.LoupedeckDevice)Activator.CreateInstance(
            info.DeviceType, null, "virtual:mx-creative-keypad", info.Baudrate, true, Constants.DefaultReconnectInterval);

        try
        {
            Assert.IsType<MxCreativeKeypadDevice>(device);
            Assert.True(device.IsConnected);
            Assert.Equal((3, 3, 9, 0), (device.Columns, device.Rows, device.TouchButtonCount, device.RotaryCount));
            Assert.Equal([0, 1], device.Buttons);
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public void The_port_name_carries_the_serial_number()
    {
        Assert.Equal("hid:046d:c354", HidPort.For("046D", "C354"));
        Assert.Equal("hid:046d:c354", HidPort.For("046d", "c354", "  "));
        Assert.Equal("hid:046d:c354:2504ABC", HidPort.For("046d", "c354", " 2504ABC "));
        Assert.Null(HidPort.SerialOf("hid:046d:c354"));
        Assert.Null(HidPort.SerialOf("hid:046d:c354:"));
        Assert.Equal("2504ABC", HidPort.SerialOf("hid:046d:c354:2504ABC"));
        Assert.Equal("a:b", HidPort.SerialOf("hid:046d:c354:a:b"));
        Assert.Null(HidPort.SerialOf("COM4"));
        Assert.Null(HidPort.SerialOf("virtual:mx-creative-keypad"));
        Assert.Null(HidPort.SerialOf(null));
        Assert.True(HidPort.IsHidPort("HID:046d:c354"));
        Assert.False(HidPort.IsHidPort("/dev/ttyACM0"));
        Assert.False(HidPort.IsHidPort(null));
    }

    [Fact]
    public void Connecting_sets_the_keypad_up()
    {
        using FakeKeypad keypad = new();
        MxCreativeKeypadDevice device = Start(keypad);
        try
        {
            Assert.True(device.IsConnected);
            WaitFor(() => keypad.Snapshot(k => k.Diverted.Count == 2), "the side buttons");
            WaitFor(() => keypad.Snapshot(k => k.Images.Count > 0), "the first drawing");

            (byte[] serial, string version) = device.GetInfo();
            Assert.Empty(serial);
            Assert.Equal("0.0.0", version);
            Assert.Empty(keypad.Snapshot(k => k.ProtocolErrors.ToList()));
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public async Task A_key_is_drawn_at_its_place_on_the_keypad()
    {
        using FakeKeypad keypad = new();
        MxCreativeKeypadDevice device = Start(keypad);
        try
        {
            await Draw(device, 0, SKColors.Red);
            await Draw(device, 4, SKColors.Lime);
            await Draw(device, 8, SKColors.Blue);

            WaitFor(() => IsRed(keypad.KeyColor(0)) && IsGreen(keypad.KeyColor(4)) && IsBlue(keypad.KeyColor(8)),
                "the keys");
            foreach (int slot in new[] { 1, 2, 3, 5, 6, 7 })
                Assert.True(IsBlack(keypad.KeyColor(slot)), $"key {slot}");

            // The corners of the last key: where the references put it, to the pixel.
            Assert.True(IsBlue(keypad.PixelAt(339 + 3, 322 + 3)));
            Assert.True(IsBlue(keypad.PixelAt(339 + 114, 322 + 114)));
            Assert.True(IsBlack(keypad.PixelAt(339 - 3, 322 - 3)));
            Assert.True(IsBlack(keypad.PixelAt(339 + 121, 322 + 121)));
            Assert.Empty(keypad.Snapshot(k => k.ProtocolErrors.ToList()));
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public async Task A_whole_page_reaches_all_nine_keys()
    {
        using FakeKeypad keypad = new();
        MxCreativeKeypadDevice device = Start(keypad);
        try
        {
            List<SKBitmap> keys = [];
            for (int slot = 0; slot < 9; slot++)
                keys.Add(Solid(slot % 2 == 0 ? SKColors.Red : SKColors.Blue, device.KeySize));

            await device.DrawTouchSlotsAtomic(keys);
            keys.ForEach(k => k.Dispose());

            WaitFor(() => Enumerable.Range(0, 9).All(slot =>
                slot % 2 == 0 ? IsRed(keypad.KeyColor(slot)) : IsBlue(keypad.KeyColor(slot))), "the page");
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public async Task Clearing_the_displays_turns_every_key_black()
    {
        using FakeKeypad keypad = new();
        MxCreativeKeypadDevice device = Start(keypad);
        try
        {
            await Draw(device, 3, SKColors.Red);
            WaitFor(() => IsRed(keypad.KeyColor(3)), "the key");

            await device.ClearDisplays();

            WaitFor(() => IsBlack(keypad.KeyColor(3)), "the cleared key");
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public void Keys_and_side_buttons_reach_the_application()
    {
        using FakeKeypad keypad = new();
        MxCreativeKeypadDevice device = Start(keypad);
        try
        {
            List<string> events = Listen(device);
            WaitFor(() => keypad.Snapshot(k => k.Diverted.Count == 2), "the side buttons");

            keypad.HoldKeys(1);
            keypad.HoldKeys();
            keypad.HoldKeys(6);
            keypad.HoldKeys();
            keypad.HoldKeys(9);
            keypad.HoldKeys();
            keypad.HoldSideButtons(MxKeypadProtocol.LeftSideButton);
            keypad.HoldSideButtons();
            keypad.HoldSideButtons(MxKeypadProtocol.RightSideButton);
            keypad.HoldSideButtons();

            WaitFor(() => Seen(events).Length == 10, "the events");
            Assert.Equal(
            [
                "key 0 down", "key 0 up", "key 5 down", "key 5 up", "key 8 down", "key 8 up",
                "BUTTON0 down", "BUTTON0 up", "BUTTON1 down", "BUTTON1 up"
            ], Seen(events));
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public async Task The_brightness_follows_the_application()
    {
        using FakeKeypad keypad = new();
        MxCreativeKeypadDevice device = Start(keypad);
        try
        {
            await Draw(device, 2, SKColors.Red);
            await device.SetBrightness(0.5);
            WaitFor(() => keypad.Snapshot(k => k.BrightnessValues.Contains(50)), "the brightness");
            WaitFor(() => IsRed(keypad.KeyColor(2)), "the key");

            // Off, as the application asks for it when it switches the device off.
            await device.SetBrightness(0);
            WaitFor(() => IsBlack(keypad.KeyColor(2)), "the dark keys");

            // The smallest value above off is the keypad's lowest step, which it is at already.
            await device.SetBrightness(0.004);
            WaitFor(() => IsRed(keypad.KeyColor(2)), "the keys coming back");

            await device.SetBrightness(1);
            WaitFor(() => keypad.Snapshot(k => k.BrightnessValues.Contains(100)), "full brightness");
            Assert.Equal([50, 1, 100], keypad.Snapshot(k => k.BrightnessValues.ToArray()));
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public async Task Closing_after_switching_off_leaves_the_keypad_dark()
    {
        using FakeKeypad keypad = new();
        MxCreativeKeypadDevice device = Start(keypad);
        await Draw(device, 2, SKColors.Red);
        WaitFor(() => IsRed(keypad.KeyColor(2)), "the key");

        // What the application does on its way out.
        await device.ClearDisplays();
        await device.SetBrightness(0);
        device.Close();

        Assert.True(IsBlack(keypad.KeyColor(2)));
        Assert.False(keypad.IsOpen);
        Assert.Equal(1, keypad.Snapshot(k => k.BrightnessValues[^1]));
        Assert.Equal(2, keypad.Snapshot(k => k.Released.Count));
    }

    [Fact]
    public async Task An_unplugged_keypad_releases_its_keys_and_comes_back_complete()
    {
        using FakeKeypad keypad = new();
        MxCreativeKeypadDevice device = Start(keypad);
        try
        {
            List<string> events = Listen(device);
            await device.SetBrightness(0.7);
            await Draw(device, 4, SKColors.Red);
            WaitFor(() => IsRed(keypad.KeyColor(4)), "the key");
            WaitFor(() => keypad.Snapshot(k => k.BrightnessValues.Contains(70)), "the brightness");

            keypad.HoldKeys(2);
            keypad.HoldSideButtons(MxKeypadProtocol.LeftSideButton);
            WaitFor(() => Seen(events).Length == 2, "the presses");

            keypad.Unplug();

            WaitFor(() => Seen(events).Contains("disconnected"), "the disconnect");
            Assert.Equal(["key 1 down", "BUTTON0 down", "key 1 up", "BUTTON0 up", "disconnected"],
                Seen(events)[..5]);
            Assert.False(device.IsConnected);

            // It stays away for a few attempts, then it is plugged in again.
            int opens = keypad.Snapshot(k => k.OpenCount);
            WaitFor(() => keypad.Snapshot(k => k.OpenCount) >= opens + 2, "further attempts");
            Assert.False(device.IsConnected);
            keypad.Change(k => k.BrightnessValues.Clear());
            keypad.Replug();

            WaitFor(() => device.IsConnected, "the reconnect");
            WaitFor(() => Seen(events).Contains("connected"), "the connect event");
            WaitFor(() => keypad.Snapshot(k => k.Diverted.Count == 2), "the side buttons");
            WaitFor(() => keypad.Snapshot(k => k.BrightnessValues.Contains(70)), "the brightness again");
            WaitFor(() => IsRed(keypad.KeyColor(4)), "the key again");

            // And it works as before.
            keypad.HoldKeys(3);
            WaitFor(() => Seen(events).Contains("key 2 down"), "a key after the reconnect");
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public async Task A_keypad_that_is_not_there_yet_is_found_later()
    {
        using FakeKeypad keypad = new();
        keypad.Unplug();
        MxCreativeKeypadDevice device = Start(keypad);
        try
        {
            Assert.False(device.IsConnected);

            // Drawn and set while there is no keypad: neither fails, both arrive later.
            await Draw(device, 7, SKColors.Blue);
            await device.SetBrightness(0.3);
            keypad.Replug();

            WaitFor(() => device.IsConnected, "the connect");
            WaitFor(() => IsBlue(keypad.KeyColor(7)), "the key");
            WaitFor(() => keypad.Snapshot(k => k.BrightnessValues.Contains(30)), "the brightness");
        }
        finally
        {
            device.Close();
        }
    }

    [Theory]
    [InlineData(MxKeypadTransportError.AccessDenied)]
    [InlineData(MxKeypadTransportError.InUse)]
    public void A_keypad_that_cannot_be_opened_is_tried_again(MxKeypadTransportError error)
    {
        using FakeKeypad keypad = new() { OpenError = error };
        MxCreativeKeypadDevice device = Start(keypad);
        try
        {
            Assert.False(device.IsConnected);
            WaitFor(() => keypad.Snapshot(k => k.OpenCount) >= 3, "further attempts");

            keypad.Change(k => k.OpenError = null);

            WaitFor(() => device.IsConnected, "the connect");
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public void A_closed_device_leaves_the_keypad_alone()
    {
        using FakeKeypad keypad = new();
        MxCreativeKeypadDevice device = Start(keypad);
        WaitFor(() => keypad.Snapshot(k => k.Diverted.Count == 2), "the side buttons");

        device.Close();

        Assert.False(device.IsConnected);
        Assert.False(keypad.IsOpen);
        Assert.Equal([MxKeypadProtocol.LeftSideButton, MxKeypadProtocol.RightSideButton],
            keypad.Snapshot(k => k.Released.ToArray()));
        int opens = keypad.Snapshot(k => k.OpenCount);
        Thread.Sleep(ReconnectMs * 4);
        Assert.Equal(opens, keypad.Snapshot(k => k.OpenCount));
    }

    [Fact]
    public void Reconnecting_on_request_opens_the_keypad_again()
    {
        using FakeKeypad keypad = new();
        MxCreativeKeypadDevice device = Start(keypad);
        try
        {
            WaitFor(() => keypad.Snapshot(k => k.Diverted.Count == 2), "the side buttons");

            // What the application does after the computer woke up.
            device.Reconnect();

            Assert.True(device.IsConnected);
            Assert.Equal(2, keypad.Snapshot(k => k.OpenCount));
            WaitFor(() => keypad.Snapshot(k => k.Diverted.Count == 2), "the side buttons again");
        }
        finally
        {
            device.Close();
        }
    }

    // ── Virtual keypad: no transport at all ──────────────────────────────────────────────────

    private static MxCreativeKeypadDevice StartVirtual() =>
        new(null, "virtual:mx-creative-keypad", 0, true, ReconnectMs);

    private static SKColor VirtualPixel(MxCreativeKeypadDevice device, int x, int y)
    {
        using SKBitmap frame = new(new SKImageInfo(480, 480, SKColorType.Bgra8888, SKAlphaType.Opaque));
        device.VirtualState.CopyFrame("center", frame.GetPixels(), frame.RowBytes);
        return frame.GetPixel(x, y);
    }

    private static void Inject(MxCreativeKeypadDevice device, params byte[] payload) =>
        device.InjectInput([(byte)(3 + payload.Length), (byte)Constants.Command.BUTTON_PRESS, 0, .. payload]);

    [Fact]
    public async Task A_virtual_keypad_draws_into_the_simulator()
    {
        MxCreativeKeypadDevice device = StartVirtual();
        try
        {
            Assert.True(device.IsConnected);
            Assert.NotNull(device.VirtualState);

            await Draw(device, 0, SKColors.Red);
            await Draw(device, 8, SKColors.Blue);

            Assert.True(IsRed(VirtualPixel(device, 23 + 59, 6 + 59)));
            Assert.True(IsBlue(VirtualPixel(device, 339 + 59, 322 + 59)));
            Assert.True(IsBlack(VirtualPixel(device, 181 + 59, 164 + 59)));

            await device.SetBrightness(0.5);
            Assert.Equal(0.5, device.VirtualState.Brightness, 2);
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public void A_virtual_keypad_takes_the_simulators_keys_and_buttons()
    {
        MxCreativeKeypadDevice device = StartVirtual();
        try
        {
            List<string> events = Listen(device);
            for (int slot = 0; slot < 9; slot++)
            {
                byte code = device.PhysicalKeyCode(slot)!.Value;
                Inject(device, code, 0x00);
                Inject(device, code, 0x01);
            }

            // The simulator presses simple button n with the byte of BUTTON0 + n.
            foreach (Constants.ButtonType button in new[] { Constants.ButtonType.BUTTON0, Constants.ButtonType.BUTTON1 })
            {
                byte code = Constants.Buttons.First(b => b.Value == button).Key;
                Inject(device, code, 0x00);
                Inject(device, code, 0x01);
            }

            List<string> expected = [];
            for (int slot = 0; slot < 9; slot++)
                expected.AddRange([$"key {slot} down", $"key {slot} up"]);
            expected.AddRange(["BUTTON0 down", "BUTTON0 up", "BUTTON1 down", "BUTTON1 up"]);

            // The simulator's input is queued and read on another thread.
            WaitFor(() => Seen(events).Length == expected.Count, "the events");
            Assert.Equal(expected, Seen(events));

            Assert.Null(device.PhysicalKeyCode(9));
            Assert.Null(device.PhysicalKeyCode(-1));
        }
        finally
        {
            device.Close();
        }
    }

    [Fact]
    public void Every_panel_coordinate_belongs_to_the_nearest_key()
    {
        MxCreativeKeypadDevice device = StartVirtual();
        try
        {
            for (int slot = 0; slot < 9; slot++)
            {
                SKRectI key = MxKeypadScreen.KeyRect(slot);
                Assert.Equal(slot, device.SlotAt(key.MidX, key.MidY));
                Assert.Equal(slot, device.SlotAt(key.Left, key.Top));
                Assert.Equal(slot, device.SlotAt(key.Right - 1, key.Bottom - 1));
                Assert.Equal(key, device.GetKeyRect(slot));
            }

            Assert.Equal(0, device.SlotAt(0, 0));
            Assert.Equal(8, device.SlotAt(479, 479));
        }
        finally
        {
            device.Close();
        }
    }
}
