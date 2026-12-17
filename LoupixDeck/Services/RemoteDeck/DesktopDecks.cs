namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// The open desktop decks: each has a <see cref="DesktopDeckClient"/> at its link while its window is
/// open. Works whether or not the server for phones runs. Called on any thread; the events are raised on
/// the calling thread, so a handler that touches the UI has to post to it.
/// </summary>
/// <param name="links">The links of all decks.</param>
/// <param name="devices">The known devices, desktop decks among them.</param>
/// <param name="saveWindow">Stores the window of a desktop deck.</param>
public sealed class DesktopDecks(RemoteDeckLinks links, Func<IReadOnlyList<RemoteDevice>> devices,
    Action<string, DesktopWindowState> saveWindow)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DesktopDeckClient> _clients = [];

    /// <summary>A deck now shows through another client, because its grid changed.</summary>
    public event Action<string, DesktopDeckClient> ClientReplaced;

    /// <summary>A deck was removed while it was open. Its window has to close.</summary>
    public event Action<string> Removed;

    /// <summary>The client of a deck; connects one when the deck is not open. Null for a device that is no
    /// desktop deck or was removed.</summary>
    public DesktopDeckClient Open(string id)
    {
        lock (_gate)
        {
            if (_clients.TryGetValue(id, out DesktopDeckClient open))
                return open;
        }

        if (Find(id) is not { IsRemoved: false } device)
            return null;

        DesktopDeckClient client = Connect(id);
        if (!device.Window.Open)
            saveWindow(id, device.Window with { Open = true });
        return client;
    }

    /// <summary>Closes a deck because its window closed. It stays closed at the next start.</summary>
    public void Close(string id)
    {
        if (!Disconnect(id))
            return;

        if (Find(id) is { Window: { Open: true } window })
            saveWindow(id, window with { Open = false });
    }

    /// <summary>Connects an open deck anew, after its link was replaced for a new grid.</summary>
    public void Reconnect(string id)
    {
        if (!Disconnect(id))
            return;

        ClientReplaced?.Invoke(id, Connect(id));
    }

    /// <summary>Closes a deck that was removed. What its window stored stays as it is.</summary>
    public void Forget(string id)
    {
        if (Disconnect(id))
            Removed?.Invoke(id);
    }

    /// <summary>What is stored for the window of a deck; the default for an unknown one.</summary>
    public DesktopWindowState WindowOf(string id) => Find(id)?.Window ?? DesktopWindowState.Default;

    /// <summary>The name of a deck, or null for an unknown one.</summary>
    public string NameOf(string id) => Find(id)?.Name;

    /// <summary>Opens the decks that were open when the app last ended.</summary>
    /// <returns>Their ids.</returns>
    public IReadOnlyList<string> RestoreOpen()
    {
        List<string> opened = [];
        foreach (RemoteDevice device in devices())
        {
            if (device is { IsDesktop: true, IsRemoved: false, Window.Open: true } && Open(device.Id) != null)
                opened.Add(device.Id);
        }

        return opened;
    }

    private RemoteDevice Find(string id) => devices().FirstOrDefault(d => d.Id == id && d.IsDesktop);

    private DesktopDeckClient Connect(string id)
    {
        DesktopDeckClient client = new(links.Get(id));
        lock (_gate)
            _clients[id] = client;
        links.Connect(id, client, DesktopDeckClient.ImageCache);
        return client;
    }

    /// <summary>False when the deck was not open.</summary>
    private bool Disconnect(string id)
    {
        DesktopDeckClient client;
        lock (_gate)
        {
            if (!_clients.Remove(id, out client))
                return false;
        }

        links.Close(id, client);
        client.Dispose();
        return true;
    }
}
