using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Localization;
using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Models;
using LoupixDeck.Registry;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services;
using LoupixDeck.Services.Animation;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.Base;
using SkiaSharp;
// Utils.RelayCommand executes via Task.Run (background thread) — that would
// raise CloseRequested off the UI thread and crash Window.Close(). Use the
// CommunityToolkit synchronous RelayCommand for dialog buttons.

namespace LoupixDeck.ViewModels;

/// <summary>One entry of the plugin list in the wallpaper dialog. The one for no plugin has no id.</summary>
public sealed record WallpaperPluginChoice(string Id, string Title);

/// <summary>
/// Edits a touch page's wallpapers. Supports three independent targets — the main
/// 480×270 panel and (on devices with side strips) the left/right 60×270 side
/// displays. A remote deck has one target per orientation instead, in the size of its display.
/// The left panel is a clickable device preview; the right panel binds to
/// the currently selected target's settings.
/// </summary>
public class TouchPageWallpaperSettingsViewModel : DialogViewModelBase<TouchButtonPage, DialogResult>
{
    /// <summary>The main slot is the one for portrait on a deck with orientations.</summary>
    public enum WallpaperTarget { Main, Left, Right, Landscape }

    // Asset sub-folder for page wallpapers — kept in sync with WallpaperAssetMigrator.
    private const string WallpapersSubFolder = "wallpapers";

    private readonly IAssetService _assetService;

    // The slots being edited: a touch page's three, or the CT wheel mode's background alone.
    private WallpaperSlot _main;
    private WallpaperSlot _left;
    private WallpaperSlot _right;
    private WallpaperSlot _landscape;
    private string _name;

    // Size the main slot is baked at: the device panel, or the square wheel screen.
    private int _mainWidth;
    private int _mainHeight;

    // Snapshots of every slot for Cancel — restore the page's persisted state.
    private WallpaperSlot _mainSnapshot;
    private WallpaperSlot _leftSnapshot;
    private WallpaperSlot _rightSnapshot;
    private WallpaperSlot _landscapeSnapshot;

    public IRelayCommand SelectMainCommand => field ??= Relay.Create(() => SelectedTarget = WallpaperTarget.Main);
    public IRelayCommand SelectLeftCommand => field ??= Relay.Create(() => SelectedTarget = WallpaperTarget.Left);
    public IRelayCommand SelectRightCommand => field ??= Relay.Create(() => SelectedTarget = WallpaperTarget.Right);
    public IRelayCommand SelectLandscapeCommand => field ??= Relay.Create(() => SelectedTarget = WallpaperTarget.Landscape);
    public IAsyncRelayCommand SelectMediaCommand => field ??= Relay.Create(SelectMedia);
    public IRelayCommand RemoveCommand => field ??= Relay.Create(RemoveMedia);
    public IRelayCommand ResetCommand => field ??= Relay.Create(ResetAll);
    public IRelayCommand MirrorToOtherSideCommand => field ??= Relay.Create(MirrorToOtherSide);
    public IRelayCommand ConfirmCommand => field ??= Relay.Create(ConfirmDialog);
    public IRelayCommand CancelCommand => field ??= Relay.Create(CancelDialog);

    public event Action CloseRequested;

    public ObservableCollection<BitmapHelper.ScalingOption> WallpaperScalingOptions { get; } =
    [
        BitmapHelper.ScalingOption.None,
        BitmapHelper.ScalingOption.Fill,
        BitmapHelper.ScalingOption.Fit,
        BitmapHelper.ScalingOption.Stretch,
        BitmapHelper.ScalingOption.Tile,
        BitmapHelper.ScalingOption.Center,
    ];

    /// <summary>
    /// The scaling options a clip can actually honour. None/Tile/Center have no video meaning, so
    /// offering them would be another control that promises an effect it cannot deliver.
    /// </summary>
    public ObservableCollection<BitmapHelper.ScalingOption> VideoScalingOptions { get; } =
    [
        BitmapHelper.ScalingOption.Fit,
        BitmapHelper.ScalingOption.Fill,
        BitmapHelper.ScalingOption.Stretch,
    ];

    private readonly DeviceGeometry _geometry;

