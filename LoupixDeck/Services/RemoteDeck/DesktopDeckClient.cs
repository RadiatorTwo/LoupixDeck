using System.Buffers.Binary;
using System.Threading.Channels;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// The client of a desktop deck: it takes the place of a network connection at a <see cref="RemoteDeckLink"/>,
/// keeps what the deck shows and hands presses and turns back to the link. Messages of the link are
/// handled in order on a worker, never inside the link's lock.
/// </summary>
public sealed class DesktopDeckClient : IRemoteDeckSession, IDisposable
{
    /// <summary>How many images the client keeps; the link forgets the oldest unused ones beyond it.</summary>
    public const int ImageCache = 256;

    private const byte ImageKind = 1;
    private const byte WallpaperKind = 2;
    private const byte FrameKind = 3;
    private const int ImageHeader = 1 + sizeof(ulong);
    private const int WallpaperHeader = 1 + sizeof(ulong) + (2 * sizeof(uint));
    private const int FrameHeader = 2 + sizeof(long);
    private const int MaxWallpaperBytes = 32 * 1024 * 1024;

    /// <summary>How many finished wallpapers the client keeps, so going back to a page costs nothing.</summary>
    private const int KeptWallpapers = 4;

    private readonly Lock _gate = new();
    private readonly Channel<object> _received = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<string, byte[]> _images = [];

    // Owned by the worker: the finished wallpapers, the oldest first, and the one that arrives.
    private readonly List<(string Id, byte[] Webp)> _wallpapers = [];
    private (string Id, byte[] Webp, int Received)? _transfer;
    private (string Portrait, string Landscape) _announced;

    private readonly byte[][] _frames = new byte[2][];
    private byte[][] _keys = [];
    private DialValue[] _dials = [];
    private byte[] _wallpaper;
    private (long Number, int Direction) _slide;
    private bool _landscape;
    private volatile bool _disposed;

    public DesktopDeckClient(RemoteDeckLink link)
    {
        Link = link;
        _ = Task.Run(ReceiveLoopAsync);
    }

    /// <summary>Something the deck shows changed. Raised on the worker; a handler must not block.</summary>
    public event Action Changed;

    public RemoteDeckLink Link { get; }

    public int Columns { get; private set; }

    public int Rows { get; private set; }

    public int Dials { get; private set; }

    /// <summary>From 0, which is off, to 1.</summary>
    public double Brightness { get; private set; } = 1;

    /// <summary>The WebP image a key shows, or null for one that was never drawn.</summary>
    public byte[] ImageOf(int key)
    {
        lock (_gate)
            return key >= 0 && key < _keys.Length ? _keys[key] : null;
    }

    /// <summary>What a dial shows, or null when nothing was set.</summary>
    public DialValue DialOf(int dial)
    {
        lock (_gate)
            return dial >= 0 && dial < _dials.Length ? _dials[dial] : null;
    }

    /// <summary>The WebP wallpaper for the reported shape, or null when the page has none.</summary>
    public byte[] Wallpaper
    {
        get
        {
            lock (_gate)
                return _wallpaper;
        }
    }

    /// <summary>The last WebP frame of moving content on a layer, or null when there is none.</summary>
    public byte[] FrameOf(FrameLayer layer)
    {
        lock (_gate)
            return _frames[(int)layer];
    }

    /// <summary>How many pages the page indicator shows; 0 hides it.</summary>
    public int PageCount { get; private set; }

    /// <summary>The page the indicator marks, from 0.</summary>
    public int CurrentPage { get; private set; }

    /// <summary>The batches of keys that came with a page change: how many so far, and the direction of
    /// the last one (1 for the next page, -1 for the previous one).</summary>
    public (long Number, int Direction) Slide
    {
        get
        {
            lock (_gate)
                return _slide;
        }
    }

