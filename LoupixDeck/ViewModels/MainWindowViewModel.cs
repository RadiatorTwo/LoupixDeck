using LoupixDeck.Localization;
using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Commands.Base;
using LoupixDeck.Controllers;
using LoupixDeck.Models;
using LoupixDeck.Models.Extensions;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services;
using LoupixDeck.Services.AppSwitching;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Services.Profiles;
using LoupixDeck.Services.SystemPower;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.Base;

namespace LoupixDeck.ViewModels;

/// <summary>What a drag &amp; drop would do at the current target (issue #166 phase 3).</summary>
public enum DropOperation
{
    None,
    Move,
    Swap,
    Copy
}

public partial class MainWindowViewModel : ViewModelBase
{
    private readonly IDialogService _dialogService;
    private readonly IButtonClipboardService _clipboard;
    private readonly IWorkspaceActivationService _workspaceActivation;
    private readonly Services.Actions.IPanelAssignmentService _panelAssignment;
    private readonly Services.Actions.IButtonTemplateService _buttonTemplates;
    private readonly LoupedeckConfig _config;
    private readonly Services.DialPresets.IDialPresetStore _dialPresetStore;
    private readonly Services.Folders.ICustomFolderService _folders;
    private readonly IPastePluginActivation _pastePlugins;
    private readonly IButtonStateService _buttonStates;
    private readonly Services.Plugins.ISideStripProviderRegistry _sideStripRegistry;

    // Guards the profile/workspace ComboBox selection against feedback loops: set while we
    // push an external activation (context rules, commands, buttons) back into the bound
    // SelectedProfile/SelectedWorkspace, so their OnChanged hooks don't re-activate.
    private bool _suppressActivationSync;

    // The two side displays occupy touch-button slots 12/13 on devices with side strips.
    private const int LeftSideIndex = LoupixDeck.LoupedeckDevice.Device.RazerStreamControllerDevice.LeftSideIndex;
    private const int RightSideIndex = LoupixDeck.LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex;

    public IAsyncRelayCommand RotaryButtonCommand { get; }
    public IAsyncRelayCommand SimpleButtonCommand { get; }
    public IAsyncRelayCommand TouchButtonCommand { get; }

    // Copy / cut / paste / clear of the selected button or side display (issue #166).
    public IRelayCommand CopySelectedCommand { get; }
    public IRelayCommand CutSelectedCommand { get; }
    public IAsyncRelayCommand PasteSelectedCommand { get; }
    public IRelayCommand ClearSelectedCommand { get; }

    // Layout template on the selected touch button, from its context menu (issue #370).
    public IAsyncRelayCommand<Services.Actions.ButtonTemplate> ApplyTemplateToSelectedCommand { get; }
    public IAsyncRelayCommand<Services.Actions.ButtonTemplate> ApplyTemplateToPageCommand { get; }

    public IRelayCommand AddRotaryPageCommand { get; }
    public IRelayCommand DeleteRotaryPageCommand { get; }
    public IRelayCommand DuplicateRotaryPageCommand { get; }
    public IRelayCommand RotaryPageButtonCommand { get; }
    public IRelayCommand NextRotaryPageCommand { get; }
    public IRelayCommand PreviousRotaryPageCommand { get; }

    // Loupedeck CT centre-wheel modes of the current touch page (device view pager).
    public IRelayCommand AddWheelModeCommand { get; }
    public IRelayCommand DeleteWheelModeCommand { get; }
    public IRelayCommand DuplicateWheelModeCommand { get; }
    public IRelayCommand NextWheelModeCommand { get; }
    public IRelayCommand PreviousWheelModeCommand { get; }

    // Side-specific rotary paging — used by the Razer layout, whose two dial columns
    // page independently. Bound per side (Left/Right) in the device layout.
    public IRelayCommand AddLeftRotaryPageCommand { get; }
    public IRelayCommand DeleteLeftRotaryPageCommand { get; }
    public IRelayCommand DuplicateLeftRotaryPageCommand { get; }
    public IRelayCommand NextLeftRotaryPageCommand { get; }
    public IRelayCommand PreviousLeftRotaryPageCommand { get; }
    public IRelayCommand AddRightRotaryPageCommand { get; }
    public IRelayCommand DeleteRightRotaryPageCommand { get; }
    public IRelayCommand DuplicateRightRotaryPageCommand { get; }
    public IRelayCommand NextRightRotaryPageCommand { get; }
    public IRelayCommand PreviousRightRotaryPageCommand { get; }

    /// <summary>Opens the free-draw canvas editor for a side strip (Razer). No-op unless
    /// that side is in FreeDraw mode.</summary>
    public IAsyncRelayCommand EditStripCanvasCommand { get; }

    /// <summary>Opens the layer editor on a Live S dial label; the parameter is the dial index.</summary>
    public IAsyncRelayCommand<int> EditDialLabelCommand { get; }

    /// <summary>Copy, cut, paste and clear of a Live S dial label; the parameter is the dial index.</summary>
    public IRelayCommand<int> CopyDialLabelCommand { get; }
    public IRelayCommand<int> CutDialLabelCommand { get; }
    public IRelayCommand<int> PasteDialLabelCommand { get; }
    public IRelayCommand<int> ClearDialLabelCommand { get; }

    /// <summary>Opens the layer editor on the current touch page's active CT wheel mode, so its
    /// screen can be styled like a touch button. No-op on devices without a wheel.</summary>
    public IAsyncRelayCommand EditWheelCanvasCommand { get; }

    public IRelayCommand AddTouchPageCommand { get; }
    public IRelayCommand DeleteTouchPageCommand { get; }
    public IRelayCommand DuplicateTouchPageCommand { get; }
    public IRelayCommand TouchPageButtonCommand { get; }
    public IRelayCommand NextTouchPageCommand { get; }
    public IRelayCommand PreviousTouchPageCommand { get; }

    public IAsyncRelayCommand SettingsMenuCommand { get; }
    public IAsyncRelayCommand MacroEditorMenuCommand { get; }

    /// <summary>Opens the simulator window of a virtual device (see <see cref="Utils.VirtualDevice"/>).</summary>
    public IRelayCommand ShowVirtualDeviceCommand { get; }

    /// <summary>True when this device runs without hardware, so the menu offers its simulator.</summary>
    public bool IsVirtualDevice => Utils.VirtualDevice.IsVirtualSerial(_serial);

    public IRelayCommand ShowDesktopDeckCommand { get; }

    /// <summary>True when this device is a deck in a window on this computer, so the menu can show it.</summary>
    public bool IsDesktopDeck => _remoteDecks?.Devices.Any(d => d.Id == _serial && d.IsDesktop) ?? false;

    public IRelayCommand ToggleDeviceStateCommand { get; }

    public LoupedeckLiveSController LoupedeckController { get; }

    /// <summary>Slug of the active device — drives MainWindow's device-layout selector.</summary>
    public string DeviceSlug { get; }

    /// <summary>Human label for this device's tab in the shell's device switcher. A trimmed serial
    /// suffix is added only while another unit of the same model is running, to tell the two apart.
    /// A device with a name of its own shows that instead.</summary>
    public string DeviceName => _ownName ??
        (!string.IsNullOrEmpty(_serial) &&
        _hostRegistry.Hosts.Any(h => h.Device.Slug == DeviceSlug &&
                                     !string.Equals(h.Device.ScopeKey, ScopeKey, StringComparison.OrdinalIgnoreCase))
            ? $"{_modelName} · {ShortSerial(_serial)}"
            : _modelName);

    /// <summary>Columns of the key grid, for a layout that is not made for one model.</summary>
    public int GridColumns => _geometry.Columns;

    /// <summary>Size of such a grid in a layout: square keys, as large as fits into 640 x 480.</summary>
    public double GridWidth => GridKeySize * _geometry.Columns;
    public double GridHeight => GridKeySize * _geometry.Rows;
    private double GridKeySize => Math.Min(640.0 / _geometry.Columns, 480.0 / _geometry.Rows);

    private readonly Services.Animation.IWallpaperAnimationManager _wallpaperAnimation;
    private Services.RemoteDeck.LatestOnly _layerWallpaperLoads;

    /// <summary>The wallpaper of a remote deck that draws it behind its keys, or null. The images of its
    /// keys leave it out.</summary>
    public Avalonia.Media.Imaging.Bitmap LayerWallpaper
    {
        get;
        private set
        {
            Avalonia.Media.Imaging.Bitmap old = field;
            if (SetProperty(ref field, value))
                old?.Dispose();
        }
    }

    private void OnLayerWallpaperChanged()
    {
        Services.RemoteDeck.LatestOnly loads = new(LoadLayerWallpaper);
        (Interlocked.CompareExchange(ref _layerWallpaperLoads, loads, null) ?? loads).Request();
    }

