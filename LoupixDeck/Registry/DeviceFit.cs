namespace LoupixDeck.Registry;

/// <summary>How well content made on one model fits another. Ordered best first.</summary>
public enum DeviceFit
{
    /// <summary>Made on this model, or on one with the same keys, dials and strips.</summary>
    Exact,

    /// <summary>Same upper part, but one of the two models has the wheel and the extra buttons.</summary>
    Partial,

    /// <summary>Another layout, or an unknown model.</summary>
    None
}