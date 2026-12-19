using System.Security.Cryptography.X509Certificates;
using LoupixDeck.Utils;
using Microsoft.AspNetCore.Connections;

namespace LoupixDeck.Services.RemoteDeck;

public enum RemoteDeckState
{
    Off,
    Starting,
    Running,
    Failed
}

/// <summary>A paired device and whether it is connected right now.</summary>
public sealed record RemoteDeviceInfo(string Id, string Name, bool IsRemoved, bool IsConnected, DateTimeOffset? LastSeen,
    RemoteDeckShape Shape)
{
    /// <summary>A deck in a window on this computer, not a phone.</summary>
    public bool IsDesktop { get; init; }

    /// <summary>The window of a desktop deck stays above other windows.</summary>
    public bool Topmost { get; init; }

    /// <summary>The hotkey that shows and hides a desktop deck; null for none.</summary>
    public string Hotkey { get; init; }
}

/// <summary>What the pairing QR code shows.</summary>
public sealed record PairingOffer(string Link, DateTimeOffset ExpiresAt);

/// <summary>
/// Remote decks: phones and other clients that act as a deck over the local network. Off until the
/// user turns it on; while it is off, no port is open.
/// </summary>
public interface IRemoteDeckService
{
    RemoteDeckState State { get; }

    /// <summary>Why the server could not start, while <see cref="State"/> is <c>Failed</c>.</summary>
    string Error { get; }

    /// <summary>The start failed because another program uses the port.</summary>
    bool PortInUse { get; }

    int Port { get; }

    /// <summary>Every device that was ever paired, removed ones included.</summary>
    IReadOnlyList<RemoteDeviceInfo> Devices { get; }

    /// <summary>The decks, and which of them should be running as a device.</summary>
    RemoteDeckLinks Links { get; }

    /// <summary>State or devices changed. Raised on any thread.</summary>
    event Action Changed;

    /// <summary>A device was paired. Raised on a network thread.</summary>
    event Action<RemoteDevice> Paired;

    /// <summary>Starts the server in the background if the user turned it on. Never throws.</summary>
    void StartIfEnabled();

    Task SetEnabledAsync(bool enabled);

    /// <summary>Stores the port and restarts a running or failed server on it.</summary>
    Task SetPortAsync(int port);

    /// <summary>Creates a pairing code, replacing the previous one. Null when the computer has no
    /// network address.</summary>
    /// <param name="takeOverId">The known device whose place the new phone takes, or null.</param>
    PairingOffer CreateOffer(string takeOverId);

    void CancelOffer();

    /// <summary>Ends the pairing and the connection of a device. Its config is kept.</summary>
    /// <exception cref="IOException">The change could not be stored. The device is disconnected, but it
    /// is paired again after a restart. <see cref="UnauthorizedAccessException"/> means the same.</exception>
    void Remove(string deviceId);

    /// <summary>Gives a device another grid or number of dials. A running deck starts anew with it.</summary>
    /// <exception cref="IOException">The change could not be stored and does not apply.
    /// <see cref="UnauthorizedAccessException"/> means the same.</exception>
    void SetShape(string deviceId, RemoteDeckShape shape);

    /// <summary>The decks in a window on this computer that are open right now.</summary>
    DesktopDecks Desktop { get; }

    /// <summary>Adds a deck in a window on this computer. It is not opened.</summary>
    /// <exception cref="IOException">It could not be stored and was not added.
    /// <see cref="UnauthorizedAccessException"/> means the same.</exception>
    RemoteDevice AddDesktopDeck(string name);

    /// <summary>Stores where the window of a desktop deck is and how it behaves. Never throws.</summary>
    void SetDesktopWindow(string deviceId, DesktopWindowState window);

    /// <summary>Gives a desktop deck the hotkey that shows and hides it; null for none.</summary>
    /// <exception cref="IOException">The change could not be stored and does not apply.
    /// <see cref="UnauthorizedAccessException"/> means the same.</exception>
    void SetDesktopHotkey(string deviceId, string hotkey);
}

public sealed class RemoteDeckService : IRemoteDeckService, IAsyncDisposable
{
    private readonly string _certificatePath;
    private readonly RemoteDeviceStore _store;
    private readonly PairingCodes _codes = new(TimeProvider.System);
    private readonly RemoteDeckServer _server;
    private readonly HostAnnouncement _announcement;
    private readonly SemaphoreSlim _switching = new(1, 1);
    private X509Certificate2 _certificate;

    public RemoteDeckService()
        : this(Path.Combine(FileDialogHelper.GetConfigDir(), "remote-devices.json"),
            Path.Combine(FileDialogHelper.GetConfigDir(), "remote-deck.pfx"), new RemoteDeckServerOptions())
    {
    }