    private async Task LoadLayerWallpaper()
    {
        Avalonia.Media.Imaging.Bitmap loaded = null;
        if (_wallpaperAnimation.LayerWallpaper is { } encoded)
        {
            using MemoryStream stream = new(encoded);
            loaded = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 720);
        }

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => LayerWallpaper = loaded);
    }

    public int DialCount => LoupedeckController.DialCount;
    public bool HasDials => DialCount > 0;

    private readonly string _modelName;
    private readonly string _serial;
    private readonly Services.RemoteDeck.IRemoteDeckService _remoteDecks;
    private readonly string _ownName;
    private readonly IDeviceHostRegistry _hostRegistry;

    private void OnHostsChanged(DeviceHost _) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(DeviceName)));

    /// <summary>Scope key (slug + serial) of this VM's device — lets App match a
    /// <see cref="LoupixDeck.Services.DeviceHost"/> back to its VM on hot-unplug.</summary>
    public string ScopeKey { get; }

    private static string ShortSerial(string serial) =>
        serial.Length <= 8 ? serial : serial[^8..];

    /// <summary>
    /// The shared rotary-knob image. Bound by every dial in both device layouts.
    /// Re-fetched whenever the theme variant changes (see <see cref="OnThemeVariantChanged"/>)
    /// so the knob plastic follows Light/Dark — the underlying bitmap self-heals on read.
    /// </summary>
    public Avalonia.Media.Imaging.Bitmap RotaryKnobImage => Utils.BitmapHelper.RotaryKnobImage;
    public Avalonia.Media.Imaging.Bitmap CtWheelImage => Utils.BitmapHelper.CtWheelImage;

    private readonly IDynamicTextManager _dynamicTextManager;
    private readonly Services.Animation.IButtonAnimationManager _buttonAnimationManager;
    private readonly Services.Animation.IWheelAnimationManager _wheelAnimationManager;
    private readonly IExclusiveModeService _exclusiveMode;
    private readonly ISystemPowerService _powerService;
    private readonly IDisplayStateService _displayState;
    private readonly ISessionLockService _sessionLock;

    private bool _isExclusiveModeActive;

    /// <summary>
    /// True while a plugin/provider has taken the device over via exclusive mode.
    /// The GUI still shows the configured touch buttons (they aren't what the
    /// device is rendering), so the layouts overlay them with a notice while this
    /// is set. Updated from <see cref="IExclusiveModeService.StateChanged"/>.
    /// </summary>
    public bool IsExclusiveModeActive
    {
        get => _isExclusiveModeActive;
        private set => SetProperty(ref _isExclusiveModeActive, value);
    }

    /// <summary>Title of the active exclusive-mode provider, shown in the overlay.</summary>

    [ObservableProperty]
    public partial string ExclusiveModeTitle { get; private set; }

    // ─────────────────────────── Profile / workspace switcher (issue #132) ───────────────────────────

    /// <summary>The profiles configured on this device — the source for the header's Profile
    /// dropdown. Mutating this collection in Settings (add/rename/remove) updates the dropdown live.</summary>
    public ObservableCollection<Profile> Profiles => _config.Profiles;

    private Profile _selectedProfile;

    /// <summary>Selected profile in the header dropdown. Bound two-way; picking a new one activates it
    /// (opening its home workspace). Kept in sync with external activations via
    /// <see cref="IWorkspaceActivationService.ActiveProfileChanged"/>.</summary>
    public Profile SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            // Switching the active device swaps this ComboBox's ItemsSource; Avalonia clears its
            // SelectedItem to null in the process, and the TwoWay binding would write that null
            // back — wiping the device's stored selection. Ignore the transient null while the
            // current selection is still a valid member of Profiles (a device switch), and
            // re-assert it so the ComboBox rebinds. A real profile change (non-null, or the old
            // value no longer in the list) passes straight through.
            if (value == null && _selectedProfile != null && Profiles != null && Profiles.Contains(_selectedProfile))
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(SelectedProfile)));
                return;
            }

            if (!SetProperty(ref _selectedProfile, value)) return;
            OnPropertyChanged(nameof(Workspaces));

            // Only user-driven dropdown changes activate; syncing from an external activation is suppressed.
            if (!_suppressActivationSync && value != null)
                _ = _workspaceActivation.ActivateProfile(value.Id);
        }
    }

    /// <summary>Workspaces of the <see cref="SelectedProfile"/> — the source for the header's
    /// Workspace dropdown. Re-projected whenever the selected profile changes.</summary>
    public ObservableCollection<Workspace> Workspaces => SelectedProfile?.Workspaces;

    private Workspace _selectedWorkspace;

    /// <summary>Selected workspace in the header dropdown. Bound two-way; picking a new one activates
    /// it within the current profile. Kept in sync with external activations via
    /// <see cref="IWorkspaceActivationService.ActiveWorkspaceChanged"/>.</summary>
    public Workspace SelectedWorkspace
    {
        get => _selectedWorkspace;
        set
        {
            // Same transient-null guard as SelectedProfile: reject the null the ComboBox writes
            // when its ItemsSource is swapped on a device switch (current workspace still valid),
            // but allow it when the profile changed (old workspace no longer in the new list) so
            // the activation event can move us to the new home workspace.
            ObservableCollection<Workspace> workspaces = Workspaces;
            if (value == null && _selectedWorkspace != null && workspaces != null && workspaces.Contains(_selectedWorkspace))
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(SelectedWorkspace)));
                return;
            }

            if (!SetProperty(ref _selectedWorkspace, value)) return;

            if (!_suppressActivationSync && value != null)
                _ = _workspaceActivation.ActivateWorkspace(value.Id);
        }
    }

    private void OnActiveProfileChanged(Profile profile)
    {
        // Activation can be raised off the UI thread (context engine / app-switching worker).
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _suppressActivationSync = true;
            SelectedProfile = profile;
            _suppressActivationSync = false;
            RefreshPanelProfileLinks();
        });
    }

    /// <summary>Tells the panel's rows which application the active profile is linked to.</summary>
    private void RefreshPanelProfileLinks()
    {
        Profile profile = _workspaceActivation.ActiveProfile;
        string linked = profile == null
            ? string.Empty
            : ProfileAppLink.FindLinkedProcessName(_config.ContextRules, profile.Id);

        ActionPanel.RefreshProfileLinks(profile?.Name, linked, ProfileMenu.IsAppLinkingSupported);
    }

    private void OnActiveWorkspaceChanged(Workspace workspace)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _suppressActivationSync = true;
            SelectedWorkspace = workspace;
            _suppressActivationSync = false;
        });
    }

    private readonly LoupixDeck.Registry.DeviceGeometry _geometry;
    private readonly Services.Companion.ICompanionCoordinator _companions;
    private readonly ICommandRegistry _commandRegistry;

    public MainWindowViewModel(LoupedeckLiveSController loupedeck,
        IDialogService dialogService,
        IButtonClipboardService clipboard,
        ICommandRegistry commandRegistry,
        IDynamicTextManager dynamicTextManager,
        Services.Animation.IButtonAnimationManager buttonAnimationManager,
        Services.Animation.IWheelAnimationManager wheelAnimationManager,
        ISystemPowerService powerService,
        IDisplayStateService displayState,
        ISessionLockService sessionLock,
        IExclusiveModeService exclusiveMode,
        IAppSwitchingService appSwitching,
        IWorkspaceActivationService workspaceActivation,
        LoupedeckConfig config,
        ViewModels.ActionPanel.ActionPanelViewModel actionPanel,
        DialQuickMenuViewModel dialMenu,
        ProfileHeaderMenuViewModel profileMenu,
        Services.DialPresets.IDialPresetStore dialPresetStore,
        Services.Actions.IPanelAssignmentService panelAssignment,
        Services.Actions.IButtonTemplateService buttonTemplates,
        LoupixDeck.Registry.DeviceRegistry.DeviceInfo deviceInfo,
        LoupixDeck.Registry.ResolvedDevice resolved,
        LoupixDeck.Registry.DeviceGeometry geometry,
        Services.Companion.ICompanionCoordinator companions,
        IDeviceHostRegistry hostRegistry,
        Services.Folders.ICustomFolderService folders,
        ViewModels.FolderPanel.FolderPanelViewModel folderPanel,
        IDeviceService deviceService,
        IPastePluginActivation pastePlugins,
        Services.History.IWorkspaceHistoryService history,
        Services.Animation.IWallpaperAnimationManager wallpaperAnimation,
        IButtonStateService buttonStates = null,
        Services.Plugins.ISideStripProviderRegistry sideStripRegistry = null,
        Services.RemoteDeck.IRemoteDeckService remoteDecks = null)
    {
        _sideStripRegistry = sideStripRegistry;
        _remoteDecks = remoteDecks;
        _wallpaperAnimation = wallpaperAnimation;
        _wallpaperAnimation.LayerWallpaperChanged += OnLayerWallpaperChanged;
        FolderPanel = folderPanel;
        _history = history;
        _history.Changed += OnHistoryChanged;
        _pastePlugins = pastePlugins;
        _buttonStates = buttonStates;
        LoupedeckController = loupedeck;
        _folders = folders;
        _companions = companions;
        _companions.GroupsChanged += OnCompanionGroupsChanged;
        _hostRegistry = hostRegistry;
        _hostRegistry.HostAdded += OnHostsChanged;
        _hostRegistry.HostRemoved += OnHostsChanged;
        _geometry = geometry ?? LoupixDeck.Registry.DeviceGeometry.Default;
        DeviceSlug = deviceInfo.Slug;
        _modelName = deviceInfo.Name;
        _serial = resolved?.Serial;
        _ownName = resolved?.OwnName;
        ScopeKey = resolved?.ScopeKey ?? deviceInfo.Slug;
        _dynamicTextManager = dynamicTextManager;
        _buttonAnimationManager = buttonAnimationManager;
        _wheelAnimationManager = wheelAnimationManager;
        _exclusiveMode = exclusiveMode;
        _workspaceActivation = workspaceActivation;
        ActionPanel = actionPanel;
        DialMenu = dialMenu;
        ProfileMenu = profileMenu;
        _dialPresetStore = dialPresetStore;

        // The panel lists the presets; the dialogs they need live here, where the dialog service is.
        ActionPanel.RenamePreset = RenameDialPresetAsync;
        ActionPanel.DeletePreset = DeleteDialPresetAsync;
        // Linking an application from a panel row runs the header's flow, questions included.
        ActionPanel.LinkToProfile = ProfileMenu.LinkApplicationAsync;
        ActionPanel.UnlinkFromProfile = ProfileMenu.UnlinkApplicationAsync;
        ProfileMenu.LinkChanged += RefreshPanelProfileLinks;
        _panelAssignment = panelAssignment;
        _buttonTemplates = buttonTemplates;
        _config = config;

        // Warm the panel's lists so it is populated the first time it is opened. Queued until the
        // UI has nothing else to do: building the command catalogue runs on this thread, and at any
        // higher priority it lands in the middle of the deck coming up and stalls the window.
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => _ = ActionPanel.EnsureLoadedAsync(),
            Avalonia.Threading.DispatcherPriority.ApplicationIdle);

        // Same for the dial context menu's command list, which is built for rotary encoders and so
        // is a different tree from the panel's.
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => _ = DialMenu.EnsureLoadedAsync(),
            Avalonia.Threading.DispatcherPriority.ApplicationIdle);

        // Seed the header dropdowns from the current active profile/workspace, and keep them in
        // sync with activations that originate elsewhere (context rules, commands, device buttons).
        // Suppressed so the initial assignment doesn't re-trigger an activation.
        _suppressActivationSync = true;
        SelectedProfile = _workspaceActivation.ActiveProfile;
        SelectedWorkspace = _workspaceActivation.ActiveWorkspace;
        _suppressActivationSync = false;
        RefreshPanelProfileLinks();
        _workspaceActivation.ActiveProfileChanged += OnActiveProfileChanged;
        _workspaceActivation.ActiveWorkspaceChanged += OnActiveWorkspaceChanged;

        _commandRegistry = commandRegistry;
        commandRegistry.Initialize();

        // Mirror exclusive-mode state into bindable properties. StateChanged can
        // fire off the UI thread (controller / UDP worker), so marshal before
        // touching the observable properties the layouts bind to.
        _exclusiveMode.StateChanged += OnExclusiveModeStateChanged;
        OnExclusiveModeStateChanged();

        // Auto-clear the device while the host is suspended, restore on wake. Named handlers so
        // Detach() can drop them: both services are shared by every device, and a detached
        // window still reacting to wake brought its closed device back (#536).
        _powerService = powerService;
        _displayState = displayState;
        powerService.Suspending += OnSystemSuspending;
        powerService.Resuming += OnSystemResuming;
        powerService.StartMonitoring();

        // Follow the monitors when the device is set to (issue #382); the controller checks the
        // setting, so turning it on later needs no re-subscription.
        displayState.DisplaysOff += OnDisplaysOff;
        displayState.DisplaysOn += OnDisplaysOn;
        displayState.ScreenSaverStarted += OnDesktopScreenSaverStarted;
        displayState.ScreenSaverStopped += OnDesktopScreenSaverStopped;
        displayState.StartMonitoring();

        // Keep the device off while the session is locked (issue #522). Like the monitors, the
        // controller checks the setting itself.
        _sessionLock = sessionLock;
        sessionLock.Locked += OnSessionLocked;
        sessionLock.Unlocked += OnSessionUnlocked;
        sessionLock.StartMonitoring();
        // A device that connects while the session is already locked starts out locked as well.
        if (sessionLock.IsLocked)
            OnSessionLocked(sessionLock, EventArgs.Empty);

        // Foreground-window → page switching. Started on the UI thread because the
        // Windows WinEvent hook requires the message pump of the thread that sets it.
        appSwitching.Start();

        _dialogService = dialogService;
        _clipboard = clipboard;
        _clipboard.Changed += OnClipboardChanged;

        RotaryButtonCommand = new AsyncRelayCommand<RotaryButton>(RotaryButton_Click);
        SimpleButtonCommand = new AsyncRelayCommand<SimpleButton>(SimpleButton_Click);
        TouchButtonCommand = new AsyncRelayCommand<TouchButton>(TouchButton_Click);

        CopySelectedCommand = new RelayCommand(CopySelected);
        CutSelectedCommand = new RelayCommand(CutSelected);
        PasteSelectedCommand = new AsyncRelayCommand(PasteSelected);
        ClearSelectedCommand = new RelayCommand(ClearSelected);
        ApplyTemplateToSelectedCommand = new AsyncRelayCommand<Services.Actions.ButtonTemplate>(ApplyTemplateToSelected);
        ApplyTemplateToPageCommand = new AsyncRelayCommand<Services.Actions.ButtonTemplate>(ApplyTemplateToPage);

        AddRotaryPageCommand = new RelayCommand(AddRotaryPageButton_Click);
        DeleteRotaryPageCommand = new RelayCommand(DeleteRotaryPageButton_Click);
        DuplicateRotaryPageCommand = new RelayCommand(DuplicateRotaryPageButton_Click);
        RotaryPageButtonCommand = new RelayCommand<int>(RotaryPageButton_Click);
        NextRotaryPageCommand = new RelayCommand(NextRotaryPage_Click);
        PreviousRotaryPageCommand = new RelayCommand(PreviousRotaryPage_Click);

        AddWheelModeCommand = new RelayCommand(() => LoupedeckController.AddWheelMode());
        DeleteWheelModeCommand = new RelayCommand(() => LoupedeckController.DeleteWheelMode());
        DuplicateWheelModeCommand = new RelayCommand(() => LoupedeckController.DuplicateWheelMode());
        NextWheelModeCommand = new RelayCommand(() => LoupedeckController.StepWheelMode(1));
        PreviousWheelModeCommand = new RelayCommand(() => LoupedeckController.StepWheelMode(-1));

        AddLeftRotaryPageCommand = new RelayCommand(() => AddRotaryPageForSide(RotarySide.Left));
        DeleteLeftRotaryPageCommand = new RelayCommand(() => DeleteRotaryPageForSide(RotarySide.Left));
        DuplicateLeftRotaryPageCommand = new RelayCommand(() => DuplicateRotaryPageForSide(RotarySide.Left));
        NextLeftRotaryPageCommand = new RelayCommand(() => PageRotaryForSide(RotarySide.Left, next: true));
        PreviousLeftRotaryPageCommand = new RelayCommand(() => PageRotaryForSide(RotarySide.Left, next: false));
        AddRightRotaryPageCommand = new RelayCommand(() => AddRotaryPageForSide(RotarySide.Right));
        DeleteRightRotaryPageCommand = new RelayCommand(() => DeleteRotaryPageForSide(RotarySide.Right));
        DuplicateRightRotaryPageCommand = new RelayCommand(() => DuplicateRotaryPageForSide(RotarySide.Right));
        NextRightRotaryPageCommand = new RelayCommand(() => PageRotaryForSide(RotarySide.Right, next: true));
        PreviousRightRotaryPageCommand = new RelayCommand(() => PageRotaryForSide(RotarySide.Right, next: false));

        EditStripCanvasCommand = new AsyncRelayCommand<RotarySide>(EditStripCanvas_Click);
        EditDialLabelCommand = new AsyncRelayCommand<int>(EditDialLabel_Click);
        CopyDialLabelCommand = new RelayCommand<int>(CopyDialLabel);
        CutDialLabelCommand = new RelayCommand<int>(dial =>
        {
            CopyDialLabel(dial);
            ClearDialLabel(dial);
        });
        PasteDialLabelCommand = new RelayCommand<int>(PasteDialLabel);
        ClearDialLabelCommand = new RelayCommand<int>(ClearDialLabel);
        EditWheelCanvasCommand = new AsyncRelayCommand(EditWheelCanvas_Click);

        AddTouchPageCommand = new RelayCommand(AddTouchPageButton_Click);
        DeleteTouchPageCommand = new RelayCommand(DeleteTouchPageButton_Click);
        DuplicateTouchPageCommand = new RelayCommand(DuplicateTouchPageButton_Click);
        TouchPageButtonCommand = new RelayCommand<int>(TouchPageButton_Click);
        NextTouchPageCommand = new RelayCommand(NextTouchPage_Click);
        PreviousTouchPageCommand = new RelayCommand(PreviousTouchPage_Click);

        SettingsMenuCommand = new AsyncRelayCommand(SettingsMenuButton_Click);
        MacroEditorMenuCommand = new AsyncRelayCommand(MacroEditorMenuButton_Click);
        ShowVirtualDeviceCommand = new RelayCommand(
            () => Views.VirtualDeviceWindow.ShowFor(ScopeKey, deviceService.Device, _modelName));
        ShowDesktopDeckCommand = new RelayCommand(() => Views.DesktopDeckWindow.ShowFor(_remoteDecks, _serial),
            () => _remoteDecks != null);
        ToggleDeviceStateCommand = new AsyncRelayCommand(LoupedeckController.ToggleDeviceState);

        NavigateFolderDepthCommand = new AsyncRelayCommand<int>(depth => LoupedeckController.PageManager.NavigateFolderDepth(depth));
        FolderBackCommand = new AsyncRelayCommand(() => LoupedeckController.PageManager.FolderBack());
        _config.PropertyChanged += OnConfigFolderPropertyChanged;
        _folders.StructureChanged += RefreshFolderBreadcrumbs;
        RefreshFolderBreadcrumbs();

        // Follow Light/Dark for the rendered device chrome (knob + LED/RGB buttons),
        // whose bitmaps bake in their colours and so can't react to DynamicResource.
        if (Avalonia.Application.Current is { } currentApp)
            currentApp.ActualThemeVariantChanged += OnThemeVariantChanged;
        LocalizationManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    /// <summary>
    /// Detaches the process-global event subscriptions this VM holds (theme variant,
    /// exclusive-mode) so an unplugged device's VM stops reacting and can be collected
    /// (issue #116 phase 3b). The power/app-switching subscriptions can't be undone
    /// (lambdas / no Stop API); they fire harmlessly against the now-closed device.
    /// </summary>
    public void Detach()
    {
        if (Avalonia.Application.Current is { } app)
            app.ActualThemeVariantChanged -= OnThemeVariantChanged;
        LocalizationManager.Instance.PropertyChanged -= OnLanguageChanged;
        _exclusiveMode.StateChanged -= OnExclusiveModeStateChanged;
        _wallpaperAnimation.LayerWallpaperChanged -= OnLayerWallpaperChanged;
        _workspaceActivation.ActiveProfileChanged -= OnActiveProfileChanged;
        _workspaceActivation.ActiveWorkspaceChanged -= OnActiveWorkspaceChanged;
        ProfileMenu.LinkChanged -= RefreshPanelProfileLinks;
        _companions.GroupsChanged -= OnCompanionGroupsChanged;
        _hostRegistry.HostAdded -= OnHostsChanged;
        _hostRegistry.HostRemoved -= OnHostsChanged;
        _config.PropertyChanged -= OnConfigFolderPropertyChanged;
        _folders.StructureChanged -= RefreshFolderBreadcrumbs;
        _clipboard.Changed -= OnClipboardChanged;
        _history.Changed -= OnHistoryChanged;
        _powerService.Suspending -= OnSystemSuspending;
        _powerService.Resuming -= OnSystemResuming;
        _displayState.DisplaysOff -= OnDisplaysOff;
        _displayState.DisplaysOn -= OnDisplaysOn;
        _displayState.ScreenSaverStarted -= OnDesktopScreenSaverStarted;
        _displayState.ScreenSaverStopped -= OnDesktopScreenSaverStopped;
        _sessionLock.Locked -= OnSessionLocked;
        _sessionLock.Unlocked -= OnSessionUnlocked;
    }

    // The power and display handlers hop to the UI thread because they touch
    // ObservableCollections (TouchButtons / SimpleButtons) that the UI binds to.

    private void OnSystemSuspending(object sender, EventArgs e) =>
        // Not ClearDeviceState: the off state is tagged as host-initiated so the
        // reconnect after wake switches the device back on even without a resume
        // event (issue #195).
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = LoupedeckController.HandleSystemSuspend());

    private void OnSystemResuming(object sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
            // Waits for the USB stack, re-establishes the serial link and re-pushes the
            // full state — restoring state alone wrote to a dead handle (issue #195).
            await LoupedeckController.HandleSystemResume());

    private void OnDisplaysOff(object sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = LoupedeckController.HandleDisplaysOff());

    private void OnDisplaysOn(object sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = LoupedeckController.HandleDisplaysOn());

    private void OnSessionLocked(object sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = LoupedeckController.HandleSessionLock(true));

    private void OnSessionUnlocked(object sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = LoupedeckController.HandleSessionLock(false));

    private void OnDesktopScreenSaverStarted(object sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = LoupedeckController.HandleDesktopScreenSaver(true));

    private void OnDesktopScreenSaverStopped(object sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = LoupedeckController.HandleDesktopScreenSaver(false));

    // ─────────────────────────── Custom folder breadcrumbs (issue #249) ───────────────────────────

    /// <summary>Jumps to a level of the breadcrumb path; 0 is the page, 1 the outermost folder.</summary>
    public IAsyncRelayCommand<int> NavigateFolderDepthCommand { get; }

    /// <summary>Closes the innermost open folder.</summary>
    public IAsyncRelayCommand FolderBackCommand { get; }

    /// <summary>The workspace followed by every open folder, shown in place of the touch pager while a folder is open.</summary>
    public ObservableCollection<FolderBreadcrumbViewModel> FolderBreadcrumbs { get; } = [];

    /// <summary>True while a custom folder is open on this device.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PastePageBackgroundCommand))]
    public partial bool IsFolderOpen { get; private set; }

    /// <summary>True while the open custom folder has more than one page, so one can be deleted (issue #603).</summary>
    [ObservableProperty]
    public partial bool HasFolderPages { get; private set; }

    /// <summary>True while the open folder is a companion's view of its master's folder (issue #673):
    /// its keys and pages are edited on the master.</summary>
    [ObservableProperty]
    public partial bool IsFolderReadOnly { get; private set; }

    [RelayCommand]
    private Task NextFolderPage()
    {
        EndExclusiveModeForPageChange();
        return LoupedeckController.PageManager.NextFolderPage();
    }

    [RelayCommand]
    private Task PreviousFolderPage()
    {
        EndExclusiveModeForPageChange();
        return LoupedeckController.PageManager.PreviousFolderPage();
    }

    [RelayCommand]
    private Task AddFolderPage() => EditFolderPages(static pages => pages.AddFolderPage());

    [RelayCommand]
    private Task DuplicateFolderPage() => EditFolderPages(static pages => pages.DuplicateFolderPage());

    [RelayCommand]
    private Task DeleteFolderPage() => EditFolderPages(static pages => pages.DeleteFolderPage());

    private async Task EditFolderPages(Func<IPageManager, Task> edit)
    {
        if (IsMirroredFolderOpen) return;
        EndExclusiveModeForPageChange();
        await edit(LoupedeckController.PageManager);
        LoupedeckController.SaveConfig();
    }

    /// <summary>
    /// Zoom of this device's view in the main window, 1 being 100 %. Not saved: every start
    /// begins at 100 %.
    /// </summary>
    [ObservableProperty]
    public partial double ViewZoom { get; set; } = 1.0;

    private void OnConfigFolderPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // "Name" is forwarded from the active workspace: the breadcrumb root shows it.
        if (e.PropertyName is nameof(LoupedeckConfig.FolderPath) or nameof(LoupedeckConfig.ActiveWorkspace) or nameof(Workspace.Name))
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshFolderBreadcrumbs);
        else if (e.PropertyName is nameof(LoupedeckConfig.FolderPageLabel))
            Avalonia.Threading.Dispatcher.UIThread.Post(() => HasFolderPages = _config.OpenFolder?.PageCount > 1);
    }

    private void RefreshFolderBreadcrumbs()
    {
        IReadOnlyList<CustomFolder> path = _config.FolderPath;

        FolderBreadcrumbs.Clear();
        FolderBreadcrumbs.Add(new FolderBreadcrumbViewModel(_config.ActiveWorkspace?.Name ?? string.Empty, 0, path.Count == 0));
        for (int i = 0; i < path.Count; i++)
            FolderBreadcrumbs.Add(new FolderBreadcrumbViewModel(path[i].Name, i + 1, i == path.Count - 1));

        IsFolderOpen = path.Count > 0;
        HasFolderPages = _config.OpenFolder?.PageCount > 1;
        IsFolderReadOnly = IsMirroredFolderOpen;
    }

    /// <summary>Badge text for the device switcher: "Master", "Companion" (marked while the group is
    /// stopped), or empty outside a group. A pause is shown under the selector instead, so toggling it
    /// does not resize the selector.</summary>
    public string CompanionRoleText
    {
        get
        {
            if (_companions.IsStopped(ScopeKey))
            {
                string stoppedRole = Loc.Tr(_companions.LeadsGroup(ScopeKey) ? "Companion_RoleMaster" : "Companion_RoleCompanion");
                return Loc.Tr("Companion_RoleStoppedFmt", stoppedRole);
            }

            return _companions.GetRole(ScopeKey) switch
            {
                Models.Companion.CompanionRole.Master => Loc.Tr("Companion_RoleMaster"),
                Models.Companion.CompanionRole.Companion => Loc.Tr("Companion_RoleCompanion"),
                _ => string.Empty
            };
        }
    }

    /// <summary>True on the master of a paused group. A paused companion says so in its
    /// "follows" hint already.</summary>
    public bool ShowsCompanionPausedHint => _companions.IsMaster(ScopeKey) && _companions.IsPaused(ScopeKey);

    public bool HasCompanionRole => CompanionRoleText.Length > 0;

    /// <summary>True while the device belongs to a running companion group, whose sync the main window
    /// can pause and resume (issue #675).</summary>
    public bool IsInCompanionGroup => _companions.GetRole(ScopeKey) != Models.Companion.CompanionRole.None;

    /// <summary>True while the device's companion group is paused.</summary>
    public bool IsCompanionSyncPaused => _companions.IsPaused(ScopeKey);

    public string CompanionSyncToggleTip =>
        Loc.Tr(IsCompanionSyncPaused ? "MainWindow_ResumeCompanionSync" : "MainWindow_PauseCompanionSync");

    /// <summary>Pauses the device's companion group, or resumes it when paused. Works from the master
    /// and from any of its companions.</summary>
    [RelayCommand]
    private void ToggleCompanionSyncPause()
    {
        string masterKey = _companions.IsMaster(ScopeKey) ? ScopeKey : _companions.GetMasterKey(ScopeKey);
        if (masterKey != null)
            _companions.SetPaused(masterKey, !_companions.IsPaused(masterKey));
    }

    private void OnCompanionGroupsChanged() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(CompanionRoleText));
            OnPropertyChanged(nameof(HasCompanionRole));
            OnPropertyChanged(nameof(IsInCompanionGroup));
            OnPropertyChanged(nameof(IsCompanionSyncPaused));
            OnPropertyChanged(nameof(CompanionSyncToggleTip));
            OnPropertyChanged(nameof(ShowsCompanionPausedHint));
        });

    private void OnThemeVariantChanged(object sender, EventArgs e)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // The knob bitmap self-heals to the new theme on next read; nudge the binding.
            OnPropertyChanged(nameof(RotaryKnobImage));
            OnPropertyChanged(nameof(CtWheelImage));
            // LED/RGB button bodies are baked bitmaps — re-render them for the new theme.
            LoupedeckController.RefreshRenderedButtonChrome();
        });
    }

    // The CT's Undo and Save keys print a translated word into their baked bitmaps.
    private void OnLanguageChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(LoupedeckController.RefreshRenderedButtonChrome);

    private void OnExclusiveModeStateChanged()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            IsExclusiveModeActive = _exclusiveMode.IsActive;
            ExclusiveModeTitle = _exclusiveMode.Current?.Title ?? string.Empty;
        });
    }

    private void AddRotaryPageButton_Click()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            LoupedeckController.PageManager.AddRotaryButtonPage();
            LoupedeckController.SaveConfig();
        });
    }

    private void DeleteRotaryPageButton_Click()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            LoupedeckController.PageManager.DeleteRotaryButtonPage();
            LoupedeckController.SaveConfig();
        });
    }

    private void DuplicateRotaryPageButton_Click()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            LoupedeckController.PageManager.DuplicateRotaryButtonPage();
            LoupedeckController.SaveConfig();
        });
    }

    private void RotaryPageButton_Click(int page)
    {
        LoupedeckController.AnimateGotoRotaryPage(page - 1);
    }

    private void NextRotaryPage_Click()
    {
        LoupedeckController.AnimateNextRotaryPage();
    }

    private void PreviousRotaryPage_Click()
    {
        LoupedeckController.AnimatePreviousRotaryPage();
    }

    private void AddRotaryPageForSide(RotarySide side)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            LoupedeckController.PageManager.AddRotaryButtonPage(side);
            LoupedeckController.SaveConfig();
        });
    }

    private void DeleteRotaryPageForSide(RotarySide side)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            LoupedeckController.PageManager.DeleteRotaryButtonPage(side);
            LoupedeckController.SaveConfig();
        });
    }

    private void DuplicateRotaryPageForSide(RotarySide side)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            IPageManager pages = LoupedeckController.PageManager;
            pages.DuplicateRotaryButtonPage(side, pages.GetCurrentRotaryPageIndex(side));
            LoupedeckController.SaveConfig();
        });
    }

    private void PageRotaryForSide(RotarySide side, bool next)
    {
        LoupedeckController.AnimateRotaryPageForSide(side, next);
    }

    private void AddTouchPageButton_Click()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            LoupedeckController.PageManager.AddTouchButtonPage();
            LoupedeckController.SaveConfig();
        });
    }

    private void DeleteTouchPageButton_Click()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            LoupedeckController.PageManager.DeleteTouchButtonPage();
            LoupedeckController.SaveConfig();
        });
    }

    private void DuplicateTouchPageButton_Click()
    {
        EndExclusiveModeForPageChange();
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            IPageManager pages = LoupedeckController.PageManager;
            await pages.DuplicateTouchButtonPage(pages.CurrentTouchPageIndex);
            LoupedeckController.SaveConfig();
        });
    }

    private void TouchPageButton_Click(int page)
    {
        EndExclusiveModeForPageChange();
        LoupedeckController.AnimateGotoTouchPage(page - 1);
    }

    private void NextTouchPage_Click()
    {
        EndExclusiveModeForPageChange();
        LoupedeckController.AnimateNextTouchPage();
    }

    private void PreviousTouchPage_Click()
    {
        EndExclusiveModeForPageChange();
        LoupedeckController.AnimatePreviousTouchPage();
    }

    /// <summary>
    /// Ends exclusive mode before a page change made in the window. Otherwise the page changed
    /// unseen behind the takeover, while a page button on the device usually ends it, because
    /// the provider holds the device's buttons.
    /// </summary>
    private void EndExclusiveModeForPageChange()
    {
        if (_exclusiveMode.Current is { } provider)
            _exclusiveMode.Exit(provider);
    }

    private async Task RotaryButton_Click(RotaryButton button)
    {
        // The CT wheel is edited in one place, its look, gestures and dial settings together
        // (issue #761).
        if (IsEditableWheel(button))
        {
            await EditWheelCanvas_Click();
            return;
        }

        await _dialogService.ShowDialogAsync<RotaryButtonSettingsViewModel, DialogResult>(vm =>
        {
            vm.HasSideStrips = LoupedeckController.HasSideStrips;
            ConfigureDialStrip(vm, button);
            vm.Initialize(button);
        });

        LoupedeckController.SaveConfig();

        // Refresh the side strip (or the CT wheel screen) so a command change on this dial
        // (e.g. assigning an audio command) updates its label immediately.
        await RefreshRotarySide(button);
    }

    /// <summary>
    /// True when <paramref name="dial"/> is the CT wheel showing right now, which the wheel editor
    /// opens on. Any other dial goes to the dial editor.
    /// </summary>
    public bool IsEditableWheel(RotaryButton dial) =>
        dial != null
        && ReferenceEquals(dial, LoupedeckController.Config.CurrentWheelHost?.Wheel)
        && LoupedeckController.WheelScreenSize > 0;

    /// <summary>
    /// Tells the dial editor about the side strip next to <paramref name="dial"/>: its page (whose
    /// mode decides what the editor offers), the size of the dial's segment for the preview, and how
    /// to redraw the strip and open its editor. A dial without a strip segment is left alone.
    /// </summary>
    private void ConfigureDialStrip(RotaryButtonSettingsViewModel vm, RotaryButton dial)
    {
        if (!LoupedeckController.HasSideStrips) return;

        IPageManager pageManager = LoupedeckController.PageManager;
        foreach (RotarySide side in new[] { RotarySide.Left, RotarySide.Right })
        {
            RotaryButtonPage page = pageManager.GetCurrentRotaryPage(side);
            if (page?.RotaryButtons?.Contains(dial) != true) continue;

            int count = Math.Max(1, page.RotaryButtons.Count);
            vm.ConfigureStrip(page, side, _geometry.StripWidth, _geometry.PanelHeight / count,
                () => LoupedeckController.RefreshSideStrip(side),
                () => EditStripCanvas_Click(side));
            return;
        }
    }

    private async Task SimpleButton_Click(SimpleButton button)
    {
        await _dialogService.ShowDialogAsync<SimpleButtonSettingsViewModel, DialogResult>(vm => vm.Initialize(button));

        LoupedeckController.SaveConfig();
    }

    private async Task TouchButton_Click(TouchButton button)
    {
        if (button == null || button.IsFolderNavTile || IsMirroredFolderKey(button)) return;

        // A key under a Live S dial label is edited on the part beside the label, as it is drawn,
        // with its icons and pictures sized against the whole key (issue #708).
        int surfaceWidth = LayerSurfaceWidth(button);
        await _dialogService.ShowDialogAsync<TouchButtonSettingsViewModel, DialogResult>(vm =>
        {
            if (surfaceWidth != _geometry.KeySize)
                vm.SetCanvasSize(surfaceWidth, _geometry.KeySize, fitWidth: _geometry.KeySize);
            vm.Initialize(button);
        });

        LoupedeckController.SaveConfig();
        _dynamicTextManager.Rescan();
        _buttonAnimationManager.Rescan();
    }

    /// <summary>The dial of the current rotary page whose label is <paramref name="dial"/>, or null.</summary>
    private RotaryButton DialOfLabel(int dial) =>
        LoupedeckController.SupportsDialLabels
            ? LoupedeckController.Config.CurrentRotaryButtonPage?.RotaryButtons.ElementAtOrDefault(dial)
            : null;

    /// <summary>True when dial <paramref name="dial"/> has a label to copy, cut or clear.</summary>
    public bool HasDialLabel(int dial) => DialOfLabel(dial)?.DialLabel != null;

    /// <summary>True when the clipboard holds a dial label.</summary>
    public bool CanPasteDialLabel(int dial) => DialOfLabel(dial) != null && _clipboard.CanPasteInto(ButtonKind.DialLabel);

    private void CopyDialLabel(int dial)
    {
        if (DialOfLabel(dial)?.DialLabel is { } label)
            _clipboard.Copy(label, ButtonKind.DialLabel);
    }

    private void PasteDialLabel(int dial)
    {
        RotaryButton rotary = DialOfLabel(dial);
        if (rotary == null || !_clipboard.CanPasteInto(ButtonKind.DialLabel)) return;

        // Pasting onto a dial without a label gives it one.
        rotary.DialLabel ??= new TouchButton(RotaryButton.DialLabelCanvasIndex);
        _clipboard.PasteInto(rotary.DialLabel);
        LoupedeckController.SaveConfig();
        LoupedeckController.RepaintDialLabelKeys();
    }

    private void ClearDialLabel(int dial)
    {
        RotaryButton rotary = DialOfLabel(dial);
        if (rotary?.DialLabel == null) return;

        rotary.DialLabel = null;
        LoupedeckController.SaveConfig();
        LoupedeckController.RepaintDialLabelKeys();
    }

    /// <summary>Width of the surface <paramref name="key"/>'s layers are laid out on: the key, or the
    /// part beside a dial label that keeps the key clear.</summary>
    private int LayerSurfaceWidth(TouchButton key) =>
        DialLabelGeometry.LayerSurfaceWidth(LoupedeckController.Config, key, _geometry.KeySize);

    /// <summary>
    /// Opens the layer editor on the label of dial <paramref name="dial"/> on the current rotary page
    /// (Live S). A label is created for the editor and dropped again when it is closed without an
    /// edit, so opening and closing leaves the config as it was.
    /// </summary>
    private async Task EditDialLabel_Click(int dial)
    {
        if (!LoupedeckController.SupportsDialLabels) return;

        RotaryButton rotary = LoupedeckController.Config.CurrentRotaryButtonPage?.RotaryButtons
            .ElementAtOrDefault(dial);
        if (rotary == null) return;

        int keySize = _geometry.KeySize;
        bool created = false;
        if (rotary.DialLabel == null)
        {
            var label = new TouchButton(RotaryButton.DialLabelCanvasIndex);
            label.BackgroundEnabled = true;
            label.BackColor = Avalonia.Media.Colors.Black;
            rotary.DialLabel = label;
            created = true;
        }

        // Renders the label and wires its edits, so the device follows the editor live.
        LoupedeckController.RepaintDialLabelKeys();

        TouchButtonSettingsViewModel editor = null;
        await _dialogService.ShowDialogAsync<TouchButtonSettingsViewModel, DialogResult>(vm =>
        {
            editor = vm;
            vm.SetCanvasSize(DialLabelGeometry.Width(keySize), keySize);
            vm.ConfigureDialLabel(dial, LoupedeckController.KeyUnderDialLabel(dial));
            vm.Initialize(rotary.DialLabel);
        });

        if (created && editor is { HasEdits: false })
            rotary.DialLabel = null;

        LoupedeckController.SaveConfig();
        LoupedeckController.RepaintDialLabelKeys();
    }

    private LoupedeckButton _selectedButton;

    /// <summary>
    /// Single-click selection in the device layout view. Highlights exactly one button at a
    /// time (the layout shows the selection as a border); selecting a new button clears the
    /// previous one. UI-only, not persisted.
    /// </summary>
    public void SelectButton(LoupedeckButton button)
    {
        if (ReferenceEquals(_selectedButton, button)) return;

        if (_selectedButton != null)
            _selectedButton.IsSelected = false;

        _selectedButton = button;

        if (button != null)
            button.IsSelected = true;
    }

    /// <summary>Longest parameter text a tooltip segment shows before it is cut with an ellipsis.</summary>
    private const int TooltipParameterMaxLength = 80;

    /// <summary>
    /// Tooltip text for a device button in the layout view (issue #306): the display names of the
    /// assigned command chain, joined with arrows, each followed by its parameter values (issue
    /// #685), e.g. "Key Combination (Ctrl+Shift+T)". Unknown and shell segments show their raw text.
    /// Null when nothing is assigned, so no tooltip opens.
    /// </summary>
    public string DescribeCommand(CommandBinding command)
    {
        List<string> names = [];
        foreach (CommandCall segment in command ?? CommandBinding.Empty)
        {
            CommandInfo info = _commandRegistry.Get(segment.Name)?.Info;
            if (string.IsNullOrWhiteSpace(info?.DisplayName))
            {
                names.Add(Shorten(segment.ToLegacyString()));
                continue;
            }

            string name = LocalizationManager.Instance.TrText(info.DisplayName, info.OwnerPluginId);
            string parameters = DescribeParameters(segment, info);
            names.Add(parameters.Length == 0 ? name : $"{name} ({parameters})");
        }

        return names.Count == 0 ? null : string.Join(" → ", names);
    }

    /// <summary>
    /// Tooltip text for a dial in the layout view (issue #685): one line per assigned gesture
    /// (rotate left, rotate right, press). Null when no gesture is assigned.
    /// </summary>
    public string DescribeRotary(RotaryButton dial)
    {
        List<string> lines = [];
        foreach (RotaryAction action in RotaryButtonExtensions.Gestures)
        {
            string text = DescribeCommand(dial.GetCommand(action));
            if (text != null)
                lines.Add($"{action.DisplayName()}: {text}");
        }

        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    /// <summary>The non-empty parameter values of one segment, comma-separated and shortened. Key
    /// values read as the platform names its keys, as in the editor.</summary>
    private static string DescribeParameters(CommandCall segment, CommandInfo info)
    {
        string[] values = segment.GetParameters(info);
        List<string> shown = [];
        for (int i = 0; i < values.Length; i++)
        {
            string value = values[i];
            if (string.IsNullOrWhiteSpace(value))
                continue;

            string picker = i < info.Parameters.Count ? info.Parameters[i].Picker : null;
            shown.Add(ParameterPicker.IsKeyCapture(picker) ? KeyComboFormatter.ForDisplay(value) : value);
        }

        return Shorten(string.Join(", ", shown));
    }

    /// <summary>Keeps a tooltip value on one line and within <see cref="TooltipParameterMaxLength"/>.</summary>
    private static string Shorten(string text)
    {
        text = text.Trim().ReplaceLineEndings(" ↵ ");
        return text.Length <= TooltipParameterMaxLength
            ? text
            : string.Concat(text.AsSpan(0, TooltipParameterMaxLength).TrimEnd(), "…");
    }

    // ─────────────────────────── Copy / cut / paste / clear (issue #166) ───────────────────────────

    /// <summary>Classifies the selected element for clipboard compatibility. A side-strip touch
    /// button (slot 12/13 on a device with side displays) is <see cref="ButtonKind.SideDisplay"/>,
    /// not <see cref="ButtonKind.Touch"/> — its content lives on the rotary page's strip canvas.</summary>
    private ButtonKind? Classify(LoupedeckButton button)
    {
        switch (button)
        {
            // The automatic Back tile of a custom folder (issue #249) is not user content: it cannot
            // be copied, pasted over, cleared, dragged or dropped onto.
            case TouchButton { IsFolderNavTile: true }:
                return null;
            // A companion shows its master's folder content, which is edited on the master (issue #673).
            case TouchButton touch when IsMirroredFolderKey(touch):
                return null;
            case TouchButton touch when IsSideStripButton(touch):
                return ButtonKind.SideDisplay;
            case TouchButton:
                return ButtonKind.Touch;
            case SimpleButton:
                return ButtonKind.Simple;
            case RotaryButton:
                return ButtonKind.Rotary;
            default:
                return null;
        }
    }

    /// <summary>True for a key of the folder open on this companion, whose content is its master's.</summary>
    private bool IsMirroredFolderKey(TouchButton button)
        => IsMirroredFolderOpen && _config.OpenFolder.Pages().Any(p => p.TouchButtons.Contains(button));

    /// <summary>True while this device is a companion showing one of its master's custom folders (issue
    /// #673). The folder's keys and pages are then edited on the master only.</summary>
    private bool IsMirroredFolderOpen => _config.OpenFolder is { IsMirror: true };

    private bool IsSideStripButton(TouchButton button)
        => LoupedeckController.HasSideStrips &&
           (button.Index == LeftSideIndex || button.Index == RightSideIndex);

    private static RotarySide SideOf(TouchButton stripButton)
        => stripButton.Index == RightSideIndex ? RotarySide.Right : RotarySide.Left;

    /// <summary>The strip canvas (a 60×270 <see cref="TouchButton"/>) that backs the side display
    /// on <paramref name="side"/>, created lazily like the strip editor does.</summary>
    private TouchButton EnsureStripCanvas(RotarySide side, out RotaryButtonPage page)
    {
        page = LoupedeckController.PageManager.GetCurrentRotaryPage(side);
        if (page == null) return null;
        page.StripCanvas ??= new TouchButton(side == RotarySide.Left ? LeftSideIndex : RightSideIndex);
        return page.StripCanvas;
    }

    /// <summary>
    /// The rotary page whose side strip <paramref name="target"/> shows, or null when it is no side
    /// strip. The strip's mode belongs to that page.
    /// </summary>
    public RotaryButtonPage StripPageOf(LoupedeckButton target)
        => Classify(target) == ButtonKind.SideDisplay
            ? LoupedeckController.PageManager.GetCurrentRotaryPage(SideOf((TouchButton)target))
            : null;

    /// <summary>The plugin side-strip providers a strip can be handed to.</summary>
    public IReadOnlyList<ISideStripProvider> StripProviders => _sideStripRegistry?.Providers ?? [];

    /// <summary>
    /// Switches the side strip <paramref name="target"/> to <paramref name="mode"/>, as the strip
    /// editor's mode picker does. <paramref name="pluginId"/> picks the provider for
    /// <see cref="StripMode.PluginOverride"/>; null keeps the one bound before.
    /// </summary>
    public async Task SetStripModeAsync(LoupedeckButton target, StripMode mode, string pluginId = null)
    {
        RotaryButtonPage page = StripPageOf(target);
        if (page == null) return;

        RotarySide side = SideOf((TouchButton)target);
        if (mode == StripMode.PluginOverride && pluginId != null)
            page.StripPluginId = pluginId;

        // Tap zones draw the strip canvas, so it exists before the mode shows it, as in the editor.
        if (mode == StripMode.FreeDraw && EnsureStripCanvas(side, out _) != null)
            LoupedeckController.RegisterStripCanvas(page);

        page.StripMode = mode;
        LoupedeckController.SaveConfig();
        await LoupedeckController.RefreshSideStrip(side);
    }

    public bool CanCopySelected()
        => Classify(_selectedButton) != null &&
           !(_selectedButton is TouchButton touch && CopiesMirroredFolder(CommandsOf(touch)));

    public bool CanPasteSelected()
    {
        ButtonKind? kind = Classify(_selectedButton);
        return kind != null && _clipboard.CanPasteInto(kind.Value);
    }

    public bool CanClearSelected() => HasContent(_selectedButton);

    /// <summary>True when the element currently holds user configuration (for a side display, its
    /// strip canvas). Used to gate Clear and to disallow picking up an empty button in drag &amp;
    /// drop.</summary>
    private bool HasContent(LoupedeckButton button)
    {
        ButtonKind? kind = Classify(button);
        if (kind == null) return false;

        if (kind == ButtonKind.SideDisplay)
        {
            RotaryButtonPage page = LoupedeckController.PageManager.GetCurrentRotaryPage(SideOf((TouchButton)button));
            return page?.StripCanvas != null && !_clipboard.IsEmpty(page.StripCanvas);
        }

        return !_clipboard.IsEmpty(button);
    }

    private void CopySelected()
    {
        if (!CanCopySelected()) return;

        LoupedeckButton button = _selectedButton;
        ButtonKind? kind = Classify(button);
        if (kind == null) return;

        if (kind == ButtonKind.SideDisplay)
        {
            TouchButton canvas = EnsureStripCanvas(SideOf((TouchButton)button), out _);
            if (canvas == null) return;
            _clipboard.Copy(canvas, ButtonKind.SideDisplay);
            return;
        }

        _clipboard.Copy(button, kind.Value, button is TouchButton touch ? CaptureLinkedFolders(CommandsOf(touch)) : null);
    }

    private static IEnumerable<CommandBinding> CommandsOf(TouchButton button)
        => (button?.States ?? []).Select(static s => s?.Command).Append(button?.Command);

    /// <summary>
    /// Snapshots of the folders the <paramref name="commands"/> open, so a paste on a workspace or
    /// device without them can recreate them (issue #535). A folder below another linked one travels
    /// inside that one's snapshot.
    /// </summary>
    private List<string> CaptureLinkedFolders(IEnumerable<CommandBinding> commands)
    {
        Workspace workspace = _config.ActiveWorkspace;
        List<Models.CustomFolder> linked = [.. commands
            .SelectMany(Services.Folders.FolderCommand.ReferencedFolders)
            .Distinct()
            .Select(id => Services.Folders.FolderTree.Find(workspace, id))
            .Where(static f => f != null)];

        return [.. linked
            .Where(f => !linked.Any(other => !ReferenceEquals(other, f) && Services.Folders.FolderTree.IsSelfOrDescendant(other, f)))
            .Select(Services.Folders.FolderSnapshot.Capture)];
    }

    /// <summary>
    /// Recreates the copied button's folders this workspace does not have, and returns old → new
    /// folder ids for the pasted button (issue #535). A folder the workspace already has stays
    /// linked as it is. A companion's tree mirrors its master's, so nothing is created there.
    /// </summary>
    private Dictionary<Guid, Guid> PasteLinkedFolders()
    {
        Workspace workspace = _config.ActiveWorkspace;
        Dictionary<Guid, Guid> map = [];
        if (workspace == null || _clipboard.LinkedFolders.Count == 0) return map;

        bool IsFolderHere(Guid id) => Services.Folders.FolderTree.Find(workspace, id) != null;

        foreach (KeyValuePair<Guid, Guid> pasted in _clipboard.PastedFolders(workspace.Id))
            if (IsFolderHere(pasted.Value))
                map[pasted.Key] = pasted.Value;

        if (_config.CompanionLink != null) return map;

        bool created = false;
        foreach (string snapshot in _clipboard.LinkedFolders)
        {
            Guid rootId = Services.Folders.FolderSnapshot.RootId(snapshot);
            if (rootId == Guid.Empty || map.ContainsKey(rootId) || IsFolderHere(rootId)) continue;

            if (_folders.Paste(null, snapshot, out IReadOnlyDictionary<Guid, Guid> ids) == null) continue;

            foreach (KeyValuePair<Guid, Guid> id in ids)
                if (IsFolderHere(id.Value))
                    map[id.Key] = id.Value;
            created = true;
        }

        if (created)
            _clipboard.RememberPastedFolders(workspace.Id, map);

        return map;
    }

    /// <summary>Puts the current page of <paramref name="slot"/> on the clipboard (issue #621).</summary>
    [RelayCommand(CanExecute = nameof(CanCopyPage))]
    private void CopyPage(PageSlot slot)
    {
        if (!CanCopyPage(slot)) return;

        IPageManager pages = LoupedeckController.PageManager;
        switch (slot)
        {
            case PageSlot.Touch:
                TouchButtonPage page = pages.CurrentTouchButtonPage;
                if (page == null) return;
                _clipboard.CopyPage(page, ButtonKind.TouchPage, CaptureLinkedFolders(TouchPageCommands(page)));
                break;
            case PageSlot.Rotary:
                _clipboard.CopyPage(pages.GetCurrentRotaryPage(RotarySide.Both), ButtonKind.RotaryPage);
                break;
            case PageSlot.LeftRotary:
            case PageSlot.RightRotary:
                _clipboard.CopyPage(pages.GetCurrentRotaryPage(SideOf(slot)), ButtonKind.SideRotaryPage);
                break;
            // A wheel page is the wheel's dial, copied like a right-click on the wheel does (issue #759).
            case PageSlot.Wheel:
                _clipboard.Copy(_config.CurrentWheelHost?.Wheel, ButtonKind.Rotary);
                break;
        }
    }

    /// <summary>A touch page that opens a folder cannot be copied on a companion, see <see cref="CopiesMirroredFolder"/>.</summary>
    private bool CanCopyPage(PageSlot slot)
        => slot != PageSlot.Touch || !CopiesMirroredFolder(TouchPageCommands(LoupedeckController.PageManager.CurrentTouchButtonPage));

    private static IEnumerable<CommandBinding> TouchPageCommands(TouchButtonPage page)
        => page == null
            ? []
            : page.TouchButtons.SelectMany(CommandsOf)
                .Append(page.TouchButtonWrap?.PreCommands)
                .Append(page.TouchButtonWrap?.PostCommands);

    /// <summary>
    /// True on a companion when <paramref name="commands"/> open a custom folder. A companion's folders
    /// show their master's content, which is never stored with the companion, so a copy made here would
    /// carry the folders empty (issue #673). They are copied on the master instead.
    /// </summary>
    private bool CopiesMirroredFolder(IEnumerable<CommandBinding> commands)
        => _config.CompanionLink != null && commands.SelectMany(Services.Folders.FolderCommand.ReferencedFolders).Any();

    private bool CanPastePage(PageSlot slot) => !(slot == PageSlot.Touch && IsMirroredFolderOpen)
        && !(slot == PageSlot.Wheel && _config.CurrentWheelHost?.Wheel == null)
        && _clipboard.CanPasteInto(slot switch
    {
        PageSlot.Touch => ButtonKind.TouchPage,
        PageSlot.Rotary => ButtonKind.RotaryPage,
        PageSlot.Wheel => ButtonKind.Rotary,
        _ => ButtonKind.SideRotaryPage
    });

    /// <summary>
    /// Overwrites the current page of <paramref name="slot"/> with the copied page, asking first
    /// when that page is not empty, like a paste onto a button (issue #644).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPastePage))]
    private async Task PastePage(PageSlot slot)
    {
        if (!CanPastePage(slot)) return;

        IPageManager pages = LoupedeckController.PageManager;
        bool empty = slot switch
        {
            PageSlot.Touch => ButtonSnapshot.IsEmpty(pages.CurrentTouchButtonPage),
            PageSlot.Wheel => _clipboard.IsEmpty(_config.CurrentWheelHost?.Wheel),
            _ => ButtonSnapshot.IsEmpty(pages.GetCurrentRotaryPage(RotarySideOf(slot)))
        };
        if (!empty && !await ConfirmOverwritePage()) return;

        await PastePage(slot, replace: true);

        // The selected button belonged to the page that was just replaced.
        SelectButton(null);
    }

    /// <summary>Inserts the copied page after the current page of <paramref name="slot"/> (issue #621).</summary>
    [RelayCommand(CanExecute = nameof(CanPastePage))]
    private Task PastePageAsNew(PageSlot slot) => CanPastePage(slot) ? PastePage(slot, replace: false) : Task.CompletedTask;

    private async Task PastePage(PageSlot slot, bool replace)
    {
        // Before the paste, so the pasted commands and plugin layers resolve right away.
        await _pastePlugins.EnableRequiredAsync(_clipboard.Snapshots);

        IPageManager pages = LoupedeckController.PageManager;
        if (slot == PageSlot.Wheel)
        {
            if (replace)
                _clipboard.PasteInto(_config.CurrentWheelHost?.Wheel);
            else
                LoupedeckController.AddWheelMode(_clipboard.Snapshots.FirstOrDefault());

            LoupedeckController.SaveConfig();
            await LoupedeckController.RefreshWheel();
            return;
        }

        if (slot == PageSlot.Touch)
        {
            EndExclusiveModeForPageChange();
            string json = _clipboard.PageJson(PasteLinkedFolders());
            if (replace)
                await pages.ReplaceTouchButtonPage(json);
            else
                await pages.PasteTouchButtonPage(json);
        }
        else if (replace)
        {
            pages.ReplaceRotaryButtonPage(RotarySideOf(slot), _clipboard.PageJson());
        }
        else
        {
            pages.PasteRotaryButtonPage(RotarySideOf(slot), _clipboard.PageJson());
        }

        // A page from another workspace can link folders this one does not have; those links
        // would navigate nowhere.
        Services.Folders.FolderReferenceCleaner.CleanDangling(_config.ActiveWorkspace);
        LoupedeckController.SaveConfig();
    }

    private static RotarySide RotarySideOf(PageSlot slot) => slot == PageSlot.Rotary ? RotarySide.Both : SideOf(slot);

    private async Task<bool> ConfirmOverwritePage()
    {
        DialogResult result = await _dialogService.ShowDialogAsync<ConfirmDialogViewModel, DialogResult>(vm =>
            vm.Configure(
                Loc.Tr("Confirm_OverwritePageMessage"),
                title: Loc.Tr("Confirm_OverwriteButtonTitle"),
                confirmText: Loc.Tr("Confirm_Overwrite"),
                cancelText: Loc.Tr("Confirm_Cancel")));
        return result.IsConfirmed;
    }

    private static RotarySide SideOf(PageSlot slot) => slot == PageSlot.RightRotary ? RotarySide.Right : RotarySide.Left;

    /// <summary>
    /// Puts the background of the current touch page or CT wheel mode on the clipboard (issues
    /// #663, #758). A page that shows an earlier page's background copies that one, because that
    /// is what the user sees.
    /// </summary>
    [RelayCommand]
    private void CopyPageBackground(PageSlot slot)
    {
        if (slot == PageSlot.Wheel)
            _clipboard.CopyWheelBackground(_config.CurrentWheelHost?.Wheel);
        else if (slot == PageSlot.Touch)
            _clipboard.CopyPageBackground(BitmapHelper.ResolveWallpaperSourcePage(_config));
    }

    private bool CanPastePageBackground(PageSlot slot)
        => _clipboard.CanPasteInto(ButtonKind.PageBackground) && slot switch
        {
            PageSlot.Touch => !IsFolderOpen,
            PageSlot.Wheel => true,
            _ => false
        };

    /// <summary>
    /// Replaces the background of the current touch page or CT wheel mode with the copied one,
    /// asking first when it has a background of its own (issues #663, #758). The keys and the
    /// wheel's controls stay as they are.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPastePageBackground))]
    private async Task PastePageBackground(PageSlot slot)
    {
        if (!CanPastePageBackground(slot)) return;

        if (slot == PageSlot.Wheel)
        {
            RotaryButton wheel = _config.CurrentWheelHost?.Wheel;
            if (wheel == null) return;
            if (wheel.WheelBackground.HasStill && !await ConfirmOverwriteBackground()) return;

            _clipboard.PasteBackgroundInto(wheel);
            LoupedeckController.SaveConfig();
            return;
        }

        TouchButtonPage page = LoupedeckController.PageManager.CurrentTouchButtonPage;
        if (page == null) return;
        if (page.HasOwnBackground() && !await ConfirmOverwriteBackground()) return;

        _clipboard.PasteBackgroundInto(page);
        LoupedeckController.SaveConfig();
    }

    private async Task<bool> ConfirmOverwriteBackground()
    {
        DialogResult result = await _dialogService.ShowDialogAsync<ConfirmDialogViewModel, DialogResult>(vm =>
            vm.Configure(
                Loc.Tr("Confirm_OverwriteBackgroundMessage"),
                title: Loc.Tr("Confirm_OverwriteButtonTitle"),
                confirmText: Loc.Tr("Confirm_Overwrite"),
                cancelText: Loc.Tr("Confirm_Cancel")));
        return result.IsConfirmed;
    }

    private void OnClipboardChanged()
    {
        PastePageCommand.NotifyCanExecuteChanged();
        PastePageAsNewCommand.NotifyCanExecuteChanged();
        PastePageBackgroundCommand.NotifyCanExecuteChanged();
    }

    private readonly Services.History.IWorkspaceHistoryService _history;

    /// <summary>Undoes the last edit made in the main window (issue #622).</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task Undo()
    {
        EndExclusiveModeForPageChange();
        await _history.Undo();
    }

    private bool CanUndo() => _history.CanUndo;

    /// <summary>Redoes the last undone edit in the main window (issue #622).</summary>
    [RelayCommand(CanExecute = nameof(CanRedo))]
    private async Task Redo()
    {
        EndExclusiveModeForPageChange();
        await _history.Redo();
    }

    private bool CanRedo() => _history.CanRedo;

    // Raised from the save path, which runs on the UI thread.
    private void OnHistoryChanged()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    private void CutSelected()
    {
        // Without a copy a cut would only clear the button.
        if (!CanClearSelected() || !CanCopySelected()) return;
        CopySelected();
        ClearSelected();
    }

    private async Task PasteSelected()
    {
        LoupedeckButton button = _selectedButton;
        ButtonKind? kind = Classify(button);
        if (kind == null || !_clipboard.CanPasteInto(kind.Value)) return;

        if (kind == ButtonKind.SideDisplay)
        {
            TouchButton canvas = EnsureStripCanvas(SideOf((TouchButton)button), out RotaryButtonPage page);
            if (canvas == null) return;
            if (!_clipboard.IsEmpty(canvas) && !await ConfirmOverwrite()) return;
            await _pastePlugins.EnableRequiredAsync(_clipboard.Snapshots);

            // Wired first, so the paste's own ItemChanged repaints the strip.
            LoupedeckController.RegisterStripCanvas(page);
            _clipboard.PasteInto(canvas);
            LoupedeckController.SaveConfig();
            return;
        }

        // A folder key asks whether the copy goes into its folder instead (issue #682).
        if (kind == ButtonKind.Touch && FolderDropTarget(button) is { } folder)
        {
            CopyIntoFolderChoice choice = await AskCopyIntoFolderChoice(folder, "FolderPaste_Into");
            if (choice == CopyIntoFolderChoice.Cancel) return;
            if (choice == CopyIntoFolderChoice.IntoFolder)
            {
                await PasteIntoFolder(folder);
                return;
            }
        }
        else if (!_clipboard.IsEmpty(button) && !await ConfirmOverwrite())
        {
            return;
        }

        // Before the paste, so the pasted commands and plugin layers resolve right away.
        await _pastePlugins.EnableRequiredAsync(_clipboard.Snapshots);

        _clipboard.PasteInto(button, button is TouchButton ? PasteLinkedFolders() : null);

        // A pasted folder link can come from another layout: drop links this layout may not hold
        // (the open folder, one it was opened from, or a folder this workspace does not have).
        if (button is StatefulButton stateful)
        {
            Services.Folders.FolderReferenceCleaner.CleanButton(stateful, id => !_folders.CanLink(id));

            // The snapshot carries the state that was active when it was copied; a command that
            // reports per-button states knows which one is right now.
            _buttonStates?.RefreshState(stateful);
        }

        switch (kind)
        {
            case ButtonKind.Touch:
                PostTouchChange();
                break;
            case ButtonKind.Simple:
                LoupedeckController.SaveConfig();
                break;
            case ButtonKind.Rotary:
                LoupedeckController.SaveConfig();
                await RefreshRotarySide((RotaryButton)button);
                break;
        }
    }

    private void ClearSelected()
    {
        // Del reaches here with any key selected; an empty one has nothing to clear or save.
        if (!CanClearSelected()) return;

        LoupedeckButton button = _selectedButton;
        ButtonKind? kind = Classify(button);
        if (kind == null) return;

        switch (kind)
        {
            case ButtonKind.Touch:
                ButtonContentReset.ClearTouchContent((TouchButton)button);
                PostTouchChange();
                break;

            case ButtonKind.Simple:
                ButtonContentReset.ClearSimpleContent((SimpleButton)button);
                LoupedeckController.SaveConfig();
                break;

            case ButtonKind.Rotary:
                ButtonContentReset.ClearRotaryContent((RotaryButton)button);
                LoupedeckController.SaveConfig();
                _ = RefreshRotarySide((RotaryButton)button);
                break;

            case ButtonKind.SideDisplay:
                RotarySide side = SideOf((TouchButton)button);
                TouchButton canvas = EnsureStripCanvas(side, out RotaryButtonPage page);
                if (canvas == null) return;
                // Wired first, so clearing the canvas repaints the strip through its ItemChanged.
                LoupedeckController.RegisterStripCanvas(page);
                ButtonContentReset.ClearTouchContent(canvas);
                LoupedeckController.SaveConfig();
                break;
        }
    }

    /// <summary>True for a grid touch button: the side strips and a folder's Back tile take no template.</summary>
    public bool IsTemplateTarget(LoupedeckButton button) => Classify(button) == ButtonKind.Touch;

    /// <summary>
    /// True when the selected element is a grid touch button with something visible on it. A
    /// template only rearranges what a key shows; an empty key is designed in the editor.
    /// </summary>
    public bool CanApplyTemplateToSelected()
        => IsTemplateTarget(_selectedButton) &&
           ((TouchButton)_selectedButton).Layers?.Any(l => l is { Visible: true }) == true;

    /// <summary>
    /// Applies <paramref name="template"/> to the selected touch button the way the editor does: the
    /// symbol picker when an icon is missing, a confirmation before layers are removed.
    /// </summary>
    private async Task ApplyTemplateToSelected(Services.Actions.ButtonTemplate template)
    {
        if (!CanApplyTemplateToSelected()) return;

        TouchButton button = (TouchButton)_selectedButton;
        Services.Actions.ButtonTemplateOutcome outcome =
            await _buttonTemplates.ApplyAsync(button, template, LayerSurfaceWidth(button), _geometry.KeySize);
        if (!outcome.Applied) return;

        AfterTemplateApplied();
    }

    /// <summary>
    /// True when a key on the touch page shown right now (the open folder's layout while a folder is
    /// open) has something visible a template could lay out.
    /// </summary>
    public bool CanApplyTemplateToPage()
        => LoupedeckController.Config.CurrentTouchButtonPage?.TouchButtons?
            .Any(b => IsTemplateTarget(b) && b.Layers?.Any(l => l is { Visible: true }) == true) == true;

    /// <summary>
    /// Applies <paramref name="template"/> to every key of the touch page shown right now, the way an
    /// import does. The side strips and a folder's Back tile are left out, as in the single-key menu.
    /// </summary>
    private async Task ApplyTemplateToPage(Services.Actions.ButtonTemplate template)
    {
        TouchButtonPage page = LoupedeckController.Config.CurrentTouchButtonPage;
        if (page?.TouchButtons == null) return;

        HashSet<TouchButton> skip = page.TouchButtons.Where(b => b != null && !IsTemplateTarget(b)).ToHashSet();
        Services.Actions.TemplateApplyResult? result =
            await _buttonTemplates.ApplyToPageAsync(page, template, _geometry.KeySize, _geometry.KeySize, skip);
        if (result is not { ButtonsChanged: > 0 }) return;

        // The keys under the dial labels are laid out again for the narrower surface they are drawn on.
        foreach (TouchButton key in page.TouchButtons)
        {
            if (key == null || skip.Contains(key)) continue;

            int surfaceWidth = LayerSurfaceWidth(key);
            if (surfaceWidth == _geometry.KeySize) continue;

            HashSet<TouchButton> others = page.TouchButtons.Where(b => !ReferenceEquals(b, key)).ToHashSet();
            Services.Actions.ActionAssignment.ApplyTemplateToPages([page], template, surfaceWidth, _geometry.KeySize,
                others, _commandRegistry.DrawsOnKey);
        }

        AfterTemplateApplied();
    }

    /// <summary>The layer changes repaint the keys on their own; what is left is what closing the editor does.</summary>
    private void AfterTemplateApplied()
    {
        LoupedeckController.SaveConfig();
        _dynamicTextManager.Rescan();
        _buttonAnimationManager.Rescan();
    }

    /// <summary>Persist + rebuild the dynamic-text / animation entry sets after a touch button's
    /// content changed (mirrors <see cref="TouchButton_Click"/>).</summary>
    private void PostTouchChange()
    {
        LoupedeckController.SaveConfig();
        _dynamicTextManager.Rescan();
        _buttonAnimationManager.Rescan();
    }

    /// <summary>Repaint the side strip the given dial belongs to (a rotary command drives its
    /// segment label), or the wheel screen when it is the CT's centre wheel. No-op on devices
    /// without side strips.</summary>
    private async Task RefreshRotarySide(RotaryButton rotary)
    {
        if (ReferenceEquals(rotary, LoupedeckController.Config.CurrentWheelHost?.Wheel))
        {
            await LoupedeckController.RefreshWheel();
            return;
        }

        IPageManager pageManager = LoupedeckController.PageManager;
        foreach (RotarySide side in new[] { RotarySide.Left, RotarySide.Right })
        {
            if (pageManager.GetCurrentRotaryPage(side)?.RotaryButtons?.Contains(rotary) == true)
            {
                await LoupedeckController.RefreshSideStrip(side);
                break;
            }
        }
    }

    private async Task<bool> ConfirmOverwrite()
    {
        DialogResult result = await _dialogService.ShowDialogAsync<ConfirmDialogViewModel, DialogResult>(vm =>
            vm.Configure(
                Loc.Tr("Confirm_OverwriteButtonMessage"),
                title: Loc.Tr("Confirm_OverwriteButtonTitle"),
                confirmText: Loc.Tr("Confirm_Overwrite"),
                cancelText: Loc.Tr("Confirm_Cancel")));
        return result.IsConfirmed;
    }

    // ─────────────────────────── Apps and actions panel ───────────────────────────

    /// <summary>The side panel listing the installed applications and the command catalogue.</summary>
    public ViewModels.ActionPanel.ActionPanelViewModel ActionPanel { get; }

    /// <summary>The panel on the right managing the active workspace's custom folders (issue #249).</summary>
    public ViewModels.FolderPanel.FolderPanelViewModel FolderPanel { get; }

    /// <summary>True when a panel row can be dropped on this button, previewing the drop chrome
    /// before the pointer is released.</summary>
    public bool CanAssignPanelItem(ViewModels.ActionPanel.PanelItemViewModel item, LoupedeckButton target)
        => Classify(target) is ButtonKind kind && kind != ButtonKind.SideDisplay && _panelAssignment.CanAssign(item, target);

    /// <summary>
    /// Puts a panel row on <paramref name="target"/>, whether it got there by a drag or by a click
    /// with the button already selected. A target that already holds a configuration is asked
    /// first, like a paste: the row either replaces everything on the button, or (issue #680) its
    /// command is added to the end of the button's sequence and the artwork stays as it is.
    /// </summary>
    public async Task AssignPanelItemAsync(ViewModels.ActionPanel.PanelItemViewModel item, LoupedeckButton target)
    {
        if (!CanAssignPanelItem(item, target))
            return;

        PanelDropChoice choice = PanelDropChoice.Overwrite;
        CustomFolder folder = null;
        if (!_clipboard.IsEmpty(target))
        {
            // A folder key also offers putting the row into its folder (issue #682), unless the
            // row is that folder itself.
            folder = FolderDropTarget(target,
                item is ViewModels.FolderPanel.FolderNodeViewModel node ? [node.Folder.Id] : null);
            choice = await AskPanelDropChoice("Confirm_OverwriteButtonMessage",
                "Confirm_OverwriteOrAppendButtonMessage", _panelAssignment.CanAppend(item, target), folder);
            if (choice == PanelDropChoice.Cancel)
                return;
        }

        if (choice == PanelDropChoice.IntoFolder)
        {
            target = await FreeFolderKeyOrNotify(folder);
            if (target == null)
                return;
        }

        string value = null;
        if (_panelAssignment.NeedsParameter(item, out Services.Actions.PanelParameterPrompt prompt))
        {
            value = await AskPanelParameterAsync(item, prompt);
            if (value == null)
                return;
        }

        bool assigned = choice switch
        {
            PanelDropChoice.Append => await _panelAssignment.AppendAsync(item, target, value),
            _ when value != null => await _panelAssignment.AssignAsync(item, target, value),
            _ => await _panelAssignment.AssignAsync(item, target)
        };

        if (!assigned)
            return;

        if (choice == PanelDropChoice.IntoFolder)
        {
            // The new key is not on the page shown, so the folder key stays selected.
            PostTouchChange();
            return;
        }

        switch (Classify(target))
        {
            case ButtonKind.Touch:
                PostTouchChange();
                break;

            case ButtonKind.Simple:
                LoupedeckController.SaveConfig();
                break;

            case ButtonKind.Rotary:
                LoupedeckController.SaveConfig();
                await RefreshRotarySide((RotaryButton)target);
                break;
        }

        SelectButton(target);
    }

    /// <summary>
    /// Asks for the value a prompting panel action needs. Returns the typed value, or null when the
    /// user cancels. An unusable value (a non-http address) is asked again with the text kept.
    /// </summary>
    private async Task<string> AskPanelParameterAsync(ViewModels.ActionPanel.PanelItemViewModel item,
        Services.Actions.PanelParameterPrompt prompt)
    {
        string command = ((ViewModels.ActionPanel.ActionPanelItemViewModel)item).Entry.Command;
        string text = null;
        string titleKey = prompt.TitleKey;

        while (true)
        {
            TextInputDialogViewModel dialog = null;
            DialogResult result = await _dialogService.ShowDialogAsync<TextInputDialogViewModel, DialogResult>(vm =>
            {
                dialog = vm;
                vm.Configure(Loc.Tr(titleKey), Loc.Tr(prompt.PlaceholderKey), Loc.Tr("Prompt_Assign"), text);
            });

            if (result?.IsConfirmed != true || dialog == null)
                return null;

            text = dialog.Result;
            if (Services.Actions.PanelParameterPrompts.TryBuild(command, text, out _, out _))
                return text;

            titleKey = prompt.InvalidTitleKey;
        }
    }

    /// <summary>Assigns a panel row to whatever button is currently selected. No-op with nothing
    /// selected, which is what a click on a panel row means before a button is picked.</summary>
    public Task AssignPanelItemToSelectionAsync(ViewModels.ActionPanel.PanelItemViewModel item)
        => _selectedButton == null ? Task.CompletedTask : AssignPanelItemAsync(item, _selectedButton);

    /// <summary>
    /// True when <paramref name="target"/> is a side display whose current page is in FreeDraw, so a
    /// panel drop lands in one of its three tap zones instead of on the display as a whole.
    /// </summary>
    public bool IsStripSegmentTarget(LoupedeckButton target)
        => Classify(target) == ButtonKind.SideDisplay
           && LoupedeckController.PageManager.GetCurrentRotaryPage(SideOf((TouchButton)target))
               is { StripMode: StripMode.FreeDraw };

    /// <summary>True when a panel row can be dropped into a tap zone of <paramref name="target"/>.</summary>
    public bool CanAssignPanelItemToSegment(ViewModels.ActionPanel.PanelItemViewModel item, LoupedeckButton target)
        => IsStripSegmentTarget(target) && _panelAssignment.CanAssignToStripSegment(item);

    /// <summary>
    /// Puts a panel row into tap zone <paramref name="segment"/> (0 top .. 2 bottom) of a FreeDraw
    /// side display. Only that zone's command is replaced, asked first when it has one; the row's
    /// icon is added to the strip, so each zone can carry its own application. Adding to the zone's
    /// sequence instead (issue #680) appends the command and leaves the strip artwork alone.
    /// </summary>
    public async Task AssignPanelItemToSegmentAsync(ViewModels.ActionPanel.PanelItemViewModel item,
        LoupedeckButton target, int segment)
    {
        if (!CanAssignPanelItemToSegment(item, target))
            return;

        RotarySide side = SideOf((TouchButton)target);
        if (EnsureStripCanvas(side, out RotaryButtonPage page) == null)
            return;

        PanelDropChoice choice = PanelDropChoice.Overwrite;
        if (!CommandBinding.IsNullOrEmpty(page.GetStripSegmentCommand(segment)))
        {
            choice = await AskPanelDropChoice("Confirm_OverwriteSegmentMessage",
                "Confirm_OverwriteOrAppendSegmentMessage", canAppend: true);
            if (choice == PanelDropChoice.Cancel)
                return;
        }

        string value = null;
        if (_panelAssignment.NeedsParameter(item, out Services.Actions.PanelParameterPrompt prompt))
        {
            value = await AskPanelParameterAsync(item, prompt);
            if (value == null)
                return;
        }

        if (choice == PanelDropChoice.Append)
        {
            if (!_panelAssignment.AppendToStripSegment(item, page, segment, value))
                return;
        }
        else
        {
            // Wired first, so the new layers repaint the strip through the canvas's ItemChanged.
            LoupedeckController.RegisterStripCanvas(page);
            if (!await _panelAssignment.AssignToStripSegmentAsync(item, page, segment, value))
                return;
        }

        LoupedeckController.SaveConfig();
        await LoupedeckController.RefreshSideStrip(side);
        SelectButton(target);
    }

    private enum PanelDropChoice
    {
        Cancel,
        Overwrite,
        Append,
        IntoFolder
    }

    /// <summary>
    /// Asks what a panel drop onto an occupied target should do. With <paramref name="canAppend"/>
    /// the dialog also offers adding the command to the target's sequence, and with a
    /// <paramref name="folder"/> putting it on a free key of that folder (issue #682); without
    /// either, it is the plain overwrite confirmation.
    /// </summary>
    private async Task<PanelDropChoice> AskPanelDropChoice(string overwriteKey, string appendKey,
        bool canAppend, CustomFolder folder = null)
    {
        List<PanelDropChoice> extras = [];
        if (canAppend) extras.Add(PanelDropChoice.Append);
        if (folder != null) extras.Add(PanelDropChoice.IntoFolder);

        string message = folder != null
            ? Loc.Tr(canAppend ? "FolderDrop_PanelAppendMessage" : "FolderDrop_PanelMessage", folder.Name)
            : Loc.Tr(canAppend ? appendKey : overwriteKey);

        ConfirmDialogViewModel dialog = null;
        DialogResult result = await _dialogService.ShowDialogAsync<ConfirmDialogViewModel, DialogResult>(vm =>
        {
            dialog = vm;
            vm.Configure(
                message,
                title: Loc.Tr(extras.Count > 0 ? "Confirm_OverwriteOrAppendTitle" : "Confirm_OverwriteButtonTitle"),
                confirmText: Loc.Tr("Confirm_Overwrite"),
                cancelText: Loc.Tr("Confirm_Cancel"),
                alternatives: [.. extras.Select(static e => Loc.Tr(e == PanelDropChoice.Append
                    ? "Confirm_AppendToSequence" : "FolderDrop_AddToFolder"))]);
        });

        if (result?.IsConfirmed != true)
            return PanelDropChoice.Cancel;

        int chosen = dialog?.ChosenAlternative ?? -1;
        return (chosen >= 0) && (chosen < extras.Count) ? extras[chosen] : PanelDropChoice.Overwrite;
    }

    // ─────────────────────────── Dial context menu ───────────────────────────

    /// <summary>Backs the dial section of the device button context menu: the command catalogue a
    /// dial can run, and the presets it can be loaded from.</summary>
    public DialQuickMenuViewModel DialMenu { get; }

    /// <summary>Commands of the "⋮" menus beside the header's Profile and Workspace selectors.</summary>
    public ProfileHeaderMenuViewModel ProfileMenu { get; }

    /// <summary>Binds a catalogue entry to one gesture of a dial, then saves and repaints.</summary>
    public async Task AssignDialGestureAsync(RotaryButton dial, RotaryAction gesture, MenuEntry entry)
    {
        if (!DialMenu.AssignGesture(dial, gesture, entry))
            return;

        await AfterDialChange(dial);
    }

    /// <summary>Loads all three gestures of a dial from a preset, then saves and repaints.</summary>
    public async Task ApplyDialPresetAsync(RotaryButton dial, DialPreset preset)
    {
        if (!DialMenu.ApplyPreset(dial, preset))
            return;

        await AfterDialChange(dial);
    }

    /// <summary>Clears one gesture of a dial, then saves and repaints.</summary>
    public async Task ClearDialGestureAsync(RotaryButton dial, RotaryAction gesture)
    {
        if (dial == null || CommandBinding.IsNullOrEmpty(dial.GetCommand(gesture)))
            return;

        DialMenu.ClearGesture(dial, gesture);
        await AfterDialChange(dial);
    }

    /// <summary>
    /// Saves a dial's current three gestures as a new preset, after asking for a name. A dial with
    /// nothing on it has nothing to save.
    /// </summary>
    public async Task SaveDialAsPresetAsync(RotaryButton dial)
    {
        if (dial == null || dial.IsEmpty())
            return;

        DialPreset preset = new()
        {
            Name = dial.DisplayText ?? string.Empty,
            Left = dial.GetCommand(RotaryAction.CounterClockwise),
            Right = dial.GetCommand(RotaryAction.Clockwise),
            Press = dial.GetCommand(RotaryAction.Press)
        };

        // The dial's label is only a starting point for the name; it is often the last action that
        // was put on the dial, and it may well already be taken.
        if (!_dialPresetStore.IsNameValid(preset.Name))
            preset.Name = string.Empty;

        DialogResult result = await _dialogService.ShowDialogAsync<DialPresetEditorViewModel, DialogResult>(
            vm => vm.Initialize(preset));

        if (result.IsConfirmed)
            _dialPresetStore.Add(preset);
    }

    /// <summary>Renames a user preset. Built-in and plugin-supplied ones are not editable.</summary>
    public async Task RenameDialPresetAsync(DialPreset preset)
    {
        if (preset == null || preset.IsReadOnly)
            return;

        DialPreset working = preset.Clone();

        DialogResult result = await _dialogService.ShowDialogAsync<DialPresetEditorViewModel, DialogResult>(
            vm => vm.Initialize(working));

        if (result.IsConfirmed)
            _dialPresetStore.Update(working);
    }

    /// <summary>
    /// Deletes a user preset, after confirming. Dials that were configured from it keep working:
    /// applying a preset copies three commands onto the dial and leaves no reference behind.
    /// </summary>
    public async Task DeleteDialPresetAsync(DialPreset preset)
    {
        if (preset == null || preset.IsReadOnly)
            return;

        DialogResult result = await _dialogService.ShowDialogAsync<ConfirmDialogViewModel, DialogResult>(vm =>
            vm.Configure(
                Loc.Tr("Confirm_DeletePresetMessage", preset.Name),
                title: Loc.Tr("Confirm_DeletePresetTitle"),
                confirmText: Loc.Tr("Confirm_Delete"),
                cancelText: Loc.Tr("Confirm_Cancel")));

        if (result.IsConfirmed)
            _dialPresetStore.Remove(preset.Id);
    }

    private async Task AfterDialChange(RotaryButton dial)
    {
        LoupedeckController.SaveConfig();
        await RefreshRotarySide(dial);
        SelectButton(dial);
    }

    // ─────────────────────────── Drag & drop (issue #166) ───────────────────────────

    /// <summary>True when this element can be picked up for a drag — only non-empty buttons /
    /// side displays, so an empty slot can't be dragged around and cause accidental swaps.</summary>
    public bool CanDrag(LoupedeckButton button) => HasContent(button);

    /// <summary>True when <paramref name="source"/> can be dropped onto <paramref name="target"/>
    /// (same kind, different element).</summary>
    public bool CanDropOnto(LoupedeckButton source, LoupedeckButton target)
    {
        if (source == null || target == null || ReferenceEquals(source, target)) return false;
        ButtonKind? s = Classify(source);
        ButtonKind? t = Classify(target);
        return s != null && s == t;
    }

    /// <summary>What dropping <paramref name="source"/> onto <paramref name="target"/> would do
    /// right now — used to preview move/swap/copy in the drag chrome before releasing.</summary>
    public DropOperation PreviewDrop(LoupedeckButton source, LoupedeckButton target, bool copy)
    {
        if (!CanDropOnto(source, target)) return DropOperation.None;
        if (copy) return DropOperation.Copy;
        return HasContent(target) ? DropOperation.Swap : DropOperation.Move;
    }

    /// <summary>
    /// Drag &amp; drop a button / side display onto another of the same kind. Without Ctrl an empty
    /// target is a MOVE (source cleared) and a non-empty target is a SWAP; with Ctrl it is a COPY
    /// that overwrites the target and leaves the source untouched. A Ctrl-copy onto a non-empty
    /// target asks for confirmation first (like Ctrl+V paste); move and swap never lose data and
    /// so are not confirmed. A plain drop onto a key that opens a folder asks first whether the
    /// button goes into the folder or swaps places with the folder key (issue #682).
    /// </summary>
    public async Task DropAsync(LoupedeckButton source, LoupedeckButton target, bool copy)
    {
        if (!CanDropOnto(source, target)) return;
        ButtonKind kind = Classify(source).Value;

        bool overwriteConfirmed = false;
        if (kind == ButtonKind.Touch
            && FolderDropTarget(target, Services.Folders.FolderCommand.ReferencedFolders(source.Command)) is { } folder)
        {
            bool intoFolder;
            if (copy)
            {
                // Ctrl: a copy, either into the folder or over the folder key.
                CopyIntoFolderChoice choice = await AskCopyIntoFolderChoice(folder, "FolderDrop_Copy");
                if (choice == CopyIntoFolderChoice.Cancel) return;
                intoFolder = choice == CopyIntoFolderChoice.IntoFolder;
                overwriteConfirmed = true;
            }
            else
            {
                FolderDropChoice choice = await AskFolderDropChoice();
                if (choice == FolderDropChoice.Cancel) return;
                intoFolder = choice != FolderDropChoice.Swap;
                copy = choice == FolderDropChoice.Copy;
            }

            if (intoFolder)
            {
                await DropIntoFolder((TouchButton)source, folder, keepSource: copy);
                SelectButton(target);
                return;
            }
        }

        if (kind == ButtonKind.SideDisplay)
        {
            await DropSideDisplay((TouchButton)source, (TouchButton)target, copy);
            SelectButton(target);
            return;
        }

        // Only a Ctrl-copy clobbers the target's configuration; confirm before overwriting a
        // non-empty target. Move (empty target) and swap (non-empty, no Ctrl) lose nothing.
        if (copy && !overwriteConfirmed && !_clipboard.IsEmpty(target) && !await ConfirmOverwrite()) return;

        TransferOrSwap(source, target, copy, kind);

        switch (kind)
        {
            case ButtonKind.Touch:
                PostTouchChange();
                break;
            case ButtonKind.Simple:
                LoupedeckController.SaveConfig();
                break;
            case ButtonKind.Rotary:
                LoupedeckController.SaveConfig();
                await RefreshRotarySide((RotaryButton)source);
                await RefreshRotarySide((RotaryButton)target);
                break;
        }

        SelectButton(target);
    }

    private enum FolderDropChoice
    {
        Cancel,
        Move,
        Copy,
        Swap
    }

    private enum CopyIntoFolderChoice
    {
        Cancel,
        IntoFolder,
        Overwrite
    }

    /// <summary>
    /// The folder the touch key <paramref name="target"/> opens, when something can be put into
    /// it. Null for a key that opens no folder, a folder in <paramref name="excluded"/> (a key
    /// cannot go into the folder it leads to), or a companion's mirror, which is edited on its
    /// master only.
    /// </summary>
    private CustomFolder FolderDropTarget(LoupedeckButton target, IEnumerable<Guid> excluded = null)
    {
        if (target is not TouchButton) return null;

        Guid folderId = Services.Folders.FolderCommand.ReferencedFolders(target.Command).FirstOrDefault();
        if (folderId == Guid.Empty || (excluded?.Contains(folderId) ?? false))
            return null;

        CustomFolder folder = LoupedeckController.Config.ActiveWorkspace?.EnumerateFolders()
            .FirstOrDefault(f => f.Id == folderId);
        return folder is { IsMirror: false } ? folder : null;
    }

    private async Task<FolderDropChoice> AskFolderDropChoice()
    {
        ConfirmDialogViewModel dialog = null;
        DialogResult result = await _dialogService.ShowDialogAsync<ConfirmDialogViewModel, DialogResult>(vm =>
        {
            dialog = vm;
            vm.Configure(
                Loc.Tr("FolderDrop_Message"),
                title: Loc.Tr("FolderDrop_Title"),
                confirmText: Loc.Tr("FolderDrop_Move"),
                cancelText: Loc.Tr("Confirm_Cancel"),
                alternatives: [Loc.Tr("FolderDrop_Copy"), Loc.Tr("FolderDrop_Swap")]);
        });

        if (result?.IsConfirmed != true)
            return FolderDropChoice.Cancel;

        return dialog?.ChosenAlternative switch
        {
            0 => FolderDropChoice.Copy,
            1 => FolderDropChoice.Swap,
            _ => FolderDropChoice.Move
        };
    }

    /// <summary>
    /// Asks whether a copy dropped or pasted on a folder key goes into the folder or over the key.
    /// <paramref name="intoKey"/> captions the into-folder button.
    /// </summary>
    private async Task<CopyIntoFolderChoice> AskCopyIntoFolderChoice(CustomFolder folder, string intoKey)
    {
        ConfirmDialogViewModel dialog = null;
        DialogResult result = await _dialogService.ShowDialogAsync<ConfirmDialogViewModel, DialogResult>(vm =>
        {
            dialog = vm;
            vm.Configure(
                Loc.Tr("FolderPaste_Message", folder.Name),
                title: Loc.Tr("FolderPaste_Title"),
                confirmText: Loc.Tr(intoKey),
                cancelText: Loc.Tr("Confirm_Cancel"),
                alternatives: [Loc.Tr("Confirm_Overwrite")]);
        });

        if (result?.IsConfirmed != true)
            return CopyIntoFolderChoice.Cancel;

        return dialog?.ChosenAlternative == 0 ? CopyIntoFolderChoice.Overwrite : CopyIntoFolderChoice.IntoFolder;
    }

    /// <summary>
    /// The first free key of <paramref name="folder"/>, or null after telling the user the folder
    /// is full.
    /// </summary>
    private async Task<TouchButton> FreeFolderKeyOrNotify(CustomFolder folder)
    {
        TouchButton key = LoupedeckController.PageManager.FindFreeFolderKey(folder.Id);
        if (key != null) return key;

        await _dialogService.ShowDialogAsync<ConfirmDialogViewModel, DialogResult>(vm =>
            vm.Configure(
                Loc.Tr("FolderDrop_FullMessage", folder.Name),
                title: Loc.Tr("FolderDrop_FullTitle"),
                confirmText: Loc.Tr("Confirm_Ok"),
                showCancel: false));
        return null;
    }

    /// <summary>Pastes the clipboard on the first free key of <paramref name="folder"/>.</summary>
    private async Task PasteIntoFolder(CustomFolder folder)
    {
        TouchButton key = await FreeFolderKeyOrNotify(folder);
        if (key == null) return;

        await _pastePlugins.EnableRequiredAsync(_clipboard.Snapshots);
        _clipboard.PasteInto(key, PasteLinkedFolders());

        // Inside the folder a link to the folder itself would only reopen it.
        Services.Folders.FolderReferenceCleaner.CleanButton(key, id => id == folder.Id || !_folders.CanLink(id));
        _buttonStates?.RefreshState(key);

        PostTouchChange();
    }

    /// <summary>
    /// Puts <paramref name="source"/> on the first free key of <paramref name="folder"/>; a move
    /// then empties the source, a copy leaves it as it is. A full folder is reported and nothing
    /// changes.
    /// </summary>
    private async Task DropIntoFolder(TouchButton source, CustomFolder folder, bool keepSource)
    {
        TouchButton key = await FreeFolderKeyOrNotify(folder);
        if (key == null) return;

        ButtonSnapshot.Apply(ButtonSnapshot.Capture(source), key);
        if (!keepSource)
            ClearContent(source, ButtonKind.Touch);

        PostTouchChange();
    }

    private void TransferOrSwap(LoupedeckButton source, LoupedeckButton target, bool copy, ButtonKind kind)
    {
        if (copy)
        {
            // Ctrl: overwrite the target, keep the source.
            ButtonSnapshot.Apply(ButtonSnapshot.Capture(source), target);
            return;
        }

        if (_clipboard.IsEmpty(target))
        {
            // Move: target gets the source, the source is emptied.
            ButtonSnapshot.Apply(ButtonSnapshot.Capture(source), target);
            ClearContent(source, kind);
            return;
        }

        // Swap the two configurations.
        string a = ButtonSnapshot.Capture(source);
        string b = ButtonSnapshot.Capture(target);
        ButtonSnapshot.Apply(b, source);
        ButtonSnapshot.Apply(a, target);
    }

    private void ClearContent(LoupedeckButton button, ButtonKind kind)
    {
        switch (kind)
        {
            case ButtonKind.Touch:
            case ButtonKind.SideDisplay:
                ButtonContentReset.ClearTouchContent((TouchButton)button);
                break;
            case ButtonKind.Simple:
                ButtonContentReset.ClearSimpleContent((SimpleButton)button);
                break;
            case ButtonKind.Rotary:
                ButtonContentReset.ClearRotaryContent((RotaryButton)button);
                break;
        }
    }

    private async Task DropSideDisplay(TouchButton source, TouchButton target, bool copy)
    {
        RotarySide srcSide = SideOf(source);
        RotarySide dstSide = SideOf(target);
        if (srcSide == dstSide) return;

        TouchButton srcCanvas = EnsureStripCanvas(srcSide, out RotaryButtonPage srcPage);
        TouchButton dstCanvas = EnsureStripCanvas(dstSide, out RotaryButtonPage dstPage);
        if (srcCanvas == null || dstCanvas == null) return;

        // Confirm a Ctrl-copy that would overwrite a non-empty target strip (see DropAsync).
        if (copy && !_clipboard.IsEmpty(dstCanvas) && !await ConfirmOverwrite()) return;

        if (copy)
        {
            ButtonSnapshot.Apply(ButtonSnapshot.Capture(srcCanvas), dstCanvas);
        }
        else if (_clipboard.IsEmpty(dstCanvas))
        {
            ButtonSnapshot.Apply(ButtonSnapshot.Capture(srcCanvas), dstCanvas);
            ButtonContentReset.ClearTouchContent(srcCanvas);
        }
        else
        {
            string a = ButtonSnapshot.Capture(srcCanvas);
            string b = ButtonSnapshot.Capture(dstCanvas);
            ButtonSnapshot.Apply(b, srcCanvas);
            ButtonSnapshot.Apply(a, dstCanvas);
        }

        LoupedeckController.RegisterStripCanvas(srcPage);
        LoupedeckController.RegisterStripCanvas(dstPage);
        LoupedeckController.SaveConfig();
        await LoupedeckController.RefreshSideStrip(srcSide);
        await LoupedeckController.RefreshSideStrip(dstSide);
    }

    /// <summary>
    /// Opens the layer editor on the current rotary page's strip canvas (60×270).
    /// Always available — the canvas is editable regardless of the page's
    /// <see cref="StripMode"/>; the mode only controls whether that canvas is shown
    /// on the device (FreeDraw) or replaced by the auto dial labels (Segmented).
    /// </summary>
    private async Task EditStripCanvas_Click(RotarySide side)
    {
        var page = LoupedeckController.PageManager.GetCurrentRotaryPage(side);
        if (page == null) return;

        // The canvas is a TouchButton reused as a 60×270 layer surface; create it lazily.
        page.StripCanvas ??= new TouchButton(
            side == RotarySide.Left
                ? LoupixDeck.LoupedeckDevice.Device.RazerStreamControllerDevice.LeftSideIndex
                : LoupixDeck.LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex);

        // Wire the canvas into the live-redraw pipeline so layer edits paint the strip
        // immediately, just like grid touch buttons (instead of only on dialog close).
        LoupedeckController.RegisterStripCanvas(page);

        await _dialogService.ShowDialogAsync<TouchButtonSettingsViewModel, DialogResult>(vm =>
        {
            vm.SetCanvasSize(_geometry.StripWidth, _geometry.PanelHeight);
            vm.ConfigureStrip(page);
            vm.Initialize(page.StripCanvas);
        });

        LoupedeckController.SaveConfig();
        await LoupedeckController.RefreshSideStrip(side);
    }

    /// <summary>
    /// Opens the layer editor on the active wheel mode's screen (the CT's 240×240 wheel). An
    /// unsplit mode without a canvas gets one that reproduces the automatic layout first, so the
    /// editor opens on what the wheel already shows; "Use automatic layout" in the editor drops it
    /// again. A split mode opens on its first segment, every segment having a canvas of its own;
    /// the editor switches segments and can change the split itself.
    /// </summary>
    private async Task EditWheelCanvas_Click()
    {
        var wheel = LoupedeckController.Config.CurrentWheelHost?.Wheel;
        int size = LoupedeckController.WheelScreenSize;
        if (wheel == null || size <= 0) return;

        bool createdWheelCanvas = false;
        TouchButton EnsureWheelCanvas()
        {
            if (wheel.Canvas == null)
            {
                wheel.Canvas = WheelCanvasDefaults.Create(size);
                createdWheelCanvas = true;
            }

            return wheel.Canvas;
        }

        TouchButton start;
        if (wheel.IsSplit)
        {
            TouchButtonSettingsViewModel.EnsureSegmentCanvases(wheel);
            start = wheel.ActiveSegments()[0].Canvas;
        }
        else
        {
            start = EnsureWheelCanvas();
        }

        // The managers follow the canvases they saw at their last scan; canvases created just now
        // are new to them, so their layer edits would not reach them until an unrelated rescan.
        LoupedeckController.RegisterWheelCanvas(wheel);
        RescanWheelContent();

        TouchButtonSettingsViewModel editor = null;
        await _dialogService.ShowDialogAsync<TouchButtonSettingsViewModel, DialogResult>(vm =>
        {
            editor = vm;
            vm.SetCanvasSize(size, size);
            vm.ConfigureWheel(wheel);
            vm.EnsureWheelCanvas = EnsureWheelCanvas;
            vm.WheelCanvasesChanged = () =>
            {
                LoupedeckController.RegisterWheelCanvas(wheel);
                RescanWheelContent();
                _ = LoupedeckController.RefreshWheel();
            };
            vm.Initialize(start);
        });

        // Opening and closing the editor is not a customisation: a wheel canvas created just for
        // this visit is dropped again unless something was edited, so the automatic layout (which
        // adapts to whether the command reports a value) stays in charge until the user changes
        // something. "Use automatic layout" drops a canvas of any age. A split wheel keeps its
        // segment canvases: it has no automatic layout.
        if (!wheel.IsSplit &&
            (editor?.RevertToAutoLayout == true || (createdWheelCanvas && editor?.HasEdits != true)))
            wheel.Canvas = null;

        LoupedeckController.SaveConfig();
        // A dropped canvas must stop polling and animating, which only a rescan ends.
        RescanWheelContent();
        await LoupedeckController.RefreshWheel();
    }

    /// <summary>Rebuilds the dynamic-text and animation entries of the active wheel mode's canvas.</summary>
    private void RescanWheelContent()
    {
        _dynamicTextManager.Rescan();
        _wheelAnimationManager.Rescan();
    }

    private Task SettingsMenuButton_Click() => ShowSettingsAsync(null);

    private async Task ShowSettingsAsync(Action<SettingsViewModel> initializer)
    {
        await _dialogService.ShowDialogAsync<SettingsViewModel, DialogResult>(initializer);
        LoupedeckController.SaveConfig();
        ProfileMenu.Refresh();
        // A rename or a rule edit in Settings changes what the panel's link entries say.
        RefreshPanelProfileLinks();
    }

    private async Task MacroEditorMenuButton_Click()
    {
        // Macros persist in their own macros.json — no SaveConfig needed here.
        await _dialogService.ShowDialogAsync<MacroEditorViewModel, DialogResult>();
    }
    
}