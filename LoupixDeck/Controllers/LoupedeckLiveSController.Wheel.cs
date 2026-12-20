using System.Diagnostics;
using LoupixDeck.LoupedeckDevice;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Utils;
using Device = LoupixDeck.LoupedeckDevice.Device.LoupedeckDevice;

namespace LoupixDeck.Controllers;

/// <summary>
/// The Loupedeck CT's centre wheel: the large dial with its own round 240×240 touchscreen.
/// It behaves like a seventh rotary (global index <see cref="Device.WheelRotaryIndex"/>) whose
/// binding lives on the current wheel host (<see cref="LoupedeckConfig.CurrentWheelHost"/>): the
/// current touch page, or the workspace's own wheel pages when they are independent of the touch
/// pages (issue #744). Either way it follows workspace and profile switches.
/// <para>
/// Turning it arrives as ordinary KNOB_ROTATE frames and goes through <see cref="OnRotate"/>.
/// It has no press button code: pushing the wheel shows up as touches on its screen, so a short,
/// still touch there is treated as the press, and a horizontal swipe across it switches workspace
/// (left = next, matching the slide direction of the touch-page transition).
/// </para>
/// <para>
/// A host can hold several wheel modes (<see cref="IWheelModeHost.WheelModes"/>). A vertical
/// swipe opens the mode menu on the wheel screen and moves its highlight; turning the wheel scrolls
/// it too, a tap switches to the highlighted mode, and it closes by itself after a few idle seconds
/// without changing anything.
/// </para>
/// </summary>
public partial class LoupedeckLiveSController
{
    // A tap must stay within this many pixels of where it started (on the 240px screen) and
    // lift within the time limit, so a finger resting on or dragged across the screen is not a
    // press.
    private const int WheelTapMaxTravel = 40;
    private const int WheelTapMaxMs = 800;

    // One push of the wheel can report a short burst of start/end pairs; taps closer together
    // than this are one press.
    private const int WheelTapDebounceMs = 250;

    // A swipe must travel at least this far horizontally (on the 240px screen) and clearly more
    // than it moved vertically, so a press that wobbles or a vertical drag never switches.
    private const int WheelSwipeMinTravel = 60;
    private const double WheelSwipeDominance = 1.5;

    // Touch-down position and time per firmware touch id, and the latest position seen while the
    // finger moves. Only touched from the serial read thread, which raises every wheel touch.
    private readonly Dictionary<byte, (int X, int Y, long Timestamp)> _wheelTouchStarts = new();
    private readonly Dictionary<byte, (int X, int Y)> _wheelTouchLast = new();
    private long _lastWheelTapTimestamp;

    // Touch ids a plugin claimed through OnWheelTouch; the host runs no tap, swipe or menu for them.
    // Serial read thread only, like the dictionaries above.
    private readonly HashSet<byte> _wheelTouchClaimed = new();

    // Mode menu state. Touched from the serial read thread (touches, turns) and the auto-close
    // timer, hence the lock. The menu belongs to the page it was opened on: a page change closes it.
    private readonly Lock _wheelMenuLock = new();
    private IWheelModeHost _wheelMenuPage;
    private int _wheelMenuHighlight;
    private CancellationTokenSource _wheelMenuCloseCts;
    private const int WheelMenuIdleCloseMs = 4000;

    // Serialises wheel redraws and coalesces bursts — an adjustment command turned quickly
    // asks for one repaint per detent. Same scheme as the exclusive-mode redraw gate.
    private readonly SemaphoreSlim _wheelRedrawGate = new(1, 1);
    private long _wheelRequestedGen;
    private long _wheelDrawnGen;

    // Minimum gap between two wheel pushes, the same floor the side strips have: a fast spin of
    // an adjustment command asks for a repaint per detent, and each one is a 240x240 frame.
    private const int WheelMinRedrawMs = 33;
    private long _wheelLastDrawTick;

    private bool IsWheelIndex(int globalIndex) =>
        globalIndex == Device.WheelRotaryIndex && deviceService.Device?.HasWheel == true;

