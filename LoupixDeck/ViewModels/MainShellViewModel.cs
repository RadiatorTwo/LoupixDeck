using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Controllers;
using LoupixDeck.Localization;
using LoupixDeck.Services.Notices;
using LoupixDeck.Services.PluginStore;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Services.Updates;
using LoupixDeck.ViewModels.Base;
using LoupixDeck.ViewModels.Plugins;
using LoupixDeck.ViewModels.RemoteDeck;

namespace LoupixDeck.ViewModels;

/// <summary>
/// Top-level shell that hosts one <see cref="MainWindowViewModel"/> per running
/// device (issue #116 phase 3). The single MainWindow binds to this; a device
/// tab strip selects which device's layout the DeviceLayoutHost shows, and the
/// hamburger menu / tray target <see cref="SelectedDevice"/>.
///
/// Not a DI service — it aggregates view models built from several device child
/// providers, so App constructs it and adds each device's VM.
/// </summary>
public sealed class MainShellViewModel : ViewModelBase
{
    private readonly Func<LoupixDeck.Services.IDialogService> _dialogService;
    private readonly IUpdateService _updateService;
    private readonly IUpdateNotifier _updateNotifier;

    /// <param name="dialogService">Resolves the dialog service of the primary device's
    /// container. A function rather than an instance because the app now starts with no device
    /// at all (nothing plugged in, nothing configured): there is no container to take one from
    /// yet, and one appears as soon as hot-plug brings a device up. Capturing the null once
    /// would leave About, the plugins window and the update dialog dead for the rest of the
    /// session. Only dialogs that need no device are opened through it here.</param>
    /// <param name="updateService">The app-wide update check (root container); drives the update hint.</param>
    /// <param name="updateNotifier">OS notification used while the window sits in the tray.</param>
    /// <param name="pluginStore">The app-wide plugin store (root container); drives the plugin update hint.</param>
    /// <param name="remoteDecks">The app-wide remote deck service (root container).</param>
    public MainShellViewModel(Func<LoupixDeck.Services.IDialogService> dialogService = null,
        IUpdateService updateService = null, IUpdateNotifier updateNotifier = null,
        IPluginStoreService pluginStore = null, INoticeService notices = null,
        IRemoteDeckService remoteDecks = null)
    {
        RemoteDecksMenuCommand = new AsyncRelayCommand(() => ShowRemoteDecks(remoteDecks), () => remoteDecks != null);
        _dialogService = dialogService;
        _updateService = updateService;
        _updateNotifier = updateNotifier;
        _pluginStore = pluginStore;
        _notices = notices ?? new NoticeService();
        AboutMenuCommand = new AsyncRelayCommand(ShowAbout);
        PluginsMenuCommand = new AsyncRelayCommand(() => ShowPlugins(openStore: HasAnyPluginUpdate));
        _showUpdateCommand = new AsyncRelayCommand(ShowUpdate);
        _showPluginUpdatesCommand = new AsyncRelayCommand(ShowPluginUpdates);
        SelectDeviceCommand = new RelayCommand<string>(SelectDevice, CanSelectDevice);

        if (_updateService != null)
        {
            _updateService.PropertyChanged += OnUpdateServicePropertyChanged;
            _updateService.UpdateFound += update => UpdateFound?.Invoke(update);
        }

        if (_pluginStore != null)
            _pluginStore.PropertyChanged += OnPluginStorePropertyChanged;

        RefreshUpdateNotice();
        RefreshPluginUpdateNotice();
    }

    private readonly IAsyncRelayCommand _showUpdateCommand;
    private readonly IAsyncRelayCommand _showPluginUpdatesCommand;

    // ───────── Notice strip ─────────

    private readonly INoticeService _notices;

    /// <summary>The notices shown in the strip under the switcher (app update, plugin updates, ...).</summary>
    public ReadOnlyObservableCollection<Notice> Notices => _notices.Notices;

    // ───────── Plugin update hint (issue #234) ─────────

    private const string PluginUpdateNoticeId = "plugin-updates";

    private readonly IPluginStoreService _pluginStore;