    public TouchPageWallpaperSettingsViewModel(IAssetService assetService, IDeviceService deviceService,
        DeviceGeometry geometry, IWallpaperProviderRegistry wallpaperProviders)
    {
        _assetService = assetService;
        _wallpaperProviders = wallpaperProviders;
        _pluginPosters = new PluginPosters(wallpaperProviders, RefreshPreviews);
        _geometry = geometry ?? DeviceGeometry.Default;
        _hasSideStripDisplays = deviceService?.Device?.HasSideStrips ?? false;
        HasSideStrips = _hasSideStripDisplays;
        RemoteDeckLink link = (deviceService?.Device as RemoteDeckDevice)?.Link;
        _display = link?.Display ?? RemoteDisplay.Default;
        IsWindow = link is { Geometry.HasOrientations: false };
        _windowLandscape = link?.IsLandscape ?? false;
        _mainWidth = _geometry.PanelWidth;
        _mainHeight = _geometry.PanelHeight;

        // Ffmpeg probes off the UI thread and reports back. Drives the "ffmpeg missing" hint,
        // exactly as the screensaver settings do.
        Ffmpeg.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FfmpegSetupViewModel.IsAvailable))
                OnPropertyChanged(nameof(ShowFfmpegHint));
        };
    }

    public override void Initialize(TouchButtonPage parameter) =>
        SetTarget(parameter?.MainWallpaper, parameter?.LeftWallpaper, parameter?.RightWallpaper,
            parameter?.PageName, _geometry.PanelWidth, _geometry.PanelHeight, isWheel: false,
            landscape: _geometry.HasOrientations ? parameter?.LandscapeWallpaper : null);

    /// <summary>
    /// Edits the background of a Loupedeck CT wheel mode (issue #743) instead of a touch page: one
    /// square slot baked at the wheel screen's <paramref name="size"/>, without side displays or a
    /// clip.
    /// </summary>
    public void InitializeWheel(RotaryButton wheel, string name, int size)
    {
        if (size <= 0) size = 240;
        SetTarget(wheel?.WheelBackground, null, null, name, size, size, isWheel: true);
    }

    private void SetTarget(WallpaperSlot main, WallpaperSlot left, WallpaperSlot right, string name,
        int mainWidth, int mainHeight, bool isWheel, WallpaperSlot landscape = null)
    {
        UnwatchSlots();
        _main = main;
        _left = left;
        _right = right;
        _landscape = landscape;
        _name = name;
        _mainWidth = mainWidth;
        _mainHeight = mainHeight;
        IsWheel = isWheel;
        HasSideStrips = _hasSideStripDisplays && !isWheel;
        SelectedTarget = WallpaperTarget.Main;
        WatchSlots();

        // Snapshot every slot so Cancel can restore the persisted state.
        _mainSnapshot = _main?.Clone() ?? new WallpaperSlot();
        _leftSnapshot = _left?.Clone() ?? new WallpaperSlot();
        _rightSnapshot = _right?.Clone() ?? new WallpaperSlot();
        _landscapeSnapshot = _landscape?.Clone() ?? new WallpaperSlot();

        OnPropertyChanged(nameof(PageName));
        OnPropertyChanged(nameof(HasSideStrips));
        OnPropertyChanged(nameof(IsWheel));
        OnPropertyChanged(nameof(HasOrientations));
        OnPropertyChanged(nameof(IsPanel));
        NotifyTargetChanged();
        RefreshPreviews();
    }

    // ───────── Page / device ─────────

    public string PageName => _name ?? string.Empty;

    private readonly bool _hasSideStripDisplays;

    /// <summary>Only Razer-class devices expose the side displays, and only a touch page has them.</summary>
    public bool HasSideStrips { get; private set; }

    /// <summary>Whether the dialog edits a CT wheel mode's background rather than a touch page.</summary>
    public bool IsWheel { get; private set; }

    /// <summary>Whether the targets are the two orientations of a remote deck.</summary>
    public bool HasOrientations => _landscape != null;

    /// <summary>Whether the deck is a window on the computer, whose one wallpaper LoupixDeck makes in the
    /// size the window reported last.</summary>
    public bool IsWindow { get; }

    /// <summary>Whether the main target is the panel of a USB device.</summary>
    public bool IsPanel => !IsWheel && !HasOrientations && !IsWindow;

    // The display of a remote deck. Its wallpapers are made in this size.
    private readonly RemoteDisplay _display;

    // Whether the window of a desktop deck is wider than high.
    private readonly bool _windowLandscape;

    private const double OrientationPreviewLength = 220;

    /// <summary>Short side of the two orientation previews, in the shape of the display.</summary>
    public double OrientationPreviewWidth => Math.Round(OrientationPreviewLength * _display.ShortSide / _display.LongSide);

    public double OrientationPreviewHeight => OrientationPreviewLength;

    /// <summary>The preview of a desktop deck, in the shape of its window.</summary>
    public double WindowPreviewWidth => _windowLandscape ? OrientationPreviewHeight : OrientationPreviewWidth;

    public double WindowPreviewHeight => _windowLandscape ? OrientationPreviewWidth : OrientationPreviewHeight;

    // The same for both orientations: a range that shrank with the target would cut the position of the
    // newly selected one before it is read. A window can take either shape, so it gets the same range.
    public double MaxPositionX => _geometry.HasOrientations || IsWindow ? _display.LongSide : Math.Max(480, _geometry.PanelWidth);
    public double MinPositionX => -MaxPositionX;
    public double MaxPositionY => _geometry.HasOrientations || IsWindow ? _display.LongSide : Math.Max(270, _geometry.PanelHeight);
    public double MinPositionY => -MaxPositionY;

    // ───────── Target selection ─────────

    public WallpaperTarget SelectedTarget
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            NotifyTargetChanged();
        }
    } = WallpaperTarget.Main;

    private WallpaperSlot ActiveSlot => SelectedTarget switch
    {
        WallpaperTarget.Left => _left,
        WallpaperTarget.Right => _right,
        WallpaperTarget.Landscape => _landscape,
        _ => _main,
    };

    public bool IsMainSelected => SelectedTarget == WallpaperTarget.Main;
    public bool IsLeftSelected => SelectedTarget == WallpaperTarget.Left;
    public bool IsRightSelected => SelectedTarget == WallpaperTarget.Right;
    public bool IsLandscapeSelected => SelectedTarget == WallpaperTarget.Landscape;

    /// <summary>True for the two side targets — gates "Mirror from other side".</summary>
    public bool IsSideSelected => SelectedTarget is WallpaperTarget.Left or WallpaperTarget.Right;

    /// <summary>Landscape has nothing of its own, so the deck shows the wallpaper of portrait there.</summary>
    public bool ShowsLandscapeFallback => IsLandscapeSelected && ActiveSlot is { HasStill: false, HasMotion: false };

    public string ActiveTargetTitle => SelectedTarget switch
    {
        WallpaperTarget.Left => "Left Side Display",
        WallpaperTarget.Right => "Right Side Display",
        WallpaperTarget.Landscape => Loc.Tr("Wallpaper_Landscape"),
        _ when HasOrientations => Loc.Tr("Wallpaper_Portrait"),
        _ => "Main Wallpaper",
    };

    public string ActiveTargetSizeInfo => SelectedTarget switch
    {
        WallpaperTarget.Left => $"Left Side Display: {_geometry.StripWidth} × {_geometry.PanelHeight}",
        WallpaperTarget.Right => $"Right Side Display: {_geometry.StripWidth} × {_geometry.PanelHeight}",
        WallpaperTarget.Landscape => $"{_display.LongSide} × {_display.ShortSide}",
        _ when HasOrientations => $"{_display.ShortSide} × {_display.LongSide}",
        _ when IsWindow => _windowLandscape ? $"{_display.LongSide} × {_display.ShortSide}" : $"{_display.ShortSide} × {_display.LongSide}",
        _ => "Main Wallpaper",
    };

    // Raise everything that depends on the active target.
    private void NotifyTargetChanged()
    {
        OnPropertyChanged(nameof(SelectedTarget));
        OnPropertyChanged(nameof(IsMainSelected));
        OnPropertyChanged(nameof(IsLeftSelected));
        OnPropertyChanged(nameof(IsRightSelected));
        OnPropertyChanged(nameof(IsLandscapeSelected));
        OnPropertyChanged(nameof(IsSideSelected));
        OnPropertyChanged(nameof(ActiveTargetTitle));
        OnPropertyChanged(nameof(ActiveTargetSizeInfo));
        OnPropertyChanged(nameof(HasActiveImage));
        OnPropertyChanged(nameof(SupportsVideo));
        RebuildPluginChoices();
        NotifyActiveSettingsChanged();
        OnPropertyChanged(nameof(ActivePreview));
    }

    // Raise the bound per-slot setting proxies (e.g. after a slot switch or a copy).
    private void NotifyActiveSettingsChanged()
    {
        OnPropertyChanged(nameof(WallpaperOpacity));
        OnPropertyChanged(nameof(SelectedWallpaperScalingOption));
        OnPropertyChanged(nameof(WallpaperScaling));
        OnPropertyChanged(nameof(WallpaperPositionX));
        OnPropertyChanged(nameof(WallpaperPositionY));
        OnPropertyChanged(nameof(WallpaperMirror));
        OnPropertyChanged(nameof(HasActiveVideo));
        OnPropertyChanged(nameof(HasActivePlugin));
        OnPropertyChanged(nameof(SelectedPluginChoice));
        OnPropertyChanged(nameof(ShowPluginPicker));
        OnPropertyChanged(nameof(ShowVideoAdjustments));
        OnPropertyChanged(nameof(ShowFfmpegSetup));
        OnPropertyChanged(nameof(ShowFfmpegHint));
        OnPropertyChanged(nameof(HasActiveContent));
        OnPropertyChanged(nameof(ActiveContentKind));
        OnPropertyChanged(nameof(SelectedMediaName));
        OnPropertyChanged(nameof(ShowImageAdjustments));
        OnPropertyChanged(nameof(VideoFps));
        NotifyFillChanged();
    }

    // ───────── Active-slot setting proxies ─────────

    public bool HasActiveImage => ActiveSlot?.HasImage ?? false;

    /// <summary>Whether the slot holds anything at all — what "Remove" acts on.</summary>
    public bool HasActiveContent => HasActiveImage || HasActiveVideo || HasActivePlugin;

    /// <summary>Names what the slot is holding, so one picker still says which kind it picked.</summary>
    public string ActiveContentKind => ActiveSlot switch
    {
        { HasPlugin: true } => Loc.Tr("Wallpaper_Plugin"),
        { HasVideo: true } => "Video clip",
        { HasImage: true } => "Image",
        { HasFill: true } => Loc.Tr("Wallpaper_Fill_Kind"),
        _ => "Empty",
    };

    /// <summary>Title of the slot's plugin wallpaper, or the file name of whatever else it holds; the image's own name is not stored, so an
    /// image falls back to the hashed asset file name it was imported as.</summary>
    public string SelectedMediaName
    {
        get
        {
            var slot = ActiveSlot;
            if (slot == null) return "Nothing selected";
            if (HasActivePlugin) return SelectedPluginChoice?.Title;

            if (slot.HasVideo)
                return string.IsNullOrWhiteSpace(slot.VideoName)
                    ? Path.GetFileName(slot.VideoPath)
                    : slot.VideoName;

            return slot.HasImage ? Path.GetFileName(slot.AssetPath) : "Nothing selected";
        }
    }

    public double WallpaperOpacity
    {
        get => ActiveSlot?.Opacity ?? 0;
        set { if (ActiveSlot != null) { ActiveSlot.Opacity = value; OnPropertyChanged(); RefreshPreviews(); } }
    }

    public BitmapHelper.ScalingOption SelectedWallpaperScalingOption
    {
        get => ActiveSlot?.ScalingOption ?? BitmapHelper.ScalingOption.Fit;
        set { if (ActiveSlot != null) { ActiveSlot.ScalingOption = value; OnPropertyChanged(); RefreshPreviews(); } }
    }

    public int WallpaperScaling
    {
        get => ActiveSlot?.Scaling ?? 100;
        set { if (ActiveSlot != null) { ActiveSlot.Scaling = value; OnPropertyChanged(); RefreshPreviews(); } }
    }

    public int WallpaperPositionX
    {
        get => ActiveSlot?.PositionX ?? 0;
        set { if (ActiveSlot != null) { ActiveSlot.PositionX = value; OnPropertyChanged(); RefreshPreviews(); } }
    }

    public int WallpaperPositionY
    {
        get => ActiveSlot?.PositionY ?? 0;
        set { if (ActiveSlot != null) { ActiveSlot.PositionY = value; OnPropertyChanged(); RefreshPreviews(); } }
    }

    public bool WallpaperMirror
    {
        get => ActiveSlot?.Mirror ?? false;
        set { if (ActiveSlot != null) { ActiveSlot.Mirror = value; OnPropertyChanged(); RefreshPreviews(); } }
    }

    // ───────── Generated background (issue #577) ─────────

    /// <summary>The active slot's generated background; the dialog binds its fields directly.</summary>
    public WallpaperFill ActiveFill => ActiveSlot?.Fill;

    /// <summary>
    /// The generated background is an alternative to a wallpaper, so its editor only shows while the
    /// slot holds no image, clip or plugin wallpaper. Its settings stay stored either way.
    /// </summary>
    public bool ShowFillEditor => !HasActiveImage && !HasActiveVideo && !HasActivePlugin;

    /// <summary>Whether the generated background is switched on, gating its other controls.</summary>
    public bool IsFillEnabled
    {
        get => ActiveFill?.Enabled ?? false;
        set { if (ActiveFill != null) ActiveFill.Enabled = value; }
    }

    /// <summary>Index into the mode combo box (Solid, Linear, Radial — the enum's order).</summary>
    public int FillModeIndex
    {
        get => (int)(ActiveFill?.Mode ?? WallpaperFillMode.Linear);
        set { if (ActiveFill != null && value >= 0) ActiveFill.Mode = (WallpaperFillMode)value; }
    }

    public bool IsFillGradient => ActiveFill is { Mode: not WallpaperFillMode.Solid };
    public bool IsFillLinear => ActiveFill is { Mode: WallpaperFillMode.Linear };
    public bool IsFillRadial => ActiveFill is { Mode: WallpaperFillMode.Radial };

    private void NotifyFillChanged()
    {
        OnPropertyChanged(nameof(ActiveFill));
        OnPropertyChanged(nameof(ShowFillEditor));
        OnPropertyChanged(nameof(IsFillEnabled));
        OnPropertyChanged(nameof(FillModeIndex));
        OnPropertyChanged(nameof(IsFillGradient));
        OnPropertyChanged(nameof(IsFillLinear));
        OnPropertyChanged(nameof(IsFillRadial));
        OnPropertyChanged(nameof(ActiveContentKind));
        OnPropertyChanged(nameof(ShowsLandscapeFallback));
    }

    // The fill's fields are bound straight to the model, so the previews follow its change signal
    // instead of a proxy per field.
    private void WatchSlots()
    {
        foreach (WallpaperSlot slot in Slots())
            slot.Changed += OnSlotChanged;
    }

    private void UnwatchSlots()
    {
        foreach (WallpaperSlot slot in Slots())
            slot.Changed -= OnSlotChanged;
    }

    private IEnumerable<WallpaperSlot> Slots() =>
        new[] { _main, _left, _right, _landscape }.Where(static slot => slot != null);

    private void OnSlotChanged(object sender, EventArgs e)
    {
        if (ReferenceEquals(sender, ActiveSlot))
            NotifyFillChanged();
        RefreshPreviews();
    }

    // ───────── Video clip (main and landscape target only) ─────────

    /// <summary>
    /// Only the main slot plays a clip: it covers the whole panel, side strips included, so a
    /// per-side clip has nothing left to play on. A side slot's still image still wins over the
    /// video for its own column. The CT wheel screen plays none.
    /// </summary>
    public bool SupportsVideo => (IsMainSelected && !IsWheel) || IsLandscapeSelected;

    public bool HasActiveVideo => ActiveSlot?.HasVideo ?? false;

    /// <summary>Whether the clip is what the slot shows, so its settings apply.</summary>
    public bool ShowVideoAdjustments => HasActiveVideo && !HasActivePlugin;

    /// <summary>
    /// Whether the scaling/position/mirror controls apply. They do not while a clip is selected —
    /// a plugin draws in the size of the display, and ffmpeg scales a clip to the panel and the overlay reads only <see cref="WallpaperOpacity"/> from
    /// the slot — so the dialog hides them rather than offering settings with no effect. The stored
    /// values are untouched and come back with the still image.
    /// </summary>
    public bool ShowImageAdjustments => !HasActiveVideo && !HasActivePlugin;

    /// <summary>ffmpeg probe and Install button (issue #737). Assumes ffmpeg is present until the
    /// probe answers, so the hint never flashes on a machine that has it.</summary>
    public FfmpegSetupViewModel Ffmpeg { get; } = new();

    /// <summary>Shown only where a clip can actually be selected, and not below a plugin's wallpaper, which
    /// needs no ffmpeg.</summary>
    public bool ShowFfmpegSetup => SupportsVideo && !HasActivePlugin;

    public bool ShowFfmpegHint => Ffmpeg.IsMissing && ShowFfmpegSetup;

    public int VideoFps
    {
        get => ActiveSlot?.VideoFps ?? 30;
        set { if (ActiveSlot != null) { ActiveSlot.VideoFps = value; OnPropertyChanged(); } }
    }

    // ───────── Wallpaper of a plugin (main and landscape target only) ─────────

    private readonly IWallpaperProviderRegistry _wallpaperProviders;
    private readonly PluginPosters _pluginPosters;

    public bool HasActivePlugin => SupportsVideo && ActiveSlot is { HasPlugin: true };

    /// <summary>Plugins play where clips do. Without any plugin there is nothing to choose, unless the slot
    /// names one that is missing now.</summary>
    public bool ShowPluginPicker => SupportsVideo && (_wallpaperProviders?.Providers.Count > 0 || HasActivePlugin);

    /// <summary>No plugin, the ones there are, and the one the target names if it is missing. Made anew for
    /// every target and kept while the user chooses, so the missing one can be chosen back.</summary>
    public IReadOnlyList<WallpaperPluginChoice> PluginChoices { get; private set; } = [];

    /// <summary>The slot's other content stays stored behind a plugin, and returns with no plugin.</summary>
    public WallpaperPluginChoice SelectedPluginChoice
    {
        get
        {
            string id = ActiveSlot?.PluginProviderId;
            return PluginChoices.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        }
        set
        {
            // The list reports null while its items are replaced.
            if (value == null || !SupportsVideo || ActiveSlot == null || value == SelectedPluginChoice) return;

            ActiveSlot.PluginProviderId = value.Id;
            NotifyActiveSettingsChanged();
            RefreshPreviews();
        }
    }

    private void RebuildPluginChoices()
    {
        List<WallpaperPluginChoice> choices = [new(null, Loc.Tr("Wallpaper_Plugin_None"))];
        foreach (IWallpaperProvider provider in _wallpaperProviders?.Providers ?? [])
            choices.Add(new WallpaperPluginChoice(provider.Id, provider.Title));

        if (ActiveSlot is { HasPlugin: true, PluginProviderId: { } id } && _wallpaperProviders?.Get(id) == null)
            choices.Add(new WallpaperPluginChoice(id, Loc.Tr("Wallpaper_Plugin_Missing", id)));

        PluginChoices = choices;
        OnPropertyChanged(nameof(PluginChoices));
    }

    // ───────── Previews ─────────

    // The previews are re-read on every slider tick. Binding the bakes through the SKBitmap
    // converter allocated a new Avalonia bitmap per preview per tick; these copy into reused
    // buffers instead. ActivePreview hands out the buffer of the preview it mirrors.
    private readonly PreviewBitmapBuffer _mainPreviewBuffer = new();
    private readonly PreviewBitmapBuffer _leftPreviewBuffer = new();
    private readonly PreviewBitmapBuffer _rightPreviewBuffer = new();

    public Avalonia.Media.Imaging.Bitmap MainPreview
    {
        get
        {
            if (HasOrientations || IsWindow)
            {
                bool landscape = IsWindow && _windowLandscape;
                return _mainPreviewBuffer.Show(RemotePoster(_main, landscape) ?? _portraitPicture.Get(_main, _display, landscape));
            }

            var slot = _main;
            if (!IsWheel && _pluginPosters.Get(slot, _mainWidth, _mainHeight) is { } pluginPoster)
                return _mainPreviewBuffer.Show(pluginPoster);

            if (slot is { HasVideo: true } && !IsWheel)
                return _mainPreviewBuffer.Show(GetPosterFrame(slot.VideoPath));

            return _mainPreviewBuffer.Show(BitmapHelper.GetOrBakeSlot(slot, _mainWidth, _mainHeight));
        }
    }

    private readonly RemoteWallpaperPreview _portraitPicture = new();
    private readonly RemoteWallpaperPreview _landscapePicture = new();
    private readonly PreviewBitmapBuffer _landscapePreviewBuffer = new();

    /// <summary>What the deck shows in landscape, which may be the wallpaper of portrait.</summary>
    public Avalonia.Media.Imaging.Bitmap LandscapePreview
    {
        get
        {
            if (!HasOrientations)
                return null;

            WallpaperSlot slot = RemoteWallpaperRenderer.SlotFor(_main, _landscape, true);
            return _landscapePreviewBuffer.Show(RemotePoster(slot, true) ?? _landscapePicture.Get(slot, _display, landscape: true));
        }
    }

    private SKBitmap RemotePoster(WallpaperSlot slot, bool landscape)
    {
        (int width, int height) = _display.FrameSize(landscape);
        return _pluginPosters.Get(slot, width, height);
    }

    // The poster frame costs an ffmpeg call, and the preview properties are re-read on every slider
    // move, so keep the last one. Only one clip can be selected at a time, so a single-entry cache
    // is the whole requirement.
    private string _posterPath;
    private SKBitmap _poster;

    private SKBitmap GetPosterFrame(string path)
    {
        if (string.Equals(path, _posterPath, StringComparison.Ordinal)) return _poster;

        _poster?.Dispose();
        _poster = VideoPosterFrame.Extract(path, _geometry.PanelWidth, _geometry.PanelHeight);
        _posterPath = path;
        return _poster;
    }

    public Avalonia.Media.Imaging.Bitmap LeftPreview => _leftPreviewBuffer.Show(
        BitmapHelper.GetOrBakeSlot(_left, _geometry.StripWidth, _geometry.PanelHeight));

    public Avalonia.Media.Imaging.Bitmap RightPreview => _rightPreviewBuffer.Show(
        BitmapHelper.GetOrBakeSlot(_right, _geometry.StripWidth, _geometry.PanelHeight));

    public Avalonia.Media.Imaging.Bitmap ActivePreview => SelectedTarget switch
    {
        WallpaperTarget.Left => LeftPreview,
        WallpaperTarget.Right => RightPreview,
        WallpaperTarget.Landscape => LandscapePreview,
        _ => MainPreview,
    };

    private void RefreshPreviews()
    {
        OnPropertyChanged(nameof(MainPreview));
        OnPropertyChanged(nameof(LeftPreview));
        OnPropertyChanged(nameof(RightPreview));
        OnPropertyChanged(nameof(LandscapePreview));
        OnPropertyChanged(nameof(ActivePreview));
        OnPropertyChanged(nameof(HasActiveImage));
    }

    // ───────── Commands ─────────

    /// <summary>
    /// One picker for both kinds of wallpaper, because a slot shows one or the other and never
    /// both. The choice is classified by extension and lands in the matching fields; whatever was
    /// there before is cleared, so the dialog can never leave a slot holding a clip and an image at
    /// once and leave the user guessing which one wins.
    /// </summary>
    private async Task SelectMedia()
    {
        if (ActiveSlot == null) return;

        var path = await FileDialogHelper.OpenWallpaperMediaDialog();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

        if (IsVideoFile(path))
        {
            if (!SupportsVideo)
            {
                // A side display is covered by the main slot's clip and never plays one of its own.
                Console.WriteLine("[Wallpaper] a side display cannot play a clip — selection ignored.");
                return;
            }

            // Referenced in place, never imported: a clip may be arbitrarily large and ffmpeg reads
            // it straight from disk, so a copy into the asset store only wastes space. Same rule as
            // the screensaver clip.
            ActiveSlot.PluginProviderId = null;
            ActiveSlot.VideoPath = path;
            ActiveSlot.VideoName = Path.GetFileName(path);
            ActiveSlot.AssetPath = null;

            // The slot may still carry an image-only fit (Tile, say). Leaving it would show an
            // empty combo and silently fall back to Stretch, so settle on Fit — the one choice
            // that never distorts the clip.
            if (!VideoScalingOptions.Contains(ActiveSlot.ScalingOption))
                ActiveSlot.ScalingOption = BitmapHelper.ScalingOption.Fit;
        }
        else
        {
            // Copy the original into the asset folder (content-hashed) under the dedicated
            // "wallpapers" sub-folder and reference it by relative path, like image layers.
            var relative = _assetService.Import(path, WallpapersSubFolder);
            if (string.IsNullOrEmpty(relative)) return;

            ActiveSlot.PluginProviderId = null;
            ActiveSlot.AssetPath = relative;
            ActiveSlot.VideoPath = null;
            ActiveSlot.VideoName = null;
        }

        NotifyActiveSettingsChanged();
        RefreshPreviews();
    }

    /// <summary>Empties the slot's content — image or clip — and keeps its other settings. A plugin's
    /// wallpaper goes alone, so what it covered comes back.</summary>
    private void RemoveMedia()
    {
        if (ActiveSlot == null) return;

        if (HasActivePlugin)
        {
            ActiveSlot.PluginProviderId = null;
        }
        else
        {
            ActiveSlot.AssetPath = null;
            ActiveSlot.VideoPath = null;
            ActiveSlot.VideoName = null;
        }

        NotifyActiveSettingsChanged();
        RefreshPreviews();
    }

    /// <summary>Extensions the wallpaper picker treats as a clip rather than a still image.</summary>
    private static readonly string[] VideoExtensions =
        [".mp4", ".webm", ".mov", ".mkv", ".m4v", ".avi"];

    private static bool IsVideoFile(string path) =>
        VideoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private void ResetAll()
    {
        foreach (WallpaperSlot slot in Slots())
            slot.Clear();
        NotifyActiveSettingsChanged();
        RefreshPreviews();
    }

    private void MirrorToOtherSide()
    {
        if (_left == null || _right == null) return;

        // Copy the active side's settings onto the opposite side, then toggle the
        // target's Mirror so the copy is flipped relative to the source (a true
        // mirror image across to the other display).
        WallpaperSlot target = SelectedTarget switch
        {
            WallpaperTarget.Left => _right,
            WallpaperTarget.Right => _left,
            _ => null, // not applicable for the main wallpaper
        };
        if (target == null) return;

        var source = SelectedTarget == WallpaperTarget.Left ? _left : _right;
        target.CopyFrom(source);
        target.Mirror = !target.Mirror;

        RefreshPreviews();
    }

    private void ConfirmDialog()
    {
        Confirm(new DialogResult(true));
        CloseRequested?.Invoke();
    }

    private void CancelDialog()
    {
        // Restore every slot from its snapshot → the live device redraw reverts too.
        _main?.CopyFrom(_mainSnapshot);
        _left?.CopyFrom(_leftSnapshot);
        _right?.CopyFrom(_rightSnapshot);
        _landscape?.CopyFrom(_landscapeSnapshot);
        Cancel();
        CloseRequested?.Invoke();
    }

    /// <summary>Frees the preview buffers and the poster frames. Call once the window has closed.</summary>
    public void Cleanup()
    {
        UnwatchSlots();

        _mainPreviewBuffer.Dispose();
        _leftPreviewBuffer.Dispose();
        _rightPreviewBuffer.Dispose();
        _landscapePreviewBuffer.Dispose();
        _portraitPicture.Dispose();
        _landscapePicture.Dispose();
        _pluginPosters.Dispose();

        _poster?.Dispose();
        _poster = null;
        _posterPath = null;
    }
}
