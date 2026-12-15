using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>The addresses other devices in the network can reach this computer at.</summary>
public static class LanAddresses
{
    public static IReadOnlyList<string> Get()
    {
        List<(IPAddress Address, bool HasGateway)> found = [];
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up)
                continue;

            try
            {
                IPInterfaceProperties properties = adapter.GetIPProperties();
                bool hasGateway = properties.GatewayAddresses.Any(static g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                found.AddRange(properties.UnicastAddresses.Select(a => (a.Address, hasGateway)));
            }
            catch (NetworkInformationException)
            {
                // The adapter disappeared while it was read.
            }
        }

        return Order(found);
    }

    /// <summary>IPv4 only. Adapters with a gateway come first: virtual adapters of VPNs and virtual
    /// machines usually have none, and a client tries the addresses in this order.</summary>
    public static IReadOnlyList<string> Order(IEnumerable<(IPAddress Address, bool HasGateway)> addresses) =>
    [
        .. addresses
            .Where(static a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address) &&
                               !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
            .OrderByDescending(static a => a.HasGateway)
            .Select(static a => a.Address.ToString())
            .Distinct()
    ];
}
