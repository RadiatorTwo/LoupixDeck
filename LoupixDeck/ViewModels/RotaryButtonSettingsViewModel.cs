using LoupixDeck.Localization;
using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.LoupedeckDevice;
using LoupixDeck.Models;
using LoupixDeck.Models.Converter;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services;
using LoupixDeck.Services.Commands;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.Base;
using LoupixDeck.ViewModels.CommandPicker;
using WheelSplitMode = LoupixDeck.Models.WheelSplitMode;

namespace LoupixDeck.ViewModels;

public partial class RotaryButtonSettingsViewModel : DialogViewModelBase<RotaryButton, DialogResult>, IAsyncInitViewModel
{
    public override void Initialize(RotaryButton parameter)
    {
        if (ButtonData != null)
            ButtonData.PropertyChanged -= ButtonData_PropertyChanged;

        ButtonData = parameter;
        BuildSlots();

        // The first slot is the default double-click target.
        SetActiveSlot(RotaryLeftSlot);

        if (ButtonData != null)
            ButtonData.PropertyChanged += ButtonData_PropertyChanged;

        UpdatePreview();

        History?.Dispose();
        History = ButtonData == null
            ? null
            : new ButtonEditHistory(() => ButtonSnapshot.CaptureContent(ButtonData), ApplyHistoryStep);
        OnPropertyChanged(nameof(History));
    }

    /// <summary>Undo/redo of the edits made in this editor (issue #622).</summary>
    public ButtonEditHistory History { get; private set; }

