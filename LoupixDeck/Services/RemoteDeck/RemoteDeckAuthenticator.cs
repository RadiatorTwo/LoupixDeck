using System.Net;

namespace LoupixDeck.Services.RemoteDeck;

/// <param name="Reason">Why the client was refused, one of <see cref="RejectReasons"/>; null on success.</param>
/// <param name="Token">The new token after pairing, otherwise null.</param>
public sealed record AuthResult(RemoteDevice Device, string Token, string Reason)
{
    public static AuthResult Refused(string reason) => new(null, null, reason);
}

/// <summary>Decides on the first message of a connection.</summary>
public sealed class RemoteDeckAuthenticator(RemoteDeviceStore store, PairingCodes codes, AttemptLimiter limiter)
{
    private const int MaxNameLength = 64;

    /// <param name="first">The message, or null when the client sent something else.</param>
    public AuthResult Authenticate(RemoteDeckMessage first, IPAddress remote)
    {
        if (limiter.IsBlocked(remote))
            return AuthResult.Refused(RejectReasons.RateLimited);

        if (first is not { Type: RemoteDeckMessageTypes.Pair or RemoteDeckMessageTypes.Hello, Protocol: not null })
            return Fail(remote, RejectReasons.BadMessage);

        if (first.Protocol.Major != RemoteDeckProtocol.Major)
            return AuthResult.Refused(RejectReasons.ProtocolVersion);

        string name = CleanName(first.Client?.Name);
        if (first.Type == RemoteDeckMessageTypes.Pair)
        {
            if (!codes.TryRedeem(first.Code, out string takeOverId))
                return Fail(remote, RejectReasons.CodeInvalid);

            RemoteDevice paired = store.Pair(name, first.Client?.Kind, takeOverId, out string token);
            return new AuthResult(paired, token, null);
        }

        if (store.Authenticate(first.Id, first.Token) is not { } known)
            return Fail(remote, RejectReasons.TokenInvalid);

        store.Seen(known.Id, name);
        return new AuthResult(known with { Name = name }, null, null);
    }

    private AuthResult Fail(IPAddress remote, string reason)
    {
        limiter.Fail(remote);
        return AuthResult.Refused(reason);
    }

    private static string CleanName(string name)
    {
        string clean = new([.. (name ?? string.Empty).Where(static c => !char.IsControl(c))]);
        clean = clean.Trim();
        if (clean.Length > MaxNameLength)
            clean = clean[..MaxNameLength];
        return clean.Length == 0 ? "Remote deck" : clean;
    }
}
