using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.LoupedeckDevice;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services;
using LoupixDeck.Services.Commands;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.Base;
using LoupixDeck.ViewModels.CommandPicker;

namespace LoupixDeck.ViewModels;

public partial class SimpleButtonSettingsViewModel : DialogViewModelBase<SimpleButton, DialogResult>, IAsyncInitViewModel, ICommandChain
{
    public override void Initialize(SimpleButton parameter)
    {
        ButtonData = parameter;

        // Remember the runtime active state and edit it; restored on Cleanup so the editor's
        // state-switching does not leave the button on a non-default state at runtime.
        _originalActiveStateId = ButtonData?.ActiveStateId ?? Guid.Empty;
        RefreshStateBadges();
        _selectedState = ButtonData?.ActiveState;

        LoadSegments();

        OnPropertyChanged(nameof(States));
        OnPropertyChanged(nameof(SelectedState));
        OnPropertyChanged(nameof(CanDeleteState));
        OnPropertyChanged(nameof(AreStatesLocked));
        OnPropertyChanged(nameof(CanEditStates));
        OnPropertyChanged(nameof(ResetOnRestart));
        OnPropertyChanged(nameof(ResetOnWorkspaceChange));
        OnPropertyChanged(nameof(ButtonLabel));
        OnPropertyChanged(nameof(ButtonData));
        OnPropertyChanged(nameof(IsFnKey));
        WatchFnProfile();
        NotifyCommandChanged();
    }

    private readonly ICommandBuilder _commandBuilder;
    private readonly IMenuTreeBuilder _menuTreeBuilder;
    private readonly ICommandRegistry _commandRegistry;
    private readonly Services.Companion.ICommandLockService _commandLock;
    private readonly IDialogService _dialogService;
    private readonly Services.Commands.ICommandParameterOptions _parameterOptions;
    private readonly Services.Commands.ICommandStateMaterializer _stateMaterializer;
    private readonly LoupedeckConfig _config;
    private readonly Registry.DeviceRegistry.DeviceInfo _deviceInfo;
    private Profile _fnProfile;

    public SimpleButton ButtonData { get; set; }

    /// <summary>Friendly label for the physical button id, displayed 0-based like the enum
    /// (BUTTON0 → "Button 0"), so it matches the round buttons printed ○, 1, 2, … on the
    /// Loupedeck Live/CT and the Razer Stream Controller (issue #555).</summary>
    public string ButtonLabel
    {
        get
        {
            // The MX Creative Keypad's two buttons carry arrows, not numbers.
            if (_deviceInfo?.DeviceType == typeof(LoupedeckDevice.Device.MxCreativeKeypadDevice))
            {
                switch (ButtonData?.Id)
                {
                    case Constants.ButtonType.BUTTON0:
                        return Localization.Loc.Tr("MxKeypad_LeftButton");
                    case Constants.ButtonType.BUTTON1:
                        return Localization.Loc.Tr("MxKeypad_RightButton");
                }
            }

            var id = ButtonData?.Id.ToString();
            if (id != null && id.StartsWith("BUTTON") && int.TryParse(id["BUTTON".Length..], out var n))
                return $"Button {n}";
            return id?.Replace("BUTTON", "Button ") ?? "Button";
        }
    }

    /// <summary>False on a device whose simple buttons have no light, so there is no colour to choose.</summary>
    public bool HasLedColor => _deviceInfo?.Geometry.HasLedButtons ?? true;

    public ObservableCollection<MenuEntry> SystemCommandMenus { get; set; }
    public MenuEntry CurrentMenuEntry { get; set; }

    /// <summary>The card-based command picker (issue #171), projecting
    /// <see cref="SystemCommandMenus"/> into its sectioned category grid.</summary>
    public CommandPickerViewModel CommandPicker { get; }

    /// <summary>The button's command chain as individual, editable cards. The raw
    /// <see cref="LoupedeckButton.Command"/> string stays the persisted source of truth;
    /// this collection is a view over it that is recomposed on every edit.</summary>
    public ObservableCollection<CommandSegment> Commands { get; } = [];

    public IRelayCommand ClearCommandCommand => field ??= Relay.Create(ClearCommandOnly);

    /// <summary>True when the sequence being edited has a command. Follows <see cref="EditingFn"/>.</summary>
    public bool HasCommand => EditingFn
        ? !CommandBinding.IsNullOrEmpty(ButtonData?.ActiveState?.FnCommand)
        : !CommandBinding.IsNullOrEmpty(ButtonData?.Command);

