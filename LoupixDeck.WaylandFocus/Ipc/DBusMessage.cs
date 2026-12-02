using System.Buffers.Binary;
using System.Text;

namespace LoupixDeck.WaylandFocus.Ipc;

/// <summary>
/// One D-Bus message, little-endian, which is what the session bus speaks.
/// Only the header fields and body shapes this library sends and receives are implemented:
/// method calls, method returns, errors, and the string / uint32 / int32 values those carry.
/// </summary>
internal sealed class DBusMessage
{
    public const byte MethodCall = 1;
    public const byte MethodReturn = 2;
    public const byte Error = 3;
    public const byte Signal = 4;

    public const byte FieldPath = 1;
    public const byte FieldInterface = 2;
    public const byte FieldMember = 3;
    public const byte FieldErrorName = 4;
    public const byte FieldReplySerial = 5;
    public const byte FieldDestination = 6;
    public const byte FieldSender = 7;
    public const byte FieldSignature = 8;

    public byte Type { get; init; }
    public byte Flags { get; init; }
    public uint Serial { get; init; }
    public string? Path { get; init; }
    public string? Interface { get; init; }
    public string? Member { get; init; }
    public string? ErrorName { get; init; }
    public string? Destination { get; init; }
    public string? Sender { get; init; }
    public string? Signature { get; init; }
    public uint? ReplySerial { get; init; }
    public byte[] Body { get; init; } = [];

    public static byte[] EncodeCall(uint serial, string destination, string path, string iface,
        string member, string signature, ReadOnlySpan<byte> body)
    {
        DBusWriter header = new(0);
        header.Field(FieldPath, "o", path);
        header.Field(FieldInterface, "s", iface);
        header.Field(FieldMember, "s", member);
        header.Field(FieldDestination, "s", destination);
        if (signature.Length > 0)
            header.Field(FieldSignature, "g", signature);

        return Frame(MethodCall, 0, serial, header.ToArray(), body);
    }

    public static byte[] EncodeReturn(uint serial, string destination, uint replySerial)
    {
        DBusWriter header = new(0);
        header.Field(FieldDestination, "s", destination);
        header.Field(FieldReplySerial, "u", replySerial);
        return Frame(MethodReturn, 0, serial, header.ToArray(), ReadOnlySpan<byte>.Empty);
    }

    /// <summary>Parses one message. The buffer starts at a message boundary.</summary>
    public static DBusMessage Decode(ReadOnlySpan<byte> message)
    {
        if (message.Length < 16 || message[0] != (byte)'l' || message[3] != 1)
            throw new FormatException("not a little-endian D-Bus message");

        uint bodyLength = BinaryPrimitives.ReadUInt32LittleEndian(message[4..]);
        uint serial = BinaryPrimitives.ReadUInt32LittleEndian(message[8..]);
        uint headerArrayLength = BinaryPrimitives.ReadUInt32LittleEndian(message[12..]);

        // The array length sits at offset 12 and its data is aligned to 8, so the data
        // starts at 16. (Offset 12 is itself 4-aligned; the 8-alignment adds no padding there
        // because 16 is the next 8-boundary and the length word ends at 16.)
        int headerData = 16;
        if (message.Length < headerData + headerArrayLength)
            throw new FormatException("truncated D-Bus header");

        int bodyStart = Align(headerData + (int)headerArrayLength, 8);
        if (message.Length < bodyStart + bodyLength)
            throw new FormatException("truncated D-Bus body");

        string? path = null, iface = null, member = null, error = null, destination = null, sender = null, signature = null;
        uint? replySerial = null;

        int cursor = headerData;
        int headerEnd = headerData + (int)headerArrayLength;
        while (cursor < headerEnd)
        {
            cursor = Align(cursor, 8);
            if (cursor >= headerEnd)
                break;

            byte code = message[cursor++];
            (string sig, int next) = ReadSignature(message, cursor);
            cursor = next;
            switch (code)
            {
                case FieldPath:
                    (path, cursor) = ReadString(message, cursor);
                    break;
                case FieldInterface:
                    (iface, cursor) = ReadString(message, cursor);
                    break;
                case FieldMember:
                    (member, cursor) = ReadString(message, cursor);
                    break;
                case FieldErrorName:
                    (error, cursor) = ReadString(message, cursor);
                    break;
                case FieldDestination:
                    (destination, cursor) = ReadString(message, cursor);
                    break;
                case FieldSender:
                    (sender, cursor) = ReadString(message, cursor);
                    break;
                case FieldSignature:
                    (signature, cursor) = ReadSignatureValue(message, cursor);
                    break;
                case FieldReplySerial:
                    cursor = Align(cursor, 4);
                    replySerial = BinaryPrimitives.ReadUInt32LittleEndian(message[cursor..]);
                    cursor += 4;
                    break;
                default:
                    cursor = Skip(message, cursor, sig);
                    break;
            }
        }

        return new DBusMessage
        {
            Type = message[1],
            Flags = message[2],
            Serial = serial,
            Path = path,
            Interface = iface,
            Member = member,
            ErrorName = error,
            Destination = destination,
            Sender = sender,
            Signature = signature,
            ReplySerial = replySerial,
            Body = message.Slice(bodyStart, (int)bodyLength).ToArray(),
        };
    }

