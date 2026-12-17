namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// The links of all remote decks and which of them should be running as a device. A deck starts with its
/// connection and stays for a while after it drops.
/// </summary>
/// <param name="detachDelay">How long a deck stays after its connection dropped.</param>
/// <param name="shapeOf">The current shape of a deck.</param>
/// <param name="displayOf">The display a deck reported last, or null.</param>
/// <param name="displayChanged">Called with the display a deck reports.</param>
/// <param name="isDesktop">Whether a deck is a window on this computer, which has one orientation.</param>
public sealed class RemoteDeckLinks(TimeSpan detachDelay, Func<string, RemoteDeckShape> shapeOf,
    Func<string, RemoteDisplay?> displayOf = null, Action<string, RemoteDisplay> displayChanged = null,
    Func<string, bool> isDesktop = null)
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

    /// <summary>The current link of a deck. It stays the same until the deck gets a new shape; a device
    /// that still runs on an older one has to be started anew.</summary>
    public RemoteDeckLink Get(string deviceId)
    {
        lock (_gate)
            return Find(deviceId).Link;
    }

    /// <summary>Attaches the deck and returns the link <paramref name="session"/> belongs to.</summary>
    public RemoteDeckLink Connect(string deviceId, IRemoteDeckSession session, int? imageCache, bool layered = false)
    {
        RemoteDeckLink link;
        lock (_gate)
        {
            Entry entry = Find(deviceId);
            entry.Version++;
            entry.Attached = true;
            link = entry.Link;
            link.Connect(session, imageCache, layered);
        }

        AttachedChanged?.Invoke();
        return link;
    }

    /// <summary>Gives the deck a link with its current shape and detaches it until a client connects.</summary>
    public void Replace(string deviceId)
    {
        lock (_gate)
        {
            Entry entry = Find(deviceId);
            entry.Link.Close();
            entry.Link = Create(deviceId);
            entry.Version++;
            entry.Attached = false;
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

    /// <summary>Ends <paramref name="session"/> and detaches the deck at once, without the delay of
    /// <see cref="Disconnect"/>. Does nothing when a newer session has taken its place.</summary>
    public void Close(string deviceId, IRemoteDeckSession session)
    {
        lock (_gate)
        {
            Entry entry = Find(deviceId);
            if (!entry.Link.Disconnect(session))
                return;
            entry.Version++;
            entry.Attached = false;
        }

        AttachedChanged?.Invoke();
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
            _entries[deviceId] = entry = new Entry { Link = Create(deviceId) };
        return entry;
    }

    private RemoteDeckLink Create(string deviceId)
    {
        RemoteDeckLink link = new(deviceId, shapeOf(deviceId), displayOf?.Invoke(deviceId),
            orientations: !(isDesktop?.Invoke(deviceId) ?? false));
        link.DisplayChanged += () => displayChanged?.Invoke(deviceId, link.Display);
        return link;
    }

    private sealed class Entry
    {
        public RemoteDeckLink Link { get; set; }

        public bool Attached { get; set; }

        /// <summary>Changes with every connect and disconnect, so an outdated delay does nothing.</summary>
        public int Version { get; set; }
    }
}
