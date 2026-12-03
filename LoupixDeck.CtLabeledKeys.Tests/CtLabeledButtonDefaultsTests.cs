using LoupixDeck.LoupedeckDevice;
using LoupixDeck.Utils;

namespace LoupixDeck.CtLabeledKeys.Tests;

public class CtLabeledButtonDefaultsTests
{
    [Fact]
    public void Labelled_keys_match_their_legend_and_the_rest_stay_blank()
    {
        Assert.Equal("System.GoHomeWorkspace", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_HOME));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+z)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_UNDO));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+s)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_SAVE));
        Assert.Equal("System.KeyCombination(Enter)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_ENTER));

        Assert.Equal("System.OnScreenKeyboard", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_KEYBOARD));
        Assert.Null(CtLabeledButtonDefaults.For(Constants.ButtonType.CT_FN_L));
        Assert.Null(CtLabeledButtonDefaults.For(Constants.ButtonType.CT_FN_R));
        Assert.Null(CtLabeledButtonDefaults.For(Constants.ButtonType.CT_A));
        Assert.Null(CtLabeledButtonDefaults.For(Constants.ButtonType.CT_E));
        Assert.Null(CtLabeledButtonDefaults.For(Constants.ButtonType.BUTTON0));
    }
}
