using Avalonia.Media;
using LoupixDeck.LoupedeckDevice;

namespace LoupixDeck.Utils;

/// <summary>
/// Defaults for the Loupedeck CT keys whose printed legend names an action, as proposed in #780
/// after the stock Loupedeck software. A null result means the key stays blank. These apply only
/// when the key is created; a profile that already stored the key keeps it as saved, including
/// a blank command, no fn binding, and its colour.
/// </summary>
public static class CtLabeledButtonDefaults
{
    // Shades chosen on a real CT: darker than full brightness so the backlight does not glare,
    // but still clearly lit on the hardware.
    private static readonly Color Green = Color.Parse("#14aa0d");
    private static readonly Color Orange = Color.Parse("#8c3203");
    private static readonly Color Yellow = Color.Parse("#585706");
    private static readonly Color Red = Color.Parse("#380000");
    private static readonly Color White = Color.Parse("#b3b3b3");
    private static readonly Color DimWhite = Color.Parse("#353535");
    private static readonly Color Cyan = Color.Parse("#007290");

    /// <summary>The command a new key of this id starts with, or null when it stays blank.</summary>
    public static string For(Constants.ButtonType id) => id switch
    {
        Constants.ButtonType.BUTTON0 => "System.GotoPage(1)",
        Constants.ButtonType.BUTTON1 => "System.GotoPage(2)",
        Constants.ButtonType.BUTTON2 => "System.GotoPage(3)",
        Constants.ButtonType.BUTTON3 => "System.GotoPage(4)",
        Constants.ButtonType.BUTTON4 => "System.GotoPage(5)",
        Constants.ButtonType.BUTTON5 => "System.GotoPage(6)",
        Constants.ButtonType.BUTTON6 => "System.GotoPage(7)",
        Constants.ButtonType.BUTTON7 => "System.NextPage",
        Constants.ButtonType.CT_HOME => "System.GoHomeWorkspace",
        // CtrlOrCmd is Ctrl on Windows and Linux, and Command on macOS.
        Constants.ButtonType.CT_UNDO => "System.KeyCombination(CtrlOrCmd+z)",
        Constants.ButtonType.CT_SAVE => "System.KeyCombination(CtrlOrCmd+s)",
        Constants.ButtonType.CT_ENTER => "System.KeyCombination(Enter)",
        Constants.ButtonType.CT_KEYBOARD => "System.OnScreenKeyboard",
        // A–D carry an arrow on the cap; E is the escape key.
        Constants.ButtonType.CT_A => "System.KeyCombination(Up)",
        Constants.ButtonType.CT_B => "System.KeyCombination(Down)",
        Constants.ButtonType.CT_C => "System.KeyCombination(Left)",
        Constants.ButtonType.CT_D => "System.KeyCombination(Right)",
        Constants.ButtonType.CT_E => "System.KeyCombination(Esc)",
        _ => null
    };

    /// <summary>The fn binding a new key of this id starts with, or null when it has none.</summary>
    public static string FnFor(Constants.ButtonType id) => id switch
    {
        Constants.ButtonType.BUTTON0 => "System.KeyCombination(Tab)",
        Constants.ButtonType.BUTTON5 => "System.KeyCombination(Space)",
        Constants.ButtonType.BUTTON6 => "System.KeyCombination(Del)",
        Constants.ButtonType.BUTTON7 => "System.KeyCombination(Backspace)",
        Constants.ButtonType.CT_UNDO => "System.KeyCombination(CtrlOrCmd+Shift+z)",
        Constants.ButtonType.CT_SAVE => "System.KeyCombination(CtrlOrCmd+Shift+s)",
        Constants.ButtonType.CT_A => "System.KeyCombination(CtrlOrCmd+a)",
        Constants.ButtonType.CT_B => "System.KeyCombination(CtrlOrCmd+x)",
        Constants.ButtonType.CT_C => "System.KeyCombination(CtrlOrCmd+c)",
        Constants.ButtonType.CT_D => "System.KeyCombination(CtrlOrCmd+d)",
        Constants.ButtonType.CT_E => "System.KeyCombination(CtrlOrCmd+v)",
        _ => null
    };

    /// <summary>The LED colour a new key of this id starts with.</summary>
    public static Color LedColorFor(Constants.ButtonType id) => id switch
    {
        Constants.ButtonType.CT_HOME => Green,
        Constants.ButtonType.CT_UNDO => Orange,
        Constants.ButtonType.CT_SAVE => Yellow,
        Constants.ButtonType.CT_KEYBOARD => Red,
        Constants.ButtonType.CT_ENTER => White,
        Constants.ButtonType.CT_FN_L or Constants.ButtonType.CT_FN_R => DimWhite,
        Constants.ButtonType.CT_A or Constants.ButtonType.CT_B or Constants.ButtonType.CT_C
            or Constants.ButtonType.CT_D or Constants.ButtonType.CT_E => Cyan,
        _ => Colors.Blue
    };
}
