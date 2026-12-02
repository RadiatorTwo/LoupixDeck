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
}
