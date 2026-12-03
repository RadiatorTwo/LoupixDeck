using LoupixDeck.LoupedeckDevice;

namespace LoupixDeck.Utils;

/// <summary>
/// Commands for the Loupedeck CT keys whose printed legend names one action.
/// A null result means the key stays blank. These apply only when the key is
/// created; a profile that already stored the key keeps that command, including none.
/// </summary>
public static class CtLabeledButtonDefaults
{
    /// <summary>The command a new key of this id starts with, or null when it stays blank.</summary>
    public static string For(Constants.ButtonType id) => id switch
    {
        Constants.ButtonType.CT_HOME => "System.GoHomeWorkspace",
        // CtrlOrCmd is Ctrl on Windows and Linux, and Command on macOS.
        Constants.ButtonType.CT_UNDO => "System.KeyCombination(CtrlOrCmd+z)",
        Constants.ButtonType.CT_SAVE => "System.KeyCombination(CtrlOrCmd+s)",
        Constants.ButtonType.CT_ENTER => "System.KeyCombination(Enter)",
        Constants.ButtonType.CT_KEYBOARD => "System.OnScreenKeyboard",
        _ => null
    };
}
