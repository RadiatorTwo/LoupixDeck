using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.IO.Hashing;
using System.Threading.Channels;
using Avalonia.Media;
using LoupixDeck.LoupedeckDevice.Serial;
using LoupixDeck.LoupedeckDevice.Virtual;
using LoupixDeck.Models;
using LoupixDeck.Registry;
using LoupixDeck.Utils;
using SkiaSharp;

namespace LoupixDeck.LoupedeckDevice.Device;

/// <summary>
/// Base class for Loupedeck devices.
/// Contains all functionalities (connection, sending/receiving, button, rotation, and touch events, drawing, etc.).
/// </summary>
public class LoupedeckDevice
{
    /// <summary>
    /// Pixel geometry and capabilities of this device model. Every key- and panel-sized
    /// drawing operation reads its dimensions from here instead of a constant, so a device
    /// with a different tile or panel size renders pixel-exact without any scaling step.
    /// Base is the Loupedeck family's 90px key on a 480x270 panel; subclasses override.
    /// </summary>
    public virtual DeviceGeometry Geometry => DeviceGeometry.Default;

    /// <summary>
    /// Where this device's keys sit on its panel. Defaults to the model's measured layout
    /// and is replaced by the user's own measurement when their config carries one — the
    /// controller pushes it here on load and whenever it changes, so this stays the one
    /// place the draw path asks.
    /// </summary>
    public KeyGridCalibration KeyCalibration
    {
        get => field ?? Geometry.DefaultKeyCalibration;
        set;
    }

    /// <summary>
    /// The touch button a finger is holding down while press feedback is on (issue #627), or
    /// null. <see cref="DrawTouchButton"/> draws that button shrunk, so a re-render during the
    /// hold (a toggle changing state) keeps the pressed look. Bitmaps drawn through
    /// <see cref="DrawTouchSlot"/> (folder overlays, plugins) are never shrunk.
    /// </summary>
    public TouchButton PressedButton { get; set; }

    /// <summary>
    /// <paramref name="touchButton"/> drawn in its pressed look at this device's key size
    /// (issue #627). The caller owns the result.
    /// </summary>
    public SKBitmap RenderPressedKey(TouchButton touchButton, LoupedeckConfig config) =>
        BitmapHelper.RenderPressedTouchButton(touchButton, config, KeySize, KeySize,
            GetWallpaperKeyRect(touchButton.Index));

    /// <summary>
    /// Edge length of one centre-grid touch key in device pixels — the calibrated size, so
    /// every renderer that sizes a tile from it produces pixels the panel takes unscaled.
    /// </summary>
    public int KeySize => KeyCalibration.KeySize;

    /// <summary>
    /// The rectangle key <paramref name="index"/> occupies in the "center" framebuffer.
    /// The single source of truth for key positions: with a gapped grid the old
    /// <c>index % Columns * KeySize</c> is simply wrong, and it was spelled out in half a
    /// dozen places.
    /// </summary>
    /// <remarks>
    /// The x origin is <see cref="GridOriginX"/> — <c>VisibleX[0]</c> on a unified panel
    /// buffer, 0 on the CT whose "center" is a grid-only buffer. The y origin is 0 on every
    /// device, including those whose <c>VisibleY[0]</c> is not (the Live S bezel inset is
    /// horizontal only as far as the framebuffer is concerned).
    /// </remarks>
    public SKRectI GetKeyRect(int index) => KeyRectFrom(index, GridOriginX, 0);

    /// <summary>
    /// Where the side-strip touch slot <paramref name="index"/> sits in the "center" buffer, or
    /// null when the index is no side strip on this device. Only devices with
    /// <see cref="HasSideStrips"/> return one.
    /// </summary>
    public virtual SKRectI? GetSideStripRect(int index) => null;

    /// <summary>
    /// Centre of key <paramref name="index"/> in touch coordinates, which are panel-wide
    /// and therefore measured from <c>VisibleX/VisibleY</c> rather than from the
    /// framebuffer origin.
    /// </summary>
    public SKPointI GetKeyTouchCenter(int index)
    {
        int xBase = VisibleX is { Length: > 0 } ? VisibleX[0] : 0;
        int yBase = VisibleY is { Length: > 0 } ? VisibleY[0] : 0;
        SKRectI rect = KeyRectFrom(index, xBase, yBase);
        return new SKPointI(rect.MidX, rect.MidY);
    }

    /// <summary>
    /// The rectangle key <paramref name="index"/> samples from a panel-wide wallpaper. Same
    /// grid, different origin: the wallpaper spans the whole panel, so the grid sits at
    /// <see cref="WallpaperGridXOffset"/> in it rather than at the framebuffer's origin
    /// (they differ on the CT, whose "center" is a grid-only buffer).
    /// </summary>
    public SKRectI GetWallpaperKeyRect(int index) => KeyRectFrom(index, WallpaperGridXOffset, 0);

    /// <summary>
    /// Size of the bitmap that covers the whole key grid, as
    /// <see cref="DrawCenterGridRegion"/> expects it: the union of every key rectangle,
    /// measured from the grid origin and clipped to the "center" buffer. On a gapless grid
    /// this is the familiar <c>Columns * KeySize</c>; on a gapped one the outer keys can
    /// hang over the edge of the glass, and the part that hangs over is not part of the
    /// region — it is the same clip the per-key path applies.
    /// </summary>
    public SKSizeI GetGridRegionSize()
    {
        SKRectI last = GetKeyRect((Columns * Rows) - 1);
        int originX = GridOriginX;

        int width = last.Right - originX;
        int height = last.Bottom;

        if (Displays != null && Displays.TryGetValue("center", out DisplayInfo center))
        {
            width = Math.Min(width, center.Width - originX);
            height = Math.Min(height, center.Height);
        }

        // A grid whose first key starts left of / above the origin is clipped there: the
        // region begins at the origin rather than growing to include the overhang.
        return new SKSizeI(Math.Max(0, width), Math.Max(0, height));
    }

    /// <summary>
    /// Key <paramref name="index"/>'s rectangle within the grid-region bitmap
    /// <see cref="GetGridRegionSize"/> describes — the same rectangle as
    /// <see cref="GetKeyRect"/>, shifted to that bitmap's own origin.
    /// </summary>
    public SKRectI GetKeyRectInGridRegion(int index)
    {
        SKRectI rect = GetKeyRect(index);
        rect.Offset(-GridOriginX, 0);
        return rect;
    }

    private SKRectI KeyRectFrom(int index, int xBase, int yBase)
    {
        int columns = Columns > 0 ? Columns : 1;
        KeyGridCalibration calibration = KeyCalibration;
        (int x, int y) = calibration.GetKeyOrigin(index % columns, index / columns);
        return SKRectI.Create(xBase + x, yBase + y, calibration.KeySize, calibration.KeySize);
    }

    /// <summary>
    /// Bits per channel the panel actually resolves, which is not always what the RGB565
    /// wire format encodes. Drives the dither target grid in
    /// <see cref="ConvertSKBitmapToRaw16BppUnsafe"/>. Base is the full RGB565 depth, which
    /// the Loupedeck Live S was measured to resolve; devices that resolve less override.
    /// </summary>
    public virtual (int Red, int Green, int Blue) PanelChannelBits => (5, 6, 5);

    /// <summary>
    /// Applies ordered dithering when downsampling to the panel's framebuffer, turning the
    /// hard steps of a gradient into a pattern the eye averages back into intermediate tones.
    /// Colours already sitting on the panel grid are unaffected.
    ///
    /// Driven by <see cref="Models.LoupedeckConfig.DitheringEnabled"/>: the controller applies it
    /// on start-up and whenever the setting changes. Defaults to off, matching that setting's
    /// default, so a device that draws before any config has been applied behaves as it always did.
    /// </summary>
    public bool DitherFramebuffer
    {
        get;
        set
        {
            if (field == value) return;
            field = value;

            // The regions DrawCanvasRegionIfChanged remembers hold the source pixels, not what the
            // panel shows: the same pixels convert differently now, so none of them may be skipped
            // as already shown. Without this a strip or the wheel kept its old dithering.
            lock (_writtenRegions)
                _writtenRegions.Clear();
        }
    }

    private byte[] _ditherLutRed;
    private byte[] _ditherLutGreen;
    private byte[] _ditherLutBlue;

    private ISerialConnection _connection;

    /// <summary>
    /// Serializes every connect attempt. Without it the auto-reconnect loop and an explicit
    /// <see cref="Reconnect"/> (Settings button / system resume, issue #195) can open the
    /// port at the same time — the second one fails with "port already open" and drops the
    /// working connection object.
    /// </summary>
    private readonly Lock _connectGate = new();

    private byte _transactionId;

    private readonly record struct QueueItem(
        Constants.Command Command,
        byte[] Data,
        int Offset,
        int Length,
        TaskCompletionSource<byte[]> Completion,
        bool ExpectResponse,
        CancellationTokenSource TimeoutCts,
        bool ReturnDataToPool,
        bool HasReservedWsPrefix);

    private readonly Channel<QueueItem> _sendChannel = Channel.CreateUnbounded<QueueItem>();

    // Reused after TryReset(). A cancelled CTS (real or DRAW timeout) cannot be reset and is disposed.
    private static readonly ConcurrentBag<CancellationTokenSource> TimeoutCtsPool = [];
    private static readonly CancellationTokenSource FireAndForgetCts = new();
    private bool _queueWorkerStarted;
    private volatile bool _suppressAutoReconnect;

    // Set by Close() and never cleared. _suppressAutoReconnect is not enough on its own:
    // Reconnect() clears it, so a resume handler still holding a detached device used to
    // bring it back, and its reconnect loop then held the port against the instance hot-plug
    // attached in its place (#536).
    private volatile bool _closed;

    private static int _lastInstanceId;

    /// <summary>
    /// True when the device shows press feedback and page transitions by itself. The host then sends
    /// neither the colour flash nor the pressed look of a key, and changes pages without a slide.
    /// </summary>
    public virtual bool RendersOwnEffects => false;

    /// <summary>True when the device shows labels and values of its dials by itself and wants to be told
    /// about them through <see cref="SetDials"/>.</summary>
    public virtual bool ShowsDialValues => false;

    /// <summary>What a display shows where nothing is drawn: black, or transparent for a device that has
    /// its background behind the keys.</summary>
    public virtual SKColor BlankColor => SKColors.Black;

    /// <summary>Tells the device what its dials show. Does nothing on one that does not show it.</summary>
    public virtual void SetDials(IReadOnlyList<Services.RemoteDeck.DialValue> dials)
    {
    }

    /// <summary>
    /// Numbers each instance in the log. A replacement attached by hot-plug has the same port
    /// and device key as the instance it replaces, so without this their lines cannot be told
    /// apart (#536).
    /// </summary>
    public int InstanceId { get; } = Interlocked.Increment(ref _lastInstanceId);

    // 0 = no reconnect pending, 1 = one scheduled. Guards against spawning
    // parallel reconnect chains: the Disconnected event can fire more than once
    // for a single failed connection (the Send() error path fires it, then the
    // following Close() fires it again).
    private int _reconnectPending;

    // See GridRegionWriteCount.
    private long _gridRegionWrites;

    // Regions written through DrawCanvasRegionIfChanged (#462): the pixel hash last sent to
    // each, keyed by display and rectangle. Any write overlapping a region drops its entry and a
    // (re)connect drops them all, so an entry only exists while the panel still shows exactly
    // those pixels. Guarded by its own lock; _canvasWrites counts every canvas write.
    private readonly Dictionary<(string Id, SKRectI Rect), ulong> _writtenRegions = new();
    private long _canvasWrites;

