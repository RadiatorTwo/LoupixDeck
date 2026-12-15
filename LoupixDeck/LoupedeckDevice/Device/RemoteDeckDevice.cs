using System.Collections.Frozen;
using LoupixDeck.LoupedeckDevice.Serial;
using LoupixDeck.Registry;
using LoupixDeck.Services.RemoteDeck;
using SkiaSharp;

namespace LoupixDeck.LoupedeckDevice.Device;

/// <summary>
/// A phone or another client in the local network that acts as a deck. Drawing goes to a
/// <see cref="RemoteDeckLink"/> before the conversion to a panel's colour format, and presses come back
/// from it as touches at the centre of the key.
/// </summary>
public sealed class RemoteDeckDevice : LoupedeckDevice
{
    private const int DefaultColumns = 4;
    private const int DefaultRows = 3;

    /// <summary>Twice the key of the Loupedeck family, so layers made for those scale evenly.</summary>
    private const int DefaultKeySize = 180;

    public static readonly DeviceGeometry KnownGeometry = new()
    {
        KeySize = DefaultKeySize,
        PanelWidth = DefaultColumns * DefaultKeySize,
        PanelHeight = DefaultRows * DefaultKeySize,
        StripWidth = 0,
        Columns = DefaultColumns,
        Rows = DefaultRows,
        PhysicalKeys = true,
        HasVibration = true,
        HasLedButtons = false
    };

    private readonly RemoteDeckLink _link;

    public RemoteDeckDevice(RemoteDeckLink link) : base(null, $"remote:{link.DeviceId}", autoConnect: false)
    {
        _link = link;
        DeviceGeometry geometry = link.Geometry;
        Buttons = [];
        Columns = geometry.Columns;
        Rows = geometry.Rows;
        RotaryCount = 0;
        TouchButtonCount = geometry.GridSlots;
        VisibleX = [0, geometry.PanelWidth];
        VisibleY = [0, geometry.PanelHeight];
        Type = "Remote Deck";
        Displays = new Dictionary<string, DisplayInfo>
        {
            ["center"] = new() { Id = "\0M"u8.ToArray(), Width = geometry.PanelWidth, Height = geometry.PanelHeight }
        }.ToFrozenDictionary();

        _link.Key += OnKey;
        ConnectBlind();
    }

    /// <inheritdoc />
    public override DeviceGeometry Geometry => _link.Geometry;

    /// <inheritdoc />
    public override bool RendersOwnEffects => true;

    /// <inheritdoc />
    protected override ISerialConnection CreateConnection() => new RemoteDeckConnection(SerialPath, _link.DeviceId);

    /// <inheritdoc />
    protected override void OnClosed() => _link.Key -= OnKey;

    /// <inheritdoc />
    protected override bool OutputRegion(string id, SKBitmap bitmap, SKRectI source, int x, int y)
    {
        SKRectI region = SKRectI.Create(x, y, source.Width, source.Height);
        for (int i = 0; i < Geometry.GridSlots; i++)
        {
            // The client gets whole keys only, and nothing in LoupixDeck draws less than one.
            SKRectI key = GetKeyRect(i);
            if (region.Contains(key))
                _link.Screen.Write(i, bitmap, source.Left + key.Left - x, source.Top + key.Top - y);
        }

        return true;
    }

    /// <inheritdoc />
    protected override bool ShowDisplay(string id)
    {
        _link.Show();
        return true;
    }

    /// <inheritdoc />
    public override Task SetBrightness(double value)
    {
        _link.SetBrightness(value);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override void Vibrate(byte pattern = Constants.VibrationPattern.Short) =>
        _link.Vibrate(RemoteVibration.Steps(pattern));

    /// <inheritdoc />
    protected override TouchTarget GetTarget(int x, int y) => new()
    {
        Screen = "center",
        Key = (KeyCalibration.NearestRow(y, Rows) * Columns) + KeyCalibration.NearestColumn(x, Columns)
    };

    private void OnKey(int index, bool down) =>
        EmitSyntheticKeyTouch(index, down ? Constants.ButtonEventType.BUTTON_DOWN : Constants.ButtonEventType.BUTTON_UP);
}
