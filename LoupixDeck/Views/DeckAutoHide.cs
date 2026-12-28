using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Views;

/// <summary>
/// Slides a docked desktop deck out of sight while the pointer is elsewhere, and back in when the pointer
/// rests at the edge of the screen, or close to it where another screen adjoins. The content slides inside of the window, so it never covers the taskbar
/// or another screen. UI thread.
/// </summary>
/// <param name="content">The content of the window.</param>
/// <param name="reservation">Tells where the pointer is.</param>
/// <param name="isBusy">Whether the deck is in use and has to stay, such as while a key is held.</param>
/// <param name="show">Shows the window.</param>
/// <param name="hide">Hides the window.</param>
public sealed class DeckAutoHide(Control content, ScreenEdgeReservation reservation, Func<bool> isBusy, Action show, Action hide)
{
    private static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(200);

    /// <summary>How long the pointer has to rest at the edge, so passing it does nothing.</summary>
    private static readonly TimeSpan EdgeDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>How long the deck stays after the pointer left. Also the time to get to it from the edge,
    /// when the taskbar lies in between.</summary>
    private static readonly TimeSpan LeaveDelay = TimeSpan.FromMilliseconds(600);

    /// <summary>How long the deck stays when the pointer is not on its screen, or did not call it.</summary>
    private static readonly TimeSpan CalledDelay = TimeSpan.FromSeconds(2);

    private DispatcherTimer _watch;
    private DispatcherTimer _slide;
    private DeckDock _edge;
    private PixelRect _bar;
    private PixelRect _screen;
    private IReadOnlyList<PixelRect> _screens = [];
    private double _scaling = 1;

    // Where the pointer calls the hidden deck, if it is not known everywhere.
    private PixelRect? _trap;
    private long _keepUntil;
    private long? _atEdgeSince;

    // The deck went although the pointer still rests at its edge on the other screen. It has to leave first.
    private bool _isDone;

    // How far the content is out: 0 is in place, 1 is out of sight.
    private double _offset;
    private bool _leaving;

    /// <summary>The deck is out of sight and its window hidden, but it comes back by itself.</summary>
    public bool IsHidden { get; private set; }

    /// <summary>Begins, or follows a new place of the bar.</summary>
    /// <param name="edge">The edge the bar is docked to.</param>
    /// <param name="bar">The bar.</param>
    /// <param name="screen">The bounds of the screen of the bar.</param>
    /// <param name="screens">The bounds of all screens.</param>
    /// <param name="scaling">The scaling of the screen of the bar.</param>
    public void Start(DeckDock edge, PixelRect bar, PixelRect screen, IReadOnlyList<PixelRect> screens, double scaling)
    {
        (_edge, _bar, _screen, _screens, _scaling) = (edge, bar, screen, screens, scaling);
        PixelRect? trap = reservation.NeedsTrap ? DeckDockLayout.Trap(edge, bar, screen, screens, scaling) : null;
        // It stays while the deck is shown, which covers it then. Some compositors tell a window that appears
        // under a resting pointer nothing until the pointer moves, so the deck would go at once.
        if (trap != _trap)
            reservation.SetTrap(trap);
        _trap = trap;
        if (_watch != null)
            return;

        Keep(CalledDelay);
        _watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        _watch.Tick += (_, _) => Watch();
        _watch.Start();
    }

    /// <summary>Ends it with the content in place. A hidden window stays hidden.</summary>
    public void Stop()
    {
        _watch?.Stop();
        _watch = null;
        _slide?.Stop();
        _slide = null;
        _leaving = false;
        _atEdgeSince = null;
        _isDone = false;
        IsHidden = false;
        _trap = null;
        reservation.SetTrap(null);
        MoveContent(0);
    }

    /// <summary>Brings the deck back for a while.</summary>
    public void Reveal()
    {
        Keep(CalledDelay);
        Slide(false);
    }

    private void Watch()
    {
        // Without a pointer to follow, the deck stays where it can be used.
        if (reservation.Pointer() is not { } pointer)
            return;

        bool atEdge = _trap?.ContainsExclusive(pointer.Position) ??
            (DeckDockLayout.IsAtEdge(_edge, _bar, _screen, pointer.Position) ||
            DeckDockLayout.IsAtSharedEdge(_edge, _bar, _screen, _screens, _scaling, pointer.Position));
        // Calls the deck from there, but does not keep it: something else may be in use on that screen.
        bool onOtherScreen = atEdge && !_screen.ContainsExclusive(pointer.Position);
        _isDone &= onOtherScreen;
        if (!IsHidden)
        {
            if ((atEdge && !onOtherScreen) || _bar.Contains(pointer.Position) || isBusy())
            {
                Keep(LeaveDelay);
                Slide(false);
            }
            else if (Stopwatch.GetTimestamp() >= _keepUntil)
            {
                _isDone |= onOtherScreen;
                Slide(true);
            }

            return;
        }

        // A held button drags something, and a full screen app may need the edge itself.
        if (!atEdge || _isDone || pointer.IsPressed || reservation.IsCovered)
        {
            _atEdgeSince = null;
            return;
        }

        _atEdgeSince ??= Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_atEdgeSince.Value) < EdgeDelay)
            return;

        // Also asked for here, because the system does not tell about every one, nor about other screens.
        if (reservation.IsFullscreenAt(OnScreen(pointer.Position)) || (onOtherScreen && reservation.IsFullscreenAt(pointer.Position)))
            return;

        Keep(onOtherScreen ? CalledDelay : LeaveDelay);
        Slide(false);
    }

    /// <summary>The closest point on the screen of the deck.</summary>
    private PixelPoint OnScreen(PixelPoint point) => new(
        Math.Clamp(point.X, _screen.X, _screen.Right - 1),
        Math.Clamp(point.Y, _screen.Y, _screen.Bottom - 1));

    /// <summary>Keeps the deck at least this long from now on.</summary>
    private void Keep(TimeSpan time) =>
        _keepUntil = Math.Max(_keepUntil, Stopwatch.GetTimestamp() + (long)(time.TotalSeconds * Stopwatch.Frequency));

    /// <summary>Slides from where the content is now, so a change of direction on the way does not jump.</summary>
    private void Slide(bool leaving)
    {
        if (_watch == null || leaving == _leaving)
            return;

        _leaving = leaving;
        _atEdgeSince = null;
        if (IsHidden)
        {
            IsHidden = false;
            show();
        }

        _slide?.Stop();
        double from = _offset;
        double to = leaving ? 1 : 0;
        long started = Stopwatch.GetTimestamp();
        _slide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        _slide.Tick += (_, _) =>
        {
            if (_offset == to)
            {
                // One tick after the last step, so that an empty window was drawn: it is what shows up
                // first the next time.
                _slide.Stop();
                _slide = null;
                if (leaving)
                {
                    IsHidden = true;
                    hide();
                }

                return;
            }

            double t = Math.Min(Stopwatch.GetElapsedTime(started) / SlideDuration, 1);
            MoveContent(t >= 1 ? to : from + ((to - from) * (1 - Math.Pow(1 - t, 3))));
        };
        _slide.Start();
    }

    private void MoveContent(double offset)
    {
        _offset = offset;
        content.RenderTransform = offset == 0 ? null : _edge switch
        {
            DeckDock.Top => new TranslateTransform(0, -offset * content.Bounds.Height),
            DeckDock.Bottom => new TranslateTransform(0, offset * content.Bounds.Height),
            DeckDock.Left => new TranslateTransform(-offset * content.Bounds.Width, 0),
            _ => new TranslateTransform(offset * content.Bounds.Width, 0)
        };
    }
}
