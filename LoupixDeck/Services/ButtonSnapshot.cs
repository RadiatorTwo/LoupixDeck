using Avalonia.Media;
using LoupixDeck.Models;
using LoupixDeck.Models.Converter;
using LoupixDeck.Models.Layers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LoupixDeck.Services;

/// <summary>
/// Serialize/apply codec for copying a button's content onto another button of the same kind
/// (issue #166). Shared by the copy/paste clipboard and drag &amp; drop. A snapshot is a JSON
/// deep copy with the target-owned identity fields (positional <c>Index</c> / physical <c>Id</c>)
/// stripped, so applying it never moves the target's identity — only its configuration.
/// </summary>
public static class ButtonSnapshot
{
    // Same converter set the config uses, so a snapshot round-trips identically (colors + the
    // polymorphic layer format). SKBitmap fields on the models are [JsonIgnore], so the bitmap
    // converter is only here for parity/safety. Shared with FolderSnapshot.
    internal static readonly JsonSerializerSettings Settings = CreateSettings();
    internal static readonly JsonSerializer Serializer = JsonSerializer.Create(Settings);

    private static JsonSerializerSettings CreateSettings()
    {
        var settings = new JsonSerializerSettings();
        settings.Converters.Add(new ColorJsonConverter());
        settings.Converters.Add(new SKBitmapBase64Converter());
        settings.Converters.Add(new LayerJsonConverter());
        return settings;
    }

    /// <summary>Deep-snapshot <paramref name="source"/> to JSON with its identity fields stripped.
    /// Returns null for a null source.</summary>
    public static string Capture(LoupedeckButton source)
    {
        if (source == null) return null;

        var jo = JObject.FromObject(source, Serializer);

        // Strip the target-owned identity fields so apply never moves them: TouchButton/
        // RotaryButton carry a positional "Index"; SimpleButton carries a physical hardware "Id".
        jo.Remove("Index");
        jo.Remove("Id");

        return jo.ToString(Formatting.None);
    }

    /// <summary>
    /// Like <see cref="Capture"/>, but also leaves out which state is active. The editors' undo
    /// history (issue #622) compares these, so selecting another state to edit is not an edit, and
    /// applying one keeps the state that is showing.
    /// </summary>
    public static string CaptureContent(LoupedeckButton source)
    {
        if (source == null) return null;

        var jo = JObject.FromObject(source, Serializer);
        jo.Remove("Index");
        jo.Remove("Id");
        jo.Remove("ActiveStateId");
        // A stateful button's own command mirrors its active state's; applying the snapshot
        // re-mirrors it from the state that stays active.
        if (source is StatefulButton)
            jo.Remove(nameof(LoupedeckButton.Command));
        return jo.ToString(Formatting.None);
    }