    // Accessed concurrently from the send-queue worker thread (insert) and the
    // serial read thread (lookup/remove). Plain Dictionary corrupts under that
    // race ("non-concurrent collection" / "Index was outside the bounds of the
    // array"), so these must be concurrent collections.
    private readonly ConcurrentDictionary<byte, TaskCompletionSource<byte[]>> _pendingTransactions = new();
    private readonly ConcurrentDictionary<byte, CancellationTokenSource> _pendingTimeouts = new();
    private readonly Dictionary<byte, TouchInfo> _touches = new();

    private int ReconnectInterval { get; set; }
    public string Host { get; set; }
    private string Path { get; set; }
    private int Baudrate { get; set; }

    protected FrozenDictionary<string, DisplayInfo> Displays { get; init; } =
        FrozenDictionary<string, DisplayInfo>.Empty;
    public int[] Buttons { get; set; }
    public int Columns { get; protected init; }
    public int Rows { get; protected init; }
    protected int[] VisibleX { get; init; }
    protected int[] VisibleY { get; init; }
    public string Type { get; set; }
    public string ProductId { get; set; }

    /// <summary>
    /// USB vendor id of this device kind, as a four-digit hex string. Set alongside
    /// <see cref="ProductId"/> by each subclass; together they let a reconnect find the
    /// unit again after the OS has moved it to a different port.
    /// </summary>
    public string VendorId { get; set; }

    /// <summary>Number of rotary encoders (knobs) the device exposes. Subclasses must set this.</summary>
    public int RotaryCount { get; protected init; }

    /// <summary>
    /// True when the device has the two narrow side display strips next to the dial
    /// columns (Razer Stream Controller). Gates side-strip-only behaviour — independent
    /// left/right rotary paging, swipe-to-page, full-height strip rendering — so devices
    /// without strips (Live S) are untouched. Base returns false; Razer overrides.
    /// </summary>
    public virtual bool HasSideStrips => false;

    /// <summary>
    /// True when the device has a centre wheel with its own round touchscreen (Loupedeck CT).
    /// Gates the wheel pipeline — rotary index <see cref="WheelRotaryIndex"/>, the
    /// <see cref="OnWheelTouch"/> press gesture and <see cref="DrawWheelScreen"/>. Base returns false.
    /// </summary>
    public virtual bool HasWheel => false;

    /// <summary>Global rotary index the centre wheel reports as, slotted after the six side dials.</summary>
    public const int WheelRotaryIndex = 6;

    /// <summary>Edge length of the wheel's square screen in pixels; 0 when there is none.</summary>
    public virtual int WheelScreenSize => 0;

    /// <summary>
    /// Pushes a full-screen bitmap (<see cref="WheelScreenSize"/> square) to the wheel's
    /// screen. A no-op on devices without one.
    /// </summary>
    public virtual Task DrawWheelScreen(SKBitmap bitmap, bool refresh = true) => Task.CompletedTask;

    /// <summary>
    /// Maps a raw BUTTON_PRESS byte to a centre-grid slot on devices whose grid is physical
    /// keys instead of a touchscreen. Base never matches, so every other device resolves its
    /// button bytes through <see cref="Constants.Buttons"/> exactly as before.
    /// </summary>
    protected virtual bool TryGetPhysicalKeySlot(byte raw, out int slot)
    {
        slot = -1;
        return false;
    }

    /// <summary>The serial port this device is driven over; it can change on re-enumeration.</summary>
    protected string SerialPath => Path;

    /// <summary>Called from <see cref="Close"/> so a device can release what it opened beside the serial port.</summary>
    protected virtual void OnClosed()
    {
    }

    /// <summary>
    /// X-offset (in panel/wallpaper pixels) at which the centre touch grid starts on
    /// the unified panel. Devices with side strips reserve the leftmost strip width
    /// (Razer: 60), so the page wallpaper maps to its true panel position and stays
    /// continuous with the strips across the bezel.
    /// </summary>
    /// <remarks>
    /// This is the grid's position on the panel, and that is <c>VisibleX[0]</c> on every
    /// model — including the ones whose inset is a bezel rather than a side strip
    /// (Live S: 15). It is not the same number as <see cref="GridOriginX"/>, which is
    /// framebuffer space and 0 on the CT, but it comes from the same measurement, so it must
    /// not fall back to a literal 0: an inset grid would then have its wallpaper cutouts
    /// sampled — and its keys composited onto a video wallpaper — off by that inset.
    /// </remarks>
    public virtual int WallpaperGridXOffset => VisibleX is { Length: > 0 } ? VisibleX[0] : 0;

    /// <summary>
    /// X-origin of the centre touch grid inside the "center" framebuffer. Devices with a
    /// unified panel buffer place the grid at <c>VisibleX[0]</c> (Razer: 60, Live S: 15,
    /// Stream Controller X: 0); the CT, whose "center" is a dedicated grid-only buffer,
    /// overrides this to 0. Mirrors the origin <see cref="DrawTouchSlotsAtomic"/> and
    /// <see cref="DrawCenterGridRegion"/> compute inline; named here so diagnostics can draw
    /// against the same one. Framebuffer space only — touch coordinates use VisibleX directly.
    /// </summary>
    public virtual int GridOriginX => VisibleX is { Length: > 0 } ? VisibleX[0] : 0;

    /// <summary>
    /// Counts the writes that may have changed the key grid on the glass: every framebuffer
    /// write to "center" that overlaps the grid region, plus every (re)connect, after which
    /// the panel no longer shows what was drawn before. A caller that remembers the count
    /// right after its own write knows the grid still shows that write as long as the count
    /// has not moved, and can skip sending identical pixels again (#440).
    /// </summary>
    public long GridRegionWriteCount => Interlocked.Read(ref _gridRegionWrites);

    /// <summary>
    /// Largest RGB565 payload the panel accepts in a single FRAMEBUFF write, or 0 for no
    /// limit. A device that has one does not report the failure: it acknowledges the write
    /// like any other and then shows nothing, so an oversized frame is indistinguishable
    /// from a working one until someone looks at the glass. <see cref="DrawCanvas"/> splits
    /// anything larger into horizontal bands and refreshes once at the end.
    /// </summary>
    public virtual int MaxFramebufferPayloadBytes => 0;

    /// <summary>
    /// Returns the touch slot that physically sits next to the rotary at
    /// <paramref name="rotaryIndex"/>, or -1 when the device has no such
    /// neighbour. Plugins use this for transient feedback overlays (e.g. a
    /// volume read-out flashed on the slot beside the rotary the user just
    /// turned). Subclasses override per device geometry; the base returns -1.
    /// </summary>
    public virtual int GetTouchSlotForRotary(int rotaryIndex) => -1;

    /// <summary>
    /// Number of addressable touch buttons. Defaults to Columns*Rows; devices with
    /// extra non-grid touch slots (e.g. Razer side panels) override this in their ctor.
    /// </summary>
    public int TouchButtonCount { get; protected init; }

    public event EventHandler<ConnectionEventArgs> OnConnect;
    public event EventHandler<ConnectionEventArgs> OnDisconnect;
    public event EventHandler<ButtonEventArgs> OnButton; // "down" or "up"
    public event EventHandler<RotateEventArgs> OnRotate;
    public event EventHandler<TouchEventArgs> OnTouch;

    /// <summary>
    /// Fired for touches on the Loupedeck CT's centre wheel screen (command bytes
    /// WHEEL_TOUCH/WHEEL_TOUCH_END, confirmed via hardware trace) — kept separate
    /// from <see cref="OnTouch"/> because the wheel's coordinate space (0-240) and
    /// touch-id namespace are independent of the main grid's, and the wheel has no
    /// dedicated "click" signal: a press shows up as a tight cluster of touch
    /// start/end events near the screen's centre, which a consumer can detect from
    /// this event's coordinates rather than from a button code.
    /// </summary>
    public event EventHandler<TouchEventArgs> OnWheelTouch;

    /// <summary>
    /// Fired when a vertical swipe is detected on a side strip. Only devices with
    /// <see cref="HasSideStrips"/> raise this; consumers page the matching dial column.
    /// </summary>
    public event EventHandler<SwipeEventArgs> OnSwipe;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoupedeckDevice"/> class.
    /// </summary>
    /// <param name="host">Host name or IP (if applicable).</param>
    /// <param name="path">Device path (e.g. serial port).</param>
    /// <param name="baudrate">Device Connection Baudrate</param>
    /// <param name="autoConnect">If true, attempts to connect automatically.</param>
    /// <param name="reconnectInterval">Interval (ms) to wait before reconnecting.</param>
    protected LoupedeckDevice(string host = null, string path = null, int baudrate = 0, bool autoConnect = true,
        int reconnectInterval = Constants.DefaultReconnectInterval)
    {
        Host = host;
        Path = path;
        ReconnectInterval = reconnectInterval;
        // 0 means "not configured" — the caller normally passes the model's rate from the
        // device registry, so this fallback only covers a device constructed outside that
        // path. It used to be a literal 115200, which no entry in the registry states.
        Baudrate = baudrate > 0 ? baudrate : Constants.DefaultBaudrate;
        Console.WriteLine($"[Device] #{InstanceId} created for '{Path}'.");
        if (autoConnect)
        {
            ConnectBlind();
        }
    }

    /// <summary>
    /// Attempts to connect without throwing exceptions; errors are reported via the Disconnect event.
    /// </summary>
    protected void ConnectBlind()
    {
        lock (_connectGate)
        {
            if (_closed) return;

            // Another attempt won the race and is already connected.
            if (_connection is { IsReady: true }) return;

            try
            {
                Connect();
            }
            catch
            {
                // Errors are reported in the Disconnect event
            }

            // Closed while the open was in progress: let go of the port rather than keep it
            // from whichever instance replaces this one.
            if (_closed)
            {
                Console.WriteLine($"[Device] #{InstanceId} '{Path}' was closed while connecting; releasing the port.");
                try { _connection?.Close(); }
                catch { /* best effort */ }
            }
        }
    }

    /// <summary>Reports a reconnect turned away because the device is closed (#536).</summary>
    private void LogIgnoredReconnect() =>
        Console.WriteLine($"[Device] #{InstanceId} '{Path}' reconnect ignored: the device is closed.");

    /// <summary>
    /// The connection of a device that is not reached through a serial port, or null. Called for every
    /// connect attempt.
    /// </summary>
    protected virtual ISerialConnection CreateConnection() => null;

    /// <summary>
    /// Connects to the device, either via the specified path or by discovering available devices.
    /// </summary>
    private void Connect()
    {
        ISerialConnection own = CreateConnection();
        bool isVirtual = VirtualDevice.IsVirtualPort(Path);
        if (own == null && !isVirtual)
            RefreshPathIfMissing();

        if (own != null)
        {
            _connection = own;
        }
        else if (isVirtual)
        {
            // No hardware: the virtual transport acknowledges and mirrors what would be sent.
            VirtualState ??= new VirtualDeviceState(() => Displays);
            _connection = new VirtualSerialConnection(Path, VirtualState);
        }
        else if (!string.IsNullOrEmpty(Path))
        {
            _connection = new SerialConnection(Path, Baudrate);
        }
        else
        {
            if (!string.IsNullOrEmpty(Path) && Baudrate > 0)
            {
                _connection = new SerialConnection(Path, Baudrate);
            }
            else
            {
                OnDisconnect?.Invoke(this, new ConnectionEventArgs("N/A", new Exception("Device path is null")));
                return;
            }

            if (_connection == null)
            {
                OnDisconnect?.Invoke(this, new ConnectionEventArgs("N/A", new Exception("No device found")));
                return;
            }
        }

        _connection.Connected += (_, e) =>
        {
            Interlocked.Increment(ref _gridRegionWrites);
            ForgetWrittenRegions(null, default);
            OnConnect?.Invoke(this, e);
        };
        _connection.MessageReceived += (_, e) => OnReceive(e.Data);
        _connection.Disconnected += (_, e) =>
        {
            OnDisconnect?.Invoke(this, e);
            if (_suppressAutoReconnect) return;
            ScheduleReconnect();
        };

        _connection.Connect();

        StartQueueWorker();
    }

