using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LoupixDeck.Registry;
using Newtonsoft.Json;

namespace LoupixDeck.Models;

/// <summary>
/// This data model holds all configuration settings,
/// which are loaded and saved via JSON.
/// </summary>
/// <remarks>
/// Change notification is provided by the MVVM Community Toolkit: deriving from
/// <see cref="ObservableObject"/> implements <see cref="System.ComponentModel.INotifyPropertyChanged"/>,
/// and <c>[ObservableProperty]</c> source-generates the implementations of each property.
/// Dependent computed properties are refreshed via
/// <c>[NotifyPropertyChangedFor]</c>; the generated <c>On…Changing</c>/<c>On…Changed</c> hooks keep the
/// page collections' <see cref="INotifyCollectionChanged"/> subscriptions in sync.
/// </remarks>
public partial class LoupedeckConfig : ObservableObject
{
    public LoupedeckConfig()
    {
        // A note on initializing from the constructor vs property setters:
        // *Usually* setters are called to, you know, set the property (whether by us or a deserializer)
        // But in fact an inline `... { get; set; } = new();` goes straight to the field
        // bypassing any extra event-wiring - thus, this constructor enforces the execution of MvvmToolkit's
        // generated setters (and calling of our handlers)
        Profiles = new();

        // AppPageBindings and HapticSteps don't need
        // to be assigned here, because (as of writing) there is no
        // additional wiring that needs to be done upon assignment
    }

    /// <summary>
    /// Schema version of the persisted config. <see cref="ConfigService"/> runs
    /// the migration chain for older versions (see <c>Services/Migrations</c>).
    /// v3 introduced the plugin system: the integration-specific fields were
    /// removed and the per-integration enable flags became <see cref="EnabledPlugins"/>.
    /// v4 split the single <see cref="RotaryButtonPages"/> list into independent
    /// <see cref="LeftRotaryButtonPages"/> / <see cref="RightRotaryButtonPages"/> sets
    /// for devices with side strips (Razer); see <c>RotaryPageSideSplitMigrator</c>.
    /// v5 moved page wallpapers from inline Base64 into the asset folder (relative path
    /// + scaling parameters on each page); see <c>WallpaperAssetMigrator</c>.
    /// v6 nested the flat main-wallpaper fields into a <c>MainWallpaper</c> slot and added
    /// optional left/right side-display wallpapers; see <c>WallpaperSlotMigrator</c>.
    /// v7 introduced stateful buttons: each button's appearance moved into a default
    /// <c>ButtonState</c> (touch buttons: layers/background/haptic; LED buttons: <c>ButtonColor</c>
    /// → <c>LedColor</c>); the button now projects the active state. See <c>ButtonStatesMigrator</c>.
    /// v8 introduced profiles and workspaces (issue #132): the touch/rotary page collections and
    /// <c>StartupTouchPageIndex</c> moved off the config root into a <c>Home</c> <see cref="Workspace"/>
    /// inside a <c>Default</c> <see cref="Profile"/>; the root now holds <see cref="Profiles"/> plus the
    /// active/startup profile ids, and the former page properties forward to the active workspace.
    /// See <c>ProfilesWorkspacesMigrator</c>.
    /// v9 stores touch-button layer geometry in the owning device's own key pixels instead of a
    /// fixed 90x90 authoring tile, so nothing is scaled between the editor and the framebuffer.
    /// A no-op on every 90px device (the factor is 1); see <c>PerDeviceKeySizeMigrator</c>.
    /// v12 moved the round LED buttons off the config root into each <see cref="Profile"/>, so a
    /// colour or command set in one profile no longer bleeds into the others; the shared set is
    /// cloned into every existing profile. See <c>SimpleButtonsPerProfileMigrator</c>.
    /// v13 gave every button page a stable <c>Id</c> and resolved context-rule page indices to those
    /// ids where the target workspace is known. See <c>PageIdsMigrator</c>.
    /// </summary>
    public const int CurrentVersion = 13;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>
    /// Pixel geometry of the device this config belongs to. Runtime-only carrier so the
    /// static renderers in <c>BitmapHelper</c> — which only ever receive a config — can size
    /// panel-sized surfaces per device. Never persisted: the geometry belongs to the model,
    /// not to the file, and is re-applied on every load via <see cref="ApplyDeviceGeometry"/>.
    /// </summary>
    [JsonIgnore]
    public DeviceGeometry Geometry { get; private set; } = DeviceGeometry.Default;

