using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using Makaretu.Dns;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// Announces the server in the local network by mDNS, so that paired clients find it after its address
/// or port changed. Without it they still have the addresses they know, so no error gets out of here.
/// </summary>
public sealed class HostAnnouncement : IDisposable
{
    private const string ServiceName = "_loupixdeck._tcp";
    private const int MaxLabelBytes = 63;
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(2);

    private readonly Lock _gate = new();
    private readonly Timer _addressesChanged;
    private (string HostId, string HostName, int Port)? _host;
    private IReadOnlyList<string> _addresses = [];
    private MulticastService _multicast;
    private ServiceDiscovery _discovery;

    public HostAnnouncement()
    {
        _addressesChanged = new Timer(_ => Renew());
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
    }

    public static ServiceProfile CreateProfile(string hostId, string hostName, int port, IReadOnlyList<string> addresses)
    {
        // As an array, because a single string would be split at its dots.
        DomainName instance = new(new[] { ToLabel(hostName) });
        ServiceProfile profile = new(instance, ServiceName, (ushort)port, addresses.Select(IPAddress.Parse));
        profile.AddProperty("v", RemoteDeckProtocol.Major.ToString());
        profile.AddProperty("h", hostId);
        return profile;
    }

    public void Start(string hostId, string hostName, int port)
    {
        lock (_gate)
        {
            Close();
            _host = (hostId, hostName, port);
            Open();
        }
    }

    /// <summary>Tells the network that the host is gone.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _host = null;
            Close();
        }
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _addressesChanged.Dispose();
        Stop();
    }

    private static string ToLabel(string name)
    {
        int length = name.Length;
        while (Encoding.UTF8.GetByteCount(name.AsSpan(0, length)) > MaxLabelBytes)
            length--;
        return name[..length];
    }

    /// <summary>Waits until the addresses settle; they change several times when a network comes up.</summary>
    private void OnNetworkAddressChanged(object sender, EventArgs e)
    {
        try { _addressesChanged.Change(SettleTime, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private void Renew()
    {
        lock (_gate)
        {
            if (_host == null || LanAddresses.Get().SequenceEqual(_addresses))
                return;

            Close();
            Open();
        }
    }

    private void Open()
    {
        if (_host is not { } host)
            return;

        _addresses = LanAddresses.Get();
        if (_addresses.Count == 0)
            return;

        try
        {
            ServiceProfile profile = CreateProfile(host.HostId, host.HostName, host.Port, _addresses);
            _multicast = new MulticastService { UseIpv6 = false };
            _discovery = new ServiceDiscovery(_multicast);
            _discovery.Advertise(profile);
            _multicast.Start();
            _discovery.Announce(profile);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RemoteDeck] Announcing the host failed: {ex.Message}");
            Close();
        }
    }

    private void Close()
    {
        try
        {
            // Without a running service there is nobody to say goodbye to.
            _discovery?.Unadvertise();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RemoteDeck] Withdrawing the announcement failed: {ex.Message}");
        }

        try
        {
            _discovery?.Dispose();
            _multicast?.Dispose();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RemoteDeck] Closing the announcement failed: {ex.Message}");
        }

        _discovery = null;
        _multicast = null;
    }
}
