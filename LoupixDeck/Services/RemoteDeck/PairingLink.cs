namespace LoupixDeck.Services.RemoteDeck;

/// <param name="Addresses">LAN addresses, the most likely one first; at least one.</param>
public sealed record PairingLinkData(string HostId, string HostName, IReadOnlyList<string> Addresses, int Port,
    string Fingerprint, string Code);

/// <summary>The URL in the pairing QR code. Everything after <c>#</c> stays on the device that opens it.</summary>
public static class PairingLink
{
    public static string Build(PairingLinkData data) =>
        $"https://{data.Addresses[0]}:{data.Port}/pair" +
        $"#v={RemoteDeckProtocol.Major}" +
        $"&h={Uri.EscapeDataString(data.HostId)}" +
        $"&n={Uri.EscapeDataString(data.HostName)}" +
        $"&a={string.Join(',', data.Addresses.Select(Uri.EscapeDataString))}" +
        $"&f={data.Fingerprint}" +
        $"&c={data.Code}";
}
