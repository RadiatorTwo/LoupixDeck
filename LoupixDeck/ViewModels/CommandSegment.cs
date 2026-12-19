using LoupixDeck.Localization;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Commands;
using LoupixDeck.Commands.Base;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services;
using LoupixDeck.Utils;

namespace LoupixDeck.ViewModels;

/// <summary>
/// A single editable parameter of a known command. Rendered as a checkbox (bool),
/// a combo box (enum) or a text box (everything else). The value is kept as a
/// string and fed back into <see cref="ICommandBuilder.BuildCall"/>,
/// which only ever calls <c>ToString()</c> on it.
/// </summary>
[ObservableObject]
public partial class CommandParameter
{
    public string Name { get; }

    /// <summary>The name as shown in the editor. <see cref="Name"/> stays the key the command
    /// string is built from, so a translation never reaches the saved command.</summary>
    public string DisplayName { get; }

    public Type ParameterType { get; }

    public bool IsBool { get; }
    public bool IsEnum { get; }
    public bool IsText => !IsBool && !IsEnum && !IsForm;

    /// <summary>True when the command describes this parameter as a form (see <see cref="Fields"/>).</summary>
    public bool IsForm { get; }

    /// <summary>The form's fields; empty until the command answered, or when it has no form.</summary>
    public ObservableCollection<ParameterFormField> Fields { get; } = [];

    /// <summary>True when there are fields to show.</summary>
    public bool HasForm => Fields.Count > 0;

    /// <summary>The name label is drawn by the row, except for a form, whose fields carry their own.</summary>
    public bool ShowLabel => !IsForm;

    /// <summary>The combo box choices; null for non-enum parameters.</summary>
    public IReadOnlyList<Services.Commands.ParameterOption> Options { get; }

    /// <summary>Two-way bridge for the enum combo box — maps the chosen option onto <see cref="Value"/>.</summary>
    public Services.Commands.ParameterOption SelectedOption
    {
        get => Options?.FirstOrDefault(o => string.Equals(o.Value, _value, StringComparison.OrdinalIgnoreCase));
        set
        {
            // The combo box echoes its selection back when it loads; a value that only differs
            // in case is left as stored, so opening the editor does not rewrite the command.
            if (value != null && !string.Equals(value.Value, _value, StringComparison.OrdinalIgnoreCase))
                Value = value.Value;
        }
    }

    private readonly IDialogService _dialogService;
    private readonly string _picker;

    /// <summary>
    /// True when this parameter can be filled by a dialog instead of typing — the editor then
    /// shows a record button next to the text box.
    /// </summary>
    public bool HasPicker { get; }

    /// <summary>True when the text box takes several lines (<see cref="ParameterPicker.MultiLineText"/>).</summary>
    public bool IsMultiLine { get; }

    /// <summary>Tooltip of the record button; null when the parameter has no picker.</summary>
    public string PickerHint { get; }

    /// <summary>Opens the parameter's picker dialog and stores what it returns.</summary>
    public ICommand PickCommand => field ??= new AsyncRelayCommand(PickValueAsync);

