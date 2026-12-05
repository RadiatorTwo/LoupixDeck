using LoupixDeck.LinuxPower;

namespace LoupixDeck.LinuxPower.Tests;

public class PowerTests
{
    [Fact]
    public void AProfileListKeepsTheNamedProfiles()
    {
        var text = """
              performance:
                Driver: intel_pstate

            * balanced:
                Driver: intel_pstate

              power-saver:
                Driver: intel_pstate
            """;

        Assert.Equal(["performance", "balanced", "power-saver"], PowerState.ProfileNames(text));
        Assert.Equal("balanced", PowerState.ProfileName("balanced\n"));
    }

    [Fact]
    public void ADialTickMovesBrightnessByFivePercent()
    {
        Assert.Equal(55, PowerState.Step(50, 1));
        Assert.Equal(0, PowerState.Step(2, -1));
        Assert.Equal(100, PowerState.Step(98, 1));
    }

    [Fact]
    public void SuspendRebootAndPowerOffAreTheLoginctlCommands()
    {
        Assert.Equal("loginctl suspend", PowerState.Suspend);
        Assert.Equal("loginctl reboot", PowerState.Reboot);
        Assert.Equal("loginctl poweroff", PowerState.PowerOff);
    }

    [Fact]
    public void BatteryIgnoresASupplyThatIsNotABattery()
    {
        var io = new FakeIo();
        io.Dirs["/sys/class/power_supply"] = ["/sys/class/power_supply/hid", "/sys/class/power_supply/BAT0"];
        io.Files["/sys/class/power_supply/hid/type"] = "Battery";
        io.Files["/sys/class/power_supply/hid/scope"] = "Device";
        io.Files["/sys/class/power_supply/hid/capacity"] = "10";
        io.Files["/sys/class/power_supply/BAT0/type"] = "Battery";
        io.Files["/sys/class/power_supply/BAT0/scope"] = "System";
        io.Files["/sys/class/power_supply/BAT0/capacity"] = "42";

        Assert.Equal(42, new PowerClient(io).BatteryPercent());
        Assert.Equal("42%", new PowerClient(io).BatteryText());
    }

    [Fact]
    public async Task BrightnessWritesTheBacklightWhenBrightnessctlIsMissing()
    {
        var io = new FakeIo();
        io.Dirs["/sys/class/backlight"] = ["/sys/class/backlight/intel"];
        io.Files["/sys/class/backlight/intel/brightness"] = "50";
        io.Files["/sys/class/backlight/intel/max_brightness"] = "200";

        var client = new PowerClient(io);
        Assert.Equal(25, client.BrightnessPercent());
        Assert.Equal(0, await client.StepBrightness(1));
        Assert.Equal("60", io.Files["/sys/class/backlight/intel/brightness"]);
    }

    [Fact]
    public async Task SuspendIsNotRunWhenLoginctlIsMissing()
    {
        var io = new FakeIo();
        Assert.Equal(127, await new PowerClient(io).Suspend());
        Assert.Empty(io.Started);
    }

    [Fact]
    public void ThisMachineIsReadWithoutChangingPower()
    {
        var client = new PowerClient(new LinuxPowerIo());
        var battery = client.BatteryPercent();
        var brightness = client.BrightnessPercent();
        Assert.True(battery is null or >= 0 and <= 100);
        Assert.True(brightness is null or >= 0 and <= 100);
    }

    [Fact]
    public void ThePluginOffersThePowerCommandsTheHostDoesNot()
    {
        var names = new LinuxPowerPlugin(new PowerClient(new FakeIo())).GetCommands()
            .Select(c => c.Descriptor.CommandName)
            .ToArray();

        Assert.Contains("LinuxPower.Suspend", names);
        Assert.Contains("LinuxPower.Reboot", names);
        Assert.Contains("LinuxPower.PowerOff", names);
        Assert.Contains("LinuxPower.KeepAwake", names);
        Assert.Contains("LinuxPower.Battery", names);
        Assert.Contains("LinuxPower.Brightness", names);
        Assert.DoesNotContain(names, n => n.StartsWith("System.Brightness", StringComparison.Ordinal));
    }

    private sealed class FakeIo : IPowerIo
    {
        public Dictionary<string, string> Files { get; } = new();
        public Dictionary<string, string[]> Dirs { get; } = new();
        public List<string> Started { get; } = [];

        public bool HasTool(string file) => false;
        public string Capture(string file, string arguments) => "";
        public Task<int> Start(string file, string arguments)
        {
            Started.Add(file + " " + arguments);
            return Task.FromResult(0);
        }
        public IDisposable? Hold(string file, string arguments) => new Held();
        public bool Exists(string path) => Files.ContainsKey(path) || Dirs.ContainsKey(path);
        public string Read(string path) => Files.TryGetValue(path, out var text) ? text : "";
        public void Write(string path, string text) => Files[path] = text;
        public IEnumerable<string> Directories(string path) =>
            Dirs.TryGetValue(path, out var dirs) ? dirs : [];

        private sealed class Held : IDisposable
        {
            public void Dispose() { }
        }
    }
}