    /// <summary>When true, the strip edits the fn binding instead of the normal command.</summary>
    [ObservableProperty]
    public partial bool EditingFn { get; set; }

    partial void OnEditingFnChanged(bool value)
    {
        LoadSegments();
        NotifyCommandChanged();
    }

    /// <summary>The fn layer is a Loupedeck CT feature. Other devices keep their own button states.</summary>
    public bool SupportsFn => _deviceInfo?.DeviceType == typeof(LoupedeckDevice.Device.LoupedeckCtDevice);

    /// <summary>True for either CT fn key, the only place Hold/Latch is chosen.</summary>
    public bool IsFnKey =>
        SupportsFn && ButtonData != null &&
        ButtonData.Id is Constants.ButtonType.CT_FN_L or Constants.ButtonType.CT_FN_R;

    /// <summary>
    /// True when this button can have an fn binding that a press can reach. An fn key without
    /// its own command is the modifier and swallows every press, so its fn binding would never
    /// run (#782). An fn key with a command still runs its fn binding while the other fn key
    /// holds the layer.
    /// </summary>
    public bool CanEditFn =>
        SupportsFn && !(IsFnKey && CommandBinding.IsNullOrEmpty(ButtonData?.Command));

    /// <summary>Hold is the default: the shift lasts only while the fn key is down.</summary>
    public bool FnHold
    {
        get => _config?.ActiveProfile?.FnLatch != true;
        set
        {
            if (value && _config?.ActiveProfile != null)
                _config.ActiveProfile.FnLatch = false;
        }
    }

    /// <summary>Latch stays on until the fn key is pressed again.</summary>
    public bool FnLatchMode
    {
        get => _config?.ActiveProfile?.FnLatch == true;
        set
        {
            if (value && _config?.ActiveProfile != null)
                _config.ActiveProfile.FnLatch = true;
        }
    }

    /// <summary>The LED colour of buttons with an fn binding while the layer is on.</summary>
    public Avalonia.Media.Color FnLedColor
    {
        get => _config?.ActiveProfile?.FnLedColor ?? Profile.DefaultFnLedColor;
        set
        {
            if (_config?.ActiveProfile != null)
                _config.ActiveProfile.FnLedColor = value;
        }
    }

    /// <summary>While fn is on, LED buttons without an fn binding do nothing.</summary>
    public bool FnSkipUnbound
    {
        get => _config?.ActiveProfile?.FnSkipUnbound == true;
        set
        {
            if (_config?.ActiveProfile != null)
                _config.ActiveProfile.FnSkipUnbound = value;
        }
    }

    /// <summary>Both fn keys pressed together lock fn and block the wheel swipes (#782).</summary>
    public bool FnChordLock
    {
        get => _config?.ActiveProfile?.FnChordLock == true;
        set
        {
            if (_config?.ActiveProfile != null)
                _config.ActiveProfile.FnChordLock = value;
        }
    }

    private void WatchFnProfile()
    {
        Profile profile = _config?.ActiveProfile;
        if (!ReferenceEquals(_fnProfile, profile))
        {
            if (_fnProfile != null)
                _fnProfile.PropertyChanged -= OnFnProfileChanged;
            _fnProfile = profile;
            if (_fnProfile != null)
                _fnProfile.PropertyChanged += OnFnProfileChanged;
        }

        RaiseFnProfileProperties();
    }

