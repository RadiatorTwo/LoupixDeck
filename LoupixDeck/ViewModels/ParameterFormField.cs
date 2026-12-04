using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services;
using LoupixDeck.Utils;

namespace LoupixDeck.ViewModels;

/// <summary>
/// One field of a form parameter (see <see cref="CommandParameter.IsForm"/>). The plugin describes it;
/// <see cref="Apply"/> takes a new description without replacing the view model, so a field the
/// user is typing in keeps its focus when the plugin answers.
/// </summary>
public sealed partial class ParameterFormField : ObservableObject
{
    private readonly IDialogService _dialogService;

    /// <summary>True while <see cref="Apply"/> sets the value, so the plugin is not asked again.</summary>
    private bool _applying;

    public ParameterFormField(string name, IDialogService dialogService)
    {
        Name = name;
        _dialogService = dialogService;
    }

    /// <summary>Raised when the user changed the value.</summary>
    public event EventHandler ValueChanged;

    public string Name { get; }

    [ObservableProperty]
    public partial string Label { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDescription))]
    public partial string Description { get; set; }

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    [ObservableProperty]
    public partial string Placeholder { get; set; }

    [ObservableProperty]
    public partial bool Required { get; set; }

    [ObservableProperty]
    public partial bool Enabled { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsText), nameof(IsNumber), nameof(IsChoice), nameof(IsCheck),
        nameof(IsSlider), nameof(IsKey), nameof(IsPath), nameof(NumberFormat), nameof(NumberValue))]
    public partial FormFieldKind Kind { get; set; }

    public bool IsText => Kind == FormFieldKind.Text;
    public bool IsNumber => Kind is FormFieldKind.Integer or FormFieldKind.Number;
    public bool IsChoice => Kind == FormFieldKind.Choice;
    public bool IsCheck => Kind == FormFieldKind.Check;
    public bool IsSlider => Kind == FormFieldKind.Slider;
    public bool IsKey => Kind == FormFieldKind.Key;
    public bool IsPath => Kind is FormFieldKind.File or FormFieldKind.Directory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedChoice))]
    public partial IReadOnlyList<FormChoice> Choices { get; set; } = [];

    [ObservableProperty]
    public partial double Minimum { get; set; }

    [ObservableProperty]
    public partial double Maximum { get; set; }

    [ObservableProperty]
    public partial double Step { get; set; } = 1;

    /// <summary>Number box bounds; NumericUpDown takes decimals.</summary>
    public decimal MinimumDecimal => ToDecimal(Minimum, decimal.MinValue);
    public decimal MaximumDecimal => ToDecimal(Maximum, decimal.MaxValue);
    public decimal StepDecimal => ToDecimal(Step, 1);

    /// <summary>Whole numbers show no decimals.</summary>
    public string NumberFormat => Kind == FormFieldKind.Integer ? "0" : "0.###";

    /// <summary>The stored value as text, as the plugin reads it.</summary>
    public string Value
    {
        get;
        set
        {
            value ??= "";
            if (!SetProperty(ref field, value))
                return;

            OnPropertyChanged(nameof(DisplayValue));
            OnPropertyChanged(nameof(BoolValue));
            OnPropertyChanged(nameof(NumberValue));
            OnPropertyChanged(nameof(SliderValue));
            OnPropertyChanged(nameof(SelectedChoice));
            if (!_applying)
                ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    } = "";

    /// <summary>What a text box shows; a key reads as the platform names its keys.</summary>
    public string DisplayValue
    {
        get => IsKey ? KeyComboFormatter.ForDisplay(Value) : Value;
        set => Value = IsKey ? KeyComboFormatter.FromDisplay(value) : value;
    }

    public bool BoolValue
    {
        get => bool.TryParse(Value, out bool b) && b;
        set => Value = value ? "true" : "false";
    }

    public decimal? NumberValue
    {
        get => decimal.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal d) ? d : null;
        set => Value = value == null
            ? ""
            : (Kind == FormFieldKind.Integer ? Math.Round(value.Value) : value.Value).ToString(CultureInfo.InvariantCulture);
    }

    public double SliderValue
    {
        get => double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : Minimum;
        set => Value = value.ToString(CultureInfo.InvariantCulture);
    }

    public FormChoice SelectedChoice
    {
        get => Choices.FirstOrDefault(c => c.Value == Value);
        set
        {
            if (value != null)
                Value = value.Value;
        }
    }

    public string BrowseHint => Loc.Tr("ParameterForm_Browse");

    public string RecordHint => Loc.Tr("CommandParameter_RecordByPressingKeys");

    /// <summary>Takes the plugin's description of the field and the value stored for it.</summary>
    public void Apply(FormField definition, string storedValue)
    {
        Label = definition.Label;
        Description = definition.Description;
        Placeholder = definition.Placeholder;
        Required = definition.Required;
        Enabled = definition.Enabled;
        Kind = definition.Kind;
        Minimum = definition.Minimum ?? 0;
        Maximum = definition.Maximum ?? (definition.Kind == FormFieldKind.Slider ? 100 : double.MaxValue);
        Step = definition.Step is > 0 ? definition.Step.Value : 1;
        OnPropertyChanged(nameof(MinimumDecimal));
        OnPropertyChanged(nameof(MaximumDecimal));
        OnPropertyChanged(nameof(StepDecimal));

        string value = definition.Value ?? storedValue ?? "";
        List<FormChoice> choices = definition.Choices.ToList();
        // A stored value the plugin no longer offers stays visible and selected rather than
        // showing an empty box.
        if (definition.Kind == FormFieldKind.Choice && value.Length > 0 && choices.All(c => c.Value != value))
            choices.Add(new FormChoice(value, value));
        Choices = choices;

        _applying = true;
        try
        {
            Value = value;
        }
        finally
        {
            _applying = false;
        }
    }

    [RelayCommand]
    private async Task Browse()
    {
        string path = Kind == FormFieldKind.Directory
            ? await FileDialogHelper.OpenFolderDialog(Label)
            : await FileDialogHelper.OpenAnyFileDialog(Label);
        if (!string.IsNullOrEmpty(path))
            Value = path;
    }

    [RelayCommand]
    private async Task RecordKey()
    {
        if (_dialogService == null)
            return;

        KeyCaptureRequest request = new() { Mode = KeyCaptureMode.Combination };
        DialogResult result = await _dialogService.ShowDialogAsync<KeyCaptureViewModel, DialogResult>(
            vm => vm.Initialize(request));
        if (result is { IsConfirmed: true } && !string.IsNullOrEmpty(request.CapturedKeys))
            Value = request.CapturedKeys;
    }

    private static decimal ToDecimal(double value, decimal fallback) =>
        double.IsFinite(value) && Math.Abs(value) < 7.9e27 ? (decimal)value : fallback;
}
