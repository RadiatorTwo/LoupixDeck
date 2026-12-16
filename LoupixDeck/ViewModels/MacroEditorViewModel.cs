using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Commands;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Models.Converter;
using LoupixDeck.Models.Macros;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services;
using LoupixDeck.Services.AppLauncher;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.Macros;
using LoupixDeck.ViewModels.Base;
using Newtonsoft.Json;

namespace LoupixDeck.ViewModels;

/// <summary>
/// ViewModel of the visual macro editor. Works on deep copies of the macros and
/// applies every valid change immediately (debounced) back into the
/// <see cref="IMacroManager"/> — there is no explicit save step.
/// </summary>
public partial class MacroEditorViewModel : DialogViewModelBase<DialogResult>, IAsyncInitViewModel
{
    // Serializer used for deep-cloning macros (working copies).
    private static readonly JsonSerializerSettings CloneSettings = new()
    {
        Converters = { new MacroStepJsonConverter() }
    };

    // Editor-only UI state on steps that must not trigger an auto-apply.
    private static readonly HashSet<string> NonPersistedStepProperties =
    [
        nameof(MacroStep.IsEditing),
        nameof(MacroStep.IsDragging),
        nameof(MacroStep.IsSelected),
        nameof(MacroStep.ValueText)
    ];

    private readonly IMacroManager _macroManager;
    private readonly ICommandBuilder _commandBuilder;
    private readonly IMenuTreeBuilder _menuTreeBuilder;
    private readonly MacroRunner _macroRunner;
    private readonly IInputRecorder _inputRecorder;
    private readonly IAppDiscoveryService _appDiscovery;
    private readonly ICustomAppStore _customApps;

    // Launch command of each leaf in the Apps group, built the way the Apps panel builds it,
    // so a target with commas or quotes survives the command parser.
    private readonly Dictionary<MenuEntry, string> _appLaunchCommands = [];

    // Below this gap a recorded pause is dropped as noise rather than a Delay step.
    private const int MinRecordedDelayMs = 5;

    // Debounces persisting while the user is typing; flushed on window close.
    private readonly DispatcherTimer _applyTimer;

    // Counts down before a test run so the user can focus the target window.
    private readonly DispatcherTimer _testTimer;
    private int _testCountdown;
    private CancellationTokenSource _testCts;

    // Editor-local clipboard for copy/paste of steps (deep clones, cross-macro).
    private readonly List<MacroStep> _clipboard = [];

    // Undo/redo over full editor snapshots (JSON of all macros). _currentSnapshot is the
    // last settled state; _suspendTracking silences change handlers while restoring.
    private readonly Stack<string> _undoStack = new();
    private readonly Stack<string> _redoStack = new();
    private string _currentSnapshot;
    private bool _suspendTracking;

    /// <summary>Editable working copies of all macros.</summary>
    public ObservableCollection<Macro> Macros { get; } = [];

    /// <summary>Editable working copies of the variables all macros share (#794).</summary>
    public ObservableCollection<MacroGlobalVariable> GlobalVariables { get; } = [];

    /// <summary>Command tree offered inside CommandStep editors.</summary>
    public ObservableCollection<MenuEntry> SystemCommandMenus { get; } = [];

    private Macro _selectedMacro;

    public Macro SelectedMacro
    {
        get => _selectedMacro;
        set
        {
            if (SetProperty(ref _selectedMacro, value))
            {
                OnPropertyChanged(nameof(HasSelectedMacro));
                OnPropertyChanged(nameof(SelectedStepCount));
                OnPropertyChanged(nameof(HasSelectedSteps));
                OnPropertyChanged(nameof(HasSelectedDelay));
                OnPropertyChanged(nameof(HasBulkActions));
                OnPropertyChanged(nameof(MacroPreview));
            }
        }
    }

