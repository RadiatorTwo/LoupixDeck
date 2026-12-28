using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.ViewModels.RemoteDeck;

namespace LoupixDeck.Views;

/// <summary>
/// The window of a desktop deck. Code-behind only translates pointer input into presses and turns on the
/// view model, and keeps the place of the window.
/// </summary>
public partial class DesktopDeckWindow : Window
{
    /// <summary>The size of a key on the screen when the window gets its first size.</summary>
    private const double DefaultKeySize = 120;

    private static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(250);

    /// <summary>One page change per this time, however fast the wheel turns.</summary>
    private static readonly TimeSpan PageTurnPause = TimeSpan.FromMilliseconds(250);

    // One window per deck; opening it again brings the existing one forward.
    private static readonly Dictionary<string, DesktopDeckWindow> OpenWindows = [];

    /// <summary>A deck was shown or hidden. UI thread.</summary>
    public static event Action ShownChanged;

    private readonly IRemoteDeckService _service;

    // Read by handlers that run on any thread, which must not touch the DataContext.
    private readonly string _id;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    // What each pointer holds down, so its release reaches it even when the pointer has left it by then.
    private readonly Dictionary<int, Border> _pressed = [];

    // Unspent scroll per dial: a trackpad reports fractions of a notch, which add up to detents.
    private readonly Dictionary<int, double> _scrollRemainders = [];

    // The size is told once the user stops resizing, because every new size makes a new wallpaper.
    private readonly DispatcherTimer _screenTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    // The pointers that touch the cover: it wakes the deck once until all of them are up.
    private readonly HashSet<int> _coverPointers = [];

    // The cursor of the edge the pointer is at, if any.
    private StandardCursorType? _edgeCursor;

    private double _pageScroll;
    private long _pageTurnedAt;

    // The page change that slides now, if any.
    private DispatcherTimer _slideTimer;
    private RenderTargetBitmap _slidePicture;

    private bool _removed;
    private bool _closingForShutdown;
    private bool _reopening;

    // Null where windows cannot be docked.
    private readonly ScreenEdgeReservation _reservation;
    private readonly DeckAutoHide _autoHide;

    // The edge the window is docked to now, where it lies there, and the pointer that drags its inner edge.
    private DeckDock _dock;
    private PixelRect _dockBar;
    private IPointer _dockPointer;

    // The last place in screen pixels, and whether it still has to be stored. Kept apart from the window
    // so that the end of the process, which runs on another thread, can store it.
    private readonly Lock _placeGate = new();
    private (double X, double Y, double Width, double Height)? _place;
    private bool _placeUnsaved;
    private readonly DesktopDeckViewModel _viewModel;

    // For the XAML previewer and loader only.
    public DesktopDeckWindow() => InitializeComponent();

