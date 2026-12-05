namespace LoupixDeck.Models;

/// <summary>
/// Owns the Loupedeck CT's centre wheel pages ("wheel modes"): a touch page in the classic layout,
/// or a workspace's own <see cref="WheelPageSet"/> when its wheel pages are independent of the
/// touch pages (issue #744). Everything that reads or switches the active wheel goes through this,
/// so it does not care which of the two owns the wheel.
/// </summary>
public interface IWheelModeHost
{
    /// <summary>The wheel modes. Never empty.</summary>
    List<RotaryButton> WheelModes { get; set; }

    /// <summary>Which of <see cref="WheelModes"/> is active.</summary>
    int WheelModeIndex { get; set; }

    /// <summary>The active wheel mode.</summary>
    RotaryButton Wheel { get; }

    /// <summary>"active / total" for the device view's wheel-mode pager.</summary>
    string WheelModeLabel { get; }

    /// <summary>Notifies bindings after <see cref="WheelModes"/> was changed in place.</summary>
    void NotifyWheelModesChanged();
}
