using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using LoupixDeck.Utils;
using Newtonsoft.Json;
using SkiaSharp;

namespace LoupixDeck.Models;

public partial class RotaryButton(int index, CommandBinding rotaryLeftCommand, CommandBinding rotaryRightCommand) : LoupedeckButton
{
    public int Index { get; } = index;

    private string _displayText = string.Empty;

    /// <summary>
    /// Static label shown for this knob on the side strip (segmented mode). Empty by
    /// default, so configs written before strips load unchanged and blank segments
    /// stay blank. Persisted; additive — missing in old JSON simply keeps the default.
    /// </summary>
    public string DisplayText
    {
        get => _displayText;
        set
        {
            if (_displayText == value) return;
            _displayText = value;
            OnPropertyChanged(nameof(DisplayText));
            Refresh();
        }
    }

    /// <summary>
    /// Swaps the direction of a turn. Omitted from saved profiles while false, so a profile
    /// written before this existed loads and saves unchanged.
    /// </summary>
    public bool InvertTurn
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool ShouldSerializeInvertTurn() => InvertTurn;

    /// <summary>
    /// Gives the Loupedeck CT's wheel screen its own haptic pulse on touch, overriding the global
    /// pattern (Settings -> Feedback), like a touch key's "Vibration enabled" (issue #778). Only the
    /// wheel uses it. Omitted from saved profiles while false, so older files load and save unchanged.
    /// </summary>
    public bool VibrationEnabled
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool ShouldSerializeVibrationEnabled() => VibrationEnabled;

    /// <summary>The wheel's own haptic effect, used while <see cref="VibrationEnabled"/> is set.</summary>
    public byte VibrationPattern
    {
        get;
        set => SetProperty(ref field, value);
    } = LoupedeckDevice.Constants.VibrationPattern.ShortLower;

    public bool ShouldSerializeVibrationPattern() =>
        VibrationPattern != LoupedeckDevice.Constants.VibrationPattern.ShortLower;

    /// <summary>
    /// Background of the Loupedeck CT's wheel screen while this wheel mode shows: a generated
    /// gradient or an image, like a touch page's wallpaper (issue #743). Only the wheel uses it.
    /// Written only when set, so side dials and files saved before this existed keep their JSON.
    /// </summary>
    public WallpaperSlot WheelBackground
    {
        get => field ??= new WallpaperSlot();
        set => SetProperty(ref field, value ?? new WallpaperSlot());
    }

    public bool ShouldSerializeWheelBackground() => WheelBackground.HasStill;

    /// <summary>Detents that must arrive before one step is dispatched. 1 keeps every click.</summary>
    public int DetentsPerStep
    {
        get;
        set => SetProperty(ref field, value < 1 ? 1 : value);
    } = 1;

    public bool ShouldSerializeDetentsPerStep() => DetentsPerStep != 1;

    /// <summary>Steps dispatched for one detent once <see cref="DetentsPerStep"/> is satisfied.</summary>
    public int StepsPerDetent
    {
        get;
        set => SetProperty(ref field, value < 1 ? 1 : value);
    } = 1;

    public bool ShouldSerializeStepsPerDetent() => StepsPerDetent != 1;

    /// <summary>
    /// When true, a fast turn repeats the step, up to ten, and a working pace stays at one.
    /// See <see cref="Utils.DialFeel"/>.
    /// </summary>
    public bool Accelerate
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool ShouldSerializeAccelerate() => Accelerate;

    private CommandBinding _rotaryLeftCommand = rotaryLeftCommand;
    private CommandBinding _rotaryRightCommand = rotaryRightCommand;
    
    public CommandBinding RotaryLeftCommand
    {
        get => _rotaryLeftCommand;
        set
        {
            if (Equals(value, _rotaryLeftCommand)) return;
            _rotaryLeftCommand = value;
            OnPropertyChanged(nameof(RotaryLeftCommand));
        }
    }

    public CommandBinding RotaryRightCommand
    {
        get => _rotaryRightCommand;
        set
        {
            if (Equals(value, _rotaryRightCommand)) return;
            _rotaryRightCommand = value;
            OnPropertyChanged(nameof(RotaryRightCommand));
        }
    }

    /// <summary>
    /// Press sequence run instead of <see cref="LoupedeckButton.Command"/> while fn is on.
    /// Null keeps the normal press. Omitted when null, so older dials load unchanged.
    /// </summary>
    [ObservableProperty]
    [JsonProperty("FnCommand", NullValueHandling = NullValueHandling.Ignore)]
    public partial CommandBinding FnCommand { get; set; }

