using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services;
using LoupixDeck.Utils;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace LoupixDeck.Controllers;

/// <summary>
/// Strip tap looks: on a segmented side strip, a dial set to <see cref="StripSegmentLook.TapCommand"/>
/// shows the key image its strip tap command draws (<see cref="IDisplayImageCommand"/>, such as a
/// like toggle), so the segment looks and updates like that command's touch key.
/// <para>
/// The image is drawn the way a touch key's is (see <c>DynamicTextManager</c>): into a recording of
/// its own, under the Skia gate only for the plugin's drawing, with the binding's parameters and
/// sequence, the state it shows and a runtime key. The strip render then only draws the cached
/// frame, so no plugin code runs inside it, and a frame is pushed only when its pixels change.
/// </para>
/// </summary>
public partial class LoupedeckLiveSController
{
    /// <summary>How often the poll checks whether a strip with a tap look is due for a refresh.</summary>
    private const int TapLookTickMs = 1000;

    /// <summary>Shortest refresh interval for a tap look, whatever the command asks for.</summary>
    private static readonly TimeSpan TapLookMinInterval = TimeSpan.FromSeconds(1);

    /// <summary>The image a tap look last drew for one segment, and the state it was drawn in.</summary>
    private sealed class TapLookFrame
    {
        public RotaryButton Dial;
        public CommandBinding Command;
        public string State;
        public SKBitmap Image;
    }

    private readonly Dictionary<int, TapLookFrame>[] _tapLookFrames = [new(), new()];
    private readonly Lock[] _tapLookLocks = [new(), new()];
    private readonly long[] _tapLookDrawnTick = new long[2];

    /// <summary>Set when a refresh found the side busy, so the running one does another pass.</summary>
    private readonly bool[] _tapLookRerun = new bool[2];

    /// <summary>
    /// States plugins pushed for a command since the last refresh, per side, keyed by command name.
    /// Only <see cref="UpdateTapLookFrames"/> applies them to frames, under its side lock, so a push
    /// cannot be overwritten by a refresh that was already running.
    /// </summary>
    private readonly Dictionary<string, string>[] _tapLookPendingStates = [new(), new()];

    /// <summary>
    /// The last state plugins pushed for each command, by command name. It outlives the frames, so a
    /// segment drawn again after a page or profile switch starts in that state, like a touch key.
    /// </summary>
    private readonly Dictionary<string, string> _tapLookPushedStates = new(StringComparer.Ordinal);

    private Timer _tapLookTimer;
    private IButtonStateService _tapLookStates;
    private volatile bool _tapLookStopped;

    /// <summary>The strip tap command whose key image the dial's segment shows, or null.</summary>
    private CommandBinding TapLookCommand(RotaryButton dial) =>
        dial is { StripLook: StripSegmentLook.TapCommand } &&
        commandService.GetImageRenderInterval(dial.StripTapCommand) != null
            ? dial.StripTapCommand
            : null;

    /// <summary>The runtime key a segment's tap look is drawn with, like a touch key's.</summary>
    private static string TapLookRuntimeKey(RotarySide side, int segment) =>
        $"strip-{(side == RotarySide.Right ? "right" : "left")}-{segment}";

    /// <summary>
    /// The cached tap-look image of each dial on <paramref name="page"/>, or null for the dial look.
    /// Never calls a plugin: <see cref="UpdateTapLookFrames"/> draws the images beforehand.
    /// </summary>
    private Func<int, SKBitmap> TapImageFor(RotaryButtonPage page, RotarySide side)
    {
        if (page is not { StripMode: StripMode.Segmented }) return null;

        Dictionary<int, TapLookFrame> frames = _tapLookFrames[SideIndex(side)];
        System.Collections.ObjectModel.ObservableCollection<RotaryButton> buttons = page.RotaryButtons;
        return i =>
        {
            RotaryButton dial = buttons?.ElementAtOrDefault(i);
            lock (frames)
            {
                return frames.TryGetValue(i, out TapLookFrame frame) && ReferenceEquals(frame.Dial, dial) &&
                       Equals(frame.Command, TapLookCommand(dial))
                    ? frame.Image
                    : null;
            }
        };
    }

