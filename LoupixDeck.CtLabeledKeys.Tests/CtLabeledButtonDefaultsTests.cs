using Avalonia.Media;
using LoupixDeck.LoupedeckDevice;
using LoupixDeck.Utils;

namespace LoupixDeck.CtLabeledKeys.Tests;

public class CtLabeledButtonDefaultsTests
{
    [Fact]
    public void Labelled_keys_match_their_legend_and_fn_stays_blank()
    {
        Assert.Equal("System.GotoPage(1)", CtLabeledButtonDefaults.For(Constants.ButtonType.BUTTON0));
        Assert.Equal("System.NextPage", CtLabeledButtonDefaults.For(Constants.ButtonType.BUTTON7));
        Assert.Equal("System.GoHomeWorkspace", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_HOME));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+z)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_UNDO));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+s)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_SAVE));
        Assert.Equal("System.KeyCombination(Enter)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_ENTER));
        Assert.Equal("System.OnScreenKeyboard", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_KEYBOARD));
        Assert.Equal("System.KeyCombination(Up)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_A));
        Assert.Equal("System.KeyCombination(Down)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_B));
        Assert.Equal("System.KeyCombination(Left)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_C));
        Assert.Equal("System.KeyCombination(Right)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_D));
        Assert.Equal("System.KeyCombination(Esc)", CtLabeledButtonDefaults.For(Constants.ButtonType.CT_E));

        // An fn key with a command of its own would stop shifting the other controls.
        Assert.Null(CtLabeledButtonDefaults.For(Constants.ButtonType.CT_FN_L));
        Assert.Null(CtLabeledButtonDefaults.For(Constants.ButtonType.CT_FN_R));
    }

    [Fact]
    public void Fn_bindings_follow_the_stock_software()
    {
        Assert.Equal("System.KeyCombination(Tab)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.BUTTON0));
        Assert.Equal("System.KeyCombination(Space)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.BUTTON5));
        Assert.Equal("System.KeyCombination(Del)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.BUTTON6));
        Assert.Equal("System.KeyCombination(Backspace)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.BUTTON7));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+Shift+z)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.CT_UNDO));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+Shift+s)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.CT_SAVE));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+a)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.CT_A));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+x)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.CT_B));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+c)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.CT_C));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+d)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.CT_D));
        Assert.Equal("System.KeyCombination(CtrlOrCmd+v)", CtLabeledButtonDefaults.FnFor(Constants.ButtonType.CT_E));

        Assert.Null(CtLabeledButtonDefaults.FnFor(Constants.ButtonType.BUTTON1));
        Assert.Null(CtLabeledButtonDefaults.FnFor(Constants.ButtonType.CT_HOME));
        Assert.Null(CtLabeledButtonDefaults.FnFor(Constants.ButtonType.CT_FN_L));
    }

    [Fact]
    public void Every_key_is_lit()
    {
        Assert.Equal(Colors.Blue, CtLabeledButtonDefaults.LedColorFor(Constants.ButtonType.BUTTON3));
        Assert.Equal(Color.Parse("#14aa0d"), CtLabeledButtonDefaults.LedColorFor(Constants.ButtonType.CT_HOME));
        Assert.Equal(Color.Parse("#353535"), CtLabeledButtonDefaults.LedColorFor(Constants.ButtonType.CT_FN_R));
        Assert.Equal(Color.Parse("#007290"), CtLabeledButtonDefaults.LedColorFor(Constants.ButtonType.CT_E));
    }
}
