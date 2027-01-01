using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using LoupixDeck.Controllers;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Registry;
using LoupixDeck.Services;
using LoupixDeck.Views;
using LoupixDeck.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using LoupixDeck.Utils;

namespace LoupixDeck;

public partial class App : Application
{
    // Kept for runtime hot-plug (issue #116 phase 3b): attach/detach handlers need the
    // shared root provider, the shell that hosts per-device VMs, and the desktop lifetime.
    private IServiceProvider _root;
    private MainShellViewModel _shell;
    private IClassicDesktopStyleApplicationLifetime _desktop;
    private bool _firstStart;

    public override void Initialize()
    {
        Console.WriteLine($"App.Initialize {DateTime.Now:HH:mm:ss}");

        // The UI language is a global preference read straight from disk, before dependency
        // injection and before any device config is resolved, so the splash and the initial-setup
        // window are already translated on the very first frame.
        LocalizationManager.Instance.InitializeFromSettings();

        AvaloniaXamlLoader.Load(this);

        // Without a menu of its own the macOS application menu leads with Avalonia's
        // "About Avalonia" item. Avalonia still adds Services, Hide and Quit after this one.
        // It has to be set here: the menu is read once, before the framework finishes starting.
        if (OperatingSystem.IsMacOS())
        {
            var about = new NativeMenuItem($"{Loc.Tr("MainWindow_About")} LoupixDeck");
            about.Click += (_, _) => _shell?.AboutMenuCommand.Execute(null);
            NativeMenu.SetMenu(this, new NativeMenu { about });
        }
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            WireGracefulShutdown(desktop);
            WireDockReopen();

            // Read before any device is brought up, which writes the first config: without one this is
            // the very first start, which offers the starter profiles (issue #301).
            _firstStart = IsFirstStart();

            // Bring up EVERY connected supported device in parallel (issue #116 phase 2).
            var connected = ActiveDeviceResolver.ResolveAll();

            if (connected.Count > 0)
            {
                var primary = ActiveDeviceResolver.PickPrimary(connected);
                await InitializeDevices(connected, primary, null, 0, desktop);
            }
            else
            {
                // Nothing connected — fall back to the existing per-device file /
                // legacy config.json / marker resolution. A null resolution is no longer a
                // question for the user: the window opens with no device and hot-plug brings
                // one up as soon as it is attached, the same state the window already reaches
                // when the last device is unplugged while it runs.
                var resolved = ActiveDeviceResolver.Resolve();

                await InitializeDevices(resolved == null ? [] : [resolved], resolved, null, 0, desktop);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>True when no device config exists yet, neither per device nor the legacy <c>config.json</c>.</summary>
    private static bool IsFirstStart()
    {
        try
        {
            string configDir = FileDialogHelper.GetConfigDir();
            return !Directory.Exists(configDir) || !Directory.EnumerateFiles(configDir, "config*.json").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Startup] Could not tell whether this is the first start: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Build the shared root once, then bring up every device on its own child
    /// provider. The primary device gets the config window; the rest run headless.
    /// </summary>
    private async Task InitializeDevices(IReadOnlyList<ResolvedDevice> devices, ResolvedDevice primary,
        string port, int baudRate, IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            // Root container: device-agnostic singletons (OS-level IO, macro store,
            // config/asset IO, shared plugins, the running-device registry). Built once.
            var rootCollection = new ServiceCollection();
            rootCollection.AddRootServices();
            var root = rootCollection.BuildServiceProvider();
            root.RootPostInit();
            _root = root;
            Program.RootServices = root;
            _desktop = desktop;
            var registry = root.GetRequiredService<IDeviceHostRegistry>();
            var router = root.GetRequiredService<IDeviceRouter>();

            // Pass 1: build every device's child provider and register it. Each
            // device is isolated: a failure to build one must not take the others
            // (or the whole app) down with it (issue #146).
            IServiceProvider primaryProvider = null;
            foreach (var device in devices)
            {
                try
                {
                    var isPrimary = primary != null && device.ScopeKey == primary.ScopeKey;
                    var provider = BuildDeviceProvider(device, root);
                    var controller = provider.GetRequiredService<IDeviceController>();
                    registry.Add(new DeviceHost(device, provider, controller, isPrimary));
                    if (isPrimary) primaryProvider = provider;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Init] Failed to build device '{device.ScopeKey}': {ex}");
                }
            }

            // Devices were requested and every one of them failed to build: a config or model
            // bug, nothing left to drive the window with. An EMPTY request is a different
            // thing — that is the "nothing plugged in, nothing configured" start, which opens
            // the window with no device and waits for hot-plug.
            if ((devices.Count > 0) && (registry.Hosts.Count == 0))
            {
                Console.WriteLine("[Init] No device could be brought up — shutting down.");
                desktop.Shutdown();
                return;
            }

            // The router falls back to the primary for spontaneous plugin callbacks
            // (plugin timers/events with no active device flow). Set before loading.
            router.Default = primaryProvider ?? (registry.Hosts.Count is > 0 ? registry.Hosts[0]?.Provider : null);

            var primaryHost = registry.Primary;
            Services.RemoteDeck.IRemoteDeckService remoteDecks = CreateRemoteDecks(root);
            // The shell owns the menu entries that reach no hardware — About, the plugins
            // window, the update dialog — so it needs the dialog service. It comes from the
            // primary device's container, and that container may not exist yet: the app starts
            // with no device at all when nothing is plugged in and nothing is configured. It is
            // therefore resolved per call, so those entries start working as soon as hot-plug
            // brings a device up.
            var shell = new MainShellViewModel(() => registry.Primary?.Provider.GetService<IDialogService>(),
                root.GetRequiredService<Services.Updates.IUpdateService>(),
                root.GetRequiredService<Services.Updates.IUpdateNotifier>(),
                root.GetRequiredService<Services.PluginStore.IPluginStoreService>(),
                root.GetRequiredService<Services.Notices.INoticeService>(),
                remoteDecks);
            _shell = shell;
            // Reports the unmet requirements of plugins (issue #315) in the shell's notice strip. It stays
            // alive through its subscription to the plugin manager.
            _ = new Services.Plugins.PluginRequirementsNotices(root.GetRequiredService<Services.Plugins.IPluginManager>(),
                root.GetRequiredService<Services.Notices.INoticeService>(),
                pluginId => _ = shell.ShowPluginDetails(pluginId));
            // Names the program that holds a deck's port (issue #764). Subscribed before the first
            // device is brought up, so a port that is busy at startup is reported too.
            _ = new Services.Notices.PortHolderNotices(root.GetRequiredService<Services.Notices.INoticeService>());

            // The window goes up here, before the plugins load and before a single device is
            // brought up, and it opens on the empty state it already has for a full unplug
            // (issue #191). Devices fill in as they connect. This is what a splash screen used
            // to cover: it existed because the window could not be built until a device had
            // finished initialising, so a slow plugin set or a device taking its time left the
            // screen blank. Neither is true any more — a device joins the shell whenever its
            // link comes up (see ShowWhenConnected), including seconds after the window opened.
            var primaryConfig = primaryHost?.Provider.GetService<LoupedeckConfig>();
            // Expose the primary's container so the CLI command channel resolves its
            // ICommandService (phase 2: CLI targets the primary device). Hoisted out of the
            // bring-up loop so quitting during bring-up still reaches the running devices.
            if (primaryHost != null)
                Program.AppServices = primaryHost.Provider;
            // Read before the window is built, otherwise it paints in the default theme and
            // then switches. The theme is global; the primary's config only seeds it once.
            ThemeSettings.Initialize(primaryConfig?.ThemeVariant);
            ShowMainWindow(shell, desktop);

            // Look for a new release in the background (issue #233) as soon as the window exists to
            // show the hint. Not after the device bring-up: a slow or absent device would hold it
            // back. Never blocks and never shows an error; the result goes to the log and the hint.
            root.GetRequiredService<Services.Updates.IUpdateService>().StartAutomaticCheck();

            // Load the shared plugin set ONCE (root) now that the fallback device is set.
            root.GetRequiredService<Services.Plugins.IPluginManager>().LoadPlugins();

            // Plugin updates (issue #234): same rules as the app update check, started once the
            // installed plugins are known. Background only; the result goes to the log and the hint.
            root.GetRequiredService<Services.PluginStore.IPluginStoreService>().StartAutomaticCheck();

            // Pass 2: build each device's side-strip lookup from the loaded plugins, build a
            // view model per device into the shell, and bring every device up. The VM ctor
            // wires the command registry / power / app-switching (StartMonitoring is idempotent),
            // so a secondary device needs no special headless path — only its own window tab.
            int broughtUp = 0;
            foreach (var host in registry.Hosts.ToList())
            {
                // Isolate each device's bring-up: a single device throwing here must
                // not abort the others or kill the app (issue #146).
                try
                {
                    host.Provider.GetRequiredService<Services.Plugins.ISideStripProviderRegistry>().Rebuild();
                    host.Provider.GetRequiredService<Services.Plugins.IScreensaverProviderRegistry>().Rebuild();
                    host.Provider.GetRequiredService<Services.Plugins.IWallpaperProviderRegistry>().Rebuild();

                    var vm = host.Provider.GetRequiredService<MainWindowViewModel>();

                    // Rewrite this device's dials onto the commands a plugin replaced them with,
                    // before the controller paints anything from them. Deliberately after the
                    // view model was resolved: its constructor is what builds the command
                    // registry, and a migration running before that would find no target command
                    // registered and silently decline every dial.
                    try
                    {
                        host.Provider.GetRequiredService<Services.Migrations.IPluginCommandMigrationRunner>()
                            .Apply(host.Provider.GetRequiredService<LoupedeckConfig>(),
                                vm.LoupedeckController.ConfigPath);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Migration] skipped for '{host.Device?.ScopeKey}': {ex.Message}");
                    }

                    if (host.IsPrimary)
                    {
                        await vm.LoupedeckController.Initialize(port, baudRate);
                        ActiveDeviceResolver.RememberActive(host.Device);
                    }
                    else
                    {
                        await vm.LoupedeckController.Initialize(null, 0);
                    }

                    root.GetRequiredService<Services.Companion.ICompanionCoordinator>().DeviceInitialized(host);

                    ShowWhenConnected(shell, host, vm);

                    host.Provider.GetRequiredService<IDynamicTextManager>().Start();
                    host.Provider.GetRequiredService<Services.ProcessWatch.IRunningIndicatorManager>().Start();
                    host.Provider.GetRequiredService<Services.Animation.IButtonAnimationManager>().Start();
                    host.Provider.GetRequiredService<Services.Animation.ISideDisplayAnimationManager>().Start();
                    host.Provider.GetRequiredService<Services.Animation.IWheelAnimationManager>().Start();
                    host.Provider.GetRequiredService<Services.Animation.IWallpaperAnimationManager>().Start();
                    broughtUp++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Init] Failed to bring up device '{host.Device.ScopeKey}': {ex}");
                    registry.Remove(host);
                }
            }

            if ((registry.Hosts.Count > 0) && (broughtUp == 0))
            {
                // Every device threw a non-transport failure — a config or model bug, since a
                // dead link no longer aborts a bring-up. Nothing left to drive the window with.
                Console.WriteLine("[Init] No device finished initialisation — shutting down.");
                desktop.Shutdown();
                return;
            }

            // Arm runtime hot-plug now that the initial device set is up.
            StartHotPlug();

            // Let phones in once everything they could reach is up. Starts in the background.
            if (remoteDecks != null)
            {
                RunRemoteDecks(remoteDecks);
                remoteDecks.StartIfEnabled();

                // Desktop decks need no server: the ones open when the app last ended open again.
                // An optional feature must not keep the app from starting.
                try
                {
                    foreach (string id in remoteDecks.Desktop.RestoreOpen())
                    {
                        try
                        {
                            Views.DesktopDeckWindow.ShowFor(remoteDecks, id);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[DesktopDeck] Could not show '{id}': {ex}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DesktopDeck] Could not restore the desktop decks: {ex}");
                }

                try
                {
                    MainWindow.AddDesktopDecksToTray(remoteDecks, root.GetRequiredService<Services.RemoteDeck.IDesktopDeckSwitch>());
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DesktopDeck] Could not list the decks in the tray menu: {ex}");
                }

                try
                {
                    root.GetRequiredService<Services.RemoteDeck.DesktopDeckHotkeys>().Start();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DesktopDeck] Could not listen for the hotkeys: {ex}");
                }
            }

