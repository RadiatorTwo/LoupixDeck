using CommunityToolkit.Mvvm.ComponentModel;

namespace LoupixDeck.Models.Macros;

/// <summary>
/// Declares a variable that all macros share (#794). Only the declaration is persisted; the
/// current value lives in <see cref="Services.Macros.MacroGlobalVariables"/> until the app exits.
/// </summary>
[ObservableObject]
public partial class MacroGlobalVariable
{
    /// <summary>Variable name (case-insensitive), without the surrounding braces.</summary>
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    /// <summary>Value the variable has when the app starts.</summary>
    [ObservableProperty]
    public partial string InitialValue { get; set; } = string.Empty;
}
