namespace LoupixDeck.Utils;

/// <summary>
/// How far one dial detent goes. The device reports a direction and a count, never a speed,
/// so speed is the gap since the previous detent on this dial. Defaults leave every detent
/// as one step in the reported direction.
/// </summary>
/// <remarks>
/// The acceleration thresholds were measured on a Loupedeck CT side encoder: a working turn
/// sits well above 40 ms between detents, and a full spin is about 8 ms. Below 40 ms the step
/// count ramps to <see cref="MaxSteps"/>. A gap of <see cref="NewTurnMs"/> or a direction
/// change starts a new turn, so a half-finished slow step is not saved across a pause.
/// </remarks>
public static class DialFeel
{
    public const int AccelFromMs = 40;
    public const int AccelFullMs = 8;
    public const int MaxSteps = 10;
    public const int NewTurnMs = 500;

    /// <summary>
    /// The tick delta to dispatch, or 0 when a slow setting is still waiting for more detents.
    /// Positive is the device's positive direction after <paramref name="invert"/>.
    /// </summary>
    public static int Apply(int delta, bool invert, int detentsPerStep, int stepsPerDetent, bool accelerate,
        DialFeelState state, long now, long frequency)
    {
        if (delta == 0)
            return 0;

        detentsPerStep = Math.Max(1, detentsPerStep);
        stepsPerDetent = Math.Max(1, stepsPerDetent);

        int sign = delta < 0 ? -1 : 1;
        if (invert)
            sign = -sign;
        int detents = Math.Abs(delta);

        bool fresh = !state.Seen;
        double intervalMs = 0;
        if (state.Seen && frequency > 0)
        {
            intervalMs = (now - state.LastTimestamp) * 1000.0 / frequency;
            fresh = intervalMs >= NewTurnMs;
        }

        // A reverse is a new turn: the ramp starts over, and a half-finished slow step is dropped.
        bool reversed = state.LastSign != 0 && state.LastSign != sign;
        if (fresh || reversed)
            state.Remainder = 0;

        state.Seen = true;
        state.LastTimestamp = now;
        state.LastSign = sign;

        if (accelerate)
        {
            state.Remainder = 0;
            double multiplier = fresh || reversed ? 1.0 : Multiplier(intervalMs);
            int steps = (int)Math.Round(detents * stepsPerDetent * multiplier, MidpointRounding.AwayFromZero);
            steps = Math.Clamp(steps, 1, MaxSteps);
            return sign * steps;
        }

        state.Remainder += detents;
        int fires = state.Remainder / detentsPerStep;
        state.Remainder %= detentsPerStep;
        return fires == 0 ? 0 : sign * fires * stepsPerDetent;
    }

    /// <summary>
    /// How often a command that takes no step count runs for a turn that <see cref="Apply"/> made
    /// <paramref name="ticks"/> of. A deck that adds detents up reports several in one event; a single
    /// detent still runs it once, whatever the speed settings are.
    /// </summary>
    public static int Runs(int delta, int ticks, int stepsPerDetent, bool accelerate) =>
        accelerate ? Math.Abs(delta) : Math.Abs(ticks) / Math.Max(1, stepsPerDetent);

    /// <summary>1 at a working pace, <see cref="MaxSteps"/> at a full spin.</summary>
    public static double Multiplier(double intervalMs)
    {
        if (intervalMs >= AccelFromMs)
            return 1;
        if (intervalMs <= AccelFullMs)
            return MaxSteps;

        double ramp = (AccelFromMs - intervalMs) / (AccelFromMs - AccelFullMs);
        return 1 + ramp * (MaxSteps - 1);
    }
}

/// <summary>Per-dial memory for <see cref="DialFeel.Apply"/>. One instance per physical dial.</summary>
public sealed class DialFeelState
{
    public bool Seen;
    public long LastTimestamp;
    public int Remainder;
    public int LastSign;
}