    public bool HasSelectedMacro => SelectedMacro != null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationMessage))]
    public partial string ValidationMessage { get; private set; } = string.Empty;

    public bool HasValidationMessage => !string.IsNullOrEmpty(ValidationMessage);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGlobalVariableMessage))]
    public partial string GlobalVariableMessage { get; private set; } = string.Empty;

    public bool HasGlobalVariableMessage => !string.IsNullOrEmpty(GlobalVariableMessage);

    /// <summary>Default delay (ms) applied by the bulk "set / insert delay" actions.</summary>
    [ObservableProperty]
    public partial int BulkDelayMs { get; set; } = 100;

    /// <summary>Number of currently checked steps in the selected macro.</summary>
    public int SelectedStepCount =>
        SelectedMacro?.Steps.Count(s => s.IsSelected) ?? 0;

    public bool HasSelectedSteps => SelectedStepCount > 0;

    /// <summary>True when at least one selected step is a Delay (so "Set Delay" applies).</summary>
    public bool HasSelectedDelay =>
        SelectedMacro?.Steps.Any(static s => s.IsSelected && s is DelayStep) ?? false;

    public bool HasClipboard => _clipboard.Count > 0;

    /// <summary>True when any bulk action row is actionable (selection present or clipboard filled).</summary>
    public bool HasBulkActions => HasSelectedSteps || HasClipboard;

    /// <summary>One-line summary of the selected macro's steps, e.g. "Type 'hi' → Ctrl+C → 100 ms".</summary>
    public string MacroPreview
    {
        get
        {
            var steps = SelectedMacro?.Steps;
            if (steps == null || steps.Count == 0)
                return string.Empty;
            return string.Join("  →  ", steps.Select(StepSummary));
        }
    }

    public bool IsTesting => _testCountdown > 0;

    /// <summary>True while a test macro is actually executing (after the countdown).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestButtonText))]
    [NotifyPropertyChangedFor(nameof(TestIcon))]
    public partial bool IsTestRunning { get; private set; }

    public string TestButtonText =>
        IsTesting ? string.Format(Loc.Tr("MacroEditor_TestCancelFmt"), _testCountdown)
        : Loc.Tr(IsTestRunning ? "MacroEditor_TestStop" : "MacroEditor_Test");

    /// <summary>mdi-stop while a test counts down or runs, else mdi-play.</summary>
    public string TestIcon => IsTesting || IsTestRunning ? "\U000F04DB" : "\U000F040A";

    /// <summary>False on platforms without a recording backend — the button is hidden then.</summary>
    public bool IsRecordingSupported => _inputRecorder.IsSupported;

    public bool IsRecording => _inputRecorder.IsRecording;

    public string RecordButtonText => Loc.Tr(IsRecording ? "MacroEditor_RecordStop" : "MacroEditor_Record");

    /// <summary>mdi-stop while recording, else mdi-record.</summary>
    public string RecordIcon => IsRecording ? "\U000F04DB" : "\U000F044A";

    /// <summary>
    /// App-global hotkey (e.g. "Ctrl+Alt+Esc") that cancels all running macros; empty = off.
    /// Bound directly to the shared macro store, so it persists immediately.
    /// </summary>
    public string StopHotkey
    {
        get => _macroManager.StopHotkey;
        set
        {
            var normalized = value?.Trim() ?? string.Empty;
            if (_macroManager.StopHotkey == normalized)
                return;
            _macroManager.StopHotkey = normalized; // persists + reconfigures the hotkey service
            OnPropertyChanged();
        }
    }

    /// <summary>When on, gaps between recorded key events become Delay steps.</summary>
    [ObservableProperty]
    public partial bool CaptureRecordedDelays { get; set; } = true;

    public IRelayCommand AddMacroCommand { get; }
    public IRelayCommand RemoveMacroCommand { get; }
    public IRelayCommand AddStepCommand { get; }
    public IRelayCommand DuplicateStepCommand { get; }
    public IRelayCommand SelectAllStepsCommand { get; }
    public IRelayCommand ClearSelectionCommand { get; }
    public IRelayCommand DuplicateSelectedCommand { get; }
    public IRelayCommand CopySelectedCommand { get; }
    public IRelayCommand PasteStepsCommand { get; }
    public IRelayCommand DeleteSelectedCommand { get; }
    public IRelayCommand SetDelayOnSelectedCommand { get; }
    public IRelayCommand InsertDelayAfterSelectedCommand { get; }
    public IRelayCommand TestMacroCommand { get; }
    public IRelayCommand ToggleRecordingCommand { get; }
    public IRelayCommand UndoCommand { get; }
    public IRelayCommand RedoCommand { get; }

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public MacroEditorViewModel(IMacroManager macroManager, ICommandBuilder commandBuilder,
        IMenuTreeBuilder menuTreeBuilder, MacroRunner macroRunner, IInputRecorder inputRecorder,
        IAppDiscoveryService appDiscovery, ICustomAppStore customApps)
    {
        _macroManager = macroManager;
        _commandBuilder = commandBuilder;
        _menuTreeBuilder = menuTreeBuilder;
        _macroRunner = macroRunner;
        _inputRecorder = inputRecorder;
        _appDiscovery = appDiscovery;
        _customApps = customApps;

        foreach (var macro in macroManager.Macros)
        {
            var clone = DeepClone(macro);
            Attach(clone);
            Macros.Add(clone);
        }

        foreach (MacroGlobalVariable variable in macroManager.GlobalVariables)
        {
            MacroGlobalVariable clone = CloneVariable(variable);
            clone.PropertyChanged += GlobalVariable_PropertyChanged;
            GlobalVariables.Add(clone);
        }

        SelectedMacro = Macros.FirstOrDefault();

        Macros.CollectionChanged += Macros_CollectionChanged;
        GlobalVariables.CollectionChanged += GlobalVariables_CollectionChanged;

        _applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _applyTimer.Tick += (_, _) =>
        {
            _applyTimer.Stop();
            Apply();
        };

        _testTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _testTimer.Tick += TestTimer_Tick;

        AddMacroCommand = new RelayCommand(AddMacro);
        RemoveMacroCommand = new RelayCommand(RemoveMacro);
        AddStepCommand = new RelayCommand<string>(AddStep);
        DuplicateStepCommand = new RelayCommand<MacroStep>(DuplicateStep);
        SelectAllStepsCommand = new RelayCommand(SelectAllSteps);
        ClearSelectionCommand = new RelayCommand(ClearSelection);
        DuplicateSelectedCommand = new RelayCommand(DuplicateSelected);
        CopySelectedCommand = new RelayCommand(CopySelected);
        PasteStepsCommand = new RelayCommand(PasteSteps);
        DeleteSelectedCommand = new RelayCommand(DeleteSelected);
        SetDelayOnSelectedCommand = new RelayCommand(SetDelayOnSelected);
        InsertDelayAfterSelectedCommand = new RelayCommand(InsertDelayAfterSelected);
        TestMacroCommand = new RelayCommand(ToggleTest);
        ToggleRecordingCommand = new RelayCommand(ToggleRecording);
        UndoCommand = new RelayCommand(Undo);
        RedoCommand = new RelayCommand(Redo);

        // Baseline snapshot so the first edit has something to undo back to.
        _currentSnapshot = SerializeSnapshot();
    }

    public async Task InitializeAsync()
    {
        // TouchButton offers the richest command set for CommandStep editors.
        await _menuTreeBuilder.BuildInto(SystemCommandMenus, ButtonTargets.TouchButton);
        AddAppsGroup();
    }

    /// <summary>
    /// Adds the installed applications as an "Apps" group to the command tree (issue #707), so a
    /// CommandStep can launch one without typing its target. The group shows at once and fills in
    /// when the scan completes; a cold scan walks thousands of files.
    /// </summary>
    private void AddAppsGroup()
    {
        if (!_appDiscovery.IsSupported && _customApps.Apps.Count == 0)
            return;

        MenuEntry group = new(Loc.Tr("MacroEditor_Apps"), string.Empty) { IsLoading = true };
        SystemCommandMenus.Add(group);
        _ = FillAppsGroupAsync(group);
    }

    private async Task FillAppsGroupAsync(MenuEntry group)
    {
        IReadOnlyList<InstalledApp> scanned = [];
        try
        {
            scanned = await _appDiscovery.GetAppsAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MacroEditor] Application scan failed: {ex.Message}");
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // Apps added by hand come first, as in the Apps panel: the scan missed them.
            foreach (InstalledApp app in _customApps.Apps.Concat(scanned))
            {
                MenuEntry leaf = new(app.Name, LaunchAppCommand.CommandName, group.Name);
                _appLaunchCommands[leaf] = AppAssignment.BuildLaunchCommand(app);
                group.Children.Add(leaf);
            }

            group.IsLoading = false;
            if (group.Children.Count == 0)
                SystemCommandMenus.Remove(group);
        });
    }

    private void AddMacro()
    {
        var macro = new Macro { Name = GenerateMacroName() };
        Macros.Add(macro);
        SelectedMacro = macro;
    }

    private void RemoveMacro()
    {
        if (SelectedMacro == null)
            return;

        var index = Macros.IndexOf(SelectedMacro);
        Macros.Remove(SelectedMacro);
        SelectedMacro = Macros.Count > 0 ? Macros[Math.Min(index, Macros.Count - 1)] : null;
    }

    [RelayCommand]
    private void AddGlobalVariable()
    {
        const string baseName = "variable";
        string name = baseName;
        int counter = 2;
        while (GlobalVariables.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)))
            name = $"{baseName}{counter++}";

        GlobalVariables.Add(new MacroGlobalVariable { Name = name });
    }

    [RelayCommand]
    private void RemoveGlobalVariable(MacroGlobalVariable variable)
    {
        GlobalVariables.Remove(variable);
    }

    private void AddStep(string stepType)
    {
        if (SelectedMacro == null || !Enum.TryParse<MacroStepType>(stepType, out var type))
            return;

        MacroStep step = type switch
        {
            MacroStepType.Text => new TextStep(),
            MacroStepType.KeyCombination => new KeyCombinationStep(),
            MacroStepType.Delay => new DelayStep(),
            MacroStepType.KeyDown => new KeyDownStep(),
            MacroStepType.KeyUp => new KeyUpStep(),
            MacroStepType.Mouse => new MouseStep(),
            MacroStepType.Command => new CommandStep(),
            MacroStepType.RepeatStart => new RepeatStartStep(),
            MacroStepType.RepeatEnd => new RepeatEndStep(),
            MacroStepType.SetVariable => new SetVariableStep(),
            MacroStepType.If => new IfStep(),
            MacroStepType.Else => new ElseStep(),
            MacroStepType.EndIf => new EndIfStep(),
            MacroStepType.WaitForCondition => new WaitForConditionStep(),
            MacroStepType.Prompt => new PromptStep(),
            MacroStepType.PasteText => new PasteTextStep(),
            _ => null
        };

        if (step == null)
            return;

        step.IsEditing = true;
        SelectedMacro.Steps.Add(step);
    }

    public void RemoveStep(MacroStep step)
    {
        SelectedMacro?.Steps.Remove(step);
    }

    /// <summary>
    /// Appends the command built from a menu entry to a CommandStep (double-click
    /// in the step's system-command tree).
    /// </summary>
    public void InsertCommandIntoStep(CommandStep step, MenuEntry menuEntry)
    {
        if (step == null || menuEntry == null)
            return;

        string formattedCommand = _appLaunchCommands.TryGetValue(menuEntry, out string launchCommand)
            ? launchCommand
            : _commandBuilder.CreateCommandFromMenuEntry(menuEntry);
        if (string.IsNullOrEmpty(formattedCommand))
            return;

        step.CommandString = Utils.CommandChain.Append(step.CommandString, formattedCommand);
    }

    // ───────── Step bulk operations ─────────

    /// <summary>Inserts a deep copy of the step right after the original.</summary>
    public void DuplicateStep(MacroStep step)
    {
        var steps = SelectedMacro?.Steps;
        if (step == null || steps == null)
            return;

        var index = steps.IndexOf(step);
        if (index < 0)
            return;

        steps.Insert(index + 1, CloneStep(step));
    }

    private void SelectAllSteps()
    {
        if (SelectedMacro == null)
            return;
        foreach (var step in SelectedMacro.Steps)
            step.IsSelected = true;
    }

    private void ClearSelection()
    {
        if (SelectedMacro == null)
            return;
        foreach (var step in SelectedMacro.Steps)
            step.IsSelected = false;
    }

    private void DuplicateSelected()
    {
        var steps = SelectedMacro?.Steps;
        if (steps == null)
            return;

        // Duplicate the whole selection as one block, inserted after the last selected
        // step (not each entry in place) — matches paste and is what users expect.
        var selected = Selected().ToList();
        if (selected.Count == 0)
            return;

        var insertAt = steps.IndexOf(selected[^1]) + 1;
        foreach (var step in selected)
        {
            var clone = CloneStep(step);
            clone.IsSelected = false;
            steps.Insert(insertAt++, clone);
        }
    }

    private void CopySelected()
    {
        _clipboard.Clear();
        foreach (var step in Selected())
            _clipboard.Add(CloneStep(step));
        OnPropertyChanged(nameof(HasClipboard));
        OnPropertyChanged(nameof(HasBulkActions));
    }

    /// <summary>Pastes clipboard steps after the last selected step, or at the end.</summary>
    private void PasteSteps()
    {
        var steps = SelectedMacro?.Steps;
        if (steps == null || _clipboard.Count == 0)
            return;

        var lastSelected = Selected().LastOrDefault();
        var insertAt = lastSelected != null ? steps.IndexOf(lastSelected) + 1 : steps.Count;

        foreach (var step in steps)
            step.IsSelected = false;

        foreach (var template in _clipboard)
        {
            var clone = CloneStep(template);
            clone.IsSelected = true;
            steps.Insert(insertAt++, clone);
        }
    }

    private void DeleteSelected()
    {
        var steps = SelectedMacro?.Steps;
        if (steps == null)
            return;
        foreach (var step in Selected().ToList())
            steps.Remove(step);
    }

    /// <summary>Sets the duration of every selected Delay step to <see cref="BulkDelayMs"/>.</summary>
    private void SetDelayOnSelected()
    {
        foreach (var delay in Selected().OfType<DelayStep>())
            delay.Milliseconds = BulkDelayMs;
    }

    /// <summary>Inserts a Delay step of <see cref="BulkDelayMs"/> after each selected step.</summary>
    private void InsertDelayAfterSelected()
    {
        var steps = SelectedMacro?.Steps;
        if (steps == null)
            return;

        foreach (var step in Selected().ToList())
        {
            var index = steps.IndexOf(step);
            if (index < 0)
                continue;
            steps.Insert(index + 1, new DelayStep { Milliseconds = BulkDelayMs });
        }
    }

    private IEnumerable<MacroStep> Selected() =>
        SelectedMacro?.Steps.Where(s => s.IsSelected) ?? [];

    // ───────── In-editor test playback ─────────

    private void ToggleTest()
    {
        // Counting down → cancel the countdown.
        if (IsTesting)
        {
            StopTestCountdown();
            return;
        }

        // Macro actually running → stop it.
        if (IsTestRunning)
        {
            _testCts?.Cancel();
            return;
        }

        if (SelectedMacro == null || SelectedMacro.Steps.Count == 0)
            return;

        _testCountdown = 3;
        _testTimer.Start();
        OnPropertyChanged(nameof(IsTesting));
        OnPropertyChanged(nameof(TestButtonText));
        OnPropertyChanged(nameof(TestIcon));
    }

    private void TestTimer_Tick(object sender, EventArgs e)
    {
        _testCountdown--;
        if (_testCountdown > 0)
        {
            OnPropertyChanged(nameof(TestButtonText));
        OnPropertyChanged(nameof(TestIcon));
            return;
        }

        StopTestCountdown();
        RunTest();
    }

    private void StopTestCountdown()
    {
        _testTimer.Stop();
        _testCountdown = 0;
        OnPropertyChanged(nameof(IsTesting));
        OnPropertyChanged(nameof(TestButtonText));
        OnPropertyChanged(nameof(TestIcon));
    }

    private async void RunTest()
    {
        // Run a clone so the live editing copy is never mutated by playback.
        var macro = DeepClone(SelectedMacro);

        _testCts = new CancellationTokenSource();
        IsTestRunning = true;
        try
        {
            await _macroRunner.Run(macro, _testCts.Token);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[MacroEditor] Test run failed: {ex.Message}");
        }
        finally
        {
            IsTestRunning = false;
            _testCts.Dispose();
            _testCts = null;
        }
    }

    /// <summary>Cancels a running/counting-down test (called on window close).</summary>
    public void CancelTest()
    {
        StopTestCountdown();
        _testCts?.Cancel();
    }

    // ───────── Recording ─────────

    private void ToggleRecording()
    {
        if (!_inputRecorder.IsSupported)
            return;

        if (_inputRecorder.IsRecording)
        {
            StopRecording();
            return;
        }

        if (SelectedMacro == null)
            return;

        _inputRecorder.KeyRecorded += OnKeyRecorded;
        _inputRecorder.Start();
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(RecordButtonText));
        OnPropertyChanged(nameof(RecordIcon));
    }

    /// <summary>Stops an active recording (idempotent — safe to call on window close).</summary>
    public void StopRecording()
    {
        if (!_inputRecorder.IsRecording)
            return;

        _inputRecorder.Stop();
        _inputRecorder.KeyRecorded -= OnKeyRecorded;
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(RecordButtonText));
        OnPropertyChanged(nameof(RecordIcon));
    }

    private void OnKeyRecorded(object sender, RecordedKeyEventArgs e)
    {
        // Fired on the recorder's hook thread → marshal onto the UI thread before
        // touching the macro's step collection.
        Dispatcher.UIThread.Post(() =>
        {
            var macro = SelectedMacro;
            if (macro == null)
                return;

            var gapMs = (int)e.SinceLast.TotalMilliseconds;
            if (CaptureRecordedDelays && gapMs >= MinRecordedDelayMs)
                macro.Steps.Add(new DelayStep { Milliseconds = gapMs });

            macro.Steps.Add(e.IsDown
                ? new KeyDownStep { Key = e.KeyName }
                : new KeyUpStep { Key = e.KeyName });
        });
    }

    private static MacroStep CloneStep(MacroStep step)
    {
        var json = JsonConvert.SerializeObject(step, CloneSettings);
        return JsonConvert.DeserializeObject<MacroStep>(json, CloneSettings);
    }

    private static string StepSummary(MacroStep step) => step switch
    {
        TextStep t => $"Type \"{Truncate(t.Text)}\"",
        PasteTextStep p => $"Paste \"{Truncate(p.ValueText)}\"",
        KeyCombinationStep k => string.IsNullOrWhiteSpace(k.Keys) ? "Keys" : k.Keys,
        DelayStep d => $"{d.Milliseconds} ms",
        KeyDownStep kd => $"↓{kd.Key}",
        KeyUpStep ku => $"↑{ku.Key}",
        RepeatStartStep rs => rs.Mode switch
        {
            RepeatMode.Infinite => "Repeat ∞ [",
            RepeatMode.Variable => $"Repeat {rs.CountVariable}× [",
            _ => $"Repeat {rs.Count}× ["
        },
        RepeatEndStep => "]",
        _ => step.ValueText is { Length: > 0 } v ? Truncate(v) : step.TypeText
    };

    private static string Truncate(string value)
    {
        value ??= string.Empty;
        return value.Length <= 20 ? value : value[..20] + "…";
    }

    // ───────── Instant apply ─────────

    private void Macros_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (Macro macro in e.OldItems)
                Detach(macro);
        }

        if (e.NewItems != null)
        {
            foreach (Macro macro in e.NewItems)
                Attach(macro);
        }

        ScheduleApply();
    }

    private void GlobalVariables_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (MacroGlobalVariable variable in e.OldItems ?? Array.Empty<MacroGlobalVariable>())
            variable.PropertyChanged -= GlobalVariable_PropertyChanged;

        foreach (MacroGlobalVariable variable in e.NewItems ?? Array.Empty<MacroGlobalVariable>())
            variable.PropertyChanged += GlobalVariable_PropertyChanged;

        ScheduleApply();
    }

    private void GlobalVariable_PropertyChanged(object sender, PropertyChangedEventArgs e) => ScheduleApply();

    private void Attach(Macro macro)
    {
        macro.PropertyChanged += Macro_PropertyChanged;
        macro.Steps.CollectionChanged += Steps_CollectionChanged;
        foreach (var step in macro.Steps)
            step.PropertyChanged += Step_PropertyChanged;
    }

    private void Detach(Macro macro)
    {
        macro.PropertyChanged -= Macro_PropertyChanged;
        macro.Steps.CollectionChanged -= Steps_CollectionChanged;
        foreach (var step in macro.Steps)
            step.PropertyChanged -= Step_PropertyChanged;
    }

    private void Macro_PropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Macro.Name) || e.PropertyName == nameof(Macro.ExecutionMode))
            ScheduleApply();
    }

    private void Steps_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (MacroStep step in e.OldItems)
                step.PropertyChanged -= Step_PropertyChanged;
        }

        if (e.NewItems != null)
        {
            foreach (MacroStep step in e.NewItems)
                step.PropertyChanged += Step_PropertyChanged;
        }

        RefreshSelectionState();
        OnPropertyChanged(nameof(MacroPreview));
        ScheduleApply();
    }

    private void Step_PropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MacroStep.IsSelected))
        {
            RefreshSelectionState();
            return;
        }

        // Any value change (the data property fires alongside ValueText) refreshes the preview.
        if (e.PropertyName != nameof(MacroStep.IsEditing) &&
            e.PropertyName != nameof(MacroStep.IsDragging))
        {
            OnPropertyChanged(nameof(MacroPreview));
        }

        if (!NonPersistedStepProperties.Contains(e.PropertyName))
            ScheduleApply();
    }

    private void RefreshSelectionState()
    {
        OnPropertyChanged(nameof(SelectedStepCount));
        OnPropertyChanged(nameof(HasSelectedSteps));
        OnPropertyChanged(nameof(HasSelectedDelay));
        OnPropertyChanged(nameof(HasBulkActions));
    }

    /// <summary>
    /// Validates immediately (for instant feedback at the name box) and schedules a
    /// debounced apply. Invalid working sets are never pushed to the manager — the
    /// last valid state stays persisted until the input is fixed.
    /// </summary>
    private void ScheduleApply()
    {
        // Restoring a snapshot must not feed its own mutations back into the history.
        if (_suspendTracking)
            return;

        _applyTimer.Stop();

        if (!Validate())
            return;

        _applyTimer.Start();
    }

    private void Apply()
    {
        // Push clones so the manager never shares instances with the editor's working set.
        _macroManager.ReplaceAll(Macros.Select(DeepClone), GlobalVariables.Select(CloneVariable));
        RecordSnapshot();
    }

    /// <summary>Persists a pending (debounced) apply. Called when the editor window closes.</summary>
    public void FlushPendingChanges()
    {
        if (!_applyTimer.IsEnabled)
            return;

        _applyTimer.Stop();

        if (Validate())
            Apply();
    }

    // ───────── Undo / redo ─────────

    private void RecordSnapshot()
    {
        var snapshot = SerializeSnapshot();
        if (snapshot == _currentSnapshot)
            return;

        _undoStack.Push(_currentSnapshot);
        _redoStack.Clear();
        _currentSnapshot = snapshot;
        RaiseUndoRedoState();
    }

    private void Undo()
    {
        SettlePending();
        if (_undoStack.Count == 0)
            return;

        _redoStack.Push(_currentSnapshot);
        _currentSnapshot = _undoStack.Pop();
        RestoreSnapshot(_currentSnapshot);
        RaiseUndoRedoState();
    }

    private void Redo()
    {
        SettlePending();
        if (_redoStack.Count == 0)
            return;

        _undoStack.Push(_currentSnapshot);
        _currentSnapshot = _redoStack.Pop();
        RestoreSnapshot(_currentSnapshot);
        RaiseUndoRedoState();
    }

    /// <summary>Flushes a debounced edit into history so undo steps back from it, not over it.</summary>
    private void SettlePending()
    {
        if (!_applyTimer.IsEnabled)
            return;

        _applyTimer.Stop();
        if (Validate())
            Apply();
    }

    /// <summary>Rebuilds the working macros from a snapshot and re-syncs manager + selection.</summary>
    private void RestoreSnapshot(string snapshot)
    {
        var selectedName = SelectedMacro?.Name;
        MacroSettings state = JsonConvert.DeserializeObject<MacroSettings>(snapshot, CloneSettings);

        _suspendTracking = true;
        Macros.CollectionChanged -= Macros_CollectionChanged;
        try
        {
            foreach (var macro in Macros)
                Detach(macro);
            Macros.Clear();

            foreach (Macro macro in state.Macros)
            {
                Attach(macro);
                Macros.Add(macro);
            }

            // One by one instead of Clear(): a reset event would not name the removed entries.
            while (GlobalVariables.Count > 0)
                GlobalVariables.RemoveAt(GlobalVariables.Count - 1);
            foreach (MacroGlobalVariable variable in state.GlobalVariables)
                GlobalVariables.Add(variable);
        }
        finally
        {
            Macros.CollectionChanged += Macros_CollectionChanged;
            _suspendTracking = false;
        }

        SelectedMacro = Macros.FirstOrDefault(m => m.Name == selectedName) ?? Macros.FirstOrDefault();

        // Mirror the restored state into the manager (bypassing the debounce).
        _macroManager.ReplaceAll(Macros.Select(DeepClone), GlobalVariables.Select(CloneVariable));

        OnPropertyChanged(nameof(MacroPreview));
        RefreshSelectionState();
        ValidationMessage = string.Empty;
        GlobalVariableMessage = string.Empty;
    }

    private void RaiseUndoRedoState()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    /// <summary>The undoable editor state: all macros and the global variables.</summary>
    private string SerializeSnapshot() => JsonConvert.SerializeObject(
        new MacroSettings { Macros = Macros.ToList(), GlobalVariables = GlobalVariables.ToList() }, CloneSettings);

    private static MacroGlobalVariable CloneVariable(MacroGlobalVariable variable) =>
        new() { Name = variable.Name, InitialValue = variable.InitialValue };

    // Both checks always run, so each message is up to date.
    private bool Validate() => ValidateGlobalVariables() & ValidateMacros();

    private bool ValidateGlobalVariables()
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (MacroGlobalVariable variable in GlobalVariables)
        {
            string name = variable.Name?.Trim() ?? string.Empty;
            if (name.Length == 0 || name.IndexOfAny(['{', '}']) >= 0)
            {
                GlobalVariableMessage = Loc.Tr("MacroEditor_GlobalVariableInvalidName");
                return false;
            }

            if (!names.Add(name))
            {
                GlobalVariableMessage = string.Format(Loc.Tr("MacroEditor_GlobalVariableDuplicateFmt"), name);
                return false;
            }
        }

        GlobalVariableMessage = string.Empty;
        return true;
    }

    private bool ValidateMacros()
    {
        foreach (var macro in Macros)
        {
            if (!MacroManager.HasValidNameCharacters(macro.Name))
            {
                ValidationMessage =
                    $"Invalid macro name '{macro.Name}': names must not be empty or contain ( ) , &";
                return false;
            }
        }

        var duplicate = Macros
            .GroupBy(m => m.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);

        if (duplicate != null)
        {
            ValidationMessage = $"Duplicate macro name '{duplicate.Key}'.";
            return false;
        }

        ValidationMessage = string.Empty;
        return true;
    }

    private string GenerateMacroName()
    {
        const string baseName = "New Macro";
        var name = baseName;
        var counter = 2;
        while (Macros.Any(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)))
            name = $"{baseName} {counter++}";
        return name;
    }

    private static Macro DeepClone(Macro macro)
    {
        var json = JsonConvert.SerializeObject(macro, CloneSettings);
        return JsonConvert.DeserializeObject<Macro>(json, CloneSettings);
    }
}
