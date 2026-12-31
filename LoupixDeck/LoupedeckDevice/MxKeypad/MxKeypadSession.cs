using System.Collections.Concurrent;
using SkiaSharp;

namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>
/// Drives one connected MX Creative Keypad from open to close: finds its features, takes over
/// the side buttons, keeps the display awake, sets the brightness, sends what changed on the
/// <see cref="MxKeypadScreen"/> and reports the keys.
///
/// Two threads do the work. One only reads: it turns key reports into presses and releases and
/// hands every other report to the second, which is the only one that writes. That one sends a
/// single request or image packet at a time and waits for its answer, because the keypad drops
/// what arrives while it is busy (Julusian hidpp.ts). Neither is the caller's thread, so drawing
/// and the UI never wait for the keypad.
///
/// It was written without a keypad, so it assumes as little as it can: an answer that does not
/// come is waited for a limited time and then done without, a report it does not know is
/// ignored, and only the loss of the device itself ends the session. It has since run on a
/// keypad under Windows. What it does for a keypad that refuses an image or does not answer
/// is still NOT VERIFIED ON HARDWARE.
/// </summary>
public sealed class MxKeypadSession : IDisposable
{
    private enum ItemKind
    {
        Report,
        Wake,
        Stop,
        Gone
    }

    private readonly record struct Item(
        ItemKind Kind,
        MxKeypadMessage Message = null,
        MxKeypadTransportException Error = null);

    private enum ImageResult
    {
        Shown,
        Busy,
        NoAnswer,
        Refused,
        TooLarge
    }

    private static readonly int[] QualitySteps = [0, 15, 30, 45, 60];

    private readonly IMxKeypadTransport _transport;
    private readonly MxKeypadScreen _screen;
    private readonly MxKeypadOptions _options;
    private readonly BlockingCollection<Item> _inbox = [];
    private readonly MxKeypadHeldKeys _lcdKeys = new();
    private readonly MxKeypadHeldKeys _sideButtons = new();
    private readonly HashSet<string> _logged = [];

    private Thread _reader;
    private Thread _worker;
    private volatile bool _stopping;
    private volatile bool _handingBack;
    private int _disposed;
    private int _wakeQueued;

    private volatile byte _keysIndex = MxKeypadProtocol.KnownKeysIndex;
    private byte _brightnessIndex;
    private byte _keepAliveIndex;
    private bool _keepAlive;
    private long _nextKeepAlive;

    private volatile int _brightnessWanted = -1;
    private int _brightnessSent = -1;
    private volatile bool _blankWanted;
    private bool _blankShown;
    private int _blankRetries;

    private bool _splitKeys;
    private bool _splitUntilClean;
    private int _busyRetries;
    private int _missingAnswers;
    private bool _blind;
    private long _nextImageAt;

    public MxKeypadSession(IMxKeypadTransport transport, MxKeypadScreen screen, MxKeypadOptions options = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _screen = screen ?? throw new ArgumentNullException(nameof(screen));
        _options = options ?? new MxKeypadOptions();
    }

    /// <summary>An LCD key went down (true) or came up. Slots count from 0 at the top left, row by row.</summary>
    public event Action<int, bool> KeyChanged;

    /// <summary>A side button went down (true) or came up: 0 is the left one, 1 the right one.</summary>
    public event Action<int, bool> SideButtonChanged;

    /// <summary>
    /// The keypad is gone. Raised once, after every held key was reported as released, and not
    /// when the session was closed with <see cref="Dispose"/>.
    /// </summary>
    public event Action<Exception> Lost;

    /// <summary>
    /// Opens the keypad and starts working. Returns as soon as it is open; finding the features
    /// and the first drawing happen on the session's own thread.
    /// </summary>
    /// <exception cref="MxKeypadTransportException">The keypad could not be opened.</exception>
    public void Open()
    {
        _transport.Open();

        _screen.Changed += Wake;
        _reader = new Thread(Read) { IsBackground = true, Name = "MxKeypad-Input" };
        _worker = new Thread(Work) { IsBackground = true, Name = "MxKeypad-Send" };
        _reader.Start();
        _worker.Start();
    }

    /// <summary>
    /// Sets the backlight in percent. 0 and below turn the keys black at the lowest brightness
    /// instead, because the keypad must never be sent 0 (see
    /// <see cref="MxKeypadProtocol.BuildSetBrightness"/>).
    /// </summary>
    public void SetBrightness(int percent)
    {
        _blankWanted = percent <= 0;
        _brightnessWanted = Math.Clamp(percent, 1, 100);
        Wake();
    }

