using System.Reflection;
using LoupixDeck.Commands;
using LoupixDeck.Commands.Base;
using LoupixDeck.Models;
using LoupixDeck.Services;

namespace LoupixDeck.Macros.Tests;

public class KeySequenceCommandTests
{
    private static readonly CommandAttribute Attribute =
        typeof(KeySequenceCommand).GetCustomAttribute<CommandAttribute>();

    private static readonly CommandInfo Info = new()
    {
        CommandName = Attribute.CommandName,
        LastParameterTakesRest = Attribute.LastParameterTakesRest,
        Parameters = [new ParameterDescriptor("Steps", typeof(string))]
    };

    [Fact]
    public async Task StructuredCallPlaysEveryStep()
    {
        // What the editor stores: the recorded sequence as one value.
        CommandCall call = CommandCall.Create(Info.CommandName, ["Home, OemMinus, Down, Ctrl+C, Home"]);

        Assert.Equal(["Home", "OemMinus", "Down", "Ctrl+C", "Home"], await Play(call.GetParameters(Info)));
    }

    [Fact]
    public async Task LegacyTextCallPlaysEveryStep()
    {
        CommandCall call = CommandCall.FromText("System.KeySequence(X, Alt,Ctrl+C)");

        Assert.Equal(["X", "Alt", "Ctrl+C"], await Play(call.GetParameters(Info)));
    }

    [Fact]
    public async Task StepsAsSeparateValuesStillPlay()
    {
        Assert.Equal(["X", "Alt", "Ctrl+C"], await Play(["X", "Alt", "Ctrl+C"]));
    }

    [Fact]
    public void LegacyTextCallGivesTheEditorTheWholeSequence()
    {
        // The editor shows the first value of the only parameter, so it must hold all steps.
        CommandCall call = CommandCall.FromText("System.KeySequence(X, Alt, Ctrl+C)");

        Assert.Equal("X, Alt, Ctrl+C", Assert.Single(call.GetParameters(Info)));
    }

    private static async Task<List<string>> Play(string[] parameters)
    {
        RecordingKeyboard keyboard = new();
        await new KeySequenceCommand(keyboard).Execute(parameters);
        return keyboard.Combinations;
    }

    private sealed class RecordingKeyboard : IUInputKeyboard
    {
        public List<string> Combinations { get; } = [];

        public bool Connected { get; set; } = true;

        public void SendKeyCombination(IReadOnlyList<string> keyNames) => Combinations.Add(string.Join("+", keyNames));

        public void SendKey(int keyCode) { }
        public void SendText(string text) { }
        public void KeyDown(string keyName) { }
        public void KeyUp(string keyName) { }
        public void Dispose() { }
    }
}
