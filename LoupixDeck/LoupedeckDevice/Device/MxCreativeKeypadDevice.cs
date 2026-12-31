using System.Collections.Frozen;
using LoupixDeck.LoupedeckDevice.MxKeypad;
using LoupixDeck.LoupedeckDevice.Serial;
using LoupixDeck.Registry;
using LoupixDeck.Utils;
using SkiaSharp;

namespace LoupixDeck.LoupedeckDevice.Device;

/// <summary>
/// Logitech MX Creative Keypad (USB 046d:c354): nine keys with a display each, in a 3x3 grid,
/// and two plain buttons below them. No dials, no LEDs, no motor.
///
/// It is no Loupedeck and does not speak that protocol. It is a USB HID device driven with
/// HID++ 2.0 (see <see cref="MxKeypadProtocol"/>), so this class replaces the serial link with
/// an <see cref="MxKeypadConnection"/>: what is drawn goes to an <see cref="MxKeypadScreen"/>
/// and from there to the keypad as JPEG, key presses come back as touches at the centre of the
/// key, and the two buttons as the first two simple buttons.
///
/// Written without the keypad, after the open drivers named in <see cref="MxKeypadProtocol"/>
/// and against a simulated keypad. It has since run on a keypad under Windows: keys,
/// brightness, hot-plug and video. NOT VERIFIED ON HARDWARE under Linux and macOS.
/// </summary>
public sealed class MxCreativeKeypadDevice : LoupedeckDevice
{
    /// <summary>
    /// BUTTON_PRESS byte of the first key for the simulator of a virtual keypad, which has to
    /// press keys through the Loupedeck protocol. The real keypad never sends these. The same
    /// range the Razer Stream Controller X uses, outside <see cref="Constants.Buttons"/>.
    /// </summary>
    private const byte FirstKeyByte = 0x1b;

    /// <summary>
    /// One 480x480 panel behind nine key windows. The numbers are the ones Julusian's driver
    /// draws with (MIT, Copyright (c) 2024 Julian Waller): keys of 118 px, 158 px apart, the
    /// first at 23/6. The key grid can be measured and corrected in the settings like on every
    /// other model.
    /// </summary>
    public static readonly DeviceGeometry KnownGeometry = new()
    {
        KeySize = MxKeypadProtocol.KeySize,
        PanelWidth = MxKeypadProtocol.PanelSize,
        PanelHeight = MxKeypadProtocol.PanelSize,
        StripWidth = 0,
        Columns = MxKeypadProtocol.Columns,
        Rows = MxKeypadProtocol.Rows,
        PhysicalKeys = true,
        HasVibration = false,
        HasLedButtons = false,
        DefaultKeyCalibration = new KeyGridCalibration
        {
            KeySize = MxKeypadProtocol.KeySize,
            SpacingX = MxKeypadProtocol.KeyPitch,
            SpacingY = MxKeypadProtocol.KeyPitch,
            FirstCenterX = MxKeypadProtocol.FirstKeyX + (MxKeypadProtocol.KeySize / 2),
            FirstCenterY = MxKeypadProtocol.FirstKeyY + (MxKeypadProtocol.KeySize / 2)
        }
    };

    private readonly bool _virtual;
    private readonly string _serial;
    private readonly Func<IMxKeypadTransport> _createTransport;
    private readonly MxKeypadOptions _options;
    private readonly MxKeypadScreen _screen;
    private MxKeypadConnection _keypad;
    private int _brightness = -1;
    private string _lastOpenError;

    /// <summary>The constructor the device service calls. <paramref name="baudrate"/> has no meaning here.</summary>
    public MxCreativeKeypadDevice(string host = null, string path = null, int baudrate = 0,
        bool autoConnect = true, int reconnectInterval = Constants.DefaultReconnectInterval)
        : this(path, null, null, autoConnect, reconnectInterval)
    {
    }

    /// <summary>Drives the keypad behind <paramref name="createTransport"/>, which is asked for every connect attempt.</summary>
    public MxCreativeKeypadDevice(string path, Func<IMxKeypadTransport> createTransport, MxKeypadOptions options,
        bool autoConnect, int reconnectInterval)
        : base(null, path, 0, autoConnect: false, reconnectInterval)
    {
        _virtual = VirtualDevice.IsVirtualPort(path);
        _serial = HidPort.SerialOf(path);
        _createTransport = createTransport ?? (() => new HidSharpMxKeypadTransport(_serial));
        _options = options;
        _screen = _virtual ? null : new MxKeypadScreen();

        // The two buttons below the keys, left and right.
        Buttons = [0, 1];
        Columns = MxKeypadProtocol.Columns;
        Rows = MxKeypadProtocol.Rows;
        RotaryCount = 0;
        TouchButtonCount = MxKeypadProtocol.KeyCount;

        VisibleX = [0, MxKeypadProtocol.PanelSize];
        VisibleY = [0, MxKeypadProtocol.PanelSize];

        Type = "MX Creative Keypad";
        VendorId = "046d";
        ProductId = "c354";

        // The id only matters to a virtual keypad, whose simulator is fed Loupedeck frames.
        Displays = new Dictionary<string, DisplayInfo>
        {
            ["center"] = new()
            {
                Id = "\0M"u8.ToArray(),
                Width = MxKeypadProtocol.PanelSize,
                Height = MxKeypadProtocol.PanelSize
            }
        }.ToFrozenDictionary();

        // Not by the base constructor: connecting needs the fields set above.
        if (autoConnect)
            ConnectBlind();
    }