    private void OnPluginStorePropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IPluginStoreService.AvailableUpdates)) return;

        RefreshPluginUpdateNotice();
    }

    private void RefreshPluginUpdateNotice()
    {
        if (_pluginStore?.AvailableUpdates is not { Count: > 0 } updates)
        {
            _notices.Remove(PluginUpdateNoticeId);
            return;
        }

        _notices.Post(new Notice
        {
            Id = PluginUpdateNoticeId,
            // mdi-puzzle
            Icon = char.ConvertFromUtf32(0xF0431),
            Message = updates.Count == 1
                ? Loc.Tr("PluginStore_UpdateHintOne", updates[0].Entry.DisplayName, updates[0].Available.Version)
                : Loc.Tr("PluginStore_UpdateHintMany", updates.Count),
            ActionText = Loc.Tr("Update_Details"),
            ActionCommand = _showPluginUpdatesCommand
        });
    }

    /// <summary><c>ui-settings.json</c> key: ids of missing plugins the user declined to install, comma-separated.</summary>
    private const string DeclinedMissingPluginsKey = "PluginStoreDeclinedMissing";

    /// <summary><c>ui-settings.json</c> key: true once the starter profiles were offered on the first start.</summary>
    private const string StarterProfilesOfferedKey = "StarterProfilesOffered";

    /// <summary>
    /// On the very first start of LoupixDeck (no device config existed yet), opens the starter profile
    /// picker (issue #301) for the first device that shows up: right away when one is connected, else
    /// when one is plugged in. Offered once; an update of an existing installation never shows it.
    /// </summary>
    public void OfferStarterProfilesOnFirstStart(bool firstStart)
    {
        if (!firstStart || Utils.UiSettingsStore.GetBool(StarterProfilesOfferedKey, false))
            return;

        if (SelectedDevice != null)
        {
            _ = OfferStarterProfilesAsync();
            return;
        }

        void OnDeviceSelected(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(SelectedDevice) || SelectedDevice == null)
                return;

            PropertyChanged -= OnDeviceSelected;
            _ = OfferStarterProfilesAsync();
        }

        PropertyChanged += OnDeviceSelected;
    }

    private async Task OfferStarterProfilesAsync()
    {
        // Remembered before the picker opens, so it is never offered twice, whatever the user picks.
        Utils.UiSettingsStore.Set(StarterProfilesOfferedKey, true);

        try
        {
            if (SelectedDevice?.ProfileMenu is { } menu)
                await menu.OfferStarterProfilesOnFirstStart();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[StarterProfiles] Offering the starter profiles failed: {ex.Message}");
        }
    }

    /// <summary>
    /// After startup: when the configs use commands of plugins that are not installed, offers to open the
    /// store for them. Asked once per plugin; declining is remembered. Never throws.
    /// </summary>
    public async Task PromptForMissingPluginsAsync()
    {
        if (_pluginStore == null) return;

        try
        {
            IReadOnlyList<PluginCommandOwner> missing = await _pluginStore.FindMissingPluginsAsync();
            HashSet<string> declined = new(
                (Utils.UiSettingsStore.GetString(DeclinedMissingPluginsKey) ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.OrdinalIgnoreCase);
            List<PluginCommandOwner> toAsk = missing.Where(m => !declined.Contains(m.PluginId)).ToList();
            if (toAsk.Count == 0 || SelectedDevice == null) return;

            Console.WriteLine($"[PluginStore] Configs use missing plugins: {string.Join(", ", toAsk.Select(m => m.PluginId))}.");

            string names = string.Join(", ", toAsk.Select(m => m.DisplayName));
            bool open = await Utils.ConfirmDialogHelper.AskYesNoAsync(Utils.WindowHelper.GetMainWindow(),
                Loc.Tr("PluginStore_MissingTitle"), Loc.Tr("PluginStore_MissingMessage", names));

            if (open)
            {
                await ShowPlugins(openStore: true, toAsk[0].PluginId);
                return;
            }

            declined.UnionWith(toAsk.Select(m => m.PluginId));
            Utils.UiSettingsStore.Set(DeclinedMissingPluginsKey, string.Join(",", declined));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PluginStore] Missing plugin check failed: {ex.Message}");
        }
    }

    private Task ShowPluginUpdates()
    {
        IReadOnlyList<PluginStoreItem> updates = _pluginStore?.AvailableUpdates;
        string highlighted = updates is { Count: 1 } ? updates[0].Entry.Id : null;
        return ShowPlugins(openStore: true, highlighted);
    }

    /// <summary>Plugins are loaded once for the whole process, so their window lives on the
    /// shell next to About rather than on a device's view model.</summary>
    public IAsyncRelayCommand PluginsMenuCommand { get; }

    /// <summary>Opens the Plugins window on the details of one installed plugin (issue #315).</summary>
    public Task ShowPluginDetails(string pluginId) => ShowPlugins(installedPluginId: pluginId);

    /// <summary>A plugin update is waiting, so the Plugins window opens on the store (issue #308).</summary>
    private bool HasAnyPluginUpdate => _pluginStore?.AvailableUpdates?.Count > 0;

    /// <param name="openStore">Opens the window on the Plugin Store instead of the installed plugins.</param>
    /// <param name="storePluginId">The plugin brought to the top of the store, if any.</param>
    /// <param name="installedPluginId">The installed plugin whose details are selected, if any.</param>
    private async Task ShowPlugins(bool openStore = false, string storePluginId = null,
        string installedPluginId = null)
    {
        LoupixDeck.Services.IDialogService dialogs = _dialogService?.Invoke();

        if (dialogs == null) return;

        string currentScopeKey = SelectedDevice?.ScopeKey;

        await dialogs.ShowDialogAsync<PluginsWindowViewModel, LoupixDeck.Models.DialogResult>(
            vm =>
            {
                if (currentScopeKey != null)
                    vm.Installed.SelectDevice(currentScopeKey);

                if (installedPluginId != null)
                    vm.Installed.SelectPlugin(installedPluginId);

                if (openStore)
                    vm.OpenPluginStore(storePluginId);
            });
    }

    // ───────── Update hint (issue #233) ─────────

    /// <summary>Raised on the UI thread when a new, not skipped release is found; the window turns it
    /// into an OS notification while it sits in the tray.</summary>
    public event Action<UpdateInfo> UpdateFound;

    private const string UpdateNoticeId = "app-update";

    private void RefreshUpdateNotice()
    {
        if (_updateService?.AvailableUpdate is not { } update)
        {
            _notices.Remove(UpdateNoticeId);
            return;
        }

        _notices.Post(new Notice
        {
            Id = UpdateNoticeId,
            // mdi-update
            Icon = char.ConvertFromUtf32(0xF06B0),
            Message = Loc.Tr("Update_Available", update.Latest.Tag, $"v{update.InstalledVersion}"),
            ActionText = Loc.Tr("Update_Details"),
            ActionCommand = _showUpdateCommand
        });
    }

    /// <summary>Announces <paramref name="update"/> as an OS notification.</summary>
    /// <param name="windowHandle">Native handle of the main window (used on Windows).</param>
    public void NotifyUpdate(UpdateInfo update, IntPtr windowHandle)
    {
        _updateNotifier?.Show(Loc.Tr("Update_NotificationTitle"),
            Loc.Tr("Update_Available", update.Latest.Tag, $"v{update.InstalledVersion}"), windowHandle);
    }

    private void OnUpdateServicePropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IUpdateService.AvailableUpdate)) return;

        RefreshUpdateNotice();
    }

    private async Task ShowUpdate()
    {
        UpdateInfo update = _updateService?.AvailableUpdate;
        LoupixDeck.Services.IDialogService dialogs = _dialogService?.Invoke();

        if (dialogs == null || update == null) return;

        await dialogs.ShowDialogAsync<UpdateDialogViewModel, LoupixDeck.Models.DialogResult>(
            vm => vm.Initialize(update));
    }

    public ObservableCollection<MainWindowViewModel> Devices { get; } = [];

    private MainWindowViewModel _selectedDevice;
    public MainWindowViewModel SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (SetProperty(ref _selectedDevice, value))
                OnPropertyChanged(nameof(HasDevice));
        }
    }

    /// <summary>Selects the running device with the given scope key, e.g. a companion's master from
    /// the header hint. Not executable while that device is not running.</summary>
    public RelayCommand<string> SelectDeviceCommand { get; }

    private void SelectDevice(string scopeKey)
    {
        if (FindDevice(scopeKey) is { } device)
            SelectedDevice = device;
    }

    private bool CanSelectDevice(string scopeKey) => FindDevice(scopeKey) != null;

    private MainWindowViewModel FindDevice(string scopeKey) =>
        string.IsNullOrWhiteSpace(scopeKey)
            ? null
            : Devices.FirstOrDefault(d => string.Equals(d.ScopeKey, scopeKey, StringComparison.OrdinalIgnoreCase));

    /// <summary>Show the device tab strip only when more than one device is present,
    /// so the single-device window looks exactly as it did before phase 3.</summary>
    public bool HasMultipleDevices => Devices.Count > 1;

    /// <summary>False while every device is unplugged. The window then hides the
    /// context switcher (its Profile/Workspace selectors have nothing to show) and
    /// puts an explicit "no device connected" state in the device area instead.</summary>
    public bool HasDevice => _selectedDevice != null;

    /// <summary>About shows the app version and a link and reaches no hardware, so it lives on
    /// the shell next to Quit and stays usable while no device is connected.</summary>
    public IAsyncRelayCommand AboutMenuCommand { get; }

    private async Task ShowAbout()
    {
        LoupixDeck.Services.IDialogService dialogs = _dialogService?.Invoke();

        if (dialogs == null) return;

        await dialogs.ShowDialogAsync<AboutViewModel, LoupixDeck.Models.DialogResult>();
    }

    /// <summary>Opens the remote decks window. It is built here rather than by a device's dialog
    /// service, because there is none while no device is connected.</summary>
    public IAsyncRelayCommand RemoteDecksMenuCommand { get; }

    private static Task ShowRemoteDecks(IRemoteDeckService service)
    {
        Views.RemoteDecksWindow window = new()
        {
            DataContext = new RemoteDecksViewModel(service),
            WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner
        };
        return window.ShowDialog(Utils.WindowHelper.GetMainWindow());
    }

    /// <summary>Quit has to work with no device connected too, so the shell owns it rather
    /// than delegating to a device's view model.</summary>
    public IAsyncRelayCommand QuitApplicationCommand => field ??= new AsyncRelayCommand(QuitApplication);

    /// <summary>Asks first: the header button sits among everyday ones and is easy to hit.</summary>
    private async Task QuitApplication()
    {
        if (_dialogService?.Invoke() is { } dialogs)
        {
            LoupixDeck.Models.DialogResult result = await dialogs.ShowDialogAsync<ConfirmDialogViewModel, LoupixDeck.Models.DialogResult>(vm =>
                vm.Configure(
                    Loc.Tr("MainWindow_QuitConfirmMessage"),
                    title: Loc.Tr("MainWindow_QuitConfirmTitle"),
                    confirmText: Loc.Tr("Confirm_Yes"),
                    cancelText: Loc.Tr("Confirm_No")));

            if (result?.IsConfirmed != true) return;
        }

        if (Utils.WindowHelper.GetMainWindow() is Views.MainWindow window)
        {
            window.QuitApplication();
            return;
        }

        Environment.Exit(0);
    }

    /// <summary>macOS already has Quit in the application menu, so the window leaves it out.</summary>
    public bool ShowQuitButton { get; } = !OperatingSystem.IsMacOS();

    /// <summary>Switches every connected device off, or all of them on when none is on. Toggling each one
    /// by itself would only swap the states of devices that differ.</summary>
    public IAsyncRelayCommand ToggleDevicesCommand => field ??= new AsyncRelayCommand(ToggleDevices);

    private Task ToggleDevices()
    {
        List<LoupedeckLiveSController> connected = Devices
            .Select(static d => d.LoupedeckController)
            .Where(static c => c.IsDeviceConnected)
            .ToList();

        bool turnOff = connected.Any(static c => !c.IsDeviceOff);

        return Task.WhenAll(connected.Select(c => turnOff ? c.ClearDeviceState() : c.RestoreDeviceState()));
    }

    public void Add(MainWindowViewModel device)
    {
        if (device == null) return;
        Devices.Add(device);
        // Go through the property so the change is announced: after the last device
        // was unplugged SelectedDevice is null, and writing the backing field here
        // would make the caller's later "SelectedDevice = vm" a silent no-op — the
        // window would never rebuild its device layout (blank shell on re-plug).
        if (_selectedDevice == null)
            SelectedDevice = device;
        OnPropertyChanged(nameof(HasMultipleDevices));
        SelectDeviceCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Drop a device's VM (hot-unplug). If it was the selected one, fall back
    /// to the first remaining device (or null when none are left).</summary>
    public void Remove(MainWindowViewModel device)
    {
        if (device == null) return;
        var wasSelected = ReferenceEquals(_selectedDevice, device);
        Devices.Remove(device);
        if (wasSelected)
            SelectedDevice = Devices.FirstOrDefault();
        OnPropertyChanged(nameof(HasMultipleDevices));
        SelectDeviceCommand.NotifyCanExecuteChanged();
    }
}