    /// <summary>
    /// The user's own key-grid measurement, or null to use the device model's default.
    /// Null is the normal state and what every existing file has: a config written before
    /// calibration existed simply has no such field, reads back as null, and therefore
    /// behaves exactly as it did.
    /// </summary>
    [ObservableProperty]
    public partial KeyGridCalibration KeyCalibration { get; set; }

    /// <summary>
    /// The calibration actually in force — the user's if they have one, the device model's
    /// otherwise. Never null, so callers never have to repeat the fallback.
    /// </summary>
    [JsonIgnore]
    public KeyGridCalibration EffectiveKeyCalibration => KeyCalibration ?? Geometry.DefaultKeyCalibration;

    /// <summary>
    /// Applies the attached device's geometry to this config and to every touch page it
    /// holds (across all profiles and workspaces, not just the active one), so wallpaper
    /// baking uses the real panel size everywhere.
    /// </summary>
    public void ApplyDeviceGeometry(DeviceGeometry geometry)
    {
        Geometry = geometry ?? DeviceGeometry.Default;

        foreach (Profile profile in Profiles ?? [])
        foreach (Workspace workspace in profile?.Workspaces ?? [])
        foreach (TouchButtonPage page in workspace?.EnumerateTouchLayouts() ?? [])
            page.Geometry = Geometry;
    }

    public string DevicePort { get; set; }
    public int DeviceBaudrate { get; set; }

    /// <summary>USB vendor ID of the device this config belongs to (hex, e.g. "2ec2").</summary>
    public string DeviceVid { get; set; }

    /// <summary>USB product ID of the device this config belongs to (hex, e.g. "0006").</summary>
    public string DevicePid { get; set; }

    /// <summary>
    /// Normalized USB iSerialNumber of the physical device this config belongs to
    /// (platform-uniform; see <c>SerialNormalizer</c>). Null for devices without a
    /// real serial. Used to scope the config file and to re-detect the right port
    /// when two identical devices are present. Additive — absent in older configs.
    /// </summary>
    public string DeviceSerial { get; set; }

    /// <summary>
    /// Columns of the grid the pages were saved with. Only remote decks have it, because only their
    /// grid can change; see <c>ShapeFitter</c>.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public int? GridColumns { get; set; }

    /// <summary>Rows of the grid the pages were saved with, see <see cref="GridColumns"/>.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public int? GridRows { get; set; }

    /// <summary>
    /// Legacy per-device theme. The theme is global now (<c>ThemeSettings</c>, in
    /// ui-settings.json); this is still read once from the primary device to seed it, and kept
    /// so older config files load unchanged.
    /// </summary>
    public string ThemeVariant { get; set; } = "Dark";

    /// <summary>
    /// Legacy per-device choice. It is global now (<c>WindowSettings</c>, in ui-settings.json); the
    /// device configs on disk seed it once, and it is kept so older config files load unchanged.
    /// </summary>
    public CloseButtonBehavior CloseButtonBehavior { get; set; } = CloseButtonBehavior.MinimizeToTray;
    /// <summary>
    /// Legacy per-device flag. It is global now (<c>WindowSettings</c>, in ui-settings.json); the
    /// device configs on disk seed it once, and it is kept so older config files load unchanged.
    /// </summary>
    public bool StartMinimizedToTray { get; set; }

    // Windows only: route keyboard and mouse macros through the Interception kernel driver
    // instead of SendInput, so injected input reaches raw-input apps (games / anti-cheat).
    // null = "auto" (active when the driver is installed); false = explicitly off.
    // Missing in older config.json simply stays null → auto behaviour (backward compatible).
    [ObservableProperty]
    public partial bool? InterceptionEnabled { get; set; }