    /// <param name="options">The enum choices this device offers; null offers every enum name.</param>
    public CommandParameter(string name, Type parameterType, string value,
        string picker = null, IDialogService dialogService = null, string ownerPluginId = null,
        IReadOnlyList<Services.Commands.ParameterOption> options = null, bool isForm = false)
    {
        IsForm = isForm;
        Fields.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasForm));
        Name = name;
        // Only plugin parameters are looked up; core parameter names were never translated.
        DisplayName = ownerPluginId == null ? name : LocalizationManager.Instance.TrText(name, ownerPluginId);
        ParameterType = parameterType ?? typeof(string);
        IsBool = ParameterType == typeof(bool);
        IsEnum = ParameterType.IsEnum;
        _value = value ?? string.Empty;
        if (IsEnum)
        {
            List<Services.Commands.ParameterOption> choices = options?.ToList()
                ?? Enum.GetNames(ParameterType).Select(n => new Services.Commands.ParameterOption(n, n)).ToList();
            // A stored value this device does not offer (a command copied from another model)
            // stays visible and selected rather than showing an empty box.
            if (_value.Length > 0 && !choices.Any(o => string.Equals(o.Value, _value, StringComparison.OrdinalIgnoreCase)))
                choices.Add(new Services.Commands.ParameterOption(_value, _value));
            Options = choices;
        }

        _dialogService = dialogService;
        _picker = picker;

        // Without a dialog service there is nothing to open, so the button stays hidden rather
        // than failing when it is pressed.
        HasPicker = dialogService != null && ParameterPicker.IsKeyCapture(picker) && IsText;
        IsMultiLine = IsText && (picker == ParameterPicker.MultiLineText);
        PickerHint = HasPicker ? Loc.Tr("CommandParameter_RecordByPressingKeys") : null;
    }

    // ───────── Form ─────────

    private Func<ParameterFormRequest, string, Task<ParameterForm>> _formProvider;
    private Func<string[]> _currentParameters;

    /// <summary>Counts form requests, so only the answer to the latest one is shown.</summary>
    private int _formVersion;

    /// <summary>Lets the command describe the form; <paramref name="currentParameters"/> reads every
    /// parameter of the segment as it is now.</summary>
    internal void AttachForm(Func<ParameterFormRequest, string, Task<ParameterForm>> provider,
        Func<string[]> currentParameters)
    {
        _formProvider = provider;
        _currentParameters = currentParameters;
    }

    /// <summary>
    /// Asks the command for the form. <paramref name="changedField"/> names the field the user just
    /// changed, or is null to ask for the form afresh.
    /// </summary>
    internal async Task RefreshFormAsync(string changedField = null)
    {
        if (!IsForm || _formProvider == null)
            return;

        int version = ++_formVersion;
        ParameterForm form = await _formProvider(new ParameterFormRequest
        {
            Parameters = _currentParameters(),
            ParameterName = Name,
            Values = ParameterFormValues.Parse(_value),
        }, changedField);

        // A later request has been sent meanwhile; its answer reflects newer values.
        if (version != _formVersion)
            return;

        if (form == null)
        {
            // A failed change keeps the form; a command without a form for these values hides it.
            if (changedField == null)
                ClearFields();
            return;
        }

        ApplyForm(form);
    }

    private void ApplyForm(ParameterForm form)
    {
        Dictionary<string, string> values = new(ParameterFormValues.Parse(_value), StringComparer.Ordinal);
        List<FormField> definitions = form.Fields.Where(f => !string.IsNullOrEmpty(f.Name)).ToList();

        // Keep the field view models when the plugin answers with the same fields, so the one the
        // user types in keeps its focus.
        if (!definitions.Select(d => d.Name).SequenceEqual(Fields.Select(f => f.Name)))
        {
            ClearFields();
            foreach (FormField definition in definitions)
            {
                ParameterFormField field = new(definition.Name, _dialogService);
                field.ValueChanged += OnFieldValueChanged;
                Fields.Add(field);
            }
        }

        for (int i = 0; i < definitions.Count; i++)
        {
            values.TryGetValue(definitions[i].Name, out string stored);
            Fields[i].Apply(definitions[i], stored);
            // A value the plugin set (a default, or one that follows from another field) is stored.
            if (Fields[i].Value.Length > 0 || stored != null)
                values[definitions[i].Name] = Fields[i].Value;
        }

        string json = ParameterFormValues.Format(values);
        if (json != _value)
            Value = json;
    }

    private void ClearFields()
    {
        foreach (ParameterFormField field in Fields)
            field.ValueChanged -= OnFieldValueChanged;
        Fields.Clear();
    }

    private void OnFieldValueChanged(object sender, EventArgs e)
    {
        ParameterFormField field = (ParameterFormField)sender;
        Dictionary<string, string> values = new(ParameterFormValues.Parse(_value), StringComparer.Ordinal)
        {
            [field.Name] = field.Value
        };
        Value = ParameterFormValues.Format(values);
        _ = RefreshFormAsync(field.Name);
    }

    /// <summary>What the collapsed card shows for this parameter: a form shows its field values.</summary>
    public string SummaryValue => IsForm
        ? string.Join(", ", Fields.Count > 0
            ? Fields.Select(f => f.IsChoice ? f.SelectedChoice?.Label ?? f.Value : f.Value)
            : ParameterFormValues.Parse(_value).Values)
        : _value;

    private async Task PickValueAsync()
    {
        if (!HasPicker)
            return;

        KeyCaptureRequest request = new()
        {
            Mode = _picker switch
            {
                ParameterPicker.KeySequence => KeyCaptureMode.Sequence,
                ParameterPicker.Modifiers => KeyCaptureMode.Modifiers,
                _ => KeyCaptureMode.Combination
            }
        };

        DialogResult result = await _dialogService.ShowDialogAsync<KeyCaptureViewModel, DialogResult>(
            vm => vm.Initialize(request));

        if (result is not { IsConfirmed: true } || string.IsNullOrEmpty(request.CapturedKeys))
            return;

        Value = request.CapturedKeys;
    }

    private string _value;
    public string Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayValue));
            OnPropertyChanged(nameof(BoolValue));
            OnPropertyChanged(nameof(SelectedOption));
            OnPropertyChanged(nameof(SummaryValue));
        }
    }

    /// <summary>
    /// What the text box shows. A recorded key value reads as the platform names its keys
    /// (⌘ rather than Win on macOS) while <see cref="Value"/> keeps the stored tokens.
    /// </summary>
    public string DisplayValue
    {
        get => HasPicker ? KeyComboFormatter.ForDisplay(_value) : _value;
        set => Value = HasPicker ? KeyComboFormatter.FromDisplay(value) : value;
    }

    /// <summary>Two-way bridge for the bool checkbox — parses/serialises <see cref="Value"/>.</summary>
    public bool BoolValue
    {
        get => bool.TryParse(_value, out var b) && b;
        set => Value = value ? "True" : "False";
    }
}

