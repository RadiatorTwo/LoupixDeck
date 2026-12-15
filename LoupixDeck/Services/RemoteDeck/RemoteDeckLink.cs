using System.Diagnostics;
using System.Threading.Channels;
namespace LoupixDeck.Services.RemoteDeck;

/// <summary>Sends to a connected client. Both methods only queue.</summary>
public interface IRemoteDeckSession
{
    void Send(RemoteDeckMessage message);

    /// <param name="message">A message made by <see cref="RemoteDeckProtocol.WriteImage"/>.</param>
    void SendImage(byte[] message);
}

/// <summary>
/// Connects the device class of a remote deck with its client. It outlives the single connection: while
/// the client is away, drawing goes on into <see cref="Screen"/>, and the next connection gets all of it.
/// Its shape is fixed; a deck with a new shape gets a new link.
/// </summary>
public sealed class RemoteDeckLink
{
    /// <summary>Cache size of a client that states none, and the smallest one accepted.</summary>
    public const int MinImageCache = 64;

    private const int MaxTurn = 100;
    private const int MaxUnansweredBatches = 2;
    private static readonly TimeSpan MinBatchInterval = TimeSpan.FromMilliseconds(33);

    private readonly Lock _gate = new();
    private readonly HashSet<int> _heldKeys = [];
    private readonly HashSet<int> _heldDials = [];
    private readonly DialValue[] _dials;
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite
    });
    private readonly Channel<Action> _input = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
    private Client _client;
    private double? _brightness;

    public RemoteDeckLink(string deviceId, RemoteDeckShape shape)
    {
        DeviceId = deviceId;
        Shape = shape;
        Geometry = shape.Geometry;
        Screen = new RemoteDeckScreen(Geometry.GridSlots, Geometry.KeySize);
        _dials = new DialValue[shape.Dials];
        _ = Task.Run(SendLoopAsync);
        _ = Task.Run(InputLoopAsync);
    }

    /// <summary>A key went down or up. All input is raised in order and apart from the connection, so a
    /// slow handler holds up neither it nor the drawing.</summary>
    public event Action<int, bool> Key;

    /// <summary>A dial was turned by a number of steps; positive is clockwise.</summary>
    public event Action<int, int> DialTurned;

    /// <summary>A dial went down or up.</summary>
    public event Action<int, bool> DialPressed;

    public string DeviceId { get; }

    public RemoteDeckShape Shape { get; }

    public Registry.DeviceGeometry Geometry { get; }

    public RemoteDeckScreen Screen { get; }

    /// <summary>Shows what was written to the screen and sends the keys that changed.</summary>
    public void Show()
    {
        Screen.Show();
        Wake();
    }

    /// <summary>Sets what the listed dials show, also for a client that connects later. The client gets
    /// the ones that changed.</summary>
    public void SetDials(IReadOnlyList<DialValue> dials)
    {
        lock (_gate)
        {
            foreach (DialValue dial in dials)
            {
                if (dial.Index < 0 || dial.Index >= _dials.Length)
                    continue;

                // Plugins report the values, so they can be anything.
                double? value = dial.Value is { } number && double.IsFinite(number) ? Math.Clamp(number, 0, 1) : null;
                _dials[dial.Index] = dial with { Label = dial.Label ?? string.Empty, Value = value };
            }
        }

        Wake();
    }

    /// <summary>Sets the brightness of the client's display, also of one that connects later.</summary>
    /// <param name="level">From 0, which is off, to 1.</param>
    public void SetBrightness(double level)
    {
        level = Math.Clamp(level, 0, 1);
        lock (_gate)
        {
            if (_brightness == level)
                return;

            _brightness = level;
            if (_client != null)
                SendBrightness(_client.Session, level);
        }
    }

    /// <summary>Plays a vibration, or stops it when there are no steps. Lost without a client.</summary>
    public void Vibrate(IReadOnlyList<VibrationStep> steps)
    {
        lock (_gate)
            _client?.Session.Send(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Vibrate, Steps = steps });
    }

    /// <summary>Makes <paramref name="session"/> the client of this deck, in place of an earlier one.</summary>
    /// <param name="session">The connection, with the greeting complete.</param>
    /// <param name="imageCache">How many images the client keeps, or null when it did not say.</param>
    public void Connect(IRemoteDeckSession session, int? imageCache)
    {
        lock (_gate)
        {
            ReleaseHeldInput();
            session.Send(new RemoteDeckMessage
            {
                Type = RemoteDeckMessageTypes.Layout,
                Columns = Geometry.Columns,
                Rows = Geometry.Rows,
                Dials = Shape.Dials,
                KeySize = Geometry.KeySize
            });
            if (_brightness is { } level)
                SendBrightness(session, level);
            _client = new Client(session, Geometry.GridSlots, Shape.Dials, Math.Max(imageCache ?? MinImageCache, MinImageCache));
        }

        Wake();
    }

    /// <summary>False when <paramref name="session"/> is not the client any more.</summary>
    public bool Disconnect(IRemoteDeckSession session)
    {
        lock (_gate)
        {
            if (!IsClient(session))
                return false;

            _client = null;
            ReleaseHeldInput();
            return true;
        }
    }

    /// <summary>Ends the link for good: releases what is held and stops its loops. Drawing into it and
    /// messages of its client have no effect any more.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _client = null;
            ReleaseHeldInput();
            _input.Writer.TryComplete();
            _wake.Writer.TryComplete();
        }
    }

    /// <summary>Handles a message of the client. Types that mean nothing here are ignored.</summary>
    public void Receive(IRemoteDeckSession session, RemoteDeckMessage message)
    {
        lock (_gate)
        {
            if (!IsClient(session))
                return;

            switch (message.Type)
            {
                case RemoteDeckMessageTypes.Key when message is { Index: { } index, Down: { } down }:
                    if (index >= 0 && index < Geometry.GridSlots && (down ? _heldKeys.Add(index) : _heldKeys.Remove(index)))
                        _input.Writer.TryWrite(() => Key?.Invoke(index, down));
                    break;
                case RemoteDeckMessageTypes.Dial when message.Index is { } dial && dial >= 0 && dial < Shape.Dials:
                    ReceiveDial(dial, message);
                    break;
                case RemoteDeckMessageTypes.Shown when message.N is { } n && n <= _client.Sent:
                    _client.Answered = Math.Max(_client.Answered, n);
                    Wake();
                    break;
            }
        }
    }

    private void ReceiveDial(int index, RemoteDeckMessage message)
    {
        if (message.Turn is { } steps)
        {
            if (steps is >= -MaxTurn and <= MaxTurn and not 0)
                _input.Writer.TryWrite(() => DialTurned?.Invoke(index, steps));
        }
        else if (message.Down is { } down && (down ? _heldDials.Add(index) : _heldDials.Remove(index)))
        {
            _input.Writer.TryWrite(() => DialPressed?.Invoke(index, down));
        }
    }

    private static void SendBrightness(IRemoteDeckSession session, double level) =>
        session.Send(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Brightness, Level = level });

    private bool IsClient(IRemoteDeckSession session) => _client != null && ReferenceEquals(_client.Session, session);

    private void ReleaseHeldInput()
    {
        foreach (int index in _heldKeys)
            _input.Writer.TryWrite(() => Key?.Invoke(index, false));
        foreach (int index in _heldDials)
            _input.Writer.TryWrite(() => DialPressed?.Invoke(index, false));
        _heldKeys.Clear();
        _heldDials.Clear();
    }

    private void Wake() => _wake.Writer.TryWrite(true);

    private async Task InputLoopAsync()
    {
        await foreach (Action raise in _input.Reader.ReadAllAsync())
        {
            try
            {
                raise();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RemoteDeck] Handling a press or turn failed: {ex.Message}");
            }
        }
    }

    private async Task SendLoopAsync()
    {
        await foreach (bool _ in _wake.Reader.ReadAllAsync())
        {
            try
            {
                long started = Stopwatch.GetTimestamp();
                if (!SendChanges())
                    continue;

                // Whatever is drawn meanwhile goes out together.
                TimeSpan rest = MinBatchInterval - Stopwatch.GetElapsedTime(started);
                if (rest > TimeSpan.Zero)
                    await Task.Delay(rest);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RemoteDeck] Sending keys or dials failed: {ex.Message}");
            }
        }
    }

    /// <summary>Sends the dials and keys that differ from what the client shows. False when there was
    /// nothing to send, or the client still has to answer; its answer wakes the loop again.</summary>
    private bool SendChanges()
    {
        Client client;
        bool dialsSent;
        lock (_gate)
        {
            client = _client;
            if (client == null || client.Sent - client.Answered >= MaxUnansweredBatches)
                return false;
            dialsSent = SendDials(client);
        }

        KeyImage[] shown = Screen.Shown;
        int[] changed = [.. Enumerable.Range(0, shown.Length).Where(i => shown[i] != null && shown[i].Id != client.Keys[i])];
        if (changed.Length == 0)
            return dialsSent;

        KeyImage[] missing =
        [
            .. changed.Select(i => shown[i]).DistinctBy(static image => image.Id).Where(image => !client.Images.ContainsKey(image.Id))
        ];
        Parallel.ForEach(missing, static image => image.Encode());

        lock (_gate)
        {
            // The connection may have ended while encoding. A new one has woken the loop again.
            if (!ReferenceEquals(client, _client))
                return false;

            long number = ++client.Sent;
            foreach (KeyImage image in missing)
            {
                if (image.Encode() is { } encoded)
                    client.Session.SendImage(RemoteDeckProtocol.WriteImage(image.Id, encoded));
                else
                    Console.WriteLine("[RemoteDeck] A key image could not be encoded.");
            }

            foreach (int index in changed)
            {
                client.Keys[index] = shown[index].Id;
                client.Images[shown[index].Id] = number;
            }

            client.Session.Send(new RemoteDeckMessage
            {
                Type = RemoteDeckMessageTypes.Keys,
                N = number,
                Keys = [.. changed.Select(i => new KeyImageRef(i, RemoteDeckProtocol.ImageId(shown[i].Id)))]
            });
            ForgetOldImages(client);
            return true;
        }
    }

    private bool SendDials(Client client)
    {
        DialValue[] changed = [.. _dials.Where(dial => dial != null && dial != client.Dials[dial.Index])];
        if (changed.Length == 0)
            return false;

        foreach (DialValue dial in changed)
            client.Dials[dial.Index] = dial;
        client.Session.Send(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Dials, Values = changed });
        return true;
    }

    private static void ForgetOldImages(Client client)
    {
        int excess = client.Images.Count - client.ImageCache;
        if (excess <= 0)
            return;

        ulong[] old =
        [
            .. client.Images
                .Where(image => !client.Keys.Contains(image.Key))
                .OrderBy(static image => image.Value)
                .Take(excess)
                .Select(static image => image.Key)
        ];
        if (old.Length == 0)
            return;

        foreach (ulong id in old)
            client.Images.Remove(id);
        client.Session.Send(new RemoteDeckMessage
        {
            Type = RemoteDeckMessageTypes.Forget,
            Images = [.. old.Select(RemoteDeckProtocol.ImageId)]
        });
    }

    /// <summary>What one connection has got so far. <see cref="Keys"/> and <see cref="Images"/> belong to
    /// the send loop, the numbers and <see cref="Dials"/> are guarded by the gate.</summary>
    private sealed class Client(IRemoteDeckSession session, int keys, int dials, int imageCache)
    {
        public IRemoteDeckSession Session => session;

        public int ImageCache => imageCache;

        public ulong?[] Keys { get; } = new ulong?[keys];

        public DialValue[] Dials { get; } = new DialValue[dials];

        /// <summary>The images the client keeps, with the batch that used them last.</summary>
        public Dictionary<ulong, long> Images { get; } = [];

        public long Sent { get; set; }

        public long Answered { get; set; }
    }
}
