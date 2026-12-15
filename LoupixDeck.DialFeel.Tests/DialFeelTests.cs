using LoupixDeck.Utils;
using Feel = LoupixDeck.Utils.DialFeel;

namespace LoupixDeck.DialFeel.Tests;

public class DialFeelTests
{
    private const long Frequency = 1000;

    [Fact]
    public void Normal_OneDetentIsOneStep()
    {
        DialFeelState state = new();

        Assert.Equal(1, Turn(state, 1, now: 0));
        Assert.Equal(-1, Turn(state, -1, now: 100));
    }

    /// <summary>A remote deck adds detents up. A command without a step count runs once for each step.</summary>
    [Theory]
    [InlineData(1, 1, 1, false, 1)]
    [InlineData(-3, 1, 1, false, 3)]
    [InlineData(1, 1, 4, false, 1)]
    [InlineData(3, 1, 4, false, 3)]
    [InlineData(6, 3, 1, false, 2)]
    [InlineData(3, 1, 1, true, 3)]
    public void Runs_OncePerStepWhateverItsSize(int delta, int detentsPerStep, int stepsPerDetent, bool accelerate, int runs)
    {
        int ticks = Feel.Apply(delta, false, detentsPerStep, stepsPerDetent, accelerate, new DialFeelState(), 0, 1000);
        Assert.Equal(runs, Feel.Runs(delta, ticks, stepsPerDetent, accelerate));
    }

    [Fact]
    public void Invert_FlipsTheSign()
    {
        DialFeelState state = new();

        Assert.Equal(-1, Turn(state, 1, now: 0, invert: true));
    }

    [Fact]
    public void Slow_FiresEverySecondDetent()
    {
        DialFeelState state = new();

        Assert.Equal(0, Turn(state, 1, now: 0, detentsPerStep: 2));
        Assert.Equal(1, Turn(state, 1, now: 120, detentsPerStep: 2));
        Assert.Equal(0, Turn(state, 1, now: 240, detentsPerStep: 2));
    }

    [Fact]
    public void Slow_DirectionChangeDropsTheRemainder()
    {
        DialFeelState state = new();

        Assert.Equal(0, Turn(state, 1, now: 0, detentsPerStep: 2));
        Assert.Equal(0, Turn(state, -1, now: 80, detentsPerStep: 2));
        Assert.Equal(-1, Turn(state, -1, now: 160, detentsPerStep: 2));
    }

    [Fact]
    public void Slow_APauseStartsANewTurn()
    {
        DialFeelState state = new();

        Assert.Equal(0, Turn(state, 1, now: 0, detentsPerStep: 2));
        Assert.Equal(0, Turn(state, 1, now: Feel.NewTurnMs, detentsPerStep: 2));
        Assert.Equal(1, Turn(state, 1, now: Feel.NewTurnMs + 100, detentsPerStep: 2));
    }

    [Fact]
    public void Fast_RepeatsTheStep()
    {
        DialFeelState state = new();

        Assert.Equal(3, Turn(state, 1, now: 0, stepsPerDetent: 3));
    }

    [Fact]
    public void Accelerate_WorkingPaceStaysAtOne()
    {
        DialFeelState state = new();

        Assert.Equal(1, Turn(state, 1, now: 0, accelerate: true));
        Assert.Equal(1, Turn(state, 1, now: 100, accelerate: true));
    }

    [Fact]
    public void Accelerate_AFullSpinReachesTheCap()
    {
        DialFeelState state = new();

        Assert.Equal(1, Turn(state, 1, now: 0, accelerate: true));
        Assert.Equal(Feel.MaxSteps, Turn(state, 1, now: Feel.AccelFullMs, accelerate: true));
    }

    [Fact]
    public void Accelerate_HalfwayUpTheRamp()
    {
        DialFeelState state = new();
        // (40 - 24) / (40 - 8) = 0.5, so the multiplier is 1 + 0.5 * 9 = 5.5, which rounds to 6.
        Assert.Equal(1, Turn(state, 1, now: 0, accelerate: true));
        Assert.Equal(6, Turn(state, 1, now: 24, accelerate: true));
    }

    [Fact]
    public void Accelerate_AReverseStartsAgainAtOne()
    {
        DialFeelState state = new();

        Assert.Equal(1, Turn(state, 1, now: 0, accelerate: true));
        Assert.Equal(Feel.MaxSteps, Turn(state, 1, now: Feel.AccelFullMs, accelerate: true));
        Assert.Equal(-1, Turn(state, -1, now: Feel.AccelFullMs * 2, accelerate: true));
    }

    private static int Turn(DialFeelState state, int delta, long now, bool invert = false,
        int detentsPerStep = 1, int stepsPerDetent = 1, bool accelerate = false)
        => Feel.Apply(delta, invert, detentsPerStep, stepsPerDetent, accelerate, state, now, Frequency);
}
