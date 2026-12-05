using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;

namespace LoupixDeck.Models;

/// <summary>
/// The Loupedeck CT centre wheel's own pages, held by a workspace whose wheel does not follow the
/// touch pages (<see cref="Workspace.IndependentWheelPages"/>, issue #744). Same rules as the
/// wheel modes of a <see cref="TouchButtonPage"/>: never empty, and the active index is persisted
/// and clamps when out of range.
/// </summary>
public sealed class WheelPageSet : ObservableObject, IWheelModeHost
{
    /// <summary>The wheel pages. Replace, not reuse: Newtonsoft would otherwise append the saved
    /// pages to the default one.</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<RotaryButton> WheelModes
    {
        get;
        set
        {
            field = value is { Count: > 0 } ? value : [TouchButtonPage.NewWheelMode()];
            OnPropertyChanged();
            OnPropertyChanged(nameof(Wheel));
            OnPropertyChanged(nameof(WheelModeLabel));
        }
    } = [TouchButtonPage.NewWheelMode()];

    /// <summary>Which of <see cref="WheelModes"/> is active.</summary>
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

    /// <inheritdoc/>
    [JsonIgnore]
    public RotaryButton Wheel => WheelModes[Math.Clamp(WheelModeIndex, 0, WheelModes.Count - 1)];

    /// <inheritdoc/>
    [JsonIgnore]
    public string WheelModeLabel => $"{Math.Clamp(WheelModeIndex, 0, WheelModes.Count - 1) + 1} / {WheelModes.Count}";

    /// <inheritdoc/>
    public void NotifyWheelModesChanged()
    {
        OnPropertyChanged(nameof(Wheel));
        OnPropertyChanged(nameof(WheelModeLabel));
    }
}