    // The command strips write straight into the button; every other edit raises PropertyChanged.
    private void ButtonData_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RotaryButton.StripIcon):
                OnPropertyChanged(nameof(StripIconGlyph));
                OnPropertyChanged(nameof(StripIconFontFamily));
                OnPropertyChanged(nameof(StripIconImage));
                OnPropertyChanged(nameof(HasStripIcon));
                break;
            case nameof(RotaryButton.StripIndicator):
                // Undo/redo and paste change the button directly; bring the picker along.
                SelectedStripIndicator = StripIndicatorOptions.FirstOrDefault(o => o.Style == ButtonData.StripIndicator)
                                         ?? StripIndicatorOptions[0];
                break;
            case nameof(RotaryButton.StripTextSize):
                OnPropertyChanged(nameof(StripTextSize));
                break;
            case nameof(RotaryButton.StripLook):
                SelectedStripLook = StripLookOptions.FirstOrDefault(o => o.Look == ButtonData.StripLook)
                                    ?? StripLookOptions[0];
                break;
            case nameof(RotaryButton.DetentsPerStep):
            case nameof(RotaryButton.StepsPerDetent):
            case nameof(RotaryButton.Accelerate):
                // Undo, paste and Clear write the button directly. A combo change sets these
                // itself and must not be overwritten mid-write.
                if (!_syncingFeel)
                    SyncDialFeel();
                break;
        }

        History?.NotifyChanged();

        // The device strip, and with it the preview, shows the edit at once rather than on close.
        if (ShowStripStyle)
            RequestStripRefresh();
    }

    // ───────── Side strip: mode, preview ─────────

    private RotaryButtonPage _stripPage;
    private bool _closed;
    private int _segmentWidth;
    private int _segmentHeight;
    private RotarySide _stripSide;
    private Func<Task> _refreshStrip;
    private Func<Task> _openStripEditor;

    /// <summary>Scale of the segment preview over its device size.</summary>
    private const float PreviewScale = 3f;

    /// <summary>
    /// Tells the editor which side strip this dial's segment is on: the rotary
    /// <paramref name="page"/> that owns the strip mode, the size of one segment, a callback that
    /// redraws the strip, and one that opens the strip editor. Call before <see cref="Initialize"/>.
    /// Without it the editor treats the strip as in Dial labels mode.
    /// </summary>
    public void ConfigureStrip(RotaryButtonPage page, RotarySide side, int segmentWidth, int segmentHeight,
        Func<Task> refreshStrip, Func<Task> openStripEditor)
    {
        _stripPage = page;
        _stripSide = side;
        _segmentWidth = segmentWidth;
        _segmentHeight = segmentHeight;
        _refreshStrip = refreshStrip;
        _openStripEditor = openStripEditor;

        if (_stripPage != null)
            _stripPage.PropertyChanged += StripPage_PropertyChanged;
    }

    private void StripPage_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(RotaryButtonPage.StripMode)) return;

        OnStripModeChanged();
    }

    /// <summary>Brings the strip-dependent parts of the editor up to the page's current mode.</summary>
    private void OnStripModeChanged()
    {
        OnPropertyChanged(nameof(ShowStripStyle));
        OnPropertyChanged(nameof(ShowStripModeHint));
        OnPropertyChanged(nameof(StripModeHint));
        NotifyPreviewPanel();

        // The strip tap runs only in Dial labels mode, so its strip cannot stay the target.
        if (!ShowStripStyle && ReferenceEquals(ActiveSlot, StripTapSlot))
            SetActiveSlot(RotaryLeftSlot);

        UpdatePreview();
    }

    /// <summary>
    /// True while this dial's side strip shows the dial labels. Without a strip page (no side strips,
    /// or the opener did not say) it counts as Dial labels, as before strip modes existed.
    /// </summary>
    public bool IsDialLabelsMode => _stripPage == null || _stripPage.StripMode == StripMode.Segmented;

    /// <summary>
    /// True while this dial's side strip is in another mode: the label style and the strip tap belong
    /// to Dial labels mode, so the editor points to the strip editor instead.
    /// </summary>
    public bool ShowStripModeHint => HasSideStrips && !IsWheel && !IsDialLabelsMode;

    /// <summary>The hint shown instead of the strip style, naming the strip's current mode.</summary>
    public string StripModeHint => _stripPage == null
        ? string.Empty
        : Loc.Tr("RotaryButton_StripModeHintFmt", StripModeLabelConverter.Label(_stripPage.StripMode));

    /// <summary>Opens the editor of the side strip this dial sits next to.</summary>
    [RelayCommand]
    private async Task OpenStripEditorAsync()
    {
        if (_openStripEditor == null) return;

        await _openStripEditor();
        OnStripModeChanged();
    }

    /// <summary>
    /// The dial's segment of the side strip, three times its device size, on black like the touch
    /// button editor's preview: no wallpaper behind it. A dial with a turn command shows a sample
    /// value, so the indicator is visible while styling. Null outside Dial labels mode.
    /// </summary>
    [ObservableProperty]
    public partial SkiaSharp.SKBitmap PreviewImage { get; set; }

    /// <summary>
    /// True when the dial has something to preview: the CT wheel's screen, or a side dial's strip
    /// segment (or the hint for a strip in another mode). A dial without either (the Live S, a device
    /// without side strips) hides the preview panel and the command picker takes its width.
    /// </summary>
    public bool ShowPreviewPanel => IsWheel || ShowStripStyle || ShowStripModeHint;

    /// <summary>Grid column of the command picker: beside the preview, or in its place.</summary>
    public int PickerColumn => ShowPreviewPanel ? 2 : 1;

    /// <summary>Columns the command picker spans: two when it takes the preview's place.</summary>
    public int PickerColumnSpan => ShowPreviewPanel ? 1 : 2;

    private void NotifyPreviewPanel()
    {
        OnPropertyChanged(nameof(ShowPreviewPanel));
        OnPropertyChanged(nameof(PickerColumn));
        OnPropertyChanged(nameof(PickerColumnSpan));
    }

    /// <summary>Redraws <see cref="PreviewImage"/> from the dial's label and style.</summary>
    private void UpdatePreview()
    {
        if (_closed) return;

        SkiaSharp.SKBitmap old = PreviewImage;
        PreviewImage = RenderPreview();

        // The image converter copies the pixels when the property changes, so the old one is free.
        old?.Dispose();
    }

    private SkiaSharp.SKBitmap RenderPreview()
    {
        if (!ShowStripStyle || ButtonData == null || _segmentWidth <= 0 || _segmentHeight <= 0) return null;

        RotaryButton dial = ButtonData;
        AdjustmentValue? sample = HasTurnCommand(dial) ? PreviewValue : null;
        using SkiaSharp.SKBitmap own = BitmapHelper.RenderRotaryStrip(1, _ => dial.DisplayText, null,
            _segmentWidth, _segmentHeight, _stripSide, valueFor: _ => sample, drawBackground: false,
            styleFor: _ => BitmapHelper.StripSegmentStyle.From(dial));
        return BitmapHelper.RenderStripSegmentPreview(own, 0, 1, PreviewScale);
    }

    /// <summary>The sample value the preview shows for a dial with a turn command.</summary>
    private static readonly AdjustmentValue PreviewValue = new(0.65, "65 %");

    /// <summary>True when the dial has a turn command, which is what can report a value.</summary>
    private static bool HasTurnCommand(RotaryButton dial) =>
        !CommandBinding.IsNullOrEmpty(dial.RotaryLeftCommand) || !CommandBinding.IsNullOrEmpty(dial.RotaryRightCommand);

    private bool _stripRefreshRunning;
    private bool _stripRefreshAgain;

    /// <summary>
    /// Redraws the side strip on the device. A burst of edits (a color picker drag) runs one redraw
    /// at a time and one more for the edits made meanwhile.
    /// </summary>
    private async void RequestStripRefresh()
    {
        if (_stripRefreshRunning)
        {
            _stripRefreshAgain = true;
            return;
        }

        _stripRefreshRunning = true;
        try
        {
            do
            {
                _stripRefreshAgain = false;
                if (_refreshStrip != null)
                    await _refreshStrip();
                UpdatePreview();
            } while (_stripRefreshAgain);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RotaryButtonSettings] Strip refresh failed: {ex.Message}");
        }
        finally
        {
            _stripRefreshRunning = false;
        }
    }

    /// <summary>
    /// Puts recorded content back onto the button and rebuilds the command strips from it, keeping
    /// the strip that was the double-click target.
    /// </summary>
    private void ApplyHistoryStep(string content)
    {
        int active = Slots.ToList().IndexOf(ActiveSlot);
        foreach (var slot in Slots)
            slot.Cleanup();

        ButtonSnapshot.Apply(content, ButtonData);

        ActiveSlot = null;
        BuildSlots();
        SetActiveSlot(active >= 0 && active < Slots.Count ? Slots[active] : RotaryLeftSlot);
    }

    /// <summary>When true, the strips edit the fn bindings instead of the normal commands.</summary>
    [ObservableProperty]
    public partial bool EditingFn { get; set; }

    partial void OnEditingFnChanged(bool value)
    {
        if (ButtonData == null || RotaryLeftSlot == null) return;
        foreach (CommandSequenceSlot slot in Slots)
            slot.Cleanup();
        BuildSlots();
    }

    /// <summary>The fn layer is a Loupedeck CT feature.</summary>
    public bool SupportsFn => _deviceInfo?.DeviceType == typeof(LoupedeckDevice.Device.LoupedeckCtDevice);

    /// <summary>Creates the command strips and the split picker from the button's current content.</summary>
    private void BuildSlots()
    {
        string Title(string key) => EditingFn ? $"{Loc.Tr("Fn_Mark")} · {Loc.Tr(key)}" : Loc.Tr(key);
        RotaryLeftSlot = new CommandSequenceSlot(Title("Gesture_RotateLeft"), _commandBuilder, _commandRegistry, _commandLock, _dialogService,
            () => EditingFn ? ButtonData.FnRotaryLeftCommand ?? CommandBinding.Empty : ButtonData.RotaryLeftCommand,
            v =>
            {
                if (EditingFn)
                    ButtonData.FnRotaryLeftCommand = CommandBinding.IsNullOrEmpty(v) ? null : v;
                else
                    ButtonData.RotaryLeftCommand = v;
            }, _parameterOptions);
        RotaryRightSlot = new CommandSequenceSlot(Title("Gesture_RotateRight"), _commandBuilder, _commandRegistry, _commandLock, _dialogService,
            () => EditingFn ? ButtonData.FnRotaryRightCommand ?? CommandBinding.Empty : ButtonData.RotaryRightCommand,
            v =>
            {
                if (EditingFn)
                    ButtonData.FnRotaryRightCommand = CommandBinding.IsNullOrEmpty(v) ? null : v;
                else
                    ButtonData.RotaryRightCommand = v;
            }, _parameterOptions);
        ButtonPressSlot = new CommandSequenceSlot(Title("Slot_ButtonPress"), _commandBuilder, _commandRegistry, _commandLock, _dialogService,
            () => EditingFn ? ButtonData.FnCommand ?? CommandBinding.Empty : ButtonData.Command,
            v =>
            {
                if (EditingFn)
                    ButtonData.FnCommand = CommandBinding.IsNullOrEmpty(v) ? null : v;
                else
                    ButtonData.Command = v;
            }, _parameterOptions);
        // An empty tap sequence is stored as null so the dial keeps no StripTapCommand key.
        StripTapSlot = new CommandSequenceSlot(Title("Slot_StripTap"), _commandBuilder, _commandRegistry, _commandLock, _dialogService,
            () => (EditingFn ? ButtonData.FnStripTapCommand : ButtonData.StripTapCommand) ?? CommandBinding.Empty,
            v =>
            {
                if (EditingFn)
                    ButtonData.FnStripTapCommand = CommandBinding.IsNullOrEmpty(v) ? null : v;
                else
                    ButtonData.StripTapCommand = CommandBinding.IsNullOrEmpty(v) ? null : v;
            }, _parameterOptions);

        Slots = [RotaryLeftSlot, RotaryRightSlot, ButtonPressSlot, StripTapSlot];

        // Only the CT's centre wheel has a screen to split.
        SplitOptions = IsWheel ? WheelSplitOption.All() : [];
        SelectedSplitOption = SplitOptions.FirstOrDefault(o => o.Mode == ButtonData.SplitMode) ?? SplitOptions.FirstOrDefault();
        RebuildSegmentEditors();

        SelectedStripIndicator = StripIndicatorOptions.FirstOrDefault(o => o.Style == ButtonData.StripIndicator)
                                 ?? StripIndicatorOptions[0];
        SelectedStripLook = StripLookOptions.FirstOrDefault(o => o.Look == ButtonData.StripLook)
                            ?? StripLookOptions[0];
        SyncDialFeel();

        OnPropertyChanged(nameof(IsWheel));
        OnPropertyChanged(nameof(ShowStripStyle));
        OnPropertyChanged(nameof(ShowStripModeHint));
        OnPropertyChanged(nameof(StripModeHint));
        NotifyPreviewPanel();
        OnPropertyChanged(nameof(StripIconGlyph));
        OnPropertyChanged(nameof(StripIconFontFamily));
        OnPropertyChanged(nameof(StripIconImage));
        OnPropertyChanged(nameof(HasStripIcon));
        OnPropertyChanged(nameof(StripTextSize));
        OnPropertyChanged(nameof(SplitOptions));
        OnPropertyChanged(nameof(KnobLabel));
        OnPropertyChanged(nameof(RotaryLeftSlot));
        OnPropertyChanged(nameof(RotaryRightSlot));
        OnPropertyChanged(nameof(ButtonPressSlot));
        OnPropertyChanged(nameof(StripTapSlot));
        OnPropertyChanged(nameof(Slots));
    }

    /// <summary>User-facing label. Displayed 1-based so the first dial reads
    /// "Dial 1"; the underlying Index stays 0-based to match the
    /// System.UpdateButton / GotoRotaryPage index space. The CT's centre wheel is named
    /// as such rather than as a seventh rotary.</summary>
    public string KnobLabel => ButtonData?.Index == LoupedeckDevice.Device.LoupedeckDevice.WheelRotaryIndex
        ? Loc.Tr("TouchButton_CentreWheelTitle")
        : Loc.Tr("RotaryButton_TitleFmt", (ButtonData?.Index ?? 0) + 1);

    /// <summary>True when editing the Loupedeck CT's centre wheel, whose screen can be split.</summary>
    public bool IsWheel => ButtonData?.Index == LoupedeckDevice.Device.LoupedeckDevice.WheelRotaryIndex;

    /// <summary>
    /// True when the connected device has side strips (Live, Razer Stream Controller). Set by the
    /// opener before <see cref="Initialize"/>; the editor cannot tell from the dial alone.
    /// </summary>
    public bool HasSideStrips { get; set; }

    /// <summary>
    /// True for every dial that has a side-strip segment: a side dial of a device with side strips,
    /// never the CT's centre wheel. The strip style (icon, indicator, accent color) and the strip
    /// tap show on a side strip in Dial labels mode, so they are offered only in that mode.
    /// </summary>
    public bool ShowStripStyle => HasSideStrips && !IsWheel && IsDialLabelsMode;

    /// <summary>The indicator styles offered for the strip, labelled in the UI language.</summary>
    public IReadOnlyList<StripIndicatorOption> StripIndicatorOptions { get; } = StripIndicatorOption.All();

    /// <summary>The chosen indicator style; writes through to the button.</summary>
    [ObservableProperty]
    public partial StripIndicatorOption SelectedStripIndicator { get; set; }

    partial void OnSelectedStripIndicatorChanged(StripIndicatorOption value)
    {
        if (ButtonData == null || value == null || ButtonData.StripIndicator == value.Style) return;

        ButtonData.StripIndicator = value.Style;
    }

    /// <summary>The segment looks offered for the strip, labelled in the UI language.</summary>
    public IReadOnlyList<StripLookOption> StripLookOptions { get; } = StripLookOption.All();

    /// <summary>The chosen segment look; writes through to the button.</summary>
    [ObservableProperty]
    public partial StripLookOption SelectedStripLook { get; set; }

    partial void OnSelectedStripLookChanged(StripLookOption value)
    {
        if (ButtonData == null || value == null || ButtonData.StripLook == value.Look) return;

        ButtonData.StripLook = value.Look;
    }

    /// <summary>The turn presets offered for this dial, labelled in the UI language.</summary>
    public IReadOnlyList<DialFeelOption> DialFeelOptions { get; } = DialFeelOption.All();

    /// <summary>
    /// The preset that matches the dial, or null when the stored numbers are a combination the
    /// picker does not offer. Null does not rewrite the dial.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedDialFeelTip))]
    public partial DialFeelOption SelectedDialFeel { get; set; }

    /// <summary>Hover text for the Turn choice. A dial whose numbers match no preset keeps the general hint.</summary>
    public string SelectedDialFeelTip => SelectedDialFeel?.Tip ?? Loc.Tr("RotaryButton_TurnFeelHint");

    private bool _syncingFeel;

    partial void OnSelectedDialFeelChanged(DialFeelOption value)
    {
        if (_syncingFeel || ButtonData == null || value == null || value.Matches(ButtonData))
            return;

        _syncingFeel = true;
        try
        {
            ButtonData.DetentsPerStep = value.DetentsPerStep;
            ButtonData.StepsPerDetent = value.StepsPerDetent;
            ButtonData.Accelerate = value.Accelerate;
        }
        finally
        {
            _syncingFeel = false;
        }
    }

    /// <summary>Points the picker at the preset the dial already has, without writing back.</summary>
    private void SyncDialFeel()
    {
        if (ButtonData == null)
            return;

        _syncingFeel = true;
        try
        {
            SelectedDialFeel = DialFeelOptions.FirstOrDefault(o => o.Matches(ButtonData));
        }
        finally
        {
            _syncingFeel = false;
        }
    }

    /// <summary>True when the dial has a strip icon set.</summary>
    public bool HasStripIcon => !string.IsNullOrEmpty(ButtonData?.StripIcon);

    /// <summary>Glyph of the strip icon for the preview next to the picker button; empty when none or unknown.</summary>
    public string StripIconGlyph =>
        SymbolLibrary.TryGet(ButtonData?.StripIcon ?? string.Empty, out SymbolDefinition def) ? def.Glyph : string.Empty;

    /// <summary>The strip icon's picture when it is an imported pack icon (<c>assets/…</c>); null otherwise.</summary>
    public SkiaSharp.SKBitmap StripIconImage =>
        ButtonData?.StripIcon is { } id && id.StartsWith("assets/", StringComparison.Ordinal) ? _assets?.Load(id) : null;

    /// <summary>Font the preview glyph is drawn in; the symbol's own library, or the default one.</summary>
    public FontFamily StripIconFontFamily =>
        SymbolLibrary.TryGet(ButtonData?.StripIcon ?? string.Empty, out SymbolDefinition def)
            ? def.FontFamily
            : SymbolLibrary.GetFontFamily(SymbolFontLibrary.Mdi);

    /// <summary>Opens the symbol picker and stores the chosen glyph as the dial's strip icon.</summary>
    [RelayCommand]
    private async Task ChooseStripIconAsync()
    {
        if (ButtonData == null) return;

        SymbolPickerRequest request = new SymbolPickerRequest { CurrentSymbolId = ButtonData.StripIcon };
        DialogResult result = await _dialogService.ShowDialogAsync<SymbolPickerViewModel, DialogResult>(
            vm => vm.Initialize(request));

        if (result is not { IsConfirmed: true }) return;

        // A pack icon is imported into the asset store, downscaled like a key's pack icon (#667),
        // and the strip icon names the imported file.
        if (request.SelectedPackIcon is { } packIcon)
        {
            string imported;
            try
            {
                imported = _assets?.ImportDownscaled(packIcon.FullPath, AssetService.IconMaxEdge, "icons");
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[IconPacks] Importing '{packIcon.FullPath}' failed: {ex.Message}");
                return;
            }

            if (!string.IsNullOrEmpty(imported))
                ButtonData.StripIcon = imported;
            return;
        }

        if (request.SelectedSymbol is { } def)
            ButtonData.StripIcon = def.Id;
    }

    /// <summary>Removes the dial's strip icon.</summary>
    [RelayCommand]
    private void ClearStripIcon()
    {
        if (ButtonData != null)
            ButtonData.StripIcon = null;
    }

    /// <summary>Puts the strip accent color back to the default light grey.</summary>
    [RelayCommand]
    private void ResetStripAccent()
    {
        if (ButtonData != null)
            ButtonData.StripAccentColor = RotaryButton.DefaultStripAccent;
    }

    /// <summary>Puts the strip text color back to the default white.</summary>
    [RelayCommand]
    private void ResetStripTextColor()
    {
        if (ButtonData != null)
            ButtonData.StripTextColor = RotaryButton.DefaultStripTextColor;
    }

    /// <summary>Smallest strip text size, for the size field.</summary>
    public decimal MinStripTextSize => RotaryButton.MinStripTextSize;

    /// <summary>Largest strip text size, for the size field.</summary>
    public decimal MaxStripTextSize => RotaryButton.MaxStripTextSize;

    /// <summary>
    /// Size of the label and value text on the strip, as the decimal the size field binds to. Writes
    /// through to the button, which keeps it in range.
    /// </summary>
    public decimal StripTextSize
    {
        get => ButtonData?.StripTextSize ?? RotaryButton.DefaultStripTextSize;
        set
        {
            if (ButtonData != null)
                ButtonData.StripTextSize = (int)Math.Round(value);
        }
    }

    /// <summary>The split modes offered for the wheel screen. Empty for any other dial.</summary>
    public IReadOnlyList<WheelSplitOption> SplitOptions { get; private set; } = [];

    /// <summary>
    /// The chosen split mode. Changing it splits the wheel at once (keeping segments a mode with
    /// fewer of them hides) and swaps the single press strip for one strip per segment.
    /// </summary>
    [ObservableProperty]
    public partial WheelSplitOption SelectedSplitOption { get; set; }

    partial void OnSelectedSplitOptionChanged(WheelSplitOption value)
    {
        if (ButtonData == null || value == null || !IsWheel || ButtonData.SplitMode == value.Mode) return;

        ButtonData.SplitMode = value.Mode;
        RebuildSegmentEditors();
    }

    /// <summary>True while the wheel screen is split: the segment strips replace the press strip.</summary>
    public bool IsSplit => IsWheel && ButtonData?.IsSplit == true;

    /// <summary>One press strip and label per segment of the split wheel, in segment order.</summary>
    public IReadOnlyList<WheelSegmentEditor> SegmentEditors { get; private set; } = [];

    /// <summary>
    /// Recreates the segment strips for the wheel's current split mode and folds them into
    /// <see cref="Slots"/>, so they take part in the active-slot highlight and cleanup.
    /// </summary>
    private void RebuildSegmentEditors()
    {
        foreach (var old in SegmentEditors)
            old.Slot.Cleanup();

        var editors = new List<WheelSegmentEditor>();
        if (IsSplit)
        {
            var segments = ButtonData.ActiveSegments();
            foreach (int i in WheelSegmentEditor.DisplayOrder(ButtonData.SplitMode, segments.Count))
            {
                var segment = segments[i];
                var slot = new CommandSequenceSlot(
                    (EditingFn ? Loc.Tr("Fn_Mark") + " · " : "") +
                    Loc.Tr(WheelSplitGeometry.SegmentNameKey(ButtonData.SplitMode, i)),
                    _commandBuilder, _commandRegistry, _commandLock, _dialogService,
                    () => EditingFn ? segment.FnCommand ?? CommandBinding.Empty : segment.Command, v =>
                    {
                        if (EditingFn)
                            segment.FnCommand = CommandBinding.IsNullOrEmpty(v) ? null : v;
                        else
                            segment.Command = v;
                        History?.NotifyChanged();
                    }, _parameterOptions);
                editors.Add(new WheelSegmentEditor(slot, ButtonData.SplitMode, i));
            }
        }

        SegmentEditors = editors;
        Slots = [RotaryLeftSlot, RotaryRightSlot, ButtonPressSlot, StripTapSlot, .. editors.Select(e => e.Slot)];

        // A strip that went away cannot stay the double-click target.
        if (ActiveSlot != null && !Slots.Contains(ActiveSlot))
        {
            ActiveSlot = null;
            SetActiveSlot(RotaryLeftSlot);
        }

        OnPropertyChanged(nameof(SegmentEditors));
        OnPropertyChanged(nameof(Slots));
        OnPropertyChanged(nameof(IsSplit));
    }

    private readonly ICommandBuilder _commandBuilder;
    private readonly IMenuTreeBuilder _menuTreeBuilder;
    private readonly ICommandRegistry _commandRegistry;
    private readonly Services.Companion.ICommandLockService _commandLock;
    private readonly IDialogService _dialogService;
    private readonly IAssetService _assets;
    private readonly Services.Commands.ICommandParameterOptions _parameterOptions;
    private readonly Registry.DeviceRegistry.DeviceInfo _deviceInfo;

    public RotaryButton ButtonData { get; set; }

    public ObservableCollection<MenuEntry> SystemCommandMenus { get; set; }
    public MenuEntry CurrentMenuEntry { get; set; }

    /// <summary>The card-based command picker (issue #171).</summary>
    public CommandPickerViewModel CommandPicker { get; }

    /// <summary>The three command sequences of a rotary encoder: left turn, right
    /// turn and the knob press. Each is an independent, editable chip pipeline.</summary>
    public CommandSequenceSlot RotaryLeftSlot { get; private set; }
    public CommandSequenceSlot RotaryRightSlot { get; private set; }
    public CommandSequenceSlot ButtonPressSlot { get; private set; }

    /// <summary>The sequence run by a tap on this dial's side-strip segment (side dials only).</summary>
    public CommandSequenceSlot StripTapSlot { get; private set; }

    public IReadOnlyList<CommandSequenceSlot> Slots { get; private set; } = [];

    /// <summary>The slot that a double-clicked command in the tree is appended to.
    /// Set by clicking a sequence strip in the view.</summary>
    public CommandSequenceSlot ActiveSlot { get; private set; }

    public RotaryButtonSettingsViewModel(
        ICommandBuilder commandBuilder,
        IMenuTreeBuilder menuTreeBuilder,
        ICommandRegistry commandRegistry,
        IDialogService dialogService,
        Services.Companion.ICommandLockService commandLock,
        AppPickerViewModel appList,
        IAssetService assets,
        Registry.DeviceRegistry.DeviceInfo deviceInfo,
        Services.Commands.ICommandParameterOptions parameterOptions = null)
    {
        AppList = appList;
        _assets = assets;
        _commandBuilder = commandBuilder;
        _menuTreeBuilder = menuTreeBuilder;
        _commandRegistry = commandRegistry;
        _commandLock = commandLock;
        _dialogService = dialogService;
        _parameterOptions = parameterOptions;
        _deviceInfo = deviceInfo;

        SystemCommandMenus = new ObservableCollection<MenuEntry>();
        CommandPicker = new CommandPickerViewModel(SystemCommandMenus);
    }

    public async Task InitializeAsync()
    {
        await _menuTreeBuilder.BuildInto(SystemCommandMenus, ButtonTargets.RotaryEncoder);
    }

    /// <summary>
    /// The installed applications listed in the Apps tab, scanned the first time the tab is opened.
    /// </summary>
    public AppPickerViewModel AppList { get; }

    private bool _appsLoading;

    private const int AppsTabIndex = 1;

    /// <summary>Index of the selected right-hand tab (0 Commands, 1 Apps).</summary>
    public int RightTabIndex
    {
        get;
        set
        {
            if (!SetProperty(ref field, value)) return;

            // The scan runs the first time the tab is opened, not with every editor.
            if (value == AppsTabIndex && !_appsLoading)
            {
                _appsLoading = true;
                _ = AppList.InitializeAsync();
            }
        }
    }

    /// <summary>
    /// Adds the launch command of <paramref name="app"/> to <paramref name="slot"/> (the active
    /// sequence when null) at <paramref name="index"/> (the end when negative).
    /// </summary>
    public void InsertApplication(Services.AppLauncher.InstalledApp app, CommandSequenceSlot slot = null,
        int index = -1)
    {
        slot ??= ActiveSlot;
        if (app == null || slot == null) return;

        string command = Services.AppLauncher.AppAssignment.BuildLaunchCommand(app);
        slot.InsertRawAt(command, index < 0 ? slot.Commands.Count : index);
    }

    /// <summary>Marks <paramref name="slot"/> as the active double-click target and
    /// clears the highlight on the others.</summary>
    public void SetActiveSlot(CommandSequenceSlot slot)
    {
        if (slot == null || ReferenceEquals(ActiveSlot, slot)) return;

        ActiveSlot = slot;
        foreach (var s in Slots)
            s.IsActive = ReferenceEquals(s, slot);

        OnPropertyChanged(nameof(ActiveSlot));
    }

    /// <summary>Handles a double-clicked tree entry: a command group fills all its
    /// mapped slots at once, any other entry is appended to the active slot.</summary>
    public void InsertCommand(MenuEntry menuEntry)
    {
        if (menuEntry?.RotaryGroup is { Count: > 0 } group)
        {
            ApplyGroup(group);
            return;
        }

        ActiveSlot?.InsertCommand(menuEntry);
    }

    /// <summary>Applies a command group: each rotary action replaces the command of
    /// its matching slot. Actions absent from the map leave their slot untouched.</summary>
    private void ApplyGroup(IReadOnlyDictionary<RotaryAction, CommandBinding> group)
    {
        foreach (var (action, command) in group)
        {
            var slot = action switch
            {
                RotaryAction.CounterClockwise => RotaryLeftSlot,
                RotaryAction.Clockwise => RotaryRightSlot,
                // A split wheel has no single press: a group's press lands on the segment strip
                // the user picked, or nowhere.
                RotaryAction.Press => IsSplit
                    ? SegmentEditors.FirstOrDefault(e => ReferenceEquals(e.Slot, ActiveSlot))?.Slot
                    : ButtonPressSlot,
                _ => null
            };

            slot?.SetCommand(command);
        }
    }

    public void Cleanup()
    {
        if (_stripPage != null)
            _stripPage.PropertyChanged -= StripPage_PropertyChanged;
        _refreshStrip = null;
        _closed = true;
        PreviewImage?.Dispose();
        PreviewImage = null;

        History?.Dispose();
        History = null;
        if (ButtonData != null)
            ButtonData.PropertyChanged -= ButtonData_PropertyChanged;

        foreach (var slot in Slots)
            slot.Cleanup();

        CommandPicker.Cleanup();
        AppList.StopLoading();
    }
}