    /// <summary>
    /// Re-resolves <see cref="Path"/> when the configured port is no longer there.
    ///
    /// <see cref="Path"/> is fixed for the lifetime of the instance, and the richer
    /// serial-aware re-detection only runs once, in the controller's Initialize. A device
    /// that re-enumerates while the app is up therefore keeps being reconnected to the port
    /// it used to have — and if the OS hands it a different COM/ttyACM number, every later
    /// attempt fails with "Could not find file 'COM4'" until the app is restarted.
    ///
    /// Deliberately narrow: it only acts when the configured port is absent AND exactly one
    /// connected device matches this device kind's VID/PID, so two identical units cannot
    /// steal each other's port. Anything else leaves <see cref="Path"/> alone and the
    /// connect attempt proceeds — and fails — exactly as it did before.
    /// </summary>
    private void RefreshPathIfMissing()
    {
        if (string.IsNullOrEmpty(Path) || string.IsNullOrEmpty(VendorId) || string.IsNullOrEmpty(ProductId))
            return;

        try
        {
            // Platform-split on purpose: GetPortNames() is the right question on Windows,
            // but on Linux it does not enumerate the /dev/ttyACM* nodes these devices use,
            // so it would report every healthy port as missing and send us scanning (one
            // udevadm process per candidate) on every single connect.
            bool portPresent = OperatingSystem.IsWindows()
                ? System.IO.Ports.SerialPort.GetPortNames().Contains(Path, StringComparer.OrdinalIgnoreCase)
                : File.Exists(Path);

            if (portPresent)
                return;

            List<SerialDeviceHelper.SerialDeviceInfo> candidates =
                SerialDeviceHelper.ListSerialUsbDevices()
                    .Where(d =>
                        !string.IsNullOrEmpty(d.DevNode) &&
                        string.Equals(d.Vid, VendorId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(d.Pid, ProductId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

            if (candidates.Count != 1 ||
                string.Equals(candidates[0].DevNode, Path, StringComparison.OrdinalIgnoreCase))
                return;

            Console.WriteLine($"[Serial] '{Path}' is gone; {VendorId}:{ProductId} is now on '{candidates[0].DevNode}'.");
            Path = candidates[0].DevNode;
        }
        catch (Exception ex)
        {
            // Best effort — a failed scan must not stop the connect attempt itself.
            Console.WriteLine($"[Serial] Port re-resolution failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Schedules a single auto-reconnect attempt on a fresh background thread.
    /// Crucially this does NOT retry inline: the Disconnected event is raised
    /// synchronously from inside <see cref="SerialConnection.Connect"/>'s failure
    /// path, so retrying on the firing thread would recurse (Connect → fail →
    /// Disconnected → ConnectBlind → Connect → …) ~3 s per level and never return.
    /// On the very first connect that recursion never lets the ctor finish, so
    /// DeviceService.StartDevice blocks forever on _deviceCreatedEvent and the app
    /// hangs at the splash with an empty log (issue #146). Off-loading to its own
    /// thread lets the initial Connect() return and turns reconnect into a flat,
    /// throttled loop (each attempt spawns the next, then dies — stack stays shallow).
    /// </summary>
    private void ScheduleReconnect()
    {
        // Only ever one reconnect attempt in flight at a time.
        if (Interlocked.CompareExchange(ref _reconnectPending, 1, 0) != 0)
            return;

        Thread thread = new(() =>
        {
            try
            {
                Thread.Sleep(ReconnectInterval);
            }
            finally
            {
                // Release the slot before retrying so the next failure (raised
                // synchronously from within ConnectBlind below) can schedule the
                // following attempt instead of being silently dropped.
                Interlocked.Exchange(ref _reconnectPending, 0);
            }

            if (_suppressAutoReconnect) return;
            ConnectBlind();
        })
        {
            IsBackground = true,
            Name = "LoupedeckReconnect"
        };
        thread.Start();
    }

    /// <summary>
    /// Starts the background worker that processes queued send requests sequentially.
    /// This ensures that all communication with the device is serialized and thread-safe.
    /// </summary>
    private void StartQueueWorker()
    {
        // Reconnect() reuses the same send channel, so we must not spin up a
        // second worker each time Connect() runs.
        if (_queueWorkerStarted) return;
        _queueWorkerStarted = true;

        _ = Task.Run(async () =>
        {
            await foreach (var item in _sendChannel.Reader.ReadAllAsync())
            {
                try
                {
                    _transactionId = (byte)((_transactionId + 1) % 256);
                    if (_transactionId == 0)
                        _transactionId++;

                    int packetLength = 3 + item.Length;
                    byte lengthByte = (byte)Math.Min(packetLength, 0xff);

                    if (item.ExpectResponse)
                    {
                        // A previous command on this 1-byte id may still wait for its ACK: the
                        // device skips a DRAW ACK now and then (#149), and 255 commands fit into
                        // its timeout under load. Its TCS is overwritten below, so finish it now.
                        // Cancelling runs its timeout callback (success for a tolerated missing
                        // ACK, TimeoutException otherwise). Resetting the CTS for the pool instead
                        // dropped that callback, the command never completed, and the redraw
                        // awaiting it held its gate forever (#435). A cancelled CTS cannot go back
                        // into the pool anyway.
                        if (_pendingTimeouts.TryRemove(_transactionId, out CancellationTokenSource staleCts))
                        {
                            staleCts.Cancel();
                            staleCts.Dispose();
                        }

                        // Safety net for a stale command without a timeout; a no-op once the
                        // callback above completed it.
                        if (_pendingTransactions.TryRemove(_transactionId, out TaskCompletionSource<byte[]> staleTcs))
                            staleTcs.TrySetException(new TimeoutException(
                                $"Transaction id {_transactionId} was reused before its response arrived."));

                        _pendingTransactions[_transactionId] = item.Completion;
                        _pendingTimeouts[_transactionId] = item.TimeoutCts;
                        if (SendDiagnostics.Enabled) SendDiagnostics.OnSent(_transactionId);
                    }

                    if (item.HasReservedWsPrefix)
                    {
                        item.Data[item.Offset] = lengthByte;
                        item.Data[item.Offset + 1] = (byte)item.Command;
                        item.Data[item.Offset + 2] = _transactionId;
                        _connection?.SendMaskedInPlace(item.Data, item.Offset, packetLength);
                    }
                    else
                    {
                        SendSmallPacket(item, lengthByte);
                    }

                    if (!item.ExpectResponse)
                    {
                        // Immediately complete the task if no response is expected
                        item.Completion.TrySetResult([]);
                    }
                }
                catch (Exception ex)
                {
                    item.Completion.TrySetException(ex);
                }
                finally
                {
                    if (item.ReturnDataToPool)
                        ArrayPool<byte>.Shared.Return(item.Data);
                }
            }
        });
    }

    /// <summary>
    /// What the hardware would show, for a virtual device (see <see cref="VirtualDevice"/>);
    /// null for a real one.
    /// </summary>
    public VirtualDeviceState VirtualState { get; private set; }

    /// <summary>
    /// Feeds a frame into the receive path as if the device had sent it — the simulator's input.
    /// A no-op unless the device is virtual and connected.
    /// </summary>
    public void InjectInput(byte[] packet) => (_connection as VirtualSerialConnection)?.Inject(packet);

    /// <summary>
    /// True while the serial link is open and usable. Lets callers tell a successful
    /// <see cref="Reconnect"/> from one that silently failed (issue #195).
    /// </summary>
    public bool IsConnected => _connection is { IsReady: true };

    /// <summary>
    /// Closes the current connection.
    /// </summary>
    public void Close()
    {
        // Marks the point in the log after which this instance must leave the port alone (#536).
        Console.WriteLine($"[Device] #{InstanceId} '{Path}' closed.");
        _closed = true;
        _suppressAutoReconnect = true;
        _sendChannel.Writer.TryComplete();
        _connection?.Close();
        OnClosed();
    }

    /// <summary>
    /// Tears down the current serial connection and re-establishes it on the
    /// same Device instance, so external event subscribers (OnButton, OnTouch,
    /// OnRotate, …) remain wired up. The auto-reconnect handler is suppressed
    /// while we close, and the port is briefly opened by a probe before the
    /// real connect — that DTR pulse is what gets the device into a workable
    /// state on the very first connection.
    /// </summary>
    public void Reconnect()
    {
        // Held across the whole tear-down + re-open so a pending auto-reconnect attempt
        // can't grab the port in between (the lock is re-entered by ConnectBlind below).
        lock (_connectGate)
        {
            // A closed device stays closed (#536).
            if (_closed)
            {
                LogIgnoredReconnect();
                return;
            }

            _suppressAutoReconnect = true;
            try
            {
                _connection?.Close();
            }
            catch
            {
                // ignored — best-effort tear-down
            }
            _connection = null;

            // Give the OS time to release the COM port; without this, the next
            // SerialPort.Open() throws UnauthorizedAccessException on Windows.
            Thread.Sleep(500);

            try
            {
                ProbeWake();
            }
            catch
            {
                // ignored — Connect() will surface the real error
            }

            // Close() does not take the gate, so it may have landed during the wait above.
            if (_closed)
            {
                LogIgnoredReconnect();
                return;
            }

            _suppressAutoReconnect = false;
            ConnectBlind();
        }
    }

    /// <summary>
    /// Opens and immediately closes the serial port to pulse DTR/RTS and put
    /// the device into a state where the handshake can succeed.
    /// </summary>
    private void ProbeWake()
    {
        if (string.IsNullOrEmpty(Path) || VirtualDevice.IsVirtualPort(Path)) return;

        using var probe = new System.IO.Ports.SerialPort(Path, Baudrate)
        {
            ReadTimeout = 500,
            WriteTimeout = 500
        };
        probe.Open();
        Thread.Sleep(150);
        probe.Close();
        // Let the device finish its USB-CDC re-enumeration before the real open.
        Thread.Sleep(300);
    }

    /// <summary>
    /// Queues a command and optional data to be sent to the device, 
    /// and asynchronously waits for the response.
    /// </summary>
    /// <param name="command">The command to send to the device.</param>
    /// <param name="data">Optional payload data for the command.</param>
    /// <param name="requireConnection">True when the caller parses the response payload, so a
    /// down link has to surface as a <see cref="DeviceNotConnectedException"/> rather than as an
    /// empty result that is indistinguishable from a real answer.</param>
    /// <returns>A task that completes with the device's response payload.</returns>
    private Task<byte[]> SendAsync(Constants.Command command, byte[] data = null, bool requireConnection = false)
    {
        data ??= [];
        return EnqueueAsync(
            command,
            data,
            offset: 0,
            length: data.Length,
            expectResponse: true,
            tolerateMissingAck: false,
            timeout: TimeSpan.FromSeconds(3),
            returnDataToPool: false,
            hasReservedWsPrefix: false,
            requireConnection: requireConnection);
    }

    /// <summary>
    /// Time to wait for a DRAW (refresh) ACK before giving up. The device answers in
    /// ~0ms when it answers at all, but occasionally omits the ACK entirely (issue #149)
    /// while still performing the refresh. A short timeout bounds the wait.
    /// </summary>
    private static readonly TimeSpan DrawAckTimeout = TimeSpan.FromMilliseconds(750);

    /// <summary>
    /// Queues a DRAW (refresh) command on its own path, separate from <see cref="SendAsync"/>.
    /// A missing response is NOT an error here: the device sometimes skips the DRAW ACK
    /// even though it performed the refresh (issue #149), so on timeout the task completes
    /// successfully instead of throwing — no exception, no spurious log, and the render
    /// path is not stalled for the full default timeout. A real ACK, when it arrives,
    /// still completes the task via OnReceive exactly like any other command.
    /// </summary>
    private Task SendDrawAsync(byte[] data)
    {
        data ??= [];
        return EnqueueAsync(
            Constants.Command.DRAW,
            data,
            offset: 0,
            length: data.Length,
            expectResponse: true,
            tolerateMissingAck: true,
            timeout: DrawAckTimeout,
            returnDataToPool: false,
            hasReservedWsPrefix: false);
    }

    /// <summary>
    /// Queues a command and optional data to be sent to the device without waiting for a response.
    /// Used for fire-and-forget operations where no reply is expected.
    /// </summary>
    /// <param name="command">The command to send to the device.</param>
    /// <param name="data">Optional payload data for the command.</param>
    /// <returns>A task that completes when the command has been sent.</returns>
    private Task SendNoResponseAsync(Constants.Command command, byte[] data = null)
    {
        data ??= [];
        return EnqueueAsync(
            command,
            data,
            offset: 0,
            length: data.Length,
            expectResponse: false,
            tolerateMissingAck: false,
            timeout: null,
            returnDataToPool: false,
            hasReservedWsPrefix: false);
    }

    private async Task<byte[]> EnqueueAsync(
        Constants.Command command,
        byte[] data,
        int offset,
        int length,
        bool expectResponse,
        bool tolerateMissingAck,
        TimeSpan? timeout,
        bool returnDataToPool,
        bool hasReservedWsPrefix,
        bool requireConnection = false)
    {
        // When the device isn't connected — e.g. another process is momentarily holding the serial
        // port at startup — skip physical I/O instead of enqueuing a command that can never be acked
        // and would time out. Making the write a no-op lets Initialize finish building the in-memory
        // model so the window can open; a later reconnect redraws the device. Without this the
        // startup timeout aborted device bring-up and shut the whole app down.
        //
        // The skip is only safe for commands nobody reads an answer out of. A caller that parses
        // the reply payload asks for requireConnection and gets an exception instead: an empty
        // result would look exactly like a successful answer of length zero and be indexed into.
        if (_connection is not { IsReady: true })
        {
            if (returnDataToPool)
                ArrayPool<byte>.Shared.Return(data);
            if (requireConnection)
                throw new DeviceNotConnectedException($"Cannot send command {command}: the device is not connected.");
            return [];
        }

        TaskCompletionSource<byte[]> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource timeoutCts = expectResponse
            ? RentTimeoutCts(timeout!.Value)
            : FireAndForgetCts;

        if (expectResponse)
        {
            timeoutCts.Token.Register(() =>
            {
                if (tolerateMissingAck)
                {
                    // Benign: complete successfully on a missing ACK. TrySetResult returns false
                    // if a real response already won via OnReceive, so this stays a no-op then.
                    if (tcs.TrySetResult([]) && SendDiagnostics.Enabled)
                        SendDiagnostics.OnTimeout(command, benign: true);
                }
                else
                {
                    tcs.TrySetException(new TimeoutException($"Timeout waiting for response to command {command}."));
                }
            });
        }

        QueueItem item = new(
            command,
            data,
            offset,
            length,
            tcs,
            expectResponse,
            timeoutCts,
            returnDataToPool,
            hasReservedWsPrefix);

        try
        {
            // The cancellation token is not used for the write operation:
            // ReSharper disable once MethodSupportsCancellation
            await _sendChannel.Writer.WriteAsync(item);
        }
        catch
        {
            if (returnDataToPool)
                ArrayPool<byte>.Shared.Return(data);
            if (expectResponse)
                ReturnTimeoutCts(timeoutCts);
            throw;
        }

        return await tcs.Task;
    }

    private void SendSmallPacket(in QueueItem item, byte lengthByte)
    {
        int packetLength = 3 + item.Length;
        Span<byte> packet = packetLength <= 256
            ? stackalloc byte[packetLength]
            : new byte[packetLength];

        packet[0] = lengthByte;
        packet[1] = (byte)item.Command;
        packet[2] = _transactionId;
        if (item.Length > 0)
            item.Data.AsSpan(item.Offset, item.Length).CopyTo(packet.Slice(3));

        _connection?.Send(packet);
    }

    private static CancellationTokenSource RentTimeoutCts(TimeSpan timeout)
    {
        if (TimeoutCtsPool.TryTake(out CancellationTokenSource cts))
        {
            if (cts.TryReset())
            {
                cts.CancelAfter(timeout);
                return cts;
            }

            cts.Dispose();
        }

        return new CancellationTokenSource(timeout);
    }

    private static void ReturnTimeoutCts(CancellationTokenSource cts)
    {
        if (ReferenceEquals(cts, FireAndForgetCts))
            return;

        if (cts.TryReset())
            TimeoutCtsPool.Add(cts);
        else
            cts.Dispose();
    }

    /// <summary>
    /// Sends a command with the given data and waits synchronously for the response.
    /// Frame format: [length (1 byte), command (1 byte), transactionID (1 byte), data]
    /// This is the payload-reading path (SERIAL / VERSION), so it insists on a live link
    /// instead of accepting the empty result a skipped write returns.
    /// </summary>
    private byte[] Send(Constants.Command command, byte[] data = null)
    {
        return SendAsync(command, data, requireConnection: true).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Sends a command with the given data but does not wait for a response.
    /// </summary>
    private void SendNoResponse(Constants.Command command, byte[] data = null)
    {
        SendNoResponseAsync(command, data).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Handles incoming data packets, dispatching them based on the command byte.
    /// </summary>
    // Set LOUPIXDECK_DEBUG_PROTOCOL=1 to log raw incoming frames (button/rotate
    // byte codes, touch coordinates, and any command byte not in Constants.Command)
    // straight to the console. Used to map an unfamiliar device's protocol (e.g.
    // the Loupedeck CT's named buttons and wheel) by pressing each control and
    // reading the byte off here, instead of needing the vendor's own software.
    private static readonly bool DebugProtocol =
        Environment.GetEnvironmentVariable("LOUPIXDECK_DEBUG_PROTOCOL") == "1";

    private void OnReceive(byte[] buff)
    {
        if (buff.Length < 3) return;

        var msgLength = buff[0];
        var command = buff[1];
        var transactionId = buff[2];
        var payload = buff.Skip(3).Take(msgLength - 3).ToArray();

        if (DebugProtocol && !Enum.IsDefined(typeof(Constants.Command), command))
        {
            Console.WriteLine($"[Protocol] Unrecognized command 0x{command:x2} payload=[{string.Join(",", payload.Select(b => b.ToString("x2")))}]");
        }

        var matched = _pendingTransactions.TryRemove(transactionId, out var transaction);
        if (matched)
        {
            // TrySetResult: a timeout may have already completed this TCS with an
            // exception, in which case SetResult would throw.
            transaction.TrySetResult(payload);
        }

        if (SendDiagnostics.Enabled) SendDiagnostics.OnReceived(transactionId, command, matched);

        if (_pendingTimeouts.TryRemove(transactionId, out CancellationTokenSource cts))
            ReturnTimeoutCts(cts);

        // Dispatch based on the received command
        switch (command)
        {
            case (byte)Constants.Command.BUTTON_PRESS:
                OnButtonPress(payload);
                break;
            case (byte)Constants.Command.KNOB_ROTATE:
                OnRotateReceived(payload);
                break;
            case (byte)Constants.Command.SERIAL:
                // Logging or other handling could happen here
                break;
            case (byte)Constants.Command.TOUCH:
                OnTouchReceived(Constants.TouchEventType.TOUCH_START, payload);
                break;
            case (byte)Constants.Command.TOUCH_END:
                OnTouchReceived(Constants.TouchEventType.TOUCH_END, payload);
                break;
            case (byte)Constants.Command.WHEEL_TOUCH:
                OnWheelTouchReceived(Constants.TouchEventType.TOUCH_START, payload);
                break;
            case (byte)Constants.Command.WHEEL_TOUCH_END:
                OnWheelTouchReceived(Constants.TouchEventType.TOUCH_END, payload);
                break;
            case (byte)Constants.Command.VERSION:
                // The version can be handled directly by the return value
                break;
        }
    }

    /// <summary>
    /// Handles incoming button press data.
    /// </summary>
    private void OnButtonPress(byte[] buff)
    {
        if (buff.Length < 2) return;
        var btn = buff[0];
        var evt = (buff[1] == 0x00) ? Constants.ButtonEventType.BUTTON_DOWN : Constants.ButtonEventType.BUTTON_UP;

        // A physical-key grid reports its keys here rather than as TOUCH frames. Translate
        // them into synthetic touches instead of emitting a simple-button event: such a
        // device has no LED buttons, so a button event would have no config entry to match.
        if (TryGetPhysicalKeySlot(btn, out var keySlot))
        {
            if (DebugProtocol)
                Console.WriteLine($"[Protocol] BUTTON_PRESS byte 0x{btn:x2} -> physical key slot {keySlot} ({evt})");

            EmitSyntheticKeyTouch(keySlot, evt);
            return;
        }

        if (!Constants.Buttons.TryGetValue(btn, out var id))
        {
            if (DebugProtocol)
                Console.WriteLine($"[Protocol] BUTTON_PRESS unmapped byte 0x{btn:x2} ({evt})");
            return;
        }

        if (DebugProtocol)
            Console.WriteLine($"[Protocol] BUTTON_PRESS byte 0x{btn:x2} -> {id} ({evt})");

        EmitButton(id, evt);
    }

    /// <summary>Raises <see cref="OnButton"/>.</summary>
    protected void EmitButton(Constants.ButtonType id, Constants.ButtonEventType evt) =>
        OnButton?.Invoke(this, new ButtonEventArgs { ButtonId = id, EventType = evt });

    /// <summary>Raises <see cref="OnRotate"/>.</summary>
    protected void EmitRotate(Constants.ButtonType id, sbyte delta) =>
        OnRotate?.Invoke(this, new RotateEventArgs { ButtonId = id, Delta = delta });

    /// <summary>
    /// Handles incoming rotation (knob) data.
    /// </summary>
    private void OnRotateReceived(byte[] buff)
    {
        if (buff.Length < 2) return;
        var btn = buff[0];
        var delta = (sbyte)buff[1];

        if (!Constants.Buttons.TryGetValue(btn, out var id))
        {
            if (DebugProtocol)
                Console.WriteLine($"[Protocol] KNOB_ROTATE unmapped byte 0x{btn:x2} delta={delta}");
            return;
        }

        if (DebugProtocol)
            Console.WriteLine($"[Protocol] KNOB_ROTATE byte 0x{btn:x2} -> {id} delta={delta}");

        EmitRotate(id, delta);
    }

    /// <summary>
    /// Synthetic touch ids start above any contact id the firmware assigns, so an emulated
    /// key press can never collide with a real finger on a device that has both.
    /// </summary>
    private const byte SyntheticTouchIdBase = 0x80;

    /// <summary>
    /// Feeds a physical key press into the normal touch path as a touch at the centre of that
    /// key. Re-entering <see cref="OnTouchReceived"/> rather than raising OnTouch directly is
    /// what keeps the live-contact bookkeeping (and therefore press-and-hold) correct and the
    /// event shape identical to a real touch, so no consumer needs to know the difference.
    /// </summary>
    protected void EmitSyntheticKeyTouch(int slot, Constants.ButtonEventType evt)
    {
        // The centre of the key's calibrated rectangle, so the synthetic touch lands on
        // the same key the renderer drew there.
        SKPointI centre = GetKeyTouchCenter(slot);
        int x = centre.X;
        int y = centre.Y;

        byte[] buff =
        [
            0,
            (byte)(x >> 8), (byte)(x & 0xff),
            (byte)(y >> 8), (byte)(y & 0xff),
            (byte)(SyntheticTouchIdBase + slot)
        ];

        OnTouchReceived(
            evt == Constants.ButtonEventType.BUTTON_DOWN
                ? Constants.TouchEventType.TOUCH_START
                : Constants.TouchEventType.TOUCH_END,
            buff);
    }

    /// <summary>
    /// Handles incoming touch data.
    /// </summary>
    private void OnTouchReceived(Constants.TouchEventType eventType, byte[] buff)
    {
        if (buff.Length < 6) return;
        var x = (buff[1] << 8) | buff[2];
        var y = (buff[3] << 8) | buff[4];
        var touchId = buff[5];

        if (DebugProtocol)
            Console.WriteLine($"[Protocol] {eventType} x={x} y={y} touchId={touchId} raw0=0x{buff[0]:x2}");

        var touch = new TouchInfo
        {
            X = x,
            Y = y,
            Id = touchId,
            Target = GetTarget(x, y)
        };

        bool began = false;
        if (eventType == Constants.TouchEventType.TOUCH_END)
        {
            _touches.Remove(touchId);

            // Side-strip swipe: compare this end point against where the finger went
            // down. A dominant vertical move on a strip pages that dial column; the
            // OnTouch consumer ignores strip slots, so taps and swipes don't collide.
            if (HasSideStrips && _touchStarts.TryGetValue(touchId, out var start))
                DetectSideStripSwipe(start, x, y);
            _touchStarts.Remove(touchId);
        }
        else
        {
            if (!_touches.ContainsKey(touchId))
            {
                began = true;
                eventType = Constants.TouchEventType.TOUCH_START;
                if (HasSideStrips)
                    _touchStarts[touchId] = (x, y);
            }
            _touches[touchId] = touch;
        }

        OnTouch?.Invoke(this, new TouchEventArgs
        {
            EventType = eventType,
            Touches = _touches.Values.ToList(),
            ChangedTouch = touch,
            Began = began
        });
    }

    // Separate from _touches: the wheel screen has its own touch-id namespace and
    // coordinate space (0-240), so mixing it into the grid's dictionary could let a
    // wheel touch and a grid touch with the same firmware-assigned id clobber each
    // other.
    private readonly Dictionary<byte, TouchInfo> _wheelTouches = new();

    /// <summary>
    /// Handles touches on the CT centre wheel's own screen. Coordinates are local
    /// to that 240x240 display, so this deliberately does NOT call <see cref="GetTarget"/>
    /// (which maps the main grid's 0-360x270 space) — Target is a fixed "knob"
    /// marker with no slot index. Click-vs-drag gesture detection is left to the
    /// consumer (see <see cref="OnWheelTouch"/> doc).
    /// </summary>
    private void OnWheelTouchReceived(Constants.TouchEventType eventType, byte[] buff)
    {
        if (buff.Length < 6) return;
        var x = (buff[1] << 8) | buff[2];
        var y = (buff[3] << 8) | buff[4];
        var touchId = buff[5];

        if (DebugProtocol)
            Console.WriteLine($"[Protocol] WHEEL {eventType} x={x} y={y} touchId={touchId} raw0=0x{buff[0]:x2}");

        var touch = new TouchInfo
        {
            X = x,
            Y = y,
            Id = touchId,
            Target = new TouchTarget { Screen = "knob", Key = -1 }
        };

        if (eventType == Constants.TouchEventType.TOUCH_END)
        {
            _wheelTouches.Remove(touchId);
        }
        else
        {
            if (!_wheelTouches.ContainsKey(touchId))
                eventType = Constants.TouchEventType.TOUCH_START;
            _wheelTouches[touchId] = touch;
        }

        OnWheelTouch?.Invoke(this, new TouchEventArgs
        {
            EventType = eventType,
            Touches = _wheelTouches.Values.ToList(),
            ChangedTouch = touch
        });
    }

    // Per-finger down position, kept only while HasSideStrips, to classify the
    // release as a tap vs. a vertical swipe on a side strip.
    private readonly Dictionary<byte, (int X, int Y)> _touchStarts = new();

    // A swipe must move at least this far vertically and dominate the horizontal
    // movement; below this, the gesture is treated as a tap (no paging).
    private const int SwipeMinVertical = 30;

    /// <summary>
    /// Classifies a finger release that started and ended on the same side strip as
    /// an up/down swipe and raises <see cref="OnSwipe"/>. Only the strip x-ranges
    /// (left &lt; VisibleX[0], right ≥ VisibleX[1]) qualify, so the centre grid is
    /// never affected.
    /// </summary>
    private void DetectSideStripSwipe(in (int X, int Y) start, int endX, int endY)
    {
        if (VisibleX == null) return;

        SideStrip? StripOf(int x) =>
            x < VisibleX[0] ? SideStrip.Left :
            x >= VisibleX[1] ? SideStrip.Right :
            null;

        var startStrip = StripOf(start.X);
        // Require the gesture to stay on the same strip it began on.
        if (startStrip == null || startStrip != StripOf(endX))
            return;

        var dy = endY - start.Y;
        var dx = endX - start.X;
        if (Math.Abs(dy) < SwipeMinVertical || Math.Abs(dy) <= Math.Abs(dx))
            return;

        OnSwipe?.Invoke(this, new SwipeEventArgs
        {
            Side = startStrip.Value,
            Direction = dy < 0 ? SwipeDirection.Up : SwipeDirection.Down
        });
    }

    /// <summary>
    /// The touch slot under a panel coordinate, or -1 for none — the same mapping a touch at
    /// that point gets. Lets the simulator of a virtual device find the key it was clicked on.
    /// </summary>
    public int SlotAt(int x, int y) => GetTarget(x, y).Key;

    /// <summary>
    /// The BUTTON_PRESS byte the physical key at <paramref name="slot"/> reports, or null on a
    /// device whose grid is a touchscreen. The inverse of <see cref="TryGetPhysicalKeySlot"/>.
    /// </summary>
    public virtual byte? PhysicalKeyCode(int slot) => null;

    /// <summary>
    /// This method is overridden in derived classes to determine which area or key is touched.
    /// </summary>
    protected virtual TouchTarget GetTarget(int x, int y) => new() { Screen = "center", Key = -1 };

    /// <summary>
    /// Sends a 16-bit (5-6-5) image buffer to display "id" at the position (x,y).
    /// <paramref name="packet"/> is a rented buffer whose layout is
    /// [WS header slot][3-byte command header][display id][x,y,w,h][pixels].
    /// Ownership of the rental transfers to the send queue.
    /// </summary>
    private async Task DrawBuffer(
        string id,
        DisplayInfo displayInfo,
        int width,
        int height,
        byte[] packet,
        int packetOffset,
        int packetLength,
        bool autoRefresh)
    {
        try
        {
            int pixelBytes = width * height * 2;
            int expectedPacket = 3 + displayInfo.Id.Length + 8 + pixelBytes;
            if (packetLength != expectedPacket)
                throw new Exception($"Expected buffer length of {pixelBytes}, got {packetLength - 3 - displayInfo.Id.Length - 8}!");

            Task send = EnqueueAsync(
                Constants.Command.FRAMEBUFF,
                packet,
                packetOffset,
                packetLength - 3,
                expectResponse: true,
                tolerateMissingAck: false,
                timeout: TimeSpan.FromSeconds(3),
                returnDataToPool: true,
                hasReservedWsPrefix: true);
            packet = null;

            await send;

            if (autoRefresh)
                await Refresh(id);
        }
        finally
        {
            if (packet != null)
                ArrayPool<byte>.Shared.Return(packet);
        }
    }

    /// <summary>
    /// Creates a drawing surface with the correct dimensions, executes the callback function for drawing,
    /// and sends the resulting buffer to the device.
    /// </summary>
    /// <param name="id">Display ID.</param>
    /// <param name="width">Width (0 = use the display's default width).</param>
    /// <param name="height">Height (0 = use the display's default height).</param>
    /// <param name="bitmap">RenderTargetBitmap to be drawn</param>
    /// <param name="x">X-position in the header.</param>
    /// <param name="y">Y-position in the header.</param>
    /// <param name="autoRefresh">Should a refresh be triggered automatically?</param>
    protected async Task DrawCanvas(
        string id,
        int width,
        int height,
        SKBitmap bitmap,
        int x = 0,
        int y = 0,
        bool autoRefresh = true)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        // Determine the display
        if (Displays == null || !Displays.TryGetValue(id, out var displayInfo))
            throw new Exception($"Display '{id}' is not available on this device!");

        // If width/height = 0 => use the display's default values
        if (width == 0)
            width = displayInfo.Width;
        if (height == 0)
            height = displayInfo.Height;

        // The bitmap must cover the declared region exactly: the conversion below sizes its
        // source from the BITMAP while the FRAMEBUFF header describes the REGION, so any
        // mismatch produces a buffer the device reads under the wrong geometry. The
        // destination length check in ConvertSKBitmapToRaw16BppUnsafe catches the case where
        // the total area differs, but a transposed region (a 90x96 bitmap into a 96x90 key)
        // has the same byte count and passes that check, landing on the panel as a sheared
        // image. Fail here instead, where the display, the position and both sizes are still
        // known — a key-sized bitmap built for the wrong device geometry (90px tile on the
        // 96px Stream Controller X) is then named outright.
        if (bitmap.Width != width || bitmap.Height != height)
            throw new ArgumentException(
                $"Bitmap is {bitmap.Width}x{bitmap.Height} but the region on display '{id}' at " +
                $"({x},{y}) is {width}x{height}.", nameof(bitmap));

        // Clip the region to the panel. A key grid does not have to tile its display: a
        // device whose keys are spaced wider than they are large puts the outer ones partly
        // past the glass, so the region legitimately hangs over an edge. The guard above has
        // already done its job on the region as asked for, which is what keeps a wrong-sized
        // tile an error rather than something silently trimmed to fit here.
        //
        // Clipping moves the read window instead of copying the bitmap — the converter takes
        // the source rectangle, so an edge draw costs no allocation.
        int clipLeft = Math.Max(0, -x);
        int clipTop = Math.Max(0, -y);
        int clipRight = Math.Max(0, (x + width) - displayInfo.Width);
        int clipBottom = Math.Max(0, (y + height) - displayInfo.Height);

        int drawX = x + clipLeft;
        int drawY = y + clipTop;
        int drawWidth = width - clipLeft - clipRight;
        int drawHeight = height - clipTop - clipBottom;

        // Entirely off the panel: nothing to send, and a zero-sized FRAMEBUFF would be a
        // malformed packet rather than a no-op.
        if (drawWidth <= 0 || drawHeight <= 0)
            return;

        ForgetWrittenRegions(id, SKRectI.Create(drawX, drawY, drawWidth, drawHeight));

        if (id == "center")
        {
            SKSizeI grid = GetGridRegionSize();
            SKRectI gridRect = SKRectI.Create(GridOriginX, 0, grid.Width, grid.Height);
            if (gridRect.IntersectsWith(SKRectI.Create(drawX, drawY, drawWidth, drawHeight)))
                Interlocked.Increment(ref _gridRegionWrites);
        }

        if (OutputRegion(id, bitmap, SKRectI.Create(clipLeft, clipTop, drawWidth, drawHeight), drawX, drawY))
        {
            if (autoRefresh)
                await Refresh(id);
            return;
        }

        // A panel that caps its FRAMEBUFF payload takes the frame in horizontal bands. The
        // rows of a band are contiguous in the buffer, so each one is a normal region write
        // at the same x and its own y — no reassembly on the device side. Only the last band
        // refreshes, so the frame still appears in one go rather than banding into view.
        int rowBytes = drawWidth * 2;
        int bandRows = drawHeight;
        int maxPayload = MaxFramebufferPayloadBytes;
        if (maxPayload > 0 && rowBytes > 0 && (long)rowBytes * drawHeight > maxPayload)
            bandRows = Math.Max(1, maxPayload / rowBytes);

        for (int top = 0; top < drawHeight; top += bandRows)
        {
            int rows = Math.Min(bandRows, drawHeight - top);
            bool isLast = top + rows >= drawHeight;
            SKRectI src = SKRectI.Create(clipLeft, clipTop + top, drawWidth, rows);
            await DrawCanvasBand(id, displayInfo, bitmap, src, drawX, drawY + top,
                autoRefresh && isLast);
        }
    }

    /// <summary>
    /// Lets a device take a region's pixels as they were rendered, instead of having them converted and
    /// sent as a framebuffer write. All drawing ends here. Returns false to have it sent as usual.
    /// </summary>
    /// <param name="id">The display to draw on.</param>
    /// <param name="bitmap">Holds the pixels. Only valid during the call.</param>
    /// <param name="source">The part of the bitmap to draw.</param>
    /// <param name="x">Left edge of the region on the display.</param>
    /// <param name="y">Top edge of the region on the display.</param>
    protected virtual bool OutputRegion(string id, SKBitmap bitmap, SKRectI source, int x, int y) => false;

    /// <summary>Shows everything <see cref="OutputRegion"/> took. Returns false to send the refresh
    /// command instead.</summary>
    protected virtual bool ShowDisplay(string id) => false;

    /// <summary>
    /// Sends one horizontal band of a canvas: builds the FRAMEBUFF packet for the
    /// <paramref name="srcRect"/> window of the bitmap and addresses it at
    /// (<paramref name="x"/>, <paramref name="y"/>) on the display.
    /// </summary>
    private async Task DrawCanvasBand(
        string id,
        DisplayInfo displayInfo,
        SKBitmap bitmap,
        SKRectI srcRect,
        int x,
        int y,
        bool autoRefresh)
    {
        int width = srcRect.Width;
        int rows = srcRect.Height;

        // One rented buffer holds the WS prefix, command header, display id, x/y/w/h,
        // and RGB565 pixels. The send queue writes the command header and masks in place.
        byte[] displayId = displayInfo.Id;
        int pixelBytes = width * rows * 2;
        int commandPacketLength = 3 + displayId.Length + 8 + pixelBytes;
        int wsHeaderLength = SerialConnection.MaskedHeaderLength(commandPacketLength);
        int packetOffset = wsHeaderLength;
        int bodyOffset = packetOffset + 3;

        byte[] rented = ArrayPool<byte>.Shared.Rent(wsHeaderLength + commandPacketLength);
        try
        {
            displayId.CopyTo(rented.AsSpan(bodyOffset));

            Span<byte> header = rented.AsSpan(bodyOffset + displayId.Length, 8);
            BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)x);
            BinaryPrimitives.WriteUInt16BigEndian(header.Slice(2), (ushort)y);
            BinaryPrimitives.WriteUInt16BigEndian(header.Slice(4), (ushort)width);
            BinaryPrimitives.WriteUInt16BigEndian(header.Slice(6), (ushort)rows);

            ConvertSKBitmapToRaw16BppUnsafe(
                bitmap,
                rented.AsSpan(bodyOffset + displayId.Length + 8, pixelBytes),
                x,
                y,
                srcRect,
                displayInfo.BigEndianPixels);

            byte[] packet = rented;
            rented = null;
            await DrawBuffer(id, displayInfo, width, rows, packet, packetOffset, commandPacketLength, autoRefresh);
        }
        finally
        {
            if (rented != null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Resolves (and caches) the per-channel dither tables for this device's panel depth.
    /// The tables themselves are shared process-wide per (wireBits, panelBits) pair, so two
    /// devices of the same kind do not build them twice.
    /// </summary>
    private (byte[] Red, byte[] Green, byte[] Blue) GetDitherLuts()
    {
        if (_ditherLutRed == null)
        {
            (int red, int green, int blue) = PanelChannelBits;
            _ditherLutRed = Rgb565Dither.GetLut(5, red);
            _ditherLutGreen = Rgb565Dither.GetLut(6, green);
            _ditherLutBlue = Rgb565Dither.GetLut(5, blue);
        }

        return (_ditherLutRed, _ditherLutGreen, _ditherLutBlue);
    }

    /// <summary>
    /// Converts a RenderTargetBitmap (usually BGRA32) into 16-bit-565 bytes in <paramref name="output"/>.
    /// </summary>
    /// <param name="bitmap">Source bitmap in BGRA8888 (Windows, Linux) or RGBA8888 (macOS).</param>
    /// <param name="output">Destination RGB565 bytes; must be at least width*height*2 long.
    /// A rented array may be larger than that — only the exact pixel count is written.</param>
    /// <param name="originX">Absolute X of the converted window on the target display.</param>
    /// <param name="originY">Absolute Y of the converted window on the target display. For a band
    /// this is the band's own Y, not the bitmap's, so the dither pattern keeps anchoring to
    /// absolute display coordinates and bands do not seam.</param>
    /// <param name="srcRect">Window of the bitmap to convert. Reading a sub-rectangle is how
    /// both banding and edge clipping avoid copying the bitmap: the read window moves instead.</param>
    private unsafe void ConvertSKBitmapToRaw16BppUnsafe(SKBitmap bitmap, Span<byte> output, int originX,
        int originY, SKRectI srcRect, bool bigEndian = false)
    {
        if (bitmap == null || bitmap.IsNull)
            throw new InvalidOperationException("Bitmap is null or empty.");

        // Skia's 32-bit native order is not the same everywhere: Windows and Linux hand back
        // BGRA, macOS hands back RGBA. Both are 4 bytes with green in the middle and alpha
        // last, so the only difference is which end red and blue sit at — read them through
        // offsets picked once here rather than rejecting the bitmap or copying it per frame.
        int redOffset, blueOffset;
        switch (bitmap.ColorType)
        {
            case SKColorType.Bgra8888:
                blueOffset = 0;
                redOffset = 2;
                break;
            case SKColorType.Rgba8888:
                redOffset = 0;
                blueOffset = 2;
                break;
            default:
                throw new InvalidOperationException(
                    $"Bitmap must be BGRA8888 or RGBA8888, got {bitmap.ColorType}.");
        }

        if (srcRect.Left < 0 || srcRect.Top < 0 || srcRect.Width < 0 || srcRect.Height < 0 ||
            srcRect.Right > bitmap.Width || srcRect.Bottom > bitmap.Height)
            throw new ArgumentOutOfRangeException(nameof(srcRect), srcRect,
                $"Source window lies outside the {bitmap.Width}x{bitmap.Height} bitmap.");

        int srcLeft = srcRect.Left;
        int srcTop = srcRect.Top;
        int width = srcRect.Width;
        int height = srcRect.Height;

        int pixelCount = width * height;
        int pixelBytes = pixelCount * 2;
        if (output.Length < pixelBytes)
            throw new ArgumentException($"RGB565 destination is {output.Length} bytes, need {pixelBytes}.", nameof(output));

        output = output.Slice(0, pixelBytes);

        // Pixel access runs under the shared render gate so it never overlaps a
        // RenderTouchButtonContent/composite on another thread
        // (see SkiaRenderGate / docs/CRASH_ANALYSIS_ACCESS_VIOLATION.md, measure 1).
        lock (SkiaRenderGate.Sync)
        {
            // Access the pixel data as a pointer. PeekPixels returns null for an
            // inaccessible/empty bitmap; without a null check the pointer access
            // below would end in an AccessViolation instead of a catchable exception.
            using SKPixmap pixmap = bitmap.PeekPixels(); // Fast access without a copy
            if (pixmap == null)
                throw new InvalidOperationException("Bitmap pixel data is not accessible (PeekPixels returned null).");

            byte* srcBase = (byte*)pixmap.GetPixels().ToPointer();
            if (srcBase == null)
                throw new InvalidOperationException("Bitmap pixel pointer is null.");

            // Rows are not necessarily contiguous — honour the pixmap's stride.
            int srcRowBytes = pixmap.RowBytes;

            bool dither = DitherFramebuffer;
            byte[] lutR = null, lutG = null, lutB = null;
            if (dither)
            {
                (lutR, lutG, lutB) = GetDitherLuts();
            }

            fixed (byte* destPtrFixed = output)
            fixed (byte* lutRFixed = lutR, lutGFixed = lutG, lutBFixed = lutB)
            {
                byte* destPtr = destPtrFixed;

                for (int row = 0; row < height; row++)
                {
                    byte* srcPtr = srcBase + ((long)(srcTop + row) * srcRowBytes) + ((long)srcLeft * 4);
                    for (int col = 0; col < width; col++)
                    {
                        byte b = srcPtr[blueOffset];
                        byte g = srcPtr[1];
                        byte r = srcPtr[redOffset];
                        // byte a = srcPtr[3]; // optional

                        int r5, g6, b5;
                        if (dither)
                        {
                            // Dither against the panel's real depth, not against RGB565's.
                            int t = Rgb565Dither.ThresholdAt(originX + col, originY + row);
                            r5 = lutRFixed[(r * Rgb565Dither.Thresholds) + t];
                            g6 = lutGFixed[(g * Rgb565Dither.Thresholds) + t];
                            b5 = lutBFixed[(b * Rgb565Dither.Thresholds) + t];
                        }
                        else
                        {
                            // RGB888 → RGB565, rounding to the nearest level. Plain truncation
                            // biases every channel towards black by up to one level (8/255 on
                            // the 5-bit channels) instead of at most half a level.
                            r5 = ((r * 31) + 127) / 255;
                            g6 = ((g * 63) + 127) / 255;
                            b5 = ((b * 31) + 127) / 255;
                        }

                        ushort rgb565 = (ushort)((r5 << 11) | (g6 << 5) | b5);

                        if (bigEndian)
                        {
                            destPtr[0] = (byte)((rgb565 >> 8) & 0xFF); // MSB
                            destPtr[1] = (byte)(rgb565 & 0xFF);        // LSB
                        }
                        else
                        {
                            destPtr[0] = (byte)(rgb565 & 0xFF);        // LSB
                            destPtr[1] = (byte)((rgb565 >> 8) & 0xFF); // MSB
                        }

                        srcPtr += 4;   // advance 4 bytes (32bpp, BGRA or RGBA)
                        destPtr += 2;  // advance 2 bytes (RGB565)
                    }
                }
            }

            // Ensures the bitmap (owner of the native pixel buffer that srcPtr points
            // to) is not finalized during the loop → no use-after-free.
            GC.KeepAlive(bitmap);
        }
    }

    /// <summary>
    /// Draws a key in the "center" display area based on the given index.
    /// </summary>
    private async Task DrawKey(int index, SKBitmap bitmap, bool autoRefresh = true)
    {
        if (index < 0 || index >= Columns * Rows)
            throw new Exception($"Key {index} is not a valid key");

        if (VisibleX == null || Columns == 0)
            throw new Exception("VisibleX or Columns is not set");

        SKRectI rect = GetKeyRect(index);

        // DrawCanvas rejects a mismatch too; repeating it here is what names the key, which
        // is the part that identifies the caller that built the tile at the wrong size.
        if (bitmap == null || bitmap.Width != rect.Width || bitmap.Height != rect.Height)
            throw new ArgumentException(
                $"Key {index} needs a {rect.Width}x{rect.Height} bitmap, got " +
                $"{(bitmap == null ? "null" : $"{bitmap.Width}x{bitmap.Height}")}.", nameof(bitmap));

        SKBitmap composed = ComposeKeyOverlay(index, bitmap);
        try
        {
            await DrawCanvas("center", rect.Width, rect.Height, composed ?? bitmap, rect.Left, rect.Top, autoRefresh);
        }
        finally
        {
            composed?.Dispose();
        }
    }

    /// <summary>
    /// Optional bitmap drawn over the left edge of a grid key, on top of whatever the key shows (the
    /// Live S dial labels). Called with the key index under <see cref="SkiaRenderGate"/>.Sync, so it
    /// may hand out a bitmap that is only valid while the gate is held; returns null for a key
    /// without one. Applied to every key write and to the composed grid region.
    /// </summary>
    public Func<int, SKBitmap> KeyOverlay { get; set; }

    /// <summary>A copy of <paramref name="key"/> with the key's overlay drawn on it, or null when the
    /// key has none. The caller owns anything returned.</summary>
    private SKBitmap ComposeKeyOverlay(int index, SKBitmap key)
    {
        if (KeyOverlay is not { } overlayAt) return null;

        lock (SkiaRenderGate.Sync)
        {
            SKBitmap overlay = overlayAt(index);
            if (overlay == null) return null;

            var composed = new SKBitmap(key.Width, key.Height);
            using var canvas = new SKCanvas(composed);
            canvas.DrawBitmap(key, 0, 0, SKSamplingOptions.Default, paint: null);
            BitmapHelper.DrawDialLabelOverlay(canvas, overlay, 0, 0);
            return composed;
        }
    }

    /// <summary>
    /// True when repainting the grid one key at a time leaves pixels behind, because the
    /// keys do not cover the whole grid area. Such a device has to repaint the page as one
    /// region; see <see cref="DrawTouchGridRegion"/>.
    /// </summary>
    public bool KeyGridHasGaps => !KeyCalibration.TilesGaplessly;

    /// <summary>
    /// Repaints the whole key grid as a single region write, so the pixels between the keys
    /// are written too. Only for a full-page repaint: single-key updates and animation stay
    /// per key, which is a deliberate performance decision — one key changing must not cost
    /// a whole-grid write.
    ///
    /// Goes through <see cref="DrawCenterGridRegion"/> rather than the whole "center"
    /// buffer, so a device whose side strips share that buffer keeps them.
    /// <paramref name="refresh"/> false sends the keys as last rendered, rendering only a key that
    /// has no image yet, for a repaint where only the conversion to the panel changed.
    /// </summary>
    public virtual async Task DrawTouchGridRegion(IReadOnlyList<TouchButton> buttons, LoupedeckConfig config,
        bool refresh = true)
    {
        if (buttons == null) return;

        int slots = Columns * Rows;

        foreach (TouchButton button in buttons)
        {
            // Indices beyond the grid are the side strips, which this region does not cover
            // and whose own renderer owns them.
            if (button == null || button.Index < 0 || button.Index >= slots) continue;
            if (!refresh && button.RenderedImage != null) continue;

            // Publishes the key's RenderedImage. The compose below reads it from the button
            // rather than keeping this reference: the button may free it before then.
            BitmapHelper.RenderTouchButtonContent(button, config, KeySize, KeySize,
                GetWallpaperKeyRect(button.Index));
        }

        using SKBitmap region = BitmapHelper.ComposeTouchGrid(buttons, this);

        // Same tolerance the per-key path has: a device that does not answer must not take
        // the caller down with it. Page setup runs during device initialisation, so an
        // unanswered write here used to abort bringing the device up at all.
        try
        {
            await DrawCenterGridRegion(region);
        }
        catch (TimeoutException ex)
        {
            Console.WriteLine($"Timeout occurred: {ex.Message}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"DrawTouchGridRegion failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Draws a touch button on the corresponding key, optionally with an image and text overlay.
    /// <paramref name="refresh"/> re-renders the key first. <paramref name="show"/> false writes the
    /// key without the DRAW that shows it, for a caller that writes several keys and then shows
    /// them all at once with <see cref="ShowCenter"/>.
    /// </summary>
    public virtual async Task DrawTouchButton(
        TouchButton touchButton,
        LoupedeckConfig config,
        bool refresh,
        bool show = true)
    {
        ArgumentNullException.ThrowIfNull(touchButton);

        if (refresh || touchButton.RenderedImage == null)
        {
            var renderedBitmap =
                BitmapHelper.RenderTouchButtonContent(touchButton, config, KeySize, KeySize,
                    GetWallpaperKeyRect(touchButton.Index));
            if (renderedBitmap == null) return;
        }

        // Only the held key pays for the shrink; every other draw passes its image as it is.
        SKBitmap image = touchButton.RenderedImage;
        SKBitmap pressed = ReferenceEquals(touchButton, PressedButton) && image != null
            ? RenderPressedKey(touchButton, config)
            : null;

        try
        {
            await DrawKey(touchButton.Index, pressed ?? image, show);
        }
        catch (TimeoutException ex)
        {
            // Device not Responding
            Console.WriteLine($"Timeout occurred: {ex.Message}");
        }
        catch (Exception ex)
        {
            // Other unexpected errors
            Console.WriteLine($"Unexpected error: {ex.Message}");
        }
        finally
        {
            pressed?.Dispose();
        }
    }

    /// <summary>
    /// Draws an arbitrary bitmap directly to the touch slot at the given index, bypassing
    /// the per-button render cache. Used by the folder-navigation overlay so that the
    /// configured TouchButton state is not mutated.
    /// </summary>
    public virtual async Task DrawTouchSlot(int index, SKBitmap bitmap, bool refresh = true)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        // This is the boundary at which bitmaps we did not render arrive — from plugins and
        // from commands. They are built against whatever key size their author assumed, and
        // the calibrated size is not something they can know. Scale rather than reject: a
        // rejected tile used to leave the key black, which reads as a dead plugin.
        //
        // Only here. Our own render path stays strict, because a wrong size there is a bug
        // worth surfacing rather than papering over.
        SKBitmap scaled = FitToKey(bitmap);

        try
        {
            await DrawKey(index, scaled ?? bitmap, refresh);
        }
        catch (TimeoutException ex)
        {
            Console.WriteLine($"Timeout occurred: {ex.Message}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Unexpected error: {ex.Message}");
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    /// <summary>
    /// A copy of <paramref name="bitmap"/> at the calibrated key size, or null when it
    /// already is that size and can be used as it is. The caller owns anything returned.
    /// </summary>
    private SKBitmap FitToKey(SKBitmap bitmap)
    {
        int size = KeySize;
        if (bitmap.Width == size && bitmap.Height == size) return null;

        SKBitmap resized = new(new SKImageInfo(size, size, bitmap.ColorType, bitmap.AlphaType));

        lock (SkiaRenderGate.Sync)
        {
            using SKCanvas canvas = new(resized);
            canvas.Clear(BlankColor);
            canvas.DrawBitmap(bitmap, SKRect.Create(0, 0, size, size),
                new SKSamplingOptions(SKCubicResampler.Mitchell), paint: null);
        }

        return resized;
    }

    /// <summary>
    /// Draws all center-grid touch slots in one shot: composites the per-slot
    /// bitmaps into a single full-display image and issues ONE framebuffer write
    /// plus ONE refresh. Drawing slots individually instead triggers a full-display
    /// refresh per slot, so the screen visibly rebuilds slot-by-slot (tearing).
    /// This is the path proven by the video-streaming PoC. <paramref name="slotBitmaps"/>
    /// is indexed by slot number; null entries keep the cleared background.
    /// </summary>
    public virtual async Task DrawTouchSlotsAtomic(IReadOnlyList<SKBitmap> slotBitmaps, bool refresh = true)
    {
        if (slotBitmaps == null || slotBitmaps.Count == 0) return;
        if (Displays == null || !Displays.TryGetValue("center", out var center)) return;

        using var full = new SKBitmap(new SKImageInfo(center.Width, center.Height,
            SKColorType.Bgra8888, SKAlphaType.Premul));

        // Composit the per-slot bitmaps under the shared render gate so this draw can
        // never overlap a per-button render/convert on another thread (see
        // SkiaRenderGate / docs/CRASH_ANALYSIS_ACCESS_VIOLATION.md, measure 1). The
        // lock covers only the synchronous Skia work — the device I/O below is awaited
        // outside it.
        lock (SkiaRenderGate.Sync)
        {
            using var canvas = new SKCanvas(full);
            canvas.Clear(BlankColor);
            for (var slot = 0; slot < slotBitmaps.Count; slot++)
            {
                var bmp = slotBitmaps[slot];
                if (bmp == null) continue;
                // Into the key's rectangle rather than at its corner: a caller-supplied
                // tile of the wrong size would otherwise spill over its neighbours. Slots past
                // the grid are the side strips, which share this buffer where a device has them.
                SKRectI? slotRect = slot < Columns * Rows ? GetKeyRect(slot) : GetSideStripRect(slot);
                if (slotRect is not { } rect) continue;
                canvas.DrawBitmap(bmp, rect, new SKSamplingOptions(SKCubicResampler.Mitchell), paint: null);
            }
        }

        try
        {
            await DrawScreen("center", full, refresh);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"DrawTouchSlotsAtomic failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Exposes the unified-display canvas for subclasses that draw non-grid
    /// regions (e.g. the Razer side panels at x=0 / x=420).
    /// </summary>
    protected Task DrawCanvasRegion(string displayId, int width, int height, SKBitmap bitmap, int x, int y,
        bool autoRefresh = true)
        => DrawCanvas(displayId, width, height, bitmap, x, y, autoRefresh);

    /// <summary>
    /// Like <see cref="DrawCanvasRegion"/>, but skips the write when the panel already shows
    /// exactly these pixels there: the region was last written through this method with the
    /// same content and nothing has written over it since. For surfaces that many callers
    /// repaint without knowing whether their content changed — the side strips and the wheel
    /// screen (#462). Sending is the expensive part; hashing a strip costs microseconds.
    /// </summary>
    protected async Task DrawCanvasRegionIfChanged(string displayId, int width, int height, SKBitmap bitmap,
        int x, int y, bool autoRefresh = true)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        ulong hash;
        lock (SkiaRenderGate.Sync)
            hash = XxHash3.HashToUInt64(bitmap.GetPixelSpan());

        (string, SKRectI) key = (displayId, SKRectI.Create(x, y, width, height));
        lock (_writtenRegions)
        {
            if (_writtenRegions.TryGetValue(key, out ulong shown) && shown == hash)
                return;
        }

        long before = Interlocked.Read(ref _canvasWrites);
        await DrawCanvas(displayId, width, height, bitmap, x, y, autoRefresh);

        // Remember the content only when it is on the glass (a write without refresh is not
        // shown yet) and this was the only write meanwhile: another one may have landed after
        // it and covered the region.
        if (!autoRefresh || Interlocked.Read(ref _canvasWrites) != before + 1) return;

        lock (_writtenRegions)
            _writtenRegions[key] = hash;
    }

    /// <summary>
    /// Drops the remembered content of every region on <paramref name="displayId"/> that
    /// <paramref name="written"/> overlaps, or of all regions when <paramref name="displayId"/>
    /// is null. Counts the write for <see cref="DrawCanvasRegionIfChanged"/>.
    /// </summary>
    private void ForgetWrittenRegions(string displayId, SKRectI written)
    {
        Interlocked.Increment(ref _canvasWrites);

        lock (_writtenRegions)
        {
            if (_writtenRegions.Count == 0) return;

            if (displayId == null)
            {
                _writtenRegions.Clear();
                return;
            }

            foreach ((string Id, SKRectI Rect) region in _writtenRegions.Keys.ToList())
            {
                if (region.Id == displayId && region.Rect.IntersectsWith(written))
                    _writtenRegions.Remove(region);
            }
        }
    }

    /// <summary>Renders <paramref name="text"/> as a key-sized tile for
    /// <see cref="DrawTextButton"/>. The caller owns and disposes the bitmap.</summary>
    public SKBitmap RenderTextButton(string text)
    {
        if (string.IsNullOrEmpty(text))
            throw new ArgumentException("Text must not be null or empty.", nameof(text));

        return BitmapHelper.RenderTextToBitmap(text, KeySize, KeySize)
               ?? throw new Exception("The rendering of the text has failed.");
    }

    /// <summary>
    /// Shows a tile from <see cref="RenderTextButton"/> on a key. Sent only when the key does not
    /// already show it: a caller that re-asserts the tile against other key redraws costs a write
    /// only after something actually covered it (#465).
    /// </summary>
    public async Task DrawTextButton(int index, SKBitmap textButton)
    {
        ArgumentNullException.ThrowIfNull(textButton);
        if (index < 0 || index >= Columns * Rows)
            throw new Exception($"Key {index} is not a valid key");

        try
        {
            SKRectI rect = GetKeyRect(index);
            await DrawCanvasRegionIfChanged("center", rect.Width, rect.Height, textButton, rect.Left, rect.Top);
        }
        catch (TimeoutException ex)
        {
            // Device not Responding
            Console.WriteLine($"Timeout occurred: {ex.Message}");
        }
        catch (Exception ex)
        {
            // Other unexpected errors
            Console.WriteLine($"Unexpected error: {ex.Message}");
        }
    }

    /// <summary>
    /// Pixel size of the named display. Used by diagnostics/benchmarks to build a
    /// correctly-sized full-screen bitmap for <see cref="DrawScreen"/>. Returns
    /// (0,0) when the display is unknown.
    /// </summary>
    public (int Width, int Height) GetDisplaySize(string id = "center")
        => Displays != null && Displays.TryGetValue(id, out var d) ? (d.Width, d.Height) : (0, 0);

    /// <summary>
    /// Paints every display black — the gaps between the keys and the panel margins the key
    /// grid never reaches included. The panel keeps whatever was last written to it across an
    /// app restart or a device power-cycle, and a page repaint only covers the key rectangles,
    /// so on a gapped grid the remains of the previous picture (a screensaver frame, a test
    /// pattern) stay visible between the keys. Sent before the first frame of a session and
    /// again when the app hands the device back.
    /// </summary>
    public async Task ClearDisplays()
    {
        if (Displays == null) return;

        foreach ((string id, DisplayInfo display) in Displays)
        {
            if (display == null || display.Width <= 0 || display.Height <= 0) continue;

            try
            {
                using SKBitmap black = new(new SKImageInfo(display.Width, display.Height,
                    SKColorType.Bgra8888, SKAlphaType.Premul));

                lock (SkiaRenderGate.Sync)
                {
                    using SKCanvas canvas = new(black);
                    canvas.Clear(BlankColor);
                }

                await DrawScreen(id, black);
            }
            catch (TimeoutException ex)
            {
                // Same tolerance as every other draw path: a device that does not answer
                // must not abort bringing it up (or tearing it down).
                Console.WriteLine($"Timeout occurred: {ex.Message}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"ClearDisplays failed for '{id}': {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Draws the entire screen (display) identified by the given ID.
    /// </summary>
    public async Task DrawScreen(string id, SKBitmap bitmap, bool refresh = true)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        await DrawCanvas(id, 0, 0, bitmap, autoRefresh: refresh);
    }

    /// <summary>
    /// Pushes a pre-composed grid-region bitmap (Columns*KeySize × Rows*KeySize) to the "center"
    /// display at the touch grid's x-origin, leaving any side-strip regions of a unified
    /// buffer untouched. Used by the touch-page slide transition so a Razer's two side
    /// strips aren't clobbered. One framebuffer write + one refresh. The grid x-origin is
    /// <c>VisibleX[0]</c> here (unified 480-wide buffer); the CT overrides it to 0 because
    /// its "center" is a dedicated grid-only buffer.
    /// </summary>
    public virtual async Task DrawCenterGridRegion(SKBitmap gridBitmap, bool refresh = true)
    {
        ArgumentNullException.ThrowIfNull(gridBitmap);
        var xBase = VisibleX is { Length: > 0 } ? VisibleX[0] : 0;

        // The key overlays go on here rather than into the composed grids, so they stay in place
        // while a touch-page slide moves the keys below them.
        using SKBitmap composed = ComposeGridOverlays(gridBitmap);
        SKBitmap bitmap = composed ?? gridBitmap;
        await DrawCanvasRegion("center", bitmap.Width, bitmap.Height, bitmap, xBase, 0, refresh);
    }

    /// <summary>A copy of the grid region with every key's overlay drawn on it, or null when no key
    /// has one. The caller owns anything returned.</summary>
    private SKBitmap ComposeGridOverlays(SKBitmap grid)
    {
        if (KeyOverlay is not { } overlayAt) return null;

        lock (SkiaRenderGate.Sync)
        {
            SKBitmap composed = null;
            SKCanvas canvas = null;
            try
            {
                for (int i = 0; i < Columns * Rows; i++)
                {
                    if (overlayAt(i) is not { } overlay) continue;

                    if (composed == null)
                    {
                        composed = new SKBitmap(grid.Width, grid.Height);
                        canvas = new SKCanvas(composed);
                        canvas.DrawBitmap(grid, 0, 0, SKSamplingOptions.Default, paint: null);
                    }

                    SKRectI rect = GetKeyRectInGridRegion(i);
                    BitmapHelper.DrawDialLabelOverlay(canvas, overlay, rect.Left, rect.Top);
                }
            }
            finally
            {
                canvas?.Dispose();
            }

            return composed;
        }
    }

    /// <summary>
    /// Shows what was written to the key grid's display without a DRAW of its own (see the
    /// <c>show</c> argument of <see cref="DrawTouchButton"/>). Errors are logged, not thrown, like a
    /// key write's.
    /// </summary>
    public async Task ShowCenter()
    {
        try
        {
            await Refresh("center");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Showing the key grid failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Triggers a refresh (redraw) of the display.
    /// </summary>
    private async Task Refresh(string id)
    {
        if (Displays == null || !Displays.TryGetValue(id, out var displayInfo))
            throw new Exception($"Display '{id}' is not available on this device!");

        if (ShowDisplay(id))
            return;

        // DRAW uses its own path: a missing ACK is tolerated (see SendDrawAsync / #149).
        await SendDrawAsync(displayInfo.Id);
    }

    /// <summary>
    /// Retrieves device information (SERIAL and VERSION).
    /// </summary>
    public (byte[] serial, string version) GetInfo()
    {
        if (_connection == null || !_connection.IsReady)
            throw new DeviceNotConnectedException("Not connected!");

        var serialResponse = Send(Constants.Command.SERIAL);
        var versionResponse = Send(Constants.Command.VERSION);
        // The check above is a snapshot: the link can still drop before the answer arrives,
        // and a truncated reply must not be indexed into.
        if (versionResponse is not { Length: >= 3 })
            throw new DeviceNotConnectedException("The device did not report its firmware version.");

        var version = $"{versionResponse[0]}.{versionResponse[1]}.{versionResponse[2]}";

        return (serialResponse, version);
    }

    /// <summary>
    /// Sets the brightness level of the device.
    /// </summary>
    public virtual async Task SetBrightness(double value)
    {
        var byteValue = (int)Math.Clamp(
            Math.Round(value * Constants.MaxBrightness),
            0,
            Constants.MaxBrightness
        );

        await SendAsync(Constants.Command.SET_BRIGHTNESS, [(byte)byteValue]);
    }

    /// <summary>
    /// Sets the color of a button by its ID. A no-op on devices without addressable LED
    /// buttons — the reference driver throws there, but the shared controller drives this
    /// from the config's button list and a silent skip keeps every caller device-agnostic.
    /// </summary>
    public async Task SetButtonColor(Constants.ButtonType id, Color color)
    {
        if (!Geometry.HasLedButtons) return;

        byte key = 0;
        var found = false;

        foreach (var kv in Constants.Buttons)
        {
            if (kv.Value != id) continue;

            key = kv.Key;
            found = true;
            break;
        }

        if (!found)
            throw new Exception($"Invalid button ID: {id}");

        var r = color.R;
        var g = color.G;
        var b = color.B;
        var data = new[] { key, r, g, b };

        await SendAsync(Constants.Command.SET_COLOR, data);
    }

    /// <summary>
    /// Triggers a haptic vibration. A no-op on devices without a haptic motor: both call
    /// sites sit in the shared controller's touch handler, so gating here rather than there
    /// keeps a device with no motor from being sent SET_VIBRATION on every touch.
    /// </summary>
    public virtual void Vibrate(byte pattern = Constants.VibrationPattern.Short)
    {
        if (!Geometry.HasVibration) return;

        SendNoResponse(Constants.Command.SET_VIBRATION, [pattern]);
    }

    /// <summary>
    /// Per-button native haptic slot (DRV2605 effect, scheduled relative to touch-start).
    /// </summary>
    public readonly record struct HapticSlot(byte ButtonId, byte Sequence, byte EffectId, byte DelayMs, byte DurationMs);

    /// <summary>
    /// Enables firmware-side haptic feedback for touch buttons.
    /// Reverse-engineered op-code 0x2e — payload: [screen, 0x00, count, (btn, seq, fx, delay, dur) * count].
    /// </summary>
    public void EnableNativeHaptic(IReadOnlyList<HapticSlot> slots, byte screen = 0x4d)
    {
        if (slots == null || slots.Count == 0)
            throw new ArgumentOutOfRangeException(nameof(slots));

        var data = new byte[3 + (slots.Count * 5)];
        data[0] = screen;
        data[1] = 0x00;
        data[2] = (byte)slots.Count;
        var i = 3;
        foreach (var s in slots)
        {
            data[i++] = s.ButtonId;
            data[i++] = s.Sequence;
            data[i++] = s.EffectId;
            data[i++] = s.DelayMs;
            data[i++] = s.DurationMs;
        }

        SendNoResponse(Constants.Command.SET_HAPTIC, data);
    }

    /// <summary>
    /// Disables firmware-side haptic feedback (op-code 0x2e, payload [screen, 0x01]).
    /// </summary>
    public void DisableNativeHaptic(byte screen = 0x4d)
    {
        SendNoResponse(Constants.Command.SET_HAPTIC, [screen, 0x01]);
    }

    /// <summary>
    /// Sets the global haptic strength (0x00 = off … 0x04 = strongest).
    /// Op-code 0x19, payload [0x02, 0x03, 0x00, 0x0a, strength].
    /// </summary>
    public void SetHapticStrength(byte strength)
    {
        if (strength > 0x04)
            throw new ArgumentOutOfRangeException(nameof(strength), "Strength must be 0x00..0x04.");

        SendNoResponse(Constants.Command.SET_HAPTIC_STRENGTH, [0x02, 0x03, 0x00, 0x0a, strength]);
    }

    /// <summary>
    /// Performs a device reset.
    /// </summary>
    public void ResetDevice()
    {
        SendNoResponse(Constants.Command.RESET);
    }
}