    /// <summary>
    /// Repaints the wheel screen from the current touch page's wheel binding — public entry for
    /// the UI after the user edits the wheel. A no-op on devices without a wheel.
    /// </summary>
    public Task RefreshWheel() => RedrawWheel();

    /// <summary>Side of the connected device's wheel screen in pixels, or 0 without a wheel.</summary>
    public int WheelScreenSize => deviceService.Device is { HasWheel: true } d ? d.WheelScreenSize : 0;

    /// <inheritdoc/>
    public event Action WheelModeChanged;

    /// <inheritdoc/>
    public Task RefreshWheelAnimationFrame()
    {
        if (deviceService.Device is not { HasWheel: true }) return Task.CompletedTask;

        // The menu is a static frame; an animation tick must not repaint it (or fight its idle close).
        if (TryGetOpenWheelMenu(config.CurrentWheelHost, out _)) return Task.CompletedTask;

        return RedrawWheel();
    }

    /// <inheritdoc/>
    public Task RefreshWheelCanvasFrame() =>
        _wheelDrawnFromCanvas ? RefreshWheelAnimationFrame() : Task.CompletedTask;

    // Whether the last wheel frame (other than the mode menu) was the user's canvas. A takeover, a
    // bound renderer or the automatic layout drawing instead each repaint on their own terms, and a
    // change of who draws always comes with a full RedrawWheel, which sets this again.
    private volatile bool _wheelDrawnFromCanvas;

    /// <summary>
    /// Subscribes the layer canvases a wheel mode shows — its custom
    /// <see cref="Models.RotaryButton.Canvas"/>, or the canvases of its segments when split — to
    /// the live redraw pipeline, so editing their layers repaints the wheel screen immediately
    /// (mirroring <see cref="RegisterStripCanvas"/> for the side strips). Idempotent;
    /// <see cref="RedrawWheel"/> calls it on every paint so page, mode, workspace and profile
    /// switches need no extra wiring.
    /// </summary>
    public void RegisterWheelCanvas(Models.RotaryButton wheel)
    {
        var canvases = wheel == null
            ? []
            : wheel.VisibleCanvases().Select(v => v.Canvas).ToArray();

        lock (_wiredWheelCanvases)
        {
            if (_wiredWheelCanvases.SetEquals(canvases)) return;

            // Only the canvases on the glass are wired: those of a mode no longer showing, a
            // canvas that was dropped (automatic layout) or a hidden segment are let go.
            foreach (var old in _wiredWheelCanvases.Except(canvases).ToArray())
            {
                old.ItemChanged -= WheelCanvasItemChanged;
                _wiredWheelCanvases.Remove(old);
            }

            foreach (var canvas in canvases)
            {
                if (_wiredWheelCanvases.Add(canvas))
                    canvas.ItemChanged += WheelCanvasItemChanged;
            }
        }
    }

    /// <summary>The wheel canvases currently subscribed to <see cref="WheelCanvasItemChanged"/>.</summary>
    private readonly HashSet<Models.TouchButton> _wiredWheelCanvases = new(ReferenceEqualityComparer.Instance);

    // The background slot of the wheel mode on the glass, subscribed so editing it repaints the wheel.
    private Models.WallpaperSlot _wiredWheelBackground;

    /// <summary>
    /// Subscribes the background of the wheel mode on the glass (issue #743), letting go of the one
    /// before, so a background edit in the settings repaints the wheel. Idempotent; called on every
    /// paint like <see cref="RegisterWheelCanvas"/>.
    /// </summary>
    private void RegisterWheelBackground(Models.RotaryButton wheel)
    {
        var slot = wheel?.WheelBackground;
        lock (_wiredWheelCanvases)
        {
            if (ReferenceEquals(_wiredWheelBackground, slot)) return;
            _wiredWheelBackground?.Changed -= WheelBackgroundChanged;
            _wiredWheelBackground = slot;
            _wiredWheelBackground?.Changed += WheelBackgroundChanged;
        }
    }

    private void WheelBackgroundChanged(object sender, EventArgs e)
    {
        if (!ReferenceEquals(config.CurrentWheelHost?.Wheel?.WheelBackground, sender)) return;
        _ = RedrawWheel();
    }

