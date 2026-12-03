using LoupixDeck.Models;
using LoupixDeck.Utils;

namespace LoupixDeck.FnLayerTests;

public class FnLayerTests
{
    private readonly FnLayer _fn = new();

    [Fact]
    public void Hold_follows_the_key()
    {
        Assert.True(_fn.OnKey(down: true, keyHasCommand: false));
        Assert.True(_fn.Active);

        Assert.True(_fn.OnKey(down: false, keyHasCommand: false));
        Assert.False(_fn.Active);
    }

    [Fact]
    public void Hold_stays_on_until_every_key_is_up()
    {
        _fn.OnKey(down: true, keyHasCommand: false);
        _fn.OnKey(down: true, keyHasCommand: false);
        _fn.OnKey(down: false, keyHasCommand: false);

        Assert.True(_fn.Active);

        _fn.OnKey(down: false, keyHasCommand: false);
        Assert.False(_fn.Active);
    }

    [Fact]
    public void A_key_with_its_own_command_is_not_a_modifier()
    {
        Assert.False(_fn.OnKey(down: true, keyHasCommand: true));
        Assert.False(_fn.Active);

        _fn.OnKey(down: true, keyHasCommand: false);
        Assert.False(_fn.OnKey(down: true, keyHasCommand: true));
        Assert.True(_fn.Active);
    }

    [Fact]
    public void Latch_toggles_on_the_press_and_ignores_the_release()
    {
        _fn.Style = FnStyle.Latch;

        Assert.True(_fn.OnKey(down: true, keyHasCommand: false));
        Assert.True(_fn.Active);
        Assert.True(_fn.OnKey(down: false, keyHasCommand: false));
        Assert.True(_fn.Active);

        _fn.OnKey(down: true, keyHasCommand: false);
        Assert.False(_fn.Active);
    }

    [Fact]
    public void Release_drops_a_hold_and_the_later_key_up_stays_off()
    {
        _fn.OnKey(down: true, keyHasCommand: false);
        _fn.Release();
        Assert.False(_fn.Active);

        _fn.OnKey(down: false, keyHasCommand: false);
        Assert.False(_fn.Active);
    }

    [Fact]
    public void Changing_style_drops_the_layer()
    {
        _fn.Style = FnStyle.Latch;
        _fn.OnKey(down: true, keyHasCommand: false);
        Assert.True(_fn.Active);

        _fn.Style = FnStyle.Hold;
        Assert.False(_fn.Active);
    }

    [Fact]
    public void The_alternate_runs_only_while_the_layer_is_on_and_one_is_set()
    {
        Assert.False(FnLayer.PreferAlternate(active: false, alternateAssigned: true));
        Assert.False(FnLayer.PreferAlternate(active: true, alternateAssigned: false));
        Assert.True(FnLayer.PreferAlternate(active: true, alternateAssigned: true));
    }

    [Fact]
    public void A_key_shows_the_command_the_next_press_runs()
    {
        ButtonState idle = new() { FnCommand = null };
        ButtonState shifted = new() { FnCommand = CommandBinding.Of(CommandCall.Create("System.BrightnessDown")) };

        Assert.True(FnPresentation.HasStateBinding([idle, shifted]));
        Assert.Null(FnPresentation.ActiveFace(idle.FnCommand));
        Assert.Equal("BrightnessDown", FnPresentation.ActiveFace(shifted.FnCommand));
    }

    [Fact]
    public void A_face_uses_the_display_name_and_falls_back_to_the_id()
    {
        CommandBinding known = CommandBinding.Of(CommandCall.Create("System.BrightnessDown"));
        CommandBinding unknown = CommandBinding.Of(CommandCall.Create("Missing.Plugin.Action"));
        static string Names(string id) => id == "System.BrightnessDown" ? "Helligkeit runter" : null;

        Assert.Equal("Helligkeit runter", FnPresentation.ActiveFace(known, Names));
        Assert.Equal("Action", FnPresentation.ActiveFace(unknown, Names));

        RotaryButton knob = new(0, CommandBinding.Empty, CommandBinding.Empty) { FnCommand = known };
        Assert.Equal("Helligkeit runter", FnPresentation.RotaryFace(knob, Names));
    }

    [Fact]
    public void A_knob_with_only_a_turn_is_marked_and_named_generically()
    {
        RotaryButton knob = new(0, CommandBinding.Empty, CommandBinding.Empty);
        Assert.False(FnPresentation.RotaryHasBinding(knob));
        Assert.Null(FnPresentation.RotaryFace(knob));

        knob.FnRotaryLeftCommand = CommandBinding.Of(CommandCall.Create("System.BrightnessDown"));
        Assert.True(FnPresentation.RotaryHasBinding(knob));
        Assert.Equal(FnPresentation.Generic, FnPresentation.RotaryFace(knob));

        knob.FnCommand = CommandBinding.Of(CommandCall.Create("System.GoHomeWorkspace"));
        Assert.Equal("GoHomeWorkspace", FnPresentation.RotaryFace(knob));
    }
}
