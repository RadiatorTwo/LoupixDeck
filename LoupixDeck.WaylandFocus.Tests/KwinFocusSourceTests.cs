using LoupixDeck.WaylandFocus.Sources;

namespace LoupixDeck.WaylandFocus.Tests;

/// <summary>
/// The KWin callback arrives as three strings. These tests lock the mapping onto a focus
/// event. They do not need Plasma.
/// </summary>
public class KwinFocusSourceTests
{
    [Fact]
    public void ToFocus_ThreeStrings_AreTheWindow()
    {
        FocusInfo? focus = KwinFocusSource.ToFocus(
            "org.kde.konsole", "loupedeckapp : grok — Konsole", "26974");

        Assert.NotNull(focus);
        Assert.Equal("org.kde.konsole", focus!.AppId);
        Assert.Equal("loupedeckapp : grok — Konsole", focus.Title);
        Assert.Equal(26974, focus.Pid);
    }

    [Fact]
    public void ToFocus_EmptyStrings_AreNoWindow()
    {
        Assert.Null(KwinFocusSource.ToFocus("", "", "0"));
    }

    [Fact]
    public void OwnerLost_KeepsTheCurrentOwner_AndEndsWhenKWinChanges()
    {
        string? known = null;
        Assert.False(KwinFocusSource.OwnerLost(ref known, ":1.20"));
        Assert.False(KwinFocusSource.OwnerLost(ref known, ":1.20"));
        Assert.True(KwinFocusSource.OwnerLost(ref known, null));

        known = null;
        Assert.False(KwinFocusSource.OwnerLost(ref known, ":1.20"));
        Assert.True(KwinFocusSource.OwnerLost(ref known, ":1.44"));

        known = null;
        Assert.True(KwinFocusSource.OwnerLost(ref known, null));
    }
}
