using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>Sends to a connected client. Both methods only queue.</summary>
public interface IRemoteDeckSession
{
    void Send(RemoteDeckMessage message, SendLane lane = SendLane.Keys);

    /// <param name="message">A binary message made by <see cref="RemoteDeckProtocol"/>.</param>
    /// <param name="lane">What it has to wait for.</param>
    /// <param name="sent">Called once the message is on its way. Never called when the connection ended.</param>
    void SendBinary(byte[] message, SendLane lane = SendLane.Keys, Action sent = null);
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
    private const int WallpaperPieceBytes = 32 * 1024;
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
    private readonly FrameState[] _frames = [new(), new()];
    private Client _client;
    private double? _brightness;
    private RemoteWallpapers _wallpapers;
    private (int Count, int Current) _pages;
    private int _slide;

    /// <param name="deviceId">Id of the deck.</param>
    /// <param name="shape">Its grid and dials.</param>
    /// <param name="display">The display it reported last, or null.</param>
    /// <param name="orientations">Whether the client turns between portrait and landscape, as a phone does.
    /// A window on the computer does not, so its pages have one wallpaper.</param>
    public RemoteDeckLink(string deviceId, RemoteDeckShape shape, RemoteDisplay? display = null, bool orientations = true)
    {
        Display = display ?? RemoteDisplay.Default;
        DeviceId = deviceId;
        Shape = shape;
        Geometry = shape.Geometry with { HasOrientations = orientations };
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

    /// <summary>The user wants the next page (1) or the previous one (-1).</summary>
    public event Action<int> PageTurned;

    /// <summary>The client was touched while it showed a cover.</summary>
    public event Action Woken;

    /// <summary><see cref="Layered"/> changed, because another version of the client connected.</summary>
    public event Action LayersChanged;

    /// <summary><see cref="Display"/> or <see cref="IsLandscape"/> changed.</summary>
    public event Action DisplayChanged;

    public string DeviceId { get; }

    /// <summary>Whether the client draws wallpaper, keys and cover as separate layers. Stays as it is
    /// while the client is away.</summary>
    public bool Layered { get; private set; }

    public RemoteDisplay Display { get; private set; }

    /// <summary>Whether the client is held in landscape.</summary>
    public bool IsLandscape { get; private set; }

    public RemoteDeckShape Shape { get; }

    public Registry.DeviceGeometry Geometry { get; }

    public RemoteDeckScreen Screen { get; }

    /// <summary>Shows what was written to the screen and sends the keys that changed.</summary>
    /// <param name="slide">1 when the keys belong to the next page, -1 for the previous one, 0 to change
    /// them in place.</param>
    public void Show(int slide = 0)
    {
        lock (_gate)
        {
            Screen.Show();
            if (slide != 0)
                _slide = slide;
        }

        Wake();
    }

    /// <summary>Sets the wallpapers of a client with layers, also of one that connects later. They are
    /// only sent while they fit its display.</summary>
    public void SetWallpapers(RemoteWallpapers wallpapers)
    {
        lock (_gate)
            _wallpapers = wallpapers;
        Wake();
    }

    /// <summary>Sets what the page indicator shows. It is hidden with less than two pages.</summary>
    public void SetPages(int count, int current)
    {
        lock (_gate)
            _pages = count > 1 ? (count, Math.Clamp(current, 0, count - 1)) : default;
        Wake();
    }

    /// <summary>Whether a new frame would be sent soon. While it is false, making one is wasted work.</summary>
    public bool TakesFrame(FrameLayer layer)
    {
        lock (_gate)
            return _client is { Layered: true } client && client.Frames[(int)layer] == _frames[(int)layer].Version;
    }

    /// <summary>Shows a frame of moving content. A newer one replaces it while it waits, and the last one
    /// stays until <see cref="ClearFrame"/>, also for a client that connects later.</summary>
    /// <param name="layer">Where it is shown.</param>
    /// <param name="webp">The encoded frame.</param>
    public void SetFrame(FrameLayer layer, byte[] webp) => ChangeFrame(layer, webp);

    /// <summary>Removes the moving content of a layer.</summary>
    public void ClearFrame(FrameLayer layer) => ChangeFrame(layer, null);

    private void ChangeFrame(FrameLayer layer, byte[] webp)
    {
        lock (_gate)
        {
            FrameState frame = _frames[(int)layer];
            if (webp == null && frame.Webp == null)
                return;
            frame.Webp = webp;
            frame.Version++;
        }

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
    /// <param name="layered">Whether the client has the capability <c>layers</c>.</param>
    public void Connect(IRemoteDeckSession session, int? imageCache, bool layered = false)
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
            _client = new Client(session, Geometry.GridSlots, Shape.Dials, Math.Max(imageCache ?? MinImageCache, MinImageCache), layered);
            _slide = 0;
            if (Layered != layered)
            {
                Layered = layered;
                _input.Writer.TryWrite(() => LayersChanged?.Invoke());
            }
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
                default:
                    if (_client.Layered)
                        ReceiveLayered(_client, message);
                    break;
            }
        }
    }

    private void ReceiveLayered(Client client, RemoteDeckMessage message)
    {
        switch (message.Type)
        {
            case RemoteDeckMessageTypes.Screen when RemoteDisplay.From(message.Width, message.Height) is { } display:
                bool landscape = message.Width > message.Height;
                bool changed = display != Display || landscape != IsLandscape;
                Display = display;
                IsLandscape = landscape;
                client.HasScreen = true;
                if (changed)
                    _input.Writer.TryWrite(() => DisplayChanged?.Invoke());
                Wake();
                break;
            case RemoteDeckMessageTypes.Need when client.Wallpapers is { } wallpapers:
                foreach (string id in (message.Images ?? []).Take(2))
                {
                    if (FindWallpaper(wallpapers, id) is { } wallpaper)
                        SendWallpaper(client, wallpaper);
                }

                client.AwaitsNeed = false;
                Wake();
                break;
            case RemoteDeckMessageTypes.Frame when message.N == client.FrameSent:
                client.FrameAnswered = client.FrameSent;
                Wake();
                break;
            case RemoteDeckMessageTypes.Page when message.Turn is 1 or -1:
                int turn = message.Turn.Value;
                _input.Writer.TryWrite(() => PageTurned?.Invoke(turn));
                break;
            case RemoteDeckMessageTypes.Wake:
                _input.Writer.TryWrite(() => Woken?.Invoke());
                break;
        }
    }

    private static EncodedWallpaper FindWallpaper(RemoteWallpapers wallpapers, string text)
    {
        if (!ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong id))
            return null;
        return new[] { wallpapers.Portrait, wallpapers.Landscape }.FirstOrDefault(wallpaper => wallpaper?.Id == id);
    }

    private void SendWallpaper(Client client, EncodedWallpaper wallpaper)
    {
        if (!client.Transfers.Add(wallpaper.Id))
            return;

        for (int offset = 0; offset < wallpaper.Webp.Length; offset += WallpaperPieceBytes)
        {
            int length = Math.Min(WallpaperPieceBytes, wallpaper.Webp.Length - offset);
            bool last = offset + length == wallpaper.Webp.Length;
            client.Session.SendBinary(RemoteDeckProtocol.WriteWallpaper(wallpaper.Id, wallpaper.Webp, offset, length),
                SendLane.Wallpapers, last ? Finished : null);
        }

        void Finished()
        {
            lock (_gate)
                client.Transfers.Remove(wallpaper.Id);
            Wake();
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
        KeyImage[] shown;
        int slide;
        lock (_gate)
        {
            client = _client;
            if (client == null)
                return false;
            if (client.Layered)
                SendLayers(client);
            if (client.Sent - client.Answered >= MaxUnansweredBatches)
                return false;
            dialsSent = SendDials(client);
            shown = Screen.Shown;
            slide = client.Layered ? _slide : 0;
            _slide = 0;
        }

        int[] changed = [.. Enumerable.Range(0, shown.Length).Where(i => shown[i] != null && shown[i].Id != client.Keys[i])];
        if (changed.Length == 0 && slide == 0)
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
                    client.Session.SendBinary(RemoteDeckProtocol.WriteImage(image.Id, encoded));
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
                Keys = [.. changed.Select(i => new KeyImageRef(i, RemoteDeckProtocol.ImageId(shown[i].Id)))],
                Slide = slide == 0 ? null : slide
            });
            ForgetOldImages(client);
            return true;
        }
    }

    /// <summary>Sends the pages, frames and wallpapers that differ from what the client has.</summary>
    private void SendLayers(Client client)
    {
        if (client.Pages != _pages)
        {
            client.Pages = _pages;
            bool hidden = _pages.Count == 0;
            client.Session.Send(new RemoteDeckMessage
            {
                Type = RemoteDeckMessageTypes.Pages,
                Count = hidden ? null : _pages.Count,
                Current = hidden ? null : _pages.Current
            });
        }

        // The cover first, because it hides the other one.
        SendFrame(client, FrameLayer.Cover);
        SendFrame(client, FrameLayer.Background);

        if (_wallpapers is not { } wallpapers || !client.HasScreen || wallpapers.Display != Display ||
            client.AwaitsNeed || client.Transfers.Count > 0 ||
            // Also sent when there are none, because the client still shows the ones of its last connection.
            (client.Wallpapers is { } known && known.Portrait?.Id == wallpapers.Portrait?.Id && known.Landscape?.Id == wallpapers.Landscape?.Id))
        {
            return;
        }

        client.Wallpapers = wallpapers;
        client.AwaitsNeed = true;
        client.Session.Send(new RemoteDeckMessage
        {
            Type = RemoteDeckMessageTypes.Wallpaper,
            Portrait = wallpapers.Portrait is { } portrait ? RemoteDeckProtocol.ImageId(portrait.Id) : null,
            Landscape = wallpapers.Landscape is { } turned ? RemoteDeckProtocol.ImageId(turned.Id) : null
        });
    }

    private void SendFrame(Client client, FrameLayer layer)
    {
        FrameState frame = _frames[(int)layer];
        if (client.Frames[(int)layer] == frame.Version)
            return;

        if (frame.Webp == null)
        {
            // In the lane of the frames, so it does not overtake the last one. A client that never got a
            // frame has nothing to remove.
            if (client.Frames[(int)layer] != 0)
            {
                client.Session.Send(new RemoteDeckMessage
                {
                    Type = RemoteDeckMessageTypes.Clear,
                    Layer = RemoteDeckProtocol.LayerName(layer)
                }, SendLane.Frames);
            }
        }
        else if (client.FrameAnswered == client.FrameSent)
        {
            client.Session.SendBinary(RemoteDeckProtocol.WriteFrame(layer, ++client.FrameSent, frame.Webp), SendLane.Frames);
        }
        else
        {
            return;
        }

        client.Frames[(int)layer] = frame.Version;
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

    /// <summary>The newest frame of a layer, or none. The version changes with each of them.</summary>
    private sealed class FrameState
    {
        public byte[] Webp { get; set; }

        public long Version { get; set; }
    }

    /// <summary>What one connection has got so far. <see cref="Keys"/> and <see cref="Images"/> belong to
    /// the send loop, everything else is guarded by the gate.</summary>
    private sealed class Client(IRemoteDeckSession session, int keys, int dials, int imageCache, bool layered)
    {
        public bool Layered => layered;

        public IRemoteDeckSession Session => session;

        public int ImageCache => imageCache;

        public ulong?[] Keys { get; } = new ulong?[keys];

        public DialValue[] Dials { get; } = new DialValue[dials];

        /// <summary>The images the client keeps, with the batch that used them last.</summary>
        public Dictionary<ulong, long> Images { get; } = [];

        public long Sent { get; set; }

        public long Answered { get; set; }

        /// <summary>The client has told its size in this connection.</summary>
        public bool HasScreen { get; set; }

        public (int Count, int Current) Pages { get; set; }

        /// <summary>The version of the frame it got last, per layer. A new client has none.</summary>
        public long[] Frames { get; } = new long[2];

        public long FrameSent { get; set; }

        public long FrameAnswered { get; set; }

        /// <summary>The wallpapers that were announced last.</summary>
        public RemoteWallpapers Wallpapers { get; set; }

        /// <summary>The client still has to say which of them it needs.</summary>
        public bool AwaitsNeed { get; set; }

        /// <summary>The wallpapers that wait to be sent.</summary>
        public HashSet<ulong> Transfers { get; } = [];
    }
}