            // Agents get in once the decks they could edit are up. Starts in the background.
            root.GetRequiredService<Services.Mcp.IMcpServerService>().StartIfEnabled();

            // Configs that use commands of plugins that are not installed (issue #234): point to the store.
            // Not awaited, so a slow catalog download never holds up the rest of startup.
            _ = shell.PromptForMissingPluginsAsync();

            shell.OfferStarterProfilesOnFirstStart(_firstStart);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"InitializeDevices failed: {ex}");
            desktop.Shutdown();
        }
    }

    /// <summary>The remote deck service, or null when its file cannot be read. An optional feature
    /// must not keep the app from starting.</summary>
    private static Services.RemoteDeck.IRemoteDeckService CreateRemoteDecks(IServiceProvider root)
    {
        try
        {
            return root.GetRequiredService<Services.RemoteDeck.IRemoteDeckService>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[RemoteDeck] Unavailable: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Puts a device's view model into the shell once its serial link is actually up, and holds
    /// it back until then.
    ///
    /// Bringing a device up no longer proves it ever connected: a device whose port is briefly
    /// held by another process now finishes its in-memory bring-up so the window can open at all
    /// (PR #219). Its tab would otherwise sit in the device switcher backed by nothing — a layout
    /// that never lights up and a Profile/Workspace selector that reaches no hardware. The host
    /// stays registered either way, which is what lets the hot-plug reconciler keep taking the
    /// port over the moment it frees; that reconnect is what brings the tab in.
    /// </summary>
    private static void ShowWhenConnected(MainShellViewModel shell, DeviceHost host, MainWindowViewModel vm)
    {
        // Subscribed before the state is read, so a connect landing in between still shows up.
        host.Controller.DeviceConnected += (_, _) => Show();
        if (host.Controller.IsDeviceConnected)
            Show();
        else
            Console.WriteLine($"[Init] '{host.Device.ScopeKey}' is not connected — hidden until its port frees.");

        void Show()
        {
            // Invoke, not Post: on the bring-up path this already runs on the UI thread, and a
            // queued callback would land after the window has been built from the shell — which
            // reads the shell as empty and used to end the app.
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                AddToShell();
            else
                Avalonia.Threading.Dispatcher.UIThread.Post(AddToShell);
        }

        void AddToShell()
        {
            // Every connect raises the event, not just the first — a reconnect must not add
            // the device a second time.
            if (shell.Devices.Contains(vm)) return;
            // Add() selects the first device to appear and nothing else: a device that connects
            // later, the primary included, joins the switcher without taking the view over.
            shell.Add(vm);

            // A virtual device has nothing on the desk to look at; its simulator is the device.
            if (VirtualDevice.IsVirtual(host.Device))
                vm.ShowVirtualDeviceCommand.Execute(null);
        }
    }

    // ──────── Runtime hot-plug (issue #116 phase 3b) ────────

    /// <summary>Subscribe to the hot-plug manager and start watching. Attach/detach
    /// land on a background timer thread, so each handler marshals to the UI thread
    /// before touching view models / the device.</summary>
    private void StartHotPlug()
    {
        var manager = _root.GetRequiredService<Services.HotPlug.IHotPlugManager>();

        manager.DeviceAttached += device =>
            Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
            {
                try { await AttachDeviceAsync(device); }
                catch (Exception ex) { Console.WriteLine($"[HotPlug] attach failed: {ex}"); }
            });

        manager.DeviceDetached += host =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                try { DetachDevice(host); }
                catch (Exception ex) { Console.WriteLine($"[HotPlug] detach failed: {ex}"); }
            });

        manager.Start();
    }

    /// <summary>Keeps the running remote decks in line with the ones that should run. Compares both sets
    /// on every change instead of following single events, so a phone that returns while its deck is
    /// being attached or detached cannot get lost.</summary>
    private void RunRemoteDecks(Services.RemoteDeck.IRemoteDeckService remoteDecks)
    {
        SemaphoreSlim reconciling = new(1, 1);
        remoteDecks.Links.AttachedChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            await reconciling.WaitAsync();
            try
            {
                await ReconcileRemoteDecksAsync(remoteDecks);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RemoteDeck] Attaching or detaching failed: {ex}");
            }
            finally
            {
                reconciling.Release();
            }
        });
    }

    /// <summary>The remote deck that was selected when it stopped for a new grid, and the device that got
    /// selected in its place.</summary>
    private (string ScopeKey, MainWindowViewModel Substitute)? _selectAgain;

    private async Task ReconcileRemoteDecksAsync(Services.RemoteDeck.IRemoteDeckService remoteDecks)
    {
        IReadOnlyList<string> attachedIds = remoteDecks.Links.AttachedIds;
        IDeviceHostRegistry registry = _root.GetRequiredService<IDeviceHostRegistry>();
        DeviceRegistry.DeviceInfo model = DeviceRegistry.SupportedDevices.First(static d => d.IsRemote);

        foreach (DeviceHost host in registry.Hosts.Where(static h => h.Device.Info.IsRemote).ToList())
        {
            // A deck with a new grid has a new link, and its device starts anew on that.
            bool outdated = !ReferenceEquals(host.Provider.GetService<Services.RemoteDeck.RemoteDeckLink>(),
                remoteDecks.Links.Get(host.Device.Serial));
            if (!outdated && attachedIds.Contains(host.Device.Serial))
                continue;

            bool wasSelected = string.Equals(_shell.SelectedDevice?.ScopeKey, host.Device.ScopeKey, StringComparison.OrdinalIgnoreCase);
            DetachDevice(host);
            if (outdated && wasSelected)
                _selectAgain = (host.Device.ScopeKey, _shell.SelectedDevice);

            // Shutting down only queues the save. Written later, it would replace what the next start of
            // the deck made of the config.
            await host.Controller.SaveConfigAsync();
        }

        foreach (string id in attachedIds)
        {
            ResolvedDevice device = new(model, id)
            {
                OwnName = remoteDecks.Devices.FirstOrDefault(d => d.Id == id)?.Name
            };
            try
            {
                await AttachDeviceAsync(device);
                SelectAgain(device);
            }
            catch (Exception ex)
            {
                // Not left half started: the next connection tries again.
                Console.WriteLine($"[RemoteDeck] Could not start '{device.ScopeKey}': {ex}");
                if (registry.Find(device.ScopeKey) is { } failed)
                    DetachDevice(failed);
            }
        }
    }

    /// <summary>Selects a deck that was selected before it got a new grid, unless the user has chosen
    /// another device since.</summary>
    private void SelectAgain(ResolvedDevice device)
    {
        if (_selectAgain is not { } wanted || wanted.ScopeKey != device.ScopeKey)
            return;

        _selectAgain = null;
        if (ReferenceEquals(_shell.SelectedDevice, wanted.Substitute))
            _shell.SelectDeviceCommand.Execute(device.ScopeKey);
    }

    /// <summary>Bring up a newly-connected device on its own child provider and add it
    /// to the shell. If it's the only device (all others were unplugged), it becomes
    /// the new primary (CLI/UI default + plugin fallback target). UI thread.</summary>
    private async Task AttachDeviceAsync(ResolvedDevice device)
    {
        var registry = _root.GetRequiredService<IDeviceHostRegistry>();
        if (registry.Find(device.ScopeKey) != null)
            return; // already running (raced reconcile)

        Console.WriteLine($"[HotPlug] attaching {device.Info.Name} ({device.ScopeKey})");

        var provider = BuildDeviceProvider(device, _root);
        var controller = provider.GetRequiredService<IDeviceController>();
        // With the geometry a remote deck runs with.
        device = provider.GetRequiredService<ResolvedDevice>();

        // First device after a full unplug → it owns the window again.
        var becomesPrimary = registry.Hosts.Count == 0;
        // Add synchronously (before any await) so a second reconcile can't double-attach.
        var host = new DeviceHost(device, provider, controller, becomesPrimary);
        registry.Add(host);

        provider.GetRequiredService<Services.Plugins.ISideStripProviderRegistry>().Rebuild();
        provider.GetRequiredService<Services.Plugins.IScreensaverProviderRegistry>().Rebuild();
        provider.GetRequiredService<Services.Plugins.IWallpaperProviderRegistry>().Rebuild();
        var vm = provider.GetRequiredService<MainWindowViewModel>();

        if (becomesPrimary)
        {
            Program.AppServices = provider;
            _root.GetRequiredService<IDeviceRouter>().Default = provider;
            ActiveDeviceResolver.RememberActive(device);
        }

        await controller.Initialize(null, 0);
        _root.GetRequiredService<Services.Companion.ICompanionCoordinator>().DeviceInitialized(host);
        // A device can appear on the bus with its port still held by another process, so the
        // tab waits for the link exactly as it does at startup.
        ShowWhenConnected(_shell, host, vm);
        provider.GetRequiredService<IDynamicTextManager>().Start();
        provider.GetRequiredService<Services.ProcessWatch.IRunningIndicatorManager>().Start();
        provider.GetRequiredService<Services.Animation.IButtonAnimationManager>().Start();
        provider.GetRequiredService<Services.Animation.ISideDisplayAnimationManager>().Start();
        provider.GetRequiredService<Services.Animation.IWheelAnimationManager>().Start();
        provider.GetRequiredService<Services.Animation.IWallpaperAnimationManager>().Start();
    }

    /// <summary>Tear a hot-unplugged device down: close its controller, stop its dynamic
    /// text loop, drop its VM + registry entry, and hand the primary role to a survivor
    /// if it owned it. The child provider is deliberately NOT disposed — Forward&lt;T&gt;
    /// would dispose the shared root singletons it re-exposes. UI thread.</summary>
    private void DetachDevice(DeviceHost host)
    {
        var registry = _root.GetRequiredService<IDeviceHostRegistry>();
        if (!registry.Hosts.Contains(host))
            return; // already detached (raced reconcile)
        Console.WriteLine($"[HotPlug] detaching {host.Device.Info.Name} ({host.Device.ScopeKey})");

        try { host.Controller.Shutdown(); }
        catch (Exception ex) { Console.WriteLine($"[HotPlug] controller shutdown failed: {ex.Message}"); }

        (host.Provider.GetService(typeof(IDynamicTextManager)) as IDisposable)?.Dispose();
        (host.Provider.GetService(typeof(Services.ProcessWatch.IRunningIndicatorManager)) as IDisposable)?.Dispose();
        (host.Provider.GetService(typeof(Services.Animation.IButtonAnimationManager)) as IDisposable)?.Dispose();
        (host.Provider.GetService(typeof(Services.Animation.ISideDisplayAnimationManager)) as IDisposable)?.Dispose();
        (host.Provider.GetService(typeof(Services.Animation.IWheelAnimationManager)) as IDisposable)?.Dispose();
        (host.Provider.GetService(typeof(Services.Animation.IWallpaperAnimationManager)) as IDisposable)?.Dispose();
        (host.Provider.GetService(typeof(Services.Screensaver.IScreensaverManager)) as IDisposable)?.Dispose();
        (host.Provider.GetService(typeof(Services.Animation.IAnimationScheduler)) as IDisposable)?.Dispose();

        var vm = _shell.Devices.FirstOrDefault(v =>
            string.Equals(v.ScopeKey, host.Device.ScopeKey, StringComparison.OrdinalIgnoreCase));
        if (vm != null)
        {
            vm.Detach();
            _shell.Remove(vm);
        }

        var wasPrimary = ReferenceEquals(Program.AppServices, host.Provider);
        registry.Remove(host);

        if (!wasPrimary)
            return;

        // The window's owner is gone — promote a survivor.
        var next = registry.Primary;
        if (next == null)
            return;

        Program.AppServices = next.Provider;
        _root.GetRequiredService<IDeviceRouter>().Default = next.Provider;
        var nextVm = _shell.Devices.FirstOrDefault(v =>
            string.Equals(v.ScopeKey, next.Device.ScopeKey, StringComparison.OrdinalIgnoreCase));
        if (nextVm != null)
            _shell.SelectedDevice = nextVm;
        ActiveDeviceResolver.RememberActive(next.Device);
    }

    /// <summary>Build and prime a device's child provider: device services + command
    /// catalog. Plugins are loaded once at the root afterwards; side-strip lookup is
    /// rebuilt per device in pass 2.</summary>
    /// <summary>Keeps the SIGTERM handler alive for the process lifetime.</summary>
    private System.Runtime.InteropServices.PosixSignalRegistration _sigTerm;

    /// <summary>
    /// Routes every exit that is not the user clicking Quit through the same teardown, so the
    /// devices are always handed back blank. Windows ends a session with WM_ENDSESSION, which
    /// Avalonia surfaces as ShutdownRequested; Linux sends SIGTERM, which reaches no Avalonia
    /// event at all and would otherwise kill the process with the last page still lit.
    /// </summary>
    private void WireGracefulShutdown(IClassicDesktopStyleApplicationLifetime desktop)
    {
        desktop.ShutdownRequested += (_, _) => MainWindow.RequestQuit();

        try
        {
            _sigTerm = System.Runtime.InteropServices.PosixSignalRegistration.Create(
                System.Runtime.InteropServices.PosixSignal.SIGTERM,
                context =>
                {
                    // Own the exit: the default action would kill the process before the
                    // devices are blanked. The teardown touches the tray icon and the view
                    // models, so it runs on the UI thread; it ends the process itself.
                    context.Cancel = true;
                    Avalonia.Threading.Dispatcher.UIThread.Post(MainWindow.RequestQuit);
                });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Shutdown] SIGTERM handler unavailable: {ex.Message}");
        }
    }

    /// <summary>
    /// A click on the macOS Dock icon re-shows the window. The icon is only present while the
    /// window is up or miniaturised, so this mostly restores a miniaturised window — and is the
    /// safety net should the Dock icon ever linger after a hide. No-op where the lifetime has no
    /// activation feature (Windows, Linux).
    /// </summary>
    private void WireDockReopen()
    {
        if (TryGetFeature(typeof(IActivatableLifetime)) is not IActivatableLifetime activatable) return;
        activatable.Activated += (_, e) =>
        {
            if (e.Kind == ActivationKind.Reopen) MainWindow.Instance?.ShowFromTray();
        };
    }

    private static IServiceProvider BuildDeviceProvider(ResolvedDevice device, IServiceProvider root)
    {
        var collection = new ServiceCollection();
        collection.AddDeviceServices(device, root);
        var provider = collection.BuildServiceProvider();
        provider.DevicePostInit();
        return provider;
    }

    /// <summary>
    /// Builds and shows the one window, on an empty shell that devices join as they connect.
    /// Whether it starts hidden is the global <see cref="WindowSettings.StartMinimizedToTray"/>,
    /// never a device's config: which device is primary depends on what has enumerated by now.
    /// </summary>
    private static void ShowMainWindow(MainShellViewModel shell, IClassicDesktopStyleApplicationLifetime desktop)
    {
        // Invoke, not InvokeAsync: the caller is already on the UI thread, and a queued
        // operation would not run until the bring-up loop's first await — which is the wait
        // this window exists to cover.
        Avalonia.Threading.Dispatcher.UIThread.Invoke(() =>
        {
            var mainWindow = new MainWindow
            {
                DataContext = shell
            };

            // Skip Show() entirely when starting minimized to tray, otherwise the window
            // briefly flashes onscreen before it is hidden again. We also switch to
            // OnExplicitShutdown so the lifetime doesn't end with no visible window — the
            // tray icon is the only entry point and Environment.Exit(0) the only exit path.
            if (WindowSettings.StartMinimizedToTray && !WindowSettings.StartMaximized)
            {
                desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
                mainWindow.MarkStartedMinimized();
                // The lifetime shows MainWindow itself once OnFrameworkInitializationCompleted
                // has returned — which is the first await of the device bring-up, i.e. after
                // this runs. Assigning the property now would therefore put the window on
                // screen against the user's setting. Posting the assignment lands it after
                // that implicit Show, which then finds no window and does nothing. This used
                // to be masked by the splash screen: it was the MainWindow at that moment and
                // was already visible, so the implicit Show was a no-op.
                Avalonia.Threading.Dispatcher.UIThread.Post(() => desktop.MainWindow = mainWindow);
            }
            else
            {
                // Synchronous, before the lifetime finishes launching, so Avalonia's own launch
                // activation sees a regular app with a Dock icon and menu bar. The start-minimized
                // branch stays an accessory.
                MacOsDock.Show();
                // Before Show(), so the window opens maximized rather than resizing after it
                // appears (issue #620). The side panels open with the first device's panels.
                if (WindowSettings.StartMaximized)
                    mainWindow.WindowState = Avalonia.Controls.WindowState.Maximized;
                // Assigned before Show() so the lifetime's own Show finds a visible window
                // and does nothing.
                desktop.MainWindow = mainWindow;
                mainWindow.Show();
            }
        });
    }
}