    /// <summary>Turn-left sequence run instead of <see cref="RotaryLeftCommand"/> while fn is on.
    /// Null keeps the normal turn. Omitted when null.</summary>
    [ObservableProperty]
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public partial CommandBinding FnRotaryLeftCommand { get; set; }

    /// <summary>Turn-right sequence run instead of <see cref="RotaryRightCommand"/> while fn is on.
    /// Null keeps the normal turn. Omitted when null.</summary>
    [ObservableProperty]
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public partial CommandBinding FnRotaryRightCommand { get; set; }

    /// <summary>
    /// <see cref="TouchButton.Index"/> of a wheel's <see cref="Canvas"/>. Not a grid slot; it only
    /// identifies the canvas in snapshots and logs.
    /// </summary>
    public const int WheelCanvasIndex = 1000;

    private TouchButton _canvas;

    /// <summary>
    /// Custom layout of this dial's own screen (the Loupedeck CT's centre wheel), as a layer
    /// canvas edited like a touch button. Null means the automatic layout: the label, and the
    /// adjustment command's arc and value when it has one, drawn the way LoupixDeck always has.
    /// Persisted only when set, so configs without one load and save unchanged. Each wheel mode
    /// has its own.
    /// </summary>
    [JsonProperty("Canvas", NullValueHandling = NullValueHandling.Ignore)]
    public TouchButton Canvas
    {
        get => _canvas;
        set
        {
            if (ReferenceEquals(_canvas, value)) return;
            _canvas = value;
            OnPropertyChanged(nameof(Canvas));
            OnPropertyChanged(nameof(HasCustomCanvas));
        }
    }

    /// <summary>True when <see cref="Canvas"/> replaces the automatic layout.</summary>
    [JsonIgnore]
    public bool HasCustomCanvas => _canvas != null;

    /// <summary>
    /// Post-load wiring for <see cref="Canvas"/>: the deserializer builds its layers without
    /// going through the setters, so their change handlers have to be attached afterwards, the
    /// same as <see cref="TouchButton.RewireLayerHandlers"/> for grid keys.
    /// </summary>
    public void RewireAfterLoad()
    {
        _canvas?.RewireLayerHandlers();
        DialLabel?.RewireLayerHandlers();
        SplitCanvas?.RewireLayerHandlers();
        EnsureSegments();
        foreach (var segment in Segments)
            segment?.RewireAfterLoad();
    }

    /// <summary><see cref="TouchButton.Index"/> of a <see cref="DialLabel"/>; only an identifier.</summary>
    public const int DialLabelCanvasIndex = 1020;

    /// <summary>
    /// Live S dial label: a narrow layer canvas drawn over the left edge of the touch key next to
    /// this dial while <see cref="LoupedeckConfig.DialLabelsEnabled"/> is on. Belongs to the rotary
    /// page, so it changes with the dial page, and has no command of its own. Null until the user
    /// edits it; persisted only when set, so configs without one load and save unchanged.
    /// </summary>
    [ObservableProperty]
    [JsonProperty("DialLabel", NullValueHandling = NullValueHandling.Ignore)]
    public partial TouchButton DialLabel { get; set; }

    /// <summary>
    /// Symbol id (see <see cref="SymbolLibrary"/>) drawn for this knob on a segmented side strip.
    /// Null or empty means no icon. Written only when set, so configs without one load and save
    /// unchanged.
    /// </summary>
    [ObservableProperty]
    [JsonProperty("StripIcon", NullValueHandling = NullValueHandling.Ignore)]
    public partial string StripIcon { get; set; }

    /// <summary>
    /// Whether this knob's value is drawn as a bar or an arc on a segmented side strip. Written
    /// only when not <see cref="StripIndicatorStyle.Bar"/>; missing in older JSON means the bar.
    /// </summary>
    [ObservableProperty]
    public partial StripIndicatorStyle StripIndicator { get; set; }

    public bool ShouldSerializeStripIndicator() => StripIndicator != StripIndicatorStyle.Bar;

    /// <summary>The strip indicator color used before the user picks one (the bar's light grey).</summary>
    public static readonly Color DefaultStripAccent = Color.FromRgb(0xE0, 0xE0, 0xE0);

    /// <summary>
    /// Color of the strip indicator fill and icon on a segmented side strip. Written only when
    /// it differs from <see cref="DefaultStripAccent"/>, so older configs load and save unchanged.
    /// </summary>
    [ObservableProperty]
    public partial Color StripAccentColor { get; set; } = DefaultStripAccent;

    public bool ShouldSerializeStripAccentColor() => StripAccentColor != DefaultStripAccent;