    /// <summary>How many bytes one message occupies, so a stream can be split.</summary>
    public static int FrameLength(ReadOnlySpan<byte> message)
    {
        uint bodyLength = BinaryPrimitives.ReadUInt32LittleEndian(message[4..]);
        uint headerArrayLength = BinaryPrimitives.ReadUInt32LittleEndian(message[12..]);
        return Align(16 + (int)headerArrayLength, 8) + (int)bodyLength;
    }

    public string ReadStringBody()
    {
        (string value, _) = ReadString(Body, 0);
        return value;
    }

    public uint ReadUInt32Body()
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(Body);
    }

    public int ReadInt32Body()
    {
        return BinaryPrimitives.ReadInt32LittleEndian(Body);
    }

    /// <summary>Three strings, the shape the KWin script uses for class, title and pid.</summary>
    public (string, string, string) ReadThreeStrings()
    {
        (string first, int at) = ReadString(Body, 0);
        (string second, at) = ReadString(Body, at);
        (string third, _) = ReadString(Body, at);
        return (first, second, third);
    }

    private static byte[] Frame(byte type, byte flags, uint serial, byte[] headerFields, ReadOnlySpan<byte> body)
    {
        // Fixed header is 12 bytes, then the array length at offset 12, and the array data
        // (already built 8-aligned) follows at offset 16.
        int bodyStart = Align(16 + headerFields.Length, 8);
        byte[] message = new byte[bodyStart + body.Length];
        message[0] = (byte)'l';
        message[1] = type;
        message[2] = flags;
        message[3] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4), (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(8), serial);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(12), (uint)headerFields.Length);
        headerFields.CopyTo(message.AsSpan(16));
        body.CopyTo(message.AsSpan(bodyStart));
        return message;
    }

    private static (string Value, int Next) ReadSignature(ReadOnlySpan<byte> data, int offset)
    {
        int length = data[offset];
        string value = Encoding.ASCII.GetString(data.Slice(offset + 1, length));
        return (value, offset + 1 + length + 1);
    }

    private static (string Value, int Next) ReadSignatureValue(ReadOnlySpan<byte> data, int offset)
        => ReadSignature(data, offset);

    private static (string Value, int Next) ReadString(ReadOnlySpan<byte> data, int offset)
    {
        offset = Align(offset, 4);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        string value = Encoding.UTF8.GetString(data.Slice(offset + 4, (int)length));
        return (value, Align(offset + 4 + (int)length + 1, 4));
    }

    private static int Skip(ReadOnlySpan<byte> data, int offset, string signature)
    {
        // Unknown header variants are not expected from the messages we handle. Skipping a
        // string-typed one keeps a future field from desynchronising the rest of the header.
        if (signature is "s" or "o" or "g")
        {
            (_, offset) = signature == "g" ? ReadSignature(data, offset) : ReadString(data, offset);
            return offset;
        }

        throw new FormatException($"unsupported D-Bus header signature '{signature}'");
    }

    private static int Align(int offset, int boundary)
        => (offset + boundary - 1) & ~(boundary - 1);
}

/// <summary>Builds the header-field array. Offset 0 of this buffer is 8-aligned in the message.</summary>
internal sealed class DBusWriter
{
    private readonly MemoryStream _stream = new();

    public DBusWriter(int start) => _ = start;

    public void Field(byte code, string signature, string value)
    {
        Align(8);
        _stream.WriteByte(code);
        WriteSignature(signature);
        if (signature is "s" or "o")
            WriteString(value);
        else if (signature == "g")
            WriteSignature(value);
        else
            throw new ArgumentException($"not a string signature '{signature}'", nameof(signature));
    }

    public void Field(byte code, string signature, uint value)
    {
        Align(8);
        _stream.WriteByte(code);
        WriteSignature(signature);
        Align(4);
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        _stream.Write(buffer);
    }

    public static byte[] Body(params string[] values)
    {
        DBusWriter writer = new(0);
        foreach (string value in values)
            writer.AppendString(value);
        return writer.ToArray();
    }

    public static byte[] StringAndUInt32(string value, uint number)
    {
        DBusWriter writer = new(0);
        writer.AppendString(value);
        writer.AppendUInt32(number);
        return writer.ToArray();
    }

    public void AppendString(string value) => WriteString(value);

    public void AppendUInt32(uint value)
    {
        Align(4);
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        _stream.Write(buffer);
    }

    public byte[] ToArray() => _stream.ToArray();

    private void WriteSignature(string signature)
    {
        _stream.WriteByte((byte)signature.Length);
        _stream.Write(Encoding.ASCII.GetBytes(signature));
        _stream.WriteByte(0);
    }

    private void WriteString(string value)
    {
        Align(4);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)bytes.Length);
        _stream.Write(length);
        _stream.Write(bytes);
        _stream.WriteByte(0);
    }

    private void Align(int boundary)
    {
        int pad = (boundary - ((int)_stream.Length % boundary)) % boundary;
        for (int i = 0; i < pad; i++)
            _stream.WriteByte(0);
    }
}
