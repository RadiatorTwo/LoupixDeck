using LoupixDeck.PluginSdk;

namespace LoupixDeck.Controllers;

/// <summary>
/// Follows the touches a plugin may track along a side strip (issue #844) and hands their frames to
/// whoever owns that strip: the exclusive provider or the strip session. It only decides who gets a
/// frame and whether the host still runs its own gesture for it; what owns a strip is the caller's
/// business (<paramref name="receiverFor"/>).
/// </summary>
/// <remarks>
/// <para>A touch is followed from its first frame on a strip until its end, one per strip. The receiver
/// claims it by returning <c>true</c> for a start or move frame; from then on every frame of that finger
/// is consumed here, also when it has left the strip. A touch that is taken away from a receiver that
/// claimed it stays swallowed until the finger lifts, so the rest of the drag cannot tap whatever took
/// the strip over.</para>
/// <para>Frames come from the device input thread, cancellations from any thread. The receiver is
/// never called under the lock; a frame may therefore overlap a cancellation by a moment, but none is
/// started once the cancellation has run.</para>
/// </remarks>
/// <param name="receiverFor">The object that takes strip touches on a side right now, or null: an
/// <see cref="IExclusiveModeProvider"/> or an <see cref="ISideStripTouchHandler"/>.</param>
/// <param name="canNotify">Whether a receiver that lost a touch may still be told so. False for one
/// that is already gone (a released provider, a disposed session).</param>
/// <param name="localize">Maps a panel position to the strip space of a side, clamped to the strip.</param>
/// <param name="clock">Milliseconds, monotonic. Defaults to <see cref="Environment.TickCount64"/>.</param>
public sealed class StripTouchRouter(
    Func<StripSide, object> receiverFor,
    Func<object, bool> canNotify,
    Func<StripSide, int, int, (int X, int Y)> localize,
    Func<long> clock = null)
{
    // A swallowed touch whose end frame was lost would swallow the next finger that gets its id.
    // Its frames stop with the finger, so an entry this stale belongs to a finger that is gone.
    private const long SwallowedTouchMaxGapMs = 1000;

    private sealed class Track
    {
        public byte Id;
        public StripSide Side;
        public object Receiver;
        public bool Claimed;
        public bool Swallowed; // taken away after a claim: frames are dropped until the finger lifts
        public bool Closed;    // the receiver got its last frame, or must not get another
        public int X;
        public int Y;
        public long LastFrameMs;
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<byte, Track> _tracks = new();
    private readonly Func<long> _clock = clock ?? (static () => Environment.TickCount64);

    /// <summary>
    /// Offers a start or move frame. <paramref name="began"/> marks the first frame of a contact,
    /// <paramref name="stripSide"/> the strip under the finger (null anywhere else). Returns true when
    /// the frame belongs to a claimed touch, so the host must not act on it.
    /// </summary>
    public bool OnFrame(byte id, bool began, StripSide? stripSide, int panelX, int panelY)
    {
        return began
            ? Begin(id, stripSide, panelX, panelY)
            : Continue(id, panelX, panelY);
    }

    /// <summary>
    /// Ends the touch of a lifted finger. Returns true when it was claimed, so the host must not run
    /// a tap or a swipe for it.
    /// </summary>
    public bool OnEnd(byte id, int panelX, int panelY)
    {
        Track track;
        lock (_gate)
        {
            if (!_tracks.Remove(id, out track)) return false;
            if (track.Swallowed) return true;
            if (track.Closed) return track.Claimed;
            track.Closed = true;
        }

        // The strip changed hands without anyone saying so (a scope read fresh on every input):
        // that is a touch taken away, not a finger lifted.
        if (!ReferenceEquals(receiverFor(track.Side), track.Receiver))
        {
            if (canNotify(track.Receiver))
                Deliver(track, StripTouchPhase.Cancel);
            return track.Claimed;
        }

        (track.X, track.Y) = localize(track.Side, panelX, panelY);
        Deliver(track, StripTouchPhase.End);
        return track.Claimed;
    }

    /// <summary>True while a touch that was claimed is down on <paramref name="side"/>, also after it
    /// was taken away: the host runs no swipe for that finger either way.</summary>
    public bool IsClaimed(StripSide side)
    {
        lock (_gate)
        {
            long now = _clock();
            foreach (Track track in _tracks.Values)
            {
                if (track.Side != side || !track.Claimed) continue;
                if (track.Swallowed && now - track.LastFrameMs > SwallowedTouchMaxGapMs) continue;
                return true;
            }
        }

        return false;
    }

    /// <summary>Takes every touch away from <paramref name="receiver"/> and tells it so. Call it
    /// before the receiver is disposed.</summary>
    public void CancelFor(object receiver)
    {
        if (receiver == null) return;

        foreach (Track track in OpenTracks())
        {
            if (ReferenceEquals(track.Receiver, receiver))
                Cancel(track, notify: true);
        }
    }

    /// <summary>Takes every touch away whose receiver no longer owns its strip. Call it when the
    /// owner of the strips may have changed.</summary>
    public void Revalidate()
    {
        foreach (Track track in OpenTracks())
        {
            if (!ReferenceEquals(receiverFor(track.Side), track.Receiver))
                Cancel(track, notify: canNotify(track.Receiver));
        }
    }

    private bool Begin(byte id, StripSide? stripSide, int panelX, int panelY)
    {
        object receiver = stripSide is { } side ? receiverFor(side) : null;

        // Whatever is still tracked under this id belongs to a finger whose end frame was lost, and
        // a strip follows one finger: both make room for the new touch.
        List<Track> replaced = null;
        Track track = null;
        lock (_gate)
        {
            foreach (Track other in _tracks.Values)
            {
                if (other.Closed) continue;
                if (other.Id == id || (receiver != null && other.Side == stripSide))
                    (replaced ??= []).Add(other);
            }
        }

        if (replaced != null)
        {
            foreach (Track other in replaced)
                Cancel(other, notify: canNotify(other.Receiver));
        }

        lock (_gate)
        {
            // A swallowed entry under this id is the lost finger too.
            _tracks.Remove(id);
            if (receiver == null) return false;

            (int x, int y) = localize(stripSide.Value, panelX, panelY);
            track = new Track
            {
                Id = id,
                Side = stripSide.Value,
                Receiver = receiver,
                X = x,
                Y = y,
                LastFrameMs = _clock()
            };
            _tracks[id] = track;
        }

        return Offer(track, StripTouchPhase.Start);
    }

    private bool Continue(byte id, int panelX, int panelY)
    {
        Track track;
        lock (_gate)
        {
            if (!_tracks.TryGetValue(id, out track)) return false;

            long now = _clock();
            if (track.Swallowed)
            {
                if (now - track.LastFrameMs > SwallowedTouchMaxGapMs)
                {
                    _tracks.Remove(id);
                    return false;
                }

                track.LastFrameMs = now;
                return true;
            }

            if (track.Closed) return false;
            track.LastFrameMs = now;
        }

        if (!ReferenceEquals(receiverFor(track.Side), track.Receiver))
        {
            Cancel(track, notify: canNotify(track.Receiver));
            return track.Claimed;
        }

        (track.X, track.Y) = localize(track.Side, panelX, panelY);
        return Offer(track, StripTouchPhase.Move);
    }

    /// <summary>Hands a start or move frame to the receiver and records a claim. Returns whether the
    /// touch is claimed afterwards.</summary>
    private bool Offer(Track track, StripTouchPhase phase)
    {
        bool claims = Deliver(track, phase);

        lock (_gate)
        {
            if (!claims || track.Claimed) return track.Claimed;
            track.Claimed = true;

            // The receiver lost the touch while it was answering (it left exclusive mode from the
            // callback, say). Its claim still stands for the rest of the finger's way.
            if (track.Closed && !_tracks.ContainsKey(track.Id))
            {
                track.Swallowed = true;
                track.LastFrameMs = _clock();
                _tracks[track.Id] = track;
            }

            return true;
        }
    }

    private void Cancel(Track track, bool notify)
    {
        lock (_gate)
        {
            if (track.Closed) return;
            track.Closed = true;

            if (track.Claimed)
            {
                track.Swallowed = true;
                track.LastFrameMs = _clock();
            }
            else if (_tracks.TryGetValue(track.Id, out Track current) && ReferenceEquals(current, track))
            {
                _tracks.Remove(track.Id);
            }
        }

        if (notify)
            Deliver(track, StripTouchPhase.Cancel);
    }

    private IReadOnlyList<Track> OpenTracks()
    {
        lock (_gate)
        {
            List<Track> open = null;
            foreach (Track track in _tracks.Values)
            {
                if (!track.Closed)
                    (open ??= []).Add(track);
            }

            // Mostly nothing is down, and this runs on every exclusive state change.
            return open ?? (IReadOnlyList<Track>)Array.Empty<Track>();
        }
    }

    private static bool Deliver(Track track, StripTouchPhase phase)
    {
        StripTouch touch = new(phase, track.Side, track.X, track.Y, track.Id);
        try
        {
            return track.Receiver switch
            {
                ISideStripTouchHandler handler => handler.OnStripTouch(touch),
                IExclusiveModeProvider provider => provider.OnStripTouch(touch),
                _ => false
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Side-strip touch ({phase}): {ex.Message}");
            return false;
        }
    }
}