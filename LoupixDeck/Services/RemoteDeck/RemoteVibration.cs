using LoupixDeck.LoupedeckDevice;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// Translates the effects of the haptic chip in Loupedeck devices into steps that any client can play.
/// </summary>
public static class RemoteVibration
{
    private static readonly double[] Rising = [0.2, 0.4, 0.6, 0.8, 1];
    private static readonly double[] RisingToHalf = [0.1, 0.2, 0.3, 0.4, 0.5];

    /// <param name="effect">One of <see cref="Constants.VibrationPattern"/>. An unknown one is a click.</param>
    /// <returns>The steps; none for <see cref="Constants.VibrationPattern.Off"/>.</returns>
    public static IReadOnlyList<VibrationStep> Steps(byte effect) => effect switch
    {
        Constants.VibrationPattern.Off => [],
        Constants.VibrationPattern.StrongClickMed => [new(20, 0.6)],
        Constants.VibrationPattern.StrongClickSoft => [new(15, 0.3)],
        Constants.VibrationPattern.SoftBump => [new(30, 0.5)],
        Constants.VibrationPattern.Medium => [new(20, 1), new(80, 0), new(20, 1)],
        Constants.VibrationPattern.TripleClick => [new(20, 1), new(80, 0), new(20, 1), new(80, 0), new(20, 1)],
        Constants.VibrationPattern.StrongBuzz => [new(150, 1)],
        Constants.VibrationPattern.Long => [new(750, 1)],
        Constants.VibrationPattern.LongAlert => [new(1000, 1)],
        Constants.VibrationPattern.VeryLong => [new(11_500, 1)],
        Constants.VibrationPattern.Low => [new(100, 0.6)],
        Constants.VibrationPattern.ShortLow => [new(100, 0.4)],
        Constants.VibrationPattern.ShortLower => [new(100, 0.2)],
        Constants.VibrationPattern.Lower => [new(150, 1)],
        Constants.VibrationPattern.Lowest => [new(150, 0.8)],
        Constants.VibrationPattern.Rumble5 => [new(300, 0.5)],
        Constants.VibrationPattern.Rumble4 => [new(300, 0.4)],
        Constants.VibrationPattern.Rumble3 => [new(300, 0.3)],
        Constants.VibrationPattern.Rumble2 => [new(300, 0.2)],
        Constants.VibrationPattern.Rumble1 => [new(300, 0.1)],
        Constants.VibrationPattern.AscendSlow or Constants.VibrationPattern.AscendMed => Ramp(Rising, 60),
        Constants.VibrationPattern.AscendFast => Ramp(Rising, 30),
        Constants.VibrationPattern.DescendSlow or Constants.VibrationPattern.DescendMed => Ramp(Rising.Reverse(), 60),
        Constants.VibrationPattern.DescendFast => Ramp(Rising.Reverse(), 30),
        Constants.VibrationPattern.RiseFall => Ramp(RisingToHalf, 60),
        Constants.VibrationPattern.Buzz => Ramp(RisingToHalf, 30),
        Constants.VibrationPattern.RevSlowest or Constants.VibrationPattern.RevSlow or Constants.VibrationPattern.RevMed
            or Constants.VibrationPattern.RevFast => Ramp(RisingToHalf.Reverse(), 60),
        Constants.VibrationPattern.RevFaster or Constants.VibrationPattern.RevFastest => Ramp(RisingToHalf.Reverse(), 30),
        _ => [new(20, 1)]
    };

    private static VibrationStep[] Ramp(IEnumerable<double> strengths, int ms) =>
        [.. strengths.Select(strength => new VibrationStep(ms, strength))];
}
