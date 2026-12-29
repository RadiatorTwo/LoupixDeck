namespace LoupixDeck.LoupedeckDevice;

public class TouchEventArgs : EventArgs
{
    public required Constants.TouchEventType EventType { get; set; } // "touchstart", "touchmove", "touchend"
    public required List<TouchInfo> Touches { get; set; }
    public required TouchInfo ChangedTouch { get; set; }

    /// <summary>True for the first frame of a contact. The firmware reports a finger that stays
    /// down as further <see cref="Constants.TouchEventType.TOUCH_START"/> frames with the same id,
    /// so the event type alone does not tell a new touch from a moving one.</summary>
    public bool Began { get; init; }
}