using System.Collections.ObjectModel;
using LoupixDeck.Registry;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Utils;
using Newtonsoft.Json;
using SkiaSharp;

namespace LoupixDeck.Models;

public sealed partial class TouchButtonPage : ButtonPageBase, IWheelModeHost
{
    public TouchButtonPage(int pageSize)
    {
        TouchButtons = new(Enumerable.Range(0, pageSize).Select(static i => new TouchButton(i)));

        // Assigned here rather than inline: an inline initializer writes the backing field and
        // skips the setters, so a page created at runtime never wired its slots' Changed events
        // and a wallpaper set on it did not repaint the device until the page was reloaded.
        MainWallpaper = new WallpaperSlot();
        LeftWallpaper = new WallpaperSlot();
        RightWallpaper = new WallpaperSlot();
        LandscapeWallpaper = new WallpaperSlot();
    }

    public ObservableCollection<TouchButton> TouchButtons { get; }

    /// <summary>
    /// Keys without a place in the current grid of a remote deck. They return when the grid has their
    /// cell again. Empty for every device with a fixed grid, and then not in the file.
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<ParkedKey> ParkedKeys { get; set => field = value ?? []; } = [];

    public bool ShouldSerializeParkedKeys() => ParkedKeys.Count > 0;

    /// <summary>The keys of the grid and the parked ones, for changes that must reach every key.</summary>
    public IEnumerable<TouchButton> AllKeys() =>
        TouchButtons.Concat(ParkedKeys.Select(static parked => parked?.Button)).Where(static key => key != null);

