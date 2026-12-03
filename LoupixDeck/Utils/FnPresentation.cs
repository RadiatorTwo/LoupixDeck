using LoupixDeck.Models;

namespace LoupixDeck.Utils;

/// <summary>What the main window draws for one control's fn binding. Nothing here is saved.</summary>
public static class FnPresentation
{
    /// <summary>Shown when a knob is shifted but its press is not.</summary>
    public const string Generic = "Fn";

    /// <summary>True when any state stores an fn command, including one the next press will not run.</summary>
    public static bool HasStateBinding(IEnumerable<ButtonState> states) =>
        states != null && states.Any(state => !CommandBinding.IsNullOrEmpty(state?.FnCommand));

    /// <summary>
    /// The command the next press runs while fn is on, or null when that press stays normal.
    /// <paramref name="displayName"/> turns a command id into the name the user sees. Without it,
    /// or when it knows no name, the last part of the id stands in.
    /// </summary>
    public static string ActiveFace(CommandBinding binding, Func<string, string> displayName = null) =>
        FaceName(binding, displayName);

    public static bool RotaryHasBinding(RotaryButton button)
    {
        if (button == null) return false;
        return !CommandBinding.IsNullOrEmpty(button.FnCommand)
            || HasTurn(button)
            || HasSegment(button);
    }

    /// <summary>
    /// The press command while fn is on, <see cref="Generic"/> when only a turn or a wheel segment
    /// is shifted, or null when nothing on the knob is shifted.
    /// </summary>
    public static string RotaryFace(RotaryButton button, Func<string, string> displayName = null)
    {
        if (button == null) return null;
        string press = FaceName(button.FnCommand, displayName);
        if (press != null) return press;
        return HasTurn(button) || HasSegment(button) ? Generic : null;
    }

    private static bool HasTurn(RotaryButton button) =>
        !CommandBinding.IsNullOrEmpty(button.FnRotaryLeftCommand)
        || !CommandBinding.IsNullOrEmpty(button.FnRotaryRightCommand)
        || !CommandBinding.IsNullOrEmpty(button.FnStripTapCommand);

    private static bool HasSegment(RotaryButton button) =>
        button.Segments?.Any(segment => !CommandBinding.IsNullOrEmpty(segment?.FnCommand)) == true;

    private static string FaceName(CommandBinding binding, Func<string, string> displayName)
    {
        if (CommandBinding.IsNullOrEmpty(binding)) return null;
        string name = binding.First?.Name;
        if (string.IsNullOrWhiteSpace(name)) return null;
        string shown = displayName?.Invoke(name);
        if (!string.IsNullOrWhiteSpace(shown)) return shown;
        int dot = name.LastIndexOf('.');
        string shortName = dot >= 0 && dot < name.Length - 1 ? name[(dot + 1)..] : name;
        return string.IsNullOrWhiteSpace(shortName) ? null : shortName;
    }
}