    private void WheelCanvasItemChanged(object sender, EventArgs e)
    {
        // A canvas of a mode that is no longer showing can still be subscribed; only the
        // active mode's edits reach the glass. RedrawWheel guards the device state itself.
        var wheel = config.CurrentWheelHost?.Wheel;
        if (wheel == null || !wheel.VisibleCanvases().Any(v => ReferenceEquals(v.Canvas, sender))) return;
        _ = RedrawWheel();
    }

    /// <summary>
    /// Renders the current page's wheel binding and pushes it to the wheel screen, mirroring the
    /// frame onto <see cref="Models.RotaryButton.RenderedImage"/> for the device view. Skipped
    /// while something else owns the hardware; its release repaints through
    /// <see cref="RedrawSideStrips"/>.
    /// </summary>
    private async Task RedrawWheel()
    {
        var device = deviceService.Device;
        if (device is not { HasWheel: true }) return;
        if (_isDeviceOff || _screensaverActive || _fullDisplayActive) return;

        var requested = Interlocked.Increment(ref _wheelRequestedGen);

        await _wheelRedrawGate.WaitAsync();
        try
        {
            // Coalesced away: an earlier waiter already drew state at least this fresh.
            if (Interlocked.Read(ref _wheelDrawnGen) >= requested) return;

            // Waiting here lets the requests of a burst pile up behind this one; the snapshot
            // below then covers them all with a single frame.
            var since = Environment.TickCount64 - _wheelLastDrawTick;
            if (since < WheelMinRedrawMs)
                await Task.Delay((int)(WheelMinRedrawMs - since));

            var snapshot = Interlocked.Read(ref _wheelRequestedGen);

            var page = config.CurrentWheelHost;
            var wheel = page?.Wheel;
            if (wheel == null) return;
            RegisterWheelBackground(wheel);

            SkiaSharp.SKBitmap frame;
            if (TryGetOpenWheelMenu(page, out var highlight))
            {
                var labels = page.WheelModes.Select((mode, i) =>
                    string.IsNullOrWhiteSpace(mode?.DisplayText) ? $"Mode {i + 1}" : mode.DisplayText).ToList();
                frame = BitmapHelper.RenderWheelMenu(labels, highlight, device.WheelScreenSize);
            }
            else
            {
                // Resolved before rendering, outside the Skia gate — see RenderStripFor.
                AdjustmentValue? value = ResolveDialAdjustmentValue(wheel, Device.WheelRotaryIndex);

                // A takeover's drawing wins over the page; a plugin renderer bound to the wheel wins
                // over the user's canvas and the automatic layout. Each falls through when it declines.
                TimeSpan interval = TimeSpan.Zero;
                frame = RenderExclusiveWheel(device.WheelScreenSize)
                        ?? RenderBoundWheel(wheel, value, device.WheelScreenSize, out interval);
                SchedulePluginWheel(interval);

                _wheelDrawnFromCanvas = frame == null && (wheel.IsSplit || wheel.Canvas != null);
                BitmapHelper.WheelBackdrop backdrop = frame == null
                    ? BitmapHelper.ResolveWheelBackdrop(config, wheel, device.WheelScreenSize)
                    : default;
                if (frame == null && wheel.IsSplit)
                {
                    RegisterWheelCanvas(wheel);
                    frame = BitmapHelper.RenderWheelSegments(wheel, value, device.WheelScreenSize, backdrop);
                }
                else if (frame == null && wheel.Canvas != null)
                {
                    RegisterWheelCanvas(wheel);
                    frame = BitmapHelper.RenderWheelCanvas(wheel, wheel.Canvas, value, device.WheelScreenSize, backdrop);
                }
                else if (frame == null)
                {
                    frame = BitmapHelper.RenderWheelScreen(wheel, value, device.WheelScreenSize, backdrop);
                }

                // A takeover owns the whole screen; any other wheel look gets the fn ring.
                if (frame != null && !_wheelDrawnByExclusive && ShowsFnRing(wheel))
                    frame = BitmapHelper.AddWheelRing(frame, FnRingColor(), device.WheelScreenSize);
            }

            // The setter owns the bitmap's lifetime (deferred dispose); the push below and the
            // UI binding both read it, so it is not disposed here.
            wheel.RenderedImage = frame;
            await device.DrawWheelScreen(frame);

            Interlocked.Exchange(ref _wheelDrawnGen, snapshot);
            _wheelLastDrawTick = Environment.TickCount64;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Wheel redraw failed: {ex.Message}");
        }
        finally
        {
            _wheelRedrawGate.Release();
        }
    }

