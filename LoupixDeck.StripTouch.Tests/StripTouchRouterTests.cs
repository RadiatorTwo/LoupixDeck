using LoupixDeck.Controllers;
using LoupixDeck.PluginSdk;

namespace LoupixDeck.StripTouchTests;

public class StripTouchRouterTests
{
    private const int StripWidth = 60;
    private const int StripHeight = 270;
    private const int RightStripX = 420;

    private readonly Dictionary<StripSide, object> _owners = new();
    private readonly HashSet<object> _gone = [];
    private long _now;

    private StripTouchRouter Router() => new(
        side => _owners.GetValueOrDefault(side),
        receiver => !_gone.Contains(receiver),
        (side, x, y) => (
            Math.Clamp(side == StripSide.Right ? x - RightStripX : x, 0, StripWidth - 1),
            Math.Clamp(y, 0, StripHeight - 1)),
        () => _now);

    private sealed class Session(Func<StripTouch, bool> claim = null) : ISideStripTouchHandler
    {
        public List<StripTouch> Frames { get; } = [];

        public bool OnStripTouch(StripTouch touch)
        {
            Frames.Add(touch);
            return claim?.Invoke(touch) ?? false;
        }

        public StripTouchPhase[] Phases => Frames.Select(f => f.Phase).ToArray();
    }

    private sealed class Provider(bool claim) : IExclusiveModeProvider
    {
        public List<StripTouch> Frames { get; } = [];
        public string Title => "test";
        public void OnEnter() { }
        public void OnExit() { }
        public IReadOnlyList<FolderEntry> BuildTouchEntries() => [];
        public void OnSimpleButtonPressed(int index) { }
        public void OnTouchPressed(int slotIndex) { }
        public void OnRotaryPressed(int index) { }
        public void OnRotated(int index, int delta) { }
#pragma warning disable CS0067
        public event EventHandler EntriesChanged;
#pragma warning restore CS0067

        public bool OnStripTouch(StripTouch touch)
        {
            Frames.Add(touch);
            return claim;
        }
    }

    private sealed class LegacyProvider : IExclusiveModeProvider
    {
        public string Title => "legacy";
        public void OnEnter() { }
        public void OnExit() { }
        public IReadOnlyList<FolderEntry> BuildTouchEntries() => [];
        public void OnSimpleButtonPressed(int index) { }
        public void OnTouchPressed(int slotIndex) { }
        public void OnRotaryPressed(int index) { }
        public void OnRotated(int index, int delta) { }
#pragma warning disable CS0067
        public event EventHandler EntriesChanged;
#pragma warning restore CS0067
    }

    [Fact]
    public void A_strip_nobody_follows_keeps_its_touch()
    {
        StripTouchRouter router = Router();

        Assert.False(router.OnFrame(1, began: true, StripSide.Left, 10, 100));
        Assert.False(router.OnFrame(1, began: false, StripSide.Left, 10, 120));
        Assert.False(router.OnEnd(1, 10, 120));
        Assert.False(router.IsClaimed(StripSide.Left));
    }

    [Fact]
    public void An_unclaimed_touch_is_offered_whole_and_left_to_the_host()
    {
        Session session = new();
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        Assert.False(router.OnFrame(1, began: true, StripSide.Left, 10, 100));
        Assert.False(router.OnFrame(1, began: false, StripSide.Left, 12, 140));
        Assert.False(router.OnEnd(1, 12, 150));

        Assert.Equal([StripTouchPhase.Start, StripTouchPhase.Move, StripTouchPhase.End], session.Phases);
        Assert.Equal(new StripTouch(StripTouchPhase.End, StripSide.Left, 12, 150, 1), session.Frames[2]);
    }

