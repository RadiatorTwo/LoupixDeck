namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>
/// Wire format of the Logitech MX Creative Keypad (USB 046d:c354): builds the reports that go to
/// the keypad and reads the ones that come back. Nothing here does any I/O.
///
/// No keypad was available while this was written; every byte below comes from other people's
/// drivers and notes. It has since run on a keypad under Windows: keys, brightness, hot-plug
/// and video. What a working keypad never sends, such as its error answers, is still NOT
/// VERIFIED ON HARDWARE. The sources:
/// <list type="bullet">
/// <item>node-logitech-mx-creative-console by Julian Waller (MIT),
/// https://github.com/Julusian/node-logitech-mx-creative-console - the request layout, the image
/// packets and the key reports are ported from its hidpp.ts, imageWriter.ts and
/// mx-creative-keypad.ts. Copyright (c) 2024 Julian Waller.</item>
/// <item>keydeck by Martijn van Onzenoort (MIT), https://github.com/martijnvanonz/keydeck - the
/// keep-alive, the display state event, the 24-bit image length and the limit of 15 packets.
/// Copyright (c) 2026 Martijn van Onzenoort.</item>
/// <item>mx-keypad by Morten Høgh and OpenLogi by AprilNEA - protocol facts only (how a control
/// is handed back, recorded reports).</item>
/// </list>
///
/// Offsets count from the report id, which is byte 0. Multi-byte values are big endian.
/// </summary>
public static class MxKeypadProtocol
{
    public const int VendorId = 0x046d;
    public const int ProductId = 0xc354;

    /// <summary>HID++ requests, their answers and the side button events.</summary>
    public const byte HidppReportId = 0x11;
    public const int HidppReportLength = 20;

    /// <summary>The LCD key events and the answers to image packets. Only ever read.</summary>
    public const byte EventReportId = 0x13;
    public const int EventReportLength = 32;

    /// <summary>Image data. Only ever written, and always padded to the full length with zeros.</summary>
    public const byte ImageReportId = 0x14;
    public const int ImageReportLength = 4095;

    /// <summary>A HID++ short report. Never sent from here, but accepted when it arrives.</summary>
    public const byte ShortReportId = 0x10;

    /// <summary>Addresses the device itself rather than one paired to a receiver.</summary>
    public const byte DeviceIndex = 0xff;

    /// <summary>
    /// Tags every request and comes back in its answer; events carry 0. The value is the one the
    /// main reference uses (Julusian hidpp.ts). keydeck notes that Logitech's own software was
    /// seen with 0x0a, 0x0b and 0x0f, so running both at once may mix up answers.
    /// </summary>
    public const byte SoftwareId = 0x0b;

    /// <summary>Takes the place of the feature index in an error answer.</summary>
    public const byte ErrorFeatureIndex = 0xff;

    public const ushort RootFeature = 0x0000;
    public const ushort KeepAliveFeature = 0x0008;
    public const ushort KeysFeature = 0x1b04;
    public const ushort BrightnessFeature = 0x8040;

    /// <summary>
    /// The indices the references found, used when the lookup at start does not answer. They
    /// are a property of the firmware and could differ on another version.
    /// </summary>
    public const byte KnownKeepAliveIndex = 4;
    public const byte KnownKeysIndex = 11;
    public const byte KnownBrightnessIndex = 15;

    /// <summary>
    /// The display (feature 0x19a1). It is not in the feature list a 0x11 lookup reads: keydeck
    /// describes a second list that is asked with 0x13 messages and holds only this entry, while
    /// OpenLogi treats the byte as a fixed channel. Either way the byte on the wire is 0x02.
    /// </summary>
    public const byte DisplayIndex = 0x02;

    public const ushort LeftSideButton = 0x01a1;
    public const ushort RightSideButton = 0x01a2;

    public const byte ImageStatusOk = 0x00;

    /// <summary>The screen had no room for the image. It is lost and has to be sent again.</summary>
    public const byte ImageStatusBusy = 0xfb;

    /// <summary>Display state after a keep-alive took effect (keydeck).</summary>
    public const byte DisplayStateActive = 0xa0;

    public const int MinKeepAliveMs = 500;
    public const int MaxKeepAliveMs = 10000;

    public const int Columns = 3;
    public const int Rows = 3;
    public const int KeyCount = Columns * Rows;
    public const int PanelSize = 480;
    public const int KeySize = 118;
    public const int KeyPitch = 158;
    public const int FirstKeyX = 23;
    public const int FirstKeyY = 6;

    public const int ImageFirstHeaderLength = 20;
    public const int ImageNextHeaderLength = 5;
    public const int ImageFirstPayload = ImageReportLength - ImageFirstHeaderLength;
    public const int ImageNextPayload = ImageReportLength - ImageNextHeaderLength;

    /// <summary>
    /// The packet number shares its byte with three flags and keydeck reads only four bits of it
    /// back, so an image is kept to 15 packets. Julusian allows 65535 bytes (17 packets).
    /// </summary>
    public const int MaxImagePackets = 15;
    public const int MaxImageBytes = ImageFirstPayload + ((MaxImagePackets - 1) * ImageNextPayload);