    public RemoteDeckService(string storePath, string certificatePath, RemoteDeckServerOptions options)
    {
        _certificatePath = certificatePath;
        _store = new RemoteDeviceStore(storePath);
        Links = new RemoteDeckLinks(options.DetachDelay, _store.ShapeOf, _store.DisplayOf, _store.SetDisplay, IsDesktop);
        Desktop = new DesktopDecks(Links, () => _store.Devices, _store.SetWindow);
        _server = new RemoteDeckServer(_store,
            new RemoteDeckAuthenticator(_store, _codes, new AttemptLimiter(TimeProvider.System)), Links, options);
        _announcement = options.Announce ? new HostAnnouncement() : null;
        _store.Changed += RaiseChanged;
        _server.SessionsChanged += RaiseChanged;
        _server.Paired += device => Paired?.Invoke(device);
        // The app quits without disposing its services. On Windows, a loaded certificate has a key file
        // that only disposing it deletes.
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    public RemoteDeckState State { get; private set; }
    public string Error { get; private set; }
    public bool PortInUse { get; private set; }
    public int Port => _store.Port;
    public string HostId => _store.HostId;
    public RemoteDeckLinks Links { get; }
    public DesktopDecks Desktop { get; }

    /// <summary>Fingerprint of the certificate; null before the first start.</summary>
    public string Fingerprint => _certificate == null ? null : RemoteDeckCertificate.Fingerprint(_certificate);

    public IReadOnlyList<RemoteDeviceInfo> Devices =>
    [
        .. _store.Devices.Select(d => new RemoteDeviceInfo(d.Id, d.Name, d.IsRemoved, _server.IsConnected(d.Id), d.LastSeen, d.Shape)
        {
            IsDesktop = d.IsDesktop,
            Topmost = d.Window?.Topmost ?? false,
            Hotkey = d.Hotkey
        })
    ];

    public event Action Changed;
    public event Action<RemoteDevice> Paired;

    public void StartIfEnabled()
    {
        if (_store.Enabled)
            _ = Task.Run(() => SwitchAsync(null));
    }

    public Task SetEnabledAsync(bool enabled) => Task.Run(() => SwitchAsync(() => _store.SetEnabled(enabled)));

    public Task SetPortAsync(int port) => Task.Run(() => SwitchAsync(() => _store.SetPort(port)));

    public PairingCode IssueCode(string takeOverId) => _codes.Issue(takeOverId);

    public PairingOffer CreateOffer(string takeOverId)
    {
        IReadOnlyList<string> addresses = LanAddresses.Get();
        if (State != RemoteDeckState.Running || addresses.Count == 0)
            return null;

        // A phone never takes the place of a desktop deck.
        if (IsDesktop(takeOverId))
            takeOverId = null;

        PairingCode code = IssueCode(takeOverId);
        string link = PairingLink.Build(new PairingLinkData(HostId, Environment.MachineName, addresses, Port, Fingerprint, code.Code));
        return new PairingOffer(link, code.ExpiresAt);
    }

    public void CancelOffer() => _codes.Cancel();

    public void Remove(string deviceId)
    {
        bool desktop = IsDesktop(deviceId);
        try
        {
            _store.Remove(deviceId);
        }
        finally
        {
            if (desktop)
                Desktop.Forget(deviceId);
            else
                _server.Disconnect(deviceId, RejectReasons.Removed);
            Links.Detach(deviceId);
        }
    }

    public RemoteDevice AddDesktopDeck(string name) => _store.AddDesktop(name);

    public void SetDesktopWindow(string deviceId, DesktopWindowState window) => _store.SetWindow(deviceId, window);

    public void SetDesktopHotkey(string deviceId, string hotkey) => _store.SetHotkey(deviceId, hotkey);

    private bool IsDesktop(string deviceId) =>
        deviceId != null && _store.Devices.Any(d => d.Id == deviceId && d.IsDesktop);

    public void SetShape(string deviceId, RemoteDeckShape shape)
    {
        bool desktop = IsDesktop(deviceId);
        shape = RemoteDeckShape.From(shape.Columns, shape.Rows, shape.Dials, desktop);
        if (_store.ShapeOf(deviceId) == shape)
            return;

        _store.SetShape(deviceId, shape);
        // First the link, so a client that returns at once finds the new one.
        Links.Replace(deviceId);
        if (desktop)
            Desktop.Reconnect(deviceId);
        else
            _server.Disconnect(deviceId, null);
    }

    public async ValueTask DisposeAsync()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        _announcement?.Dispose();
        await _server.StopAsync();
        _certificate?.Dispose();
        _certificate = null;
    }

    private void OnProcessExit(object sender, EventArgs e)
    {
        _announcement?.Dispose();
        _certificate?.Dispose();
    }

    /// <summary>Applies a change of the settings and brings the server in line with them.</summary>
    private async Task SwitchAsync(Action change)
    {
        await _switching.WaitAsync();
        try
        {
            _announcement?.Stop();
            // First, so that turning it off works even when the setting cannot be stored.
            await _server.StopAsync();
            _codes.Cancel();
            change?.Invoke();
            if (!_store.Enabled)
            {
                SetState(RemoteDeckState.Off);
                return;
            }

            SetState(RemoteDeckState.Starting);
            _certificate ??= RemoteDeckCertificate.LoadOrCreate(_certificatePath);
            await _server.StartAsync(Port, _certificate);
            Console.WriteLine($"[RemoteDeck] Listening on port {Port}.");
            SetState(RemoteDeckState.Running);
            _announcement?.Start(HostId, Environment.MachineName, Port);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RemoteDeck] Could not start on port {Port}: {ex.Message}");
            SetState(RemoteDeckState.Failed, ex.Message, ex is IOException { InnerException: AddressInUseException });
        }
        finally
        {
            _switching.Release();
        }
    }

    private void SetState(RemoteDeckState state, string error = null, bool portInUse = false)
    {
        State = state;
        Error = error;
        PortInUse = portInUse;
        RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke();
}