    /// <summary>
    /// Hands the side buttons back to the firmware and closes the keypad. Waits a limited time
    /// for that, and does not raise <see cref="Lost"/>.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _stopping = true;
        _inbox.Add(new Item(ItemKind.Stop));

        Thread worker = _worker;
        Thread current = Thread.CurrentThread;
        if (worker != null && current != worker && current != _reader)
            worker.Join(_options.CloseTimeoutMs + 500);

        _screen.Changed -= Wake;
        try
        {
            _transport.Dispose();
        }
        catch
        {
            // Closing what is already closed or gone.
        }
    }

    private static long Now => Environment.TickCount64;

    private static void Log(string text) => Console.WriteLine($"[MxKeypad] {text}");

    private void LogOnce(string text)
    {
        if (_logged.Add(text))
            Log(text);
    }

    private void Wake()
    {
        if (!_stopping && Interlocked.Exchange(ref _wakeQueued, 1) == 0)
            _inbox.Add(new Item(ItemKind.Wake));
    }

    // ── Reading ──────────────────────────────────────────────────────────────────────────────

    private void Read()
    {
        MxKeypadTransportException gone = null;
        try
        {
            while (true)
            {
                if (!_transport.TryRead(250, out byte[] report))
                    continue;

                MxKeypadMessage message = MxKeypadProtocol.Parse(report, _keysIndex);
                switch (message)
                {
                    case MxKeypadMessage.LcdKeys keys:
                        // The keypad counts its keys from 1.
                        Raise(_lcdKeys.Update(keys.Held.Select(id => id - 1)), KeyChanged);
                        break;
                    case MxKeypadMessage.SideButtons buttons:
                        Raise(_sideButtons.Update(buttons.Held.Select(SideButtonIndex)), SideButtonChanged);
                        break;
                    case MxKeypadMessage.Unknown:
                        break;
                    default:
                        _inbox.Add(new Item(ItemKind.Report, message));
                        break;
                }
            }
        }
        catch (MxKeypadTransportException ex)
        {
            gone = ex;
        }
        catch (Exception ex)
        {
            gone = new MxKeypadTransportException(MxKeypadTransportError.Failed,
                $"Reading from the keypad failed: {ex.Message}", ex);
        }

        // Nobody will report these coming up any more.
        Raise(_lcdKeys.ReleaseAll(), KeyChanged);
        Raise(_sideButtons.ReleaseAll(), SideButtonChanged);

        _inbox.Add(new Item(ItemKind.Gone, Error: gone));
    }

    private static int SideButtonIndex(int controlId) => controlId == MxKeypadProtocol.LeftSideButton ? 0 : 1;

    private static void Raise(IReadOnlyList<MxKeypadKeyChange> changes, Action<int, bool> handler)
    {
        foreach (MxKeypadKeyChange change in changes)
        {
            try
            {
                handler?.Invoke(change.Id, change.Down);
            }
            catch (Exception ex)
            {
                // Whatever a key triggers must not end the reading of keys.
                Log($"A handler of key {change.Id} failed: {ex.Message}");
            }
        }
    }

    // ── Writing ──────────────────────────────────────────────────────────────────────────────

    private void Work()
    {
        Exception failure = null;
        try
        {
            Initialize();
            while (!_stopping)
                Step();
            _handingBack = true;
            FinishBlank();
            HandBack();
        }
        catch (MxKeypadTransportException ex)
        {
            if (!_stopping)
                failure = ex;
        }
        catch (Exception ex)
        {
            if (!_stopping)
                failure = ex;
            Log($"The driver stopped on an unexpected error: {ex}");
        }
        finally
        {
            _stopping = true;
            _screen.Changed -= Wake;
            try
            {
                _transport.Dispose();
            }
            catch
            {
                // Closing what is already gone.
            }

            // The reader ends once the transport is closed, and releases the held keys on its
            // way out. Wait for that, so the releases come before the loss is announced.
            _reader.Join(1000);
        }

        if (failure == null)
            return;

        try
        {
            Lost?.Invoke(failure);
        }
        catch (Exception ex)
        {
            Log($"A handler of the lost connection failed: {ex.Message}");
        }
    }

    private void Initialize()
    {
        _keysIndex = FindFeature(MxKeypadProtocol.KeysFeature, MxKeypadProtocol.KnownKeysIndex, "side buttons");
        _brightnessIndex = FindFeature(MxKeypadProtocol.BrightnessFeature, MxKeypadProtocol.KnownBrightnessIndex,
            "brightness");
        _keepAliveIndex = FindFeature(MxKeypadProtocol.KeepAliveFeature, MxKeypadProtocol.KnownKeepAliveIndex,
            "keep-alive");

        if (_keysIndex != 0)
        {
            Divert(MxKeypadProtocol.LeftSideButton, "left");
            Divert(MxKeypadProtocol.RightSideButton, "right");
        }

        _keepAlive = _keepAliveIndex != 0;
        if (_keepAlive)
            SendKeepAlive();

        // Whatever the keypad showed before, it does not show our keys now.
        _screen.Invalidate();
    }

    private void Step()
    {
        long now = Now;
        if (_keepAlive && now >= _nextKeepAlive)
        {
            SendKeepAlive();
            return;
        }

        if (ApplyBrightness() || ApplyBlank())
            return;

        long wait = 1000;
        if (!_blankShown && _screen.HasChanges)
        {
            if (now >= _nextImageAt)
            {
                DrawNext();
                return;
            }

            wait = _nextImageAt - now;
        }
        else
        {
            _splitUntilClean = false;
        }

        if (_keepAlive)
            wait = Math.Min(wait, _nextKeepAlive - now);

        Pump((int)Math.Clamp(wait, 1, 1000), null);
    }

    private byte FindFeature(ushort feature, byte known, string name)
    {
        MxKeypadMessage answer = Request(MxKeypadProtocol.BuildFeatureLookup(feature));
        switch (answer)
        {
            case MxKeypadMessage.HidppReply { Parameters.Length: > 0 } reply:
                byte index = reply.Parameters[0];
                if (index == 0)
                    Log($"The keypad reports no feature 0x{feature:x4}; going on without {name}.");
                else if (index != known)
                    Log($"Feature 0x{feature:x4} ({name}) is at index {index}; the references found it at {known}.");
                return index;
            case MxKeypadMessage.HidppError error:
                Log($"Looking up feature 0x{feature:x4} ({name}) was refused with error 0x{error.Code:x2}; " +
                    $"using the known index {known}.");
                return known;
            default:
                Log($"Looking up feature 0x{feature:x4} ({name}) got no answer; using the known index {known}.");
                return known;
        }
    }

    private void Divert(ushort controlId, string name)
    {
        MxKeypadMessage answer = Request(MxKeypadProtocol.BuildSetReporting(_keysIndex, controlId, divert: true));
        if (answer is MxKeypadMessage.HidppError error)
            Log($"The keypad refused to report its {name} side button (error 0x{error.Code:x2}).");
        else if (answer == null)
            Log($"The keypad did not answer the request to report its {name} side button.");
    }

    /// <summary>
    /// keydeck sends this every three seconds and redraws when the display reports itself
    /// active afterwards; mx-keypad and OpenLogi get by without it. A keypad that refuses it is
    /// left alone from then on.
    /// </summary>
    private void SendKeepAlive()
    {
        MxKeypadMessage answer = Request(MxKeypadProtocol.BuildKeepAlive(_keepAliveIndex, _options.KeepAliveMs));

        // Counted from the answer, or from giving up on it: a keypad that never answers must
        // not keep the driver waiting for it all the time and drawing nothing in between.
        _nextKeepAlive = Now + _options.KeepAliveIntervalMs;
        if (answer is MxKeypadMessage.HidppError error)
        {
            _keepAlive = false;
            Log($"The keypad refused the keep-alive (error 0x{error.Code:x2}); going on without it.");
        }
        else if (answer == null && !_stopping)
        {
            LogOnce("The keypad does not answer the keep-alive; it is still sent.");
        }
    }

    private bool ApplyBrightness()
    {
        int wanted = _brightnessWanted;
        if (wanted < 0 || wanted == _brightnessSent)
            return false;

        _brightnessSent = wanted;
        if (_brightnessIndex == 0)
            return false;

        MxKeypadMessage answer = Request(MxKeypadProtocol.BuildSetBrightness(_brightnessIndex, wanted));
        if (answer is MxKeypadMessage.HidppError error)
            Log($"The keypad refused the brightness {wanted} (error 0x{error.Code:x2}).");
        else if (answer == null && !_stopping)
            LogOnce("The keypad does not answer when its brightness is set.");
        return true;
    }

    /// <summary>Turns the whole panel black while the brightness is 0, and restores it afterwards.</summary>
    private bool ApplyBlank()
    {
        bool wanted = _blankWanted;
        if (wanted == _blankShown)
            return false;

        if (!wanted)
        {
            _blankShown = false;
            _screen.Invalidate();
            return true;
        }

        long wait = _nextImageAt - Now;
        if (wait > 0)
        {
            Pump((int)Math.Min(wait, 1000), null);
            return true;
        }

        using SKBitmap black = new(new SKImageInfo(MxKeypadProtocol.PanelSize, MxKeypadProtocol.PanelSize,
            SKColorType.Bgra8888, SKAlphaType.Opaque));
        black.Erase(SKColors.Black);
        ImageResult result = Send(SKRectI.Create(MxKeypadProtocol.PanelSize, MxKeypadProtocol.PanelSize), black);
        if ((result is ImageResult.Busy or ImageResult.NoAnswer) && (++_blankRetries <= _options.MaxBusyRetries))
        {
            _nextImageAt = Now + _options.BusyRetryDelayMs;
            return true;
        }

        _blankRetries = 0;
        _blankShown = true;
        return true;
    }

    private void DrawNext()
    {
        bool combine = _options.CombineKeys && !_splitKeys && !_splitUntilClean;
        using MxKeypadImage image = _screen.Next(combine);
        if (image == null)
            return;

        bool combined = image.Covers.Count > 1;
        switch (Send(image.Region, image.Pixels))
        {
            case ImageResult.Shown:
                _busyRetries = 0;
                _screen.Confirm(image);
                break;

            case ImageResult.TooLarge when combined:
                // Too much detail for one image of the allowed size: key by key until all are shown.
                _splitUntilClean = true;
                break;

            case ImageResult.Busy:
                _nextImageAt = Now + _options.BusyRetryDelayMs;
                if (++_busyRetries <= _options.MaxBusyRetries)
                    break;

                _busyRetries = 0;
                if (combined)
                {
                    _splitKeys = true;
                    Log("The keypad stays too busy for an image over several keys; sending every key on its own " +
                        "from now on.");
                }
                else
                {
                    Log($"The keypad stayed too busy for key {image.Covers.Keys.First() + 1}; giving up on it " +
                        "until it changes.");
                    _screen.Confirm(image);
                }

                break;

            case ImageResult.NoAnswer:
                // Stays waiting and is sent again; after a few of these images go without answers.
                break;

            default:
                if (combined)
                {
                    _splitKeys = true;
                    Log("The keypad does not take an image over several keys; sending every key on its own from " +
                        "now on.");
                }
                else
                {
                    Log($"The keypad does not take the image of key {image.Covers.Keys.First() + 1}; giving up " +
                        "on it until it changes.");
                    _screen.Confirm(image);
                }

                break;
        }
    }

    /// <summary>Encodes a part of the panel as JPEG and sends it, one packet after the answer to the one before.</summary>
    private ImageResult Send(SKRectI region, SKBitmap pixels)
    {
        byte[] jpeg = Encode(pixels);
        if (jpeg == null)
            return ImageResult.TooLarge;

        byte[][] packets = MxKeypadProtocol.BuildImagePackets(region.Left, region.Top, region.Width, region.Height,
            jpeg);
        _nextImageAt = Now + _options.ImageIntervalMs;

        for (int i = 0; i < packets.Length; i++)
        {
            _transport.Write(packets[i]);
            if (_blind)
                continue;

            int number = i + 1;
            MxKeypadMessage answer = Pump(_options.ImageAnswerTimeoutMs, m =>
                m is MxKeypadMessage.ImageAck ack && ack.Packet == number
                || m is MxKeypadMessage.HidppError { FeatureIndex: MxKeypadProtocol.DisplayIndex });

            switch (answer)
            {
                case null:
                    if (_stopping)
                        return ImageResult.NoAnswer;

                    if (++_missingAnswers >= _options.MaxMissingAnswers)
                    {
                        _blind = true;
                        Log("The keypad does not answer image packets; images are sent without waiting for an " +
                            "answer from now on.");
                    }

                    return ImageResult.NoAnswer;

                case MxKeypadMessage.HidppError error:
                    _missingAnswers = 0;
                    LogOnce($"The keypad refused an image packet with error 0x{error.Code:x2}.");
                    return ImageResult.Refused;

                case MxKeypadMessage.ImageAck { IsBusy: true }:
                    _missingAnswers = 0;
                    return ImageResult.Busy;

                case MxKeypadMessage.ImageAck { IsOk: false } ack:
                    _missingAnswers = 0;
                    LogOnce($"The keypad answered an image packet with the unknown status 0x{ack.Status:x2}.");
                    return ImageResult.Refused;

                default:
                    _missingAnswers = 0;
                    break;
            }
        }

        return ImageResult.Shown;
    }

    /// <summary>The pixels as JPEG, at the best quality that fits the keypad's limit; null when none does.</summary>
    private byte[] Encode(SKBitmap pixels)
    {
        foreach (int step in QualitySteps)
        {
            int quality = _options.JpegQuality - step;
            if (quality < 20)
                break;

            using SKData data = pixels.Encode(SKEncodedImageFormat.Jpeg, quality);
            if (data != null && data.Size > 0 && data.Size <= MxKeypadProtocol.MaxImageBytes)
                return data.ToArray();
        }

        return null;
    }

    /// <summary>Sends a request and waits for its answer or its refusal; null when neither came in time.</summary>
    private MxKeypadMessage Request(byte[] request, int timeoutMs = 0)
    {
        byte index = request[2];
        int function = request[3] >> 4;

        _transport.Write(request);
        return Pump(timeoutMs > 0 ? timeoutMs : _options.RequestTimeoutMs, m =>
            m is MxKeypadMessage.HidppReply reply && reply.FeatureIndex == index && reply.Function == function
            || m is MxKeypadMessage.HidppError error && error.FeatureIndex == index && error.Function == function);
    }

    /// <summary>
    /// Takes reports from the reader until one is <paramref name="wanted"/> or the time is up.
    /// Without a wanted report it returns after the first thing that happened.
    /// </summary>
    /// <exception cref="MxKeypadTransportException">The keypad is gone.</exception>
    private MxKeypadMessage Pump(int timeoutMs, Func<MxKeypadMessage, bool> wanted)
    {
        long deadline = Now + Math.Max(0, timeoutMs);
        while (true)
        {
            int remaining = (int)Math.Max(0, deadline - Now);
            if (!_inbox.TryTake(out Item item, remaining))
                return null;

            switch (item.Kind)
            {
                case ItemKind.Gone:
                    throw item.Error ?? new MxKeypadTransportException(MxKeypadTransportError.Lost,
                        "The keypad is gone.");

                case ItemKind.Stop:
                    if (_handingBack)
                        continue;
                    return null;

                case ItemKind.Wake:
                    Volatile.Write(ref _wakeQueued, 0);
                    if (wanted == null)
                        return null;
                    continue;

                default:
                    if (wanted != null && wanted(item.Message))
                        return item.Message;

                    Handle(item.Message);
                    if (wanted == null)
                        return null;
                    continue;
            }
        }
    }

    /// <summary>What arrives without having been asked for, or too late.</summary>
    private void Handle(MxKeypadMessage message)
    {
        switch (message)
        {
            case MxKeypadMessage.DisplayState { State: MxKeypadProtocol.DisplayStateActive }:
                // keydeck: what was sent before the display became active is not visible, even
                // though the keypad confirmed it.
                _screen.Invalidate();
                break;

            case MxKeypadMessage.ImageAck when _blind:
                _blind = false;
                _missingAnswers = 0;
                Log("The keypad answers image packets again.");
                break;
        }
    }

    /// <summary>
    /// The application turns the brightness to 0 right before it closes the device. That must
    /// still reach the keypad, or it keeps showing the last page.
    /// </summary>
    private void FinishBlank()
    {
        if (!_blankWanted)
            return;

        ApplyBrightness();
        for (int i = 0; i < 4 && !_blankShown; i++)
            ApplyBlank();
    }

    private void HandBack()
    {
        if (_keysIndex == 0)
            return;

        int timeout = Math.Max(50, _options.CloseTimeoutMs / 4);
        Request(MxKeypadProtocol.BuildSetReporting(_keysIndex, MxKeypadProtocol.LeftSideButton, divert: false), timeout);
        Request(MxKeypadProtocol.BuildSetReporting(_keysIndex, MxKeypadProtocol.RightSideButton, divert: false), timeout);
    }
}
