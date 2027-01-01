using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels;
using LoupixDeck.Views.Devices;

namespace LoupixDeck.Views;

public partial class MainWindow : Window
{
    private static TrayIcon _trayIcon;
    private bool _isMinimizedToTray;
    private bool _hasBeenShown;

    // Static Commands
    private IRelayCommand ShowCommand => field ??= Relay.Create(() => Instance?.ShowFromTray());
    private IRelayCommand QuitCommand => field ??= Relay.Create(() => Instance?.QuitApplication());
    private IRelayCommand ToggleDevicesCommand => field ??= Relay.Create(() =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                Instance?.ViewModel?.ToggleDevicesCommand.Execute(null)));

    internal static MainWindow Instance { get; private set; }

    public MainShellViewModel ViewModel => DataContext as MainShellViewModel;

    private MainShellViewModel _shell;
    private DeviceDragDrop _dragDrop;
    private DeviceViewZoom _zoom;
    private SidePanelLayout _sidePanels;

    public MainWindow()
    {
        InitializeComponent();

        Instance = this;

        CreateTrayIcon();
        InitDragDrop();
        InitZoom();
        InitSidePanels();

        this.Opened += (_, _) => _hasBeenShown = true;
        this.Closing += OnWindowClosing;
        this.DataContextChanged += OnDataContextChanged;
    }

    /// <summary>
    /// Wire the window-level drag &amp; drop overlay (issue #166 phase 3). Pointer events are
    /// handled as tunneling (preview) so the drag machine sees them regardless of the buttons; a
    /// drag only starts past a movement threshold, so a plain click still selects and a
    /// double-click still edits. Operations run against the active device's view model.
    /// </summary>
    private void InitDragDrop()
    {
        _dragDrop = new DeviceDragDrop(
            this.FindControl<Grid>("RootGrid"),
            this.FindControl<Canvas>("DragOverlay"),
            this.FindControl<Border>("DragGhost"),
            this.FindControl<Image>("DragGhostImage"),
            this.FindControl<Border>("DropHighlight"),
            () => ViewModel?.SelectedDevice);

        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnPreviewPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnPreviewPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, OnPreviewPointerCaptureLost, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    // How long the zoom badge stays up after the last zoom step.
    private static readonly TimeSpan ZoomBadgeDuration = TimeSpan.FromMilliseconds(900);

    private Avalonia.Threading.DispatcherTimer _zoomBadgeTimer;

    /// <summary>
    /// Wire the device-view zoom (issue #251): the shortcuts and the wheel are the helper's own; the
    /// menu row and the badge that shows the new zoom for a moment are connected here.
    /// </summary>
    private void InitZoom()
    {
        _zoom = new DeviceViewZoom(this, this.FindControl<ScrollViewer>("DeviceViewport"),
            this.FindControl<ContentControl>("DeviceLayoutHost"), () => ViewModel?.SelectedDevice);

        this.FindControl<Button>("ZoomOutButton").Command = _zoom.ZoomOutCommand;
        this.FindControl<Button>("ZoomResetButton").Command = _zoom.ResetZoomCommand;
        this.FindControl<Button>("ZoomInButton").Command = _zoom.ZoomInCommand;

        _zoom.ZoomChanged += (_, _) => UpdateZoomText();
        _zoom.UserZoomed += (_, _) => ShowZoomBadge();
        LocalizationManager.Instance.PropertyChanged += (_, _) => UpdateZoomText();
        UpdateZoomText();
    }

    private void InitSidePanels()
    {

        _sidePanels = new SidePanelLayout(this, this.FindControl<ScrollViewer>("DeviceViewport"), _zoom, ContentHeight,
            this.FindControl<Control>("ActionPanelHost"), this.FindControl<ActionPanelView>("ActionPanelView").Width,
            this.FindControl<Control>("FolderPanelHost"), this.FindControl<FolderPanelView>("FolderPanelView").Width);

        Grid root = this.FindControl<Grid>("RootGrid");
        this.FindControl<ActionPanelView>("ActionPanelView").Attach(root, _dragDrop);
        this.FindControl<FolderPanelView>("FolderPanelView").Attach(root, _dragDrop);
    }

    /// <summary>
    /// The client height the window's content needs: the deck may be zooming while a panel slides.
    /// Only meaningful while the window sizes itself to its content, where the viewport is exactly
    /// as tall as the deck.
    /// </summary>
    private double ContentHeight()
    {
        ScrollViewer viewport = this.FindControl<ScrollViewer>("DeviceViewport");
        ContentControl deck = this.FindControl<ContentControl>("DeviceLayoutHost");
        Size client = ClientSize;
        if (deck.Content == null) return client.Height;

        return client.Height - viewport.Bounds.Height + deck.DesiredSize.Height;
    }

    private void UpdateZoomText()
    {
        string text = Loc.Tr("MainWindow_ZoomPercent", Math.Round(_zoom.CurrentZoom * 100));
        this.FindControl<Button>("ZoomResetButton").Content = text;
        this.FindControl<TextBlock>("ZoomBadgeText").Text = text;
    }

    private void ShowZoomBadge()
    {
        Border badge = this.FindControl<Border>("ZoomBadge");
        badge.Opacity = 1;

        if (_zoomBadgeTimer == null)
        {
            _zoomBadgeTimer = new Avalonia.Threading.DispatcherTimer { Interval = ZoomBadgeDuration };
            _zoomBadgeTimer.Tick += (_, _) =>
            {
                _zoomBadgeTimer.Stop();
                badge.Opacity = 0;
            };
        }

        _zoomBadgeTimer.Stop();
        _zoomBadgeTimer.Start();
    }

    // The bottom-right grip: hands the resize to the OS, like dragging the window's own corner.
    private void OnResizeGripPressed(object sender, PointerPressedEventArgs e)
    {
        if (WindowState != WindowState.Normal || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        BeginResizeDrag(WindowEdge.SouthEast, e);
        e.Handled = true;
    }

    private void OnPreviewPointerPressed(object sender, PointerPressedEventArgs e) => _dragDrop?.PointerPressed(e);
    private void OnPreviewPointerMoved(object sender, PointerEventArgs e) => _dragDrop?.PointerMoved(e);
    private void OnPreviewPointerReleased(object sender, PointerReleasedEventArgs e) => _dragDrop?.PointerReleased(e);
    private void OnPreviewPointerCaptureLost(object sender, PointerCaptureLostEventArgs e) => _dragDrop?.PointerCaptureLost(e);

    /// <summary>
    /// Pick the device-specific UserControl when DI hands us a VM. The child
    /// inherits DataContext, so its existing LoupedeckController.Config bindings
    /// resolve unchanged. Unknown slugs fall through to Live S to keep something
    /// rendered rather than a blank window.
    /// </summary>
    private void OnDataContextChanged(object sender, System.EventArgs e)
    {
        _shell?.PropertyChanged -= OnShellPropertyChanged;
        _shell?.UpdateFound -= OnUpdateFound;
        _shell = DataContext as MainShellViewModel;
        _shell?.PropertyChanged += OnShellPropertyChanged;
        _shell?.UpdateFound += OnUpdateFound;

        // The deck first, then the panel beside it: the other order puts an empty panel on screen
        // before there is anything for it to sit next to.
        UpdateDeviceLayout();
        TrackActionPanel();
        TrackFolderPanel();
    }

    /// <summary>
    /// A visible window already shows the update hint; a window in the tray or on the taskbar gets
    /// an OS notification instead, since nobody would see the hint there.
    /// </summary>
    private void OnUpdateFound(Services.Updates.UpdateInfo update)
    {
        if (!_isMinimizedToTray && WindowState != WindowState.Minimized) return;

        _shell?.NotifyUpdate(update, TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    private void OnShellPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainShellViewModel.SelectedDevice)) return;

        UpdateDeviceLayout();
        TrackActionPanel();
        TrackFolderPanel();
    }

    // The apps/actions panel whose open state we currently follow, so it can be unhooked on a
    // device switch.
    private ViewModels.ActionPanel.ActionPanelViewModel _panel;

    private void TrackActionPanel()
    {
        ViewModels.ActionPanel.ActionPanelViewModel panel = _shell?.SelectedDevice?.ActionPanel;

        // Devices come and go during start-up and on hot-plug, and the selection is briefly empty
        // in between. Holding on to the last panel through that keeps it from collapsing and
        // reopening every time, which was the worst of the start-up flicker.
        if (panel == null || ReferenceEquals(panel, _panel)) return;

        // The panel of the device switched to may have missed nothing, but a device that was not
        // shown is the likeliest to hold a catalogue older than the latest profile or macro edits.
        panel.RequestCatalogueRefresh();

        if (_panel != null)
        {
            _panel.PropertyChanged -= OnActionPanelPropertyChanged;

            // Each device owns its panel, but whether the panel is showing is a window-level
            // choice: carry it over so a device switch neither opens nor closes it.
            panel.IsOpen = _panel.IsOpen;
        }
        else if (WindowSettings.StartMaximized)
        {
            // The first panel of the session: "Start maximized" opens it (issue #620).
            panel.IsOpen = true;
        }

        _panel = panel;
        _panel.PropertyChanged += OnActionPanelPropertyChanged;

        ApplyActionPanelState();
    }

    private void OnActionPanelPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModels.ActionPanel.ActionPanelViewModel.IsOpen))
            ApplyActionPanelState();
    }

    /// <summary>Opens or closes the apps and actions panel, left of the deck.</summary>
    private void ApplyActionPanelState()
    {
        this.FindControl<ActionPanelView>("ActionPanelView").DataContext = _panel;
        _sidePanels.SetLeftOpen(_panel?.IsOpen == true, animate: IsVisible);
    }

    // The custom folder panel (issue #249) whose open state we follow; same rules as the apps panel.
    private ViewModels.FolderPanel.FolderPanelViewModel _folderPanel;

    private void TrackFolderPanel()
    {
        ViewModels.FolderPanel.FolderPanelViewModel panel = _shell?.SelectedDevice?.FolderPanel;
        if (panel == null || ReferenceEquals(panel, _folderPanel)) return;

        if (_folderPanel != null)
        {
            _folderPanel.PropertyChanged -= OnFolderPanelPropertyChanged;

            // Whether the panel is showing is a window-level choice, carried across a device switch.
            panel.IsOpen = _folderPanel.IsOpen;
        }
        else if (WindowSettings.StartMaximized)
        {
            panel.IsOpen = true;
        }

        _folderPanel = panel;
        _folderPanel.PropertyChanged += OnFolderPanelPropertyChanged;

        ApplyFolderPanelState();
    }

    private void OnFolderPanelPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModels.FolderPanel.FolderPanelViewModel.IsOpen))
            ApplyFolderPanelState();
    }

    /// <summary>Opens or closes the folder panel, right of the deck.</summary>
    private void ApplyFolderPanelState()
    {
        this.FindControl<FolderPanelView>("FolderPanelView").DataContext = _folderPanel;
        _sidePanels.SetRightOpen(_folderPanel?.IsOpen == true, animate: IsVisible);
    }

    /// <summary>Swap the DeviceLayoutHost to the selected device's layout, with that
    /// device's view model as its DataContext (the layout binds MainWindowViewModel
    /// members, but the window DataContext is the shell).</summary>
    private void UpdateDeviceLayout()
    {
        var host = this.FindControl<ContentControl>("DeviceLayoutHost");
        if (host == null) return;

        var vm = _shell?.SelectedDevice;
        if (vm == null)
        {
            host.Content = null;
            return;
        }

        host.Content = vm.DeviceSlug switch
        {
            // The Loupedeck Live is hardware-identical to the Razer Stream Controller
            // (480×270 split display, 4×3 grid, 2 side strips, 6 knobs, 8 LED buttons),
            // so it reuses the Razer editor layout. The on-screen chassis art is the
            // Razer body until a dedicated Loupedeck Live SVG is added.
            "razer-stream-controller" or "loupedeck-live" => new RazerStreamControllerLayout { DataContext = vm },
            // Fifteen physical keys and nothing else — no knobs, LEDs or side strips.
            // Without this arm it would fall through to the Live S layout below.
            "razer-stream-controller-x" => new RazerStreamControllerXLayout { DataContext = vm },
            // Nine keys and two buttons, taller than wide.
            "mx-creative-keypad" => new MxCreativeKeypadLayout { DataContext = vm },
            "remote-deck" => new RemoteDeckLayout { DataContext = vm },
            "loupedeck-ct" => new LoupedeckCtLayout { DataContext = vm },
            _ => new LoupedeckLiveSLayout { DataContext = vm }
        };

        FitWindowToDeviceLayout();

        // The new layout has its own size per zoom; measure it before working out the limit.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _zoom?.Refresh(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Sizes the window to the layout just swapped in, larger or smaller.
    /// </summary>
    /// <remarks>
    /// Sizing to content only lasts until the user resizes the window by hand: Avalonia then drops
    /// the dragged dimension from <see cref="Window.SizeToContent"/>, and a later device switch
    /// would keep the old size — clipping a larger layout, leaving empty space around a smaller
    /// one. A manual size belongs to the layout it was made for, so a switch hands sizing back to
    /// the content. A maximized window stays maximized.
    /// </remarks>
    private void FitWindowToDeviceLayout()
    {
        if (WindowState != WindowState.Normal || SizeToContent == SizeToContent.WidthAndHeight) return;

        // A resize by hand also pins Width and Height, which would otherwise keep constraining the
        // measure the content sizing relies on.
        ClearValue(WidthProperty);
        ClearValue(HeightProperty);
        SizeToContent = SizeToContent.WidthAndHeight;
    }

    /// <summary>
    /// Called by App.OnViewModelCreated before Show() to mark the window as
    /// already-minimized when StartMinimizedToTray is on. Avoids the brief
    /// Show→Hide flash we'd get if we hid the window after it was shown.
    /// </summary>
    internal void MarkStartedMinimized()
    {
        _isMinimizedToTray = true;
    }

    // On macOS this status item is the only UI while the window is hidden — the app drops its
    // Dock icon via MacOsDock.
    private void CreateTrayIcon()
    {
        if (_trayIcon != null) return;

        _trayIcon = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://LoupixDeck/Assets/logo.ico"))),
            ToolTipText = "LoupixDeck",
            IsVisible = true,
            Menu = new NativeMenu()
        };

        var showMenuItem = CreateTrayItem("Tray_Show", ShowCommand);
        var toggleMenuItem = CreateTrayItem("Tray_ToggleDevices", ToggleDevicesCommand);
        var quitMenuItem = CreateTrayItem("MainWindow_Quit", QuitCommand);

        _trayIcon.Menu?.Items.Add(showMenuItem);
        _trayIcon.Menu?.Items.Add(toggleMenuItem);
        _trayIcon.Menu?.Items.Add(new NativeMenuItemSeparator());
        _trayIcon.Menu?.Items.Add(quitMenuItem);

        _trayIcon.Clicked += (_, _) => ShowFromTray();

        // Avalonia only creates the native icon once it belongs to the application.
        TrayIcon.SetIcons(Application.Current!, [_trayIcon]);
    }

    /// <summary>An entry of the tray menu that follows a change of the language. The menu lives as long as
    /// the app, so the handler is never removed.</summary>
    private static NativeMenuItem CreateTrayItem(string key, IRelayCommand command)
    {
        NativeMenuItem item = new(Loc.Tr(key)) { Command = command };
        LocalizationManager.Instance.PropertyChanged += (_, _) => item.Header = Loc.Tr(key);
        return item;
    }

    /// <summary>Lists the desktop decks in the menu of the tray icon, below the entries for the app.</summary>
    internal static void AddDesktopDecksToTray(IRemoteDeckService service, IDesktopDeckSwitch decks)
    {
        // Above the separator and "Quit".
        if (_trayIcon?.Menu is { } menu)
            _ = new DesktopDeckTrayMenu(menu, menu.Items.Count - 2, service, decks);
    }

    private void OnWindowClosing(object sender, WindowClosingEventArgs e)
    {
        // Already on the way out (via tray Quit / hamburger Quit) — let it close.
        if (_isQuitting) return;

        CloseButtonBehavior behavior = WindowSettings.CloseButtonBehavior;

        if (behavior == CloseButtonBehavior.Quit)
        {
            // Let the window close naturally, then exit the process so the
            // classic-desktop lifetime doesn't keep us alive with no MainWindow.
            QuitApplication();
            return;
        }

        if (!_isMinimizedToTray)
        {
            e.Cancel = true;
            MinimizeToTray();
        }
    }

    internal void MinimizeToTray()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_isMinimizedToTray) return;
            _isMinimizedToTray = true;
            Hide();
            // Policy switch last, once the main window is off-screen.
            MacOsDock.Hide();
        });
    }

    internal void ShowFromTray()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // Dock icon and menu bar back before the window appears.
            MacOsDock.Show();
            _isMinimizedToTray = false;
            if (_hasBeenShown)
                Show();
            else
                WindowFirstFrame.Show(this);
            WindowState = WindowState.Normal;
            Activate();
            // AppKit may still be mid-way through the accessory→regular switch when the first
            // Activate() runs, leaving the window shown but not key. One deferred retry covers it.
            Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (!_isMinimizedToTray && IsVisible) Activate();
            }, TimeSpan.FromMilliseconds(100));
        });
    }

    /// <summary>
    /// Toggles between visible and tray-minimized. Used by the System.ToggleWindow
    /// command so an external trigger (button on the device, CLI) can bring the
    /// window back without going through the tray icon.
    /// </summary>
    internal void ToggleVisibility()
    {
        if (IsVisible) MinimizeToTray();
        else ShowFromTray();
    }

    private bool _isQuitting;

    /// <summary>
    /// Quits from outside the window — a system shutdown or a SIGTERM, where there is no
    /// click to hang the teardown off. No-op before the window exists (start-up failures shut
    /// the lifetime down on their own, with no device to hand back yet).
    /// </summary>
    internal static void RequestQuit() => Instance?.QuitApplication();

    public void QuitApplication()
    {
        _isQuitting = true;
        _trayIcon?.Dispose();
        _trayIcon = null;

        // Cleanly shut down every device before the process dies. Critically this stops a
        // running screensaver and closes the serial port, so we never cut a full-screen
        // framebuffer write mid-stream — an interrupted write leaves the device's protocol
        // desynced and makes the next launch's handshake time out until a power-cycle.
        try
        {
            if (Program.AppServices?.GetService(typeof(Services.IDeviceHostRegistry))
                is Services.IDeviceHostRegistry hostRegistry)
            {
                foreach (var host in hostRegistry.Hosts)
                {
                    try { host.Controller.Shutdown(); }
                    catch { /* best effort — never block shutdown */ }
                }
            }
        }
        catch
        {
            // best effort — never block shutdown
        }

        // Give the (shared, root-resident) loaded plugins a chance to shut down
        // cleanly (close connections, stop poll loops) before the process exits.
        try
        {
            (Program.AppServices?.GetService(typeof(Services.Plugins.IPluginManager))
                as Services.Plugins.IPluginManager)?.ShutdownAll();
        }
        catch
        {
            // best effort — never block shutdown
        }

        Environment.Exit(0);
    }
}