    // Set by the wheel touch and swipe commands (#782). Not saved: a restart lets touch through.
    private volatile bool _wheelTouchBlocked;
    private volatile bool _wheelSwipesBlocked;

    public void SetWheelTouchBlocked(bool? blocked) =>
        _wheelTouchBlocked = blocked ?? !_wheelTouchBlocked;

    public void SetWheelSwipesBlocked(bool? blocked) =>
        _wheelSwipesBlocked = blocked ?? !_wheelSwipesBlocked;

    /// <summary>Forgets a touch without acting on it, and silences the pulse it started.</summary>
    private void DropWheelTouch(byte id)
    {
        _wheelTouchLast.Remove(id, out _);
        _wheelTouchClaimed.Remove(id);
        if (_wheelTouchStarts.Remove(id, out _) && ResolveWheelVibrationPattern().HasValue)
            deviceService.Device?.Vibrate(Constants.VibrationPattern.Off);
    }

    /// <summary>
    /// Turns touches on the wheel screen into presses and workspace swipes. The firmware reports a
    /// held finger as repeated TOUCH_START frames for the same id, so only the first one records the
    /// start; the later ones track where the finger has moved to. Every frame is offered to the
    /// plugin wheel input first (<see cref="TryOfferWheelTouch"/>); a touch it claims runs no gesture.
    /// </summary>
    private void OnWheelTouch(object sender, TouchEventArgs e)
    {
        var touch = e.ChangedTouch;
        if (touch == null) return;

        if (_wheelTouchBlocked)
        {
            // A touch that began before the block still has to end cleanly, or its id stays
            // recorded and the next touch with that id counts as a move.
            if (e.EventType == Constants.TouchEventType.TOUCH_END)
            {
                // A plugin that claimed the touch still gets its end, or it keeps a finger down.
                if (_wheelTouchClaimed.Contains(touch.Id))
                    TryOfferWheelTouch(WheelTouchPhase.End, touch.X, touch.Y, touch.Id);
                DropWheelTouch(touch.Id);
            }
            return;
        }

        if (e.EventType != Constants.TouchEventType.TOUCH_END)
        {
            if (_wheelTouchStarts.ContainsKey(touch.Id))
            {
                _wheelTouchLast[touch.Id] = (touch.X, touch.Y);
                if (TryOfferWheelTouch(WheelTouchPhase.Move, touch.X, touch.Y, touch.Id))
                    _wheelTouchClaimed.Add(touch.Id);
                return;
            }

            // Any input resets the screensaver idle timer; a touch that stops a running
            // screensaver was a wake gesture, so its release must not press.
            using (router.Enter(serviceProvider))
            {
                if (screensaver.NotifyActivity()) return;
            }

            // The wheel screen pulses on touch like a touch key: fires at once, before any gesture
            // or plugin decides what the touch means.
            if (ResolveWheelVibrationPattern() is { } pattern)
                deviceService.Device.Vibrate(pattern);

            _wheelTouchStarts[touch.Id] = (touch.X, touch.Y, Stopwatch.GetTimestamp());
            _wheelTouchLast[touch.Id] = (touch.X, touch.Y);
            _wheelTouchClaimed.Remove(touch.Id);
            if (TryOfferWheelTouch(WheelTouchPhase.Start, touch.X, touch.Y, touch.Id))
                _wheelTouchClaimed.Add(touch.Id);
            return;
        }

        if (!_wheelTouchStarts.Remove(touch.Id, out var start)) return;

        // A lifted finger silences its pulse, the same way a touch key's release does.
        if (ResolveWheelVibrationPattern().HasValue)
            deviceService.Device.Vibrate(Constants.VibrationPattern.Off);
        _wheelTouchLast.Remove(touch.Id, out var last);
        var claimed = _wheelTouchClaimed.Remove(touch.Id);

        // The end frame normally carries the lift-off position; fall back to the last move if it
        // reports nothing past the start.
        var endX = touch.X;
        var endY = touch.Y;
        if (endX == start.X && endY == start.Y)
            (endX, endY) = last;

        if (TryOfferWheelTouch(WheelTouchPhase.End, endX, endY, touch.Id) || claimed)
            return;

        var dx = endX - start.X;
        var dy = endY - start.Y;
        bool horizontal = Math.Abs(dx) >= WheelSwipeMinTravel && Math.Abs(dx) >= Math.Abs(dy) * WheelSwipeDominance;
        bool vertical = Math.Abs(dy) >= WheelSwipeMinTravel && Math.Abs(dy) >= Math.Abs(dx) * WheelSwipeDominance;

        // The fn lock and the swipe block stop every swipe, so turning the wheel cannot switch the
        // page or mode by accident (#782). A tap still works.
        if ((horizontal || vertical) && (_wheelSwipesBlocked || FnLocked()))
            return;

        if (horizontal)
        {
            if (TryOfferWheelSwipe(dx < 0 ? WheelSwipeDirection.Left : WheelSwipeDirection.Right)) return;
            CloseWheelMenu(redraw: false);
            OnWheelSwiped(next: dx < 0);
            return;
        }

        if (vertical)
        {
            if (TryOfferWheelSwipe(dy < 0 ? WheelSwipeDirection.Up : WheelSwipeDirection.Down)) return;

            // Swiping up scrolls the list up, bringing the next mode into the middle.
            StepWheelMenu(dy < 0 ? 1 : -1);
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var travel = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (travel > WheelTapMaxTravel || StopwatchMs(now - start.Timestamp) > WheelTapMaxMs)
            return;

        if (_lastWheelTapTimestamp != 0 && StopwatchMs(now - _lastWheelTapTimestamp) < WheelTapDebounceMs)
            return;
        _lastWheelTapTimestamp = now;

        if (TrySelectWheelMenuHighlight()) return;
        OnWheelPressed(start.X, start.Y);
    }

    /// <summary>
    /// Offers a wheel-screen touch frame to the plugin wheel input (see <see cref="CanDeliverWheelInput"/>):
    /// the exclusive provider owning the wheel's press, else the first command bound to the active wheel
    /// mode that implements <see cref="IWheelInputHandler"/>. True when the plugin claims the touch.
    /// </summary>
    private bool TryOfferWheelTouch(WheelTouchPhase phase, int x, int y, byte id)
    {
        using var _routerScope = router.Enter(serviceProvider);
        if (!CanDeliverWheelInput()) return false;

        var max = WheelScreenSize - 1;
        var touch = new WheelTouch(phase, Math.Clamp(x, 0, max), Math.Clamp(y, 0, max), id);

        if (exclusiveMode.OwnsWheel(ExclusiveControlScope.RotaryPress))
        {
            try { return exclusiveMode.Current?.OnWheelTouch(touch) == true; }
            catch (Exception ex)
            {
                Console.WriteLine($"Exclusive wheel touch: {ex.Message}");
                return false;
            }
        }

        return WheelInputCommand() is { } command &&
               commandService.TryHandleWheelTouch(command, Device.WheelRotaryIndex, touch);
    }

    /// <summary>Offers a recognised wheel swipe to the plugin wheel input, like <see cref="TryOfferWheelTouch"/>.
    /// True when handled.</summary>
    private bool TryOfferWheelSwipe(WheelSwipeDirection direction)
    {
        using var _routerScope = router.Enter(serviceProvider);
        if (!CanDeliverWheelInput()) return false;

        if (exclusiveMode.OwnsWheel(ExclusiveControlScope.RotaryPress))
        {
            try { return exclusiveMode.Current?.OnWheelSwiped(direction) == true; }
            catch (Exception ex)
            {
                Console.WriteLine($"Exclusive wheel swipe: {ex.Message}");
                return false;
            }
        }

        return WheelInputCommand() is { } command &&
               commandService.TryHandleWheelSwipe(command, Device.WheelRotaryIndex, direction);
    }

    /// <summary>
    /// Plugin wheel input is withheld while the device is off, a screensaver or display takeover owns
    /// the screens (a touch then only wakes or stops them), the mode menu is open, or a folder is open
    /// without an exclusive provider owning the wheel.
    /// </summary>
    private bool CanDeliverWheelInput()
    {
        if (_isDeviceOff || _screensaverActive || _fullDisplayActive) return false;
        if (TryGetOpenWheelMenu(config.CurrentWheelHost, out _)) return false;
        return !folderNav.IsActive || exclusiveMode.OwnsWheel(ExclusiveControlScope.RotaryPress);
    }

    /// <summary>The first wheel binding of the active wheel mode that handles wheel input, in the same
    /// order the wheel renderer is resolved in (<see cref="RenderBoundWheel"/>), or null.</summary>
    private CommandBinding WheelInputCommand()
    {
        var wheel = config.CurrentWheelHost?.Wheel;
        if (wheel == null) return null;

        foreach (var command in wheel.DialCommands())
        {
            if (commandService.IsWheelInputHandler(command)) return command;
        }

        return null;
    }

    /// <summary>
    /// True (with the highlighted index) while the mode menu is open on <paramref name="page"/>.
    /// A menu left open on another page is stale and closed here.
    /// </summary>
    private bool TryGetOpenWheelMenu(IWheelModeHost page, out int highlight)
    {
        lock (_wheelMenuLock)
        {
            highlight = _wheelMenuHighlight;
            if (_wheelMenuPage == null) return false;
            if (ReferenceEquals(_wheelMenuPage, page) && page.WheelModes.Count > 1) return true;

            _wheelMenuPage = null;
            _wheelMenuCloseCts?.Cancel();
            return false;
        }
    }

    /// <summary>
    /// Opens the mode menu (on the active mode) or moves its highlight by <paramref name="step"/>,
    /// wrapping, and restarts the idle close. A no-op on a page with a single mode, or while
    /// something else owns the wheel.
    /// </summary>
    private void StepWheelMenu(int step)
    {
        using var _routerScope = router.Enter(serviceProvider);
        if (StopFullDisplayOnInput()) return;
        if (_isDeviceOff || folderNav.IsActive || exclusiveMode.OwnsWheel(ExclusiveControlScope.RotaryPress))
            return;

        var page = config.CurrentWheelHost;
        var count = page?.WheelModes.Count ?? 0;
        if (count < 2) return;

        lock (_wheelMenuLock)
        {
            if (!ReferenceEquals(_wheelMenuPage, page))
            {
                _wheelMenuPage = page;
                _wheelMenuHighlight = Math.Clamp(page.WheelModeIndex, 0, count - 1);
            }

            _wheelMenuHighlight = ((_wheelMenuHighlight + step) % count + count) % count;
            RestartWheelMenuCloseTimer();
        }

        _ = RedrawWheel();
    }

    /// <summary>While the mode menu is open, a wheel turn scrolls its highlight instead of running the
    /// active mode's command. Returns true when the turn was consumed.</summary>
    private bool TryScrollWheelMenu(int delta)
    {
        if (!TryGetOpenWheelMenu(config.CurrentWheelHost, out _)) return false;
        StepWheelMenu(Math.Sign(delta));
        return true;
    }

    /// <summary>Tap while the mode menu is open: activate the highlighted mode and close the menu.</summary>
    private bool TrySelectWheelMenuHighlight()
    {
        var page = config.CurrentWheelHost;
        if (!TryGetOpenWheelMenu(page, out var highlight)) return false;

        CloseWheelMenu(redraw: false);
        SelectWheelModeIndex(page, highlight);
        return true;
    }

    private void RestartWheelMenuCloseTimer()
    {
        _wheelMenuCloseCts?.Cancel();
        var cts = _wheelMenuCloseCts = new CancellationTokenSource();
        _ = Task.Delay(WheelMenuIdleCloseMs, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            lock (_wheelMenuLock)
            {
                if (!ReferenceEquals(_wheelMenuCloseCts, cts)) return;
            }
            CloseWheelMenu(redraw: true);
        }, TaskScheduler.Default);
    }