/// <summary>
/// One link in a touch button's command chain, shown as a card in the editor.
/// Known commands expose structured <see cref="Parameters"/>; unknown/shell
/// commands fall back to a single free-text field (<see cref="ShellText"/>).
///
/// Note on the first ("Target") parameter: it is rendered as a plain text field
/// (or an enum combo when the type is an enum), not as a populated dropdown of
/// live device/scene values — those are plugin-specific and not retrievable
/// generically without a plugin round-trip.
///
/// A known command is stored as a structured <see cref="CommandCall"/> once it is edited, so its
/// values keep commas, parentheses, line breaks and surrounding spaces exactly. Until then, and for
/// shell or unknown commands, the call stays as it was loaded.
/// </summary>
[ObservableObject]
public partial class CommandSegment
{
    private readonly ICommandBuilder _commandBuilder;
    private readonly CommandInfo _info;

    /// <summary>Raised whenever the rebuilt command text changes (parameter edit,
    /// shell-text edit). The owning view model recomposes the chained string.</summary>
    public event EventHandler Changed;

    public bool IsKnown => _info != null;
    public string CommandName { get; }

    /// <summary>Fallback label: the command's display name for known commands, and the
    /// placeholder shown for a shell segment whose text is still empty.</summary>
    private readonly string _displayName;

    /// <summary>Chip label. A shell segment shows the command text the user is typing,
    /// so the chip stays in sync with the free-text editor.</summary>
    public string DisplayName => (IsKnown || string.IsNullOrWhiteSpace(ShellText))
        ? _displayName
        : IsUnavailable ? Loc.Tr("Command_UnavailableChip", ShellText) : ShellText;

    /// <summary>Title of the segment's card in the Parameters tab. Unlike <see cref="DisplayName"/> it
    /// does not repeat a shell command's text, which the field below it shows. A command of a missing
    /// plugin is titled with its own name.</summary>
    public string CardTitle => !IsKnown && IsUnavailable ? CommandName : _displayName;

    public ObservableCollection<CommandParameter> Parameters { get; } = [];

    /// <summary>
    /// Set when the command belongs to a plugin that is not available: the editor says so instead of
    /// presenting it as a plain shell command. The command text itself is kept unchanged.
    /// </summary>
    public string UnavailableHint { get; private init; }

    public bool IsUnavailable => UnavailableHint != null;

    /// <summary>The current call of this segment. It is replaced only by an edit, so a segment
    /// that is opened and left alone hands back the call it was created from.</summary>
    public CommandCall Call { get; private set; }

    /// <summary>True for a free-text segment without text; it is left out of the chain.</summary>
    public bool IsBlank => Call.IsText && string.IsNullOrWhiteSpace(Call.Text);

    private CommandSegment(ICommandBuilder commandBuilder, CommandInfo info,
        string commandName, string displayName, CommandCall call)
    {
        _commandBuilder = commandBuilder;
        _info = info;
        CommandName = commandName;
        _displayName = displayName;
        Call = call;
    }

