using System.ComponentModel;
using System.Diagnostics;
using System.IO.Hashing;
using System.Threading;
using LoupixDeck.Localization;
using LoupixDeck.LoupedeckDevice;
using LoupixDeck.Models;
using LoupixDeck.Models.Extensions;
using LoupixDeck.Models.Layers;
using LoupixDeck.PluginSdk;
using LoupixDeck.Registry;
using LoupixDeck.Services;
using LoupixDeck.Services.FolderNavigation;
using LoupixDeck.Services.Macros;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Utils;

namespace LoupixDeck.Controllers;

/// <summary>
/// Device-agnostic controller orchestrating the services:
/// - loads/saves the per-device configuration,
/// - starts the device (concrete type chosen via <see cref="DeviceRegistry"/>),
/// - registers device events,
/// - forwards UI events to the corresponding services.
///
/// The class name is kept for source-history continuity (originally Live-S-only);
/// it now handles any device exposed via <see cref="IDeviceService"/>.
/// </summary>
public partial class LoupedeckLiveSController(
    IDeviceService deviceService,
    ICommandService commandService,
    IPageManager pageManager,
    IConfigService configService,
    IFolderNavigationService folderNav,
    IExclusiveModeService exclusiveMode,
    IFullDisplayRenderService fullDisplay,
    ISideStripProviderRegistry sideStripRegistry,
    IAssetService assetService,
    INativeHapticService nativeHapticService,
    Services.Animation.IAnimationScheduler animationScheduler,
    Services.Animation.IWallpaperAnimationManager wallpaperAnimation,
    Services.Animation.IButtonAnimationManager buttonAnimation,
    Services.Screensaver.IScreensaverManager screensaver,
    LoupedeckConfig config,
    DeviceRegistry.DeviceInfo deviceInfo,
    ResolvedDevice resolved,
    IServiceProvider serviceProvider,
    IDeviceRouter router,
    Services.History.IWorkspaceHistoryService history) : IDeviceController
{
    private readonly string _configPath = deviceInfo != null
        ? FileDialogHelper.GetConfigPath(deviceInfo, resolved?.Serial)
        : FileDialogHelper.GetConfigPath("config.json");

    /// <inheritdoc/>
    public string ConfigPath => _configPath;

    public IPageManager PageManager => pageManager;

    public LoupedeckConfig Config => config;

    /// <summary>True for devices with the two 60×270 side displays (Razer / Loupedeck CT).
    /// Lets the UI tell a side-strip touch button apart from a normal grid button.</summary>
    public bool HasSideStrips => deviceService.Device?.HasSideStrips == true;

    /// <summary>Dials the device has.</summary>
    public int DialCount => deviceService.Device?.RotaryCount ?? 0;

    /// <summary>
    /// Edge length of one centre-grid key in device pixels — the calibrated size, so a tile
    /// rendered here is the size <c>DrawKey</c> will accept. Read from the config rather
    /// than from the live device so it is correct before the device has connected.
    /// </summary>
    private int KeySize => config?.EffectiveKeyCalibration.KeySize ?? DeviceGeometry.Default.KeySize;

    /// <summary>Width of one side display strip in device pixels.</summary>
    private int StripWidth => deviceInfo?.Geometry.StripWidth ?? DeviceGeometry.Default.StripWidth;

    /// <summary>Height of a side strip — it spans the full panel height.</summary>
    private int StripHeight => deviceInfo?.Geometry.PanelHeight ?? DeviceGeometry.Default.PanelHeight;

    private volatile bool _isDeviceOff;
    public bool IsDeviceOff => _isDeviceOff;

    /// <inheritdoc />
    public bool IsDeviceConnected => deviceService.Device?.IsConnected == true;

    /// <inheritdoc />
    public event EventHandler DeviceConnected;

    // 0 = idle, 1 = a reconnect is running. Guards RequestReconnect so overlapping hot-plug
    // ticks (and the device's own auto-reconnect loop) can't pile up port tear-downs.
    private int _reconnectInFlight;

    /// <inheritdoc />
    public void RequestReconnect()
    {
        if (System.Threading.Interlocked.CompareExchange(ref _reconnectInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try { deviceService.ReconnectDevice(); }
            catch (Exception ex) { Console.WriteLine($"[HotPlug] reconnect failed: {ex.Message}"); }
            finally { System.Threading.Interlocked.Exchange(ref _reconnectInFlight, 0); }
        });
    }

    /// <summary>
    /// True while the off state was entered by the host suspending, not by the user. The
    /// hardware power-cycles across a suspend, so the next connect is proof the device is
    /// back and must be switched on again — without waiting for a resume event the OS may
    /// never deliver (Modern Standby / S0, issue #195). A user-toggled off device keeps
    /// this false and stays blank across the same reconnect.
    /// </summary>
    private volatile bool _blankedForSuspend;

    /// <summary>
    /// True while the off state was entered because the host's monitors went dark (#382) or its
    /// session was locked (#522). Only this off state is undone when the host is back; a device
    /// the user turned off stays off.
    /// </summary>
    private volatile bool _blankedForDisplays;

    /// <summary>The session lock state last reported through <see cref="HandleSessionLock"/>.</summary>
    private volatile bool _sessionLocked;

    /// <summary>The monitor state last reported through <see cref="HandleDisplaysOff"/> and
    /// <see cref="HandleDisplaysOn"/>.</summary>
    private volatile bool _displaysOn = true;

    /// <summary>Whether the host's desktop screen saver runs, as last reported through
    /// <see cref="HandleDesktopScreenSaver"/>.</summary>
    private volatile bool _desktopScreenSaver;

    /// <summary>True while the screensaver plays because the desktop screen saver runs, so its
    /// end stops it again. Cleared whenever the screensaver stops for any reason.</summary>
    private volatile bool _screensaverForDesktop;

    /// <summary>True while the display brightness is lowered because the host is idle and the
    /// device is set to dim rather than turn off (#382).</summary>
    private volatile bool _dimmedForDisplays;

    /// <summary>The display brightness to apply now: the configured one, lowered while dimmed
    /// for the host (never raised by a dim level above it).</summary>
    private double EffectiveBrightness => (_dimmedForDisplays
        ? Math.Min(config.DisplaysOffDimBrightness, config.Brightness)
        : config.Brightness) / 100.0;

    /// <summary>Who switched the device off.</summary>
    private enum OffReason
    {
        User,
        Suspend,
        Displays
    }

    // True while the full-display screensaver owns the display (issue #120). Like
    // _isDeviceOff, this gates the controller's own redraw paths so dynamic text /
    // side-strip provider frames don't paint over the video. NOT the plugin exclusive
    // mode (that stays reserved for plugin takeovers).
    private volatile bool _screensaverActive;

    // True while a plugin owns the whole display via the raw full-display renderer path (issue
    // #124, e.g. video streaming). Gates the controller's own redraw paths exactly like
    // _screensaverActive so dynamic text / side-strip frames don't paint over the plugin's frames.
    private volatile bool _fullDisplayActive;

    // True while folder navigation was already active on the previous OnFolderStateChanged
    // call. Distinguishes "just entered folder mode" (blank the strips once) from "moved
    // between entries within an already-open folder" (repaint the grid only).
    private volatile bool _folderModeWasActive;

    // Depth counter, >0 for the duration of any in-flight ApplyActiveWorkspace call(s).
    // StopDisplayTakeoversAsync (called from inside it) closes an open folder via ExitAll,
    // which fires OnFolderStateChanged synchronously before BindActiveWorkspaceTouchPages has
    // rebound the new workspace's pages — its "folder left" repaint would then run against the
    // *new* workspace's half-applied state (wrong keys on KeyGridHasGaps devices, or a null
    // CurrentTouchButtonPage on a never-visited workspace) and race ApplyActiveWorkspace's own
    // full repaint on the UI thread. A depth counter rather than a bool: a rapid profile-then-
    // workspace switch can start a second ApplyActiveWorkspace call before the first's finally
    // runs, and a bool would let the inner call's finally clear the flag while the outer call
    // is still inside StopDisplayTakeoversAsync, reopening the race. ApplyActiveWorkspace is also
    // reachable synchronously from the device input thread (CommandService.ExecuteCommand does not
    // marshal a folder entry's OnPress to the UI thread), so the increment/decrement and the read
    // in OnFolderStateChanged all go through Interlocked/Volatile rather than a plain int.
    private int _workspaceApplyDepth;

    /// <summary>
    /// True while <see cref="ApplyActiveWorkspace"/> runs. It ends with one repaint of the page,
    /// the strips and the wheel, so the repaints its own steps trigger along the way — rotary pages
    /// reset, the touch page applied, takeovers ended, the video wallpaper swapped — are skipped:
    /// they drew each surface several times, partly with the workspace being left (#464).
    /// </summary>
    private bool WorkspaceApplying => Volatile.Read(ref _workspaceApplyDepth) > 0;

    // Serialises folder redraws and coalesces bursts. A live folder can announce a change every
    // few milliseconds (marquee, level meters, a dial turned quickly), and each redraw renders and
    // pushes the whole grid. Same scheme as the wheel and side-strip redraw gates.
    private readonly SemaphoreSlim _folderRedrawGate = new(1, 1);
    private long _folderRequestedGen;
    private long _folderDrawnGen;

    // The folder grid last sent (#440): each tile's pixel hash, the folder and device it went to
    // and that device's GridRegionWriteCount right after the send. While nothing else has written
    // to the grid since, a redraw sends only the tiles whose hash changed, and nothing when none
    // did. That is the common case of a folder announcing a change only its dials show, or one
    // tile: sending the grid is most of a redraw's cost (up to 45 ms on a Live S), rendering it is
    // a few milliseconds.
    private ulong[] _folderTileHashes;
    private Services.FolderNavigation.IFolderProvider _folderGridProvider;
    private LoupedeckDevice.Device.LoupedeckDevice _folderGridDevice;
    private long _folderGridWriteCount;

    // Tracks the slot index of the currently active touch contact. Set on the
    // first TOUCH_START of a finger-down sequence, cleared on TOUCH_END.
    private int? _activeTouchSlot;

    // Touch id of the finger holding the shrunk key (issue #627); the key itself is the
    // device's PressedButton. Null while no key is held down with press feedback on.
    private byte? _pressedTouchId;

    // The key each finger last started the play-on-touch animations of. The device repeats
    // TOUCH_START while a finger moves, and a repeat must not start them over.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<byte, TouchButton> _animatedTouches = new();

    // ───────── Plugin-override side strips (Razer) ─────────
    // Live session driving each side strip ([0]=Left, [1]=Right), or null. Created
    // when the side's current page is a PluginOverride page with a resolvable provider,
    // disposed when navigating away / the device is taken over. The provider+page the
    // session was created for are tracked so an idempotent refresh doesn't recreate it,
    // while a real page or binding change does.
    private readonly ISideStripSession[] _stripSession = new ISideStripSession[2];
    private readonly ISideStripProvider[] _stripProvider = new ISideStripProvider[2];
    private readonly RotaryButtonPage[] _stripPage = new RotaryButtonPage[2];
    private readonly string[] _stripBindingSig = new string[2];
    // The open plugin folder that owns the side's strip (#378), or null outside a folder. While
    // set, _stripSession holds the session that folder created (or null when it declined), so
    // drawing, animation and input reuse the plugin-override paths unchanged.
    private readonly Services.FolderNavigation.IFolderProvider[] _stripFolder =
        new Services.FolderNavigation.IFolderProvider[2];
    private readonly SemaphoreSlim[] _stripRedrawGate = [new(1, 1), new(1, 1)];
    private readonly long[] _stripRedrawGen = new long[2];
    private readonly long[] _stripDrawnGen = new long[2];
    private readonly long[] _stripLastDrawTick = new long[2];
    private const int StripMinRedrawMs = 33; // ~30 fps floor per strip

    // ───────── Segmented-mode per-segment providers (Razer) ─────────
    // In segmented strip mode a provider may render individual segments (e.g. an audio dial's
    // volume bar) while the host draws the other dials' labels. Kept separate from the
    // override session above so swipe stays default paging in segmented mode (only tap is
    // routed to the segment session). Rebuilt when the page object or the rotaries' command
    // bindings change (an editor edit), detected via _segmentBindingSig.
    private readonly ISideStripSession[] _segmentSession = new ISideStripSession[2];
    private readonly ISegmentStripProvider[] _segmentProvider = new ISegmentStripProvider[2];
    private readonly RotaryButtonPage[] _segmentPage = new RotaryButtonPage[2];
    private readonly string[] _segmentBindingSig = new string[2];

    private static int SideIndex(RotarySide side) => side == RotarySide.Right ? 1 : 0;

    public Task ClearDeviceState() => EnterOffState(OffReason.User);

    /// <summary>
    /// The host is suspending: blank the device exactly like the manual off, but remember
    /// that it was not the user's doing, so the next connect switches it back on (#195).
    /// A device the user had already turned off stays off across the suspend.
    /// </summary>
    public Task HandleSystemSuspend() => EnterOffState(OffReason.Suspend);

    /// <summary>The host's monitors went dark (#382).</summary>
    public Task HandleDisplaysOff()
    {
        _displaysOn = false;
        return ApplyHostIdleState();
    }

    /// <summary>The host's monitors are on again (#382).</summary>
    public Task HandleDisplaysOn()
    {
        _displaysOn = true;
        return ApplyHostIdleState();
    }

    /// <summary>
    /// The host's session was locked or unlocked (#522). Locked, the device goes dark like it
    /// does for the monitors, and a wake onto the lock screen keeps it dark; unlocked, it comes
    /// back unless the monitors still want it off. A device the user turned off stays off.
    /// </summary>
    public Task HandleSessionLock(bool locked)
    {
        _sessionLocked = locked;
        return ApplyHostIdleState();
    }

    /// <summary>The host's desktop screen saver started or ended (#382).</summary>
    public Task HandleDesktopScreenSaver(bool running)
    {
        _desktopScreenSaver = running;
        return ApplyHostIdleState();
    }

    /// <summary>
    /// Whether the host's idle state concerns the device: it follows the monitors, and the
    /// monitors are off or the desktop screen saver runs. A device set to play its screensaver
    /// with the desktop one does that instead while the monitors are still on (#382).
    /// </summary>
    private bool HostIsIdle() => config.TurnOffWithDisplays &&
                                 (!_displaysOn || (_desktopScreenSaver && !config.ScreensaverWithDesktop));

    /// <summary>
    /// Whether the host asks for a dark device: its idle state does (#382), or its session is
    /// locked (#522). A locked session always turns the device off, never only dims it, so that
    /// nothing but the controls set to run while the device is off can be used from the lock
    /// screen.
    /// </summary>
    private bool HostWantsOff() =>
        (HostIsIdle() && config.DisplaysOffAction == DisplaysOffAction.TurnOff) || HostIsLocked();

    /// <summary>Whether the session is locked and the device is set to turn off with it (#522).</summary>
    private bool HostIsLocked() => _sessionLocked && config.TurnOffWhenLocked;

    /// <summary>Whether the host's idle state asks for a dimmed device (#382).</summary>
    private bool HostWantsDim() => HostIsIdle() && config.DisplaysOffAction == DisplaysOffAction.Dim;

    /// <summary>Whether the screensaver should play along with the desktop screen saver (#382).</summary>
    private bool HostWantsScreensaver() => config.ScreensaverWithDesktop && _desktopScreenSaver && _displaysOn;

    /// <summary>
    /// Brings the device in line with the host's idle state: dark or dimmed while the host asks
    /// for it, marked so that only the host waking undoes it, and back to normal once it does;
    /// the screensaver playing while the desktop one runs, if set. A device the user turned off
    /// is left alone either way.
    /// </summary>
    private async Task ApplyHostIdleState()
    {
        if (HostWantsOff())
        {
            _dimmedForDisplays = false;
            await EnterOffState(OffReason.Displays);
            return;
        }

        if (_blankedForDisplays)
            await RestoreDeviceState();

        // Tracked even while the user has the device off, so switching it on lands on the right
        // brightness; only pushed while it is on.
        var dim = HostWantsDim();
        if (dim != _dimmedForDisplays)
        {
            _dimmedForDisplays = dim;
            if (!_isDeviceOff)
                await TryDeviceIo("dimming the display",
                    () => deviceService.Device?.SetBrightness(EffectiveBrightness) ?? Task.CompletedTask);
        }

        if (_isDeviceOff) return;

        if (HostWantsScreensaver())
        {
            // A screensaver the device's own idle countdown started is left to that countdown.
            if (screensaver.IsRunning) return;
            _screensaverForDesktop = true;
            screensaver.StartNow();
        }
        else if (_screensaverForDesktop)
        {
            _screensaverForDesktop = false;
            screensaver.StopRunning();
        }
    }

    private async Task EnterOffState(OffReason reason)
    {
        if (_isDeviceOff) return;
        _isDeviceOff = true;
        _blankedForSuspend = reason == OffReason.Suspend;
        _blankedForDisplays = reason == OffReason.Displays;
        // The device goes dark (or the machine suspends) — a held button's release will never
        // arrive, so nothing may keep waiting on it (#185).
        ReleaseAllPresses();
        // Disarm the screensaver while the device is manually off (don't run a video
        // against a blanked, brightness-0 display). RestoreDeviceState re-arms it.
        try { screensaver.Stop(); } catch { /* best effort */ }
        // A plugin full-display takeover (issue #124) is only paused, not released: the device
        // going off is a temporary state and the plugin keeps its producer warm, so the stream
        // resumes on RestoreDeviceState without the plugin having to re-enter.
        try { fullDisplay.SetPaused(true); } catch { /* best effort */ }
        // Stop any plugin-strip providers so their timers don't churn while off.
        DetachAllSideStripProviders();
        await PushBlankState();
    }

    /// <summary>
    /// Blanks the hardware: brightness to 0 and every LED button black. Split out of
    /// <see cref="ClearDeviceState"/> so a reconnect can re-apply it without touching the
    /// off-state bookkeeping (issue #195).
    /// </summary>
    /// <returns>True when everything reached the hardware. A dead handle swallows writes
    /// or throws halfway, and the caller must not treat that as a painted device.</returns>
    private async Task<bool> PushBlankState()
    {
        try
        {
            var device = deviceService.Device;
            // A device that is not connected discards every write silently (PR #219), so
            // without this the method would report a blanked device having sent nothing.
            if (device is not { IsConnected: true }) return false;
            await device.SetBrightness(0);

            // The controls that still work while the device is off stay visible, dimmed, so it
            // is clear which ones they are (#522). Not during a system sleep: nothing runs then,
            // and a panel left lit overnight would only suggest otherwise.
            var showActive = !_blankedForSuspend;
            var activeKeys = showActive ? ActiveWhenOffTouchButtons() : [];
            var leftStrip = showActive ? RenderActiveWhenOffStrip(RotarySide.Left) : null;
            var rightStrip = showActive ? RenderActiveWhenOffStrip(RotarySide.Right) : null;

            if (config.SimpleButtons != null)
            {
                foreach (var btn in config.SimpleButtons)
                {
                    if (btn == null) continue;
                    await device.SetButtonColor(btn.Id, LedColourWhileOff(btn));
                }
            }

            if (activeKeys.Count > 0 || leftStrip != null || rightStrip != null)
            {
                // Drawn while the brightness is still at 0, so the page that was showing never
                // flashes up before the screen is cleared.
                await device.ClearDisplays();
                foreach (var key in activeKeys)
                    await device.DrawTouchButton(key, config, refresh: false);
                await PushOffStateStrip(device, RotarySide.Left, leftStrip);
                await PushOffStateStrip(device, RotarySide.Right, rightStrip);
                await device.SetBrightness(Math.Min(OffStateBrightness, config.Brightness / 100.0));
            }
            // Firmware-side native haptic (0x2e) is no longer used — haptic runs through
            // the software Vibrate() pulse, which only fires on an actual touch, so a dark
            // display never buzzes. The 0x2e disable is intentionally not sent: it wedges
            // the firmware haptic engine / can freeze the display (see docs/NATIVE_HAPTIC.md).
            // The link can also drop mid-push, which costs no exception now that a write onto a
            // dead connection is a no-op — so the state of the link decides, not reaching the end.
            return device.IsConnected;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Blanking the device failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Display brightness for the controls still shown while the device is off (#522).</summary>
    private const double OffStateBrightness = 0.1;

    /// <summary>LED level for the buttons still lit while the device is off (#522). Lower than the
    /// display's, because an LED driven at a tenth of its output still looks far brighter than
    /// a tenth.</summary>
    private const double OffStateLedLevel = 0.05;

    /// <summary>What an LED button shows while the device is off: its colour, dimmed, when it
    /// still runs and the host is not asleep; dark otherwise (#522).</summary>
    private Avalonia.Media.Color LedColourWhileOff(SimpleButton button) =>
        !_blankedForSuspend && button.EnableWhenOff
            ? DimColour(button.ButtonColor)
            : Avalonia.Media.Colors.Black;

    /// <summary>
    /// The side's strip as it would show, with only the labels of the dials that still run while
    /// the device is off left in; null when there are none, or something other than the page owns
    /// the strips (#522). A strip is drawn in one band per dial, top to bottom, in every strip
    /// mode, so the bands are cut out by position.
    /// </summary>
    private SkiaSharp.SKBitmap RenderActiveWhenOffStrip(RotarySide side)
    {
        if (deviceService.Device is not { HasSideStrips: true }) return null;
        if (folderNav.IsActive || exclusiveMode.Owns(ExclusiveControlScope.SideDisplays)) return null;

        var page = pageManager.GetCurrentRotaryPage(side);
        var dials = page?.RotaryButtons;
        if (dials == null || dials.Count == 0 || !dials.Any(d => d is { EnableWhenOff: true })) return null;

        // No live plugin sessions: they are detached while the device is off.
        using var strip = RenderStripFor(page, side, useSessions: false);
        if (strip == null) return null;

        var masked = new SkiaSharp.SKBitmap(strip.Info);
        lock (Utils.SkiaRenderGate.Sync)
        {
            using var canvas = new SkiaSharp.SKCanvas(masked);
            canvas.Clear(SkiaSharp.SKColors.Black);
            var band = (float)strip.Height / dials.Count;
            for (var i = 0; i < dials.Count; i++)
            {
                if (dials[i] is not { EnableWhenOff: true }) continue;
                var rect = new SkiaSharp.SKRect(0, i * band, strip.Width, (i + 1) * band);
                canvas.DrawBitmap(strip, rect, rect);
            }
        }

        return masked;
    }

    /// <summary>Sends a strip from <see cref="RenderActiveWhenOffStrip"/> and frees it.</summary>
    private static async Task PushOffStateStrip(LoupedeckDevice.Device.LoupedeckDevice device, RotarySide side,
        SkiaSharp.SKBitmap strip)
    {
        if (strip == null) return;
        using (strip)
        {
            await device.DrawTouchSlot(side == RotarySide.Left
                ? LoupedeckDevice.Device.RazerStreamControllerDevice.LeftSideIndex
                : LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex, strip);
        }
    }

    /// <summary>The current page's touch keys that still run while the device is off. Empty
    /// while something other than the page owns the grid.</summary>
    private List<TouchButton> ActiveWhenOffTouchButtons()
    {
        if (folderNav.IsActive || _fullDisplayActive || exclusiveMode.Owns(ExclusiveControlScope.TouchButtons))
            return [];

        var slots = deviceService.Device is { } device ? device.Columns * device.Rows : 0;
        return config.CurrentTouchButtonPage?.TouchButtons?
            .Where(b => b != null && b.EnableWhenOff && b.Index >= 0 && b.Index < slots)
            .ToList() ?? [];
    }

    /// <summary>An LED colour at <see cref="OffStateLedLevel"/>. A channel that is lit stays at
    /// least 1, so a dim colour does not go out altogether.</summary>
    private static Avalonia.Media.Color DimColour(Avalonia.Media.Color colour)
    {
        static byte Dim(byte channel) =>
            channel == 0 ? (byte)0 : (byte)Math.Max(1, Math.Round(channel * OffStateLedLevel));
        return Avalonia.Media.Color.FromRgb(Dim(colour.R), Dim(colour.G), Dim(colour.B));
    }

    /// <summary>
    /// Switches the device back on: brightness, LED colours, the current touch page and the
    /// side strips. The off state is cleared before the push because the draw paths below read
    /// it, and put back when nothing reached the hardware — a push that dies partway, or one
    /// onto a link that is down, must not leave the controller convinced the device is on and
    /// painted. That belief is what makes every later repaint a no-op (issue #195), and here it
    /// would also make the on/off toggle a dead button: the device stays dark while the
    /// controller thinks it is on, so pressing again only turns it "off" again.
    /// </summary>
    public async Task RestoreDeviceState()
    {
        if (!_isDeviceOff) return;

        var wasBlankedForSuspend = _blankedForSuspend;
        var wasBlankedForDisplays = _blankedForDisplays;
        _isDeviceOff = false;
        _blankedForSuspend = false;
        _blankedForDisplays = false;
        // Anything still tracked from before the device went off is stale by definition (#185).
        ReleaseAllPresses();

        if (await PushFullState()) return;

        // Back to exactly the state we came from. A device blanked by a suspend or by the monitors
        // keeps that mark, so the next connect still takes it online by itself; a device the user
        // turned off stays off, and the user can press on again once it is reachable.
        Console.WriteLine("Switching the device on failed — nothing reached the hardware, staying off.");
        _isDeviceOff = true;
        _blankedForSuspend = wasBlankedForSuspend;
        _blankedForDisplays = wasBlankedForDisplays;
    }

    /// <summary>
    /// Pushes the complete visible state — brightness, LED colours, the current touch page,
    /// the side strips and the firmware haptic — to the hardware. Split out of
    /// <see cref="RestoreDeviceState"/> so a reconnect can re-push it without the off-state
    /// guard (issue #195).
    /// </summary>
    /// <returns>True when the whole picture reached the hardware. A push that dies partway
    /// (brightness through, touch buttons not) leaves exactly the wrong picture #195 reports,
    /// so the caller has to be able to tell.</returns>
    private async Task<bool> PushFullState()
    {
        try
        {
            var device = deviceService.Device;
            // A device that is not connected discards every write silently (PR #219). Without
            // this the whole push would run through without a byte going out and still report
            // success — clearing _blankedForSuspend and _isDeviceOff on a device nothing was
            // painted on, which is exactly the state issue #195 could only leave by a manual
            // off/on toggle. It matters most on the resume path, where HandleSystemResume pushes
            // in a retry loop while the link is still being rebuilt.
            if (device is not { IsConnected: true }) return false;
            await device.SetBrightness(EffectiveBrightness);
            if (config.SimpleButtons != null)
            {
                foreach (var btn in config.SimpleButtons)
                {
                    if (btn == null) continue;
                    await device.SetButtonColor(btn.Id, FnLed(btn));
                }
            }
            // A paused full-display takeover (issue #124) still owns the display: resume its frames
            // instead of repainting the page over them. The screensaver stays disarmed while a
            // plugin owns the display, so there is nothing to re-arm here either.
            if (_fullDisplayActive)
            {
                try { fullDisplay.SetPaused(false); } catch { /* best effort */ }
                nativeHapticService.Apply();
                return device.IsConnected;
            }

            // The device kept the picture it had before (its boot image after a power-cycle,
            // the last screensaver frame after a restart), and the page below only covers the
            // key rectangles — so wipe the panel first.
            await device.ClearDisplays();

            await DrawCurrentTouchPageButtons(device);
            await RedrawSideStrips();
            // Re-program firmware haptic from the persisted config.
            nativeHapticService.Apply();
            // Device is back on — resume screensaver idle monitoring.
            try { screensaver.Arm(); } catch { /* best effort */ }
            // The link can also drop mid-push, which costs no exception now that a write onto a
            // dead connection is a no-op — so the state of the link decides, not reaching the end.
            return device.IsConnected;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Pushing the device state failed: {ex.Message}");
            return false;
        }
    }

    public Task ToggleDeviceState() => _isDeviceOff ? RestoreDeviceState() : ClearDeviceState();

    // ───────── Reconnect / system resume (issue #195) ─────────

    /// <summary>Serializes the state re-push so an auto-reconnect, the Settings "Reconnect"
    /// button and a system resume can't paint over each other.</summary>
    private readonly SemaphoreSlim _resyncGate = new(1, 1);

    /// <summary>Number of re-pushes running or waiting. One may queue behind the running
    /// one — a request that arrives mid-push must not be dropped, because it may be the
    /// one carrying the newer state (#195) — further requests would only repaint the same
    /// picture a third time and are skipped.</summary>
    private int _resyncWaiters;

    /// <summary>Time given to a freshly established link before the first frame goes out.
    /// The connect event fires before the read thread is up, so an immediate draw would
    /// wait on a response nobody reads yet.</summary>
    private const int ReconnectSettleMs = 1500;

    /// <summary>How long a resume keeps trying to rebuild the link. Three fixed tries were
    /// enough for an S3 wake, where the port is usually back before we even ask. A resume
    /// from hibernate or hybrid sleep re-enumerates USB during a firmware POST while the
    /// kernel image is still coming off disk, so the port can stay away far longer (#195).</summary>
    private static readonly TimeSpan ResumeReconnectWindow = TimeSpan.FromSeconds(30);

    // Counts the connects the controller has seen, and records the one the device was last fully
    // pushed for. A resume rebuilds the link, whose connect event re-pushes the state, and then
    // re-pushes it once more itself in case the connect event came first; this lets whichever of
    // the two comes second see the first one landed. -1: nothing pushed yet.
    private int _connectSerial;
    private int _pushedConnectSerial = -1;

    public Task ResyncDeviceState() => ResyncDeviceState(skipIfConnectedSince: null);

    /// <summary>Re-pushes the device state. With <paramref name="skipIfConnectedSince"/> it is
    /// skipped when the device connected again after that connect serial and its push for that
    /// connect landed. A link that did not come back keeps the push: the old one may still work,
    /// and the device it reaches is still blanked for the suspend.</summary>
    private async Task ResyncDeviceState(int? skipIfConnectedSince)
    {
        // One push running plus one queued is enough to cover every ordering; anything
        // beyond that would repaint an identical picture.
        if (Interlocked.Increment(ref _resyncWaiters) > 2)
        {
            Interlocked.Decrement(ref _resyncWaiters);
            return;
        }

        try
        {
            await _resyncGate.WaitAsync();
            try
            {
                var connectSerial = Volatile.Read(ref _connectSerial);
                if (skipIfConnectedSince is { } since && connectSerial > since &&
                    _pushedConnectSerial == connectSerial && deviceService.Device is { IsConnected: true })
                    return;

                // The device power-cycled while the host slept, so it is physically back
                // on — leaving it in the suspend-blanked state would repaint black and
                // require the manual off/on toggle (#195). A user-off device stays blank.
                // A device set to follow the monitors stays dark while they are still off after
                // the wake; the mark moves over so the monitors waking switches it on (#382).
                if (_blankedForSuspend && HostWantsOff())
                {
                    _blankedForSuspend = false;
                    _blankedForDisplays = true;
                }

                // A device the monitors blanked comes back with them, here when their wake arrived
                // while the link was still down.
                var takeOnline = _blankedForSuspend || (_blankedForDisplays && !HostWantsOff());

                var pushed = (takeOnline || !_isDeviceOff)
                    ? await PushFullState()
                    : await PushBlankState();

                // A push into a dead handle fails silently or stops halfway. Clearing the
                // suspend mark anyway would leave the controller convinced the device is on
                // and painted, and nothing would ever repaint it — that is what still forced
                // the manual off/on toggle after a wake. So the mark survives a failed push
                // and the next connect (auto-reconnect or resume retry) tries again.
                if (!pushed) return;

                _pushedConnectSerial = connectSerial;

                if (takeOnline)
                {
                    _blankedForSuspend = false;
                    _blankedForDisplays = false;
                    _isDeviceOff = false;
                    ReleaseAllPresses();
                }
            }
            finally
            {
                _resyncGate.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _resyncWaiters);
        }
    }

    /// <summary>
    /// The serial link came back — after the device's own auto-reconnect, the Settings
    /// "Reconnect" button, or a system resume. The hardware kept nothing across the
    /// power cycle (the display still shows its boot image and the LEDs their boot
    /// colours), so the full state has to go out again; restoring only the transport is
    /// what left the device blank in issue #195.
    /// </summary>
    private void OnDeviceConnected(object sender, ConnectionEventArgs e)
    {
        // Whichever of this push and a resume's own comes second finds the first one landed.
        var connectSerialBefore = Interlocked.Increment(ref _connectSerial) - 1;

        // Raised from inside the connect call, i.e. before the read thread runs — hop off
        // that thread and let the link settle before drawing.
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            // Announced before the settle delay, not after the re-push: a device the shell is
            // still holding back should appear as soon as it is reachable, and it must appear
            // even if the re-push then fails.
            DeviceConnected?.Invoke(this, EventArgs.Empty);
            await Task.Delay(ReconnectSettleMs);
            await ResyncDeviceState(skipIfConnectedSince: connectSerialBefore);
        });
    }

    public async Task HandleSystemResume()
    {
        // Give the USB stack time to re-enumerate the device after wake.
        await Task.Delay(1000);

        var device = deviceService.Device;
        if (device == null)
            return;

        // Start and end of the resume reconnect, so a log shows where a wake falls against
        // hot-plug detaches and attaches (#536).
        Console.WriteLine($"[Resume] Reconnecting '{resolved?.ScopeKey}' (device #{device.InstanceId}) after wake.");

        // The handle the device woke up with is dead even when the OS still lists the port
        // and the handle still reports itself as open — writes then go nowhere. So the link
        // is torn down and rebuilt unconditionally (its connect event does the re-push),
        // never skipped just because the stale handle still looks healthy. The port can
        // need a few seconds to come back, so we keep trying for the whole window rather
        // than giving up after a fixed number of tries.
        var connectSerialBefore = Volatile.Read(ref _connectSerial);
        var deadline = Environment.TickCount64 + (long)ResumeReconnectWindow.TotalMilliseconds;
        var retryDelayMs = 1000;

        while (true)
        {
            try
            {
                // Blocking: port tear-down, DTR probe and handshake add up to ~2 s, and
                // this runs on the UI thread (power event → dispatcher).
                await Task.Run(deviceService.ReconnectDevice);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Resume] reconnect failed: {ex.Message}");
            }

            if (device.IsConnected || Environment.TickCount64 >= deadline) break;

            await Task.Delay(retryDelayMs);
            retryDelayMs = Math.Min(retryDelayMs * 2, 4000);
        }

        Console.WriteLine(device.IsConnected
            ? $"[Resume] '{resolved?.ScopeKey}' (device #{device.InstanceId}) connected after wake."
            : $"[Resume] '{resolved?.ScopeKey}' (device #{device.InstanceId}) still not connected {ResumeReconnectWindow.TotalSeconds:0} s after wake.");

        // Re-push at the end instead of trusting the connect event to have done it: the resume
        // may land before or after the reconnect. Skipped when the connect event's push already
        // reached the device, which would otherwise be painted a second time.
        await Task.Delay(ReconnectSettleMs);
        await ResyncDeviceState(skipIfConnectedSince: connectSerialBefore);
    }

    /// <summary>How long the shutdown blanking may take before the process carries on
    /// regardless. A device that stopped answering must never hold up the exit — least of all
    /// during a system shutdown, where the OS gives the process a limited window.</summary>
    private static readonly TimeSpan ShutdownBlankTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Blanks the display, the backlight and the LED buttons on the way out. Synchronous by
    /// necessity — <see cref="Shutdown"/> is the last thing to run before the port is closed
    /// and the process exits, so the writes have to be on the wire by the time it returns.
    /// </summary>
    private void BlankDeviceForShutdown(LoupedeckDevice.Device.LoupedeckDevice device)
    {
        try
        {
            var buttons = config.SimpleButtons?.Where(b => b != null).ToList();

            var blanking = Task.Run(async () =>
            {
                await device.ClearDisplays();

                foreach (var button in buttons ?? [])
                    await device.SetButtonColor(button.Id, Avalonia.Media.Colors.Black);

                await device.SetBrightness(0);
            });

            if (!blanking.Wait(ShutdownBlankTimeout))
                Console.WriteLine("Shutdown blanking timed out — closing the port anyway.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Shutdown blanking failed: {ex.Message}");
        }
    }

    public void Shutdown()
    {
        // Let go of every tracked press first — after this the release events stop arriving (#185).
        ReleaseAllPresses();

        // Persist any last runtime state before we close.
        try { SaveConfig(); } catch (Exception ex) { Console.WriteLine($"Shutdown SaveConfig failed: {ex.Message}"); }

        // Stop plugin strips so their timers don't keep churning against a dead device.
        try { DetachAllSideStripProviders(); } catch { /* best effort */ }
        try { StopTapLookPoll(); } catch { /* best effort */ }

        // Stop the screensaver (and its idle timer) before halting the animation loop.
        try
        {
            screensaver.Started -= OnScreensaverStarted;
            screensaver.Stopped -= OnScreensaverStopped;
            fullDisplay.Started -= OnFullDisplayStarted;
            fullDisplay.Stopped -= OnFullDisplayStopped;
            screensaver.Stop();
        }
        catch { /* best effort */ }

        // Release any plugin full-display takeover (issue #124) so the plugin's OnStop runs and its
        // source leaves the scheduler before the animation loop is halted.
        try { fullDisplay.StopActive(); } catch { /* best effort */ }

        // The same for a plugin's page wallpaper.
        try { wallpaperAnimation.StopPluginPlayback(); } catch { /* best effort */ }

        // Detach the transition sources before halting the loop.
        try { UnregisterStripAnimationSource(); } catch { /* best effort */ }
        try { UnregisterPluginStripAnimationSource(); } catch { /* best effort */ }
        try { UnregisterPluginWheelAnimationSource(); } catch { /* best effort */ }
        try { UnregisterTouchAnimationSource(); } catch { /* best effort */ }

        // Halt the central animation loop so no frame is pushed to the gone device.
        try { animationScheduler.Stop(); } catch { /* best effort */ }

        var device = deviceService.Device;
        if (device != null)
        {
            device.OnButton -= OnSimpleButtonPress;
            device.OnTouch -= OnTouchButtonPress;
            device.OnRotate -= OnRotate;
            device.OnSwipe -= OnSwipe;
            device.OnWheelTouch -= OnWheelTouch;
            device.OnConnect -= OnDeviceConnected;

            // Hand the hardware back in a clean state: a black panel, no backlight and dark
            // LEDs. Without it the device keeps showing this session's last page for as long
            // as it stays powered, and the leftovers show through the next session's page.
            BlankDeviceForShutdown(device);

            // Close() suppresses the device's auto-reconnect loop and releases the port.
            try { device.Close(); } catch (Exception ex) { Console.WriteLine($"Shutdown device close failed: {ex.Message}"); }
        }

        // Unsubscribe app-level events so nothing tries to repaint the gone device.
        pageManager.TouchLayoutChanged -= OnTouchLayoutChanged;
        pageManager.OnRotaryPageChanged -= OnRotaryPageChanged;
        wallpaperAnimation.StripOwnerChanged -= OnStripOwnerChanged;
        folderNav.StateChanged -= OnFolderStateChanged;
        exclusiveMode.StateChanged -= OnExclusiveStateChanged;
        config.PropertyChanged -= ConfigOnPropertyChanged;
        ShutdownDialLabels();
        ShutdownDialValues();
        ShutdownRemoteLayers();

        // Detach from whichever workspace's pages we are currently bound to (issue #132).
        if (_boundTouchPages != null)
        {
            _boundTouchPages.CollectionChanged -= TouchButtonPagesOnCollectionChanged;
            foreach (var page in _boundTouchPages)
                page.PropertyChanged -= TouchButtonPageOnPropertyChanged;
            _boundTouchPages = null;
        }
    }

    /// <summary>
    /// Drops every cached button bitmap in the config, on every page of every workspace —
    /// not just the visible one. After a calibration change they are all the wrong size, and
    /// a stale one would surface on the next page switch: the slide animation composes its
    /// outgoing frame from these cached images rather than re-rendering them.
    /// </summary>
    private void InvalidateRenderedTouchButtons()
    {
        foreach (Profile profile in config.Profiles ?? [])
        foreach (Workspace workspace in profile?.Workspaces ?? [])
        foreach (TouchButtonPage page in workspace?.EnumerateTouchLayouts() ?? [])
        foreach (TouchButton button in page?.TouchButtons ?? [])
            if (button != null)
                button.RenderedImage = null;
    }

    /// <summary>
    /// Paints the current page's touch buttons onto a device that is not being repainted by
    /// anything else (start-up, reconnect, device-on). The page goes out as one region, which
    /// costs one framebuffer write and DRAW and also covers the gaps between keys.
    /// </summary>
    private async Task DrawCurrentTouchPageButtons(LoupedeckDevice.Device.LoupedeckDevice device)
    {
        var buttons = config.CurrentTouchButtonPage?.TouchButtons;
        if (device == null || buttons == null) return;

        // A video wallpaper repaints the whole panel itself; pushing the keys separately would
        // only tear against it.
        if (wallpaperAnimation.TryRedirectPageRedraw()) return;

        await device.DrawTouchGridRegion(buttons, config);

        pageManager.NotifyTouchLayoutDrawn();
    }

    public Task RedrawCurrentTouchPage() => RedrawCurrentTouchPage(refresh: true);

    /// <summary><paramref name="refresh"/> false sends the keys as last rendered instead of
    /// rendering them again; see <see cref="LoupedeckDevice.Device.LoupedeckDevice.DrawTouchGridRegion"/>.</summary>
    private async Task RedrawCurrentTouchPage(bool refresh)
    {
        if (await RedrawCurrentTouchGrid(refresh))
            await RedrawSideStrips();
    }

    /// <summary>
    /// Repaints the current page's touch grid without the side strips. Returns false when nothing
    /// may be painted right now, so the side strips are left alone as well.
    /// </summary>
    private async Task<bool> RedrawCurrentTouchGrid(bool refresh = true)
    {
        // No-op while something else owns the screen — the owner repaints when it
        // releases (device-off → RestoreDeviceState, folder/exclusive → their exit
        // handlers), so painting here would fight them.
        if (_isDeviceOff || folderNav.IsActive || _screensaverActive || _fullDisplayActive)
            return false;

        // A workspace switch ending a takeover would repaint the page being left first.
        if (WorkspaceApplying) return false;

        var device = deviceService.Device;
        if (device == null || config.CurrentTouchButtonPage?.TouchButtons == null)
            return false;

        // An exclusive provider suppresses only the surfaces it claimed (#127); the rest
        // of the page keeps rendering normally.
        if (!exclusiveMode.Owns(ExclusiveControlScope.TouchButtons))
        {
            // The page goes out as one region write. The region stops at the grid, so a
            // provider's side strips are untouched; a video wallpaper's next frame carries
            // the repainted keys instead.
            if (!wallpaperAnimation.TryRedirectPageRedraw())
                await device.DrawTouchGridRegion(config.CurrentTouchButtonPage.TouchButtons, config, refresh);
        }

        return true;
    }

    // ───────── Screensaver (issue #120) ─────────

    /// <summary>The screensaver took over the display: suppress our own redraws and stop the
    /// side-strip provider timers so their frames can't interleave with the video.</summary>
    private void OnScreensaverStarted()
    {
        _screensaverActive = true;
        try { DetachAllSideStripProviders(); } catch { /* best effort */ }
    }

    /// <summary>The screensaver released the display: repaint the active page (this also
    /// re-attaches the side-strip providers).</summary>
    private void OnScreensaverStopped()
    {
        _screensaverActive = false;
        _screensaverForDesktop = false;
        _ = RedrawCurrentTouchPage();
    }

    // ───────── Plugin full-display renderer (issue #124) ─────────

    /// <summary>A plugin took the whole display over via the raw full-display renderer: suppress our
    /// own redraws and stop the side-strip provider timers, exactly as for the screensaver.</summary>
    private void OnFullDisplayStarted()
    {
        _fullDisplayActive = true;
        UpdateRemotePages();
        try { DetachAllSideStripProviders(); } catch { /* best effort */ }
    }

    /// <summary>The plugin released the display: repaint the active page (this also re-attaches the
    /// side-strip providers).</summary>
    private void OnFullDisplayStopped()
    {
        _fullDisplayActive = false;
        UpdateRemotePages();
        _ = RedrawCurrentTouchPage();
    }

    /// <summary>
    /// While a plugin full-display takeover (issue #124) is active the device is fully owned: buttons
    /// have no normal function and any press ends the stream (mirroring the screensaver wake gesture).
    /// Returns true when the input was consumed for that purpose, so the caller must not run the normal
    /// action. Stops off the input thread so decoder teardown never stalls input handling.
    /// </summary>
    private bool StopFullDisplayOnInput()
    {
        if (!_fullDisplayActive)
            return false;

        _ = Task.Run(fullDisplay.StopActive);
        return true;
    }

    /// <summary>Ends any active full-display or exclusive-mode takeover, and closes an open folder.
    /// Called on a profile/workspace switch — the takeover (or folder) belonged to the workspace
    /// being left, and none of them auto-restarts (the owning plugin re-enters via its own command;
    /// a folder has no owner to re-enter). Safe to call when nothing is active.</summary>
    private async Task StopDisplayTakeoversAsync()
    {
        try
        {
            if (exclusiveMode.IsActive)
                exclusiveMode.Exit(exclusiveMode.Current);
        }
        catch (Exception ex) { Console.WriteLine($"StopDisplayTakeovers (exclusive) failed: {ex.Message}"); }

        try { fullDisplay.StopActive(); }
        catch (Exception ex) { Console.WriteLine($"StopDisplayTakeovers (full-display) failed: {ex.Message}"); }

        try
        {
            // A folder belonged to the workspace being left. The stack is separate from the
            // workspace on purpose, so nothing else pops it — GoHomeWorkspace does this too.
            if (folderNav.IsActive)
                await folderNav.ExitAll();
        }
        catch (Exception ex) { Console.WriteLine($"StopDisplayTakeovers (folder) failed: {ex.Message}"); }
    }

    /// <summary>
    /// True for the failure modes of a serial link that is gone or going: the port was taken by
    /// another process, the device was unplugged, the handle is open but stops answering. The
    /// <c>InvalidOperationException</c> is what SerialPort raises for a write onto a closed port,
    /// and <c>DeviceNotConnectedException</c> the device layer's own signal.
    /// </summary>
    private static bool IsTransportFailure(Exception ex) =>
        ex is TimeoutException
            or IOException
            or UnauthorizedAccessException
            or OperationCanceledException
            or InvalidOperationException
            or LoupixDeck.LoupedeckDevice.Device.DeviceNotConnectedException;

    /// <summary>
    /// Runs one write to the device so a dead link cannot take the caller down with it.
    /// Skipping the write when the link is known to be down (PR #219) only closed the obvious
    /// case: the readiness check is a snapshot, and a port that disappears between it and the
    /// queue worker's write — exactly the "another process holds the port for a moment" scenario,
    /// and equally an unplug or a device that stays silent — still runs the command into its
    /// timeout. From <see cref="Initialize"/> that exception travelled all the way out, where App
    /// drops the device from the registry and shuts the app down if it was the only one
    /// (issue #146); from an <c>async void</c> config/button handler it took the process with it.
    /// A lost frame is survivable, and the next connect re-pushes the whole picture through
    /// <see cref="ResyncDeviceState"/>. Only transport failures are swallowed — a config or
    /// model bug still surfaces.
    /// </summary>
    private static async Task TryDeviceIo(string what, Func<Task> io)
    {
        try
        {
            await io();
        }
        catch (Exception ex) when (IsTransportFailure(ex))
        {
            Console.WriteLine($"[Device] {what} skipped — the device is not reachable: {ex.Message}");
        }
    }

    public async Task Initialize(string port = null, int baudrate = 0)
    {
        if (port != null)
            Config.DevicePort = port;

        // A virtual device always runs on its virtual port; the USB re-detection below would
        // otherwise move it onto a real unit of the same model.
        bool isVirtual = VirtualDevice.IsVirtual(resolved);
        bool isRemote = deviceInfo?.IsRemote == true;
        bool isHid = deviceInfo?.IsHid == true;
        if (isVirtual && deviceInfo != null)
            Config.DevicePort = VirtualDevice.PortFor(deviceInfo);
        else if (isHid)
            // A HID device has no port. It is named by its USB ids and, among several, its serial number.
            Config.DevicePort = HidPort.For(deviceInfo.VendorId, deviceInfo.ProductId, resolved?.Serial);

        if (baudrate > 0)
            Config.DeviceBaudrate = baudrate;

        // Auto-detect path never sets baudrate, so the config would otherwise persist as 0
        // and Settings would show "0". Stamp the model's rate from the device registry, not
        // a literal: this used to write 115200 for every model regardless of what the device
        // actually runs at. A config that already holds a rate keeps it — an explicit value
        // is indistinguishable from an earlier stamp, so old configs are left exactly as they
        // are and can be re-stamped by clearing the field in Settings.
        if (Config.DeviceBaudrate <= 0)
            Config.DeviceBaudrate = deviceInfo?.Baudrate ?? LoupedeckDevice.Constants.DefaultBaudrate;

        // Stamp the active device's VID/PID (and serial) into the config so
        // subsequent launches load the right per-device file via ActiveDeviceResolver.
        if (deviceInfo != null)
        {
            Config.DeviceVid = deviceInfo.VendorId;
            Config.DevicePid = deviceInfo.ProductId;
        }

        if (!string.IsNullOrEmpty(resolved?.Serial))
            Config.DeviceSerial = resolved.Serial;

        // Re-detect the current port. The OS may have assigned a different
        // COM/ttyACM number since the last save (USB reconnect, suspend wake-up,
        // hub change). When the config knows this unit's serial, match on it first
        // so two identical devices can't steal each other's port; fall back to
        // VID/PID otherwise. Skip when the user just picked a port explicitly via
        // the resolver — that's an authoritative override.
        if (!isVirtual && !isRemote && !isHid && port == null && !string.IsNullOrEmpty(Config.DeviceVid) && !string.IsNullOrEmpty(Config.DevicePid))
        {
            try
            {
                var candidates = SerialDeviceHelper.ListSerialUsbDevices()
                    .Where(d =>
                        string.Equals(d.Vid, Config.DeviceVid, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(d.Pid, Config.DevicePid, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var current = (!string.IsNullOrEmpty(Config.DeviceSerial)
                                  ? candidates.FirstOrDefault(d =>
                                      string.Equals(d.NormalizedSerial, Config.DeviceSerial, StringComparison.OrdinalIgnoreCase))
                                  : null)
                              ?? candidates.FirstOrDefault();

                if (current != null && !string.IsNullOrEmpty(current.DevNode) &&
                    !string.Equals(current.DevNode, Config.DevicePort, StringComparison.Ordinal))
                {
                    Console.WriteLine($"[Port] {Config.DeviceVid}:{Config.DevicePid} moved {Config.DevicePort} → {current.DevNode}");
                    Config.DevicePort = current.DevNode;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Port] re-detection failed: {ex.Message}");
            }
        }

        // Start the device using the configuration
        deviceService.StartDevice(config.DevicePort, config.DeviceBaudrate);

        // The registry's folder grid (FolderGrid.From(DeviceGeometry)) and the live device
        // class are two declarations of the same fact. A future device added to the registry
        // with the wrong Columns/Rows would silently misplace the back button, so check them
        // against each other once, right here where the controller first sees the live device,
        // rather than on every folder repaint.
        LoupedeckDevice.Device.LoupedeckDevice liveDevice = deviceService.Device;
        if (liveDevice != null && !folderNav.Grid.Matches(liveDevice.Columns, liveDevice.Rows))
        {
            Console.WriteLine(
                $"[FolderGrid] {deviceInfo?.Name ?? liveDevice.GetType().Name}: registry grid " +
                $"{folderNav.Grid.Columns}x{folderNav.Grid.Rows} does not match the device's own grid " +
                $"{liveDevice.Columns}x{liveDevice.Rows}.");
        }

        // (The legacy root-level → page-0 wallpaper migration now lives in
        //  WallpaperAssetMigrator, which also moves wallpapers into the asset folder.)

        InitRemoteLayers();

        pageManager.TouchLayoutChanged += OnTouchLayoutChanged;
        folderNav.StateChanged += OnFolderStateChanged;
        exclusiveMode.StateChanged += OnExclusiveStateChanged;

        // Bind the active workspace's touch pages (per-page wallpaper property changes + the
        // collection itself). Factored so a workspace/profile switch can rebind onto the new
        // workspace's pages (issue #132).
        BindActiveWorkspaceTouchPages();

        await ApplyActiveProfileButtons();

        InitializeRotaryPages();
        ResetWheelPages();

        // Whatever the panel showed when the app last let go of it is still on the glass —
        // a screensaver frame covers the gaps between the keys, which no page repaint reaches.
        // So the whole panel goes black before the first frame of this session.
        await TryDeviceIo("clearing the panel", () => deviceService.Device.ClearDisplays());

        if (config.TouchButtonPages == null || config.TouchButtonPages.Count == 0)
        {
            await TryDeviceIo("adding the first touch page", () => pageManager.AddTouchButtonPage(true));
        }
        else
        {
            var startupIndex = config.StartupTouchPageIndex;
            if (startupIndex < 0 || startupIndex >= config.TouchButtonPages.Count)
                startupIndex = 0;
            config.CurrentTouchPageIndex = startupIndex;
            await TryDeviceIo("applying the startup touch page",
                () => pageManager.ApplyTouchPage(config.CurrentTouchPageIndex, true));

            // ApplyTouchPage early-returns here (the index was pre-set), so TouchLayoutChanged
            // does not fire — wire the current page's ItemChanged explicitly (tracked so a later
            // page/workspace switch detaches it cleanly).
            AttachTouchItemChanged(config.CurrentTouchButtonPage);

            await TryDeviceIo("drawing the startup touch page",
                () => DrawCurrentTouchPageButtons(deviceService.Device));
        }

        // Rotary selection is already set by InitializeRotaryPages (per side on
        // side-strip devices, where CurrentRotaryButtonPage/Both is intentionally null).
        config.CurrentRotaryButtonPage?.Selected = true;
        config.CurrentTouchButtonPage.Selected = true;

        config.PropertyChanged += ConfigOnPropertyChanged;
        WatchFnProfile();

        deviceService.Device.DitherFramebuffer = config.DitheringEnabled;
        await TryDeviceIo("setting the brightness",
            () => deviceService.Device.SetBrightness(EffectiveBrightness));

        // Re-apply the simple-button LED colours now that the device is fully initialised.
        // BUTTON0 is the device's boot status LED: the firmware holds it green during
        // start-up and only releases LED control after init (brightness/first draw), so
        // the colour set early in BuildSimpleButtons gets clobbered. Re-sending here (after
        // the firmware has released it) makes BUTTON0 honour its configured colour like the
        // others. See the bottom-left-button-always-green investigation.
        await TryDeviceIo("re-applying the LED colours", ReapplySimpleButtonColors);

        // Paint the initial segmented rotary labels onto the side strips (Razer).
        await TryDeviceIo("drawing the side strips", () => RedrawSideStrips());

        InitButtonEvents();
        InitDialLabels();
        UpdateRemotePages();
        StartTapLookPoll();

        // Save the initial configuration.
        SaveConfig();

        // Begin idle monitoring for the screensaver now that the device is fully up
        // and the startup page is drawn (issue #120). Any input resets the countdown.
        screensaver.Started += OnScreensaverStarted;
        screensaver.Stopped += OnScreensaverStopped;
        fullDisplay.Started += OnFullDisplayStarted;
        fullDisplay.Stopped += OnFullDisplayStopped;
        screensaver.Arm();

        await Task.CompletedTask;
    }

    private async Task ReapplySimpleButtonColors()
    {
        if (config.SimpleButtons == null) return;

        var device = deviceService.Device;
        if (device == null) return;

        foreach (var button in config.SimpleButtons)
        {
            if (button == null) continue;
            await device.SetButtonColor(button.Id, ShownLed(button));
        }
    }

    private void InitButtonEvents()
    {
        var device = deviceService.Device;
        device.OnButton += OnSimpleButtonPress;
        device.OnTouch += OnTouchButtonPress;
        device.OnRotate += OnRotate;
        device.OnSwipe += OnSwipe;
        device.OnWheelTouch += OnWheelTouch;
        // Wired only here, after Initialize has already drawn everything, so the very
        // first connect doesn't repaint a second time — every later connect does (#195).
        device.OnConnect += OnDeviceConnected;

        // Repaint the affected side strip whenever its rotary page changes.
        pageManager.OnRotaryPageChanged += OnRotaryPageChanged;

        // Repaint both strips when a video wallpaper takes their pixels over or hands them back.
        wallpaperAnimation.StripOwnerChanged += OnStripOwnerChanged;

        // Register the side-strip transition source on the central animation scheduler so
        // swipe-release and command/GUI-driven rotary page slides are paced centrally (#119).
        RegisterStripAnimationSource();
        RegisterPluginStripAnimationSource();
        RegisterPluginWheelAnimationSource();

        // Register the touch-page transition source on the same central scheduler.
        RegisterTouchAnimationSource();
    }

    /// <summary>
    /// Sets up the rotary pages for the active device. Devices with side strips
    /// (Razer) page their two dial columns independently, so each side gets its own
    /// page set; other devices keep the single shared page list.
    /// </summary>
    private void InitializeRotaryPages()
    {
        if (deviceService.Device?.HasSideStrips == true)
        {
            foreach (var side in new[] { RotarySide.Left, RotarySide.Right })
            {
                if (pageManager.GetRotaryPages(side).Count == 0)
                    pageManager.AddRotaryButtonPage(side, true);
                else
                    pageManager.ApplyRotaryPage(side, 0, true);
            }
            return;
        }

        if (config.RotaryButtonPages == null || config.RotaryButtonPages.Count == 0)
            pageManager.AddRotaryButtonPage(RotarySide.Both, true);
        else
            pageManager.ApplyRotaryPage(RotarySide.Both, 0, true);
    }

    private static RotarySide ToRotarySide(SideStrip strip) =>
        strip == SideStrip.Left ? RotarySide.Left : RotarySide.Right;

    /// <summary>
    /// Maps a global knob index (0–2 left, 3–5 right) to its dial column and the
    /// per-side 0-based index used inside a side page.
    /// </summary>
    private static (RotarySide Side, int LocalIndex) ResolveRotary(int globalIndex) =>
        globalIndex < 3
            ? (RotarySide.Left, globalIndex)
            : (RotarySide.Right, globalIndex - 3);

    /// <summary>
    /// Resolves the rotary button for a global knob index (0–5) against the active
    /// rotary page. On side-strip devices this picks the matching column's current
    /// page and the per-side local index; otherwise the shared page and the index
    /// as-is. The CT's centre wheel (index 6) resolves to the current touch page's
    /// <see cref="TouchButtonPage.Wheel"/> with a null Page, as it belongs to no rotary
    /// page. Returns null when no page/button is available.
    /// </summary>
    private (RotaryButtonPage Page, RotaryButton Button)? ResolveRotaryButton(int globalIndex)
    {
        RotaryButtonPage page;
        int localIndex;

        if (IsWheelIndex(globalIndex))
        {
            var wheel = config.CurrentWheelHost?.Wheel;
            return wheel == null ? null : (null, wheel);
        }

        if (deviceService.Device?.HasSideStrips == true)
        {
            var (side, local) = ResolveRotary(globalIndex);
            page = pageManager.GetCurrentRotaryPage(side);
            localIndex = local;
        }
        else
        {
            page = config.CurrentRotaryButtonPage;
            localIndex = globalIndex;
        }

        if (page?.RotaryButtons == null || localIndex < 0 || localIndex >= page.RotaryButtons.Count)
            return null;

        return (page, page.RotaryButtons[localIndex]);
    }

    private void OnSwipe(object sender, SwipeEventArgs e)
    {
        // Mark this device as the ambient target so any plugin (side-strip session,
        // exclusive provider) reached while handling this input acts on THIS device.
        using var _routerScope = router.Enter(serviceProvider);

        // Any hardware input resets the screensaver idle timer; when it stops a running
        // screensaver, that input was a "wake" gesture — consume it (no normal action).
        if (screensaver.NotifyActivity()) return;

        if (StopFullDisplayOnInput()) return;

        if (_isDeviceOff || exclusiveMode.Owns(ExclusiveControlScope.SideDisplays) ||
            _screensaverActive || _fullDisplayActive)
            return;

        var side = ToRotarySide(e.Side);

        // The finger belongs to a plugin that claimed its touch (#844): its way along the strip is
        // no swipe.
        if (IsStripTouchClaimed(side)) return;

        // A plugin-override strip owns its gestures: the provider decides whether to
        // page (via the context callbacks) or consume the swipe. Inside a folder that is the
        // folder's own strip session.
        if (IsPluginStripActive(side, out var session))
        {
            var direction = e.Direction == SwipeDirection.Up ? StripSwipeDirection.Up : StripSwipeDirection.Down;
            try { session.OnStripSwiped(direction); }
            catch (Exception ex) { Console.WriteLine($"Side-strip session swipe failed: {ex.Message}"); }
            return;
        }

        // The rotary pages are frozen while a folder is open.
        if (folderNav.IsActive)
            return;

        // Non-plugin strips: the finger-follow drag state machine (OnTouchButtonPress →
        // HandleStripDragEnd) owns paging and commits distance-based on release. Ignore
        // the device-layer swipe here so the page isn't changed twice (OnSwipe fires
        // just before the TOUCH_END that the drag machine consumes).
        if (StripAnimationApplicable(side))
            return;

        // Device swipe arrives on a background thread; marshal the bound-state page change
        // onto the UI thread, mirroring the GUI paging path.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (e.Direction == SwipeDirection.Up)
                pageManager.NextRotaryPage(side);
            else
                pageManager.PreviousRotaryPage(side);
        });
    }

    private async void OnRotaryPageChanged(RotarySide side, int previousIndex, int newIndex)
    {
        RefreshDialValues();

        // Only side-strip devices render rotary labels onto a strip.
        if (deviceService.Device?.HasSideStrips != true || side == RotarySide.Both)
            return;

        if (_isDeviceOff || exclusiveMode.Owns(ExclusiveControlScope.SideDisplays) ||
            folderNav.IsActive || _screensaverActive || _fullDisplayActive || WorkspaceApplying)
            return;

        try
        {
            EnsureStripAttachment(side);
            EnsureSegmentAttachment(side);
            await DrawSideStrip(side);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Side-strip redraw failed ({side}): {ex.Message}");
        }
    }

    private async void OnStripOwnerChanged()
    {
        if (WorkspaceApplying) return;

        try
        {
            await RefreshSideStrips();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Side-strip redraw after a video wallpaper change failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Renders the segmented label strip for one dial column (3 stacked 60×90 knob
    /// labels) and pushes it to the matching side panel region of the unified display.
    /// </summary>
    private async Task DrawSideStrip(RotarySide side)
    {
        // Any side-strip device, not just the Razer: the Loupedeck CT shares the Razer's
        // slot indexes (12/13) and routes them to its own framebuffer in DrawTouchSlot.
        var device = deviceService.Device;
        if (device is not { HasSideStrips: true })
            return;

        // An open plugin folder owns the strips (#378).
        if (folderNav.IsActive)
        {
            long probe = Services.Diagnostics.FolderRedrawProbe.Begin();
            SkiaSharp.SKBitmap folderStrip = RenderFolderStrip(side);
            Services.Diagnostics.FolderRedrawProbe.End("  strip render", probe);

            probe = Services.Diagnostics.FolderRedrawProbe.Begin();
            await PushStrip(side, folderStrip);
            Services.Diagnostics.FolderRedrawProbe.End("  strip send", probe);
            return;
        }

        var page = pageManager.GetCurrentRotaryPage(side);
        if (page == null) return;

        var slotIndex = side == RotarySide.Left
            ? LoupedeckDevice.Device.RazerStreamControllerDevice.LeftSideIndex
            : LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex;

        var slotButton = config.CurrentTouchButtonPage?.TouchButtons?.FindByIndex(slotIndex);

        // A playing video wallpaper rewrites the whole panel every frame, strips included, so a
        // strip pushed on its own would vanish with the next frame. Hand the video its content
        // instead, without the background, so the clip plays behind the labels. That one render
        // also makes the on-screen mirror, put back onto the background: rendering the strip a
        // second time would ask every plugin for its values and segments again.
        if (wallpaperAnimation.CarriesStrips)
        {
            var foreground = RenderStripFor(page, side, useSessions: true, drawBackground: false);
            var mirror = foreground == null
                ? null
                : BitmapHelper.ComposeStripOverBackground(foreground, config, side, StripWidth, StripHeight,
                    StripBackgroundFallback(page));
            slotButton?.RenderedImage = mirror;

            if (wallpaperAnimation.TryRedirectStripRedraw(side, foreground)) return;

            // The clip stopped in between: the mirror carries the background, so it is what to push.
            await device.DrawTouchSlot(slotIndex, mirror);
            return;
        }

        var strip = RenderStripFor(page, side, useSessions: true);

        // Mirror the strip onto the on-screen mask: the side-panel buttons bind to
        // their TouchButton.RenderedImage. The setter owns the bitmap's lifetime
        // (deferred dispose), so don't dispose it here — it's also read by the device
        // push below and held by the UI binding.
        slotButton?.RenderedImage = strip;

        await device.DrawTouchSlot(slotIndex, strip);
    }

    /// <summary>
    /// The colour a strip falls back to where its side has no wallpaper, as
    /// <see cref="RenderStripLocked"/> draws it: a free-draw canvas's own background, black otherwise.
    /// </summary>
    private static SkiaSharp.SKColor StripBackgroundFallback(RotaryButtonPage page) =>
        page.StripMode == StripMode.FreeDraw && page.StripCanvas != null
            ? page.StripCanvas.BackColor.ToSKColor()
            : SkiaSharp.SKColors.Black;

    /// <summary>
    /// Renders a single 60×270 strip bitmap for the given page and side, per its
    /// <see cref="StripMode"/>. <paramref name="useSessions"/> drives whether the live
    /// plugin/segment sessions (bound to the side's *current* page) contribute: the
    /// authoritative current-page render passes true; transient neighbour frames for a
    /// swipe animation pass false and render the page's own content as plain labels.
    /// <paramref name="drawBackground"/> false leaves out the wallpaper region behind the strip,
    /// for a strip composited over a video wallpaper.
    /// </summary>
    private SkiaSharp.SKBitmap RenderStripFor(RotaryButtonPage page, RotarySide side, bool useSessions,
        bool drawBackground = true)
    {
        // Every dial's adjustment value is resolved HERE, before anything takes
        // SkiaRenderGate.Sync. Resolving one calls into a plugin, which talks to its backend
        // (the audio plugin queries WASAPI), and the strip render holds the process-wide Skia
        // gate: pulling it from inside the gate blocks every other render in the app behind a
        // plugin's I/O, and lets the backend's own notification thread — which wants the gate to
        // repaint — deadlock against the render thread waiting on the backend. Inside the gate
        // the pulls are served from this snapshot, so they neither block nor re-enter.
        // A free-draw canvas reads dial values only for its indicator and dial-text layers and
        // skips the snapshot without one (#472).
        var idx = SideIndex(side);
        if (page.StripMode != StripMode.FreeDraw || ReadsDial(page.StripCanvas))
            _frameAdjustmentValues[idx] = SnapshotAdjustmentValues(page, side);

        // A tap look shown for the first time (page change, startup) is drawn here, outside the
        // gate like the values above; afterwards the poll keeps it current.
        if (useSessions && !WorkspaceApplying && ReferenceEquals(page, pageManager.GetCurrentRotaryPage(side)) &&
            TapLookFramesMissing(page, side))
            UpdateTapLookFrames(side);
        try
        {
            // A swipe draws the current and neighbour strips into every one of its frames.
            SkiaSharp.SKBitmap strip = RenderStripLocked(page, side, useSessions, drawBackground);
            strip?.SetImmutable();
            return strip;
        }
        finally
        {
            _frameAdjustmentValues[idx] = null;
        }
    }

    /// <summary>True when a free-draw strip canvas holds a visible layer that draws a dial's label or value.</summary>
    private static bool ReadsDial(TouchButton canvas) =>
        canvas?.Layers?.Any(l => l is { Visible: true } && BitmapHelper.ReadsDial(l)) == true;

    /// <summary>
    /// Per-side snapshot of the current frame's adjustment values, keyed by global knob index.
    /// Non-null only while <see cref="RenderStripFor"/> runs, which is what makes a pull from
    /// inside the render free of plugin I/O. A pull outside a render (a plugin polling on its
    /// own) finds no snapshot and resolves live.
    /// </summary>
    private readonly Dictionary<int, AdjustmentValue?>[] _frameAdjustmentValues = new Dictionary<int, AdjustmentValue?>[2];

    /// <summary>Resolves the adjustment value of every dial on the side's page, off the Skia gate.</summary>
    private Dictionary<int, AdjustmentValue?> SnapshotAdjustmentValues(RotaryButtonPage page, RotarySide side)
    {
        var buttons = page?.RotaryButtons;
        var snapshot = new Dictionary<int, AdjustmentValue?>(buttons?.Count ?? 0);
        if (buttons == null) return snapshot;

        for (var i = 0; i < buttons.Count; i++)
        {
            var dial = buttons[i];
            if (dial == null) continue;

            var globalIndex = side == RotarySide.Right ? i + 3 : i;
            snapshot[globalIndex] = ResolveDialAdjustmentValue(dial, globalIndex);
        }

        return snapshot;
    }

    private SkiaSharp.SKBitmap RenderStripLocked(RotaryButtonPage page, RotarySide side, bool useSessions,
        bool drawBackground)
    {
        // PluginOverride: a plugin provider renders the strip; FreeDraw: the page's
        // editable canvas; Segmented (default): the three adjacent dial labels.
        var valueFor = AdjustmentValueFor(page, side);

        return page.StripMode switch
        {
            StripMode.PluginOverride => useSessions
                ? RenderPluginStripOrFallback(page, side, drawBackground)
                : BitmapHelper.RenderRotaryStrip(page, config, StripWidth, StripHeight, side,
                    valueFor: valueFor, drawBackground: drawBackground),
            StripMode.FreeDraw => BitmapHelper.RenderStripCanvas(page.StripCanvas, config, StripWidth, StripHeight,
                side, drawBackground, ZoneDialFor(page, valueFor)),
            _ => useSessions
                ? BitmapHelper.RenderRotaryStrip(page, config, StripWidth, StripHeight, side,
                    (i, rc) => (_segmentSession[SideIndex(side)] as ISegmentStripSession)?.RenderSegment(i, rc) ?? false,
                    valueFor, drawBackground, TapImageFor(page, side))
                : BitmapHelper.RenderRotaryStrip(page, config, StripWidth, StripHeight, side,
                    valueFor: valueFor, drawBackground: drawBackground, tapImageFor: TapImageFor(page, side))
        };
    }

    /// <summary>
    /// Builds the per-zone dial a free-draw strip's indicator and dial-text layers draw: the
    /// label and value of the dial beside tap zone <c>zone</c> of this side's page.
    /// </summary>
    private static Func<int, DialRenderContext> ZoneDialFor(RotaryButtonPage page,
        Func<int, AdjustmentValue?> valueFor)
    {
        var buttons = page?.RotaryButtons;
        return zone =>
        {
            var dial = buttons != null && zone >= 0 && zone < buttons.Count ? buttons[zone] : null;
            return new DialRenderContext(dial?.DisplayText, valueFor?.Invoke(zone));
        };
    }

    /// <summary>
    /// Builds the per-dial value resolver the segmented strip draws as the adjustment
    /// indicator: for dial <c>localIndex</c> of this side's page, the value of the first of its
    /// three slots that holds an adjustment command. Null when the page has no dials, and null
    /// per dial when none of its commands is an adjustment command — then the dial keeps its
    /// plain static label.
    /// </summary>
    private Func<int, AdjustmentValue?> AdjustmentValueFor(RotaryButtonPage page, RotarySide side)
    {
        var buttons = page?.RotaryButtons;
        if (buttons == null || buttons.Count == 0) return null;

        return localIndex =>
        {
            if (localIndex < 0 || localIndex >= buttons.Count) return null;

            var dial = buttons[localIndex];
            if (dial == null) return null;

            // Mirrors ResolveRotary: the right column's dials carry global indices 3–5, which
            // is what a plugin sees as CommandContext.SourceIndex when the knob fires.
            var globalIndex = side == RotarySide.Right ? localIndex + 3 : localIndex;

            return DialAdjustmentValue(dial, globalIndex);
        };
    }

    /// <summary>
    /// The adjustment value of the first of a dial's three slots that has one — from the current
    /// frame's snapshot while a strip render is in flight, so a pull from inside
    /// <see cref="SkiaRenderGate"/>.Sync costs nothing and touches no plugin, and resolved live
    /// otherwise.
    /// </summary>
    private AdjustmentValue? DialAdjustmentValue(RotaryButton dial, int globalIndex)
    {
        var snapshot = _frameAdjustmentValues[globalIndex < 3 ? 0 : 1];
        if (snapshot != null && snapshot.TryGetValue(globalIndex, out var snapshotted))
            return snapshotted;

        return ResolveDialAdjustmentValue(dial, globalIndex);
    }

    /// <summary>Asks the commands themselves, which calls into the owning plugin. Never call
    /// this under <see cref="SkiaRenderGate"/>.Sync — see <see cref="RenderStripFor"/>.</summary>
    private AdjustmentValue? ResolveDialAdjustmentValue(RotaryButton dial, int globalIndex)
    {
        // Loud rather than mysterious: a pull that still reaches a plugin from under the render
        // gate is the shape that stalled every other render and deadlocked against the audio
        // backend's notification thread. If a path ever reintroduces it, say so instead of
        // leaving a hang to be bisected.
        if (Utils.SkiaRenderGate.Sync.IsHeldByCurrentThread)
        {
            Console.WriteLine("BUG: adjustment value resolved under SkiaRenderGate.Sync " +
                              $"(knob {globalIndex}) — plugin I/O is holding the render gate.");
        }

        foreach (var command in dial.DialCommands())
        {
            var value = commandService.GetAdjustmentValue(command, globalIndex);
            if (value.HasValue) return value;
        }

        return null;
    }

    /// <summary>Re-evaluates plugin-override attachment for both strips, then repaints
    /// them (no-op on devices without side strips, or while an exclusive provider owns
    /// the side displays). Also repaints the CT's wheel screen, which every caller —
    /// page change, connect, wake, takeover end — needs refreshed at the same moments, unless
    /// <paramref name="includeWheel"/> is false because the caller repaints the wheel itself.</summary>
    private async Task RedrawSideStrips(bool includeWheel = true)
    {
        RefreshDialValues();
        if (includeWheel) await RedrawWheel();
        if (deviceService.Device?.HasSideStrips != true) return;
        if (exclusiveMode.Owns(ExclusiveControlScope.SideDisplays)) return;
        EnsureSideStripAttachment(RotarySide.Left);
        EnsureSideStripAttachment(RotarySide.Right);
        await DrawSideStrip(RotarySide.Left);
        await DrawSideStrip(RotarySide.Right);
    }

    /// <summary>Attaches whatever owns the side's strip right now: the open folder's session, or
    /// the current rotary page's plugin-override and segment sessions.</summary>
    private void EnsureSideStripAttachment(RotarySide side)
    {
        if (folderNav.IsActive)
        {
            EnsureFolderStripAttachment(side);
            return;
        }

        EnsureStripAttachment(side);
        EnsureSegmentAttachment(side);
    }

    /// <summary>Repaints a single side strip — public entry for the UI after the user
    /// edits that side's strip (free-draw canvas or plugin-override binding). Re-evaluates
    /// plugin attachment first so a just-changed mode/provider takes effect immediately.
    /// No-op on devices without side strips.</summary>
    public Task RefreshSideStrip(RotarySide side)
    {
        EnsureSideStripAttachment(side);
        return DrawSideStrip(side);
    }

    /// <inheritdoc/>
    public async Task RefreshSideStrips()
    {
        if (_isDeviceOff || folderNav.IsActive || exclusiveMode.Owns(ExclusiveControlScope.SideDisplays) ||
            _screensaverActive || _fullDisplayActive) return;
        await RedrawSideStrips();
    }

    /// <inheritdoc/>
    public Task RefreshSideStripAnimationFrame(RotarySide side)
    {
        if (deviceService.Device?.HasSideStrips != true || side == RotarySide.Both)
            return Task.CompletedTask;

        // The page's animated strip layers are hidden while a folder owns the strips.
        if (folderNav.IsActive) return Task.CompletedTask;

        var idx = SideIndex(side);

        // A swipe drag/settle owns the strip until it lands; a frame push mid-swipe would
        // draw the page flat at offset 0 and fight the slide. Skip this frame; the next tick
        // (or the transition's own commit) repaints. Route through the shared coalescing gate
        // so an animation frame can't double-push against a provider redraw or the swipe.
        if (IsStripDragBusy(idx)) return Task.CompletedTask;

        return RedrawStripCoalesced(side, idx);
    }

    // When a plugin last asked for a value repaint of each surface (left strip, right strip,
    // wheel), as a Stopwatch timestamp. Lets the repaint after an adjustment command tell that
    // the plugin already refreshed the dial while the command ran.
    private const int WheelSurface = 2;
    private readonly long[] _pluginValueRefreshTs = new long[3];

    /// <inheritdoc/>
    public async Task RefreshDialsForCommand(string commandName)
    {
        if (string.IsNullOrWhiteSpace(commandName)) return;

        // A segment showing the command's key image redraws like the command's touch keys.
        RefreshTapLooksForCommand(commandName);

        // The CT's centre wheel draws the value of its own adjustment command, so a value the
        // plugin reports from outside (another remote, the application itself) has to repaint it
        // too; otherwise the wheel stays stale until the next turn or page change.
        if (deviceService.Device is { HasWheel: true } &&
            config.CurrentWheelHost?.Wheel is { } wheel &&
            (BindsCommand(wheel.RotaryLeftCommand, commandName) ||
             BindsCommand(wheel.RotaryRightCommand, commandName) ||
             BindsCommand(wheel.Command, commandName)))
        {
            Interlocked.Exchange(ref _pluginValueRefreshTs[WheelSurface], System.Diagnostics.Stopwatch.GetTimestamp());
            await RedrawWheel();
        }

        if (!folderNav.IsActive && ShowsDialFor(commandName))
            RefreshDialValues();

        if (deviceService.Device?.HasSideStrips != true) return;

        // An open folder owns the strips (#378) and draws its own dials, so the rotary page's
        // bindings say nothing about what they show. Without this every value refresh of a
        // command bound on the frozen page repainted both folder strips, which a plugin
        // refreshing several commands per knob detent turned into a flood of redraws (#435).
        if (folderNav.IsActive) return;

        foreach (var side in new[] { RotarySide.Left, RotarySide.Right })
        {
            var page = pageManager.GetCurrentRotaryPage(side);
            if (page?.RotaryButtons == null) continue;

            var bound = page.RotaryButtons.Any(dial => dial != null &&
                (BindsCommand(dial.RotaryLeftCommand, commandName) ||
                 BindsCommand(dial.RotaryRightCommand, commandName) ||
                 BindsCommand(dial.Command, commandName)));

            if (!bound) continue;

            var idx = SideIndex(side);
            if (IsStripDragBusy(idx)) continue;

            Interlocked.Exchange(ref _pluginValueRefreshTs[idx], System.Diagnostics.Stopwatch.GetTimestamp());
            await RedrawStripCoalesced(side, idx);
        }
    }

    /// <summary>True when any part of a (possibly chained) binding runs the given command.</summary>
    private static bool BindsCommand(CommandBinding binding, string commandName)
    {
        if (CommandBinding.IsNullOrEmpty(binding)) return false;

        return binding
            .Any(call => string.Equals(call.Name, commandName, StringComparison.Ordinal));
    }

    /// <inheritdoc/>
    public void DetachAllSideStripProviders()
    {
        ResetStripDrags();
        DetachStripAt(0);
        DetachStripAt(1);
        DetachSegmentAt(0);
        DetachSegmentAt(1);
        // An exclusive provider is not detached, but it loses a strip touch all the same when the
        // strips go dark or are taken over (#844).
        StripTouches.Revalidate();
    }

    /// <summary>
    /// Renders a plugin-override strip: the attached provider draws the whole 60×270 strip onto a
    /// host canvas. Falls back to the segmented dial labels when no provider is attached or the
    /// provider declines (returns false) / throws. The provider draws over this strip's wallpaper
    /// region; <paramref name="drawBackground"/> false leaves it transparent instead.
    /// </summary>
    private SkiaSharp.SKBitmap RenderPluginStripOrFallback(RotaryButtonPage page, RotarySide side,
        bool drawBackground)
    {
        var session = _stripSession[SideIndex(side)];
        if (session != null)
        {
            // The session draws with SkiaSharp via the canvas; serialize with all other Skia work
            // so a plugin frame can't race the host's render pipeline (caches aren't thread-safe).
            // Recorded, so the on-screen view can draw the strip sharp at its own size (#251).
            try
            {
                using var recording = new RecordedRender(StripWidth, StripHeight);
                lock (SkiaRenderGate.Sync)
                {
                    if (drawBackground)
                        BitmapHelper.DrawPluginStripBackground(recording.Canvas, config, side, StripWidth, StripHeight);

                    var rc = new SkiaRenderCanvas(recording.Canvas, StripWidth, StripHeight);
                    if (session.RenderStrip(rc))
                        return recording.Finish();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Side-strip session RenderStrip failed ({side}): {ex.Message}");
            }
        }

        // Unbound / orphaned id / declined / failed → segmented labels.
        return BitmapHelper.RenderRotaryStrip(page, config, StripWidth, StripHeight, side,
            valueFor: AdjustmentValueFor(page, side), drawBackground: drawBackground);
    }

    /// <summary>
    /// Creates/disposes the plugin-override session for one side so it matches the side's
    /// current rotary page: a PluginOverride page with a resolvable provider gets a fresh
    /// session (with that page's dial bindings in the context); any other state disposes
    /// the previous one. Recreates when the page object or bound provider changes — so
    /// navigating between two plugin pages rebinds the session to the new page's dials — and
    /// when the dials' bindings change on the same page (an editor edit), because the session
    /// only sees the bindings it was created with. An idempotent refresh is a no-op.
    /// </summary>
    private void EnsureStripAttachment(RotarySide side)
    {
        if (deviceService.Device?.HasSideStrips != true || side == RotarySide.Both) return;

        var idx = SideIndex(side);
        var page = pageManager.GetCurrentRotaryPage(side);

        ISideStripProvider desired = null;
        if (page is { StripMode: StripMode.PluginOverride })
            desired = sideStripRegistry.Get(page.StripPluginId);

        var sig = desired == null ? null : BuildBindingSignature(page);

        // Nothing changed (same page object, provider and bindings) → keep the session. A
        // session a folder left behind never counts as unchanged.
        if (_stripFolder[idx] == null &&
            ReferenceEquals(_stripPage[idx], page) && ReferenceEquals(_stripProvider[idx], desired)
            && _stripBindingSig[idx] == sig)
            return;

        DetachStripAt(idx);
        _stripPage[idx] = page;
        _stripProvider[idx] = desired;
        _stripBindingSig[idx] = sig;
        if (desired == null) return;

        var context = new SideStripContext
        {
            Side = side == RotarySide.Right ? StripSide.Right : StripSide.Left,
            Width = StripWidth,
            Height = StripHeight,
            Rotaries = BuildStripRotaries(page, side),
            RequestNextPage = () => pageManager.NextRotaryPage(side),
            RequestPreviousPage = () => pageManager.PreviousRotaryPage(side)
        };

        try
        {
            var session = desired.CreateSession(context);
            if (session == null) return;
            _stripSession[idx] = session;
            session.StripChanged += OnStripSessionChanged;
            AttachAnimatedStripSession(idx, session);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Side-strip provider '{desired.Id}' CreateSession failed: {ex.Message}");
        }
    }

    /// <summary>Maps a side page's dials to the SDK's rotary context (top-to-bottom).</summary>
    private IReadOnlyList<SideStripRotary> BuildStripRotaries(RotaryButtonPage page, RotarySide side)
    {
        var rotaries = page.RotaryButtons;
        if (rotaries == null || rotaries.Count == 0) return Array.Empty<SideStripRotary>();

        var list = new List<SideStripRotary>(rotaries.Count);
        for (var i = 0; i < rotaries.Count; i++)
        {
            var r = rotaries[i];
            // The list is a snapshot, so the value has to be a closure the provider pulls at
            // render time — a value copied in here would freeze at session creation. Pulled from
            // inside the render, under the Skia gate, it is served from the frame's snapshot.
            var dial = r;
            var globalIndex = side == RotarySide.Right ? i + 3 : i;

            list.Add(new SideStripRotary
            {
                Index = i,
                Label = r.DisplayText ?? string.Empty,
                LeftCommand = r.RotaryLeftCommand?.ToLegacyString() ?? string.Empty,
                RightCommand = r.RotaryRightCommand?.ToLegacyString() ?? string.Empty,
                PressCommand = r.Command?.ToLegacyString() ?? string.Empty,
                GetValue = () => dial == null ? null : DialAdjustmentValue(dial, globalIndex)
            });
        }
        return list;
    }

    private void DetachStripAt(int idx)
    {
        var session = _stripSession[idx];
        // A touch the session follows ends here, while the session can still be told (#844).
        StripTouches.CancelFor(session);
        _stripSession[idx] = null;
        _stripProvider[idx] = null;
        _stripPage[idx] = null;
        _stripBindingSig[idx] = null;
        _stripFolder[idx] = null;
        // Clear the animation slot before disposing, so no new frame starts on a dying session.
        DetachAnimatedStripSession(idx);
        if (session == null) return;

        session.StripChanged -= OnStripSessionChanged;
        try { session.Dispose(); }
        catch (Exception ex) { Console.WriteLine($"Side-strip session dispose failed: {ex.Message}"); }
    }

    /// <summary>
    /// Creates/disposes the per-segment session for one side in <see cref="StripMode.Segmented"/>
    /// mode: when the side's current page is segmented and a segment-capable provider is loaded,
    /// a session is attached so individual segments (e.g. an audio dial's volume bar) can be
    /// plugin-rendered while the host draws the other dials' labels. Rebuilt when the page object,
    /// the resolved provider, or the rotaries' command bindings change (an editor edit); any
    /// non-segmented page detaches it. Distinct from the override session so swipe stays default
    /// paging in segmented mode.
    /// </summary>
    private void EnsureSegmentAttachment(RotarySide side)
    {
        if (deviceService.Device?.HasSideStrips != true || side == RotarySide.Both) return;

        var idx = SideIndex(side);
        var page = pageManager.GetCurrentRotaryPage(side);

        ISegmentStripProvider desired = null;
        if (page is { StripMode: StripMode.Segmented })
            desired = sideStripRegistry.Providers.OfType<ISegmentStripProvider>().FirstOrDefault();

        // A binding signature detects an editor edit (commands changed on the same page object).
        var sig = desired == null ? null : BuildBindingSignature(page);

        if (ReferenceEquals(_segmentPage[idx], page)
            && ReferenceEquals(_segmentProvider[idx], desired)
            && _segmentBindingSig[idx] == sig)
        {
            return;
        }

        DetachSegmentAt(idx);
        _segmentPage[idx] = page;
        _segmentProvider[idx] = desired;
        _segmentBindingSig[idx] = sig;
        if (desired == null) return;

        var context = new SideStripContext
        {
            Side = side == RotarySide.Right ? StripSide.Right : StripSide.Left,
            Width = StripWidth,
            Height = StripHeight,
            Rotaries = BuildStripRotaries(page, side),
            RequestNextPage = () => pageManager.NextRotaryPage(side),
            RequestPreviousPage = () => pageManager.PreviousRotaryPage(side)
        };

        try
        {
            var session = desired.CreateSession(context);
            if (session == null) return;
            _segmentSession[idx] = session;
            session.StripChanged += OnStripSessionChanged;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Segment-strip provider '{desired.Id}' CreateSession failed: {ex.Message}");
        }
    }

    /// <summary>Concatenates the 3 dials' Left/Right/Press command strings and labels so a binding
    /// change (e.g. assigning an audio command in the editor) is detectable without a page-object
    /// swap. The label is part of it because the session receives it as a snapshot too.</summary>
    private static string BuildBindingSignature(RotaryButtonPage page)
    {
        var rotaries = page?.RotaryButtons;
        if (rotaries == null || rotaries.Count == 0) return string.Empty;

        var parts = new List<string>(rotaries.Count * 4);
        foreach (var r in rotaries)
        {
            parts.Add(r?.DisplayText ?? string.Empty);
            parts.Add(r?.RotaryLeftCommand?.ToLegacyString() ?? string.Empty);
            parts.Add(r?.RotaryRightCommand?.ToLegacyString() ?? string.Empty);
            parts.Add(r?.Command?.ToLegacyString() ?? string.Empty);
        }
        return string.Join("|", parts);
    }

    private void DetachSegmentAt(int idx)
    {
        var session = _segmentSession[idx];
        _segmentSession[idx] = null;
        _segmentProvider[idx] = null;
        _segmentPage[idx] = null;
        _segmentBindingSig[idx] = null;
        if (session == null) return;

        session.StripChanged -= OnStripSessionChanged;
        try { session.Dispose(); }
        catch (Exception ex) { Console.WriteLine($"Segment-strip session dispose failed: {ex.Message}"); }
    }

    /// <summary>True when the side's current page is PluginOverride and a session is
    /// active; outputs the session for input routing.</summary>
    private bool IsPluginStripActive(RotarySide side, out ISideStripSession session)
    {
        session = null;
        if (deviceService.Device?.HasSideStrips != true || side == RotarySide.Both) return false;

        // Inside a folder the folder's own session takes the strip's input.
        if (folderNav.IsActive)
        {
            var idx = SideIndex(side);
            session = _stripFolder[idx] != null ? _stripSession[idx] : null;
            return session != null;
        }

        var page = pageManager.GetCurrentRotaryPage(side);
        if (page is not { StripMode: StripMode.PluginOverride }) return false;
        session = _stripSession[SideIndex(side)];
        return session != null;
    }

    /// <summary>StripChanged handler — coalesced, rate-limited per-side redraw. May be
    /// invoked from a plugin background thread.</summary>
    private void OnStripSessionChanged(object sender, EventArgs e)
    {
        if (sender is not ISideStripSession session) return;
        var idx = ReferenceEquals(_stripSession[0], session) ? 0
                : ReferenceEquals(_stripSession[1], session) ? 1
                : ReferenceEquals(_segmentSession[0], session) ? 0
                : ReferenceEquals(_segmentSession[1], session) ? 1 : -1;
        if (idx < 0) return;
        // A provider frame mid-swipe would draw the page flat at offset 0 and fight the
        // slide; the drag owns the strip until it settles, then the next change repaints.
        if (IsStripDragBusy(idx)) return;

        // For an animated session the scheduler owns the pixels: StripChanged means "render the
        // next frame now" and resumes a session that had ended with a final frame (issue #124).
        // Only the strip session can be animated — a segment session always takes the redraw path.
        if (ReferenceEquals(_stripSession[idx], session) && _animatedStripSession[idx] != null)
        {
            _animatedStripFinished[idx] = false;
            if (_pluginStripAnimationSource != null)
                animationScheduler.RequestFrame(_pluginStripAnimationSource);
            return;
        }

        _ = RedrawStripCoalesced(idx == 0 ? RotarySide.Left : RotarySide.Right, idx);
    }

    private async Task RedrawStripCoalesced(RotarySide side, int idx)
    {
        var requested = Interlocked.Increment(ref _stripRedrawGen[idx]);
        await _stripRedrawGate[idx].WaitAsync();
        try
        {
            // A later request already rendered at least this fresh (RenderStrip reads
            // live provider state, so the newest frame is always what gets drawn).
            if (Interlocked.Read(ref _stripDrawnGen[idx]) >= requested) return;
            if (_isDeviceOff || exclusiveMode.Owns(ExclusiveControlScope.SideDisplays) ||
                _screensaverActive || _fullDisplayActive) return;

            var since = Environment.TickCount64 - _stripLastDrawTick[idx];
            if (since < StripMinRedrawMs)
                await Task.Delay((int)(StripMinRedrawMs - since));

            var snapshot = Interlocked.Read(ref _stripRedrawGen[idx]);
            await DrawSideStrip(side);
            Interlocked.Exchange(ref _stripDrawnGen[idx], snapshot);
            _stripLastDrawTick[idx] = Environment.TickCount64;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Side-strip provider redraw failed ({side}): {ex.Message}");
        }
        finally
        {
            _stripRedrawGate[idx].Release();
        }
    }

    /// <summary>True for the Razer side-strip slots, which are driven by rotary labels.</summary>
    private bool IsSideStripSlot(int slot) =>
        deviceService.Device?.HasSideStrips == true &&
        slot is LoupedeckDevice.Device.RazerStreamControllerDevice.LeftSideIndex
             or LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex;

    private void OnSimpleButtonPress(object sender, ButtonEventArgs e)
    {
        // A release ends the trigger-press token (#185). Done first and deliberately without
        // returning, so a screensaver wake or a display takeover consuming this event cannot
        // strand a macro waiting for the button to come up. A release still falls out at the
        // BUTTON_DOWN filter below, exactly as before.
        if (e.EventType != Constants.ButtonEventType.BUTTON_DOWN)
            CompleteButtonPress(e.ButtonId);

        // A release has to land even when the down was a wake or a takeover, or a hold sticks.
        if (e.EventType == Constants.ButtonEventType.BUTTON_UP && TryConsumeFn(e.ButtonId, down: false))
            return;

        using var _routerScope = router.Enter(serviceProvider);

        // Any hardware input resets the screensaver idle timer; when it stops a running
        // screensaver, that input was a "wake" gesture — consume it (no normal action).
        if (screensaver.NotifyActivity()) return;

        if (e.EventType != Constants.ButtonEventType.BUTTON_DOWN)
            return;

        if (StopFullDisplayOnInput()) return;

        if (exclusiveMode.IsActive)
        {
            // Exclusive provider receives the raw 0-based button index. Rotary
            // presses are forwarded through OnRotaryPressed; everything else is
            // a simple button. Only the control categories the provider actually
            // declared are taken over (#127) — the rest falls through below and
            // keeps running the user's normal assignment.
            if (TryGetRotaryIndex(e.ButtonId, out var rIdx))
            {
                if (ExclusiveOwnsRotary(rIdx, ExclusiveControlScope.RotaryPress))
                {
                    try { exclusiveMode.Current?.OnRotaryPressed(rIdx); }
                    catch (Exception ex) { Console.WriteLine($"Exclusive rotary press: {ex.Message}"); }
                    return;
                }
            }
            else if (exclusiveMode.Owns(ExclusiveControlScope.SimpleButtons))
            {
                var sbIdx = Array.FindIndex(config.SimpleButtons ?? Array.Empty<SimpleButton>(),
                    b => b != null && b.Id == e.ButtonId);
                if (sbIdx >= 0)
                {
                    try { exclusiveMode.Current?.OnSimpleButtonPressed(sbIdx); }
                    catch (Exception ex) { Console.WriteLine($"Exclusive button press: {ex.Message}"); }
                }

                // Owned category: consume the press even when no configured button
                // matches, so an unmapped key can't leak into the normal path.
                return;
            }
        }

        if (folderNav.IsActive)
        {
            // Side buttons are disabled in folder mode. Knob presses can still be
            // overridden by the active folder provider.
            if (TryGetRotaryIndex(e.ButtonId, out var rotaryIndex) &&
                folderNav.CurrentProvider?.RotaryOverrides is { } overrides &&
                overrides.TryGetValue(rotaryIndex, out var ov) &&
                ov.OnPress != null)
            {
                ov.OnPress().GetAwaiter().GetResult();
            }
            return;
        }

        // After exclusive mode and folders, so a plugin that owns the keys still receives them.
        if (TryConsumeFn(e.ButtonId, down: true))
            return;

        // Null until the active profile's buttons are built (bring-up, or a profile activated
        // before its set exists), and hardware presses can arrive in that window.
        var button = config.SimpleButtons?.FirstOrDefault(b => b != null && b.Id == e.ButtonId);
        if (button != null)
        {
            if (_isDeviceOff && !button.EnableWhenOff) return;
            if (FnSkips(button)) return;
            CommandBinding alternate = button.ActiveState?.FnCommand;
            bool shifted = FnSelects(alternate);
            CommandBinding chosen = shifted ? alternate : button.Command;
            var wrapped = config.CurrentRotaryButtonPage?.SimpleButtonWrap?.Apply(chosen) ?? chosen;
            DispatchWithPress(e.ButtonId, () => FireSimpleButtonCommand(button, wrapped, advance: !shifted));
            return;
        }

        if (!TryGetRotaryIndex(e.ButtonId, out var idx)) return;
        var resolved = ResolveRotaryButton(idx);
        if (resolved == null) return;
        var (page, rotary) = resolved.Value;
        if (_isDeviceOff && !rotary.EnableWhenOff) return;
        var cmd = Shifted(RotaryPressCommand(rotary), rotary.FnCommand);
        if (cmd == null) return;

        var wrappedRotary = page?.KnobPressWrap?.Apply(cmd) ?? cmd;
        DispatchWithPress(e.ButtonId, () => FireAndForget(wrappedRotary, ButtonTargets.RotaryEncoder, idx));
    }

    /// <summary>
    /// The command a dial press runs: its own press slot, or — same borrowing rule as a turn —
    /// an adjustment command bound to a turn slot, which owns the press too (it resets the
    /// value), so an unassigned press slot uses it instead of staying dead. Never borrows a
    /// normal command. Null when there is nothing to run.
    /// </summary>
    private CommandBinding RotaryPressCommand(RotaryButton rotary)
    {
        if (!CommandBinding.IsNullOrEmpty(rotary.Command)) return rotary.Command;

        var turnCommand = rotary.RotaryLeftCommand;
        if (!commandService.IsAdjustmentCommand(turnCommand))
            turnCommand = rotary.RotaryRightCommand;
        return commandService.IsAdjustmentCommand(turnCommand) ? turnCommand : null;
    }

    /// <summary>
    /// Runs the command off the serial-read thread. Critical: device-touching
    /// commands (SetBrightness, SetButtonColor, …) issue SendAsync calls whose
    /// completion is signalled by the read thread. If we awaited here we'd
    /// deadlock the very thread that needs to complete the await, and the
    /// device would appear disconnected after the first such command.
    /// </summary>
    private void FireAndForget(CommandBinding command, ButtonTargets target, int? sourceIndex = null, int ticks = 0,
        string buttonKey = null, int runs = 1)
    {
        if (CommandBinding.IsNullOrEmpty(command)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                for (int run = 0; run < runs; run++)
                    await commandService.ExecuteCommand(command, target, sourceIndex, ticks, buttonKey);

                // An adjustment command changed its value, so the dial indicator drawn from
                // GetValueText is stale. Repaint that dial's strip once the call finished
                // (no-op on devices without side strips).
                if (target == ButtonTargets.RotaryEncoder && sourceIndex.HasValue &&
                    commandService.IsAdjustmentCommand(command))
                {
                    await RefreshAdjustmentIndicator(sourceIndex.Value, started);
                }
            }
            catch (Exception ex) { Console.WriteLine($"Command failed ({command}): {ex.Message}"); }
        });
    }

    /// <summary>
    /// Repaints the side strip carrying the given global knob index, so the dial's
    /// adjustment indicator shows the value the command just wrote. Routed through the
    /// shared coalescing gate: a fast dial turn fires one call per detent, and without it
    /// the redraws would overlap on the serial queue. A swipe drag owns the strip until it
    /// lands, so that frame is skipped — the next turn (or the swipe's commit) repaints.
    /// </summary>
    private Task RefreshAdjustmentIndicator(int globalIndex, long commandStarted = 0)
    {
        // Most plugins report the new value themselves while the command runs (#435), which
        // already repainted this surface after the value changed. Drawing it again here would
        // render the same value a second time per detent (#463).
        bool RefreshedByPlugin(int surface) =>
            commandStarted != 0 && Interlocked.Read(ref _pluginValueRefreshTs[surface]) >= commandStarted;

        if (IsWheelIndex(globalIndex))
            return RefreshedByPlugin(WheelSurface) ? Task.CompletedTask : RedrawWheel();
        RefreshDialValues();
        if (deviceService.Device?.HasSideStrips != true) return Task.CompletedTask;

        var (side, _) = ResolveRotary(globalIndex);
        var idx = SideIndex(side);
        if (RefreshedByPlugin(idx)) return Task.CompletedTask;
        if (IsStripDragBusy(idx)) return Task.CompletedTask;

        return RedrawStripCoalesced(side, idx);
    }

    /// <summary>
    /// Runs a simple (LED) button's active-state command off the serial-read thread. For a Local
    /// stateful button the state's transition is applied up front — resolved against the state that
    /// was active at press time — so the LED updates to the new state immediately instead of waiting
    /// for the command to finish (#186). External buttons never transition automatically; their
    /// state is driven by a plugin.
    /// </summary>
    private void FireSimpleButtonCommand(SimpleButton button, CommandBinding wrapped, bool advance = true)
    {
        // The shifted command replaces the press. Advancing the state as well would change
        // which command the next plain press runs.
        if (advance && button.Mode == ButtonStateMode.Local)
            ApplyStateTransition(button, button.ActiveState);

        lock (_runningSimpleButtons)
            _runningSimpleButtons.Add(button);

        _ = Task.Run(async () =>
        {
            try
            {
                if (!CommandBinding.IsNullOrEmpty(wrapped))
                    await commandService.ExecuteCommand(wrapped, ButtonTargets.SimpleButton, null,
                        buttonKey: button.RuntimeKey);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Command failed ({wrapped}): {ex.Message}");
            }
            finally
            {
                lock (_runningSimpleButtons)
                    _runningSimpleButtons.Remove(button);
            }
        });
    }

    // Simple buttons whose command is still running. A workspace switch skips them when it resets
    // buttons to their default state: the press that switched the workspace has already applied
    // its own transition, and resetting it would undo that (#592).
    private readonly HashSet<SimpleButton> _runningSimpleButtons = [];

    /// <summary>
    /// Resets the simple buttons that opt into <see cref="SimpleButton.ResetOnWorkspaceChange"/>
    /// to their default state. Posted to the UI thread, so it runs after a transition the
    /// switching press posted earlier. External (plugin-driven) buttons keep their state.
    /// </summary>
    private void ResetSimpleButtonsForWorkspaceChange()
    {
        SimpleButton[] buttons = config.SimpleButtons?
            .Where(b => b is { ResetOnWorkspaceChange: true, Mode: ButtonStateMode.Local })
            .ToArray();
        if (buttons is not { Length: > 0 }) return;

        lock (_runningSimpleButtons)
            buttons = buttons.Where(b => !_runningSimpleButtons.Contains(b)).ToArray();

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            foreach (SimpleButton button in buttons)
                button.ResetToDefaultState();
        });
    }

    /// <summary>
    /// Runs a touch button's active-state command (wrapped by the page) off the serial-read
    /// thread. For a Local stateful button the state's transition is applied up front — resolved
    /// against the state that was active at press time — so the device repaints the new state
    /// immediately instead of waiting for the command to finish (#186). External buttons never
    /// transition automatically; their state is driven by a plugin.
    /// </summary>
    private void FireTouchButtonCommand(TouchButton button)
    {
        CommandBinding alternate = button.ActiveState?.FnCommand;
        bool shifted = FnSelects(alternate);
        CommandBinding command = shifted ? alternate : button.Command;
        var wrapped = config.CurrentTouchButtonPage.TouchButtonWrap?.Apply(command) ?? command;

        if (!shifted && button.Mode == ButtonStateMode.Local)
            ApplyStateTransition(button, button.ActiveState);

        _ = Task.Run(async () =>
        {
            try
            {
                if (!CommandBinding.IsNullOrEmpty(wrapped))
                    await commandService.ExecuteCommand(wrapped, ButtonTargets.TouchButton, null,
                        buttonKey: button.RuntimeKey);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Command failed ({wrapped}): {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Resolves <paramref name="current"/>'s transition to the next state id and applies it on the
    /// UI thread (never the serial-read thread). A Stay transition or a removed target is a no-op.
    /// Shared by touch and simple (LED) stateful buttons.
    /// <para>
    /// The state is passed in rather than re-read from the button: the caller captures it at press
    /// time, so a slow command can't make the transition resolve against a state the user has since
    /// moved on from (#186).
    /// </para>
    /// </summary>
    private static void ApplyStateTransition(StatefulButton button, ButtonState current)
    {
        var states = button.States;
        if (states == null || states.Count == 0) return;

        if (current == null) return;

        var transition = current.Transition ?? new StateTransition();
        Guid? nextId = transition.Kind switch
        {
            StateTransitionKind.Next => NeighbourStateId(states, current, +1),
            StateTransitionKind.Previous => NeighbourStateId(states, current, -1),
            StateTransitionKind.Specific => transition.TargetStateId,
            StateTransitionKind.ResetToDefault => button.DefaultState?.Id,
            _ => null // Stay
        };

        if (nextId is not { } target || target == current.Id) return;
        if (states.All(s => s.Id != target)) return; // target state was deleted

        Avalonia.Threading.Dispatcher.UIThread.Post(() => button.SetActiveState(target));
    }

    private static Guid? NeighbourStateId(IList<ButtonState> states, ButtonState current, int direction)
    {
        var index = -1;
        for (var i = 0; i < states.Count; i++)
        {
            if (states[i].Id == current.Id) { index = i; break; }
        }
        if (index < 0) return null;

        var next = ((index + direction) % states.Count + states.Count) % states.Count;
        return states[next].Id;
    }

    /// <summary>
    /// Resolves the haptic effect a touch on <paramref name="button"/> should play:
    /// the per-button override pattern when the button's own "Vibration enabled" is set,
    /// otherwise the global pattern's first effect (Settings -> Feedback) when global
    /// haptic is enabled. Returns null when neither applies, i.e. no vibration.
    /// </summary>
    private byte? ResolveVibrationPattern(TouchButton button)
    {
        if (button.VibrationEnabled)
            return button.VibrationPattern;

        if (config.HapticEnabled && config.HapticSteps.Count > 0)
            return config.HapticSteps[0].Effect;

        return null;
    }

    /// <summary>
    /// Resolves the haptic effect a touch on the CT's wheel screen should play (issue #778): the
    /// active wheel mode's own pattern when its "Vibration enabled" is set, otherwise the global
    /// pattern like <see cref="ResolveVibrationPattern(TouchButton)"/>. Null means no vibration;
    /// so does a switched-off device unless the wheel runs while off.
    /// </summary>
    private byte? ResolveWheelVibrationPattern()
    {
        RotaryButton wheel = config.CurrentWheelHost?.Wheel;
        if (_isDeviceOff && wheel?.EnableWhenOff != true)
            return null;

        if (wheel?.VibrationEnabled == true)
            return wheel.VibrationPattern;

        if (config.HapticEnabled && config.HapticSteps.Count > 0)
            return config.HapticSteps[0].Effect;

        return null;
    }

    private void OnTouchButtonPress(object sender, TouchEventArgs e)
    {
        // A lifted finger ends its trigger-press token (#185). Done before every early return
        // below so a wake gesture, a takeover or a failing strip handler cannot strand a macro
        // waiting for the touch to end. The device removes the id from its touch set before
        // raising this, so ChangedTouch is the contact that was lifted.
        if (e.EventType == Constants.TouchEventType.TOUCH_END && e.ChangedTouch != null)
        {
            CompleteTouchPress(e.ChangedTouch.Id);
            _animatedTouches.TryRemove(e.ChangedTouch.Id, out _);

            // The pressed key springs back for the same reason: nothing below may leave it shrunk.
            if (_pressedTouchId == e.ChangedTouch.Id)
                ReleasePressedKey();
        }

        using var _routerScope = router.Enter(serviceProvider);

        // Any hardware input resets the screensaver idle timer; when it stops a running
        // screensaver, that input was a "wake" gesture — consume it (no normal action).
        if (screensaver.NotifyActivity()) return;

        // Haptic feedback is driven by the software Vibrate() pulse (per-button override
        // or the global pattern). Silence any active pulse on release the same way.
        if (e.EventType == Constants.TouchEventType.TOUCH_END)
        {
            // A side-strip swipe-follow drag commits/snaps-back (or taps) on release;
            // non-animated strips (plugin-override / single-page segmented) resolve their
            // deferred tap-vs-swipe here so a swipe doesn't fire the strip command. A touch a
            // plugin claimed (#844) is neither: the plugin got its end frame.
            if (!EndStripTouch(e.ChangedTouch))
            {
                HandleStripDragEnd(e.ChangedTouch);
                HandleStripTapEnd(e.ChangedTouch);
            }

            foreach (var touch in e.Touches)
            {
                var btn = config.CurrentTouchButtonPage?.TouchButtons?.FindByIndex(touch.Target.Key);
                if (btn != null && ResolveVibrationPattern(btn).HasValue)
                {
                    deviceService.Device.Vibrate(Constants.VibrationPattern.Off);
                    break;
                }
            }
            _activeTouchSlot = null;
            return;
        }

        if (e.EventType != Constants.TouchEventType.TOUCH_START)
            return;

        if (StopFullDisplayOnInput()) return;

        // A plugin that follows the finger on a side strip (#844) sees the frame first. Once it has
        // claimed the touch, nothing below runs for that finger, wherever it slides to.
        if (OfferStripTouch(e)) return;

        // Exclusive mode freezes folder navigation, so the folder path only applies when
        // no provider is active at all. Slots the provider does not claim (#127) fall
        // through to the normal per-slot handling below.
        if (!exclusiveMode.IsActive && folderNav.IsActive)
        {
            foreach (var touch in e.Touches)
            {
                // Only the live finger counts; see the note on the per-slot loop below (#531).
                if (e.ChangedTouch != null && touch.Id != e.ChangedTouch.Id)
                    continue;

                // The strips are not folder slots: a touch there is tracked like on a plugin-override
                // strip, and its release routes a tap to the folder's strip session (#378).
                if (IsSideStripSlot(touch.Target.Key))
                {
                    var folderStripSide = touch.Target.Key == LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex
                        ? RotarySide.Right
                        : RotarySide.Left;
                    TrackStripTapSample(SideIndex(folderStripSide), touch.Y, touch.Id);
                    continue;
                }

                HandleFolderTouch(touch.Target.Key);
            }
            return;
        }

        foreach (var touch in e.Touches)
        {
            // Act on the live (changed) touch only. The device's touch set can retain a stale
            // contact whose TOUCH_END was lost to a framing resync; such an entry is never the
            // changed touch. Handling it would fire its key on every later tap, and with sliding
            // prevention on, its latch would then swallow the real finger (#531).
            if (e.ChangedTouch != null && touch.Id != e.ChangedTouch.Id)
                continue;

            var slot = touch.Target.Key;

            // A slot belongs to the exclusive provider only when its scope covers that
            // slot's category: the two side-strip slots need SideDisplays, every grid
            // slot needs TouchButtons.
            if (exclusiveMode.Owns(IsSideStripSlot(slot)
                    ? ExclusiveControlScope.SideDisplays
                    : ExclusiveControlScope.TouchButtons))
            {
                try { exclusiveMode.Current?.OnTouchPressed(slot); }
                catch (Exception ex) { Console.WriteLine($"Exclusive touch: {ex.Message}"); }
                continue;
            }

            // Side strips are label + swipe areas, not command buttons. A tap runs the zone's
            // command in free-draw mode; in plugin-override mode it goes to the owning provider;
            // in segmented mode it runs the dial's strip tap command when it has one, otherwise
            // it goes to the per-segment session (e.g. tap an audio segment to toggle mute — a
            // non-audio segment's session call is a no-op). Either way it must not arm the
            // sliding-prevention slot, which guards the centre grid.
            if (IsSideStripSlot(slot))
            {
                // The finger-follow tracks the live finger only (the stale-touch check above),
                // which keeps a leaked id from hijacking the drag (frozen strip / dead swipes).
                var stripSide = slot == LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex
                    ? RotarySide.Right
                    : RotarySide.Left;

                // Segmented / free-draw strips run the finger-follow swipe animation: each
                // TOUCH_START packet (start + the device's mid-drag run) feeds the drag,
                // which renders the slide and routes taps on release.
                if (StripAnimationApplicable(stripSide))
                {
                    OnStripTouchSample(stripSide, SideIndex(stripSide), touch.Y, touch.Id);
                    continue;
                }

                // Non-animated strips (plugin-override, or segmented with a single rotary
                // page): track the gesture and defer the tap to release. HandleStripTapEnd
                // only routes it to the owning session if the finger barely moved, so a swipe
                // doesn't fire the strip command (e.g. an audio segment muting on a swipe).
                TrackStripTapSample(SideIndex(stripSide), touch.Y, touch.Id);
                continue;
            }

            if (config.TouchSlidingPreventionEnabled && _activeTouchSlot.HasValue)
                continue;

            var button = config.CurrentTouchButtonPage.TouchButtons.FindByIndex(slot);
            if (button == null) continue;
            if (_isDeviceOff && !button.EnableWhenOff) continue;

            _activeTouchSlot = slot;

            // Per-button override wins; otherwise the global pattern (Settings -> Feedback)
            // applies to every button. Fires immediately on touch — no press-and-hold.
            byte? vibrationPattern = ResolveVibrationPattern(button);
            if (vibrationPattern.HasValue)
                deviceService.Device.Vibrate(vibrationPattern.Value);

            // A key still shrunk from a touch whose release was lost springs back first.
            ReleasePressedKey();
            bool drawsPress = !deviceService.Device.RendersOwnEffects;
            if (drawsPress && config.TouchPressShrinkEnabled)
            {
                _pressedTouchId = touch.Id;
                deviceService.Device.PressedButton = button;
            }

            // The flash draws the shrunk key itself; without it the shrunk key is drawn here.
            if (drawsPress && config.TouchFeedbackEnabled)
                _ = ShowTouchFeedback(button);
            else if (drawsPress && config.TouchPressShrinkEnabled)
                _ = deviceService.Device.DrawTouchButton(button, config, false);

            // The automatic navigation tiles of a custom folder (issues #249, #603) have no command of their own.
            if (button.IsFolderNavTile)
            {
                FolderNavTile tile = button.FolderNavTile;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    _ = tile == FolderNavTile.Next ? pageManager.NextFolderPage() : pageManager.FolderBackTile());
                continue;
            }

            // Track the press by touch id so a macro can wait for this finger to lift (#185).
            TriggerPress press = BeginTouchPress(touch.Id);
            using (TriggerPressScope.Enter(press))
                FireTouchButtonCommand(button);

            // After the command, which posts the state change this has to follow.
            if (!_animatedTouches.TryGetValue(touch.Id, out TouchButton animated) || !ReferenceEquals(animated, button))
            {
                _animatedTouches[touch.Id] = button;
                buttonAnimation.PlayTouchAnimations(button);
            }
        }
    }

    /// <summary>
    /// Flashes a colored translucent overlay on the pressed touch slot for ~100ms,
    /// then restores the original rendered image. Fire-and-forget by design.
    /// </summary>
    private async Task ShowTouchFeedback(TouchButton button)
    {
        try
        {
            var device = deviceService.Device;
            if (device == null) return;

            var original = button.RenderedImage;
            // Use the original bitmap's dimensions so we cover Razer side panels
            // (60×270) and regular grid buttons (one key square) without special-casing.
            var width = original?.Width ?? KeySize;
            var height = original?.Height ?? KeySize;

            // A held key flashes in its shrunk look, so the flash does not undo the press (#627).
            using SkiaSharp.SKBitmap pressed = original != null && ReferenceEquals(device.PressedButton, button)
                ? device.RenderPressedKey(button, config)
                : null;

            using var flash = new SkiaSharp.SKBitmap(width, height);
            using (var canvas = new SkiaSharp.SKCanvas(flash))
            {
                if (original != null)
                    canvas.DrawBitmap(pressed ?? original, 0, 0, SkiaSharp.SKSamplingOptions.Default, paint: null);
                var c = config.TouchFeedbackColor;
                var alpha = (byte)Math.Clamp(255 * config.TouchFeedbackOpacity, 0, 255);
                using var paint = new SkiaSharp.SKPaint
                {
                    Color = new SkiaSharp.SKColor(c.R, c.G, c.B, alpha)
                };
                canvas.DrawRect(0, 0, width, height, paint);
            }

            await device.DrawTouchSlot(button.Index, flash);
            await Task.Delay(100);

            // The press may have opened a folder, switched the page or changed the key's state
            // while the flash was up. The new content is already on the device then, and the image
            // captured before the press would paint over it, so a key that left the slot is not
            // restored and one that stayed gets its current image.
            if (!ReferenceEquals(config.CurrentTouchButtonPage?.TouchButtons.FindByIndex(button.Index), button))
                return;

            // A plugin folder, an exclusive provider, the screensaver or a full-display takeover
            // leaves CurrentTouchButtonPage as it was, so the check above does not see them. They
            // own the grid now and have drawn over the flash already; the page key must stay hidden.
            if (folderNav.IsActive || exclusiveMode.Owns(ExclusiveControlScope.TouchButtons)
                || _screensaverActive || _fullDisplayActive)
                return;

            // Restore through the button's own path: it draws the current rendered image (or
            // renders one when there is none) and keeps the key shrunk while it is still held.
            await device.DrawTouchButton(button, config, button.RenderedImage == null);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Touch feedback failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Ends the press look of the held key (issue #627) and redraws it at full size. A key that
    /// left the slot while held, or one an overlay now covers, is not drawn: the new content is
    /// on the device already, and it was never shrunk because only the held button is.
    /// </summary>
    private void ReleasePressedKey()
    {
        _pressedTouchId = null;

        LoupedeckDevice.Device.LoupedeckDevice device = deviceService.Device;
        if (device?.PressedButton is not { } button) return;
        device.PressedButton = null;

        if (!ReferenceEquals(config.CurrentTouchButtonPage?.TouchButtons.FindByIndex(button.Index), button))
            return;

        if (folderNav.IsActive || exclusiveMode.Owns(ExclusiveControlScope.TouchButtons)
            || _screensaverActive || _fullDisplayActive)
            return;

        _ = device.DrawTouchButton(button, config, false);
    }

    private void HandleFolderTouch(int slotIndex)
    {
        if (slotIndex < 0) return;

        if (slotIndex == folderNav.Grid.BackSlotIndex)
        {
            folderNav.NavigateBack().GetAwaiter().GetResult();
            return;
        }

        if (!folderNav.CurrentEntries.TryGetValue(slotIndex, out var entry))
            return; // empty slot — disabled

        if (entry.OpensFolder != null)
        {
            folderNav.OpenFolder(entry.OpensFolder).GetAwaiter().GetResult();
        }
        else if (entry.OnPress != null)
        {
            try { entry.OnPress().GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.WriteLine($"Folder entry press failed: {ex.Message}"); }
        }
    }

    // One per physical dial. A page change keeps a half-finished slow step; DialFeel drops it
    // when the gap says the turn is over, or the direction changes.
    private readonly Dictionary<int, DialFeelState> _dialFeel = new();

    private void OnRotate(object sender, RotateEventArgs e)
    {
        using var _routerScope = router.Enter(serviceProvider);

        // Any hardware input resets the screensaver idle timer; when it stops a running
        // screensaver, that input was a "wake" gesture — consume it (no normal action).
        if (screensaver.NotifyActivity()) return;

        if (StopFullDisplayOnInput()) return;

        // Only forwarded when the provider declared it overrides this dial's turns (#127, the
        // CT wheel separately per #398); otherwise the dial keeps running the user's normal
        // command below.
        bool knownRotary = TryGetRotaryIndex(e.ButtonId, out var rIdx);
        if (knownRotary
                ? ExclusiveOwnsRotary(rIdx, ExclusiveControlScope.RotaryTurn)
                : exclusiveMode.Owns(ExclusiveControlScope.RotaryTurn))
        {
            if (knownRotary)
            {
                try { exclusiveMode.Current?.OnRotated(rIdx, e.Delta); }
                catch (Exception ex) { Console.WriteLine($"Exclusive rotate: {ex.Message}"); }
            }
            return;
        }

        if (folderNav.IsActive)
        {
            if (TryGetRotaryIndex(e.ButtonId, out var rotaryIndex) &&
                folderNav.CurrentProvider?.RotaryOverrides is { } overrides &&
                overrides.TryGetValue(rotaryIndex, out var ov))
            {
                var action = e.Delta < 0 ? ov.OnLeft : ov.OnRight;
                if (action != null)
                {
                    // The action stands for one detent; a remote deck reports several at once.
                    for (int detent = Math.Abs((int)e.Delta); detent > 0; detent--)
                    {
                        try { action().GetAwaiter().GetResult(); }
                        catch (Exception ex) { Console.WriteLine($"Folder rotary failed: {ex.Message}"); }
                    }

                    // Like a dial bound to an adjustment command, the indicator follows the turn
                    // without waiting for the folder to announce the new value.
                    if (ov.GetValue != null && !IsWheelIndex(rotaryIndex))
                        _ = RefreshAdjustmentIndicator(rotaryIndex);
                }
            }
            return;
        }

        if (!TryGetRotaryIndex(e.ButtonId, out var idx)) return;
        if (IsWheelIndex(idx) && TryScrollWheelMenu(e.Delta)) return;
        var resolved = ResolveRotaryButton(idx);
        if (resolved == null) return;
        var (page, btn) = resolved.Value;
        if (_isDeviceOff && !btn.EnableWhenOff) return;
        if (!_dialFeel.TryGetValue(idx, out DialFeelState feelState))
            _dialFeel[idx] = feelState = new DialFeelState();
        int ticks = DialFeel.Apply(e.Delta, btn.InvertTurn, btn.DetentsPerStep, btn.StepsPerDetent,
            btn.Accelerate, feelState, Stopwatch.GetTimestamp(), Stopwatch.Frequency);
        if (ticks == 0) return;

        var leftTurn = ticks < 0;
        CommandBinding left = Shifted(btn.RotaryLeftCommand, btn.FnRotaryLeftCommand);
        CommandBinding right = Shifted(btn.RotaryRightCommand, btn.FnRotaryRightCommand);
        var command = leftTurn ? left : right;

        // An adjustment command covers both directions on its own (the tick delta carries
        // the sign), so binding it to one slot is enough: the empty opposite slot borrows
        // it instead of doing nothing. Only ever borrows an adjustment command — a normal
        // command assigned to one direction keeps turning the other way into a no-op.
        if (CommandBinding.IsNullOrEmpty(command))
        {
            var opposite = leftTurn ? right : left;
            if (!commandService.IsAdjustmentCommand(opposite)) return;
            command = opposite;
        }

        var wrap = leftTurn ? page?.KnobLeftWrap : page?.KnobRightWrap;
        var wrapped = wrap?.Apply(command) ?? command;
        int runs = commandService.IsAdjustmentCommand(command)
            ? 1
            : DialFeel.Runs(e.Delta, ticks, btn.StepsPerDetent, btn.Accelerate);
        FireAndForget(wrapped, ButtonTargets.RotaryEncoder, idx, ticks, runs: runs);
    }

    /// <summary>
    /// Whether the active exclusive provider owns <paramref name="flag"/> for the rotary at
    /// <paramref name="index"/>. The CT wheel has its own ownership rule (#398); a side dial
    /// follows the flag alone.
    /// </summary>
    private bool ExclusiveOwnsRotary(int index, ExclusiveControlScope flag) =>
        IsWheelIndex(index) ? exclusiveMode.OwnsWheel(flag) : exclusiveMode.Owns(flag);

    /// <summary>
    /// Maps the device knob id to its rotary-page slot index. Order matches the
    /// physical layout (left column top→bottom, then right column top→bottom),
    /// which is what both the Live S (slots 0–1) and the Razer Stream Controller
    /// (slots 0–5) consume.
    /// </summary>
    private static bool TryGetRotaryIndex(Constants.ButtonType id, out int index)
    {
        switch (id)
        {
            case Constants.ButtonType.KNOB_TL: index = 0; return true;
            case Constants.ButtonType.KNOB_CL: index = 1; return true;
            case Constants.ButtonType.KNOB_BL: index = 2; return true;
            case Constants.ButtonType.KNOB_TR: index = 3; return true;
            case Constants.ButtonType.KNOB_CR: index = 4; return true;
            case Constants.ButtonType.KNOB_BR: index = 5; return true;
            // Loupedeck CT's centre wheel is a 7th rotary, slotted after the 6 side dials.
            case Constants.ButtonType.KNOB_CT: index = 6; return true;
            default: index = -1; return false;
        }
    }

    // Serializes exclusive-mode redraws and coalesces bursts. A chatty provider
    // (e.g. a Spotify progress bar) raises EntriesChanged many times a second;
    // without this, overlapping async-void redraw loops interleave their per-slot
    // FRAMEBUFF/DRAW pairs on the serial queue and a DRAW presents a half-written
    // buffer — visible as tearing on solid backgrounds.
    private readonly SemaphoreSlim _exclusiveRedrawGate = new(1, 1);
    private long _exclusiveGen;        // bumped on every change request
    private long _exclusiveDrawnGen;   // generation already rendered
    private long _lastExclusiveDrawTs; // Stopwatch timestamp of the last redraw

    // Minimum gap between full redraws (~30 fps). Keeps a continuously-updating
    // provider from driving the panel faster than it cleanly presents. The device
    // tops out around 35–44 fps for a full repaint, so this also leaves headroom.
    private const double ExclusiveMinRedrawMs = 1000.0 / 30.0;

    private static double StopwatchMs(long ticks) =>
        ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    private async void OnExclusiveStateChanged()
    {
        // StateChanged also fires for every EntriesChanged of the active provider, which a live
        // provider raises many times a second. Only entering, leaving, a provider swap or a scope
        // change can change who owns the strips and the wheel.
        bool takeoverChanged = NoteExclusiveTakeover();
        if (takeoverChanged)
        {
            RefreshDialValues();
            UpdateRemotePages();
            // The strips may have changed hands; a touch followed by the previous owner ends (#844).
            StripTouches.Revalidate();
        }

        // A takeover that claims the side displays owns the strips too: stop any
        // plugin-strip providers (idempotent). They re-attach when exclusive mode exits
        // via RedrawSideStrips. A provider that left the strips out (#127) keeps them
        // running — repaint them so a scope change takes effect right away. Their content
        // does not depend on the provider's entries, so an entries update leaves them alone.
        if (exclusiveMode.Owns(ExclusiveControlScope.SideDisplays))
            DetachAllSideStripProviders();
        else if (exclusiveMode.IsActive && takeoverChanged)
            await RedrawSideStrips(includeWheel: false);

        // The provider may draw the wheel screen too (#396); a no-op unless it does or the
        // takeover changed.
        await RedrawWheelForExclusive(takeoverChanged);

        var requested = Interlocked.Increment(ref _exclusiveGen);

        await _exclusiveRedrawGate.WaitAsync();
        try
        {
            // Coalesced away: an earlier waiter already rendered state at least
            // as fresh as this request. (BuildTouchEntries reads live provider
            // state, so the newest content is always what gets drawn.)
            if (Interlocked.Read(ref _exclusiveDrawnGen) >= requested)
                return;

            // Rate-limit: keep a minimum gap between full redraws.
            var lastTs = Interlocked.Read(ref _lastExclusiveDrawTs);
            if (lastTs != 0)
            {
                var wait = ExclusiveMinRedrawMs - StopwatchMs(System.Diagnostics.Stopwatch.GetTimestamp() - lastTs);
                if (wait > 0)
                    await Task.Delay((int)Math.Ceiling(wait));
            }

            var snapshot = Interlocked.Read(ref _exclusiveGen);
            await RedrawExclusiveOnce();
            Interlocked.Exchange(ref _exclusiveDrawnGen, snapshot);
            Interlocked.Exchange(ref _lastExclusiveDrawTs, System.Diagnostics.Stopwatch.GetTimestamp());
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Exclusive redraw failed: {ex.Message}");
        }
        finally
        {
            _exclusiveRedrawGate.Release();
        }
    }

    // The provider and scope OnExclusiveStateChanged last saw, to tell a takeover change from an
    // entries update. Guarded by _exclusiveTakeoverLock: StateChanged is raised on the
    // provider's thread.
    private readonly Lock _exclusiveTakeoverLock = new();
    private IExclusiveModeProvider _exclusiveSeenProvider;
    private ExclusiveControlScope _exclusiveSeenScope;

    /// <summary>Records the current exclusive provider and scope; true when either differs
    /// from what the previous call saw.</summary>
    private bool NoteExclusiveTakeover()
    {
        IExclusiveModeProvider provider = exclusiveMode.IsActive ? exclusiveMode.Current : null;
        ExclusiveControlScope scope = exclusiveMode.ActiveScope;

        lock (_exclusiveTakeoverLock)
        {
            bool changed = !ReferenceEquals(provider, _exclusiveSeenProvider) || scope != _exclusiveSeenScope;
            _exclusiveSeenProvider = provider;
            _exclusiveSeenScope = scope;
            return changed;
        }
    }

    private async Task RedrawExclusiveOnce()
    {
        var device = deviceService.Device;
        if (device == null) return;

        if (exclusiveMode.IsActive)
        {
            var provider = exclusiveMode.Current;

            // A provider only paints the surfaces it declared (#127). Nothing claimed →
            // nothing to push here; the normal redraw paths are unblocked and own the page.
            var ownsGrid = exclusiveMode.Owns(ExclusiveControlScope.TouchButtons);
            var ownsStrips = exclusiveMode.Owns(ExclusiveControlScope.SideDisplays);
            if (!ownsGrid && !ownsStrips)
            {
                ResetDirtyTiles();
                return;
            }

            // Map provider's entries by slot for quick lookup; remaining
            // slots get blanked so leftover page content can't bleed
            // through. Slot bounds match the folder renderer.
            var entries = provider?.BuildTouchEntries() ?? Array.Empty<PluginSdk.FolderEntry>();
            var bySlot = new Dictionary<int, PluginSdk.FolderEntry>(entries.Count);
            foreach (var e in entries)
            {
                if (e != null) bySlot[e.SlotIndex] = e;
            }

            // The provider chooses how its frames reach the device (see
            // ExclusiveRenderMode). SDK plugins default to FullScreen; per-tile
            // modes trade the single big blit for many small framebuffer writes
            // (no DRAW), which is the lever for higher frame rates on live data.
            var mode = provider?.RenderMode ?? PluginSdk.ExclusiveRenderMode.FullScreen;

            switch (mode)
            {
                case PluginSdk.ExclusiveRenderMode.SingleTile:
                    ResetDirtyTiles();
                    await DrawExclusiveSingleTile(device, bySlot, provider.SingleTileSlot);
                    return;

                case PluginSdk.ExclusiveRenderMode.Grid:
                    ResetDirtyTiles();
                    await DrawExclusiveGrid(device, bySlot);
                    return;

                case PluginSdk.ExclusiveRenderMode.None:
                    // The provider writes its own frames to the device. Compositing the
                    // touch entries here would paint over them (an empty entry list blanks
                    // the whole panel), so push nothing and only keep the page suppressed.
                    ResetDirtyTiles();
                    return;

                case PluginSdk.ExclusiveRenderMode.DirtyTiles:
                    await DrawExclusiveDirtyTiles(device, provider, bySlot);
                    return;

                default: // FullScreen
                    ResetDirtyTiles();
                    await DrawExclusiveFullScreen(device, bySlot, ownsGrid, ownsStrips);
                    return;
            }
        }

        // Exclusive ended — repaint the active page (grid + strips).
        ResetDirtyTiles();

        // A plugin folder still open underneath owns the grid and the strips, so the page
        // repaint below would leave the provider's last frame standing. The folder redraw sees
        // the provider's writes on the grid and sends the folder in full.
        if (folderNav.IsActive)
        {
            OnFolderStateChanged();
            return;
        }

        await RedrawCurrentTouchPage();
    }

    /// <summary>True when the active exclusive provider claimed the surface this slot lives on:
    /// the two side-strip slots belong to SideDisplays, every other slot to TouchButtons.</summary>
    private bool ExclusiveOwnsSlot(int slot) =>
        exclusiveMode.Owns(IsSideStripSlot(slot)
            ? ExclusiveControlScope.SideDisplays
            : ExclusiveControlScope.TouchButtons);

    // FullScreen: render every slot, push the whole frame in ONE atomic blit + DRAW.
    // Drawing slot-by-slot here would refresh the full display 15× per frame.
    private async Task DrawExclusiveFullScreen(LoupedeckDevice.Device.LoupedeckDevice device,
        IReadOnlyDictionary<int, PluginSdk.FolderEntry> bySlot, bool ownsGrid, bool ownsStrips)
    {
        // The atomic push clears and rewrites the WHOLE centre buffer, which on a
        // side-strip device also covers the 60px strip regions. A provider that left the
        // strips out must not wipe them, so push just the grid region instead.
        if (ownsGrid && !ownsStrips && device.HasSideStrips)
        {
            await DrawExclusiveGridRegion(device, bySlot);
            return;
        }

        // Grid not claimed (strips only): no full-frame push exists for that, fall back
        // to the per-slot path so the normal page keeps the grid.
        if (!ownsGrid)
        {
            await DrawExclusiveGrid(device, bySlot);
            return;
        }

        int totalSlots = device.TouchButtonCount;
        var slotBitmaps = new SkiaSharp.SKBitmap[totalSlots];
        try
        {
            for (var slot = 0; slot < totalSlots; slot++)
                slotBitmaps[slot] = RenderSlot(bySlot, slot);

            await device.DrawTouchSlotsAtomic(slotBitmaps, refresh: true);
        }
        finally
        {
            // Also when a plugin's slot render or the device write throws.
            foreach (var b in slotBitmaps) b?.Dispose();
        }
    }

    // FullScreen for a grid-only takeover: composite the grid slots into one bitmap and
    // push it as the centre grid region, leaving the side-panel columns of the framebuffer
    // untouched. Same single blit + DRAW cost as the full-frame path.
    private async Task DrawExclusiveGridRegion(LoupedeckDevice.Device.LoupedeckDevice device,
        IReadOnlyDictionary<int, PluginSdk.FolderEntry> bySlot)
    {
        int keySize = device.KeySize;
        var gridSlots = device.Columns * device.Rows;

        using var grid = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(
            device.Columns * keySize, device.Rows * keySize,
            SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));

        // Composite under the shared render gate, mirroring DrawTouchSlotsAtomic.
        lock (SkiaRenderGate.Sync)
        {
            using var canvas = new SkiaSharp.SKCanvas(grid);
            canvas.Clear(SkiaSharp.SKColors.Black);
            for (var slot = 0; slot < gridSlots; slot++)
            {
                using var bmp = RenderSlot(bySlot, slot);
                if (bmp == null) continue;
                canvas.DrawBitmap(bmp, (slot % device.Columns) * keySize, (slot / device.Columns) * keySize,
                    SkiaSharp.SKSamplingOptions.Default, paint: null);
            }
        }

        await device.DrawCenterGridRegion(grid, refresh: true);
    }

    // Grid: every slot as its own key-sized framebuffer, no DRAW.
    private async Task DrawExclusiveGrid(LoupedeckDevice.Device.LoupedeckDevice device,
        IReadOnlyDictionary<int, PluginSdk.FolderEntry> bySlot)
    {
        int totalSlots = device.TouchButtonCount;
        for (var slot = 0; slot < totalSlots; slot++)
        {
            if (!ExclusiveOwnsSlot(slot)) continue;
            using var bmp = RenderSlot(bySlot, slot);
            await device.DrawTouchSlot(slot, bmp, refresh: false);
        }
    }

    // SingleTile: draw just one key-sized slot, no DRAW.
    private async Task DrawExclusiveSingleTile(LoupedeckDevice.Device.LoupedeckDevice device,
        IReadOnlyDictionary<int, PluginSdk.FolderEntry> bySlot, int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= device.TouchButtonCount) slotIndex = 0;
        if (!ExclusiveOwnsSlot(slotIndex)) return;
        using var bmp = RenderSlot(bySlot, slotIndex);
        await device.DrawTouchSlot(slotIndex, bmp, refresh: false);
    }

    // DirtyTiles: like Grid, but only re-send slots whose visible content changed
    // since the last frame. A new provider (or first frame) repaints everything.
    private async Task DrawExclusiveDirtyTiles(LoupedeckDevice.Device.LoupedeckDevice device,
        PluginSdk.IExclusiveModeProvider provider,
        IReadOnlyDictionary<int, PluginSdk.FolderEntry> bySlot)
    {
        int totalSlots = device.TouchButtonCount;
        if (!ReferenceEquals(_dirtyOwner, provider) || _dirtyKeys == null)
        {
            _dirtyOwner = provider;
            _dirtyKeys = new TileSig?[totalSlots]; // all null → redraw all
        }

        for (var slot = 0; slot < totalSlots; slot++)
        {
            if (!ExclusiveOwnsSlot(slot)) continue;

            var sig = bySlot.TryGetValue(slot, out var entry) ? TileSig.Of(entry) : TileSig.Empty;
            var prev = _dirtyKeys[slot];
            // A Render callback can paint different pixels under an equal signature, and its output
            // cannot be compared without drawing it, so such a slot is always re-sent.
            if (prev.HasValue && prev.Value.Equals(sig) && entry?.Render == null)
                continue; // unchanged — skip the serial write entirely

            using (var bmp = RenderSlot(bySlot, slot))
                await device.DrawTouchSlot(slot, bmp, refresh: false);

            _dirtyKeys[slot] = sig;
        }
    }

    private SkiaSharp.SKBitmap RenderSlot(IReadOnlyDictionary<int, PluginSdk.FolderEntry> bySlot, int slot)
    {
        // A side strip is not key-sized: the device rejects a key tile written to it, and a
        // full-screen frame places it in the strip's own rectangle.
        if (IsSideStripSlot(slot))
            return RenderExclusiveStripSlot(bySlot, slot);

        return bySlot.TryGetValue(slot, out var entry)
            ? RenderSdkEntry(entry, slot, KeySize, KeySize)
            : BitmapHelper.RenderEmptyFolderSlot(config, slot, KeySize, KeySize, folderNav.Grid.Columns);
    }

    /// <summary>Renders an exclusive provider's side-strip slot at strip size; a slot without an
    /// entry shows the strip's wallpaper, the same background a plugin strip is drawn on.</summary>
    private SkiaSharp.SKBitmap RenderExclusiveStripSlot(IReadOnlyDictionary<int, PluginSdk.FolderEntry> bySlot,
        int slot)
    {
        if (bySlot.TryGetValue(slot, out var entry))
            return RenderSdkEntry(entry, slot, StripWidth, StripHeight);

        var side = slot == LoupedeckDevice.Device.RazerStreamControllerDevice.LeftSideIndex
            ? RotarySide.Left
            : RotarySide.Right;
        var bitmap = new SkiaSharp.SKBitmap(StripWidth, StripHeight);
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
            BitmapHelper.DrawPluginStripBackground(canvas, config, side, StripWidth, StripHeight);
        return bitmap;
    }

    // --- DirtyTiles bookkeeping -------------------------------------------------
    private PluginSdk.IExclusiveModeProvider _dirtyOwner;
    private TileSig?[] _dirtyKeys;

    private void ResetDirtyTiles()
    {
        _dirtyOwner = null;
        _dirtyKeys = null;
    }

    /// <summary>Visible signature of a touch slot — two equal signatures render to
    /// the same pixels, so the DirtyTiles path can skip re-sending the tile.</summary>
    private readonly record struct TileSig(
        string Text, PluginSdk.PluginColor Back, PluginSdk.PluginColor Fore, int TextSize, bool Bold, int ImageHash)
    {
        public static readonly TileSig Empty = new("<empty>", default, default, 0, false, 0);

        public static TileSig Of(PluginSdk.FolderEntry e)
            => new(e.Text ?? string.Empty, e.BackColor, e.TextColor, e.TextSize, e.Bold, HashImage(e.Image));

        private static int HashImage(byte[] img)
        {
            if (img == null || img.Length == 0) return 0;
            return unchecked((int)XxHash32.HashToUInt32(img));
        }
    }

    /// <summary>Adapts an SDK FolderEntry to the core FolderEntry renderer.</summary>
    private SkiaSharp.SKBitmap RenderSdkEntry(PluginSdk.FolderEntry e, int slot, int width, int height)
    {
        using SkiaSharp.SKBitmap image = DecodeEntryImage(e.Image);
        var core = new Services.FolderNavigation.FolderEntry
        {
            SlotIndex = e.SlotIndex,
            Text = e.Text,
            Image = image,
            Render = e.Render,
            BackColor = Avalonia.Media.Color.FromArgb(e.BackColor.A, e.BackColor.R, e.BackColor.G, e.BackColor.B),
            TextColor = Avalonia.Media.Color.FromArgb(e.TextColor.A, e.TextColor.R, e.TextColor.G, e.TextColor.B),
            TextSize = e.TextSize,
            Bold = e.Bold
        };
        return BitmapHelper.RenderFolderEntry(core, null, slot, width, height, folderNav.Grid.Columns);
    }

    /// <summary>Decodes an entry's PNG for one render; null when absent or undecodable, so a broken
    /// plugin image still leaves the rest of the slot drawn.</summary>
    private static SkiaSharp.SKBitmap DecodeEntryImage(byte[] png)
    {
        if (png is not { Length: > 0 }) return null;

        try
        {
            return SkiaSharp.SKBitmap.Decode(png);
        }
        catch
        {
            return null;
        }
    }

    private async void OnFolderStateChanged()
    {
        // Read before waiting on the gate: ExitAll raises this synchronously from inside
        // ApplyActiveWorkspace, which may have finished by the time a queued redraw runs.
        bool workspaceApplying = WorkspaceApplying;
        long requested = Interlocked.Increment(ref _folderRequestedGen);

        await _folderRedrawGate.WaitAsync();
        try
        {
            // Coalesced away: an earlier waiter already drew state at least this fresh. The redraw
            // reads the live folder state, so the newest one always shows the current folder.
            if (Interlocked.Read(ref _folderDrawnGen) >= requested) return;
            long snapshot = Interlocked.Read(ref _folderRequestedGen);

            await RedrawFolderState(workspaceApplying);

            Interlocked.Exchange(ref _folderDrawnGen, snapshot);
        }
        finally
        {
            _folderRedrawGate.Release();
        }
    }

    /// <summary>
    /// Sends what the panel does not show yet of the folder grid <paramref name="tiles"/>: nothing
    /// when it already shows exactly these pixels, only the changed tiles (with one DRAW) when the
    /// same folder changed a few of them, and the whole grid as one picture otherwise — a folder
    /// opened, left or entered, which must not appear key by key. Only called under
    /// <see cref="_folderRedrawGate"/>, which also guards the remembered state.
    /// </summary>
    private async Task DrawFolderGrid(LoupedeckDevice.Device.LoupedeckDevice device, SkiaSharp.SKBitmap[] tiles,
        Services.FolderNavigation.IFolderProvider provider)
    {
        var hashes = new ulong[tiles.Length];
        for (int slot = 0; slot < tiles.Length; slot++)
            hashes[slot] = tiles[slot] == null ? 0 : XxHash3.HashToUInt64(tiles[slot].GetPixelSpan());

        bool known = ReferenceEquals(device, _folderGridDevice) &&
                     device.GridRegionWriteCount == _folderGridWriteCount &&
                     _folderTileHashes?.Length == hashes.Length;
        List<int> dirty = known
            ? Enumerable.Range(0, hashes.Length).Where(slot => hashes[slot] != _folderTileHashes[slot]).ToList()
            : null;
        if (dirty is { Count: 0 })
            return;

        _folderGridDevice = null;
        long before = device.GridRegionWriteCount;
        long writes;
        long probe = Services.Diagnostics.FolderRedrawProbe.Begin();

        // Tile by tile pays a write per tile, so only while that is fewer bytes than the grid.
        if (dirty != null && ReferenceEquals(provider, _folderGridProvider) && dirty.Count * 2 <= hashes.Length)
        {
            foreach (int slot in dirty)
                await device.DrawTouchSlot(slot, tiles[slot], refresh: false);
            await device.ShowCenter();
            writes = dirty.Count;
            Services.Diagnostics.FolderRedrawProbe.End("  send tiles", probe);
        }
        else
        {
            using SkiaSharp.SKBitmap region = BitmapHelper.ComposeTouchGrid(tiles, device);
            await device.DrawCenterGridRegion(region);
            writes = 1;
            Services.Diagnostics.FolderRedrawProbe.End("  compose+send grid", probe);
        }

        // Exactly our writes since the read above means the panel shows this grid. Any other write
        // that slipped in may have landed after ours, so the grid is not remembered and the next
        // redraw sends it in full.
        long after = device.GridRegionWriteCount;
        if (after != before + writes) return;

        _folderGridDevice = device;
        _folderGridProvider = provider;
        _folderTileHashes = hashes;
        _folderGridWriteCount = after;
    }

    private async Task RedrawFolderState(bool workspaceApplying)
    {
        RefreshDialValues();
        UpdateRemotePages();
        try
        {
            var device = deviceService.Device;

            // The folder can close while the device is gone or exclusive mode owns the
            // display; the early returns below skip the branch further down that resets
            // this flag, so reset it here too — otherwise the next real folder entry sees
            // a stale "already open" and skips blanking the side strips.
            if (!folderNav.IsActive)
            {
                _folderModeWasActive = false;
                DetachFolderStrips();
            }

            if (device == null) return;

            // Exclusive mode owns the display — skip folder repaints, they'd
            // race with the exclusive provider's slot updates.
            if (exclusiveMode.IsActive) return;

            if (folderNav.IsActive)
            {
                FolderGrid grid = folderNav.Grid;

                // Folder mode owns the grid and the strips. The page's strip sessions stop on
                // entry (not on every entry change within an already-open folder); the strips
                // then belong to the folder (#378) and are repainted after the grid below.
                if (!_folderModeWasActive && device.HasSideStrips)
                    DetachAllSideStripProviders();

                _folderModeWasActive = true;

                // Every key is rendered first and the grid then goes to the panel as one picture. Writing the
                // keys one by one left the previous folder's icons on screen until each key's turn came.
                int keySize = device.KeySize;

                // Read once: an announcement arriving mid-render would rebuild the entries on the
                // next read and mix two builds on one grid.
                var entries = folderNav.CurrentEntries;
                SkiaSharp.SKBitmap[] tiles = new SkiaSharp.SKBitmap[grid.GridSlots];
                long probeTotal = Services.Diagnostics.FolderRedrawProbe.Begin();
                long probe = probeTotal;
                try
                {
                    for (int slot = 0; slot < grid.GridSlots; slot++)
                    {
                        // The page's own keys sample the wallpaper at this rectangle, so the folder does too.
                        SkiaSharp.SKRectI wallpaperKey = device.GetWallpaperKeyRect(slot);

                        if (slot == grid.BackSlotIndex)
                        {
                            tiles[slot] = BitmapHelper.RenderFolderBackButton(config, slot, keySize, keySize,
                                grid.Columns, wallpaperKey);
                        }
                        else if (entries.TryGetValue(slot, out var entry))
                        {
                            tiles[slot] = BitmapHelper.RenderFolderEntry(entry, config, slot, keySize, keySize,
                                grid.Columns, wallpaperKey);
                        }
                        else
                        {
                            tiles[slot] = BitmapHelper.RenderEmptyFolderSlot(config, slot, keySize, keySize,
                                grid.Columns, wallpaperKey);
                        }
                    }

                    Services.Diagnostics.FolderRedrawProbe.End("render tiles", probe);

                    probe = Services.Diagnostics.FolderRedrawProbe.Begin();
                    await DrawFolderGrid(device, tiles, folderNav.CurrentProvider);
                    Services.Diagnostics.FolderRedrawProbe.End("grid hash+send", probe);
                }
                finally
                {
                    foreach (SkiaSharp.SKBitmap tile in tiles) tile?.Dispose();
                }

                // A folder change (opened, sub-folder, back) swaps the strip sessions; any other
                // announcement repaints the strips, which is how a dial's label and value follow
                // the folder's EntriesChanged.
                if (device.HasSideStrips && !_isDeviceOff && !_screensaverActive && !_fullDisplayActive)
                {
                    EnsureFolderStripAttachment(RotarySide.Left);
                    EnsureFolderStripAttachment(RotarySide.Right);
                    probe = Services.Diagnostics.FolderRedrawProbe.Begin();
                    await RedrawStripCoalesced(RotarySide.Left, 0);
                    await RedrawStripCoalesced(RotarySide.Right, 1);
                    Services.Diagnostics.FolderRedrawProbe.End("strips (both)", probe);
                }

                Services.Diagnostics.FolderRedrawProbe.End("total redraw", probeTotal);
                Services.Diagnostics.FolderRedrawProbe.CountRedraw();
            }
            else
            {
                _folderModeWasActive = false;

                // A workspace switch is in progress: it closed the folder itself (via
                // StopDisplayTakeoversAsync -> ExitAll) before rebinding the new workspace's
                // pages, so CurrentTouchButtonPage here can still be the old workspace's page,
                // null (a never-visited workspace), or simply about to be overwritten.
                // ApplyActiveWorkspace's own repaint (page + side strips) covers what this
                // branch would otherwise do; painting here too would race it.
                if (workspaceApplying || WorkspaceApplying) return;

                // Folder mode left — restore the configured page.
                // One region write: it also clears the folder tiles from the gaps of a grid
                // whose keys do not cover it completely.
                if (!wallpaperAnimation.TryRedirectPageRedraw())
                    await device.DrawTouchGridRegion(config.CurrentTouchButtonPage.TouchButtons, config);

                // Closing a menu can also be how a page change lands (ApplyTouchPage), so value
                // keys whose value arrived while the menu still held the grid catch up, as after
                // any page paint.
                pageManager.NotifyTouchLayoutDrawn();

                await RedrawSideStrips();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Folder redraw failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Makes the side's strip session match the open folder: a folder that just became visible
    /// gets asked for its session (<see cref="PluginSdk.IFolderSideStripProvider"/>), replacing the
    /// previous folder's or page's. Idempotent while the same folder stays open, so a takeover that
    /// detached the session (device off, screensaver, full display) gets a fresh one on its way back.
    /// </summary>
    private void EnsureFolderStripAttachment(RotarySide side)
    {
        if (deviceService.Device?.HasSideStrips != true || side == RotarySide.Both) return;

        var idx = SideIndex(side);
        var folder = folderNav.CurrentProvider;
        if (folder != null && ReferenceEquals(_stripFolder[idx], folder)) return;

        DetachStripAt(idx);
        DetachSegmentAt(idx);
        if (folder == null) return;
        _stripFolder[idx] = folder;

        var context = new SideStripContext
        {
            Side = side == RotarySide.Right ? StripSide.Right : StripSide.Left,
            Width = StripWidth,
            Height = StripHeight,
            Rotaries = BuildFolderStripRotaries(FolderStripOverrides(side), idx),
            // The rotary pages are frozen while a folder is open.
            RequestNextPage = static () => { },
            RequestPreviousPage = static () => { }
        };

        try
        {
            var session = folder.CreateSideStripSession(context);
            if (session == null) return;
            _stripSession[idx] = session;
            session.StripChanged += OnStripSessionChanged;
            AttachAnimatedStripSession(idx, session);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Folder '{folder.Title}' side-strip CreateSideStripSession failed: {ex.Message}");
        }
    }

    /// <summary>Drops the strip sessions an open folder created. Called when folder mode ends,
    /// before the page's own sessions are attached again.</summary>
    private void DetachFolderStrips()
    {
        for (var idx = 0; idx < 2; idx++)
        {
            if (_stripFolder[idx] != null)
                DetachStripAt(idx);
        }
    }

    /// <summary>The open folder's rotary overrides for the dials next to one strip, top to bottom
    /// (null where the folder does not override a dial).</summary>
    private Services.FolderNavigation.RotaryOverride[] FolderStripOverrides(RotarySide side)
    {
        var count = RotaryButtonPage.StripSegmentCount;
        var result = new Services.FolderNavigation.RotaryOverride[count];

        IReadOnlyDictionary<int, Services.FolderNavigation.RotaryOverride> overrides;
        try { overrides = folderNav.CurrentProvider?.RotaryOverrides; }
        catch (Exception ex)
        {
            Console.WriteLine($"Folder rotary overrides failed: {ex.Message}");
            return result;
        }

        if (overrides == null) return result;

        var first = side == RotarySide.Right ? count : 0;
        for (var i = 0; i < count; i++)
        {
            if (overrides.TryGetValue(first + i, out var ov))
                result[i] = ov;
        }

        return result;
    }

    /// <summary>Maps the folder's dials to the SDK's rotary context. They have no command strings;
    /// label and value come from the folder's rotary overrides. A value pulled while a render is in
    /// flight comes from the values pulled before it, off the Skia gate.</summary>
    private IReadOnlyList<SideStripRotary> BuildFolderStripRotaries(
        Services.FolderNavigation.RotaryOverride[] overrides, int idx)
    {
        var list = new List<SideStripRotary>(overrides.Length);
        for (var i = 0; i < overrides.Length; i++)
        {
            var ov = overrides[i];
            var segment = i;
            list.Add(new SideStripRotary
            {
                Index = i,
                Label = ov?.Label ?? string.Empty,
                GetValue = ov?.GetValue is not { } getValue
                    ? static () => null
                    : () => _frameFolderValues[idx] is { } values && segment < values.Length
                        ? values[segment]
                        : getValue()
            });
        }
        return list;
    }

    /// <summary>
    /// Per side, the folder dials' values pulled for the render in flight, by segment; the folder
    /// counterpart of <see cref="_frameAdjustmentValues"/>. Null outside a render.
    /// </summary>
    private readonly AdjustmentValue?[][] _frameFolderValues = new AdjustmentValue?[2][];

    /// <summary>Pulls the folder dials' values, off the Skia gate: a value is plugin code that may
    /// wait on its backend (see <see cref="RenderStripFor"/>).</summary>
    private static AdjustmentValue?[] PullFolderDialValues(Services.FolderNavigation.RotaryOverride[] overrides,
        RotarySide side)
    {
        var values = new AdjustmentValue?[overrides.Length];
        for (var i = 0; i < overrides.Length; i++)
        {
            if (overrides[i]?.GetValue is not { } getValue) continue;

            try { values[i] = getValue(); }
            catch (Exception ex) { Console.WriteLine($"Folder dial value {i} ({side}) failed: {ex.Message}"); }
        }

        return values;
    }

    /// <summary>
    /// Pulls every dial value the side's strip session may read during a render, off the Skia gate,
    /// so the session's <see cref="SideStripRotary.GetValue"/> is served from them under it. Pair
    /// with <see cref="ClearSessionDialValues"/>.
    /// </summary>
    private void SnapshotSessionDialValues(int idx, RotarySide side)
    {
        if (_stripFolder[idx] != null)
            _frameFolderValues[idx] = PullFolderDialValues(FolderStripOverrides(side), side);
        else if (_stripPage[idx] is { } page)
            _frameAdjustmentValues[idx] = SnapshotAdjustmentValues(page, side);
    }

    private void ClearSessionDialValues(int idx)
    {
        _frameAdjustmentValues[idx] = null;
        _frameFolderValues[idx] = null;
    }

    /// <summary>
    /// Renders one strip while a plugin folder is open (#378). The folder's session draws the whole
    /// strip when it accepts; otherwise the strip is composed of segments, which the session may
    /// draw one by one (<see cref="ISegmentStripSession"/>) and which otherwise show the dial's
    /// override label and value. A folder that offers none of this keeps the black strip it always had.
    /// </summary>
    private SkiaSharp.SKBitmap RenderFolderStrip(RotarySide side)
    {
        var idx = SideIndex(side);
        var overrides = FolderStripOverrides(side);

        var labels = overrides.Select(ov => ov?.Label).ToArray();
        var values = PullFolderDialValues(overrides, side);

        var session = _stripFolder[idx] != null ? _stripSession[idx] : null;
        if (session != null)
        {
            // Same render as a plugin-override strip (RenderPluginStripOrFallback); the session's
            // dials read the values pulled above.
            _frameFolderValues[idx] = values;
            try
            {
                using var recording = new RecordedRender(StripWidth, StripHeight);
                lock (SkiaRenderGate.Sync)
                {
                    BitmapHelper.DrawPluginStripBackground(recording.Canvas, config, side, StripWidth, StripHeight);

                    var rc = new SkiaRenderCanvas(recording.Canvas, StripWidth, StripHeight);
                    if (session.RenderStrip(rc))
                        return recording.Finish();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Folder side-strip session RenderStrip failed ({side}): {ex.Message}");
            }
            finally
            {
                _frameFolderValues[idx] = null;
            }
        }

        var segments = session as ISegmentStripSession;
        if (segments == null && labels.All(string.IsNullOrWhiteSpace) && values.All(v => !v.HasValue))
        {
            var blank = new SkiaSharp.SKBitmap(StripWidth, StripHeight);
            using (var canvas = new SkiaSharp.SKCanvas(blank))
                canvas.Clear(SkiaSharp.SKColors.Black);
            return blank;
        }

        return BitmapHelper.RenderRotaryStrip(overrides.Length, i => labels[i], config, StripWidth, StripHeight,
            side, segments == null ? null : (i, rc) => segments.RenderSegment(i, rc), i => values[i]);
    }

    private void OnTouchLayoutChanged()
    {
        // The layout on screen, which is a folder layout while a custom folder is open.
        var newPage = config.CurrentTouchButtonPage;

        // Move the per-button ItemChanged wiring onto the newly active page (detaches the
        // previously wired page, which may belong to a different workspace after a switch).
        AttachTouchItemChanged(newPage);
        UpdateRemotePages();

        if (newPage != null)
        {
            // Every layout change is followed by a paint of the whole page (or by the slide's
            // render of it), which already shows the reset state: drawing each reset key on its
            // own as well would send it twice.
            _resettingStatesForLayout = true;
            try
            {
                foreach (var touchButton in newPage.TouchButtons)
                {
                    // Reset stateful buttons that opt into per-page reset back to their default state
                    // as the page becomes active. App-focus switches also flow through page changes,
                    // so this transitively covers "reset on active-app change". External (plugin-driven)
                    // buttons keep their state.
                    if (touchButton.ResetOnPageChange && touchButton.Mode == ButtonStateMode.Local)
                        touchButton.ResetToDefaultState();
                }
            }
            finally
            {
                _resettingStatesForLayout = false;
            }
        }

        // The side strips share the page wallpaper, so repaint them for the new page.
        if (!_isDeviceOff && !folderNav.IsActive && !exclusiveMode.Owns(ExclusiveControlScope.SideDisplays) &&
            !WorkspaceApplying)
            _ = RedrawSideStrips();
    }

    // Tracks which touch-page collection our CollectionChanged/PropertyChanged handlers are
    // currently attached to, so a workspace switch can detach from the old workspace's pages
    // before attaching to the new one (issue #132). The active workspace's TouchButtonPages is a
    // different collection instance per workspace, so binding once at init is not enough.
    private System.Collections.ObjectModel.ObservableCollection<TouchButtonPage> _boundTouchPages;

    /// <summary>
    /// (Re)subscribes the controller's touch-page handlers to the active workspace's pages: the
    /// per-page wallpaper <see cref="TouchButtonPageOnPropertyChanged"/> and the collection's
    /// <see cref="TouchButtonPagesOnCollectionChanged"/>. Detaches from the previously bound
    /// collection first, so activating a different workspace/profile moves the wiring onto the new
    /// pages. Idempotent — a no-op when already bound to the active collection.
    /// </summary>
    public void BindActiveWorkspaceTouchPages()
    {
        var pages = config.TouchButtonPages;
        if (ReferenceEquals(pages, _boundTouchPages)) return;

        if (_boundTouchPages != null)
        {
            _boundTouchPages.CollectionChanged -= TouchButtonPagesOnCollectionChanged;
            foreach (var page in _boundTouchPages)
                page.PropertyChanged -= TouchButtonPageOnPropertyChanged;
        }

        _boundTouchPages = pages;

        if (_boundTouchPages != null)
        {
            foreach (var page in _boundTouchPages)
                page.PropertyChanged += TouchButtonPageOnPropertyChanged;
            _boundTouchPages.CollectionChanged += TouchButtonPagesOnCollectionChanged;
        }
    }

    // The touch page whose buttons currently have ItemChanged wired. Tracked so page/workspace
    // switches move the per-button redraw wiring cleanly (issue #132) instead of leaking
    // subscriptions on the previously active page.
    private TouchButtonPage _itemChangedPage;

    /// <summary>Wires <see cref="TouchItemChanged"/> onto the given page's buttons, detaching the
    /// previously wired page first. Idempotent when the page is already wired.</summary>
    private void AttachTouchItemChanged(TouchButtonPage page)
    {
        if (ReferenceEquals(page, _itemChangedPage)) return;
        DetachTouchItemChanged();
        if (page?.TouchButtons == null) return;
        foreach (var touchButton in page.TouchButtons)
            touchButton.ItemChanged += TouchItemChanged;
        _itemChangedPage = page;
    }

    private void DetachTouchItemChanged()
    {
        if (_itemChangedPage?.TouchButtons != null)
            foreach (var touchButton in _itemChangedPage.TouchButtons)
                touchButton.ItemChanged -= TouchItemChanged;
        _itemChangedPage = null;
    }

    /// <summary>
    /// Re-applies and repaints the active workspace after a profile/workspace switch (issue #132):
    /// rebinds the touch-page handlers, re-seeds the rotary pages, selects the workspace's startup
    /// touch page (forcing a redraw even when the remembered index is unchanged) and repaints the
    /// touch display and side strips. No device I/O happens while the device is off or another mode
    /// owns the screen. Must run on the UI thread.
    /// </summary>
    public async Task ApplyActiveWorkspace()
    {
        // The workspace being left may own a macro that is waiting for its trigger to come up (#185).
        ReleaseAllPresses();
        ReleaseFnLayer();

        ResetSimpleButtonsForWorkspaceChange();

        Interlocked.Increment(ref _workspaceApplyDepth);
        try
        {
            // A profile/workspace switch ends any full-display takeover (issue #124) and
            // exclusive mode, and closes an open folder: all three belonged to the workspace
            // we are leaving. None auto-restarts — the owning plugin re-enters explicitly via
            // its own command, and a folder has no owner to re-enter.
            await StopDisplayTakeoversAsync();

            BindActiveWorkspaceTouchPages();
            InitializeRotaryPages();
            ResetWheelPages();

            if (config.TouchButtonPages == null || config.TouchButtonPages.Count == 0)
            {
                await pageManager.AddTouchButtonPage(true);
            }
            else
            {
                var startupIndex = config.StartupTouchPageIndex;
                if (startupIndex < 0 || startupIndex >= config.TouchButtonPages.Count)
                    startupIndex = 0;

                // The freshly activated workspace remembers its own current index; reset it so
                // ApplyTouchPage (which early-returns when the index is unchanged) always repaints.
                pageManager.CurrentTouchPageIndex = -1;
                await pageManager.ApplyTouchPage(startupIndex, true);
            }

            config.CurrentRotaryButtonPage?.Selected = true;
            config.CurrentTouchButtonPage?.Selected = true;

            if (!_isDeviceOff && !folderNav.IsActive && !exclusiveMode.Owns(ExclusiveControlScope.SideDisplays))
                await RedrawSideStrips();

            // Undo in the main window starts from what the workspace holds now (issue #622).
            RefreshFnPresentation();
            history.TakeBaseline();
        }
        finally
        {
            Interlocked.Decrement(ref _workspaceApplyDepth);
        }
    }

    private void TouchButtonPagesOnCollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        UpdateRemotePages();

        // Subscribe to property changes for newly added pages
        if (e.NewItems != null)
        {
            foreach (var item in e.NewItems)
            {
                if (item is TouchButtonPage page)
                {
                    page.PropertyChanged += TouchButtonPageOnPropertyChanged;
                }
            }
        }

        // Unsubscribe from property changes for removed pages
        if (e.OldItems != null)
        {
            foreach (var item in e.OldItems)
            {
                if (item is TouchButtonPage page)
                {
                    page.PropertyChanged -= TouchButtonPageOnPropertyChanged;
                }
            }
        }
    }

    private async void TouchButtonPageOnPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (sender is not TouchButtonPage page) return;

        // A wallpaper behind the keys follows a slider without the delay below, and whatever pages it
        // does not concern cost nothing.
        if (config.WallpaperIsLayer && e.PropertyName == nameof(TouchButtonPage.WallpaperInvalidated))
            wallpaperAnimation.Refresh();

        // Only redraw if the current view shows this page's wallpaper
        if (!ShowsWallpaperOf(page)) return;

        // Only a new invalidation restarts the debounce. Other page notifications must not
        // cancel it: the settings page answers WallpaperInvalidated by refreshing every page's
        // inherited thumbnail, which raises WallpaperThumbnail right inside the debounce window.
        if (e.PropertyName != nameof(TouchButtonPage.WallpaperInvalidated)) return;

        _wallpaperRedrawCts?.Cancel();
        _wallpaperRedrawCts = new CancellationTokenSource();
        var token = _wallpaperRedrawCts.Token;

        try
        {
            switch (e.PropertyName)
            {
                case nameof(TouchButtonPage.WallpaperInvalidated):
                    await Task.Delay(100, token); // Debounce
                    var device = deviceService.Device;
                    if (device != null && !wallpaperAnimation.TryRedirectPageRedraw())
                        await device.DrawTouchGridRegion(config.CurrentTouchButtonPage.TouchButtons, config);
                    // The side strips share the wallpaper — repaint them too.
                    await RedrawSideStrips();
                    break;
            }
        }
        catch (TaskCanceledException)
        {
            // ignore canceled Tasks
        }
    }

    /// <summary>
    /// True when a wallpaper edit on <paramref name="page"/> can change what the current view
    /// shows: it is the current page, or an earlier page the current one inherits its wallpaper
    /// from. The check runs after the edit, so a page that just gained or lost the wallpaper the
    /// current page inherits still counts.
    /// </summary>
    private bool ShowsWallpaperOf(TouchButtonPage page)
    {
        if (ReferenceEquals(page, config.CurrentTouchButtonPage)) return true;
        if (!config.InheritWallpaperFromPreviousPage) return false;

        TouchButtonPage current = config.ActiveWorkspace?.CurrentPageLayout;
        if (current == null || current.HasAnyWallpaper) return false;

        int index = config.TouchButtonPages?.IndexOf(page) ?? -1;
        return index >= 0 && index < config.CurrentTouchPageIndex;
    }

    // Buttons with a redraw queued but not yet started. A single edit raises ItemChanged several
    // times in a row (a setter plus its derived properties, a reset touching several fields), so
    // the redraw is posted once per burst instead of rendering and sending the key for every
    // notification. Touched from the raising thread and the UI thread, hence the lock.
    private readonly HashSet<TouchButton> _pendingTouchRedraws = [];

    // True while OnTouchLayoutChanged resets the new page's keys to their default state. Only
    // written on the UI thread, which is where those resets raise ItemChanged.
    private bool _resettingStatesForLayout;

    private void TouchItemChanged(object sender, EventArgs e)
    {
        if (sender is not TouchButton item) return;

        // The page paint that follows the layout change draws the reset state.
        if (_resettingStatesForLayout) return;

        lock (_pendingTouchRedraws)
        {
            if (!_pendingTouchRedraws.Add(item)) return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = RedrawChangedTouchButton(item));
    }

    /// <summary>
    /// Repaints the current page's keys that open a folder, the only ones the folder badge setting
    /// changes. Each goes the way of an edited key, so whatever owns the screen right now is left
    /// alone; other pages are rendered afresh when they are shown.
    /// </summary>
    public void RedrawFolderLinkKeys()
    {
        var buttons = config.CurrentTouchButtonPage?.TouchButtons;
        if (buttons == null) return;

        foreach (var button in buttons)
        {
            if (button != null && Services.Folders.FolderCommand.OpensFolder(button.Command))
                TouchItemChanged(button, EventArgs.Empty);
        }
    }

    private async Task RedrawChangedTouchButton(TouchButton item)
    {
        // Leave the queue before drawing, so a change landing while this draw is in flight
        // queues the next one instead of being swallowed.
        lock (_pendingTouchRedraws)
        {
            _pendingTouchRedraws.Remove(item);
        }

        // The device is off, or folder mode, exclusive mode or the screensaver owns the touch
        // display — suppress per-button redraws (e.g. from DynamicTextManager) so they don't
        // paint over the active view or onto a dark panel. When the owner exits, or the device
        // is switched back on, the page is repainted.
        if (_isDeviceOff || folderNav.IsActive || exclusiveMode.Owns(ExclusiveControlScope.TouchButtons) ||
            _screensaverActive || _fullDisplayActive) return;

        // A touch page slide is in flight: a key painted now would land between its frames and
        // then be covered by its final grid. The slide repaints the key when it lands instead.
        if (TouchSlideInFlight && DeferTouchKeyPaintToSlide(item.Index)) return;

        var button = config.CurrentTouchButtonPage.TouchButtons.FirstOrDefault(b => b.Index == item.Index);

        if (button == null) return;

        // The page-name tile is up on this key; it repaints the key when it goes.
        if (deviceService.IsShowingTemporaryText(button.Index)) return;

        // While a clip plays behind the keys, the key is re-rendered into the next video frame's
        // overlay rather than pushed on its own — a partial write racing a full-panel push tears.
        if (wallpaperAnimation.TryRedirectButtonRedraw(button.Index)) return;

        // The redraw runs a dispatcher turn after the change, so the device may be gone by now.
        var device = deviceService.Device;
        if (device == null) return;

        await device.DrawTouchButton(button, config, true);
    }

    /// <summary>
    /// Subscribes a page's free-draw <see cref="RotaryButtonPage.StripCanvas"/> to the
    /// live-redraw pipeline, so editing its layers repaints the side strip immediately
    /// (mirroring <see cref="TouchItemChanged"/> for grid buttons). Idempotent; safe to
    /// call each time the strip editor opens. No-op without side strips / no canvas.
    /// </summary>
    public void RegisterStripCanvas(RotaryButtonPage page)
    {
        if (deviceService.Device?.HasSideStrips != true || page?.StripCanvas == null) return;
        page.StripCanvas.ItemChanged -= StripCanvasItemChanged;
        page.StripCanvas.ItemChanged += StripCanvasItemChanged;
    }

    private async void StripCanvasItemChanged(object sender, EventArgs e)
    {
        if (sender is not TouchButton canvas) return;
        if (_isDeviceOff || folderNav.IsActive || exclusiveMode.Owns(ExclusiveControlScope.SideDisplays) ||
            _screensaverActive || _fullDisplayActive) return;

        // The canvas Index encodes its column (LeftSideIndex / RightSideIndex), so the
        // strip is repainted via the free-draw renderer, not the grid touch path. Through the
        // coalescing gate: one paste or clear raises a burst of these, and an edit must not
        // push between the frames of a running animation.
        var side = canvas.Index == LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex
            ? RotarySide.Right
            : RotarySide.Left;

        await RedrawStripCoalesced(side, SideIndex(side));
    }

    /// <summary>
    /// Builds the SimpleButton array sized to the active device's physical button count.
    /// The first four slots get the page-navigation defaults that existed for the Live S;
    /// any additional slots (e.g. Razer's BUTTON4–BUTTON7, the CT's 12 named buttons) are
    /// created blank for the user to assign — preserves saved bindings via
    /// SimpleButtonExtensions.FindById.
    /// </summary>
    // The LED button set the ItemChanged handler is currently attached to. Kept separately from
    // config.SimpleButtons because a profile switch moves that facade onto the new profile before
    // the controller runs — without this the outgoing profile's buttons could never be unhooked.
    private SimpleButton[] _wiredSimpleButtons;

    /// <summary>
    /// Builds, wires and paints the active profile's round LED buttons: unhooks the previously
    /// wired set, builds this profile's (saved bindings are kept, missing ones get the device
    /// defaults), and pushes the colours to the hardware. Runs at bring-up and on every profile
    /// switch; a workspace switch does not change the set and must not call it.
    /// </summary>
    public async Task ApplyActiveProfileButtons()
    {
        // A profile switch opens another workspace, so the shift ends before the new keys are painted.
        ReleaseFnLayer();

        foreach (SimpleButton button in _wiredSimpleButtons ?? [])
        {
            if (button != null)
                button.ItemChanged -= SimpleButtonChanged;
        }

        SimpleButton[] buttons = await BuildSimpleButtons();
        config.SimpleButtons = buttons;
        _wiredSimpleButtons = buttons;
        RefreshFnPresentation();
    }

    private async Task<SimpleButton[]> BuildSimpleButtons()
    {
        var device = deviceService.Device;

        // The Loupedeck CT has 8 round + 12 named square buttons (20 total, sized via
        // its own Buttons[] in LoupedeckCtDevice). The round ones match the Razer/Live
        // page selectors. The named keys follow their printed legend (A–D arrows, E escape),
        // most keys carry an fn binding, and every key gets its own LED colour; see
        // CtLabeledButtonDefaults. Fn stays without a command so it shifts the others.
        // A key already stored on the profile is kept.
        if (device is LoupedeckDevice.Device.LoupedeckCtDevice)
        {
            var ctIds = new[]
            {
                Constants.ButtonType.BUTTON0, Constants.ButtonType.BUTTON1, Constants.ButtonType.BUTTON2,
                Constants.ButtonType.BUTTON3, Constants.ButtonType.BUTTON4, Constants.ButtonType.BUTTON5,
                Constants.ButtonType.BUTTON6, Constants.ButtonType.BUTTON7,
                Constants.ButtonType.CT_HOME, Constants.ButtonType.CT_UNDO, Constants.ButtonType.CT_KEYBOARD,
                Constants.ButtonType.CT_ENTER, Constants.ButtonType.CT_SAVE, Constants.ButtonType.CT_FN_L,
                Constants.ButtonType.CT_A, Constants.ButtonType.CT_B, Constants.ButtonType.CT_C,
                Constants.ButtonType.CT_D, Constants.ButtonType.CT_FN_R, Constants.ButtonType.CT_E
            };

            var ctCount = device.Buttons?.Length ?? 0;
            var ctResult = new SimpleButton[ctCount];
            for (var i = 0; i < ctCount && i < ctIds.Length; i++)
            {
                Constants.ButtonType id = ctIds[i];
                ctResult[i] = await CreateSimpleButton(id, CtLabeledButtonDefaults.LedColorFor(id),
                    CtLabeledButtonDefaults.For(id) ?? string.Empty, CtLabeledButtonDefaults.FnFor(id));
            }
            return ctResult;
        }

        // The MX Creative Keypad has two buttons below its keys, which page through the keys
        // the way its own software uses them.
        if (device is LoupedeckDevice.Device.MxCreativeKeypadDevice)
        {
            return
            [
                await CreateSimpleButton(Constants.ButtonType.BUTTON0, Avalonia.Media.Colors.Black,
                    "System.PreviousPage"),
                await CreateSimpleButton(Constants.ButtonType.BUTTON1, Avalonia.Media.Colors.Black,
                    "System.NextPage")
            ];
        }

        // The eight-button devices (Razer Stream Controller and Loupedeck Live, which
        // subclasses it) default their buttons to numeric profile (touch-page) selectors;
        // the six-button Live S keeps the classic page-nav layout.
        var defaults = device is LoupedeckDevice.Device.RazerStreamControllerDevice
            ? new (Constants.ButtonType Id, string Cmd)[]
            {
                (Constants.ButtonType.BUTTON0, "System.GotoPage(1)"),
                (Constants.ButtonType.BUTTON1, "System.GotoPage(2)"),
                (Constants.ButtonType.BUTTON2, "System.GotoPage(3)"),
                (Constants.ButtonType.BUTTON3, "System.GotoPage(4)"),
                (Constants.ButtonType.BUTTON4, "System.GotoPage(5)"),
                (Constants.ButtonType.BUTTON5, "System.GotoPage(6)"),
                (Constants.ButtonType.BUTTON6, "System.GotoPage(7)"),
                (Constants.ButtonType.BUTTON7, "System.NextPage")
            }
            : new (Constants.ButtonType Id, string Cmd)[]
            {
                (Constants.ButtonType.BUTTON0, "System.PreviousPage"),
                (Constants.ButtonType.BUTTON1, "System.PreviousRotaryPage"),
                (Constants.ButtonType.BUTTON2, "System.NextRotaryPage"),
                (Constants.ButtonType.BUTTON3, "System.NextPage"),
                (Constants.ButtonType.BUTTON4, null),
                (Constants.ButtonType.BUTTON5, null),
                (Constants.ButtonType.BUTTON6, null),
                (Constants.ButtonType.BUTTON7, null)
            };

        var count = device.Buttons?.Length ?? 0;
        var result = new SimpleButton[count];
        for (var i = 0; i < count && i < defaults.Length; i++)
        {
            result[i] = await CreateSimpleButton(defaults[i].Id, DefaultLedColor(defaults[i].Cmd),
                defaults[i].Cmd ?? string.Empty);
        }
        return result;
    }

    /// <summary>
    /// Colour a newly created LED button starts at: blue for one that comes with a default command,
    /// dark for one that does nothing yet (the Live S BUTTON4-7), so an
    /// untouched device does not light up buttons that are not wired to anything. This only reaches
    /// buttons <see cref="CreateSimpleButton"/> creates from scratch — a button restored from the
    /// config always keeps its saved colour, so an existing file looks exactly as it did.
    ///
    /// The fork additionally darkened buttons whose command points at a page that does not exist.
    /// That is deliberately not ported: page counts differ per workspace, so the same button would
    /// be lit in one workspace and dark in another.
    /// </summary>
    private static Avalonia.Media.Color DefaultLedColor(string command) =>
        string.IsNullOrWhiteSpace(command) ? Avalonia.Media.Colors.Black : Avalonia.Media.Colors.Blue;

    /// <summary>
    /// Renders the on-screen image of an LED button. The Loupedeck Live and the Razer Stream
    /// Controller print a ring with a centre dot on their first round button and 1–7 on the
    /// rest, the Loupedeck CT prints 1–8; other devices and buttons get the generic ring. The
    /// CT's square named keys are drawn as key caps with their own printed legend.
    /// </summary>
    private Avalonia.Media.Imaging.Bitmap RenderSimpleButton(SimpleButton button)
    {
        if (button.Id is >= Constants.ButtonType.CT_HOME and <= Constants.ButtonType.CT_E)
        {
            var text = button.Id switch
            {
                Constants.ButtonType.CT_UNDO => Loc.Tr("VirtualDevice_ButtonUndo"),
                Constants.ButtonType.CT_SAVE => Loc.Tr("VirtualDevice_ButtonSave"),
                _ => null
            };
            return BitmapHelper.RenderNamedButtonImage(button, 90, 90, text);
        }

        // The MX Creative Keypad's two buttons have no light: a flat cap with an arrow, in the
        // proportions of the cap on the device layout.
        if (deviceInfo?.Slug == "mx-creative-keypad" &&
            (button.Id is Constants.ButtonType.BUTTON0 or Constants.ButtonType.BUTTON1))
        {
            return BitmapHelper.RenderArrowButtonImage(button.Id == Constants.ButtonType.BUTTON1, 105, 69);
        }

        int? legend = null;
        if (button.Id is >= Constants.ButtonType.BUTTON0 and <= Constants.ButtonType.BUTTON7)
        {
            var index = button.Id - Constants.ButtonType.BUTTON0;
            legend = deviceInfo?.Slug switch
            {
                "loupedeck-live" or "razer-stream-controller" => index,
                "loupedeck-ct" => index + 1,
                _ => null
            };
        }

        return BitmapHelper.RenderSimpleButtonImage(button, 90, 90, legend);
    }

    private async Task<SimpleButton> CreateSimpleButton(Constants.ButtonType id, Avalonia.Media.Color color,
        string command, string fnCommand = null)
    {
        var button = config.SimpleButtons.FindById(id);
        if (button == null)
        {
            button = new SimpleButton
            {
                Id = id,
                Command = command,
                ButtonColor = color
            };

            // Only a key created here gets the default fn binding; a stored key keeps its own.
            if (fnCommand != null && button.DefaultState != null)
                button.DefaultState.FnCommand = fnCommand;
        }

        Avalonia.Threading.Dispatcher.UIThread.Invoke(() =>
        {
            button.RenderedImage = RenderSimpleButton(button);
        });
        RememberLedColor(button);

        button.ItemChanged += SimpleButtonChanged;

        // Part of the bring-up: the button model must exist even when the colour can't reach a
        // device whose link is down (see TryDeviceIo). A device switched off keeps its LEDs dark —
        // the restore path repaints them from the then-active profile.
        if (!_isDeviceOff)
        {
            await TryDeviceIo($"setting the colour of button {id}",
                () => deviceService.Device.SetButtonColor(id, ShownLed(button)));
        }

        return button;
    }

    // The colour each LED button's picture and LED were last set to by the button's own changes.
    // Locked: ItemChanged is raised from whichever thread changed the button.
    private readonly Dictionary<Constants.ButtonType, Avalonia.Media.Color> _ledColors = [];

    /// <summary>Records the button's colour; false when it was already the recorded one.</summary>
    private bool RememberLedColor(SimpleButton button)
    {
        lock (_ledColors)
        {
            if (_ledColors.TryGetValue(button.Id, out var shown) && shown == button.ButtonColor)
                return false;

            _ledColors[button.Id] = button.ButtonColor;
            return true;
        }
    }

    private async void SimpleButtonChanged(object sender, EventArgs e)
    {
        if (sender is not SimpleButton button) return;

        // ItemChanged also fires for a new command, which changes neither the picture nor the LED,
        // unless the fn layer is on: then a new state or fn binding can light or darken it (#779).
        // Whatever else sets the LEDs (switching off and on, a reconnect) sends every colour itself.
        bool colourChanged = RememberLedColor(button);
        if (!colourChanged && !FnActive()) return;

        // ItemChanged is raised by whoever changed the button — a plugin thread driving a button
        // state, the serial read loop, a timer. RenderedImage is bound by the UI, so the assignment
        // has to be marshalled. Post rather than Invoke: the raising thread must not wait on the
        // dispatcher (a device write is still pending below).
        if (colourChanged)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                button.RenderedImage = RenderSimpleButton(button);
            });
        }
        // async void: an unhandled transport failure here would tear the process down.
        // While the device is off the LED keeps its off-state look, dimmed or dark (#522).
        await TryDeviceIo($"setting the colour of button {button.Id}",
            () => deviceService.Device.SetButtonColor(button.Id, ShownLed(button)));
    }

    /// <summary>
    /// Re-renders the baked simple-button images for the current theme. Called when the
    /// app theme variant changes so the LED/RGB button plastic follows Light/Dark. The
    /// device LED colours are unaffected (they're device state, not chrome). Also called when
    /// the UI language changes, since the CT's Undo and Save keys print a translated word. Must run on
    /// the UI thread — it assigns RenderedImage, which the UI binds to.
    /// </summary>
    public void RefreshRenderedButtonChrome()
    {
        if (config.SimpleButtons == null) return;

        foreach (var button in config.SimpleButtons)
        {
            if (button == null) continue;
            button.RenderedImage = RenderSimpleButton(button);
        }
    }

    private readonly SemaphoreSlim _saveSemaphore = new(1, 1);

    // Fire-and-forget save. The semaphore serializes concurrent calls so the
    // temp-file rename stays atomic.
    public void SaveConfig()
    {
        _ = SaveConfigAsync();
    }

    public async Task SaveConfigAsync()
    {
        await _saveSemaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            // Marshal serialization onto the UI thread: the config tree contains
            // ObservableCollections (pages → buttons → layers) that the UI may
            // mutate at any time. Iterating them off-thread races and throws
            // "Collection was modified". With the layer-based config we no
            // longer embed bitmaps, so the JSON write itself is cheap enough to
            // run on the UI thread without a perceptible hitch.
            // Every edit in the main window ends in a save, so this is where its undo step is
            // recorded (issue #622).
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                try { history.Capture(); }
                catch (Exception ex) { Console.WriteLine($"Recording the undo step failed: {ex.Message}"); }
                configService.SaveConfig(config, _configPath);
                RefreshFnPresentation();
            });

            // Snapshot referenced asset paths on the UI thread, then perform
            // the actual filesystem cleanup off-thread.
            var referenced = await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                () => CollectReferencedAssetPaths().ToList());
            await Task.Run(() => assetService.Cleanup(referenced)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"SaveConfig failed: {ex.Message}");
        }
        finally
        {
            _saveSemaphore.Release();
        }
    }

    private IEnumerable<string> CollectReferencedAssetPaths()
    {
        // The screensaver clip lives in the asset folder too — keep it referenced so
        // the save-time cleanup doesn't delete it (issue #120).
        if (!string.IsNullOrWhiteSpace(config.ScreensaverVideoPath))
            yield return config.ScreensaverVideoPath;

        // Schema-agnostic scan of the just-saved config file itself, exactly like
        // HarvestAssetPathsFromOtherConfigs below already does for sibling device configs.
        // This used to be a manual walk of config.TouchButtonPages/RotaryButtonPages, which
        // since #132 only reflect the ACTIVE profile's active workspace — every other
        // profile's images were invisible to it and got deleted as "orphans" on every save.
        // Scanning the serialized JSON for any "assets/…" string covers every profile,
        // workspace, and future asset-referencing field without having to keep this in
        // lockstep with the config schema.
        foreach (var path in AssetPathHarvester.HarvestFromFile(_configPath))
            yield return path;

        // The asset folder is shared by EVERY per-device config file
        // (config_<slug>[_<serial>].json) in the same config dir, but the live
        // `config` object only represents the active device. Without also honouring
        // the other devices' configs, this device's startup cleanup would delete
        // wallpapers/images that are still referenced by another device's config —
        // even though their AssetPath is intact on disk. Harvest those references too.
        foreach (var path in HarvestAssetPathsFromOtherConfigs())
            yield return path;

        // An undo step may bring back an image that is no longer in the config (issue #622).
        foreach (var path in history.ReferencedAssetPaths())
            yield return path;
    }

    /// <summary>
    /// Scans sibling config files (all <c>config*.json</c> in the config dir except
    /// the one this controller owns) and returns every stored asset-relative path
    /// found anywhere in them, via <see cref="AssetPathHarvester.HarvestFromFile"/>.
    /// </summary>
    private IEnumerable<string> HarvestAssetPathsFromOtherConfigs()
    {
        string configDir;
        try
        {
            configDir = FileDialogHelper.GetConfigDir();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Asset cleanup: could not resolve config dir: {ex.Message}");
            yield break;
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(configDir, "config*.json", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Asset cleanup: could not enumerate config files: {ex.Message}");
            yield break;
        }

        foreach (var file in files)
        {
            // The active config's references already came from the direct scan above.
            if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(_configPath), StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var path in AssetPathHarvester.HarvestFromFile(file))
                yield return path;
        }
    }

    // Debounce of the brightness writes. Only a newer brightness value restarts it: any other
    // config notification (a page switch raises a dozen) used to cancel it too, and the device
    // then kept the old brightness.
    private CancellationTokenSource _brightnessCts;

    // Debounce of the current page's wallpaper redraw. Separate from _brightnessCts, so a
    // config change cannot cancel a pending wallpaper redraw and vice versa.
    private CancellationTokenSource _wallpaperRedrawCts;

    /// <summary>Cancels the pending brightness write and returns the token for the new one.</summary>
    private CancellationToken RestartBrightnessDebounce()
    {
        _brightnessCts?.Cancel();
        _brightnessCts = new CancellationTokenSource();
        return _brightnessCts.Token;
    }

    private async void ConfigOnPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        try
        {
            switch (e.PropertyName)
            {
                case nameof(LoupedeckConfig.Brightness):
                    await Task.Delay(100, RestartBrightnessDebounce()); // Debounce
                    // async void: an unhandled transport failure here would tear the process down.
                    await TryDeviceIo("setting the brightness",
                        () => deviceService.Device.SetBrightness(EffectiveBrightness));
                    break;

                case nameof(LoupedeckConfig.CurrentTouchPageIndex):
                    // Moving pages in the settings changes the index without a page change.
                    if (config.CurrentTouchPageIndex >= 0)
                        UpdateRemotePages();
                    break;

                case nameof(LoupedeckConfig.CurrentRotaryButtonPage):
                    // Also raised when the page was replaced, not only when another one was chosen.
                    RefreshDialValues();
                    break;

                case nameof(LoupedeckConfig.DisplaysOffDimBrightness):
                    // Only visible while dimmed; otherwise the next dim picks the new level up.
                    if (!_dimmedForDisplays || _isDeviceOff) break;
                    await Task.Delay(100, RestartBrightnessDebounce()); // Debounce, like the brightness slider
                    await TryDeviceIo("dimming the display",
                        () => deviceService.Device?.SetBrightness(EffectiveBrightness) ?? Task.CompletedTask);
                    break;

                case nameof(LoupedeckConfig.TurnOffWithDisplays):
                case nameof(LoupedeckConfig.DisplaysOffAction):
                case nameof(LoupedeckConfig.ScreensaverWithDesktop):
                    // Re-weigh the host's idle state against the new setting right away, e.g. a
                    // device the monitors blanked comes back instead of staying dark until they
                    // wake (#382).
                    await ApplyHostIdleState();
                    break;

                case nameof(LoupedeckConfig.DitheringEnabled):
                    // Dithering is applied while converting a bitmap to the framebuffer, so
                    // nothing already on the panel changes by itself — repaint what is visible.
                    // RedrawCurrentTouchPage covers the touch grid and the side strips, and
                    // no-ops while another owner (device-off, folder, exclusive mode,
                    // screensaver) holds the screen; that owner repaints when it releases.
                    // ApplyTouchPage cannot be used here: it early-returns when the requested
                    // page is already current, which is always the case for a settings toggle.
                    // The keys look the same, only their conversion changed, so they go out as
                    // last rendered.
                    deviceService.Device.DitherFramebuffer = config.DitheringEnabled;
                    await RedrawCurrentTouchPage(refresh: false);
                    break;

                case nameof(LoupedeckConfig.InheritWallpaperFromPreviousPage):
                    // The current page may switch between its own (empty) wallpaper and an
                    // inherited one; repaint it the same way as a dithering toggle.
                    if (config.WallpaperIsLayer)
                        wallpaperAnimation.Refresh();
                    await RedrawCurrentTouchPage();
                    break;

                case nameof(LoupedeckConfig.KeyCalibration):
                    // Both the size and the position of every key can have changed, so the
                    // cached per-button bitmaps are the wrong size and have to go before
                    // anything repaints — DrawKey rejects a tile that does not match.
                    deviceService.Device.KeyCalibration = config.EffectiveKeyCalibration;
                    InvalidateRenderedTouchButtons();
                    await RedrawCurrentTouchPage();
                    break;
            }
        }
        catch (TaskCanceledException)
        {
            // ignore canceled Tasks
        }
    }
}