    private void CloseWheelMenu(bool redraw)
    {
        lock (_wheelMenuLock)
        {
            if (_wheelMenuPage == null) return;
            _wheelMenuPage = null;
            _wheelMenuCloseCts?.Cancel();
        }

        if (redraw) _ = RedrawWheel();
    }

    private void SelectWheelModeIndex(IWheelModeHost page, int index)
    {
        if (page == null || page.WheelModes.Count == 0) return;
        page.WheelModeIndex = ((index % page.WheelModes.Count) + page.WheelModes.Count) % page.WheelModes.Count;
        SaveConfig();
        _ = RedrawWheel();
        WheelModeChanged?.Invoke();
    }

    /// <summary>
    /// Puts the CT centre wheel of the active workspace back on its first page, as the dials are
    /// when a workspace is opened (issue #806): the workspace's own wheel pages, and the wheel
    /// modes of every touch page for a wheel that follows the touch pages. Callers redraw.
    /// </summary>
    private void ResetWheelPages()
    {
        CloseWheelMenu(redraw: false);

        Workspace workspace = config.ActiveWorkspace;
        if (workspace == null) return;

        workspace.WheelPages?.WheelModeIndex = 0;
        foreach (TouchButtonPage page in workspace.TouchButtonPages ?? [])
            page?.WheelModeIndex = 0;
    }