    /// <summary>
    /// Builds a segment from one call of a chain. <paramref name="info"/> is the
    /// resolved <see cref="CommandInfo"/> when the command name is a known system
    /// command, or null for a shell command.
    /// </summary>
    /// <param name="missingOwner">The plugin an unresolved command belongs to, when it belongs to one that is not
    /// available (removed, not installed, not enabled). The segment then stays free text, as before, but says so.</param>
    /// <param name="lockHint">Why a known command will not run on this device (a profile or workspace switch on a
    /// companion). The segment stays fully editable but says so.</param>
    public static CommandSegment Create(ICommandBuilder commandBuilder, IDialogService dialogService,
        CommandInfo info, CommandCall call, Services.PluginStore.PluginCommandOwner missingOwner = null,
        string lockHint = null, Services.Commands.ICommandParameterOptions parameterOptions = null)
    {
        call ??= CommandCall.FromText(string.Empty);
        var name = call.Name;

        // Unknown commands and the dedicated Shell command are both edited as free text and
        // stored verbatim as their own segment (like the legacy free-text command field),
        // bypassing the comma-/parenthesis-sensitive parameter editor. A Shell command freshly
        // picked from the menu arrives wrapped as "System.Shell(Shell Command)" — collapse it
        // to an empty free-text card so the user can type the actual command.
        if (info == null || info.CommandName == ShellCommand.CommandName)
        {
            var fromMenu = info != null;
            // An unknown command saved in structured form (its plugin is missing) is shown in the
            // legacy syntax, but its call is kept as loaded until the text is edited.
            var shellCall = fromMenu ? CommandCall.FromText(string.Empty) : call;
            var shellText = shellCall.ToLegacyString();
            // Only used while the free-text is empty — otherwise the chip shows the typed text.
            var shellDisplay = LocalizationManager.Instance.TrText(
                fromMenu ? info.DisplayName : ShellCommand.DisplayName, info?.OwnerPluginId);
            var shell = new CommandSegment(commandBuilder, null, shellCall.Name, shellDisplay, shellCall)
            {
                ShellText = shellText,
                UnavailableHint = fromMenu || missingOwner == null
                    ? null
                    : Loc.Tr("Command_PluginUnavailable", missingOwner.DisplayName)
            };
            // Setting the text above made a text call of it; until the user edits it, the segment
            // keeps the call it was loaded from.
            shell.Call = shellCall;
            return shell;
        }

        var display = string.IsNullOrWhiteSpace(info.DisplayName)
            ? name
            : LocalizationManager.Instance.TrText(info.DisplayName, info.OwnerPluginId);
        var segment = new CommandSegment(commandBuilder, info, name, display, call) { UnavailableHint = lockHint };

        // Map the positional values of the call onto the declared parameters; missing
        // trailing values default to empty.
        var values = call.GetParameters(info);
        for (var i = 0; i < info.Parameters.Count; i++)
        {
            var descriptor = info.Parameters[i];
            var value = i < values.Length ? values[i] : string.Empty;
            var isForm = descriptor.IsForm && info.FormProvider != null;
            var parameter = new CommandParameter(descriptor.Name, descriptor.ParameterType, value,
                descriptor.Picker, dialogService, info.OwnerPluginId,
                descriptor.ParameterType is { IsEnum: true } ? parameterOptions?.For(descriptor.ParameterType) : null,
                isForm);
            if (isForm)
                parameter.AttachForm(info.FormProvider, () => segment.Parameters.Select(p => p.Value).ToArray());
            parameter.PropertyChanged += segment.OnParameterChanged;
            segment.Parameters.Add(parameter);
        }

        foreach (CommandParameter form in segment.Parameters.Where(p => p.IsForm))
            _ = form.RefreshFormAsync();

        return segment;
    }

    private void OnParameterChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CommandParameter.Value)) return;
        RebuildCall();

        // The form may depend on the other parameters (which action of a plugin, say).
        if (sender is CommandParameter { IsForm: false })
        {
            foreach (CommandParameter form in Parameters.Where(p => p.IsForm))
                _ = form.RefreshFormAsync();
        }
    }

    private void RebuildCall()
    {
        if (!IsKnown) return;

        var values = Parameters.ToDictionary(p => p.Name, object (p) => p.Value);
        Call = _commandBuilder.BuildCall(_info, values);
        OnPropertyChanged(nameof(Call));
        OnPropertyChanged(nameof(Summary));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ───────── Shell (unknown command) free-text ─────────

    public string ShellText
    {
        get;
        set
        {
            if (!SetProperty(ref field, value)) return;
            Call = CommandCall.FromText(value ?? string.Empty);
            OnPropertyChanged(nameof(Call));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(DisplayName));
            Changed?.Invoke(this, EventArgs.Empty);
        }
    } = string.Empty;

    /// <summary>Compact secondary text for the collapsed card. Kept to one line: a multi-line
    /// parameter shows its line breaks as an arrow.</summary>
    public string Summary => IsKnown
        ? string.Join(", ", Parameters.Select(p => p.SummaryValue).Where(v => !string.IsNullOrWhiteSpace(v)))
            .ReplaceLineEndings(" ↵ ")
        : ShellText;

    // ───────── UI state (not persisted) ─────────

    /// <summary>1-based position in the sequence strip; maintained by the owning
    /// view model whenever the collection changes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFirst))]
    public partial int Position { get; set; }

    /// <summary>True for the first segment — hides the leading "→" connector.</summary>
    public bool IsFirst => Position <= 1;

    /// <summary>Whether the leading "→" connector glyph is drawn. Maintained by the
    /// view from layout: false for the very first segment and for any segment that
    /// starts a new wrapped row, so the arrow never dangles at a row's left edge.
    /// The arrow's gutter keeps its width regardless, so toggling this never
    /// re-packs the chips.</summary>
    [ObservableProperty]
    public partial bool ShowConnector { get; set; }

    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    public partial bool IsDragging { get; set; }

    /// <summary>Whether the chip is part of the selection the command menu acts on (issue #684).
    /// View state only; it never reaches the command string.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