    // Visual flash overlay on touch press — useful especially on the Razer
    // (no LED ring on touch buttons) so the user gets visible feedback.
    [ObservableProperty]
    public partial bool TouchFeedbackEnabled { get; set; }

    [ObservableProperty]
    public partial Avalonia.Media.Color TouchFeedbackColor { get; set; } = Avalonia.Media.Colors.White;

    // Hand-written: an epsilon guard suppresses redundant notifications for the tiny
    // float deltas a slider can emit, which the generated exact-equality check wouldn't.
    public double TouchFeedbackOpacity
    {
        get; set => SetProperty(ref field, value, EpsilonComparer.Default);
    } = 0.5;

    // Shrink the pressed touch key's content while the finger stays on it, like a physical
    // button going down (issue #627). Absent in older configs, which keeps keys unchanged.
    [ObservableProperty]
    public partial bool TouchPressShrinkEnabled { get; set; }

    // While a finger is down, ignore further TOUCH_START events until TOUCH_END.
    // Defends against the device emitting duplicate TOUCH_START at button
    // boundaries or when the finger slides across slots.
    [ObservableProperty]
    public partial bool TouchSlidingPreventionEnabled { get; set; } = true;

    // Blank the device while the host's monitors are off and switch it back on when they wake
    // (issue #382). Absent in older configs, which keeps the device lit as before.
    [ObservableProperty]
    public partial bool TurnOffWithDisplays { get; set; }

    // Turn the device off while the host's session is locked, so only controls set to run while
    // the device is off can be used from the lock screen (issue #522). On by default, also for
    // older configs that do not have it.
    [ObservableProperty]
    public partial bool TurnOffWhenLocked { get; set; } = true;

    // Whether following the monitors turns the device off or only dims it, and how far
    // (percent of full brightness). Absent in older configs, which keeps turning it off.
    [ObservableProperty]
    public partial DisplaysOffAction DisplaysOffAction { get; set; } = DisplaysOffAction.TurnOff;

    [ObservableProperty]
    public partial int DisplaysOffDimBrightness { get; set; } = 10;

    // ───────── Screensaver (issue #120) ─────────
    // Full-display animated screensaver: after the device has been idle for
    // ScreensaverIdleTimeoutSeconds, the configured video/GIF (decoded via ffmpeg)
    // plays across the whole display until the user touches the hardware again.
    // All fields below are additive with safe defaults, so a config saved before
    // this feature loads unchanged (the screensaver is simply off by default).

    [ObservableProperty]
    public partial bool ScreensaverEnabled { get; set; }

    [ObservableProperty]
    public partial int ScreensaverIdleTimeoutSeconds { get; set; } = 300;

    [ObservableProperty]
    public partial int ScreensaverFps { get; set; } = 30;

    // Relative asset path (e.g. "assets/screensavers/<hash>.mp4") of the source clip,
    // or null when none is chosen. Resolved through the asset folder at playback time.
    [ObservableProperty]
    public partial string ScreensaverVideoPath { get; set; }

    // Original file name of the chosen clip (display only). The asset itself is stored
    // content-addressed (hash filename), so this keeps a human-readable label in settings.
    [ObservableProperty]
    public partial string ScreensaverVideoName { get; set; }

    [ObservableProperty]
    public partial bool ScreensaverLoop { get; set; } = true;

    // Play the screensaver while the host's desktop screen saver runs, independent of the idle
    // timeout above; while it runs this wins over TurnOffWithDisplays (issue #382). Absent in
    // older configs, which keeps the previous behavior.
    [ObservableProperty]
    public partial bool ScreensaverWithDesktop { get; set; }

    // Which source drives the screensaver (issue #124). Absent in configs saved before the plugin
    // source existed, so the default reproduces the original video playback exactly.
    [ObservableProperty]
    public partial ScreensaverSourceKind ScreensaverSource { get; set; } = ScreensaverSourceKind.Video;

