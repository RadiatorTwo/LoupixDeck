using LoupixDeck.PluginSdk;

namespace LoupixDeck.LinuxPower;

public sealed class LinuxPowerPlugin : LoupixPlugin
{
    private readonly PowerClient _power;
    private IDisposable? _awake;

    public LinuxPowerPlugin() : this(new PowerClient(new LinuxPowerIo()))
    {
    }

    public LinuxPowerPlugin(PowerClient power) => _power = power;

    public override PluginMetadata Metadata { get; } = new()
    {
        Id = "linux-power",
        Name = "Linux Power",
        Version = new Version(1, 0, 0),
        SdkVersion = SdkInfo.Version,
        Author = "LoupixDeck",
        Description = "Suspend, power profiles, keep-awake, battery, and display brightness."
    };

    public override IEnumerable<IPluginCommand> GetCommands()
    {
        yield return new PowerButton("LinuxPower.Suspend", "Suspend", () => _power.Suspend());
        yield return new PowerButton("LinuxPower.Reboot", "Reboot", () => _power.Reboot());
        yield return new PowerButton("LinuxPower.PowerOff", "Power off", () => _power.PowerOff());
        yield return new KeepAwakeCommand(this);
        yield return new ProfileButton("LinuxPower.ProfilePowerSaver", "Power saver", "power-saver", _power);
        yield return new ProfileButton("LinuxPower.ProfileBalanced", "Balanced", "balanced", _power);
        yield return new ProfileButton("LinuxPower.ProfilePerformance", "Performance", "performance", _power);
        yield return new ProfileDisplay(_power);
        yield return new BatteryDisplay(_power);
        yield return new BrightnessDial(_power);
    }

    public override void Shutdown() => ReleaseAwake();

    private void ReleaseAwake()
    {
        _awake?.Dispose();
        _awake = null;
    }

    private sealed class PowerButton : IPluginCommand
    {
        private readonly Func<Task> _run;

        public PowerButton(string name, string label, Func<Task> run)
        {
            _run = run;
            Descriptor = new CommandDescriptor { CommandName = name, DisplayName = label, Group = "Power" };
        }

        public CommandDescriptor Descriptor { get; }
        public ButtonTargets SupportedTargets => ButtonTargets.All;
        public Task Execute(CommandContext ctx) => _run();
    }

    private sealed class KeepAwakeCommand : IDisplayCommand
    {
        private readonly LinuxPowerPlugin _plugin;

        public KeepAwakeCommand(LinuxPowerPlugin plugin)
        {
            _plugin = plugin;
            Descriptor = new CommandDescriptor { CommandName = "LinuxPower.KeepAwake", DisplayName = "Keep awake", Group = "Power" };
        }

        public CommandDescriptor Descriptor { get; }
        public ButtonTargets SupportedTargets => ButtonTargets.All;
        public TimeSpan UpdateInterval => TimeSpan.FromSeconds(2);

        public async Task Execute(CommandContext ctx)
        {
            if (_plugin._awake != null)
            {
                _plugin.ReleaseAwake();
                return;
            }
            _plugin._awake = _plugin._power.KeepAwake();
            await Task.CompletedTask;
        }

        public string GetText(CommandContext ctx) => _plugin._awake == null ? "Off" : "On";
    }

    private sealed class ProfileButton : IPluginCommand
    {
        private readonly string _profile;
        private readonly PowerClient _power;

        public ProfileButton(string name, string label, string profile, PowerClient power)
        {
            _profile = profile;
            _power = power;
            Descriptor = new CommandDescriptor { CommandName = name, DisplayName = label, Group = "Power" };
        }

        public CommandDescriptor Descriptor { get; }
        public ButtonTargets SupportedTargets => ButtonTargets.All;
        public Task Execute(CommandContext ctx) => _power.SetProfile(_profile);
    }

    private sealed class ProfileDisplay : IDisplayCommand
    {
        private readonly PowerClient _power;

        public ProfileDisplay(PowerClient power)
        {
            _power = power;
            Descriptor = new CommandDescriptor { CommandName = "LinuxPower.Profile", DisplayName = "Power profile", Group = "Power" };
        }

        public CommandDescriptor Descriptor { get; }
        public ButtonTargets SupportedTargets => ButtonTargets.TouchButton;
        public TimeSpan UpdateInterval => TimeSpan.FromSeconds(5);
        public Task Execute(CommandContext ctx) => Task.CompletedTask;
        public string GetText(CommandContext ctx) => _power.Profile();
    }

    private sealed class BatteryDisplay : IDisplayCommand
    {
        private readonly PowerClient _power;

        public BatteryDisplay(PowerClient power)
        {
            _power = power;
            Descriptor = new CommandDescriptor { CommandName = "LinuxPower.Battery", DisplayName = "Battery", Group = "Power" };
        }

        public CommandDescriptor Descriptor { get; }
        public ButtonTargets SupportedTargets => ButtonTargets.TouchButton;
        public TimeSpan UpdateInterval => TimeSpan.FromSeconds(10);
        public Task Execute(CommandContext ctx) => Task.CompletedTask;
        public string GetText(CommandContext ctx) => _power.BatteryText();
    }

    private sealed class BrightnessDial : IAdjustmentCommand
    {
        private readonly PowerClient _power;

        public BrightnessDial(PowerClient power)
        {
            _power = power;
            Descriptor = new CommandDescriptor
            {
                CommandName = "LinuxPower.Brightness",
                DisplayName = "Display brightness",
                Group = "Power"
            };
        }

        public CommandDescriptor Descriptor { get; }
        public ButtonTargets SupportedTargets => ButtonTargets.RotaryEncoder;
        public Task Execute(CommandContext ctx) => Task.CompletedTask;
        public Task ApplyAdjustment(CommandContext ctx, int ticks) => _power.StepBrightness(ticks);
        public Task ApplyReset(CommandContext ctx) => _power.SetBrightness(50);

        public AdjustmentValue? GetValue(CommandContext ctx)
        {
            var percent = _power.BrightnessPercent();
            return percent == null ? null : new AdjustmentValue(percent.Value / 100.0, percent + "%");
        }
    }
}
