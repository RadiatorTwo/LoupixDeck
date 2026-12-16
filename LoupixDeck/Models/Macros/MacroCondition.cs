using System.Collections.Immutable;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LoupixDeck.Models.Macros;

/// <summary>What a <see cref="MacroCondition"/> tests.</summary>
public enum ConditionType
{
    /// <summary>True when a process with the given name is running.</summary>
    ProcessRunning,

    /// <summary>True when the foreground window's process matches the given name.</summary>
    ActiveWindowProcessIs,

    /// <summary>True when the foreground window's title contains the given text.</summary>
    ActiveWindowTitleContains,

    /// <summary>Compares a variable against a value using <see cref="MacroCondition.Operator"/>.</summary>
    Variable,

    /// <summary>
    /// True once the physical button or touch that triggered this macro has been let go.
    /// Negate it to test the opposite ("still held"). Also true when the macro was started any
    /// other way (editor test run, hotkey, plugin), so a wait on it falls through immediately
    /// instead of hanging. Uses no target or operand.
    /// </summary>
    TriggerButtonReleased,

    /// <summary>
    /// True when LoupixDeck runs on <see cref="MacroCondition.Platform"/>, so one macro can
    /// branch per OS in a profile shared between machines. Uses no target or operand.
    /// </summary>
    OperatingSystem,

    /// <summary>
    /// True once the macro was triggered again since it started (#794). Each further trigger
    /// satisfies one test. While such a macro runs, a new trigger never starts a second run,
    /// whatever its <see cref="MacroExecutionMode"/>. Uses no target or operand.
    /// </summary>
    TriggerButtonPressedAgain
}

/// <summary>Operating system tested by <see cref="ConditionType.OperatingSystem"/> conditions.</summary>
public enum MacroPlatform
{
    Windows,
    Linux,
    MacOS
}

/// <summary>Comparison used by <see cref="ConditionType.Variable"/> conditions.</summary>
public enum ConditionOperator
{
    Equals,
    NotEquals,
    Contains,
    GreaterThan,
    GreaterOrEqual,
    LessThan,
    LessOrEqual
}

/// <summary>
/// A boolean test evaluated at run time by If / Wait steps. Process and window tests use
/// <see cref="Target"/> as the process name / title substring. Variable tests use
/// <see cref="Target"/> as the variable name, <see cref="Operator"/> as the comparison, and
/// <see cref="Operand"/> as the value. All string fields support <c>{name}</c> placeholders.
/// <see cref="Negate"/> inverts the result. Persisted inline inside its owning step.
/// </summary>
[ObservableObject]
public partial class MacroCondition
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVariable))]
    [NotifyPropertyChangedFor(nameof(IsOperatingSystem))]
    [NotifyPropertyChangedFor(nameof(HasTarget))]
    [NotifyPropertyChangedFor(nameof(TargetLabel))]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial ConditionType Type { get; set; } = ConditionType.ProcessRunning;

    /// <summary>Process name, title substring, or variable name depending on <see cref="Type"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial string Target { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial ConditionOperator Operator { get; set; } = ConditionOperator.Equals;

    /// <summary>Value the variable is compared against (variable conditions only).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial string Operand { get; set; } = string.Empty;

    /// <summary>Operating system to match (operating-system conditions only).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial MacroPlatform Platform { get; set; } = MacroPlatform.Windows;

    /// <summary>Inverts the test (e.g. "process is NOT running").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial bool Negate { get; set; }

    /// <summary>All selectable values — bound by the editor's ComboBoxes.</summary>
    [Newtonsoft.Json.JsonIgnore]
    public static ImmutableArray<ConditionType> AllTypes { get; } = ImmutableCollectionsMarshal.AsImmutableArray(Enum.GetValues<ConditionType>());

    [Newtonsoft.Json.JsonIgnore]
    public static ImmutableArray<MacroPlatform> AllPlatforms { get; } = ImmutableCollectionsMarshal.AsImmutableArray(Enum.GetValues<MacroPlatform>());

    [Newtonsoft.Json.JsonIgnore]
    public static ImmutableArray<ConditionOperator> AllOperators { get; } = ImmutableCollectionsMarshal.AsImmutableArray(Enum.GetValues<ConditionOperator>());

    /// <summary>True when the variable-specific operator/operand fields apply (editor visibility).</summary>
    [Newtonsoft.Json.JsonIgnore]
    public bool IsVariable => Type == ConditionType.Variable;

    /// <summary>True when the operating-system picker applies (editor visibility).</summary>
    [Newtonsoft.Json.JsonIgnore]
    public bool IsOperatingSystem => Type == ConditionType.OperatingSystem;

    /// <summary>False for condition types that need no <see cref="Target"/> (editor visibility).</summary>
    [Newtonsoft.Json.JsonIgnore]
    public bool HasTarget => Type is not (ConditionType.TriggerButtonReleased or ConditionType.OperatingSystem
        or ConditionType.TriggerButtonPressedAgain);

    /// <summary>Editor label for the <see cref="Target"/> field, which differs per type.</summary>
    [Newtonsoft.Json.JsonIgnore]
    public string TargetLabel => Type switch
    {
        ConditionType.ProcessRunning => "Process",
        ConditionType.ActiveWindowProcessIs => "Process",
        ConditionType.ActiveWindowTitleContains => "Title contains",
        ConditionType.Variable => "Variable",
        ConditionType.TriggerButtonReleased => string.Empty,
        ConditionType.OperatingSystem => string.Empty,
        ConditionType.TriggerButtonPressedAgain => string.Empty,
        _ => "Value"
    };

    /// <summary>One-line human-readable summary shown in step previews.</summary>
    [Newtonsoft.Json.JsonIgnore]
    public string Summary
    {
        get
        {
            var not = Negate ? "not " : string.Empty;
            return Type switch
            {
                ConditionType.ProcessRunning => $"{not}process '{Target}' running",
                ConditionType.ActiveWindowProcessIs => $"active app is {not}'{Target}'",
                ConditionType.ActiveWindowTitleContains => $"title {not}contains '{Target}'",
                ConditionType.Variable => $"{not}({Target} {OperatorText} {Operand})",
                ConditionType.TriggerButtonReleased => $"trigger button {not}released",
                ConditionType.TriggerButtonPressedAgain => $"trigger button {not}pressed again",
                ConditionType.OperatingSystem => $"OS is {not}{PlatformName(Platform)}",
                _ => string.Empty
            };
        }
    }

    /// <summary>Display name of an operating system, as the platform vendor spells it.</summary>
    public static string PlatformName(MacroPlatform platform) => platform switch
    {
        MacroPlatform.Windows => "Windows",
        MacroPlatform.Linux => "Linux",
        MacroPlatform.MacOS => "macOS",
        _ => platform.ToString()
    };

    private string OperatorText => Operator switch
    {
        ConditionOperator.Equals => "==",
        ConditionOperator.NotEquals => "!=",
        ConditionOperator.Contains => "contains",
        ConditionOperator.GreaterThan => ">",
        ConditionOperator.GreaterOrEqual => ">=",
        ConditionOperator.LessThan => "<",
        ConditionOperator.LessOrEqual => "<=",
        _ => "?"
    };
}
