namespace LoupixDeck.Models;

/// <summary>
/// What a dial's segment on a segmented side strip (<see cref="StripMode.Segmented"/>) shows.
/// Stored as its number, so a missing value in older JSON means <see cref="Dial"/>.
/// </summary>
public enum StripSegmentLook
{
    /// <summary>Default: the dial's label, icon and value.</summary>
    Dial = 0,

    /// <summary>
    /// The key image of the dial's strip tap command, when that command draws one (such as a
    /// like toggle); otherwise the dial look.
    /// </summary>
    TapCommand = 1
}