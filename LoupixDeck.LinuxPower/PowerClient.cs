namespace LoupixDeck.LinuxPower;

public interface IPowerIo
{
    bool HasTool(string file);
    string Capture(string file, string arguments);
    Task<int> Start(string file, string arguments);
    IDisposable? Hold(string file, string arguments);
    bool Exists(string path);
    string Read(string path);
    void Write(string path, string text);
    IEnumerable<string> Directories(string path);
}

/// <summary>Reads and changes Linux power state. Missing tools and a desktop with no battery return empty answers.</summary>
public sealed class PowerClient
{
    private readonly IPowerIo _io;

    public PowerClient(IPowerIo io) => _io = io;

    public Task<int> Suspend() => RunLine(PowerState.Suspend);
    public Task<int> Reboot() => RunLine(PowerState.Reboot);
    public Task<int> PowerOff() => RunLine(PowerState.PowerOff);
    public IDisposable? KeepAwake() =>
        _io.HasTool("systemd-inhibit")
            ? _io.Hold("systemd-inhibit", "--what=idle:sleep --who=LoupixDeck --why=Keep awake --mode=block sleep infinity")
            : null;
    public Task<int> SetProfile(string profile) => RunLine(PowerState.SetProfile(profile));
    public Task<int> SetBrightness(int percent)
    {
        if (_io.HasTool("brightnessctl"))
            return RunLine(PowerState.BrightnessSet(percent));
        var dir = _io.Exists("/sys/class/backlight")
            ? _io.Directories("/sys/class/backlight").FirstOrDefault()
            : null;
        var max = dir == null ? null : PowerState.Number(_io.Read(Path.Combine(dir, "max_brightness")));
        if (dir == null || max is not > 0)
            return Task.FromResult(127);
        var value = (int)Math.Round(max.Value * (percent / 100.0));
        _io.Write(Path.Combine(dir, "brightness"), value.ToString());
        return Task.FromResult(0);
    }

    public string Profile()
    {
        if (!_io.HasTool("powerprofilesctl"))
            return "";
        return PowerState.ProfileName(_io.Capture("powerprofilesctl", "get"));
    }

    public string BatteryText()
    {
        var percent = BatteryPercent();
        return percent == null ? "" : percent + "%";
    }

    public int? BatteryPercent()
    {
        const string root = "/sys/class/power_supply";
        if (!_io.Exists(root))
            return null;
        foreach (var dir in _io.Directories(root))
        {
            var typePath = Path.Combine(dir, "type");
            var capacityPath = Path.Combine(dir, "capacity");
            if (!_io.Exists(typePath) || !_io.Exists(capacityPath))
                continue;
            if (!string.Equals(_io.Read(typePath).Trim(), "Battery", StringComparison.Ordinal))
                continue;
            var scopePath = Path.Combine(dir, "scope");
            if (_io.Exists(scopePath) && !string.Equals(_io.Read(scopePath).Trim(), "System", StringComparison.Ordinal))
                continue;
            var percent = PowerState.Percent(_io.Read(capacityPath));
            if (percent != null)
                return percent;
        }
        return null;
    }

    public int? BrightnessPercent()
    {
        if (_io.HasTool("brightnessctl"))
        {
            var current = PowerState.Number(_io.Capture("brightnessctl", "get"));
            var max = PowerState.Number(_io.Capture("brightnessctl", "max"));
            return current == null || max == null ? null : PowerState.PercentOf(current.Value, max.Value);
        }
        var sys = SysBrightness();
        return sys.Current == null || sys.Max == null ? null : PowerState.PercentOf(sys.Current.Value, sys.Max.Value);
    }

    public Task<int> StepBrightness(int ticks)
    {
        var current = BrightnessPercent() ?? 0;
        return SetBrightness(PowerState.Step(current, ticks));
    }

    private (int? Current, int? Max) SysBrightness()
    {
        const string root = "/sys/class/backlight";
        if (!_io.Exists(root))
            return (null, null);
        var dir = _io.Directories(root).FirstOrDefault();
        if (dir == null)
            return (null, null);
        return (PowerState.Number(_io.Read(Path.Combine(dir, "brightness"))),
            PowerState.Number(_io.Read(Path.Combine(dir, "max_brightness"))));
    }

    private Task<int> RunLine(string line)
    {
        var space = line.IndexOf(' ');
        var file = space < 0 ? line : line[..space];
        var args = space < 0 ? "" : line[(space + 1)..];
        return _io.HasTool(file) ? _io.Start(file, args) : Task.FromResult(127);
    }
}