    private const int FunctionLookup = 0;
    private const int FunctionKeepAlive = 1;
    private const int FunctionSetBrightness = 2;
    private const int FunctionSetImage = 2;
    private const int FunctionSetReporting = 3;
    private const int FunctionDisplayState = 1;

    private const byte ReportingDivert = 0x03;

    /// <summary>
    /// Gives a control back to the firmware. mx-keypad uses 0x02 and calls the 0x01 of an
    /// OpenLogi probe wrong; the two MIT references never hand a control back at all.
    /// </summary>
    private const byte ReportingRelease = 0x02;

    /// <summary>The fourth byte of every image packet and of its answer.</summary>
    public const byte ImageFunctionByte = (FunctionSetImage << 4) | SoftwareId;

    /// <summary>Left column first, top row first; slot 0 is the top left key.</summary>
    public static (int X, int Y) KeyOrigin(int slot)
    {
        if (slot < 0 || slot >= KeyCount)
            throw new ArgumentOutOfRangeException(nameof(slot));

        return (FirstKeyX + ((slot % Columns) * KeyPitch), FirstKeyY + ((slot / Columns) * KeyPitch));
    }

    /// <summary>A request of report id, device, feature index, function and software id, parameters.</summary>
    public static byte[] BuildRequest(byte featureIndex, int function, ReadOnlySpan<byte> parameters)
    {
        if (function < 0 || function > 0x0f)
            throw new ArgumentOutOfRangeException(nameof(function));
        if (parameters.Length > HidppReportLength - 4)
            throw new ArgumentException("Too many parameters for one report.", nameof(parameters));

        byte[] report = new byte[HidppReportLength];
        report[0] = HidppReportId;
        report[1] = DeviceIndex;
        report[2] = featureIndex;
        report[3] = (byte)((function << 4) | SoftwareId);
        parameters.CopyTo(report.AsSpan(4));
        return report;
    }

    /// <summary>Asks the root feature where a feature lives. The answer's first parameter is the
    /// index, and 0 means the keypad does not have it.</summary>
    public static byte[] BuildFeatureLookup(ushort featureId) =>
        BuildRequest(0, FunctionLookup, [(byte)(featureId >> 8), (byte)featureId]);

    /// <summary>
    /// Sets whether a side button is reported to us (<paramref name="divert"/>) or handled by the
    /// firmware again. Until diverted, the side buttons send nothing at all.
    /// </summary>
    public static byte[] BuildSetReporting(byte keysIndex, ushort controlId, bool divert) =>
        BuildRequest(keysIndex, FunctionSetReporting,
            [(byte)(controlId >> 8), (byte)controlId, divert ? ReportingDivert : ReportingRelease]);

    /// <summary>
    /// Sets the backlight in percent. The value is held to 1..100: the references warn that 0
    /// resets the keypad (Julusian properties/default.ts; nobody reports having tried it).
    /// </summary>
    public static byte[] BuildSetBrightness(byte brightnessIndex, int percent) =>
        BuildRequest(brightnessIndex, FunctionSetBrightness, [0x00, (byte)Math.Clamp(percent, 1, 100)]);

    /// <summary>Tells the keypad that its host is still there for the next
    /// <paramref name="milliseconds"/> (keydeck; 500 to 10000).</summary>
    public static byte[] BuildKeepAlive(byte keepAliveIndex, int milliseconds)
    {
        int value = Math.Clamp(milliseconds, MinKeepAliveMs, MaxKeepAliveMs);
        return BuildRequest(keepAliveIndex, FunctionKeepAlive, [(byte)(value >> 8), (byte)value]);
    }

    /// <summary>
    /// The byte that numbers an image packet: 0x20, the number counted from 1, 0x80 on the first
    /// packet and 0x40 on the last.
    /// </summary>
    public static byte ImagePartByte(int number, bool first, bool last)
    {
        if (number < 1 || number > MaxImagePackets)
            throw new ArgumentOutOfRangeException(nameof(number));

        return (byte)(0x20 | number | (first ? 0x80 : 0) | (last ? 0x40 : 0));
    }

    /// <summary>
    /// Splits one JPEG into the reports that draw it with its top left corner at
    /// <paramref name="x"/>/<paramref name="y"/> of the panel. The keypad places the image as it
    /// is and does not scale it.
    /// </summary>
    public static byte[][] BuildImagePackets(int x, int y, int width, int height, ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.IsEmpty)
            throw new ArgumentException("The image is empty.", nameof(jpeg));
        if (jpeg.Length > MaxImageBytes)
            throw new ArgumentException(
                $"An image of {jpeg.Length} bytes does not fit in {MaxImagePackets} packets ({MaxImageBytes} bytes).",
                nameof(jpeg));
        if (x < 0 || y < 0 || width <= 0 || height <= 0 || x + width > PanelSize || y + height > PanelSize)
            throw new ArgumentException($"{width}x{height} at {x}/{y} is not inside the panel.");

