using LoupixDeck.Commands;
using LoupixDeck.Models.Macros;
using LoupixDeck.Services.Portable;
using Newtonsoft.Json.Linq;
using static LoupixDeck.Macros.Tests.MacroTestHost;

namespace LoupixDeck.Macros.Tests;

public class StopMacroTests
{
    [Fact]
    public async Task StopsAllRunsOfOneMacroAndNoOther()
    {
        MacroTestHost host = new("a", "b");
        Macro a = Endless("A", "a");
        a.ExecutionMode = MacroExecutionMode.AllowParallel;
        using CancellationTokenSource stopB = new();

        Task first = host.Runner.Run(a);
        Task second = host.NewRunner().Run(a);
        Task other = host.Runner.Run(Endless("B", "b"), stopB.Token);
        await host.WaitForValue("a", "2");
        await host.WaitForValue("b", "1");

        await new StopMacroCommand(host.Registry).Execute([" a "]);

        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(other.IsCompleted);

        await stopB.CancelAsync();
        await other.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task StopsAMacroThatWaitsForAPress()
    {
        MacroTestHost host = new();
        Task run = host.Runner.Run(Macro("A", new WaitForConditionStep
        {
            Condition = new MacroCondition { Type = ConditionType.TriggerButtonPressedAgain },
            TimeoutMilliseconds = 0
        }));

        host.Registry.Cancel("A");

        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void StoppingAMacroThatDoesNotRunDoesNothing()
    {
        new MacroTestHost().Registry.Cancel("Unknown");
    }

    [Fact]
    public void ProfilePackagesFollowStopMacroReferences()
    {
        JObject payload = JObject.Parse(
            """{"Command":"System.StopMacro(Old) && System.StopMacros","FnCommand":"System.Macro(Old)"}""");

        Assert.Equal(["Old"], PortableCommandScanner.CollectMacroNames(payload));

        PortablePayloadRewriter.RenameMacroReferences(payload, new Dictionary<string, string> { ["Old"] = "New" });

        Assert.Equal("System.StopMacro(New) && System.StopMacros", (string)payload["Command"]);
        Assert.Equal("System.Macro(New)", (string)payload["FnCommand"]);
    }

    private static Macro Endless(string name, string counter) => Macro(name,
        Increment(counter),
        new RepeatStartStep { Infinite = true },
        new DelayStep { Milliseconds = 10 },
        new RepeatEndStep());
}
