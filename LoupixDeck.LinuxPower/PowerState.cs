using System.Text.RegularExpressions;

namespace LoupixDeck.LinuxPower;

/// <summary>What a power command asks the OS to do, and how its text answers are read.</summary>
public static class PowerState
{
    public const string Suspend = "loginctl suspend";
    public const string Reboot = "loginctl reboot";
    public const string PowerOff = "loginctl poweroff";
    public const string Inhibit = "systemd-inhibit --what=idle:sleep --who=LoupixDeck --why=Keep awake --mode=block sleep infinity";

    public static string SetProfile(string profile) => "powerprofilesctl set " + profile;

    public static string ProfileName(string getOutput)
    {
        if (string.IsNullOrWhiteSpace(getOutput))
            return "";
        return getOutput.Trim().Split('\n', 2)[0].Trim();
    }

    public static IReadOnlyList<string> ProfileNames(string listOutput)
    {
        var names = new List<string>();
        if (string.IsNullOrEmpty(listOutput))
            return names;
        foreach (var line in listOutput.Split('\n'))
        {
            var match = Regex.Match(line.Trim(), @"^\*?\s*([a-z0-9-]+):\s*$");
            if (match.Success)
                names.Add(match.Groups[1].Value);
        }
        return names;
    }

    public static int? Number(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var token = text.Trim().Split('\n', 2)[0].Trim();
        return int.TryParse(token, out var value) ? value : null;
    }

    public static int? PercentOf(int current, int max) =>
        max <= 0 ? null : (int)Math.Round(100.0 * current / max);

    public static int? Percent(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return int.TryParse(text.Trim(), out var value) && value >= 0 && value <= 100 ? value : null;
    }

    /// <summary>One dial tick moves the backlight by five percent, and the result stays inside 0–100.</summary>
    public static int Step(int currentPercent, int ticks) =>
        Math.Clamp(currentPercent + ticks * 5, 0, 100);

    public static string BrightnessSet(int percent) => "brightnessctl set " + percent + "%";
}
