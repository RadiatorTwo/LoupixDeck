namespace LoupixDeck.Registry;

/// <summary>How well content made on one model fits another. Ordered best first.</summary>
public enum DeviceFit
{
    /// <summary>
    /// Made on this model, on one with the same keys, dials and strips, or on one that adds
    /// the wheel and the extra buttons to the same upper part.
    /// </summary>
    Exact,

    /// <summary>Same upper part, but only this model has the wheel and the extra buttons.</summary>
    Partial,

    /// <summary>Another layout, or an unknown model.</summary>
    None
}