    // Id of the selected IScreensaverProvider while ScreensaverSource is Plugin; null otherwise.
    // Only the id is persisted (mirroring RotaryButtonPage.StripPluginId), so an uninstalled plugin
    // leaves an orphaned id that simply resolves to nothing instead of breaking the config.
    [ObservableProperty]
    public partial string ScreensaverPluginId { get; set; }

    /// <summary>
    /// The round LED buttons of the active profile. Since v12 they live inside
    /// <see cref="Profile.SimpleButtons"/>, one set per profile, so a colour or command changed in
    /// one profile no longer bleeds into the others; the root property stays as a forwarding
    /// facade. They hang off the profile rather than the workspace on purpose: a workspace is a
    /// page set inside one usage scenario, and the physical LED row should not change under the
    /// user on every workspace switch.
    /// </summary>
    [JsonIgnore]
    public SimpleButton[] SimpleButtons
    {
        get => ActiveProfile?.SimpleButtons;
        set
        {
            if (ActiveProfile is not { } profile)
            {
                // Without a profile there is nowhere to put them and the assignment would be lost.
                // EnsureDefaultProfile runs at load, so reaching this means a caller ran too early.
                Console.WriteLine("SimpleButtons were assigned before any profile existed; the assignment was dropped.");
                return;
            }

            profile.SimpleButtons = value;
            OnPropertyChanged(nameof(SimpleButtons));
        }
    }

    // ───────── Profiles / Workspaces (issue #132) ─────────
    // The touch/rotary page collections and their active-page projections used to live
    // directly here. Since v8 they live inside the active workspace (Profiles → Workspaces →
    // Pages). The former root-level properties are kept below as forwarding facades so every
    // existing binding and caller (PageManager, device layouts, SettingsViewModel) keeps
    // working unchanged; they resolve against ActiveWorkspace.

    [ObservableProperty]
    public partial ObservableCollection<Profile> Profiles { get; set; }

    /// <summary>Id of the currently active profile. Persisted; resolved via <see cref="ActiveProfile"/>.</summary>
    [ObservableProperty]
    public partial Guid ActiveProfileId { get; set; }

    /// <summary>Id of the profile activated at launch (issue #132 replaced the former single
    /// device-wide startup page). Each profile then opens on its home workspace.</summary>
    public Guid StartupProfileId { get; set; }

    /// <summary>Runtime-only id of the active workspace within the active profile. Not persisted —
    /// a launch always starts on the startup profile's home workspace.</summary>
    [ObservableProperty]
    [JsonIgnore]
    public partial Guid ActiveWorkspaceId { get; set; }

    /// <summary>
    /// Set while this device is a companion: its own profiles are kept aside here and
    /// <see cref="Profiles"/> mirrors the master's. Null otherwise, and absent from every config
    /// written by a device that never joined a group.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public Companion.CompanionLinkState CompanionLink { get; set; }

    /// <summary>
    /// The mirrored profiles this device had when it last left a group, restored if it joins the
    /// same master again. Null when there are none.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public Companion.ParkedCompanionProfiles ParkedCompanionProfiles { get; set; }

    /// <summary>
    /// Runtime-only: the config of the running master whose backgrounds this companion shows instead
    /// of its own (issue #665). Null while the device shows its own. Set by the companion background
    /// follow; this device's own wallpapers are never touched.
    /// </summary>
    [JsonIgnore]
    public LoupedeckConfig WallpaperMaster { get; set; }

    /// <summary>
    /// Runtime-only: the device draws the wallpaper behind its keys by itself, so key images leave it out
    /// and are transparent where it shows. Set for remote decks with layers.
    /// </summary>
    [JsonIgnore]
    public bool WallpaperIsLayer { get; set; }

    /// <summary>The active profile resolved from <see cref="ActiveProfileId"/>, falling back to the
    /// first profile. Null only before <see cref="EnsureDefaultProfile"/> has run.</summary>
    [JsonIgnore]
    public Profile ActiveProfile =>
        Profiles?.FirstOrDefault(p => p.Id == ActiveProfileId) ?? Profiles?.FirstOrDefault();