    /// <inheritdoc/>
    public void ReloadWheel()
    {
        CloseWheelMenu(redraw: false);
        _ = RedrawWheel();
        WheelModeChanged?.Invoke();
    }

    // ───────── Wheel-mode editing (device view pager) ─────────

    /// <summary>Activates the next/previous wheel mode of the current page (wrapping).</summary>
    public void StepWheelMode(int step)
    {
        var page = config.CurrentWheelHost;
        if (page == null) return;
        CloseWheelMenu(redraw: false);
        SelectWheelModeIndex(page, page.WheelModeIndex + step);
    }

    /// <summary>
    /// Activates the wheel mode at <paramref name="index"/> (0-based) of the current page. False when
    /// the device has no wheel or the index is out of range.
    /// </summary>
    public bool GotoWheelMode(int index)
    {
        if (deviceService.Device is not { HasWheel: true }) return false;
        var page = config.CurrentWheelHost;
        if (page == null || index < 0 || index >= page.WheelModes.Count) return false;
        CloseWheelMenu(redraw: false);
        SelectWheelModeIndex(page, index);
        return true;
    }

    /// <summary>
    /// Adds a wheel mode after the active one and activates it: empty, or filled from
    /// <paramref name="snapshot"/> (a <see cref="Services.ButtonSnapshot"/> of a wheel mode or dial).
    /// </summary>
    public void AddWheelMode(string snapshot = null)
    {
        var page = config.CurrentWheelHost;
        if (page == null) return;
        CloseWheelMenu(redraw: false);

        RotaryButton mode = Models.TouchButtonPage.NewWheelMode();
        Services.ButtonSnapshot.Apply(snapshot, mode);

        var insertAt = Math.Clamp(page.WheelModeIndex + 1, 0, page.WheelModes.Count);
        page.WheelModes.Insert(insertAt, mode);
        page.NotifyWheelModesChanged();
        SelectWheelModeIndex(page, insertAt);
    }