    /// <summary>Apply a snapshot onto <paramref name="target"/> in place (keeps the target
    /// instance, its Index/Id and its ItemChanged subscription), then re-wire and refresh it.</summary>
    public static void Apply(string json, LoupedeckButton target)
    {
        if (target == null || json == null) return;

        try
        {
            JsonConvert.PopulateObject(json, target, Settings);

            // Re-attach the handlers/active-state wiring the JSON converters bypass.
            switch (target)
            {
                case TouchButton touch:
                    touch.RewireLayerHandlers();
                    break;
                case SimpleButton simple:
                    simple.RewireAfterLoad();
                    break;
                case RotaryButton rotary:
                    // Canvas is omitted from the JSON when null, so Populate leaves a target's old
                    // canvas in place; a snapshot without one means "automatic layout".
                    // The same goes for a split wheel's mode and segments, written only when used.
                    JObject snapshot = JObject.Parse(json);
                    if (!snapshot.ContainsKey("Canvas"))
                        rotary.Canvas = null;
                    // Only the CT wheel can be split; a wheel mode pasted onto a side dial is not.
                    if (!snapshot.ContainsKey("SplitMode") ||
                        rotary.Index != LoupedeckDevice.Device.LoupedeckDevice.WheelRotaryIndex)
                        rotary.SplitMode = WheelSplitMode.None;
                    if (!snapshot.ContainsKey("Segments"))
                        rotary.Segments = [];
                    if (!snapshot.ContainsKey("SplitCanvas"))
                        rotary.SplitCanvas = null;
                    if (!snapshot.ContainsKey("ShowSplitDividers"))
                        rotary.ShowSplitDividers = true;
                    if (!snapshot.ContainsKey("DialLabel"))
                        rotary.DialLabel = null;
                    if (!snapshot.ContainsKey("StripIcon"))
                        rotary.StripIcon = null;
                    if (!snapshot.ContainsKey("StripIndicator"))
                        rotary.StripIndicator = StripIndicatorStyle.Bar;
                    if (!snapshot.ContainsKey("StripAccentColor"))
                        rotary.StripAccentColor = RotaryButton.DefaultStripAccent;
                    if (!snapshot.ContainsKey("StripShowValue"))
                        rotary.StripShowValue = true;
                    if (!snapshot.ContainsKey("StripTextColor"))
                        rotary.StripTextColor = RotaryButton.DefaultStripTextColor;
                    if (!snapshot.ContainsKey("StripTextSize"))
                        rotary.StripTextSize = RotaryButton.DefaultStripTextSize;
                    if (!snapshot.ContainsKey("StripLook"))
                        rotary.StripLook = StripSegmentLook.Dial;
                    if (!snapshot.ContainsKey("StripTapCommand"))
                        rotary.StripTapCommand = null;
                    if (!snapshot.ContainsKey("FnCommand"))
                        rotary.FnCommand = null;
                    if (!snapshot.ContainsKey("FnRotaryLeftCommand"))
                        rotary.FnRotaryLeftCommand = null;
                    if (!snapshot.ContainsKey("FnRotaryRightCommand"))
                        rotary.FnRotaryRightCommand = null;
                    if (!snapshot.ContainsKey("FnStripTapCommand"))
                        rotary.FnStripTapCommand = null;
                    // Feel is written only when it differs from one step per click. Populate leaves
                    // a target's old values in place when the snapshot omits them.
                    if (!snapshot.ContainsKey("InvertTurn"))
                        rotary.InvertTurn = false;
                    if (!snapshot.ContainsKey("VibrationEnabled"))
                        rotary.VibrationEnabled = false;
                    if (!snapshot.ContainsKey("VibrationPattern"))
                        rotary.VibrationPattern = LoupedeckDevice.Constants.VibrationPattern.ShortLower;
                    if (!snapshot.ContainsKey("DetentsPerStep"))
                        rotary.DetentsPerStep = 1;
                    if (!snapshot.ContainsKey("StepsPerDetent"))
                        rotary.StepsPerDetent = 1;
                    if (!snapshot.ContainsKey("Accelerate"))
                        rotary.Accelerate = false;
                    if (!snapshot.ContainsKey("WheelBackground"))
                        rotary.WheelBackground.Clear();
                    rotary.RewireAfterLoad();
                    break;
            }
        }
        catch (Exception ex)
        {
            // The target may now be partially populated (Newtonsoft applies properties as it
            // walks the JSON). Still fall through to Refresh() below — leaving the grid/device
            // showing stale content until something unrelated forces a repaint is worse than
            // repainting whatever partial state resulted.
            Console.WriteLine($"[ButtonSnapshot] Apply failed, target may be partially populated: {ex}");
        }

        target.Refresh();
    }