    /// <summary>The active workspace resolved from <see cref="ActiveWorkspaceId"/> within the active
    /// profile, falling back to the profile's home workspace.</summary>
    [JsonIgnore]
    public Workspace ActiveWorkspace =>
        ActiveProfile is { } p
            ? (p.Workspaces?.FirstOrDefault(w => w.Id == ActiveWorkspaceId) ?? p.HomeWorkspace)
            : null;

    // The workspace whose PropertyChanged we currently forward. Kept so we can unhook it on switch.
    private Workspace _boundWorkspace;

    /// <summary>
    /// Ensures the config always has at least a Default profile with a Home workspace, and that the
    /// active/startup ids resolve. Idempotent — a migrated or already-populated config is left as is
    /// (only empty ids are healed). Also (re)binds the active-workspace forwarding. Call once after
    /// load / construction (see the device DI factory).
    /// </summary>
    public void EnsureDefaultProfile()
    {
        Profiles ??= new();

        if (Profiles.Count == 0)
        {
            var workspace = new Workspace { Name = "Home", IndependentWheelPages = true, WheelFollowsTouchBackground = true };
            var profile = new Profile { Name = "Default", HomeWorkspaceId = workspace.Id, FnChordLock = true };
            profile.Workspaces.Add(workspace);
            Profiles.Add(profile);
        }

        // Resolve the configured startup profile (heal if it points nowhere).
        if (Profiles.All(p => p.Id != StartupProfileId))
            StartupProfileId = Profiles[0].Id;

        // A launch always starts on the configured startup profile, opened at its home workspace
        // (issue #132 — "configurable startup profile + Home", replacing the former single startup
        // page). EnsureDefaultProfile runs once at load, so this is the launch entry point.
        ActiveProfileId = StartupProfileId;
        ActiveWorkspaceId = ActiveProfile?.HomeWorkspace?.Id ?? Guid.Empty;

        RebindActiveWorkspace();
    }

    partial void OnActiveProfileIdChanged(Guid value) => RebindActiveWorkspace();
    partial void OnActiveWorkspaceIdChanged(Guid value) => RebindActiveWorkspace();

    /// <summary>
    /// Re-points the facade at the current <see cref="ActiveWorkspace"/>: unhooks the previously
    /// forwarded workspace, subscribes to the new one, and raises change notifications for every
    /// forwarded property so all bindings refresh when the active profile/workspace switches.
    /// </summary>
    public void RebindActiveWorkspace()
    {
        var workspace = ActiveWorkspace;
        if (!ReferenceEquals(workspace, _boundWorkspace))
        {
            if (_boundWorkspace != null)
                _boundWorkspace.PropertyChanged -= OnActiveWorkspacePropertyChanged;
            _boundWorkspace = workspace;
            if (_boundWorkspace != null)
                _boundWorkspace.PropertyChanged += OnActiveWorkspacePropertyChanged;
        }

        RaiseActiveWorkspaceProjections();
    }

    // The active workspace projects page state under the same property names as the facade below,
    // so forwarding the notification 1:1 refreshes the corresponding facade binding.
    private void OnActiveWorkspacePropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        => OnPropertyChanged(e.PropertyName);

