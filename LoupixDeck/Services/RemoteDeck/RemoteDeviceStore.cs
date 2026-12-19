using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>A device that was paired at some point.</summary>
/// <param name="IsRemoved">The user removed it. It stays known, so another phone can take it over.</param>
/// <param name="Shape">Its grid and number of dials.</param>
public sealed record RemoteDevice(string Id, string Name, string Kind, bool IsRemoved, DateTimeOffset? LastSeen, RemoteDeckShape Shape)
{
    /// <summary>A deck in a window on this computer, not a client in the network.</summary>
    public bool IsDesktop => Kind == RemoteDeviceStore.DesktopKind;

    /// <summary>The window of a desktop deck; null for any other device.</summary>
    public DesktopWindowState Window { get; init; }

    /// <summary>The hotkey that shows and hides a desktop deck, such as "Ctrl+Alt+D"; null for none.</summary>
    public string Hotkey { get; init; }
}

/// <summary>
/// The server settings and the paired devices in <c>remote-devices.json</c>. Fields this version does
/// not know are kept on save.
/// </summary>
public sealed class RemoteDeviceStore
{
    /// <summary>The kind of a desktop deck.</summary>
    public const string DesktopKind = "desktop";

    /// <summary>The token hash of a desktop deck. No token hashes to it, so it can never connect over the
    /// network, and it is not null, so the deck does not count as removed, also for older versions.</summary>
    private const string DesktopTokenHash = "-";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly Lock _gate = new();
    private readonly string _path;
    private StoredData _data;

    public RemoteDeviceStore(string path)
    {
        _path = path;
        _data = Load(path);
        _data.Devices = [.. (_data.Devices ?? []).Where(static d => !string.IsNullOrEmpty(d?.Id))];
        if (string.IsNullOrEmpty(_data.HostId))
            _data.HostId = NewId();
        if (_data.Port is < 1 or > 65535)
            _data.Port = RemoteDeckProtocol.DefaultPort;
    }

    /// <summary>Raised after the devices changed, on the thread that changed them.</summary>
    public event Action Changed;

    public string HostId => _data.HostId;
    public bool Enabled => _data.Enabled;
    public int Port => _data.Port;

    public IReadOnlyList<RemoteDevice> Devices
    {
        get
        {
            lock (_gate)
                return [.. _data.Devices.Select(ToDevice)];
        }
    }

    public void SetEnabled(bool enabled) => Update(() => _data.Enabled = enabled);