    /// <inheritdoc />
    public override DeviceGeometry Geometry => KnownGeometry;

    /// <inheritdoc />
    protected override ISerialConnection CreateConnection()
    {
        // A virtual keypad has no hardware: the base class's virtual transport takes over.
        if (_virtual)
            return null;

        MxKeypadConnection connection = new(SerialPath, _serial, _createTransport, _screen, _options);
        connection.KeyChanged += OnKey;
        connection.SideButtonChanged += OnSideButton;
        connection.OpenFailed += OnOpenFailed;
        connection.Connected += (_, _) => OnOpened();

        // The brightness asked for before the keypad was there, or before it came back.
        int brightness = Volatile.Read(ref _brightness);
        if (brightness >= 0)
            connection.SetBrightness(brightness);

        Volatile.Write(ref _keypad, connection);
        return connection;
    }

    /// <inheritdoc />
    protected override void OnClosed() => _screen?.Dispose();

    /// <inheritdoc />
    protected override bool OutputRegion(string id, SKBitmap bitmap, SKRectI source, int x, int y)
    {
        if (_virtual)
            return false;

        // Copied during the call; encoding and sending happen on the keypad's own thread.
        _screen.Write(bitmap, source, x, y);
        return true;
    }

    /// <inheritdoc />
    protected override bool ShowDisplay(string id)
    {
        if (_virtual)
            return false;

        _screen.Show();
        return true;
    }

    /// <inheritdoc />
    public override Task SetBrightness(double value)
    {
        if (_virtual)
            return base.SetBrightness(value);

        // 0 stays 0 and means off; everything above it is at least the keypad's lowest step.
        int percent = value <= 0 ? 0 : Math.Clamp((int)Math.Round(value * 100), 1, 100);
        Volatile.Write(ref _brightness, percent);
        Volatile.Read(ref _keypad)?.SetBrightness(percent);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override bool TryGetPhysicalKeySlot(byte raw, out int slot)
    {
        slot = raw - FirstKeyByte;
        if (slot >= 0 && slot < MxKeypadProtocol.KeyCount) return true;

        slot = -1;
        return false;
    }

    /// <inheritdoc />
    public override byte? PhysicalKeyCode(int slot) =>
        slot >= 0 && slot < MxKeypadProtocol.KeyCount ? (byte)(FirstKeyByte + slot) : null;

    /// <summary>
    /// Maps a panel coordinate to a grid slot. Only reached through the synthetic touches of
    /// the keys: the keypad has no touchscreen.
    /// </summary>
    protected override TouchTarget GetTarget(int x, int y)
    {
        x = Math.Clamp(x, VisibleX[0], VisibleX[1]) - VisibleX[0];
        y = Math.Clamp(y, VisibleY[0], VisibleY[1]) - VisibleY[0];

        // Nearest key centre: the grid has gaps, and this has to agree with the calibration
        // the renderer draws from.
        return new TouchTarget
        {
            Screen = "center",
            Key = (KeyCalibration.NearestRow(y, Rows) * Columns) + KeyCalibration.NearestColumn(x, Columns)
        };
    }

    private void OnKey(int slot, bool down)
    {
        if (slot >= 0 && slot < MxKeypadProtocol.KeyCount)
            EmitSyntheticKeyTouch(slot, ToEvent(down));
    }

    private void OnSideButton(int index, bool down)
    {
        if (index is 0 or 1)
            EmitButton(Constants.ButtonType.BUTTON0 + index, ToEvent(down));
    }

    private void OnOpened()
    {
        _lastOpenError = null;
        Console.WriteLine("[MxKeypad] The keypad is open.");
    }

    /// <summary>
    /// Says why the keypad cannot be opened, once: the attempt is repeated every few seconds
    /// for as long as it is missing.
    /// </summary>
    private void OnOpenFailed(MxKeypadTransportException error)
    {
        if (string.Equals(error.Message, _lastOpenError, StringComparison.Ordinal))
            return;

        _lastOpenError = error.Message;
        Console.WriteLine($"[MxKeypad] {error.Message}");
    }

    private static Constants.ButtonEventType ToEvent(bool down) =>
        down ? Constants.ButtonEventType.BUTTON_DOWN : Constants.ButtonEventType.BUTTON_UP;
}
