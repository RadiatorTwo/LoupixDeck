using LoupixDeck.Models.Macros;
using LoupixDeck.Services.Macros;

namespace LoupixDeck.Macros.Tests;

/// <summary>
/// A macro runner without devices or input backends. The tests only use steps that need neither,
/// and read results from global variables.
/// </summary>
internal sealed class MacroTestHost
{
    public MacroGlobalVariables Globals { get; } = new();
    public MacroExecutionRegistry Registry { get; } = new();
    public MacroRunner Runner { get; }

    public MacroTestHost(params string[] globals)
    {
        Globals.Configure(globals.Select(name => new MacroGlobalVariable { Name = name, InitialValue = "0" }));
        Runner = NewRunner();
    }

    /// <summary>Another runner on the same registry, like the one of a second device.</summary>
    public MacroRunner NewRunner() => new(null, null, null, new MacroStopCoordinator(),
        new MacroConditionEvaluator(null), Registry, null, null, Globals);

    public string Value(string name) => Globals.TryGet(name, out string value) ? value : null;

    public async Task WaitForValue(string name, string expected)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (Value(name) != expected)
            await Task.Delay(5, timeout.Token);
    }

    public static Macro Macro(string name, params MacroStep[] steps) => new() { Name = name, Steps = [.. steps] };

    public static SetVariableStep Increment(string name) =>
        new() { Name = name, Operation = VariableOperation.Increment, Value = "1" };
}
