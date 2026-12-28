using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using LoupixDeck.Services.Diagnostics.Linux;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.WaylandFocus;
using LoupixDeck.WaylandFocus.Sources;

namespace LoupixDeck.Views;

/// <summary>
/// Docks a window in a Wayland session. The window is one of X11, shown through XWayland, so it still
/// chooses its place. Two things differ from an X11 session: the pointer is only known while it is over
/// an X11 window, and what the window manager does for a dock depends on the compositor.
/// </summary>
public sealed class WaylandEdgeReservation(Window window) : X11EdgeReservation(window)
{
    /// <summary>How long a pointer that may be gone unnoticed has to rest until it counts as gone.</summary>
    private static readonly TimeSpan RestTime = TimeSpan.FromSeconds(3);

    /// <summary>Far from any screen: over a window of a Wayland app, wherever that is.</summary>
    private static readonly PixelPoint Elsewhere = new(-1_000_000, -1_000_000);

    private static readonly string Desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty;
    private static readonly string Compositor = CompositorDetector.TryDetect(out string name) ? name : null;

    private static bool IsKde => Compositor == "kde";

    /// <summary>GNOME makes room for docks of X11 as in a session of X11. KWin ignores what they ask for.</summary>
    public static bool HonorsStruts { get; } = Compositor == null && Desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase);

    /// <summary>Not without XWayland. Niri has it in a program of its own, which puts all windows into its
    /// columns.</summary>
    public static bool IsAvailable { get; } = !string.IsNullOrWhiteSpace(LinuxSystemFacts.Display()) && Compositor != "niri";

    // What the panels of KWin leave free, for all decks. The first deck that is docked begins to follow it.
    private static readonly Lock AreaGate = new();
    private static IReadOnlyList<(PixelRect Screen, PixelRect Free)> _areas = [];
    private static bool _followsAreas;
    private static event Action AreasChanged;

    private readonly Window _window = window;

    // Put out on the UI thread and taken away on any thread.
    private readonly Lock _trapGate = new();
    private X11TrapWindow _trap;

    private bool _listens;
    private PixelPoint _position;
    private long _restsSince;
    private bool? _mayHaveLeft;

    // KWin and GNOME place a dock where it asks to be, and below full screen windows. Others centre it
    // or put it into their tiles.
    protected override bool IsUnmanaged => !IsKde && !HonorsStruts;

    public override bool NeedsTrap => true;

    public override PixelRect Reserve(DeckDock edge, Screen screen, int thickness, bool overlay)
    {
        if (!_listens)
        {
            _listens = true;
            AreasChanged += RaiseInvalidated;
            FollowAreas();
        }

        return base.Reserve(edge, screen, thickness, overlay || !HonorsStruts);
    }

    public override void Release()
    {
        base.Release();
        AreasChanged -= RaiseInvalidated;
        _listens = false;
        SetTrap(null);
    }

    public override void SetTrap(PixelRect? place)
    {
        lock (_trapGate)
        {
            _trap?.Dispose();
            _trap = place is { } rect ? X11TrapWindow.Show(rect, !IsUnmanaged) : null;
        }
    }

    public override (PixelPoint Position, bool IsPressed)? Pointer()
    {
        if (QueryPointer() is not { } pointer)
            return null;

        if (!pointer.IsOverWindow || MayHaveLeft(pointer.Position, pointer.IsPressed))
            return (Elsewhere, false);

        return (pointer.Position, pointer.IsPressed);
    }

    // A window that KWin or GNOME puts above the docks also covers the trap.
    public override bool IsFullscreenAt(PixelPoint point) => IsUnmanaged && base.IsFullscreenAt(point);

    protected override PixelRect WorkingAreaOf(Screen screen) =>
        DeckDockLayout.FreePart(screen.Bounds, [.. _window.Screens.All.Select(static s => s.Bounds)], _areas) ?? screen.WorkingArea;

    /// <summary>
    /// Whether the pointer may have gone unnoticed. Where XWayland cannot tell, a pointer that rests is taken
    /// for gone: a deck that hides too early is back at the edge, one that never hides is of no use.
    /// </summary>
    private bool MayHaveLeft(PixelPoint position, bool isPressed)
    {
        if (position != _position || isPressed)
        {
            _position = position;
            _restsSince = Stopwatch.GetTimestamp();
            _mayHaveLeft = null;
            return false;
        }

        // Asked for once per rest.
        if (_mayHaveLeft == null && Stopwatch.GetElapsedTime(_restsSince) >= RestTime)
            _mayHaveLeft = XWaylandPointer.MayBeElsewhere();
        return _mayHaveLeft == true;
    }

    private static void FollowAreas()
    {
        lock (AreaGate)
        {
            if (_followsAreas || !IsKde)
                return;
            _followsAreas = true;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                KwinWorkAreas areas = await KwinWorkAreas.StartAsync(static found =>
                {
                    _areas =
                    [
                        .. found.Select(static a => (new PixelRect(a.X, a.Y, a.Width, a.Height),
                            new PixelRect(a.AreaX, a.AreaY, a.AreaWidth, a.AreaHeight)))
                    ];
                    AreasChanged?.Invoke();
                });
                AppDomain.CurrentDomain.ProcessExit += (_, _) => areas.Dispose();
            }
            catch (Exception ex)
            {
                // The deck then lies at the edge of the screen, over or below a panel there.
                Console.WriteLine($"[DesktopDeck] KWin does not tell where its panels are: {ex.Message}");
            }
        });
    }
}