    /// <summary>Adds a copy of the active wheel mode after it and activates the copy (issue #759).</summary>
    public void DuplicateWheelMode() =>
        AddWheelMode(Services.ButtonSnapshot.Capture(config.CurrentWheelHost?.Wheel));

    /// <summary>Deletes the active wheel mode; the last remaining mode is never deleted.</summary>
    public void DeleteWheelMode()
    {
        var page = config.CurrentWheelHost;
        if (page == null || page.WheelModes.Count < 2) return;
        CloseWheelMenu(redraw: false);

        var index = Math.Clamp(page.WheelModeIndex, 0, page.WheelModes.Count - 1);
        page.WheelModes.RemoveAt(index);
        page.NotifyWheelModesChanged();
        SelectWheelModeIndex(page, Math.Min(index, page.WheelModes.Count - 1));
    }

    /// <summary>
    /// Switches to the next or previous workspace of the active profile (wrapping), through the
    /// same commands a button would bind, so the switch pins auto-switching and repaints exactly as
    /// any manual workspace change. Ignored while the device is off, a folder is open, or an
    /// exclusive provider owns the wheel's press; a display takeover consumes it as a wake.
    /// </summary>
    private void OnWheelSwiped(bool next)
    {
        using var _routerScope = router.Enter(serviceProvider);

        if (StopFullDisplayOnInput()) return;
        if (_isDeviceOff || folderNav.IsActive || exclusiveMode.OwnsWheel(ExclusiveControlScope.RotaryPress))
            return;

        FireAndForget(next ? "System.NextWorkspace" : "System.PreviousWorkspace", ButtonTargets.RotaryEncoder,
            Device.WheelRotaryIndex);
    }