    /// <summary>
    /// Whether this knob's value text is drawn on a segmented side strip. Off leaves the indicator
    /// and the label. Written only when off; missing in older JSON means shown.
    /// </summary>
    [ObservableProperty]
    public partial bool StripShowValue { get; set; } = true;

    public bool ShouldSerializeStripShowValue() => !StripShowValue;

    /// <summary>The color of the label and value text before the user picks one.</summary>
    public static readonly Color DefaultStripTextColor = Colors.White;

    /// <summary>
    /// Color of the label and value text in this knob's segment on a segmented side strip. Written
    /// only when it differs from <see cref="DefaultStripTextColor"/>, so older configs load and save
    /// unchanged.
    /// </summary>
    [ObservableProperty]
    public partial Color StripTextColor { get; set; } = DefaultStripTextColor;

    public bool ShouldSerializeStripTextColor() => StripTextColor != DefaultStripTextColor;

    /// <summary>The size of the label and value text before the user picks one, in device pixels.</summary>
    public const int DefaultStripTextSize = 11;

    /// <summary>The smallest text size the editor offers for the strip.</summary>
    public const int MinStripTextSize = 8;

    /// <summary>The largest text size the editor offers for the strip.</summary>
    public const int MaxStripTextSize = 24;

    /// <summary>
    /// Size of the label and value text in this knob's segment on a segmented side strip, in device
    /// pixels. Written only when it differs from <see cref="DefaultStripTextSize"/>; missing in older
    /// JSON means the default.
    /// </summary>
    public int StripTextSize
    {
        get;
        set => SetProperty(ref field, Math.Clamp(value, MinStripTextSize, MaxStripTextSize));
    } = DefaultStripTextSize;

    public bool ShouldSerializeStripTextSize() => StripTextSize != DefaultStripTextSize;

    /// <summary>
    /// Whether this knob's segment on a segmented side strip shows the dial (label, icon, value)
    /// or the key image of its <see cref="StripTapCommand"/>. Written only when not
    /// <see cref="StripSegmentLook.Dial"/>; missing in older JSON means the dial.
    /// </summary>
    [ObservableProperty]
    public partial StripSegmentLook StripLook { get; set; }

    public bool ShouldSerializeStripLook() => StripLook != StripSegmentLook.Dial;

    /// <summary>
    /// Command sequence run when this knob's segment of a segmented side strip is tapped. Null or
    /// empty keeps the default tap behaviour (the segment's plugin session, if any). Written only
    /// when set, so configs without one load and save unchanged.
    /// </summary>
    [ObservableProperty]
    [JsonProperty("StripTapCommand", NullValueHandling = NullValueHandling.Ignore)]
    public partial CommandBinding StripTapCommand { get; set; }

    /// <summary>
    /// Strip-tap sequence run instead of <see cref="StripTapCommand"/> while fn is on.
    /// Null keeps the normal tap. Omitted when null.
    /// </summary>
    [ObservableProperty]
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public partial CommandBinding FnStripTapCommand { get; set; }

    // ───────── Split wheel screen (PluginSdk #30) ─────────

    /// <summary>
    /// <see cref="TouchButton.Index"/> of the first segment canvas; segment <c>n</c> uses this
    /// plus <c>n</c>. Like <see cref="WheelCanvasIndex"/>, only an identifier.
    /// </summary>
    public const int WheelSegmentCanvasIndex = 1001;

    /// <summary><see cref="TouchButton.Index"/> of <see cref="SplitCanvas"/>; only an identifier.</summary>
    public const int WheelSplitCanvasIndex = 1010;

    /// <summary>
    /// The layers a split wheel shows on all segments: a canvas the size of the whole wheel screen,
    /// drawn unclipped, each layer behind the segments or over them
    /// (<see cref="Layers.LayerBase.BehindSegments"/>). Its background colour, when on, fills the
    /// screen behind everything. Null until the appearance editor creates it; persisted only when
    /// set. Not drawn while the wheel is unsplit.
    /// </summary>
    [ObservableProperty]
    [JsonProperty("SplitCanvas", NullValueHandling = NullValueHandling.Ignore)]
    public partial TouchButton SplitCanvas { get; set; }

    /// <summary>
    /// How this wheel mode splits the wheel screen into pressable segments. Only the Loupedeck
    /// CT's centre wheel uses it. Written only when split, so configs without a split load and
    /// save unchanged; missing in older JSON means <see cref="WheelSplitMode.None"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSplit))]
    public partial WheelSplitMode SplitMode { get; set; }

    public bool ShouldSerializeSplitMode() => SplitMode != WheelSplitMode.None;

    /// <summary>
    /// Whether a split wheel draws the lines between its segments. On by default; written only
    /// when off, so configs without it load and save unchanged.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowSplitDividers { get; set; } = true;

