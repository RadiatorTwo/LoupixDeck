using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// Wire format between LoupixDeck and a remote deck. The specification is <c>docs/protocol.md</c> in
/// the LoupixPad repository; names and values here follow it.
/// </summary>
public static class RemoteDeckProtocol
{
    public const int Major = 1;
    public const int Minor = 4;
    public const int DefaultPort = 47815;
    public const string Path = "/deck";

    /// <summary>Largest message a client may send.</summary>
    public const int MaxClientMessageBytes = 16 * 1024;

    /// <summary>The client draws wallpaper, keys and screensaver as separate layers.</summary>
    public const string LayersCapability = "layers";

    private const byte ImageKind = 1;
    private const byte WallpaperKind = 2;
    private const byte FrameKind = 3;

    public static readonly ProtocolVersion Version = new(Major, Minor);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.Strict
    };

    /// <summary>Parses a control message. False when it is no JSON object with a string <c>type</c> or
    /// a known field has the wrong type; unknown types and fields are accepted.</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8, out RemoteDeckMessage message)
    {
        try
        {
            message = JsonSerializer.Deserialize<RemoteDeckMessage>(utf8, Options);
            return !string.IsNullOrEmpty(message?.Type);
        }
        catch (JsonException)
        {
            message = null;
            return false;
        }
    }

    public static byte[] Write(RemoteDeckMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, Options);

    /// <summary>The binary message that makes an image known to the client.</summary>
    public static byte[] WriteImage(ulong id, ReadOnlySpan<byte> webp)
    {
        byte[] message = new byte[1 + sizeof(ulong) + webp.Length];
        message[0] = ImageKind;
        BinaryPrimitives.WriteUInt64BigEndian(message.AsSpan(1), id);
        webp.CopyTo(message.AsSpan(1 + sizeof(ulong)));
        return message;
    }

    /// <summary>The binary message with a piece of a wallpaper.</summary>
    /// <param name="id">The id the wallpaper was announced with.</param>
    /// <param name="webp">The whole file.</param>
    /// <param name="offset">Where the piece starts in it.</param>
    /// <param name="length">The size of the piece.</param>
    public static byte[] WriteWallpaper(ulong id, ReadOnlySpan<byte> webp, int offset, int length)
    {
        const int header = 1 + sizeof(ulong) + (2 * sizeof(uint));
        byte[] message = new byte[header + length];
        message[0] = WallpaperKind;
        BinaryPrimitives.WriteUInt64BigEndian(message.AsSpan(1), id);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(9), (uint)webp.Length);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(13), (uint)offset);
        webp.Slice(offset, length).CopyTo(message.AsSpan(header));
        return message;
    }

    /// <summary>The binary message with a frame of moving content.</summary>
    public static byte[] WriteFrame(FrameLayer layer, long number, ReadOnlySpan<byte> webp)
    {
        const int header = 2 + sizeof(long);
        byte[] message = new byte[header + webp.Length];
        message[0] = FrameKind;
        message[1] = (byte)layer;
        BinaryPrimitives.WriteInt64BigEndian(message.AsSpan(2), number);
        webp.CopyTo(message.AsSpan(header));
        return message;
    }

    /// <summary>A frame layer as control messages write it.</summary>
    public static string LayerName(FrameLayer layer) => layer == FrameLayer.Cover ? "cover" : "background";

    /// <summary>An image id as control messages write it.</summary>
    public static string ImageId(ulong id) => id.ToString("x16");
}

public static class RemoteDeckMessageTypes
{
    public const string Pair = "pair";
    public const string Hello = "hello";
    public const string Welcome = "welcome";
    public const string Rejected = "rejected";
    public const string Ping = "ping";
    public const string Pong = "pong";
    public const string Layout = "layout";
    public const string Keys = "keys";
    public const string Forget = "forget";
    public const string Shown = "shown";
    public const string Key = "key";
    public const string Brightness = "brightness";
    public const string Vibrate = "vibrate";
    public const string Dials = "dials";
    public const string Dial = "dial";
    public const string Screen = "screen";
    public const string Wallpaper = "wallpaper";
    public const string Need = "need";
    public const string Frame = "frame";
    public const string Clear = "clear";
    public const string Wake = "wake";
    public const string Pages = "pages";
    public const string Page = "page";
}

/// <summary>Where a client with layers shows moving content.</summary>
public enum FrameLayer : byte
{
    /// <summary>Behind the keys, over the wallpaper.</summary>
    Background = 0,

    /// <summary>Over everything.</summary>
    Cover = 1
}

public static class RejectReasons
{
    public const string ProtocolVersion = "protocol-version";
    public const string CodeInvalid = "code-invalid";
    public const string TokenInvalid = "token-invalid";
    public const string RateLimited = "rate-limited";
    public const string BadMessage = "bad-message";
    public const string Removed = "removed";
    public const string Replaced = "replaced";
    public const string Internal = "internal";
}

public sealed record ProtocolVersion(int Major, int Minor);

public sealed record ClientInfo(string Name, string Kind, string Version);

public sealed record HostInfo(string Id, string Name, string Version);

public sealed record DeviceCredentials(string Id, string Token);

/// <summary>The image a key shows.</summary>
public sealed record KeyImageRef(int Index, string Image);

/// <summary>A part of a vibration. A strength of 0 is a pause, 1 is the strongest.</summary>
public sealed record VibrationStep(int Ms, double Strength);

/// <summary>What a dial shows. Without a value from 0 to 1 it has no scale, without a text no caption.</summary>
public sealed record DialValue(int Index, string Label, double? Value, string Text);

/// <summary>Every control message; the fields a type does not use are null and not written.</summary>
public sealed record RemoteDeckMessage
{
    public string Type { get; init; }
    public ProtocolVersion Protocol { get; init; }
    public IReadOnlyList<string> Capabilities { get; init; }
    public string Code { get; init; }
    public string Id { get; init; }
    public string Token { get; init; }
    public ClientInfo Client { get; init; }
    public HostInfo Host { get; init; }
    public DeviceCredentials Device { get; init; }
    public string Reason { get; init; }
    public long? N { get; init; }
    public int? ImageCache { get; init; }
    public int? Columns { get; init; }
    public int? Rows { get; init; }
    public int? Dials { get; init; }
    public int? KeySize { get; init; }
    public IReadOnlyList<KeyImageRef> Keys { get; init; }
    public IReadOnlyList<string> Images { get; init; }
    public int? Index { get; init; }
    public bool? Down { get; init; }
    public double? Level { get; init; }
    public IReadOnlyList<VibrationStep> Steps { get; init; }
    public IReadOnlyList<DialValue> Values { get; init; }
    public int? Turn { get; init; }
    public int? Slide { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string Portrait { get; init; }
    public string Landscape { get; init; }
    public string Layer { get; init; }
    public int? Count { get; init; }
    public int? Current { get; init; }
}
