using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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

    // One window per deck; opening it again brings the existing one forward.
    private static readonly Dictionary<string, DesktopDeckWindow> OpenWindows = [];

    private readonly IRemoteDeckService _service;

    // Read by handlers that run on any thread, which must not touch the DataContext.
    private readonly string _id;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    // What each pointer holds down, so its release reaches it even when the pointer has left it by then.
    private readonly Dictionary<int, Border> _pressed = [];

    // Unspent scroll per dial: a trackpad reports fractions of a notch, which add up to detents.
    private readonly Dictionary<int, double> _scrollRemainders = [];

    private bool _removed;
    private bool _closingForShutdown;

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
        viewModel.CloseRequested += Close;
        _service.Desktop.ClientReplaced += OnClientReplaced;
        _service.Desktop.Removed += OnRemoved;

        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Bubble);
        AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, OnPointerCaptureLost, RoutingStrategies.Bubble);
        AddHandler(PointerWheelChangedEvent, OnPointerWheel, RoutingStrategies.Bubble);

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SavePlace();
        };
        PositionChanged += (_, _) => RememberPlace();
        Resized += (_, _) => RememberPlace();
        Closed += OnClosed;
        // Quitting ends the process without closing the windows.
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    private DesktopDeckViewModel ViewModel => DataContext as DesktopDeckViewModel;

    /// <summary>Opens the window of a desktop deck, or brings it forward. Does nothing for a device that is
    /// no desktop deck or was removed. UI thread.</summary>
    public static void ShowFor(IRemoteDeckService service, string id)
    {
        if (OpenWindows.TryGetValue(id, out DesktopDeckWindow existing))
        {
            // Without a taskbar button, a minimized deck is only reachable from here.
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        if (service.Desktop.Open(id) is not { } client)
            return;

        DesktopDeckViewModel viewModel = new(service, id, client);
        DesktopDeckWindow window = new(service, viewModel);
        window.Place(service.Desktop.WindowOf(id), client.Link.Shape);
        OpenWindows[id] = window;
        window.Show();
    }

    /// <summary>Puts the window where it was, or centred on the primary screen when that is gone.</summary>
    private void Place(DesktopWindowState saved, RemoteDeckShape shape)
    {
        Screen[] screens = [.. Screens.All.OrderByDescending(static s => s.IsPrimary)];
        double primaryScaling = screens.FirstOrDefault()?.Scaling ?? 1;
        double width = (shape.Columns * DefaultKeySize) + 16;
        double height = (shape.Rows * DefaultKeySize) + (shape.Dials > 0 ? DefaultKeySize : 0) + 16;
        PixelSize defaultSize = PixelSize.FromSize(new Size(width, height), primaryScaling);

        PixelRect rect = DesktopWindowPlacement.Fit(saved, [.. screens.Select(static s => s.WorkingArea)], defaultSize);
        double scaling = Screens.ScreenFromPoint(rect.Center)?.Scaling ?? primaryScaling;
        Position = rect.Position;
        Width = rect.Width / scaling;
        Height = rect.Height / scaling;
    }

    /// <summary>Takes the place of the window and stores it a little later, so a drag writes once.</summary>
    private void RememberPlace()
    {
        if (WindowState != WindowState.Normal)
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

    private void OnProcessExit(object sender, EventArgs e) => SavePlace();

    /// <summary>Raised on the thread that changed the grid, often a worker.</summary>
    private void OnClientReplaced(string id, DesktopDeckClient client)
    {
        if (id == _id)
            Dispatcher.UIThread.Post(() => ViewModel?.Attach(client));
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
        if (ViewModel is not { } vm)
            return;

        OpenWindows.Remove(vm.Id);
        // When the app ends, the deck stays open for the next start.
        if (!_removed && !_closingForShutdown)
            _service.Desktop.Close(vm.Id);
        vm.Dispose();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        NoActivateWindow.Apply(this);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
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
        base.OnClosing(e);
    }

    private void OnPointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (ViewModel is not { } vm || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (Target(e.Source) is not { } border)
        {
            // Without a frame, the deck is moved by dragging the space between the keys.
            if (vm.Frameless && e.ClickCount == 1)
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

    private void OnPointerReleased(object sender, PointerReleasedEventArgs e)
    {
        if (!_pressed.Remove(e.Pointer.Id, out Border border))
            return;

        Release(border);
        e.Pointer.Capture(null);
    }

    /// <summary>Focus moved away while something was held: release it rather than leave it held.</summary>
    private void OnPointerCaptureLost(object sender, PointerCaptureLostEventArgs e)
    {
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

    /// <summary>Scrolling up over a dial turns it clockwise.</summary>
    private void OnPointerWheel(object sender, PointerWheelEventArgs e)
    {
        if (ViewModel is not { } vm || Target(e.Source) is not { DataContext: DesktopDialViewModel dial })
            return;

        double total = _scrollRemainders.GetValueOrDefault(dial.Index) + e.Delta.Y;
        int notches = (int)Math.Truncate(total);
        _scrollRemainders[dial.Index] = total - notches;
        vm.Turn(dial.Index, notches);
        e.Handled = true;
    }

    /// <summary>The key or dial an event started on, if any.</summary>
    private static Border Target(object source) =>
        (source as Visual)?.GetSelfAndVisualAncestors()
        .OfType<Border>()
        .FirstOrDefault(static b => b.Classes.Contains("key") || b.Classes.Contains("dial"));
}