    /// <summary>True when a dial on the page shows a tap look that has no frame drawn yet.</summary>
    private bool TapLookFramesMissing(RotaryButtonPage page, RotarySide side)
    {
        if (page is not { StripMode: StripMode.Segmented, RotaryButtons: { } buttons }) return false;

        Dictionary<int, TapLookFrame> frames = _tapLookFrames[SideIndex(side)];
        lock (frames)
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                CommandBinding command = TapLookCommand(buttons[i]);
                if (command == null) continue;

                // A frame counts once drawn or declined; only the poll retries a declined one.
                if (!frames.TryGetValue(i, out TapLookFrame frame) || !ReferenceEquals(frame.Dial, buttons[i]) ||
                    !Equals(frame.Command, command))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Draws the tap look of every dial on the side's current page and caches it. Returns true when
    /// any segment's image changed (pixels, or a look added or removed). Runs outside the strip
    /// render; the plugin draws into its own recording, under the Skia gate like a touch key.
    /// Never waits: when another refresh of the same side is running it returns false at once, so
    /// a slow plugin cannot pile up waiting threads (see <see cref="RefreshTapLookSide"/>).
    /// </summary>
    private bool UpdateTapLookFrames(RotarySide side)
    {
        int idx = SideIndex(side);
        if (_tapLookStopped || !_tapLookLocks[idx].TryEnter()) return false;

        bool changed;
        try
        {
            changed = !_tapLookStopped && UpdateTapLookFramesLocked(side, idx);
        }
        finally
        {
            _tapLookLocks[idx].Exit();
        }

        // A request that found the side busy meanwhile (see RefreshTapLookSide) gets its own pass.
        if (Volatile.Read(ref _tapLookRerun[idx]))
            _ = Task.Run(() => RefreshTapLookSide(side, idx));

        return changed;
    }

    /// <summary>
    /// Refreshes a side's tap looks and pushes the strip after each pass that changed an image. A
    /// request that finds the side busy is not dropped: it marks the side before trying, and the
    /// refresh holding the side sees the mark once it lets go and runs another pass. So a busy side
    /// never leaves a request to the poll, and a stream of requests still redraws after each pass.
    /// </summary>
    private void RefreshTapLookSide(RotarySide side, int idx)
    {
        Volatile.Write(ref _tapLookRerun[idx], true);
        while (Volatile.Read(ref _tapLookRerun[idx]) && TapLookRefreshAllowed(idx))
        {
            if (!_tapLookLocks[idx].TryEnter()) return;

            bool changed;
            try
            {
                Volatile.Write(ref _tapLookRerun[idx], false);
                changed = !_tapLookStopped && UpdateTapLookFramesLocked(side, idx);
            }
            finally
            {
                _tapLookLocks[idx].Exit();
            }

            if (changed && TapLookRefreshAllowed(idx))
                _ = RedrawStripCoalesced(side, idx);
        }
    }

    private bool UpdateTapLookFramesLocked(RotarySide side, int idx)
    {
        RotaryButtonPage page = pageManager.GetCurrentRotaryPage(side);
        Dictionary<int, TapLookFrame> frames = _tapLookFrames[idx];
        bool changed = false;

        Dictionary<string, string> pushed;
        lock (_tapLookPendingStates[idx])
        {
            pushed = new Dictionary<string, string>(_tapLookPendingStates[idx], StringComparer.Ordinal);
            _tapLookPendingStates[idx].Clear();
        }

        System.Collections.ObjectModel.ObservableCollection<RotaryButton> buttons =
            page is { StripMode: StripMode.Segmented } ? page.RotaryButtons : null;
        int count = buttons?.Count ?? 0;
        int segmentHeight = count > 0 ? (int)Math.Round(StripHeight / (double)count) : 0;

        for (int i = 0; i < Math.Max(count, RotaryButtonPage.StripSegmentCount); i++)
        {
            RotaryButton dial = i < count ? buttons[i] : null;
            CommandBinding command = TapLookCommand(dial);

            TapLookFrame frame;
            lock (frames) frames.TryGetValue(i, out frame);

            if (command == null)
            {
                if (frame != null)
                {
                    changed |= frame.Image != null;
                    RetireTapLookFrame(frames, i, frame);
                }

                continue;
            }

            // The state carries on for the same dial and command; a new one starts from the state
            // last pushed for the command, if any. A push since the last refresh wins over both.
            bool same = frame != null && ReferenceEquals(frame.Dial, dial) && Equals(frame.Command, command);
            string name = command.First?.Name;
            string remembered = same ? frame.State : LastPushedTapLookState(name);
            if (name != null && pushed.TryGetValue(name, out string pushedState))
                remembered = pushedState;

            string key = TapLookRuntimeKey(side, i);
            string state = commandService.ResolveImageState(command, remembered, key);
            SKBitmap image = RenderTapLookImage(command, state, key, segmentHeight);

            if (same && (image == null || SamePixels(frame.Image, image)))
            {
                // Declined (no data yet: the last image stays, never a partial one) or unchanged.
                frame.State = state;
                image?.Dispose();
                continue;
            }

            // A new image, or a first attempt for this dial and command. A declined first attempt
            // is kept as a frame without an image, so the strip shows the dial look and only the
            // poll tries again, rather than every strip render.
            TapLookFrame next = new() { Dial = dial, Command = command, State = state, Image = image };
            SKBitmap old;
            lock (SkiaRenderGate.Sync)
            {
                lock (frames)
                {
                    old = frames.TryGetValue(i, out TapLookFrame previous) ? previous.Image : null;
                    frames[i] = next;
                }

                old?.Dispose();
            }

            changed |= image != null || old != null;
        }

        return changed;
    }

    private string LastPushedTapLookState(string commandName)
    {
        if (commandName == null) return null;

        lock (_tapLookPushedStates)
            return _tapLookPushedStates.TryGetValue(commandName, out string state) ? state : null;
    }

    /// <summary>Draws one tap-look image into its own recording, or null when the command declines.</summary>
    private SKBitmap RenderTapLookImage(CommandBinding command, string state, string key, int segmentHeight)
    {
        if (segmentHeight <= 0) return null;

        try
        {
            using RecordedRender recording = new(StripWidth, segmentHeight);
            lock (SkiaRenderGate.Sync)
            {
                SkiaRenderCanvas canvas = new(recording.Canvas, StripWidth, segmentHeight);
                if (!commandService.TryRenderImage(command, state, key, canvas))
                    return null;

                SKBitmap image = recording.Finish();
                image?.SetImmutable();
                return image;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Strip tap look render failed: {ex.Message}");
            return null;
        }
    }

    private static bool SamePixels(SKBitmap current, SKBitmap candidate)
    {
        if (current == null || candidate == null) return false;

        lock (SkiaRenderGate.Sync)
        {
            return current.Width == candidate.Width && current.Height == candidate.Height &&
                   current.ColorType == candidate.ColorType && current.AlphaType == candidate.AlphaType &&
                   current.GetPixelSpan().SequenceEqual(candidate.GetPixelSpan());
        }
    }

    /// <summary>Drops one segment's frame, disposing its image under the Skia gate.</summary>
    private static void RetireTapLookFrame(Dictionary<int, TapLookFrame> frames, int segment, TapLookFrame frame)
    {
        lock (SkiaRenderGate.Sync)
        {
            lock (frames)
            {
                if (frames.TryGetValue(segment, out TapLookFrame current) && ReferenceEquals(current, frame))
                    frames.Remove(segment);
            }

            frame.Image?.Dispose();
        }
    }

    /// <summary>The shortest refresh interval of the tap looks on a page, or null when it has none.</summary>
    private TimeSpan? TapLookInterval(RotaryButtonPage page)
    {
        if (page is not { StripMode: StripMode.Segmented, RotaryButtons: { } buttons }) return null;

        // An index loop: the poll runs off the UI thread, which may edit the collection meanwhile.
        TimeSpan? shortest = null;
        for (int i = 0; i < buttons.Count; i++)
        {
            RotaryButton dial = buttons.ElementAtOrDefault(i);
            if (commandService.GetImageRenderInterval(TapLookCommand(dial)) is not { } interval) continue;
            if (interval < TapLookMinInterval) interval = TapLookMinInterval;
            if (shortest == null || interval < shortest) shortest = interval;
        }

        return shortest;
    }

    /// <summary>
    /// Starts the tap-look poll once and follows command states pushed to buttons, so a segment
    /// shows the state a plugin sets on its touch keys. <see cref="StopTapLookPoll"/> undoes both.
    /// </summary>
    private void StartTapLookPoll()
    {
        if (_tapLookTimer != null) return;

        _tapLookStates = serviceProvider.GetService<IButtonStateService>();
        if (_tapLookStates != null)
        {
            _tapLookStates.ActiveStateRequested += OnTapLookStateRequested;
            _tapLookStates.StatesRefreshRequested += RefreshTapLooksForCommand;
        }

        _tapLookTimer = new Timer(_ => OnTapLookTick(), null, TapLookTickMs, TapLookTickMs);
    }

    /// <summary>Stops the poll and the state subscription and frees the cached images (on shutdown).</summary>
    private void StopTapLookPoll()
    {
        // Refreshes already queued or running check this and stop short of plugins and frames.
        _tapLookStopped = true;
        _tapLookTimer?.Dispose();
        _tapLookTimer = null;

        if (_tapLookStates != null)
        {
            _tapLookStates.ActiveStateRequested -= OnTapLookStateRequested;
            _tapLookStates.StatesRefreshRequested -= RefreshTapLooksForCommand;
        }

        _tapLookStates = null;

        for (int idx = 0; idx < _tapLookFrames.Length; idx++)
        {
            // Briefly waits for a refresh still running on this side, so none stores a frame after
            // the cache is cleared; a plugin that hangs cannot hold up the shutdown for longer.
            bool entered = _tapLookLocks[idx].TryEnter(TimeSpan.FromSeconds(2));
            try
            {
                Dictionary<int, TapLookFrame> frames = _tapLookFrames[idx];
                List<KeyValuePair<int, TapLookFrame>> all;
                lock (frames) all = [.. frames];
                foreach ((int segment, TapLookFrame frame) in all)
                    RetireTapLookFrame(frames, segment, frame);
            }
            finally
            {
                if (entered) _tapLookLocks[idx].Exit();
            }
        }
    }

    /// <summary>True when the strips are in a state where a tap look should be refreshed.</summary>
    private bool TapLookRefreshAllowed(int idx) =>
        !_tapLookStopped && deviceService.Device?.HasSideStrips == true && !_isDeviceOff && !folderNav.IsActive &&
        !WorkspaceApplying && !_screensaverActive && !_fullDisplayActive &&
        !exclusiveMode.Owns(ExclusiveControlScope.SideDisplays) && !IsStripDragBusy(idx);

    private void OnTapLookTick()
    {
        try
        {
            foreach (RotarySide side in new[] { RotarySide.Left, RotarySide.Right })
            {
                int idx = SideIndex(side);
                TimeSpan? interval = TapLookInterval(pageManager.GetCurrentRotaryPage(side));
                if (interval == null)
                {
                    // The page shows no tap look any more: free the frames of the one before.
                    bool stale;
                    lock (_tapLookFrames[idx]) stale = _tapLookFrames[idx].Count > 0;
                    if (stale) RefreshTapLookSide(side, idx);
                    continue;
                }

                if (!TapLookRefreshAllowed(idx)) continue;

                // A request made while the side was blocked (a swipe, an open folder) runs now.
                long now = Environment.TickCount64;
                if ((now - Interlocked.Read(ref _tapLookDrawnTick[idx])) < (long)interval.Value.TotalMilliseconds &&
                    !Volatile.Read(ref _tapLookRerun[idx]))
                    continue;

                Interlocked.Exchange(ref _tapLookDrawnTick[idx], now);
                RefreshTapLookSide(side, idx);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Strip tap look poll failed: {ex.Message}");
        }
    }

    /// <summary>
    /// A plugin set the state of the touch keys bound to a command: a segment showing that command
    /// takes the same state and is redrawn when it looks different.
    /// </summary>
    private void OnTapLookStateRequested(string commandName, string stateNameOrId)
    {
        // A segment has no state ids of its own; only a state name means the same thing here.
        if (commandName == null || string.IsNullOrWhiteSpace(stateNameOrId) || Guid.TryParse(stateNameOrId, out _))
            return;

        // Kept even when no segment shows the command now, for one that shows it later.
        lock (_tapLookPushedStates)
            _tapLookPushedStates[commandName] = stateNameOrId;

        RefreshTapLooksForCommand(commandName, stateNameOrId);
    }

    /// <summary>
    /// A plugin asked the touch keys bound to a command to redraw (<c>RequestButtonRefresh</c>) or to
    /// ask for their state again (<c>RefreshButtonStates</c>): a segment showing that command does
    /// the same at once, rather than on its next poll.
    /// </summary>
    private void RefreshTapLooksForCommand(string commandName) => RefreshTapLooksForCommand(commandName, null);

    /// <summary>
    /// Redraws, off the caller's thread, the tap looks of each side whose segments show
    /// <paramref name="commandName"/>, applying <paramref name="pushedState"/> first when given.
    /// </summary>
    private void RefreshTapLooksForCommand(string commandName, string pushedState)
    {
        if (string.IsNullOrWhiteSpace(commandName) || _tapLookStopped) return;

        foreach (RotarySide side in new[] { RotarySide.Left, RotarySide.Right })
        {
            int idx = SideIndex(side);
            bool affected;
            lock (_tapLookFrames[idx])
            {
                affected = _tapLookFrames[idx].Values.Any(frame =>
                    string.Equals(frame.Command?.First?.Name, commandName, StringComparison.Ordinal));
            }

            if (!affected) continue;

            if (pushedState != null)
            {
                lock (_tapLookPendingStates[idx])
                    _tapLookPendingStates[idx][commandName] = pushedState;
            }

            _ = Task.Run(() => RefreshTapLookSide(side, idx));
        }
    }

    /// <summary>
    /// After a strip tap on a dial with a tap look, refreshes the segment a little later so it
    /// shows the state the command just changed, without waiting for the next poll.
    /// </summary>
    private void RefreshTapLookAfterTap(RotarySide side, RotaryButton dial)
    {
        if (TapLookCommand(dial) == null) return;

        int idx = SideIndex(side);
        _ = Task.Run(async () =>
        {
            foreach (int delay in new[] { 600, 1500 })
            {
                await Task.Delay(delay);
                RefreshTapLookSide(side, idx);
            }
        });
    }
}