    [Fact]
    public void A_touch_claimed_at_the_start_is_consumed_to_its_end()
    {
        Session session = new(_ => true);
        _owners[StripSide.Right] = session;
        StripTouchRouter router = Router();

        Assert.True(router.OnFrame(3, began: true, StripSide.Right, RightStripX + 20, 200));
        Assert.True(router.IsClaimed(StripSide.Right));
        Assert.False(router.IsClaimed(StripSide.Left));
        Assert.True(router.OnFrame(3, began: false, StripSide.Right, RightStripX + 25, 90));
        Assert.True(router.OnEnd(3, RightStripX + 25, 80));

        Assert.False(router.IsClaimed(StripSide.Right));
        Assert.Equal(new StripTouch(StripTouchPhase.Start, StripSide.Right, 20, 200, 3), session.Frames[0]);
        Assert.Equal(new StripTouch(StripTouchPhase.Move, StripSide.Right, 25, 90, 3), session.Frames[1]);
        Assert.Equal(new StripTouch(StripTouchPhase.End, StripSide.Right, 25, 80, 3), session.Frames[2]);
    }

    [Fact]
    public void A_touch_can_be_claimed_once_it_has_moved()
    {
        Session session = new(touch => touch.Phase == StripTouchPhase.Move && touch.Y < 100);
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        Assert.False(router.OnFrame(1, began: true, StripSide.Left, 10, 150));
        Assert.False(router.OnFrame(1, began: false, StripSide.Left, 10, 120));
        Assert.True(router.OnFrame(1, began: false, StripSide.Left, 10, 90));
        // Claimed stays claimed, whatever the later frames answer.
        Assert.True(router.OnFrame(1, began: false, StripSide.Left, 10, 130));
        Assert.True(router.OnEnd(1, 10, 130));
    }

    [Fact]
    public void A_claimed_finger_that_leaves_the_strip_keeps_reporting_from_the_edge()
    {
        Session session = new(_ => true);
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 30, 100);
        Assert.True(router.OnFrame(1, began: false, stripSide: null, 200, 400));
        Assert.True(router.OnEnd(1, 200, -5));