    private void RaiseActiveWorkspaceProjections()
    {
        OnPropertyChanged(nameof(ActiveProfile));
        OnPropertyChanged(nameof(ActiveWorkspace));
        // Per-profile since v12; the device layouts bind Config.SimpleButtons[i] and have to
        // re-read the indexer when the active profile changes.
        OnPropertyChanged(nameof(SimpleButtons));
        OnPropertyChanged(nameof(TouchButtonPages));
        OnPropertyChanged(nameof(RotaryButtonPages));
        OnPropertyChanged(nameof(LeftRotaryButtonPages));
        OnPropertyChanged(nameof(RightRotaryButtonPages));
        OnPropertyChanged(nameof(CurrentTouchButtonPage));
        OnPropertyChanged(nameof(CurrentWheelHost));
        OnPropertyChanged(nameof(CurrentRotaryButtonPage));
        OnPropertyChanged(nameof(CurrentLeftRotaryButtonPage));
        OnPropertyChanged(nameof(CurrentRightRotaryButtonPage));
        OnPropertyChanged(nameof(CurrentTouchPageIndex));
        OnPropertyChanged(nameof(CurrentRotaryPageIndex));
        OnPropertyChanged(nameof(CurrentLeftRotaryPageIndex));
        OnPropertyChanged(nameof(CurrentRightRotaryPageIndex));
        OnPropertyChanged(nameof(TouchPageLabel));
        OnPropertyChanged(nameof(RotaryPageLabel));
        OnPropertyChanged(nameof(LeftRotaryPageLabel));
        OnPropertyChanged(nameof(RightRotaryPageLabel));
        OnPropertyChanged(nameof(StartupTouchPageIndex));
        OnPropertyChanged(nameof(FolderPath));
        OnPropertyChanged(nameof(OpenFolder));
        OnPropertyChanged(nameof(IsFolderOpen));
        OnPropertyChanged(nameof(FolderPageLabel));
    }

    // ───────── Active-workspace facade (forwards to ActiveWorkspace) ─────────
    // All [JsonIgnore]: the data now serializes under Profiles/Workspaces, not at the root.

    [JsonIgnore]
    public int StartupTouchPageIndex
    {
        get => ActiveWorkspace?.StartupTouchPageIndex ?? 0;
        set { if (ActiveWorkspace is { } ws) ws.StartupTouchPageIndex = value; }
    }

    [JsonIgnore]
    public ObservableCollection<RotaryButtonPage> RotaryButtonPages => ActiveWorkspace?.RotaryButtonPages;

    [JsonIgnore]
    public ObservableCollection<RotaryButtonPage> LeftRotaryButtonPages => ActiveWorkspace?.LeftRotaryButtonPages;

    [JsonIgnore]
    public ObservableCollection<RotaryButtonPage> RightRotaryButtonPages => ActiveWorkspace?.RightRotaryButtonPages;

    [JsonIgnore]
    public ObservableCollection<TouchButtonPage> TouchButtonPages => ActiveWorkspace?.TouchButtonPages;

    [JsonIgnore]
    public int CurrentRotaryPageIndex
    {
        get => ActiveWorkspace?.CurrentRotaryPageIndex ?? -1;
        set { if (ActiveWorkspace is { } ws) ws.CurrentRotaryPageIndex = value; }
    }

    [JsonIgnore]
    public int CurrentLeftRotaryPageIndex
    {
        get => ActiveWorkspace?.CurrentLeftRotaryPageIndex ?? -1;
        set { if (ActiveWorkspace is { } ws) ws.CurrentLeftRotaryPageIndex = value; }
    }

    [JsonIgnore]
    public int CurrentRightRotaryPageIndex
    {
        get => ActiveWorkspace?.CurrentRightRotaryPageIndex ?? -1;
        set { if (ActiveWorkspace is { } ws) ws.CurrentRightRotaryPageIndex = value; }
    }

    [JsonIgnore]
    public int CurrentTouchPageIndex
    {
        get => ActiveWorkspace?.CurrentTouchPageIndex ?? -1;
        set { if (ActiveWorkspace is { } ws) ws.CurrentTouchPageIndex = value; }
    }

    [JsonIgnore]
    public RotaryButtonPage CurrentRotaryButtonPage => ActiveWorkspace?.CurrentRotaryButtonPage;

    [JsonIgnore]
    public RotaryButtonPage CurrentLeftRotaryButtonPage => ActiveWorkspace?.CurrentLeftRotaryButtonPage;

    [JsonIgnore]
    public RotaryButtonPage CurrentRightRotaryButtonPage => ActiveWorkspace?.CurrentRightRotaryButtonPage;

    [JsonIgnore]
    public TouchButtonPage CurrentTouchButtonPage => ActiveWorkspace?.CurrentTouchButtonPage;

