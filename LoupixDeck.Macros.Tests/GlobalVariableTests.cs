using LoupixDeck.Models.Macros;
using LoupixDeck.Services.Macros;
using Newtonsoft.Json;
using static LoupixDeck.Macros.Tests.MacroTestHost;

namespace LoupixDeck.Macros.Tests;

public class GlobalVariableTests
{
    [Fact]
    public async Task DeclaredVariableKeepsItsValueBetweenRunsAndMacros()
    {
        MacroTestHost host = new("count");

        await host.Runner.Run(Macro("A", Increment("count")));
        await host.Runner.Run(Macro("A", Increment(" COUNT ")));
        await host.Runner.Run(Macro("B", Increment("count")));

        Assert.Equal("3", host.Value("count"));
    }

    [Fact]
    public async Task UndeclaredVariableStartsFreshInEveryRun()
    {
        MacroTestHost host = new("result");
        Macro macro = Macro("A",
            Increment("local"),
            new SetVariableStep { Name = "result", Value = "{local}" });

        await host.Runner.Run(macro);
        await host.Runner.Run(macro);

        Assert.Equal("1", host.Value("result"));
    }

    [Fact]
    public async Task ConditionAndRepeatCountReadGlobals()
    {
        MacroTestHost host = new("times", "hits");
        host.Globals.TrySet("times", "3");

        await host.Runner.Run(Macro("A",
            new IfStep
            {
                Condition = new MacroCondition { Type = ConditionType.Variable, Target = "times", Operand = "3" }
            },
            new RepeatStartStep { Mode = RepeatMode.Variable, CountVariable = "times" },
            Increment("hits"),
            new RepeatEndStep(),
            new EndIfStep()));

        Assert.Equal("3", host.Value("hits"));
    }

    [Fact]
    public async Task ParallelIncrementsLoseNoUpdate()
    {
        MacroTestHost host = new("count");

        await Task.WhenAll(Enumerable.Range(0, 8).Select(n => Task.Run(() => host.Runner.Run(Macro($"M{n}",
            new RepeatStartStep { Count = 1000 }, Increment("count"), new RepeatEndStep())))));

        Assert.Equal("8000", host.Value("count"));
    }

    [Fact]
    public void ConfigureKeepsValuesOfUnchangedDeclarations()
    {
        MacroGlobalVariables globals = new();
        globals.Configure([New("a", "1"), New("b", "1"), New("c", "1")]);
        globals.TrySet("a", "9");
        globals.TrySet("b", "9");

        globals.Configure([New("A", "1"), New("b", "2")]);

        Assert.True(globals.TryGet("a", out string a));
        Assert.True(globals.TryGet("b", out string b));
        Assert.Equal("9", a);
        Assert.Equal("2", b);
        Assert.False(globals.TryGet("c", out _));
    }

    [Fact]
    public void OldMacroFileLoadsWithoutGlobals()
    {
        MacroSettings settings = JsonConvert.DeserializeObject<MacroSettings>(
            """{"Version":2,"Macros":[],"StopHotkey":"Ctrl+Q"}""");

        Assert.Empty(settings.GlobalVariables);
        Assert.Equal("Ctrl+Q", settings.StopHotkey);
    }

    [Fact]
    public void GlobalsSurviveARoundTrip()
    {
        string json = JsonConvert.SerializeObject(new MacroSettings { GlobalVariables = [New("mode", "off")] });

        MacroGlobalVariable variable = Assert.Single(
            JsonConvert.DeserializeObject<MacroSettings>(json).GlobalVariables);
        Assert.Equal("mode", variable.Name);
        Assert.Equal("off", variable.InitialValue);
    }

    private static MacroGlobalVariable New(string name, string value) => new() { Name = name, InitialValue = value };
}