    /// <summary>
    /// Main 480×270 wallpaper. Always non-null; an empty slot (no
    /// <see cref="WallpaperSlot.AssetPath"/>) means "no wallpaper".
    /// </summary>
    public WallpaperSlot MainWallpaper
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field?.Changed -= OnWallpaperSlotChanged;
            field = value;
            field?.Changed += OnWallpaperSlotChanged;
            OnPropertyChanged();
            OnWallpaperSlotChanged(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Optional wallpaper for the left Razer side display (60×270). When set it
    /// overdraws the main wallpaper's left region; empty falls back to the main.
    /// </summary>
    public WallpaperSlot LeftWallpaper
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field?.Changed -= OnWallpaperSlotChanged;
            field = value;
            field?.Changed += OnWallpaperSlotChanged;
            OnPropertyChanged();
            OnWallpaperSlotChanged(this, EventArgs.Empty);
        }
    }

    /// <summary>Optional wallpaper for the right Razer side display (60×270).</summary>
    public WallpaperSlot RightWallpaper
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field?.Changed -= OnWallpaperSlotChanged;
            field = value;
            field?.Changed += OnWallpaperSlotChanged;
            OnPropertyChanged();
            OnWallpaperSlotChanged(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Optional wallpaper for landscape on a deck with <see cref="DeviceGeometry.HasOrientations"/>, where
    /// <see cref="MainWallpaper"/> is the one for portrait. Other devices keep and ignore it.
    /// </summary>
    public WallpaperSlot LandscapeWallpaper
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field?.Changed -= OnWallpaperSlotChanged;
            field = value;
            field?.Changed += OnWallpaperSlotChanged;
            OnPropertyChanged();
            OnWallpaperSlotChanged(this, EventArgs.Empty);
        }
    }

    public bool ShouldSerializeLandscapeWallpaper() => LandscapeWallpaper is { IsEmpty: false };

    /// <summary>
    /// Baked main wallpaper, used for thumbnails/previews (settings list). Read-only;
    /// computed on demand from <see cref="MainWallpaper"/>. Returns null when unset.
    /// A deck with orientations shows the one of portrait, or else of landscape, in the shape of a phone.
    /// Clips are left out, because reading their first frame would hold up the settings.
    /// </summary>
    [JsonIgnore]
    public SKBitmap Wallpaper
    {
        get
        {
            if (!Geometry.HasOrientations)
                return BitmapHelper.GetOrBakeSlot(MainWallpaper, Geometry.PanelWidth, Geometry.PanelHeight);

            bool landscape = MainWallpaper is not { HasStill: true };
            return (_displayPreview ??= new RemoteWallpaperPreview())
                .Get(landscape ? LandscapeWallpaper : MainWallpaper, RemoteDisplay.Default, landscape, withClip: false);
        }
    }

    private RemoteWallpaperPreview _displayPreview;

    /// <summary>
    /// <see cref="Wallpaper"/> as an image for the page list in the settings. Every slot edit
    /// re-reads it, so it is copied into reused buffers rather than into a new bitmap each time,
    /// and only when the bake itself changed. Read it on the UI thread.
    /// </summary>
    [JsonIgnore]
    public Avalonia.Media.Imaging.Bitmap WallpaperThumbnail =>
        _wallpaperThumbnail.Show((InheritedWallpaperSource ?? this).Wallpaper);

    private readonly PreviewBitmapBuffer _wallpaperThumbnail = new();

    /// <summary>
    /// The earlier page whose wallpaper this page shows on the device because it has none of its
    /// own, so the settings thumbnail matches the device; null when the page shows its own.
    /// Runtime-only, kept current by the settings page list.
    /// </summary>
    [JsonIgnore]
    public TouchButtonPage InheritedWallpaperSource { get; private set; }

    /// <summary>
    /// Sets <see cref="InheritedWallpaperSource"/> and refreshes the thumbnail even when the source
    /// stays the same, since the source's own wallpaper may have changed.
    /// </summary>
    public void SetInheritedWallpaperSource(TouchButtonPage source)
    {
        InheritedWallpaperSource = source;
        OnPropertyChanged(nameof(InheritedWallpaperSource));
        OnPropertyChanged(nameof(WallpaperThumbnail));
    }

    /// <summary>True when any wallpaper slot the device uses holds an image or a generated background.</summary>
    [JsonIgnore]
    public bool HasAnyWallpaper =>
        (MainWallpaper?.HasStill ?? false) ||
        (LeftWallpaper?.HasStill ?? false) ||
        (RightWallpaper?.HasStill ?? false) ||
        (Geometry.HasOrientations && (LandscapeWallpaper?.HasStill ?? false));

    /// <summary>
    /// True when the page draws a background of its own: a still image or generated fill in any
    /// slot, or a clip or an available plugin in the main or the landscape slot. A page without one shows an
    /// earlier page's background.
    /// </summary>
    public bool HasOwnBackground() => HasAnyWallpaper || (MainWallpaper?.ShowsBackground ?? false) ||
                                       (Geometry.HasOrientations && (LandscapeWallpaper?.ShowsBackground ?? false));

    /// <summary>True when the page stores a background, even one of a plugin that is not there now. Asked before
    /// it is overwritten.</summary>
    [JsonIgnore]
    public bool HoldsBackground => HasAnyWallpaper || (MainWallpaper?.HasMotion ?? false) ||
                                   (Geometry.HasOrientations && (LandscapeWallpaper?.HasMotion ?? false));

    /// <summary>
    /// The page whose wallpapers are drawn for the page at <paramref name="index"/> when it has
    /// none of its own: the nearest page at or before <paramref name="index"/> that has a still one or
    /// one of an available plugin. A clip stays on its page. Null when no such page exists.
    /// </summary>
    public static TouchButtonPage FindWallpaperSource(IList<TouchButtonPage> pages, int index) =>
        FindNearest(pages, index, static page => page.HasAnyWallpaper || page.ShowsPlugin);

    /// <summary>Like <see cref="FindWallpaperSource"/>, but only a still wallpaper counts.</summary>
    public static TouchButtonPage FindStillSource(IList<TouchButtonPage> pages, int index) =>
        FindNearest(pages, index, static page => page.HasAnyWallpaper);

    private bool ShowsPlugin => (MainWallpaper?.ShowsPlugin ?? false) ||
                                (Geometry.HasOrientations && (LandscapeWallpaper?.ShowsPlugin ?? false));

    private static TouchButtonPage FindNearest(IList<TouchButtonPage> pages, int index, Func<TouchButtonPage, bool> counts)
    {
        if (pages is not { Count: > 0 }) return null;

        for (int i = Math.Min(index, pages.Count - 1); i >= 0; i--)
        {
            if (counts(pages[i])) return pages[i];
        }

        return null;
    }

    /// <summary>
    /// Panel geometry of the owning device, used to bake the preview above at the same size
    /// the renderer uses (a mismatch would bake a second copy into the slot cache).
    /// Runtime-only; assigned by <see cref="LoupedeckConfig.ApplyDeviceGeometry"/> on load and
    /// by the page manager for pages added later.
    /// </summary>
    [JsonIgnore]
    public DeviceGeometry Geometry { get; set; } = DeviceGeometry.Default;

    /// <summary>Change signal (no value) raised whenever any wallpaper slot's
    /// rendered result changes, so the controller repaints. JsonIgnore — purely a
    /// notification, never persisted.</summary>
    [JsonIgnore]
    public bool WallpaperInvalidated => false;

    private void OnWallpaperSlotChanged(object sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Wallpaper));
        OnPropertyChanged(nameof(WallpaperThumbnail));
        OnPropertyChanged(nameof(HasAnyWallpaper));
        OnPropertyChanged(nameof(WallpaperInvalidated));
    }

    /// <summary>Pre/Post-command wrap applied to every touch button on this page.</summary>
    public CommandWrap TouchButtonWrap { get; set; } = new();

    /// <summary>
    /// The Loupedeck CT's centre wheel modes for this page. Each mode is a full wheel binding —
    /// rotate left/right, press (a tap on the wheel's screen) and the label drawn on that screen —
    /// and the user switches between them from the wheel's on-screen menu (swipe up/down, tap).
    /// Kept on the touch page rather than in a rotary page set so the wheel follows the page,
    /// workspace and profile the user is on. Never empty; consumed only on devices with a wheel.
    /// Replace, not reuse: Newtonsoft would otherwise append the saved modes to the default one.
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<RotaryButton> WheelModes
    {
        get;
        set
        {
            field = value is { Count: > 0 } ? value : [NewWheelMode()];
            OnPropertyChanged();
            OnPropertyChanged(nameof(Wheel));
            OnPropertyChanged(nameof(WheelModeLabel));
        }
    } = [NewWheelMode()];

    /// <summary>Which of <see cref="WheelModes"/> is active. Persisted, so each page reopens on the
    /// mode it was left on; out-of-range values (a hand-edited config) clamp.</summary>
    public int WheelModeIndex
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Wheel));
            OnPropertyChanged(nameof(WheelModeLabel));
        }
    }

    /// <summary>The active wheel mode — what turning and pressing the wheel run and what its screen
    /// shows.</summary>
    [JsonIgnore]
    public RotaryButton Wheel => WheelModes[Math.Clamp(WheelModeIndex, 0, WheelModes.Count - 1)];

    /// <summary>"active / total" for the device view's wheel-mode pager.</summary>
    [JsonIgnore]
    public string WheelModeLabel => $"{Math.Clamp(WheelModeIndex, 0, WheelModes.Count - 1) + 1} / {WheelModes.Count}";

    /// <summary>
    /// Reads the single-binding <c>Wheel</c> that pages carried before wheel modes existed and
    /// keeps it as the only mode. Read-only for JSON: it is never written back.
    /// </summary>
    [JsonProperty("Wheel")]
    private RotaryButton LegacyWheel
    {
        get => null;
        set
        {
            if (value != null) WheelModes = [value];
        }
    }

    public bool ShouldSerializeLegacyWheel() => false;

    /// <summary>Notifies the device view after <see cref="WheelModes"/> was changed in place.</summary>
    public void NotifyWheelModesChanged()
    {
        OnPropertyChanged(nameof(Wheel));
        OnPropertyChanged(nameof(WheelModeLabel));
    }

    public static RotaryButton NewWheelMode() =>
        new(LoupedeckDevice.Device.LoupedeckDevice.WheelRotaryIndex, string.Empty, string.Empty);
}