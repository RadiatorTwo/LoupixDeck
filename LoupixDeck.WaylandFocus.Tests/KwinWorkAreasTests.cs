using LoupixDeck.WaylandFocus.Sources;
using Xunit;

namespace LoupixDeck.WaylandFocus.Tests;

public sealed class KwinWorkAreasTests
{
    [Fact]
    public void ReadsOneEntryPerScreen()
    {
        Assert.Equal(
            [new KwinWorkArea(0, 0, 1920, 1080, 0, 0, 1920, 1036), new KwinWorkArea(-1280, 0, 1280, 720, -1280, 0, 1280, 720)],
            KwinWorkAreas.Parse("0 0 1920 1080 0 0 1920 1036;-1280 0 1280 720 -1280 0 1280 720"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0 0 1920 1080")]
    [InlineData("0 0 1920 1080 0 0 NaN 1036")]
    public void LeavesOutWhatItCannotRead(string text) => Assert.Empty(KwinWorkAreas.Parse(text));
}