/// <summary>One entry of the strip indicator choice in the rotary editor.</summary>
public sealed record StripIndicatorOption(StripIndicatorStyle Style, string Label)
{
    public override string ToString() => Label;

    /// <summary>Every indicator style, labelled in the UI language.</summary>
    public static IReadOnlyList<StripIndicatorOption> All() =>
    [
        new(StripIndicatorStyle.Bar, Loc.Tr("RotaryButton_StripIndicatorBar")),
        new(StripIndicatorStyle.Arc, Loc.Tr("RotaryButton_StripIndicatorArc"))
    ];
}

/// <summary>One entry of the strip segment look choice in the rotary editor.</summary>
public sealed record StripLookOption(StripSegmentLook Look, string Label)
{
    public override string ToString() => Label;

    /// <summary>Every segment look, labelled in the UI language.</summary>
    public static IReadOnlyList<StripLookOption> All() =>
    [
        new(StripSegmentLook.Dial, Loc.Tr("RotaryButton_StripLookDial")),
        new(StripSegmentLook.TapCommand, Loc.Tr("RotaryButton_StripLookTap"))
    ];
}

/// <summary>
/// One turn preset in the rotary editor. A stored combination that matches none of these leaves
/// the picker empty and is left as it is.
/// </summary>
public sealed record DialFeelOption(int DetentsPerStep, int StepsPerDetent, bool Accelerate, string Label, string Tip)
{
    public override string ToString() => Label;

    public bool Matches(RotaryButton button) =>
        button.DetentsPerStep == DetentsPerStep
        && button.StepsPerDetent == StepsPerDetent
        && button.Accelerate == Accelerate;

    /// <summary>Every preset, labelled in the UI language.</summary>
    public static IReadOnlyList<DialFeelOption> All() =>
    [
        new(1, 1, false, Loc.Tr("RotaryButton_FeelOriginal"), Loc.Tr("RotaryButton_FeelOriginalTip")),
        new(2, 1, false, Loc.Tr("RotaryButton_FeelSlow2"), Loc.Tr("RotaryButton_FeelSlow2Tip")),
        new(3, 1, false, Loc.Tr("RotaryButton_FeelSlow3"), Loc.Tr("RotaryButton_FeelSlow3Tip")),
        new(1, 2, false, Loc.Tr("RotaryButton_FeelFast2"), Loc.Tr("RotaryButton_FeelFast2Tip")),
        new(1, 3, false, Loc.Tr("RotaryButton_FeelFast3"), Loc.Tr("RotaryButton_FeelFast3Tip")),
        new(1, 1, true, Loc.Tr("RotaryButton_FeelAccel"), Loc.Tr("RotaryButton_FeelAccelTip"))
    ];
}