using LoupixDeck.LoupedeckDevice.MxKeypad;

namespace LoupixDeck.MxKeypad.Tests;

public class HeldKeysTests
{
    private static MxKeypadKeyChange Down(int id) => new(id, true);

    private static MxKeypadKeyChange Up(int id) => new(id, false);

    [Fact]
    public void Only_changes_are_reported()
    {
        // Expected: keydeck, mx_keypad/mod.rs, "reports_only_changes_and_releases_all_at_the_end".
        MxKeypadHeldKeys keys = new();
        List<MxKeypadKeyChange> changes = [];

        changes.AddRange(keys.Update([1, 2]));
        changes.AddRange(keys.Update([2, 3]));
        changes.AddRange(keys.Update([]));

        Assert.Equal([Down(1), Down(2), Up(1), Down(3), Up(2), Up(3)], changes);
    }

    [Fact]
    public void A_repeated_report_changes_nothing()
    {
        MxKeypadHeldKeys keys = new();
        keys.Update([4]);

        Assert.Empty(keys.Update([4]));
        Assert.Equal([4], keys.Held);
    }

    [Fact]
    public void Releases_come_before_presses()
    {
        MxKeypadHeldKeys keys = new();
        keys.Update([9]);

        Assert.Equal([Up(9), Down(1)], keys.Update([1]));
    }

    [Fact]
    public void Everything_held_can_be_released_at_once()
    {
        MxKeypadHeldKeys keys = new();
        keys.Update([3, 7]);

        Assert.Equal([Up(3), Up(7)], keys.ReleaseAll());
        Assert.Empty(keys.Held);
        Assert.Empty(keys.ReleaseAll());
    }

    [Fact]
    public void A_key_listed_twice_counts_once()
    {
        MxKeypadHeldKeys keys = new();

        Assert.Equal([Down(5)], keys.Update([5, 5]));
    }
}