    public void SetPort(int port)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        Update(() => _data.Port = port);
    }

    /// <summary>Adds a device, or gives the known device <paramref name="takeOverId"/> to a new phone.</summary>
    /// <param name="token">The secret the device authenticates with. Only its hash is stored.</param>
    public RemoteDevice Pair(string name, string kind, string takeOverId, out string token)
    {
        string issued = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        StoredDevice device = null;
        Update(() =>
        {
            device = takeOverId == null ? null : Find(takeOverId);
            // A phone never takes the place of a desktop deck.
            if (device == null || device.Kind == DesktopKind)
            {
                device = new StoredDevice { Id = NewId() };
                _data.Devices.Add(device);
            }

            device.Name = name;
            // Only this computer makes desktop decks, never a client in the network.
            device.Kind = kind == DesktopKind ? null : kind;
            device.TokenHash = Hash(issued);
            device.LastSeen = DateTimeOffset.UtcNow;
        });
        token = issued;
        return ToDevice(device);
    }

    /// <summary>The device, or null when the id is unknown, the device was removed or the token is wrong.</summary>
    public RemoteDevice Authenticate(string id, string token)
    {
        lock (_gate)
        {
            if (Find(id) is not { TokenHash: { } expected } device || device.Kind == DesktopKind || token == null ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Hash(token)), Encoding.UTF8.GetBytes(expected)))
            {
                return null;
            }

            return ToDevice(device);
        }
    }

    /// <summary>Adds a deck that is shown in a window on this computer.</summary>
    public RemoteDevice AddDesktop(string name)
    {
        StoredDevice device = new()
        {
            Id = NewId(),
            Name = name,
            Kind = DesktopKind,
            TokenHash = DesktopTokenHash,
            // Older versions show a device that was never seen as connected.
            LastSeen = DateTimeOffset.UtcNow,
            Window = DesktopWindowState.Default
        };
        Update(() => _data.Devices.Add(device));
        return ToDevice(device);
    }

    /// <summary>Stores the window of a desktop deck; other devices have none. The window only looks
    /// different at the next start when this fails, so a write error is only logged.</summary>
    public void SetWindow(string id, DesktopWindowState window)
    {
        try
        {
            Update(() =>
            {
                if (Find(id) is { Kind: DesktopKind } device)
                    device.Window = window;
            }, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[RemoteDeck] Could not store the window of a desktop deck: {ex.Message}");
        }
    }

    /// <summary>Stores the hotkey of a desktop deck; null or empty for none. Throws and changes nothing when
    /// it cannot be written.</summary>
    public void SetHotkey(string id, string hotkey) => Update(() =>
    {
        if (Find(id) is { Kind: DesktopKind } device)
            device.Hotkey = string.IsNullOrWhiteSpace(hotkey) ? null : hotkey.Trim();
    });

    /// <summary>Records a connection and the name the device goes by now. Not worth refusing a device
    /// for, so a write error is only logged.</summary>
    public void Seen(string id, string name)
    {
        try
        {
            Update(() =>
            {
                if (Find(id) is not { } device) return;
                device.LastSeen = DateTimeOffset.UtcNow;
                device.Name = name;
            }, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[RemoteDeck] Could not store the last connection: {ex.Message}");
        }
    }

    /// <summary>Makes the device's token worthless. The entry stays for a later takeover. When the file
    /// cannot be written, this throws and the token is worthless only until the app restarts.</summary>
    public void Remove(string id) => Update(() =>
    {
        if (Find(id) is { } device)
            device.TokenHash = null;
    }, true);

    /// <summary>The shape of a device, or the default for an unknown one.</summary>
    public RemoteDeckShape ShapeOf(string id)
    {
        lock (_gate)
            return Find(id) is { } device ? ToDevice(device).Shape : RemoteDeckShape.Default;
    }

    /// <summary>Stores the shape of a device. Throws and changes nothing when it cannot be written.</summary>
    public void SetShape(string id, RemoteDeckShape shape) => Update(() =>
    {
        if (Find(id) is not { } device) return;
        device.Columns = shape.Columns;
        device.Rows = shape.Rows;
        device.Dials = shape.Dials;
    });

    /// <summary>The display a device reported last, or null.</summary>
    public RemoteDisplay? DisplayOf(string id)
    {
        lock (_gate)
            return Find(id) is { } device ? RemoteDisplay.From(device.DisplayShortSide, device.DisplayLongSide) : null;
    }

    /// <summary>Stores the display of a device. The device reports it again with the next connection, so
    /// a write error is only logged.</summary>
    public void SetDisplay(string id, RemoteDisplay display)
    {
        if (DisplayOf(id) == display)
            return;

        try
        {
            Update(() =>
            {
                if (Find(id) is not { } device) return;
                device.DisplayShortSide = display.ShortSide;
                device.DisplayLongSide = display.LongSide;
            }, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[RemoteDeck] Could not store the display size: {ex.Message}");
        }
    }

    private StoredDevice Find(string id) => _data.Devices.Find(d => d.Id == id);

    /// <param name="keepOnError">Whether the change stays in effect when it cannot be written.</param>
    private void Update(Action change, bool keepOnError = false)
    {
        try
        {
            lock (_gate)
            {
                byte[] before = JsonSerializer.SerializeToUtf8Bytes(_data, Options);
                change();
                try
                {
                    PrivateFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(_data, Options));
                }
                catch when (!keepOnError)
                {
                    _data = JsonSerializer.Deserialize<StoredData>(before, Options);
                    throw;
                }
            }
        }
        finally
        {
            Changed?.Invoke();
        }
    }

    private static StoredData Load(string path)
    {
        if (!File.Exists(path))
            return new StoredData();

        byte[] content = File.ReadAllBytes(path);
        try
        {
            if (JsonSerializer.Deserialize<StoredData>(content, Options) is { } data)
                return data;
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"[RemoteDeck] '{Path.GetFileName(path)}' is damaged and is replaced: {ex.Message}");
        }

        File.Copy(path, path + ".bad", true);
        return new StoredData();
    }

    private static RemoteDevice ToDevice(StoredDevice device) =>
        new(device.Id, device.Name ?? device.Id, device.Kind, device.TokenHash == null, device.LastSeen,
            RemoteDeckShape.From(device.Columns, device.Rows, device.Dials, device.Kind == DesktopKind))
        {
            Window = device.Kind == DesktopKind ? device.Window ?? DesktopWindowState.Default : null,
            Hotkey = device.Kind == DesktopKind ? device.Hotkey : null
        };

    private static string NewId() => RandomNumberGenerator.GetHexString(16, true);

    // A plain hash is enough: the token has 256 random bits, so there is nothing to guess.
    private static string Hash(string token) => Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private sealed class StoredData
    {
        public string HostId { get; set; }
        public bool Enabled { get; set; }
        public int Port { get; set; } = RemoteDeckProtocol.DefaultPort;
        public List<StoredDevice> Devices { get; set; }
        [JsonExtensionData] public Dictionary<string, JsonElement> Unknown { get; set; }
    }

    private sealed class StoredDevice
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; }
        public string TokenHash { get; set; }
        public DateTimeOffset? LastSeen { get; set; }
        public int? Columns { get; set; }
        public int? Rows { get; set; }
        public int? Dials { get; set; }
        public int? DisplayShortSide { get; set; }
        public int? DisplayLongSide { get; set; }
        public DesktopWindowState Window { get; set; }
        public string Hotkey { get; set; }
        [JsonExtensionData] public Dictionary<string, JsonElement> Unknown { get; set; }
    }
}