    /// <summary>
    /// Runs the wheel's press, with the same precedence as a side dial's press in
    /// <see cref="OnSimpleButtonPress"/>: a display takeover, an exclusive provider that owns
    /// the wheel's press, an open folder's rotary override, then the user's binding. On a split
    /// wheel the binding is that of the segment under (<paramref name="x"/>, <paramref name="y"/>),
    /// where the finger first touched.
    /// </summary>
    private void OnWheelPressed(int x, int y)
    {
        using var _routerScope = router.Enter(serviceProvider);

        if (StopFullDisplayOnInput()) return;

        const int index = Device.WheelRotaryIndex;

        if (exclusiveMode.OwnsWheel(ExclusiveControlScope.RotaryPress))
        {
            try { exclusiveMode.Current?.OnRotaryPressed(index); }
            catch (Exception ex) { Console.WriteLine($"Exclusive wheel press: {ex.Message}"); }
            return;
        }

        if (folderNav.IsActive)
        {
            if (folderNav.CurrentProvider?.RotaryOverrides is { } overrides &&
                overrides.TryGetValue(index, out var ov) && ov.OnPress != null)
            {
                try { ov.OnPress().GetAwaiter().GetResult(); }
                catch (Exception ex) { Console.WriteLine($"Folder wheel press failed: {ex.Message}"); }
            }
            return;
        }

        var wheel = config.CurrentWheelHost?.Wheel;
        if (wheel == null) return;
        if (_isDeviceOff && !wheel.EnableWhenOff) return;

        if (wheel.IsSplit)
        {
            PressWheelSegment(wheel, x, y);
            return;
        }

        var command = Shifted(RotaryPressCommand(wheel), wheel.FnCommand);
        if (command == null) return;

        FireAndForget(command, ButtonTargets.RotaryEncoder, index);
    }

    /// <summary>
    /// Runs the press command of the segment of a split <paramref name="wheel"/> that contains
    /// (<paramref name="x"/>, <paramref name="y"/>). The plugin sees the segment through the button
    /// key (<see cref="WheelSegmentRegistry"/>). An empty segment does nothing.
    /// </summary>
    private void PressWheelSegment(Models.RotaryButton wheel, int x, int y)
    {
        var segments = wheel.ActiveSegments();
        int index = WheelSplitGeometry.HitTest(wheel.SplitMode, x, y, WheelScreenSize);
        if (index < 0 || index >= segments.Count) return;

        var segment = segments[index];
        CommandBinding command = Shifted(segment.Command, segment.FnCommand);
        if (CommandBinding.IsNullOrEmpty(command)) return;

        WheelSegmentRegistry.Set(segment.RuntimeKey, wheel.SegmentInfo(index));
        FireAndForget(command, ButtonTargets.RotaryEncoder, Device.WheelRotaryIndex,
            buttonKey: segment.RuntimeKey);
    }
}
