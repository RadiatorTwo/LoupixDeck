namespace LoupixDeck.Models;

/// <summary>A key that has no place in the grid of its page at the moment, with the cell it belongs to.</summary>
public sealed class ParkedKey
{
    public int Row { get; set; }

    public int Column { get; set; }

    public TouchButton Button { get; set; }
}
