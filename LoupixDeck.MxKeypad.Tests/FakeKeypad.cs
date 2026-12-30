using System.Collections.Concurrent;
using LoupixDeck.LoupedeckDevice.MxKeypad;
using SkiaSharp;

namespace LoupixDeck.MxKeypad.Tests;

/// <summary>One image the fake keypad was sent, whether it showed it or not.</summary>
public sealed record FakeImage(int X, int Y, int Width, int Height, byte[] Jpeg, int Packets, bool Shown);

/// <summary>
/// A keypad that exists only in memory, in the place of the USB transport. It answers requests,
/// puts the JPEG of an image back together from its packets and draws it on a 480x480 screen,
/// reports keys, and can be told to be busy, to refuse, to stay silent or to be unplugged.
///
/// It behaves the way the references describe the keypad, which is all that is known of it here:
/// nobody checked this simulation against a real one.
/// </summary>
public sealed class FakeKeypad : IMxKeypadTransport
{
    private static readonly byte[] Wake = [];

    private readonly object _gate = new();
    private BlockingCollection<byte[]> _inbox = [];
    private bool _present = true;
    private bool _open;
    private bool _displayActive;
    private byte[] _jpeg;
    private int _jpegFilled;
    private int _nextPacket;
    private (int X, int Y, int Width, int Height) _target;
    private long _lastImageTicks;

    /// <summary>Feature id to index, as the lookup answers it. Remove one to make it missing.</summary>
    public Dictionary<ushort, byte> Features { get; } = new()
    {
        [MxKeypadProtocol.KeepAliveFeature] = MxKeypadProtocol.KnownKeepAliveIndex,
        [MxKeypadProtocol.KeysFeature] = MxKeypadProtocol.KnownKeysIndex,
        [MxKeypadProtocol.BrightnessFeature] = MxKeypadProtocol.KnownBrightnessIndex
    };

    /// <summary>Requests to these feature indices get no answer at all.</summary>
    public HashSet<byte> SilentIndices { get; } = [];

    /// <summary>Requests to these feature indices are refused with the given error code.</summary>
    public Dictionary<byte, byte> RefusedIndices { get; } = [];

    /// <summary>When set, <see cref="Open"/> fails with it.</summary>
    public MxKeypadTransportError? OpenError { get; set; }

    /// <summary>How many of the next images are answered with "busy" and not shown.</summary>
    public int BusyAnswers { get; set; }

    /// <summary>Images wider than this are answered with "busy", as if the keypad only took single keys.</summary>
    public int MaxWidthAccepted { get; set; } = int.MaxValue;

    /// <summary>Image packets get no answer.</summary>
    public bool SilentImages { get; set; }

    /// <summary>An image that follows the one before faster than this is answered with "busy".</summary>
    public int MinImageIntervalMs { get; set; }

    /// <summary>
    /// Like keydeck describes a keypad after power on: nothing is visible until the first
    /// keep-alive made the display active, which the keypad then reports.
    /// </summary>
    public bool NeedsKeepAliveToShow { get; set; }

    /// <summary>Every report written, in order.</summary>
    public List<byte[]> Written { get; } = [];

    /// <summary>Every complete image received, in order.</summary>
    public List<FakeImage> Images { get; } = [];

    /// <summary>What the packets did that a keypad would not expect.</summary>
    public List<string> ProtocolErrors { get; } = [];

    public List<int> BrightnessValues { get; } = [];

    public List<int> KeepAlives { get; } = [];

    /// <summary>The side buttons that are reported to the host right now.</summary>
    public HashSet<int> Diverted { get; } = [];

    /// <summary>The control ids that were handed back to the firmware, in order.</summary>
    public List<int> Released { get; } = [];

    public int OpenCount { get; private set; }

    public int BusyAnswered { get; private set; }

    /// <summary>What the panel shows.</summary>
    public SKBitmap Screen { get; } = NewScreen();

