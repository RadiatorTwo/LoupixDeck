using LoupixDeck.Models.Macros;
using static LoupixDeck.Macros.Tests.MacroTestHost;

namespace LoupixDeck.Macros.Tests;

public class PressedAgainTests
{
    [Theory]
    [InlineData(MacroExecutionMode.RunOnce)]
    [InlineData(MacroExecutionMode.RestartOnTrigger)]
    [InlineData(MacroExecutionMode.AllowParallel)]
    public async Task SecondTriggerEndsTheWaitInsteadOfStartingARun(MacroExecutionMode mode)
    {
        MacroTestHost host = new("started", "finished");
        Macro macro = Macro("A", Increment("started"), WaitForPress(), Increment("finished"));
        macro.ExecutionMode = mode;

        Task run = host.Runner.Run(macro);
        await host.WaitForValue("started", "1");
        Assert.False(run.IsCompleted);

        // From another device, to show the press is matched by macro and not by runner.
        await host.NewRunner().Run(macro);
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("1", host.Value("started"));
        Assert.Equal("1", host.Value("finished"));
    }

    [Fact]
    public async Task EachPressSatisfiesOneWait()
    {
        MacroTestHost host = new("step");
        Macro macro = Macro("A", WaitForPress(), Increment("step"), WaitForPress(), Increment("step"));

        Task run = host.Runner.Run(macro);
        await host.Runner.Run(macro);
        await host.WaitForValue("step", "1");
        await Task.Delay(100);
        Assert.Equal("1", host.Value("step"));

        await host.Runner.Run(macro);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("2", host.Value("step"));
    }

    [Fact]
    public async Task PressBeforeTheWaitCounts()
    {
        MacroTestHost host = new("started", "finished");
        Macro macro = Macro("A", Increment("started"), new DelayStep { Milliseconds = 150 },
            WaitForPress(), Increment("finished"));

        Task run = host.Runner.Run(macro);
        await host.WaitForValue("started", "1");
        await host.Runner.Run(macro);

        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("1", host.Value("finished"));
    }

    [Fact]
    public async Task WaitStillTimesOutWithoutAPress()
    {
        MacroTestHost host = new("finished");
        WaitForConditionStep wait = WaitForPress();
        wait.TimeoutMilliseconds = 50;
        wait.OnTimeout = WaitTimeoutBehavior.Fail;

        await host.Runner.Run(Macro("A", wait, Increment("finished"))).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("0", host.Value("finished"));
    }

    [Fact]
    public async Task MacroRunsAgainAfterTheWaitingRunEnded()
    {
        MacroTestHost host = new("started");
        Macro macro = Macro("A", Increment("started"), WaitForPress());

        for (int i = 0; i < 2; i++)
        {
            Task run = host.Runner.Run(macro);
            await host.Runner.Run(macro);
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal("2", host.Value("started"));
    }

    [Fact]
    public async Task RunOnceMacroWithoutTheConditionStillIgnoresTheSecondTrigger()
    {
        MacroTestHost host = new("started");
        Macro macro = Macro("A", Increment("started"), new DelayStep { Milliseconds = 150 });

        Task run = host.Runner.Run(macro);
        await host.Runner.Run(macro);
        await run;

        Assert.Equal("1", host.Value("started"));
    }

    private static WaitForConditionStep WaitForPress() => new()
    {
        Condition = new MacroCondition { Type = ConditionType.TriggerButtonPressedAgain },
        TimeoutMilliseconds = 0
    };
}