    public bool ShouldSerializeShowSplitDividers() => !ShowSplitDividers;

    partial void OnSplitModeChanged(WheelSplitMode value) => EnsureSegments();

    /// <summary>
    /// The segments of a split wheel, in the order <see cref="WheelSplitGeometry"/> documents. Up
    /// to <see cref="WheelSplitGeometry.MaxSegments"/> are kept even when the current mode uses
    /// fewer, so switching from four segments to two and back keeps the hidden ones. Written only
    /// when there is at least one.
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<WheelSegment> Segments { get; set; } = [];

    public bool ShouldSerializeSegments() => Segments is { Count: > 0 };

    /// <summary>
    /// The commands bound to the dial itself, in resolution order: left, right, then the press
    /// command. A split wheel's press lives on its segments, so its own press command is left out.
    /// </summary>
    public CommandBinding[] DialCommands() =>
        IsSplit ? [RotaryLeftCommand, RotaryRightCommand] : [RotaryLeftCommand, RotaryRightCommand, Command];

    /// <summary>True when the wheel screen is split into segments.</summary>
    [JsonIgnore]
    public bool IsSplit => SplitMode != WheelSplitMode.None;

    /// <summary>Grows <see cref="Segments"/> to the current mode's segment count. Never shrinks it.</summary>
    public void EnsureSegments()
    {
        Segments ??= [];
        for (int i = 0; i < Segments.Count; i++)
            Segments[i] ??= new WheelSegment();

        int needed = WheelSplitGeometry.SegmentCount(SplitMode);
        while (Segments.Count < needed)
            Segments.Add(new WheelSegment());
    }

    /// <summary>
    /// The segments the current mode shows, in order. Empty when the wheel is not split. A
    /// snapshot, safe to enumerate while the editor changes the list.
    /// </summary>
    public IReadOnlyList<WheelSegment> ActiveSegments()
    {
        int count = WheelSplitGeometry.SegmentCount(SplitMode);
        if (count == 0) return [];
        var segments = Segments;
        return segments == null ? [] : segments.Take(count).Select(s => s ?? new WheelSegment()).ToArray();
    }

    /// <summary>
    /// The SDK description of segment <paramref name="index"/>, handed to plugins as
    /// <c>CommandContext.WheelSegment</c>.
    /// </summary>
    public LoupixDeck.PluginSdk.WheelSegmentInfo SegmentInfo(int index) =>
        new((LoupixDeck.PluginSdk.WheelSplitMode)(int)SplitMode, index, WheelSplitGeometry.SegmentCount(SplitMode));

    /// <summary>
    /// The layer canvases currently drawn on the wheel screen, each with the segment it belongs to
    /// (null for the unsplit wheel's own <see cref="Canvas"/> and for <see cref="SplitCanvas"/>).
    /// Canvases of hidden segments and, while split, the unsplit canvas are not included.
    /// </summary>
    public IReadOnlyList<(TouchButton Canvas, WheelSegment Segment, int Index)> VisibleCanvases()
    {
        if (!IsSplit)
            return _canvas == null ? [] : [(_canvas, null, -1)];

        var result = new List<(TouchButton, WheelSegment, int)>();
        if (SplitCanvas is { } shared)
            result.Add((shared, null, -1));
        var segments = ActiveSegments();
        for (int i = 0; i < segments.Count; i++)
        {
            if (segments[i].Canvas is { } canvas)
                result.Add((canvas, segments[i], i));
        }

        return result;
    }

    private SKBitmap _renderedImage;

    // Retired, not disposed on swap: the UI preview converter may still be copying the
    // previous bitmap. Same bounded-generations scheme as TouchButton.RenderedImage.
    private readonly Queue<SKBitmap> _retiredImages = new();
    private const int RetainedRenderedGenerations = 3;

    /// <summary>
    /// Last frame drawn to this dial's own screen — only the Loupedeck CT's centre wheel has
    /// one — mirrored so the device view can show it. Null for every other dial. Runtime-only.
    /// </summary>
    [JsonIgnore]
    public SKBitmap RenderedImage
    {
        get => _renderedImage;
        set
        {
            if (ReferenceEquals(value, _renderedImage)) return;

            lock (SkiaRenderGate.Sync)
            {
                var old = _renderedImage;
                _renderedImage = value;
                if (old != null)
                    _retiredImages.Enqueue(old);
                while (_retiredImages.Count > RetainedRenderedGenerations)
                    _retiredImages.Dequeue().Dispose();
            }

            OnPropertyChanged(nameof(RenderedImage));
        }
    }
}
