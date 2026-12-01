namespace LoupixDeck.Models;

/// <summary>
/// How a dial's value is drawn on a segmented side strip (<see cref="StripMode.Segmented"/>).
/// Stored as its number, so a missing value in older JSON means <see cref="Bar"/>.
/// </summary>
public enum StripIndicatorStyle
{
    /// <summary>Default: the vertical bar with the value text above it.</summary>
    Bar = 0,

    /// <summary>A circular arc gauge with the value text inside or below it.</summary>
    Arc = 1
}
