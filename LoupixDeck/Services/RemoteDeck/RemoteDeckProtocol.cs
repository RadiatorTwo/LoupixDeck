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
    public const int Minor = 0;
    public const int DefaultPort = 47815;
    public const string Path = "/deck";

    /// <summary>Largest message a client may send.</summary>
    public const int MaxClientMessageBytes = 16 * 1024;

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
}

public static class RemoteDeckMessageTypes
{
    public const string Pair = "pair";
    public const string Hello = "hello";
    public const string Welcome = "welcome";
    public const string Rejected = "rejected";
    public const string Ping = "ping";
    public const string Pong = "pong";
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
}
