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
    /// <summary>The geometry of the default shape. That of a running deck comes from its link.</summary>
    public static readonly DeviceGeometry KnownGeometry = RemoteDeckShape.Default.Geometry;

    private readonly RemoteDeckLink _link;
    private int _slide;

    public RemoteDeckDevice(RemoteDeckLink link) : base(null, $"remote:{link.DeviceId}", autoConnect: false)
    {
        _link = link;
        DeviceGeometry geometry = link.Geometry;
        Buttons = [];
        Columns = geometry.Columns;
        Rows = geometry.Rows;
        RotaryCount = link.Shape.Dials;
        TouchButtonCount = geometry.GridSlots;
        VisibleX = [0, geometry.PanelWidth];
        VisibleY = [0, geometry.PanelHeight];
        Type = "Remote Deck";
        Displays = new Dictionary<string, DisplayInfo>
        {
            ["center"] = new() { Id = "\0M"u8.ToArray(), Width = geometry.PanelWidth, Height = geometry.PanelHeight }
        }.ToFrozenDictionary();

        _link.Key += OnKey;
        _link.DialTurned += OnDialTurned;
        _link.DialPressed += OnDialPressed;
        ConnectBlind();
    }

    /// <summary>The connection to the client.</summary>
    public RemoteDeckLink Link => _link;

    /// <inheritdoc />
    public override SKColor BlankColor => _link.Layered ? SKColors.Transparent : SKColors.Black;

    /// <inheritdoc />
    public override DeviceGeometry Geometry => _link.Geometry;

    /// <inheritdoc />
    public override bool RendersOwnEffects => true;

    /// <inheritdoc />
    public override bool ShowsDialValues => true;

    /// <inheritdoc />
    public override void SetDials(IReadOnlyList<DialValue> dials) => _link.SetDials(dials);

    /// <inheritdoc />
    protected override ISerialConnection CreateConnection() => new RemoteDeckConnection(SerialPath, _link.DeviceId);

    /// <inheritdoc />
    protected override void OnClosed()
    {
        _link.Key -= OnKey;
        _link.DialTurned -= OnDialTurned;
        _link.DialPressed -= OnDialPressed;
    }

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
        // Single keys of the new page wait for the rest of it, so that they all slide together.
        if (Volatile.Read(ref _slide) == 0)
            _link.Show();
        return true;
    }

    /// <summary>Holds back what is drawn until the whole grid was, or until <see cref="EndSlide"/>. The
    /// client then slides all keys at once.</summary>
    /// <param name="slide">1 for the next page, -1 for the previous one.</param>
    public void BeginSlide(int slide) => Volatile.Write(ref _slide, slide);

    /// <summary>Shows what is still held back, without a slide.</summary>
    public void EndSlide()
    {
        if (Interlocked.Exchange(ref _slide, 0) != 0)
            _link.Show();
    }

    /// <inheritdoc />
    public override async Task DrawCenterGridRegion(SKBitmap gridBitmap, bool refresh = true)
    {
        await base.DrawCenterGridRegion(gridBitmap, refresh);
        if (refresh && Interlocked.Exchange(ref _slide, 0) is var slide and not 0)
            _link.Show(slide);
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
        EmitSyntheticKeyTouch(index, ToEvent(down));

    private void OnDialTurned(int index, int steps) => EmitRotate(Knob(index), (sbyte)steps);

    private void OnDialPressed(int index, bool down) => EmitButton(Knob(index), ToEvent(down));

    /// <summary>The knobs are the first six button types, in the order of the dials.</summary>
    private static Constants.ButtonType Knob(int index) => Constants.ButtonType.KNOB_TL + index;

    private static Constants.ButtonEventType ToEvent(bool down) =>
        down ? Constants.ButtonEventType.BUTTON_DOWN : Constants.ButtonEventType.BUTTON_UP;
}