    /// <summary>True when a button/side-display currently holds no user configuration, so it can
    /// be overwritten without asking (issue #166 empty-vs-modified rule).</summary>
    public static bool IsEmpty(LoupedeckButton button)
    {
        switch (button)
        {
            case TouchButton touch:
                return touch.States.Count <= 1
                       && (touch.ActiveState?.Layers?.Count ?? 0) == 0
                       && touch.BackColor == Colors.Black
                       && !touch.VibrationEnabled
                       && CommandBinding.IsNullOrEmpty(touch.Command)
                       && (touch.States == null || touch.States.All(s =>
                           s == null || CommandBinding.IsNullOrEmpty(s.FnCommand)));

            case SimpleButton simple:
                return simple.States.Count <= 1
                       && simple.ButtonColor == Colors.Black
                       && CommandBinding.IsNullOrEmpty(simple.Command)
                       && (simple.States == null || simple.States.All(s =>
                           s == null || CommandBinding.IsNullOrEmpty(s.FnCommand)));

            case RotaryButton rotary:
                return CommandBinding.IsNullOrEmpty(rotary.Command)
                       && CommandBinding.IsNullOrEmpty(rotary.FnCommand)
                       && CommandBinding.IsNullOrEmpty(rotary.RotaryLeftCommand)
                       && CommandBinding.IsNullOrEmpty(rotary.FnRotaryLeftCommand)
                       && CommandBinding.IsNullOrEmpty(rotary.RotaryRightCommand)
                       && CommandBinding.IsNullOrEmpty(rotary.FnRotaryRightCommand)
                       && string.IsNullOrEmpty(rotary.DisplayText)
                       && rotary.Canvas == null
                       && !rotary.IsSplit
                       && rotary.Segments is not { Count: > 0 }
                       && rotary.SplitCanvas == null
                       && rotary.ShowSplitDividers
                       && rotary.DialLabel == null
                       && string.IsNullOrEmpty(rotary.StripIcon)
                       && rotary.StripIndicator == StripIndicatorStyle.Bar
                       && rotary.StripAccentColor == RotaryButton.DefaultStripAccent
                       && rotary.StripShowValue
                       && rotary.StripTextColor == RotaryButton.DefaultStripTextColor
                       && rotary.StripTextSize == RotaryButton.DefaultStripTextSize
                       && rotary.StripLook == StripSegmentLook.Dial
                       && CommandBinding.IsNullOrEmpty(rotary.StripTapCommand)
                       && CommandBinding.IsNullOrEmpty(rotary.FnStripTapCommand)
                       && !rotary.InvertTurn
                       && !rotary.VibrationEnabled
                       && rotary.VibrationPattern == LoupedeckDevice.Constants.VibrationPattern.ShortLower
                       && rotary.DetentsPerStep == 1
                       && rotary.StepsPerDetent == 1
                       && !rotary.Accelerate
                       && !rotary.WheelBackground.HasStill;

            default:
                return button == null;
        }
    }

    /// <summary>True when a touch page holds no user configuration, so a page paste can replace
    /// it without asking (issue #644).</summary>
    public static bool IsEmpty(TouchButtonPage page)
        => page == null
           || (page.TouchButtons.All(IsEmpty)
               && page.ParkedKeys.Count == 0
               && !page.HasAnyWallpaper
               && page.LandscapeWallpaper is null or { IsEmpty: true }
               && IsEmpty(page.TouchButtonWrap)
               && page.WheelModes.Count <= 1
               && page.WheelModes.All(IsEmpty));

    /// <summary>True when a rotary page holds no user configuration, so a page paste can replace
    /// it without asking (issue #644).</summary>
    public static bool IsEmpty(RotaryButtonPage page)
        => page == null
           || (page.RotaryButtons.All(IsEmpty)
               && page.StripMode == StripMode.Segmented
               && (page.StripCanvas == null || IsEmpty(page.StripCanvas))
               && (page.StripSegmentCommands ?? []).All(CommandBinding.IsNullOrEmpty)
               && IsEmpty(page.SimpleButtonWrap)
               && IsEmpty(page.KnobLeftWrap)
               && IsEmpty(page.KnobRightWrap)
               && IsEmpty(page.KnobPressWrap));

    private static bool IsEmpty(CommandWrap wrap)
        => wrap == null
           || (CommandBinding.IsNullOrEmpty(wrap.PreCommands) && CommandBinding.IsNullOrEmpty(wrap.PostCommands));
}
