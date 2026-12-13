using LoupixDeck.Models;

namespace LoupixDeck.Services;

/// <summary>
/// Empties a button's user configuration while keeping the instance, so subscriptions on it
/// survive. Shared by the editor's Clear and by code that removes content elsewhere.
/// </summary>
public static class ButtonContentReset
{
    // Collapse a touch/strip button to a single empty default state (keeps the instance, so its
    // ItemChanged subscription survives), then repaint.
    public static void ClearTouchContent(TouchButton button)
    {
        while (button.States.Count > 1)
            button.States.RemoveAt(button.States.Count - 1);

        ButtonState state = button.States[0];
        state.Layers.Clear();
        state.BackColor = Avalonia.Media.Colors.Black;
        state.BackgroundEnabled = false;
        state.LedColor = Avalonia.Media.Colors.Black;
        state.Command = null;
        state.FnCommand = null;
        state.VibrationEnabled = false;
        state.Transition.Kind = StateTransitionKind.Stay;
        state.Transition.TargetStateId = null;

        button.DefaultStateId = state.Id;
        button.Command = null;
        ReleaseStateOwnership(button);
        button.SetActiveState(state.Id);
    }

    public static void ClearSimpleContent(SimpleButton button)
    {
        while (button.States.Count > 1)
            button.States.RemoveAt(button.States.Count - 1);

        ButtonState state = button.States[0];
        state.LedColor = Avalonia.Media.Colors.Black;
        state.Command = null;
        state.FnCommand = null;
        state.Transition.Kind = StateTransitionKind.Stay;
        state.Transition.TargetStateId = null;

        button.DefaultStateId = state.Id;
        button.Command = null;
        ReleaseStateOwnership(button);
        button.SetActiveState(state.Id);
    }

    public static void ClearRotaryContent(RotaryButton button)
    {
        button.Command = null;
        button.FnCommand = null;
        button.RotaryLeftCommand = string.Empty;
        button.FnRotaryLeftCommand = null;
        button.RotaryRightCommand = string.Empty;
        button.FnRotaryRightCommand = null;
        button.DisplayText = string.Empty;
        button.Canvas = null;
        button.SplitMode = WheelSplitMode.None;
        button.Segments = [];
        button.SplitCanvas = null;
        button.ShowSplitDividers = true;
        button.DialLabel = null;
        button.StripIcon = null;
        button.StripIndicator = StripIndicatorStyle.Bar;
        button.StripAccentColor = RotaryButton.DefaultStripAccent;
        button.StripShowValue = true;
        button.StripTextColor = RotaryButton.DefaultStripTextColor;
        button.StripTextSize = RotaryButton.DefaultStripTextSize;
        button.StripLook = StripSegmentLook.Dial;
        button.StripTapCommand = null;
        button.FnStripTapCommand = null;
        button.InvertTurn = false;
        button.VibrationEnabled = false;
        button.VibrationPattern = LoupedeckDevice.Constants.VibrationPattern.ShortLower;
        button.DetentsPerStep = 1;
        button.StepsPerDetent = 1;
        button.Accelerate = false;
        button.Refresh();
    }

    /// <summary>
    /// Hands a cleared button's states back to the user. Without this the button would still
    /// claim a command owns its states, and assigning one that declares states would ask whether
    /// to keep states that are no longer there.
    /// </summary>
    private static void ReleaseStateOwnership(StatefulButton button)
    {
        button.StateOwnerCommand = null;
        button.UserManagedStates = false;
        button.Mode = ButtonStateMode.Local;
        button.ResetOnPageChange = false;
    }
}