    /// <summary>Owner of the CT centre wheel's pages in the active workspace.</summary>
    [JsonIgnore]
    public IWheelModeHost CurrentWheelHost => ActiveWorkspace?.CurrentWheelHost;

    /// <summary>The open-folder path of the active workspace (issue #249); empty on a page.</summary>
    [JsonIgnore]
    public IReadOnlyList<CustomFolder> FolderPath => ActiveWorkspace?.FolderPath ?? [];

    [JsonIgnore]
    public CustomFolder OpenFolder => ActiveWorkspace?.OpenFolder;

    [JsonIgnore]
    public bool IsFolderOpen => ActiveWorkspace?.IsFolderOpen ?? false;

    [JsonIgnore]
    public string FolderPageLabel => ActiveWorkspace?.FolderPageLabel ?? "0 / 0";

    [JsonIgnore]
    public string RotaryPageLabel => ActiveWorkspace?.RotaryPageLabel ?? "0 / 0";

    [JsonIgnore]
    public string LeftRotaryPageLabel => ActiveWorkspace?.LeftRotaryPageLabel ?? "0 / 0";

    [JsonIgnore]
    public string RightRotaryPageLabel => ActiveWorkspace?.RightRotaryPageLabel ?? "0 / 0";

    [JsonIgnore]
    public string TouchPageLabel => ActiveWorkspace?.TouchPageLabel ?? "0 / 0";

    [ObservableProperty]
    public partial int Brightness { get; set; } = 100;

    // Ordered dithering when downsampling to the panel's RGB565 framebuffer. Trades the
    // hard steps of a gradient for a fine pattern the eye averages into intermediate tones.
    // Matters most on the Razer Stream Controller, whose panel discards the low bit of red
    // and so shows only 16 red levels. Off by default: the pattern is a matter of taste, and
    // an existing config file must keep behaving exactly as it did before the update.
    [ObservableProperty]
    public partial bool DitheringEnabled { get; set; }

    // Briefly draws the page name on touch button 0 after switching pages.
    // Opt-in: many users find the 2s overlay distracting and prefer to keep
    // their layout visible.
    [ObservableProperty]
    public partial bool ShowPageNameOverlayEnabled { get; set; }

    // A touch page without a wallpaper of its own shows the wallpaper of the nearest page
    // before it, and new pages and folders start with a copy of their source's wallpaper.
    // Switched off, every page shows only its own wallpaper. Absent from an old config it
    // defaults to true, which keeps the inheritance users already had.
    [ObservableProperty]
    public partial bool InheritWallpaperFromPreviousPage { get; set; } = true;

    // Slide transition when a rotary (side-strip) page changes. On by default; a user who
    // finds the slide distracting can switch to instant paging. Additive optional field —
    // absent from an old config it defaults to true (unchanged behaviour after the feature).
    [ObservableProperty]
    public partial bool RotaryPageTransitionAnimationEnabled { get; set; } = true;

    // Slide transition when a touch page changes. Same opt-out semantics as the rotary flag.
    [ObservableProperty]
    public partial bool TouchPageTransitionAnimationEnabled { get; set; } = true;

    // Whether "next page" / "previous page" wraps around (last -> first and back). On by default,
    // which is the behaviour before this flag existed; with it off, next stops on the last page and
    // previous on the first. Additive optional field - absent from an old config it defaults to true.
    [ObservableProperty]
    public partial bool PageWrapEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool HapticEnabled { get; set; }

    // Live S only: draws each dial's label (RotaryButton.DialLabel of the current rotary page)
    // over the left edge of the touch key next to that dial. Opt-in; absent from an old config
    // it defaults to false, so nothing changes on the device until the user enables it.
    [ObservableProperty]
    public partial bool DialLabelsEnabled { get; set; }

    // Keeps the content of the keys under the dial labels clear of them while the labels are
    // shown: their layers are drawn moved right and with narrower text boxes. Applied only when
    // drawing, so the layers themselves never change and switching it off restores the keys.
    [ObservableProperty]
    public partial bool DialLabelsKeepKeysClear { get; set; }

