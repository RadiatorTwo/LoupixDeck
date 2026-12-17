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
    private const int ImageHeader = 1 + sizeof(ulong);

    private readonly Lock _gate = new();
    private readonly Channel<object> _received = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<string, byte[]> _images = [];
    private byte[][] _keys = [];
    private DialValue[] _dials = [];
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
            }
        }
    }

    /// <summary>Keeps an image. Wallpapers and frames only come with layers, which this client does not ask for.</summary>
    private bool Store(byte[] binary)
    {
        if (binary.Length <= ImageHeader || binary[0] != ImageKind)
            return false;

        string id = RemoteDeckProtocol.ImageId(BinaryPrimitives.ReadUInt64BigEndian(binary.AsSpan(1)));
        _images[id] = binary[ImageHeader..];
        return false;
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
                    foreach (KeyImageRef key in message.Keys ?? [])
                    {
                        if (key.Index >= 0 && key.Index < _keys.Length && _images.TryGetValue(key.Image, out byte[] image))
                            _keys[key.Index] = image;
                    }
                }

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
