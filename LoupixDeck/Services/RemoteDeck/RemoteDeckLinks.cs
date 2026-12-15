using LoupixDeck.LoupedeckDevice.Device;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// The links of all remote decks and which of them should be running as a device. A deck starts with its
/// connection and stays for a while after it drops.
/// </summary>
public sealed class RemoteDeckLinks(TimeSpan detachDelay)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = [];

    /// <summary><see cref="AttachedIds"/> may have changed. Raised on any thread; a handler must not
    /// block.</summary>
    public event Action AttachedChanged;

    /// <summary>The decks that should be running as a device right now.</summary>
    public IReadOnlyList<string> AttachedIds
    {
        get
        {
            lock (_gate)
                return [.. _entries.Where(static entry => entry.Value.Attached).Select(static entry => entry.Key)];
        }
    }

    /// <summary>The link of a deck. The same one for as long as the app runs.</summary>
    public RemoteDeckLink Get(string deviceId)
    {
        lock (_gate)
            return Find(deviceId).Link;
    }

    public void Connect(string deviceId, IRemoteDeckSession session, int? imageCache)
    {
        lock (_gate)
        {
            Entry entry = Find(deviceId);
            entry.Version++;
            entry.Attached = true;
            entry.Link.Connect(session, imageCache);
        }

        AttachedChanged?.Invoke();
    }

    /// <summary>Detaches the deck after the delay, unless it connects again. Does nothing when a newer
    /// session has taken the place of <paramref name="session"/>.</summary>
    public void Disconnect(string deviceId, IRemoteDeckSession session)
    {
        lock (_gate)
        {
            Entry entry = Find(deviceId);
            if (entry.Link.Disconnect(session))
                _ = DetachLaterAsync(entry, ++entry.Version);
        }
    }

    /// <summary>Detaches the deck at once.</summary>
    public void Detach(string deviceId)
    {
        lock (_gate)
        {
            Entry entry = Find(deviceId);
            entry.Version++;
            entry.Attached = false;
        }

        AttachedChanged?.Invoke();
    }

    private async Task DetachLaterAsync(Entry entry, int version)
    {
        await Task.Delay(detachDelay);
        lock (_gate)
        {
            if (entry.Version != version)
                return;
            entry.Attached = false;
        }

        AttachedChanged?.Invoke();
    }

    private Entry Find(string deviceId)
    {
        if (!_entries.TryGetValue(deviceId, out Entry entry))
            _entries[deviceId] = entry = new Entry(new RemoteDeckLink(deviceId, RemoteDeckDevice.KnownGeometry));
        return entry;
    }

    private sealed class Entry(RemoteDeckLink link)
    {
        public RemoteDeckLink Link => link;

        public bool Attached { get; set; }

        /// <summary>Changes with every connect and disconnect, so an outdated delay does nothing.</summary>
        public int Version { get; set; }
    }
}