    // Set once the user has answered the "keep keys clear" question the first switch-on asks.
    public bool DialLabelsLayoutPrompted { get; set; }

    /// <summary>
    /// Grid keys the dial labels sit on, set by the device controller (the Live S); empty on every
    /// other device. Runtime only.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyCollection<int> DialLabelSlots { get; set; } = [];

    /// <summary>
    /// Ids of plugins the user has enabled. The v2→v3 migration seeds this from
    /// the former per-integration enable flags (see <c>PluginConfigMigrator</c>).
    /// </summary>
    public List<string> EnabledPlugins { get; set; } = [];

    /// <summary>
    /// Ids (<c>"{pluginId}:{migrationId}"</c>) of the plugin command migrations already run
    /// against this config. A rule runs at most once, ever, so a binding the user rebuilds by
    /// hand afterwards is never rewritten behind their back. Additive and optional: absent in a
    /// file written before this existed, which simply means none have run yet — no schema
    /// version bump, so an older build reads the same file unchanged.
    /// </summary>
    public List<string> AppliedCommandMigrations { get; set; } = [];

    // ObjectCreationHandling.Replace: Newtonsoft otherwise reuses the default
    // collection and appends deserialized items to it — so each save+load round
    // would duplicate every step.
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public ObservableCollection<HapticStep> HapticSteps { get; set; } = [new HapticStep()];

    // --- App-focus page switching (Feature 2) ---------------------------------
    // Master toggle for the foreground-window → page mapping.
    [ObservableProperty]
    public partial bool AppSwitchingEnabled { get; set; }

    /// <summary>
    /// When true, automatic profile switching remembers each profile's last active workspace,
    /// pages, open custom folder and wheel mode for the current session and restores them when
    /// returning to that profile (unless a rule explicitly targets another workspace or page).
    /// Off when absent, so older config files keep resetting to the Home workspace and start page.
    /// </summary>
    [ObservableProperty]
    public partial bool RememberProfileStateOnAutoSwitch { get; set; }

    public bool ShouldSerializeRememberProfileStateOnAutoSwitch() => RememberProfileStateOnAutoSwitch;

    // Ordered rule list — first match wins. ObjectCreationHandling.Replace for the
    // same reason as HapticSteps (avoid Newtonsoft appending to the default instance).
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public ObservableCollection<AppPageBinding> AppPageBindings { get; set; } = [];

    // Touch page to switch to when no rule matches. null = do nothing on no-match.
    public int? AppSwitchingFallbackTouchPageIndex { get; set; }

    // --- Context rules (issue #132) -------------------------------------------
    // Profile/workspace-aware successor to AppPageBindings. Additive and optional: a config saved
    // before #132 has no ContextRules, so it loads with an empty list and the context engine folds
    // the legacy AppPageBindings in at runtime (see AppSwitchingService). ObjectCreationHandling
    // .Replace for the same reason as HapticSteps/AppPageBindings.
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public ObservableCollection<ContextRule> ContextRules { get; set; } = [];

    // Profile to activate when leaving all rule-matched apps, used by NoMatchProfileBehavior
    // .FixedProfile. Kept as its own value so switching the behaviour back and forth does not
    // forget the chosen profile.
    public Guid? FallbackProfileId { get; set; }

    // What happens to the active profile when no rule matches any more. Null in configs written
    // before this setting existed — see EffectiveNoMatchBehavior for how those are read.
    public NoMatchProfileBehavior? NoMatchBehavior { get; set; }

    /// <summary>
    /// <see cref="NoMatchBehavior"/> with the fallback for older config files: those only had
    /// <see cref="FallbackProfileId"/>, where a set id means "switch to that profile" and null means
    /// "keep the current profile".
    /// </summary>
    [Newtonsoft.Json.JsonIgnore]
    public NoMatchProfileBehavior EffectiveNoMatchBehavior =>
        NoMatchBehavior ?? (FallbackProfileId != null
            ? NoMatchProfileBehavior.FixedProfile
            : NoMatchProfileBehavior.KeepCurrent);
}