    /// <summary>Tells the host the size of the window in pixels. Each side is kept within what the
    /// protocol allows; the wallpaper is made in this size.</summary>
    public void ReportScreen(int width, int height)
    {
        width = Math.Clamp(width, RemoteDisplay.MinSide, RemoteDisplay.MaxSide);
        height = Math.Clamp(height, RemoteDisplay.MinSide, RemoteDisplay.MaxSide);
        lock (_gate)
            _landscape = width > height;
        Answer(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Screen, Width = width, Height = height });
    }

    /// <param name="turn">1 for the next page, -1 for the previous one; anything else is ignored.</param>
    public void TurnPage(int turn)
    {
        if (turn is 1 or -1)
            Answer(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Page, Turn = turn });
    }

    /// <summary>The user touched the cover.</summary>
    public void Wake() => Answer(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Wake });

    public void Press(int key, bool down) =>
        Answer(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Key, Index = key, Down = down });

    /// <param name="steps">Positive is clockwise.</param>
    public void Turn(int dial, int steps) =>
        Answer(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Dial, Index = dial, Turn = steps });

    public void PressDial(int dial, bool down) =>
        Answer(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Dial, Index = dial, Down = down });

    /// <inheritdoc />
    public void Send(RemoteDeckMessage message, SendLane lane = SendLane.Keys) => _received.Writer.TryWrite(message);

    /// <inheritdoc />
    public void SendBinary(byte[] message, SendLane lane = SendLane.Keys, Action sent = null)
    {
        // The link calls this inside its lock, and its callback takes the lock again.
        if (_received.Writer.TryWrite(message) && sent != null)
            _ = Task.Run(sent);
    }

    /// <summary>Stops handling messages and input. The link is left to the caller.</summary>
    public void Dispose()
    {
        _disposed = true;
        _received.Writer.TryComplete();
    }

    private void Answer(RemoteDeckMessage message)
    {
        if (!_disposed)
            Link.Receive(this, message);
    }

    private async Task ReceiveLoopAsync()
    {
        await foreach (object item in _received.Reader.ReadAllAsync())
        {
            if (_disposed)
                return;

            try
            {
                bool changed = item switch
                {
                    byte[] binary => Store(binary),
                    RemoteDeckMessage message => Handle(message),
                    _ => false
                };
                if (changed)
                    Changed?.Invoke();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DesktopDeck] Handling a message failed: {ex.Message}");
            }
            finally
            {
                // Also after a failure: without the answer the link stops sending.
                if (item is RemoteDeckMessage { Type: RemoteDeckMessageTypes.Keys, N: { } number })
                    Answer(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Shown, N = number });
                else if (item is byte[] { Length: >= FrameHeader } frame && frame[0] == FrameKind)
                    Answer(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Frame, N = BinaryPrimitives.ReadInt64BigEndian(frame.AsSpan(2)) });
            }
        }
    }

    /// <summary>Keeps a key image, a piece of a wallpaper or a frame.</summary>
    private bool Store(byte[] binary) => binary.Length switch
    {
        > ImageHeader when binary[0] == ImageKind => StoreImage(binary),
        >= WallpaperHeader when binary[0] == WallpaperKind => StoreWallpaperPiece(binary),
        >= FrameHeader when binary[0] == FrameKind => StoreFrame(binary),
        _ => false
    };

    private bool StoreImage(byte[] binary)
    {
        string id = RemoteDeckProtocol.ImageId(BinaryPrimitives.ReadUInt64BigEndian(binary.AsSpan(1)));
        _images[id] = binary[ImageHeader..];
        return false;
    }

    /// <summary>Puts a wallpaper together. A piece at position 0 starts over; one that does not follow
    /// the last drops the whole file, which the host sends again with its next announcement.</summary>
    private bool StoreWallpaperPiece(byte[] binary)
    {
        string id = RemoteDeckProtocol.ImageId(BinaryPrimitives.ReadUInt64BigEndian(binary.AsSpan(1)));
        uint size = BinaryPrimitives.ReadUInt32BigEndian(binary.AsSpan(9));
        uint offset = BinaryPrimitives.ReadUInt32BigEndian(binary.AsSpan(13));
        int length = binary.Length - WallpaperHeader;
        if (size is 0 or > MaxWallpaperBytes)
            return false;

        if (offset == 0)
            _transfer = (id, new byte[size], 0);
        if (_transfer is not { } transfer || transfer.Id != id || transfer.Webp.Length != size ||
            offset != transfer.Received || offset + length > size)
        {
            _transfer = null;
            return false;
        }

        binary.AsSpan(WallpaperHeader).CopyTo(transfer.Webp.AsSpan((int)offset));
        int received = transfer.Received + length;
        if (received < size)
        {
            _transfer = transfer with { Received = received };
            return false;
        }

        _transfer = null;
        _wallpapers.RemoveAll(known => known.Id == id);
        _wallpapers.Add((id, transfer.Webp));
        if (_wallpapers.Count > KeptWallpapers)
            _wallpapers.RemoveAt(0);
        return ShowChosenWallpaper();
    }

    private bool StoreFrame(byte[] binary)
    {
        if (binary[1] > (byte)FrameLayer.Cover)
            return false;

        lock (_gate)
            _frames[binary[1]] = binary[FrameHeader..];
        return true;
    }

    /// <summary>Shows the announced wallpaper of the reported shape once it is complete. Until then the
    /// last one stays, so a window that is being resized does not flash black.</summary>
    private bool ShowChosenWallpaper()
    {
        lock (_gate)
        {
            string chosen = _landscape ? _announced.Landscape : _announced.Portrait;
            byte[] webp = chosen == null ? null : _wallpapers.FirstOrDefault(known => known.Id == chosen).Webp;
            if (chosen != null && webp == null)
                return false;
            if (ReferenceEquals(webp, _wallpaper))
                return false;

            _wallpaper = webp;
            return true;
        }
    }

    /// <summary>Takes the new wallpapers and asks for the one of the reported shape, if it is missing.
    /// Always answers, because the host announces nothing else before.</summary>
    private bool Announce(RemoteDeckMessage message)
    {
        string chosen;
        lock (_gate)
        {
            _announced = (message.Portrait, message.Landscape);
            chosen = _landscape ? message.Landscape : message.Portrait;
        }

        bool missing = chosen != null && _wallpapers.All(known => known.Id != chosen);
        Answer(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Need, Images = missing ? [chosen] : [] });
        return ShowChosenWallpaper();
    }

    private bool Handle(RemoteDeckMessage message)
    {
        switch (message.Type)
        {
            case RemoteDeckMessageTypes.Layout:
                lock (_gate)
                {
                    Columns = message.Columns ?? 0;
                    Rows = message.Rows ?? 0;
                    Dials = message.Dials ?? 0;
                    _keys = new byte[Columns * Rows][];
                    _dials = new DialValue[Dials];
                }

                return true;
            case RemoteDeckMessageTypes.Keys:
                lock (_gate)
                {
                    // Together with the keys, so the window slides exactly these in.
                    if (message.Slide is 1 or -1)
                        _slide = (_slide.Number + 1, message.Slide.Value);
                    foreach (KeyImageRef key in message.Keys ?? [])
                    {
                        if (key.Index >= 0 && key.Index < _keys.Length && _images.TryGetValue(key.Image, out byte[] image))
                            _keys[key.Index] = image;
                    }
                }

                return true;
            case RemoteDeckMessageTypes.Wallpaper:
                return Announce(message);
            case RemoteDeckMessageTypes.Clear when message.Layer is "background" or "cover":
                lock (_gate)
                    _frames[(int)(message.Layer == "cover" ? FrameLayer.Cover : FrameLayer.Background)] = null;
                return true;
            case RemoteDeckMessageTypes.Pages:
                PageCount = message.Count ?? 0;
                CurrentPage = message.Current ?? 0;
                return true;
            case RemoteDeckMessageTypes.Forget:
                foreach (string id in message.Images ?? [])
                    _images.Remove(id);
                return false;
            case RemoteDeckMessageTypes.Dials:
                lock (_gate)
                {
                    foreach (DialValue dial in message.Values ?? [])
                    {
                        if (dial.Index >= 0 && dial.Index < _dials.Length)
                            _dials[dial.Index] = dial;
                    }
                }

                return true;
            case RemoteDeckMessageTypes.Brightness when message.Level is { } level:
                Brightness = Math.Clamp(level, 0, 1);
                return true;
            default:
                return false;
        }
    }
}