        int count = jpeg.Length <= ImageFirstPayload
            ? 1
            : 1 + ((jpeg.Length - ImageFirstPayload + ImageNextPayload - 1) / ImageNextPayload);
        byte[][] packets = new byte[count][];

        byte[] first = NewImagePacket(1, count);
        first[5] = 0x01; // the display
        first[6] = 0x00; // show at once
        first[7] = 0x01; // one picture
        first[8] = 0x00; // JPEG
        WriteUInt16(first, 9, x);
        WriteUInt16(first, 11, y);
        WriteUInt16(first, 13, width);
        WriteUInt16(first, 15, height);
        first[17] = (byte)(jpeg.Length >> 16);
        first[18] = (byte)(jpeg.Length >> 8);
        first[19] = (byte)jpeg.Length;

        int taken = Math.Min(jpeg.Length, ImageFirstPayload);
        jpeg[..taken].CopyTo(first.AsSpan(ImageFirstHeaderLength));
        packets[0] = first;

        for (int i = 1; i < count; i++)
        {
            byte[] next = NewImagePacket(i + 1, count);
            int length = Math.Min(jpeg.Length - taken, ImageNextPayload);
            jpeg.Slice(taken, length).CopyTo(next.AsSpan(ImageNextHeaderLength));
            taken += length;
            packets[i] = next;
        }

        return packets;
    }

    /// <summary>
    /// Reads one report from the keypad. Anything too short, addressed elsewhere or not known
    /// comes back as <see cref="MxKeypadMessage.Unknown"/>; this never throws.
    /// </summary>
    /// <param name="report">The whole report, starting with its id.</param>
    /// <param name="keysIndex">Where the keys feature (0x1b04) lives on this keypad.</param>
    public static MxKeypadMessage Parse(ReadOnlySpan<byte> report, byte keysIndex = KnownKeysIndex)
    {
        if (report.Length < 4 || report[1] != DeviceIndex)
            return MxKeypadMessage.Unknown.Instance;
        if (report[0] is not (HidppReportId or EventReportId or ShortReportId))
            return MxKeypadMessage.Unknown.Instance;

        byte feature = report[2];
        int function = report[3] >> 4;
        int software = report[3] & 0x0f;

        if (feature == ErrorFeatureIndex)
        {
            // Report id, device, 0xff, then the feature index and function of the failed request.
            if (report.Length < 6 || (report[4] & 0x0f) != SoftwareId)
                return MxKeypadMessage.Unknown.Instance;

            return new MxKeypadMessage.HidppError(report[3], (byte)(report[4] >> 4), report[5]);
        }

        if (software == SoftwareId)
        {
            if (feature == DisplayIndex && function == FunctionSetImage && report.Length >= 7)
                return new MxKeypadMessage.ImageAck(report[4] & 0x0f, report[5], report[6]);

            return new MxKeypadMessage.HidppReply(feature, (byte)function, report[4..].ToArray());
        }

        // Events carry no software id; anything else is an answer to another program's request.
        if (software != 0)
            return MxKeypadMessage.Unknown.Instance;

        if (report[0] == EventReportId && feature == DisplayIndex)
        {
            if (function == 0 && report.Length >= 7 && report[5] == 0x01)
                return new MxKeypadMessage.LcdKeys(ReadLcdKeys(report[6..]));
            if (function == FunctionDisplayState && report.Length >= 6)
                return new MxKeypadMessage.DisplayState(report[5]);
        }
        else if (report[0] == HidppReportId && feature == keysIndex && function == 0)
        {
            return new MxKeypadMessage.SideButtons(ReadSideButtons(report[4..]));
        }

        return MxKeypadMessage.Unknown.Instance;
    }

    private static byte[] NewImagePacket(int number, int count)
    {
        byte[] packet = new byte[ImageReportLength];
        packet[0] = ImageReportId;
        packet[1] = DeviceIndex;
        packet[2] = DisplayIndex;
        packet[3] = ImageFunctionByte;
        packet[4] = ImagePartByte(number, number == 1, number == count);
        return packet;
    }

    private static void WriteUInt16(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value >> 8);
        target[offset + 1] = (byte)value;
    }

    /// <summary>The ids of the held LCD keys, 1 to 9 in reading order, ended by a zero.</summary>
    private static int[] ReadLcdKeys(ReadOnlySpan<byte> ids)
    {
        List<int> held = [];
        foreach (byte id in ids)
        {
            if (id == 0)
                break;
            if (id <= KeyCount && !held.Contains(id))
                held.Add(id);
        }

        return [.. held];
    }

    /// <summary>The control ids of the held side buttons, two bytes each, ended by a zero.</summary>
    private static int[] ReadSideButtons(ReadOnlySpan<byte> ids)
    {
        List<int> held = [];
        for (int i = 0; i + 1 < ids.Length; i += 2)
        {
            int id = (ids[i] << 8) | ids[i + 1];
            if (id == 0)
                break;
            if ((id is LeftSideButton or RightSideButton) && !held.Contains(id))
                held.Add(id);
        }

        return [.. held];
    }
}