    private DesktopDeckWindow(IRemoteDeckService service, DesktopDeckViewModel viewModel) : this()
    {
        _service = service;
        _id = viewModel.Id;
        _viewModel = viewModel;
        DataContext = viewModel;
        // Before the window is shown, so a window manager never gives a frameless deck a title bar.
        WindowDecorations = viewModel.Decorations;
        _dock = viewModel.Dock;
        _reservation = ScreenEdgeReservation.For(this);
        if (_reservation != null)
        {
            _autoHide = new DeckAutoHide(Root, _reservation, IsInUse, () => Reappear(false), HideForNow);
            _reservation.Invalidated += PostUpdateDock;
            Screens.Changed += OnScreensChanged;
        }

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.CloseRequested += Close;
        viewModel.SlideStarting += OnSlideStarting;
        _service.Desktop.ClientReplaced += OnClientReplaced;
        _service.Desktop.Removed += OnRemoved;

        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Bubble);
        AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, OnPointerCaptureLost, RoutingStrategies.Bubble);
        AddHandler(PointerWheelChangedEvent, OnPointerWheel, RoutingStrategies.Bubble);

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SavePlace();
        };
        _screenTimer.Tick += (_, _) =>
        {
            _screenTimer.Stop();
            ReportScreen();
        };
        PositionChanged += (_, _) => RememberPlace();
        Resized += (_, _) =>
        {
            RememberPlace();
            _screenTimer.Stop();
            _screenTimer.Start();
        };
        // Moved to a screen with another scaling: the same size has other pixels there.
        ScalingChanged += (_, _) => ReportScreen();
        Closed += OnClosed;
        // Quitting ends the process without closing the windows.
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    private DesktopDeckViewModel ViewModel => DataContext as DesktopDeckViewModel;

    /// <summary>Whether the window has the frame and is docked as chosen.</summary>
    private bool IsUpToDate => _viewModel.Decorations == WindowDecorations && _viewModel.Dock == _dock;

    /// <summary>Opens the window of a desktop deck, or brings it forward. Does nothing for a device that is
    /// no desktop deck or was removed. UI thread.</summary>
    /// <param name="activate">Whether the window takes the focus.</param>
    public static void ShowFor(IRemoteDeckService service, string id, bool activate = true)
    {
        // On Linux a hidden window cannot change its frame, so it is replaced (see OnViewModelPropertyChanged).
        if (OpenWindows.TryGetValue(id, out DesktopDeckWindow hidden) && !hidden.IsVisible && OperatingSystem.IsLinux() &&
            !hidden.IsUpToDate)
        {
            hidden._reopening = true;
            hidden.Close();
        }

        if (OpenWindows.TryGetValue(id, out DesktopDeckWindow existing))
        {
            if (existing.IsAutoHidden)
                existing._autoHide.Reveal();
            else if (!existing.IsVisible)
                existing.Reappear(activate);
            // Without a taskbar button, a minimized deck is only reachable from here.
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            if (activate)
                existing.Activate();
            else
                existing.Raise();
            return;
        }

        if (service.Desktop.Open(id) is not { } client)
            return;

        DesktopDeckViewModel viewModel = new(service, id, client, ScreenEdgeReservation.IsSupported, ScreenEdgeReservation.CanReserve,
            ScreenEdgeReservation.IsOnTopByItself);
        DesktopDeckWindow window = new(service, viewModel);
        if (window._dock == DeckDock.None)
            window.Place(service.Desktop.WindowOf(id), client.Link.Shape);
        else
            window.PlaceForDock();
        OpenWindows[id] = window;
        window.ShowActivated = activate;
        window.Show();
        if (!activate)
            window.Raise();
    }

    /// <summary>Hides the window of a deck, or shows it without taking the focus when it is hidden,
    /// minimized or closed. UI thread.</summary>
    public static void Toggle(IRemoteDeckService service, string id)
    {
        // A deck that hid by itself is called back, not switched off.
        if (IsShown(id) && !OpenWindows[id].IsAutoHidden)
            OpenWindows[id].Disappear();
        else
            ShowFor(service, id, false);
    }

    /// <summary>Whether the window of a deck is open and neither hidden nor minimized. A deck that hides by
    /// itself counts as shown. UI thread.</summary>
    public static bool IsShown(string id) =>
        OpenWindows.TryGetValue(id, out DesktopDeckWindow window) &&
        (window.IsAutoHidden || (window.IsVisible && window.WindowState != WindowState.Minimized));

    private bool IsAutoHidden => _autoHide is { IsHidden: true };

    /// <summary>Whether the deck must not hide by itself now.</summary>
    private bool IsInUse() => _pressed.Count > 0 || _coverPointers.Count > 0 || _dockPointer != null || Root.ContextMenu is { IsOpen: true };

    /// <summary>Hides the window until the pointer or the user calls it back.</summary>
    private void HideForNow()
    {
        EndSlide();
        Hide();
    }

    /// <summary>Hides the window. The deck stays open, so it is back at once and at the next start.</summary>
    private void Disappear()
    {
        _autoHide?.Stop();
        ReleaseAll();
        _coverPointers.Clear();
        EndSlide();
        _saveTimer.Stop();
        SavePlace();
        Hide();
        _reservation?.Release();
    }

    /// <summary>Shows the hidden window at its place, or on another screen when that is gone.</summary>
    private void Reappear(bool activate)
    {
        ShowActivated = activate;
        if (OperatingSystem.IsLinux())
            RestoreWindowStates();
        Show();
        if (_dock != DeckDock.None)
        {
            UpdateDock();
            return;
        }

        // After showing it, because a window manager may place a window anew that was hidden.
        if (WindowState == WindowState.Normal && _service.Desktop.Open(_id) is { } client)
            Place(_service.Desktop.WindowOf(_id), client.Link.Shape);
    }

    /// <summary>An X11 window manager forgets these states when a window is hidden, so the deck would come
    /// back with a taskbar button and below other windows.</summary>
    private void RestoreWindowStates()
    {
        SetCurrentValue(ShowInTaskbarProperty, true);
        SetCurrentValue(ShowInTaskbarProperty, false);
        if (!Topmost)
            return;

        SetCurrentValue(TopmostProperty, false);
        SetCurrentValue(TopmostProperty, true);
    }

    /// <summary>Puts the window above the others without giving it the focus.</summary>
    private void Raise()
    {
        if (Topmost)
            return;

        SetCurrentValue(TopmostProperty, true);
        SetCurrentValue(TopmostProperty, false);
    }

    /// <summary>Puts the window where it was, or centred on the primary screen when that is gone.</summary>
    private void Place(DesktopWindowState saved, RemoteDeckShape shape) => MoveTo(PlaceOf(saved, shape, static s => s.WorkingArea));

    /// <param name="saved">What is stored for the window.</param>
    /// <param name="shape">The grid of the deck.</param>
    /// <param name="area">The part of a screen in which the window counts as visible.</param>
    private PixelRect PlaceOf(DesktopWindowState saved, RemoteDeckShape shape, Func<Screen, PixelRect> area)
    {
        Screen[] screens = [.. Screens.All.OrderByDescending(static s => s.IsPrimary)];
        double primaryScaling = screens.FirstOrDefault()?.Scaling ?? 1;
        double width = (shape.Columns * DefaultKeySize) + 16;
        double height = (shape.Rows * DefaultKeySize) + (shape.Dials > 0 ? DefaultKeySize : 0) + 16;
        PixelSize defaultSize = PixelSize.FromSize(new Size(width, height), primaryScaling);

        return DesktopWindowPlacement.Fit(saved, [.. screens.Select(area)], defaultSize);
    }

    private void MoveTo(PixelRect rect)
    {
        double scaling = (Screens.ScreenFromPoint(rect.Center) ?? Screens.Primary)?.Scaling ?? 1;
        Position = rect.Position;
        Width = rect.Width / scaling;
        Height = rect.Height / scaling;
    }

    /// <summary>Docks the open window, moves it to another edge, or frees it, as chosen now.</summary>
    private void ApplyDock()
    {
        // Before anything moves the window.
        DesktopWindowState saved = _service.Desktop.WindowOf(_id);
        EndDockResize(false);
        _autoHide?.Stop();
        _dock = _viewModel.Dock;
        WindowState = WindowState.Normal;
        WindowDecorations = _viewModel.Decorations;
        if (_dock != DeckDock.None)
        {
            UpdateDock();
            return;
        }

        _reservation?.Release();
        // The working area may still leave out the bar, and the window may have been where the bar is.
        SetTransparent(false);
        if (_service.Desktop.Open(_id) is { } client)
            MoveTo(PlaceOf(saved, client.Link.Shape, static s => s.Bounds));
    }

    /// <summary>Puts a window that is not open yet about where it will be docked.</summary>
    private void PlaceForDock()
    {
        if (DockTarget() is not { } target)
            return;

        _dockBar = DeckDockLayout.Bar(_dock, target.Screen.WorkingArea, target.Thickness);
        MoveTo(_dockBar);
        SetTransparent(_viewModel.DockAutoHide);

        // Some X11 window managers look only once, when the window appears, whether it is a dock. The
        // window is known to the X server by now, because moving it sent all that was queued.
        if (OperatingSystem.IsLinux())
        {
            _dockBar = _reservation.Reserve(_dock, target.Screen, target.Thickness, IsOverlay);
            MoveTo(_dockBar);
        }
    }

    /// <summary>Reserves the space of the docked window and moves it there. Does nothing while it is free,
    /// hidden or being resized.</summary>
    private void UpdateDock()
    {
        if (_dock == DeckDock.None || _dockPointer != null || !(IsVisible || IsAutoHidden) || DockTarget() is not { } target)
            return;

        _dockBar = _reservation.Reserve(_dock, target.Screen, target.Thickness, IsOverlay);
        MoveToDock();
        SetTransparent(_viewModel.DockAutoHide);
        if (_viewModel.DockAutoHide)
        {
            _autoHide.Start(_dock, _dockBar, target.Screen.Bounds, [.. Screens.All.Select(s => s.Bounds)], target.Screen.Scaling);
            return;
        }

        bool hidden = IsAutoHidden;
        _autoHide.Stop();
        if (hidden)
            Reappear(false);
    }

    private bool IsOverlay => !_viewModel.DockReserves || _viewModel.DockAutoHide;

    /// <summary>While the deck slides, the desktop shows where it was. The content has a background of its
    /// own.</summary>
    private void SetTransparent(bool transparent)
    {
        TransparencyLevelHint = [transparent ? WindowTransparencyLevel.Transparent : WindowTransparencyLevel.None];
        Background = transparent ? Brushes.Transparent : Brushes.Black;
    }

    private void MoveToDock()
    {
        if (!_reservation.Move(_dockBar))
            MoveTo(_dockBar);
    }

    private void PostUpdateDock() => Dispatcher.UIThread.Post(UpdateDock);

    private void OnScreensChanged(object sender, EventArgs e) => PostUpdateDock();

    /// <summary>The screen to dock at, which is the one the free window was on, and the thickness there.</summary>
    private (Screen Screen, int Thickness)? DockTarget()
    {
        if (_service.Desktop.Open(_id) is not { } client)
            return null;

        DesktopWindowState saved = _service.Desktop.WindowOf(_id);
        PixelRect free = PlaceOf(saved, client.Link.Shape, static s => s.Bounds);
        if ((Screens.ScreenFromPoint(free.Center) ?? Screens.Primary ?? Screens.All.FirstOrDefault()) is not { } screen)
            return null;

        double? stored = DeckDockLayout.IsHorizontal(_dock) ? saved.DockHeight : saved.DockWidth;
        int thickness = stored is > 0
            ? DeckDockLayout.Clamp(_dock, screen.Bounds.Size, stored.Value, screen.Scaling)
            : DeckDockLayout.DefaultThickness(_dock, screen.Bounds.Size, client.Link.Shape, screen.Scaling);
        return (screen, thickness);
    }

    /// <summary>Follows the pointer with the inner edge. The space is only reserved at the end, because all
    /// other windows move each time.</summary>
    private void DragDockEdge(PointerEventArgs e)
    {
        // X11 moves the window a little later. Until then, a point in the window says nothing about the
        // screen, and the edge would jump back.
        if (Position != _dockBar.Position || Screens.ScreenFromPoint(_dockBar.Center) is not { } screen)
            return;

        int thickness = DeckDockLayout.ThicknessAt(_dock, _dockBar, this.PointToScreen(e.GetPosition(this)));
        _dockBar = DeckDockLayout.Bar(_dock, _dockBar, DeckDockLayout.Clamp(_dock, screen.Bounds.Size, thickness, screen.Scaling));
        MoveToDock();
    }

    /// <param name="keep">Whether the new thickness is kept.</param>
    private void EndDockResize(bool keep)
    {
        if (_dockPointer is not { } pointer)
            return;

        _dockPointer = null;
        pointer.Capture(null);
        if (!keep)
            return;

        _viewModel.SaveDockThickness(DeckDockLayout.IsHorizontal(_dock) ? _dockBar.Height : _dockBar.Width);
        UpdateDock();
    }

    /// <summary>Takes the place of the window and stores it a little later, so a drag writes once.</summary>
    private void RememberPlace()
    {
        // While docked, the place of the free window stays stored.
        if (WindowState != WindowState.Normal || _dock != DeckDock.None)
            return;

        double scaling = RenderScaling;
        lock (_placeGate)
        {
            _place = (Position.X, Position.Y, ClientSize.Width * scaling, ClientSize.Height * scaling);
            _placeUnsaved = true;
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Stores position and size in screen pixels, if they changed. Any thread.</summary>
    private void SavePlace()
    {
        (double X, double Y, double Width, double Height) place;
        lock (_placeGate)
        {
            if (_removed || !_placeUnsaved || _place is not { } remembered)
                return;
            place = remembered;
            _placeUnsaved = false;
        }

        _viewModel?.SaveWindow(place.X, place.Y, place.Width, place.Height);
    }

    private void OnProcessExit(object sender, EventArgs e)
    {
        SavePlace();
        _reservation?.Release();
    }

    private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        if (e.PropertyName == nameof(DesktopDeckViewModel.Dock))
        {
            // The last place of the free window, which may wait for the timer.
            SavePlace();
            if (OperatingSystem.IsLinux())
                Dispatcher.UIThread.Post(Reopen);
            else
                ApplyDock();
            return;
        }

        if (e.PropertyName is nameof(DesktopDeckViewModel.DockReserves) or nameof(DesktopDeckViewModel.DockAutoHide))
        {
            UpdateDock();
            return;
        }

        if (e.PropertyName != nameof(DesktopDeckViewModel.Decorations))
            return;

        // On GNOME the title bar stays when an open window gives it up (issue #804).
        if (OperatingSystem.IsLinux())
            Dispatcher.UIThread.Post(Reopen);
        else
            WindowDecorations = vm.Decorations;
    }

    /// <summary>Replaces the window by a new one at the same place, with the frame and the dock
    /// chosen now.</summary>
    private void Reopen()
    {
        // Closed in the meantime, or switched back before it came to this.
        if (!(IsVisible || IsAutoHidden) || IsUpToDate)
            return;

        _reopening = true;
        Close();
        ShowFor(_service, _id);
    }

    /// <summary>Raised on the thread that changed the grid, often a worker.</summary>
    private void OnClientReplaced(string id, DesktopDeckClient client)
    {
        if (id == _id)
        {
            Dispatcher.UIThread.Post(() =>
            {
                ViewModel?.Attach(client);
                // Another grid may need another thickness.
                UpdateDock();
            });
        }
    }

    /// <summary>Raised on the thread that removed the deck, often a worker.</summary>
    private void OnRemoved(string id)
    {
        if (id != _id)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            lock (_placeGate)
                _removed = true;
            Close();
        });
    }

    private void OnClosed(object sender, EventArgs e)
    {
        _service.Desktop.ClientReplaced -= OnClientReplaced;
        _service.Desktop.Removed -= OnRemoved;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        _autoHide?.Stop();
        if (_reservation != null)
        {
            _reservation.Invalidated -= PostUpdateDock;
            Screens.Changed -= OnScreensChanged;
        }

        if (ViewModel is not { } vm)
            return;

        OpenWindows.Remove(vm.Id);
        // When the app ends, the deck stays open for the next start.
        if (!_removed && !_closingForShutdown && !_reopening)
            _service.Desktop.Close(vm.Id);
        vm.SlideStarting -= OnSlideStarting;
        vm.PropertyChanged -= OnViewModelPropertyChanged;
        _screenTimer.Stop();
        EndSlide();
        vm.Dispose();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        NoActivateWindow.Apply(this);
        UpdateDock();
        ReportScreen();
    }

    /// <summary>Tells the deck how many pixels the window has, so LoupixDeck makes the wallpaper in
    /// exactly this size.</summary>
    private void ReportScreen()
    {
        if (ViewModel is not { } vm || ClientSize.Width <= 0 || ClientSize.Height <= 0)
            return;

        double scaling = RenderScaling;
        vm.ReportScreen((int)Math.Round(ClientSize.Width * scaling), (int)Math.Round(ClientSize.Height * scaling));
    }

    /// <summary>Slides a picture of the old keys out and the new keys in. Raised before the new keys are
    /// set, so the grid still shows the old ones.</summary>
    /// <param name="direction">1 for the next page, which comes in from the right; -1 for the previous one.</param>
    private void OnSlideStarting(int direction)
    {
        EndSlide();
        double width = KeyGrid.Bounds.Width;
        if (width <= 0 || KeyGrid.Bounds.Height <= 0)
            return;

        _slidePicture = new RenderTargetBitmap(PixelSize.FromSize(KeyGrid.Bounds.Size, 1));
        _slidePicture.Render(KeyGrid);
        SlideSnapshot.Source = _slidePicture;
        SlideSnapshot.IsVisible = true;

        TranslateTransform oldKeys = new(0, 0);
        TranslateTransform newKeys = new(direction * width, 0);
        SlideSnapshot.RenderTransform = oldKeys;
        KeyGrid.RenderTransform = newKeys;

        long started = Stopwatch.GetTimestamp();
        _slideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        _slideTimer.Tick += (_, _) =>
        {
            double t = Math.Min(Stopwatch.GetElapsedTime(started) / SlideDuration, 1);
            double eased = 1 - Math.Pow(1 - t, 3);
            oldKeys.X = -direction * width * eased;
            newKeys.X = direction * width * (1 - eased);
            if (t >= 1)
                EndSlide();
        };
        _slideTimer.Start();
    }

    /// <summary>Ends a slide at once, with the new keys in place.</summary>
    private void EndSlide()
    {
        _slideTimer?.Stop();
        _slideTimer = null;
        KeyGrid.RenderTransform = null;
        SlideSnapshot.RenderTransform = null;
        SlideSnapshot.IsVisible = false;
        SlideSnapshot.Source = null;
        _slidePicture?.Dispose();
        _slidePicture = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty || change.Property == WindowStateProperty)
            ShownChanged?.Invoke();
        // Changing the frame or the layer may set the window styles anew.
        if (IsVisible && (change.Property == WindowDecorationsProperty || change.Property == TopmostProperty))
            Dispatcher.UIThread.Post(() => NoActivateWindow.Apply(this));
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _closingForShutdown = e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;
        ReleaseAll();
        _saveTimer.Stop();
        SavePlace();
        // While the window still exists.
        _reservation?.Release();
        base.OnClosing(e);
    }

    private void OnPointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (ViewModel is not { } vm || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (EdgeAt(e) is { } edge)
        {
            if (_dock == DeckDock.None)
            {
                BeginResizeDrag(edge, e);
            }
            else if (_dockPointer == null)
            {
                _dockPointer = e.Pointer;
                e.Pointer.Capture(this);
            }

            e.Handled = true;
            return;
        }

        // While there is a cover, a touch only wakes the deck, once until all fingers are up again.
        if (vm.HasCover)
        {
            if (_coverPointers.Count == 0)
                vm.Wake();
            _coverPointers.Add(e.Pointer.Id);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (Target(e.Source) is { DataContext: DesktopPageDotViewModel dot })
        {
            vm.ShowPage(dot.Index);
            e.Handled = true;
            return;
        }

        if (Target(e.Source) is not { } border)
        {
            // Without a frame, the deck is moved by dragging the space between the keys.
            if (vm.Frameless && _dock == DeckDock.None && e.ClickCount == 1)
                BeginMoveDrag(e);
            return;
        }

        if (_pressed.ContainsKey(e.Pointer.Id) || _pressed.ContainsValue(border))
            return;

        _pressed[e.Pointer.Id] = border;
        border.Classes.Add("pressed");
        e.Pointer.Capture(border);
        Press(vm, border, true);
        e.Handled = true;
    }

    /// <summary>Shows where a window without a frame can be resized.</summary>
    private void OnPointerMoved(object sender, PointerEventArgs e)
    {
        if (_dockPointer != null)
        {
            if (_dockPointer == e.Pointer)
                DragDockEdge(e);
            return;
        }

        StandardCursorType? cursor = _pressed.Count > 0 ? null : EdgeAt(e) switch
        {
            WindowEdge.North or WindowEdge.South => StandardCursorType.SizeNorthSouth,
            WindowEdge.West or WindowEdge.East => StandardCursorType.SizeWestEast,
            WindowEdge.NorthWest => StandardCursorType.TopLeftCorner,
            WindowEdge.NorthEast => StandardCursorType.TopRightCorner,
            WindowEdge.SouthWest => StandardCursorType.BottomLeftCorner,
            WindowEdge.SouthEast => StandardCursorType.BottomRightCorner,
            _ => null
        };
        if (cursor == _edgeCursor)
            return;

        _edgeCursor = cursor;
        Cursor = cursor is { } type ? new Cursor(type) : null;
    }

    /// <summary>The edge to resize at, if the window has no frame that does it.</summary>
    private WindowEdge? EdgeAt(PointerEventArgs e) => _dock != DeckDock.None
        ? DeckDockLayout.InnerEdgeAt(_dock, e.GetPosition(this), ClientSize)
        : WindowDecorations == WindowDecorations.None ? DesktopWindowPlacement.EdgeAt(e.GetPosition(this), ClientSize) : null;

    private void OnPointerReleased(object sender, PointerReleasedEventArgs e)
    {
        if (_dockPointer == e.Pointer)
        {
            DragDockEdge(e);
            EndDockResize(true);
            return;
        }

        if (_coverPointers.Remove(e.Pointer.Id))
            e.Pointer.Capture(null);
        if (!_pressed.Remove(e.Pointer.Id, out Border border))
            return;

        Release(border);
        e.Pointer.Capture(null);
    }

    /// <summary>Focus moved away while something was held: release it rather than leave it held.</summary>
    private void OnPointerCaptureLost(object sender, PointerCaptureLostEventArgs e)
    {
        if (_dockPointer == e.Pointer)
            EndDockResize(true);
        _coverPointers.Remove(e.Pointer.Id);
        if (_pressed.Remove(e.Pointer.Id, out Border border))
            Release(border);
    }

    private void ReleaseAll()
    {
        foreach (Border border in _pressed.Values)
            Release(border);
        _pressed.Clear();
    }

    private void Release(Border border)
    {
        border.Classes.Remove("pressed");
        if (ViewModel is { } vm)
            Press(vm, border, false);
    }

    private static void Press(DesktopDeckViewModel vm, Border border, bool down)
    {
        switch (border.DataContext)
        {
            case DesktopKeyViewModel key:
                vm.Press(key.Index, down);
                break;
            case DesktopDialViewModel dial:
                vm.PressDial(dial.Index, down);
                break;
        }
    }

    /// <summary>Scrolling up over a dial turns it clockwise. Elsewhere, scrolling towards the user goes to
    /// the next page and away from the user to the previous one.</summary>
    private void OnPointerWheel(object sender, PointerWheelEventArgs e)
    {
        if (ViewModel is not { } vm || vm.HasCover)
            return;

        if (Target(e.Source) is not { DataContext: DesktopDialViewModel dial })
        {
            TurnPage(vm, e.Delta.Y);
            e.Handled = true;
            return;
        }

        double total = _scrollRemainders.GetValueOrDefault(dial.Index) + e.Delta.Y;
        int notches = (int)Math.Truncate(total);
        _scrollRemainders[dial.Index] = total - notches;
        vm.Turn(dial.Index, notches);
        e.Handled = true;
    }

    /// <summary>A notch turns one page; a trackpad adds its fractions up to one. A fast wheel turns no
    /// more than one page per <see cref="PageTurnPause"/>.</summary>
    private void TurnPage(DesktopDeckViewModel vm, double delta)
    {
        if (Stopwatch.GetElapsedTime(_pageTurnedAt) < PageTurnPause)
        {
            _pageScroll = 0;
            return;
        }

        _pageScroll += delta;
        if (Math.Abs(_pageScroll) < 1)
            return;

        vm.TurnPage(_pageScroll < 0 ? 1 : -1);
        _pageScroll = 0;
        _pageTurnedAt = Stopwatch.GetTimestamp();
    }

    /// <summary>The key, dial or page dot an event started on, if any.</summary>
    private static Border Target(object source) =>
        (source as Visual)?.GetSelfAndVisualAncestors()
        .OfType<Border>()
        .FirstOrDefault(static b => b.Classes.Contains("key") || b.Classes.Contains("dial") || b.Classes.Contains("pagedot"));
}