    public bool IsOpen
    {
        get
        {
            lock (_gate)
                return _open;
        }
    }

    public string Description => "fake keypad";

    public void Open()
    {
        lock (_gate)
        {
            OpenCount++;
            if (!_present)
                throw new MxKeypadTransportException(MxKeypadTransportError.NotFound, "No keypad is connected.");
            if (OpenError is { } error)
                throw new MxKeypadTransportException(error, $"Open failed: {error}.");

            _inbox = [];
            _open = true;
        }
    }

    public void Write(byte[] report)
    {
        lock (_gate)
        {
            if (!_open || !_present)
                throw new MxKeypadTransportException(MxKeypadTransportError.Lost, "The keypad is gone.");

            Written.Add(report);
            if (report[0] == MxKeypadProtocol.ImageReportId)
                TakeImagePacket(report);
            else if (report[0] == MxKeypadProtocol.HidppReportId)
                TakeRequest(report);
            else
                ProtocolErrors.Add($"A report {report[0]:x2} was written.");
        }
    }

    public bool TryRead(int timeoutMs, out byte[] report)
    {
        BlockingCollection<byte[]> inbox;
        lock (_gate)
        {
            if (!_open)
                throw new MxKeypadTransportException(MxKeypadTransportError.Lost, "The keypad is gone.");
            inbox = _inbox;
        }

        if (inbox.TryTake(out report, timeoutMs) && report.Length > 0)
            return true;

        report = null;
        lock (_gate)
        {
            if (!_open || !_present)
                throw new MxKeypadTransportException(MxKeypadTransportError.Lost, "The keypad is gone.");
        }

        return false;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _open = false;
            _inbox.Add(Wake);
        }
    }

    /// <summary>Pulls the plug: whoever has the keypad open finds it gone.</summary>
    public void Unplug()
    {
        lock (_gate)
        {
            _present = false;
            _open = false;
            _inbox.Add(Wake);
        }
    }

    /// <summary>Plugs it back in, as it comes out of the box: dark, nothing diverted.</summary>
    public void Replug()
    {
        lock (_gate)
        {
            _present = true;
            _displayActive = false;
            _jpeg = null;
            Diverted.Clear();
            Screen.Erase(SKColors.Black);
        }
    }

    /// <summary>Reports the LCD keys that are held now, ids 1 to 9. None releases them all.</summary>
    public void HoldKeys(params int[] ids)
    {
        byte[] report = new byte[MxKeypadProtocol.EventReportLength];
        report[0] = MxKeypadProtocol.EventReportId;
        report[1] = MxKeypadProtocol.DeviceIndex;
        report[2] = MxKeypadProtocol.DisplayIndex;
        report[5] = 0x01;
        for (int i = 0; i < ids.Length; i++)
            report[6 + i] = (byte)ids[i];
        Send(report);
    }

    /// <summary>
    /// Reports the side buttons that are held now, as control ids. Like the keypad, it says
    /// nothing about a button that was not diverted.
    /// </summary>
    public void HoldSideButtons(params int[] controlIds)
    {
        byte[] report = new byte[MxKeypadProtocol.HidppReportLength];
        lock (_gate)
        {
            report[0] = MxKeypadProtocol.HidppReportId;
            report[1] = MxKeypadProtocol.DeviceIndex;
            report[2] = Features.GetValueOrDefault(MxKeypadProtocol.KeysFeature, MxKeypadProtocol.KnownKeysIndex);
            int offset = 4;
            foreach (int id in controlIds.Where(Diverted.Contains))
            {
                report[offset++] = (byte)(id >> 8);
                report[offset++] = (byte)id;
            }
        }

        Send(report);
    }

    /// <summary>Sends any report to the host.</summary>
    public void Send(params byte[] report)
    {
        lock (_gate)
        {
            if (_open)
                _inbox.Add(report);
        }
    }

    /// <summary>The colour in the middle of a key on the screen.</summary>
    public SKColor KeyColor(int slot)
    {
        (int x, int y) = MxKeypadProtocol.KeyOrigin(slot);
        lock (_gate)
            return Screen.GetPixel(x + (MxKeypadProtocol.KeySize / 2), y + (MxKeypadProtocol.KeySize / 2));
    }

    /// <summary>The colour of one pixel of the screen.</summary>
    public SKColor PixelAt(int x, int y)
    {
        lock (_gate)
            return Screen.GetPixel(x, y);
    }

    /// <summary>Changes how the keypad behaves while the driver is using it.</summary>
    public void Change(Action<FakeKeypad> change)
    {
        lock (_gate)
            change(this);
    }

    /// <summary>A copy of what was recorded so far, safe to look at while the driver keeps writing.</summary>
    public T Snapshot<T>(Func<FakeKeypad, T> read)
    {
        lock (_gate)
            return read(this);
    }

    private static SKBitmap NewScreen()
    {
        SKBitmap screen = new(new SKImageInfo(MxKeypadProtocol.PanelSize, MxKeypadProtocol.PanelSize,
            SKColorType.Bgra8888, SKAlphaType.Premul));
        screen.Erase(SKColors.Black);
        return screen;
    }

    private void TakeRequest(byte[] report)
    {
        if (report.Length != MxKeypadProtocol.HidppReportLength)
            ProtocolErrors.Add($"A request of {report.Length} bytes.");

        byte index = report[2];
        int function = report[3] >> 4;

        if (SilentIndices.Contains(index))
            return;
        if (RefusedIndices.TryGetValue(index, out byte code))
        {
            Answer(MxKeypadProtocol.HidppReportId, 0xff, 0xff, index, report[3], code);
            return;
        }

        if (index == 0 && function == 0)
        {
            ushort feature = (ushort)((report[4] << 8) | report[5]);
            Answer(MxKeypadProtocol.HidppReportId, 0xff, 0x00, report[3], Features.GetValueOrDefault(feature), 0x00,
                0x01);
            return;
        }

        if (Features.TryGetValue(MxKeypadProtocol.KeysFeature, out byte keys) && index == keys && function == 3)
        {
            int control = (report[4] << 8) | report[5];
            if (report[6] == 0x03)
                Diverted.Add(control);
            else if (Diverted.Remove(control))
                Released.Add(control);
        }
        else if (Features.TryGetValue(MxKeypadProtocol.BrightnessFeature, out byte brightness)
                 && index == brightness && function == 2)
        {
            BrightnessValues.Add((report[4] << 8) | report[5]);
        }
        else if (Features.TryGetValue(MxKeypadProtocol.KeepAliveFeature, out byte keepAlive)
                 && index == keepAlive && function == 1)
        {
            KeepAlives.Add((report[4] << 8) | report[5]);
            Answer(MxKeypadProtocol.HidppReportId, 0xff, index, report[3]);
            if (!_displayActive)
            {
                _displayActive = true;
                Answer(MxKeypadProtocol.EventReportId, 0xff, MxKeypadProtocol.DisplayIndex, 0x10, 0xc5,
                    MxKeypadProtocol.DisplayStateActive);
            }

            return;
        }
        else
        {
            // An index nothing lives at: HID++ answers with "invalid feature index".
            Answer(MxKeypadProtocol.HidppReportId, 0xff, 0xff, index, report[3], 0x06);
            return;
        }

        Answer(MxKeypadProtocol.HidppReportId, 0xff, index, report[3]);
    }

    private void TakeImagePacket(byte[] report)
    {
        if (report.Length != MxKeypadProtocol.ImageReportLength)
            ProtocolErrors.Add($"An image packet of {report.Length} bytes.");
        if (report[1] != 0xff || report[2] != MxKeypadProtocol.DisplayIndex
                              || report[3] != MxKeypadProtocol.ImageFunctionByte)
            ProtocolErrors.Add("An image packet with a wrong header.");

        byte part = report[4];
        int number = part & 0x0f;
        bool first = (part & 0x80) != 0;
        bool last = (part & 0x40) != 0;
        if ((part & 0x20) == 0)
            ProtocolErrors.Add($"The part byte {part:x2} lacks its marker.");

        int offset;
        if (first)
        {
            if (number != 1)
                ProtocolErrors.Add($"The first packet has the number {number}.");
            if (report[5] != 0x01 || report[6] != 0x00 || report[7] != 0x01 || report[8] != 0x00)
                ProtocolErrors.Add("The first packet does not announce one JPEG for the display.");

            _target = ((report[9] << 8) | report[10], (report[11] << 8) | report[12],
                (report[13] << 8) | report[14], (report[15] << 8) | report[16]);
            _jpeg = new byte[(report[17] << 16) | (report[18] << 8) | report[19]];
            _jpegFilled = 0;
            _nextPacket = 1;
            offset = MxKeypadProtocol.ImageFirstHeaderLength;
        }
        else
        {
            offset = MxKeypadProtocol.ImageNextHeaderLength;
        }

        if (_jpeg == null)
        {
            ProtocolErrors.Add("A later packet came without a first one.");
            return;
        }

        if (number != _nextPacket)
            ProtocolErrors.Add($"Packet {number} came where {_nextPacket} was due.");
        _nextPacket = number + 1;

        int length = Math.Min(report.Length - offset, _jpeg.Length - _jpegFilled);
        report.AsSpan(offset, length).CopyTo(_jpeg.AsSpan(_jpegFilled));
        _jpegFilled += length;

        if (last != (_jpegFilled == _jpeg.Length))
            ProtocolErrors.Add($"Packet {number} is marked last={last} with {_jpegFilled} of {_jpeg.Length} bytes.");

        byte status = MxKeypadProtocol.ImageStatusOk;
        byte pictures = 0;
        if (last)
        {
            long now = Environment.TickCount64;
            bool tooFast = MinImageIntervalMs > 0 && now - _lastImageTicks < MinImageIntervalMs;
            bool busy = tooFast || _target.Width > MaxWidthAccepted;
            if (!busy && BusyAnswers > 0)
            {
                BusyAnswers--;
                busy = true;
            }

            bool shown = !busy && (!NeedsKeepAliveToShow || _displayActive);
            Images.Add(new FakeImage(_target.X, _target.Y, _target.Width, _target.Height, _jpeg, number, shown));
            if (busy)
            {
                BusyAnswered++;
                status = MxKeypadProtocol.ImageStatusBusy;
            }
            else
            {
                _lastImageTicks = now;
                pictures = 1;
                if (shown)
                    Show();
            }

            _jpeg = null;
        }

        if (!SilentImages)
        {
            Answer(MxKeypadProtocol.EventReportId, 0xff, MxKeypadProtocol.DisplayIndex,
                MxKeypadProtocol.ImageFunctionByte, (byte)(0xc0 | number), status, pictures);
        }
    }

    private void Show()
    {
        using SKBitmap image = SKBitmap.Decode(_jpeg);
        if (image == null)
        {
            ProtocolErrors.Add("The image data is not a JPEG.");
            return;
        }

        if (image.Width != _target.Width || image.Height != _target.Height)
            ProtocolErrors.Add($"A {image.Width}x{image.Height} JPEG was announced as {_target.Width}x{_target.Height}.");

        using SKImage picture = SKImage.FromBitmap(image);
        using SKCanvas canvas = new(Screen);
        canvas.DrawImage(picture, _target.X, _target.Y, SKSamplingOptions.Default);
    }

    private void Answer(byte reportId, params byte[] rest)
    {
        int length = reportId == MxKeypadProtocol.EventReportId
            ? MxKeypadProtocol.EventReportLength
            : MxKeypadProtocol.HidppReportLength;
        byte[] report = new byte[length];
        report[0] = reportId;
        rest.CopyTo(report, 1);
        _inbox.Add(report);
    }
}