        Assert.Equal(new StripTouch(StripTouchPhase.Move, StripSide.Left, StripWidth - 1, StripHeight - 1, 1),
            session.Frames[1]);
        Assert.Equal(new StripTouch(StripTouchPhase.End, StripSide.Left, StripWidth - 1, 0, 1), session.Frames[2]);
    }

    [Fact]
    public void A_finger_that_slides_onto_a_strip_is_not_a_strip_touch()
    {
        Session session = new(_ => true);
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        Assert.False(router.OnFrame(1, began: true, stripSide: null, 200, 100));
        Assert.False(router.OnFrame(1, began: false, StripSide.Left, 30, 100));
        Assert.False(router.OnEnd(1, 30, 100));

        Assert.Empty(session.Frames);
    }

    [Fact]
    public void Cancelling_a_claimed_touch_tells_the_receiver_and_swallows_the_rest()
    {
        Session session = new(_ => true);
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        router.OnFrame(1, began: false, StripSide.Left, 10, 140);
        router.CancelFor(session);
        _owners.Remove(StripSide.Left);

        Assert.Equal([StripTouchPhase.Start, StripTouchPhase.Move, StripTouchPhase.Cancel], session.Phases);
        Assert.Equal(new StripTouch(StripTouchPhase.Cancel, StripSide.Left, 10, 140, 1), session.Frames[2]);

        // The finger is still down: it must neither tap nor swipe what took the strip over.
        Assert.True(router.OnFrame(1, began: false, StripSide.Left, 10, 160));
        Assert.True(router.IsClaimed(StripSide.Left));
        Assert.True(router.OnEnd(1, 10, 160));
        Assert.False(router.IsClaimed(StripSide.Left));
        Assert.Equal(3, session.Frames.Count);
    }

    [Fact]
    public void Cancelling_an_unclaimed_touch_hands_the_rest_back_to_the_host()
    {
        Session session = new();
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        router.CancelFor(session);

        Assert.Equal([StripTouchPhase.Start, StripTouchPhase.Cancel], session.Phases);
        Assert.False(router.OnFrame(1, began: false, StripSide.Left, 10, 105));
        Assert.False(router.OnEnd(1, 10, 105));
        Assert.Equal(2, session.Frames.Count);
    }

    [Fact]
    public void A_cancelled_touch_is_cancelled_once()
    {
        Session session = new(_ => true);
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        router.CancelFor(session);
        router.CancelFor(session);
        router.Revalidate();

        Assert.Equal([StripTouchPhase.Start, StripTouchPhase.Cancel], session.Phases);
    }

    [Fact]
    public void Revalidating_cancels_a_touch_whose_strip_changed_hands()
    {
        Provider provider = new(claim: true);
        _owners[StripSide.Left] = provider;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        router.Revalidate();
        Assert.Single(provider.Frames);

        // The provider dropped the strips from its scope, but is still active.
        _owners.Remove(StripSide.Left);
        router.Revalidate();

        Assert.Equal(StripTouchPhase.Cancel, provider.Frames[^1].Phase);
        Assert.True(router.OnFrame(1, began: false, StripSide.Left, 10, 120));
        Assert.Equal(2, provider.Frames.Count);
    }

    [Fact]
    public void A_receiver_that_is_gone_is_not_told()
    {
        Provider provider = new(claim: true);
        _owners[StripSide.Left] = provider;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        _owners.Remove(StripSide.Left);
        _gone.Add(provider);
        router.Revalidate();

        Assert.Single(provider.Frames);
        Assert.True(router.OnFrame(1, began: false, StripSide.Left, 10, 120));
        Assert.True(router.OnEnd(1, 10, 120));
        Assert.Single(provider.Frames);
    }

    [Fact]
    public void A_frame_finds_out_by_itself_that_the_strip_changed_hands()
    {
        Session first = new(_ => true);
        Session second = new(_ => true);
        _owners[StripSide.Left] = first;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        _owners[StripSide.Left] = second;

        Assert.True(router.OnFrame(1, began: false, StripSide.Left, 10, 120));
        Assert.Equal([StripTouchPhase.Start, StripTouchPhase.Cancel], first.Phases);
        // The new owner never saw this finger go down, so it gets nothing of it.
        Assert.Empty(second.Frames);
    }

    [Fact]
    public void A_lift_after_the_strip_changed_hands_is_a_cancel()
    {
        Session session = new();
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        _owners.Remove(StripSide.Left);

        Assert.False(router.OnEnd(1, 10, 100));
        Assert.Equal([StripTouchPhase.Start, StripTouchPhase.Cancel], session.Phases);
    }

    [Fact]
    public void A_second_finger_on_the_strip_replaces_the_first()
    {
        Session session = new(_ => true);
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        Assert.True(router.OnFrame(2, began: true, StripSide.Left, 20, 200));

        Assert.Equal([StripTouchPhase.Start, StripTouchPhase.Cancel, StripTouchPhase.Start], session.Phases);
        Assert.Equal(1, session.Frames[1].Id);
        Assert.Equal(2, session.Frames[2].Id);

        // The first finger is still down, but no longer anyone's touch.
        Assert.True(router.OnFrame(1, began: false, StripSide.Left, 10, 110));
        Assert.True(router.OnFrame(2, began: false, StripSide.Left, 20, 210));
        Assert.True(router.OnEnd(1, 10, 110));
        Assert.True(router.OnEnd(2, 20, 210));

        Assert.Equal(
            [StripTouchPhase.Start, StripTouchPhase.Cancel, StripTouchPhase.Start, StripTouchPhase.Move, StripTouchPhase.End],
            session.Phases);
    }

    [Fact]
    public void Each_strip_follows_its_own_finger()
    {
        Session left = new(_ => true);
        Session right = new(_ => true);
        _owners[StripSide.Left] = left;
        _owners[StripSide.Right] = right;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        router.OnFrame(2, began: true, StripSide.Right, RightStripX + 10, 100);
        router.OnFrame(1, began: false, StripSide.Left, 10, 50);
        router.OnFrame(2, began: false, StripSide.Right, RightStripX + 10, 150);
        router.OnEnd(2, RightStripX + 10, 150);
        router.OnEnd(1, 10, 50);

        Assert.Equal([StripTouchPhase.Start, StripTouchPhase.Move, StripTouchPhase.End], left.Phases);
        Assert.Equal([StripTouchPhase.Start, StripTouchPhase.Move, StripTouchPhase.End], right.Phases);
        Assert.All(left.Frames, f => Assert.Equal(StripSide.Left, f.Side));
        Assert.All(right.Frames, f => Assert.Equal(StripSide.Right, f.Side));
    }

    [Fact]
    public void A_new_contact_under_a_known_id_ends_the_lost_one()
    {
        Session session = new(_ => true);
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        // The end frame of the first touch never arrived.
        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        Assert.True(router.OnFrame(1, began: true, StripSide.Left, 30, 200));
        Assert.True(router.OnEnd(1, 30, 200));

        Assert.Equal(
            [StripTouchPhase.Start, StripTouchPhase.Cancel, StripTouchPhase.Start, StripTouchPhase.End],
            session.Phases);

        // The same id on a key: the lost strip touch must not swallow it.
        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        Assert.False(router.OnFrame(1, began: true, stripSide: null, 200, 100));
        Assert.False(router.OnFrame(1, began: false, stripSide: null, 200, 100));
        Assert.False(router.OnEnd(1, 200, 100));
    }

    [Fact]
    public void A_swallowed_touch_that_went_silent_does_not_swallow_the_next_finger()
    {
        Session session = new(_ => true);
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        router.OnFrame(1, began: true, StripSide.Left, 10, 100);
        router.CancelFor(session);
        _owners.Remove(StripSide.Left);

        _now = 500;
        Assert.True(router.OnFrame(1, began: false, StripSide.Left, 10, 110));
        _now = 1400;
        Assert.True(router.OnFrame(1, began: false, StripSide.Left, 10, 120));

        // Its end frame was lost, and the id comes back much later without a fresh start.
        _now = 5000;
        Assert.False(router.IsClaimed(StripSide.Left));
        Assert.False(router.OnFrame(1, began: false, stripSide: null, 200, 100));
        Assert.False(router.OnEnd(1, 200, 100));
    }

    [Fact]
    public void A_receiver_that_throws_does_not_claim()
    {
        Session session = new(_ => throw new InvalidOperationException("boom"));
        _owners[StripSide.Left] = session;
        StripTouchRouter router = Router();

        Assert.False(router.OnFrame(1, began: true, StripSide.Left, 10, 100));
        Assert.False(router.OnEnd(1, 10, 100));
    }

    [Fact]
    public void A_claim_given_while_the_touch_is_taken_away_still_swallows_the_finger()
    {
        StripTouchRouter router = null;
        Session session = null;
        session = new Session(touch =>
        {
            // The receiver gives the strip up from inside its own callback.
            if (touch.Phase == StripTouchPhase.Start)
            {
                _owners.Remove(StripSide.Left);
                router.Revalidate();
            }

            return true;
        });
        _owners[StripSide.Left] = session;
        router = Router();

        Assert.True(router.OnFrame(1, began: true, StripSide.Left, 10, 100));
        Assert.Equal([StripTouchPhase.Start, StripTouchPhase.Cancel], session.Phases);
        Assert.True(router.OnFrame(1, began: false, StripSide.Left, 10, 120));
        Assert.True(router.OnEnd(1, 10, 120));
        Assert.Equal(2, session.Frames.Count);
    }

    [Fact]
    public void An_exclusive_provider_gets_the_frames_of_its_strips()
    {
        Provider provider = new(claim: true);
        _owners[StripSide.Left] = provider;
        _owners[StripSide.Right] = provider;
        StripTouchRouter router = Router();

        Assert.True(router.OnFrame(1, began: true, StripSide.Right, RightStripX + 5, 10));
        Assert.True(router.OnEnd(1, RightStripX + 5, 10));

        Assert.Equal(new StripTouch(StripTouchPhase.Start, StripSide.Right, 5, 10, 1), provider.Frames[0]);
        Assert.Equal(StripTouchPhase.End, provider.Frames[1].Phase);
    }

    [Fact]
    public void A_provider_from_before_the_callback_existed_claims_nothing()
    {
        _owners[StripSide.Left] = new LegacyProvider();
        StripTouchRouter router = Router();

        Assert.False(router.OnFrame(1, began: true, StripSide.Left, 10, 100));
        Assert.False(router.OnFrame(1, began: false, StripSide.Left, 10, 150));
        Assert.False(router.OnEnd(1, 10, 150));
    }
}