    private void OnFnProfileChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Profile.FnLatch) or nameof(Profile.FnLedColor) or nameof(Profile.FnSkipUnbound)
            or nameof(Profile.FnChordLock))
            RaiseFnProfileProperties();
    }

    private void RaiseFnProfileProperties()
    {
        OnPropertyChanged(nameof(FnHold));
        OnPropertyChanged(nameof(FnLatchMode));
        OnPropertyChanged(nameof(FnLedColor));
        OnPropertyChanged(nameof(FnSkipUnbound));
        OnPropertyChanged(nameof(FnChordLock));
    }

    // ───────── States ─────────

    private Guid _originalActiveStateId;
    private readonly IButtonStateService _buttonStates;

    /// <summary>The button's states, shown in the States list.</summary>
    public ObservableCollection<ButtonState> States => ButtonData?.States;

    private ButtonState _selectedState;

    /// <summary>
    /// The state being edited. Selecting a state makes it the button's active state, so the LED
    /// color picker and the command sequence (which read the active state via the proxy/mirror)
    /// edit it in place.
    /// </summary>
    public ButtonState SelectedState
    {
        get => _selectedState;
        set
        {
            if (ReferenceEquals(_selectedState, value)) return;
            _selectedState = value;
            if (value != null)
            {
                // Switching states mirrors that state's command into ButtonData.Command — a state
                // change, not a command assignment, so it must not reconcile.
                _switchingState = true;
                try { ButtonData?.SetActiveState(value.Id); }
                finally { _switchingState = false; }
            }

            OnPropertyChanged(nameof(SelectedState));
            OnPropertyChanged(nameof(CanDeleteState));
            OnPropertyChanged(nameof(ButtonData)); // re-read ButtonColor proxy

            // Rebuild the command-sequence cards from the now-active state's command.
            LoadSegments();
            NotifyCommandChanged();
        }
    }

    /// <summary>
    /// True while the assigned command owns the states: it created them, and the plugin drives
    /// which one is active, so the editor locks state management.
    /// </summary>
    public bool AreStatesLocked => ButtonData?.HasCommandOwnedStates == true;

    /// <summary>Inverse of <see cref="AreStatesLocked"/>, for the view's IsEnabled bindings.</summary>
    public bool CanEditStates => !AreStatesLocked;

    /// <summary>At least two states are needed before one can be deleted.</summary>
    public bool CanDeleteState => ButtonData?.States is { Count: > 1 } && CanEditStates;

    /// <summary>The transition kinds shown in the picker (label via TransitionKindLabelConverter).</summary>
    public IReadOnlyList<StateTransitionKind> TransitionKinds { get; } =
        (StateTransitionKind[])Enum.GetValues(typeof(StateTransitionKind));

    public bool ResetOnRestart
    {
        get => ButtonData?.ResetOnRestart ?? true;
        set
        {
            if (ButtonData == null || ButtonData.ResetOnRestart == value) return;
            ButtonData.ResetOnRestart = value;
            OnPropertyChanged(nameof(ResetOnRestart));
        }
    }

    public bool ResetOnWorkspaceChange
    {
        get => ButtonData?.ResetOnWorkspaceChange ?? false;
        set
        {
            if (ButtonData == null || ButtonData.ResetOnWorkspaceChange == value) return;
            ButtonData.ResetOnWorkspaceChange = value;
            OnPropertyChanged(nameof(ResetOnWorkspaceChange));
        }
    }

    public IRelayCommand AddStateCommand => field ??= Relay.Create(AddState);
    public IRelayCommand DuplicateStateCommand => field ??= Relay.Create(DuplicateState);
    public IRelayCommand DeleteStateCommand => field ??= Relay.Create(DeleteState);
    public IRelayCommand MoveStateUpCommand => field ??= Relay.Create(MoveStateUp);
    public IRelayCommand MoveStateDownCommand => field ??= Relay.Create(MoveStateDown);
    public IRelayCommand SetDefaultStateCommand => field ??= Relay.Create(SetDefaultStateSelected);
    public IRelayCommand DetachStatesCommand => field ??= Relay.Create(DetachStates);

    /// <summary>Takes the command-created states over, so each state can run its own command.</summary>
    private void DetachStates()
    {
        if (ButtonData == null || !AreStatesLocked) return;

        _stateMaterializer.Detach(ButtonData);
        RefreshAfterStateSync();
    }

    private string GetUniqueStateName(string baseName)
    {
        var states = ButtonData?.States;
        if (states == null) return baseName;
        bool Exists(string name) => states.Any(s => string.Equals(s.Name, name, StringComparison.Ordinal));
        if (!Exists(baseName)) return baseName;
        var index = 1;
        while (Exists($"{baseName} {index}")) index++;
        return $"{baseName} {index}";
    }

    private void AddState()
    {
        if (ButtonData?.States == null || AreStatesLocked) return;
        var state = new ButtonState { Name = GetUniqueStateName("State") };
        ButtonData.States.Add(state);
        RefreshStateBadges();
        SelectedState = state;
        OnPropertyChanged(nameof(CanDeleteState));
    }

    private static readonly Newtonsoft.Json.JsonSerializerSettings StateCloneSettings = CreateStateCloneSettings();

    private static Newtonsoft.Json.JsonSerializerSettings CreateStateCloneSettings()
    {
        var settings = new Newtonsoft.Json.JsonSerializerSettings();
        settings.Converters.Add(new Models.Converter.ColorJsonConverter());
        settings.Converters.Add(new Models.Layers.LayerJsonConverter());
        return settings;
    }

    private void DuplicateState()
    {
        if (ButtonData?.States == null || SelectedState == null || AreStatesLocked) return;
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(SelectedState, StateCloneSettings);
        var clone = Newtonsoft.Json.JsonConvert.DeserializeObject<ButtonState>(json, StateCloneSettings);
        if (clone == null) return;

        clone.Id = Guid.NewGuid();
        clone.IsDefault = false;
        clone.Name = GetUniqueStateName(SelectedState.Name);

        var insertAt = ButtonData.States.IndexOf(SelectedState) + 1;
        ButtonData.States.Insert(insertAt, clone);
        RefreshStateBadges();
        SelectedState = clone;
        OnPropertyChanged(nameof(CanDeleteState));
    }

    private void DeleteState()
    {
        var states = ButtonData?.States;
        if (states is not { Count: > 1 } || SelectedState == null || AreStatesLocked) return;

        var removed = SelectedState;
        var idx = states.IndexOf(removed);
        states.Remove(removed);

        if (ButtonData.DefaultStateId == removed.Id)
            ButtonData.DefaultStateId = states[0].Id;
        foreach (var s in states)
        {
            if (s.Transition?.Kind == StateTransitionKind.Specific && s.Transition.TargetStateId == removed.Id)
                s.Transition.TargetStateId = null;
        }

        RefreshStateBadges();
        SelectedState = idx < states.Count ? states[idx] : states[^1];
        OnPropertyChanged(nameof(CanDeleteState));
    }

    private void MoveStateUp()
    {
        var states = ButtonData?.States;
        if (states == null || SelectedState == null || AreStatesLocked) return;
        var idx = states.IndexOf(SelectedState);
        if (idx <= 0) return;
        states.Move(idx, idx - 1);
        RefreshStateBadges();
    }

    private void MoveStateDown()
    {
        var states = ButtonData?.States;
        if (states == null || SelectedState == null || AreStatesLocked) return;
        var idx = states.IndexOf(SelectedState);
        if (idx < 0 || idx >= states.Count - 1) return;
        states.Move(idx, idx + 1);
        RefreshStateBadges();
    }

    private void SetDefaultStateSelected()
    {
        if (ButtonData == null || SelectedState == null || AreStatesLocked) return;
        ButtonData.DefaultStateId = SelectedState.Id;
        RefreshStateBadges();
    }

    private void RefreshStateBadges()
    {
        var states = ButtonData?.States;
        if (states == null) return;
        for (var i = 0; i < states.Count; i++)
        {
            states[i].DisplayIndex = i + 1;
            states[i].IsDefault = states[i].Id == ButtonData.DefaultStateId;
        }
    }

    public SimpleButtonSettingsViewModel(
        ICommandBuilder commandBuilder,
        IMenuTreeBuilder menuTreeBuilder,
        ICommandRegistry commandRegistry,
        Services.Commands.ICommandStateMaterializer stateMaterializer,
        IDialogService dialogService,
        Services.Companion.ICommandLockService commandLock,
        AppPickerViewModel appList,
        LoupedeckConfig config,
        Registry.DeviceRegistry.DeviceInfo deviceInfo,
        IButtonStateService buttonStates = null,
        Services.Commands.ICommandParameterOptions parameterOptions = null)
    {
        AppList = appList;
        _parameterOptions = parameterOptions;
        _buttonStates = buttonStates;
        _commandBuilder = commandBuilder;
        _menuTreeBuilder = menuTreeBuilder;
        _commandRegistry = commandRegistry;
        _commandLock = commandLock;
        _stateMaterializer = stateMaterializer;
        _dialogService = dialogService;
        _config = config;
        _deviceInfo = deviceInfo;

        // Keep the 1-based sequence numbers on the chips in sync with the
        // collection (insert, remove, move, clear, initial load).
        Commands.CollectionChanged += (_, _) => RenumberSegments();

        SystemCommandMenus = new ObservableCollection<MenuEntry>();
        CommandPicker = new CommandPickerViewModel(SystemCommandMenus);
    }

    public async Task InitializeAsync()
    {
        await _menuTreeBuilder.BuildInto(SystemCommandMenus, ButtonTargets.SimpleButton);
    }

    /// <summary>Parses <see cref="LoupedeckButton.Command"/> into editable segment cards.
    /// Does not write back — opening (and closing without edits) leaves the persisted
    /// string byte-for-byte unchanged.</summary>
    private void LoadSegments()
    {
        foreach (var segment in Commands)
            segment.Changed -= OnSegmentChanged;
        Commands.Clear();

        if (ButtonData == null) return;

        CommandBinding source = EditingFn
            ? ButtonData.ActiveState?.FnCommand ?? CommandBinding.Empty
            : ButtonData.Command ?? CommandBinding.Empty;
        foreach (CommandCall call in source)
            Commands.Add(CreateSegment(call));
    }

    /// <summary>Builds a <see cref="CommandSegment"/> from a raw segment, resolving its
    /// <see cref="Commands.Base.CommandInfo"/> when the command name is a known system command.</summary>
    private CommandSegment CreateSegment(CommandCall call)
    {
        var info = _commandRegistry.Get(call.Name)?.Info;
        var owner = info == null ? _commandRegistry.GetMissingPluginOwner(call.Name) : null;
        var segment = CommandSegment.Create(_commandBuilder, _dialogService, info, call, owner,
            info != null ? _commandLock.GetLockHint(call) : null, _parameterOptions);
        segment.Changed += OnSegmentChanged;
        return segment;
    }

    private void OnSegmentChanged(object sender, EventArgs e) => RebuildCommandString();

    /// <summary>Reassigns the 1-based <see cref="CommandSegment.Position"/> shown
    /// on every chip in the sequence strip.</summary>
    private void RenumberSegments()
    {
        for (var i = 0; i < Commands.Count; i++)
            Commands[i].Position = i + 1;
    }

    /// <summary>Recomposes the persisted chain from the current card order/values. Called after
    /// every add / remove / reorder / edit.</summary>
    private void RebuildCommandString()
    {
        if (ButtonData == null) return;

        CommandBinding chain = new(Commands.Where(s => !s.IsBlank).Select(s => s.Call));

        if (EditingFn)
        {
            if (ButtonData.ActiveState != null)
                ButtonData.ActiveState.FnCommand = chain.IsEmpty ? null : chain;
        }
        else
        {
            ButtonData.Command = chain.IsEmpty ? null : chain;
            ReconcileCommandStates();
        }
        NotifyCommandChanged();
    }

    /// <summary>Appends a command (double-click in the tree) to the end of the chain.</summary>
    public void InsertCommand(MenuEntry menuEntry) => InsertCommandAt(menuEntry, Commands.Count);

    /// <summary>Inserts a command (drag from the tree) at the given card index.</summary>
    public void InsertCommandAt(MenuEntry menuEntry, int index)
    {
        if (ButtonData == null || menuEntry == null) return;

        InsertCallAt(_commandBuilder.CreateCallFromMenuEntry(menuEntry), index);
    }

    /// <summary>Inserts the launch command of <paramref name="app"/> (Apps tab) at the given card
    /// index; double-click passes the end of the chain.</summary>
    public void InsertApplicationAt(Services.AppLauncher.InstalledApp app, int index)
    {
        if (ButtonData == null || app == null) return;

        InsertRawAt(Services.AppLauncher.AppAssignment.BuildLaunchCommand(app), index);
    }

    /// <summary>Inserts an already formatted command at the given card index. Returns false when
    /// there was nothing to insert.</summary>
    public bool InsertRawAt(string formattedCommand, int index)
    {
        // A formatted command may hold a whole chain; each of its commands becomes a card.
        int inserted = 0;
        foreach (CommandCall call in CommandBinding.FromLegacy(formattedCommand))
        {
            if (InsertCallAt(call, index + inserted))
                inserted++;
        }

        return inserted > 0;
    }

    /// <summary>Inserts a call at the given card index, exactly as given. Returns false when there
    /// was nothing to insert.</summary>
    public bool InsertCallAt(CommandCall call, int index)
    {
        if (ButtonData == null || call == null || (call.IsText && string.IsNullOrWhiteSpace(call.Text))) return false;

        index = Math.Clamp(index, 0, Commands.Count);
        Commands.Insert(index, CreateSegment(call));
        RebuildCommandString();
        return true;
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

    public void RemoveSegment(CommandSegment segment)
    {
        if (segment == null || !Commands.Remove(segment)) return;
        segment.Changed -= OnSegmentChanged;
        RebuildCommandString();
    }

    public void MoveSegment(int from, int to)
    {
        if (from < 0 || from >= Commands.Count) return;
        to = Math.Clamp(to, 0, Commands.Count - 1);
        if (from == to) return;
        Commands.Move(from, to);
        RebuildCommandString();
    }

    /// <summary>Clears all assigned commands — leaves the button color untouched.</summary>
    public void ClearCommandOnly()
    {
        if (ButtonData == null) return;
        foreach (var segment in Commands)
            segment.Changed -= OnSegmentChanged;
        Commands.Clear();
        if (EditingFn)
        {
            if (ButtonData.ActiveState != null)
                ButtonData.ActiveState.FnCommand = null;
        }
        else
        {
            ButtonData.Command = null;
            ReconcileCommandStates();
        }
        NotifyCommandChanged();
    }

    private void NotifyCommandChanged()
    {
        OnPropertyChanged(nameof(HasCommand));
        OnPropertyChanged(nameof(CanEditFn));
        // A hidden toggle must not keep the editor on the fn binding, e.g. after switching to
        // a state whose fn key has no command.
        if (EditingFn && !CanEditFn)
            EditingFn = false;
    }

    /// <summary>True while the editor switches the edited state, see <see cref="SelectedState"/>.</summary>
    private bool _switchingState;

    /// <summary>
    /// Creates the states of a newly assigned command that declares its own, or releases them
    /// again when that command was removed or replaced.
    /// </summary>
    private void ReconcileCommandStates()
    {
        if (ButtonData == null || _switchingState) return;

        Services.Commands.StateSyncResult result = _stateMaterializer.Reconcile(ButtonData);
        switch (result)
        {
            case Services.Commands.StateSyncResult.Unchanged:
                return;

            case Services.Commands.StateSyncResult.ReleaseRequested:
                EventHandler<StateReleaseRequest> handler = StateReleaseRequested;
                if (handler == null)
                {
                    // No view attached to ask: keep the states, the non-destructive choice.
                    CompleteStateRelease(keepStates: true);
                    return;
                }

                handler(this, new StateReleaseRequest(_stateMaterializer.GetOwnerDisplayName(ButtonData)));
                return;

            default:
                RefreshAfterStateSync();
                return;
        }
    }

    /// <summary>
    /// Raised when the command owning the button's states was removed or replaced. The view asks
    /// the user and answers through <see cref="CompleteStateRelease"/>.
    /// </summary>
    public event EventHandler<StateReleaseRequest> StateReleaseRequested;

    /// <summary>
    /// Applies the user's answer to a <see cref="StateReleaseRequested"/> prompt, then lets a
    /// replacement command that declares states create its own.
    /// </summary>
    public void CompleteStateRelease(bool keepStates)
    {
        if (ButtonData == null) return;

        _stateMaterializer.Release(ButtonData, keepStates);
        _stateMaterializer.Reconcile(ButtonData);
        RefreshAfterStateSync();
    }

    /// <summary>Re-reads everything the state set feeds after it was created or released.</summary>
    private void RefreshAfterStateSync()
    {
        RefreshStateBadges();
        _selectedState = ButtonData?.States.Count > 0 ? ButtonData.States[0] : null;

        OnPropertyChanged(nameof(SelectedState));
        OnPropertyChanged(nameof(AreStatesLocked));
        OnPropertyChanged(nameof(CanEditStates));
        OnPropertyChanged(nameof(CanDeleteState));
        OnPropertyChanged(nameof(ResetOnRestart));
        OnPropertyChanged(nameof(ResetOnWorkspaceChange));
        OnPropertyChanged(nameof(ButtonData));
        LoadSegments();
    }

    /// <summary>Detaches segment handlers — called by the View when the dialog closes.</summary>
    public void Cleanup()
    {
        if (_fnProfile != null)
            _fnProfile.PropertyChanged -= OnFnProfileChanged;
        _fnProfile = null;

        // Restore the runtime active state so editor state-switching is not persisted as the live
        // state (the LED repaints to it on close).
        if (ButtonData != null)
        {
            if (ButtonData.States?.Any(s => s.Id == _originalActiveStateId) == true)
                ButtonData.SetActiveState(_originalActiveStateId);
            else
                ButtonData.ResetToDefaultState();

            // The live state may have moved on while the editor was open (or the command changed),
            // so a command that reports per-button states is asked again.
            _buttonStates?.RefreshState(ButtonData);
        }

        foreach (var segment in Commands)
            segment.Changed -= OnSegmentChanged;

        CommandPicker.Cleanup();
        AppList.StopLoading();
    }
}