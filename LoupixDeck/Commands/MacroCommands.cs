using LoupixDeck.Commands.Base;
using LoupixDeck.Services;
using LoupixDeck.Services.Macros;
using LoupixDeck.Services.TextPaste;

namespace LoupixDeck.Commands;

[Command(
    "System.SimpleMacro",
    "Simple Macro",
    "Macros",
    "({Text})",
    ["Text"],
    [typeof(string)],
    Platform = CommandPlatform.All,
    LastParameterTakesRest = true,
    Icon = "\U000F040A", // mdi-play
    Description = "Run a basic macro")]
public class SimpleMacroCommand(IUInputKeyboard uInputKeyboard) : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        if (parameters.Length != 1)
        {
            Console.WriteLine("Invalid Parametercount");
            return Task.CompletedTask;
        }

        uInputKeyboard.SendText(parameters[0]);
        return Task.CompletedTask;
    }
}

[Command(
    "System.PasteText",
    "Paste Text",
    "Macros",
    "({Text})",
    ["Text"],
    [typeof(string)],
    ParameterPickers = [ParameterPicker.MultiLineText],
    LastParameterTakesRest = true,
    Platform = CommandPlatform.All,
    Icon = "\U000F0192", // mdi-content-paste
    Description = "Paste a text through the clipboard")]
public class PasteTextCommand(ITextPaster textPaster) : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        // LastParameterTakesRest: the text arrives in one piece, commas included.
        if (parameters.Length != 1)
        {
            Console.WriteLine("Usage: System.PasteText(text)");
            return Task.CompletedTask;
        }

        return textPaster.PasteAsync(parameters[0], null);
    }
}

[Command(
    "System.KeyCombination",
    "Key Combination",
    "Macros",
    "({Keys})",
    ["Keys"],
    [typeof(string)],
    ParameterPickers = [ParameterPicker.KeyCombination],
    Platform = CommandPlatform.All,
    Icon = "\U000F030C", // mdi-keyboard
    Description = "Execute key sequences")]
public class KeyCombinationCommand(IUInputKeyboard uInputKeyboard) : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        if (parameters.Length != 1)
        {
            Console.WriteLine("Invalid Parametercount");
            return Task.CompletedTask;
        }

        // e.g. "Ctrl+C" or "Ctrl + Shift + Esc"
        var keys = parameters[0]
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (keys.Length == 0)
            return Task.CompletedTask;

        uInputKeyboard.SendKeyCombination(keys);
        return Task.CompletedTask;
    }
}

[Command(
    "System.KeySequence",
    "Key Sequence",
    "Macros",
    "({Steps})",
    ["Steps"],
    [typeof(string)],
    ParameterPickers = [ParameterPicker.KeySequence],
    LastParameterTakesRest = true,
    Platform = CommandPlatform.All,
    Icon = "\U000F030C", // mdi-keyboard
    Description = "Play several key presses one after another")]
public class KeySequenceCommand(IUInputKeyboard uInputKeyboard) : IExecutableCommand
{
    /// <summary>
    /// Gap between two steps. Without it a repeated key arrives as one long press instead of two
    /// separate ones, and the target application sees a single keystroke.
    /// </summary>
    private const int StepGapMs = 40;

    public Task Execute(string[] parameters)
    {
        // A sequence is a comma-separated list of ordinary combos, e.g. "X, Alt, Alt, Ctrl+C".
        // It arrives as one value, so it is split here. A caller that passes the steps as separate
        // values gets the same result.
        // The steps run one after another (unlike System.KeyCombination, which holds every key at
        // once), so the same key may appear several times — that is the point of a sequence.
        string[] steps = parameters
            .SelectMany(p => p.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToArray();

        if (steps.Length == 0)
        {
            Console.WriteLine("Usage: System.KeySequence(step[,step…]), e.g. System.KeySequence(X,Alt,Ctrl+C)");
            return Task.CompletedTask;
        }

        for (int i = 0; i < steps.Length; i++)
        {
            string[] keys = steps[i]
                .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (keys.Length == 0)
                continue;

            uInputKeyboard.SendKeyCombination(keys);

            if (i < steps.Length - 1)
                Thread.Sleep(StepGapMs);
        }

        return Task.CompletedTask;
    }
}

[Command(
    "System.Macro",
    "Macro",
    "User Macros",
    "({Name})",
    ["Name"],
    [typeof(string)],
    Platform = CommandPlatform.All,
    // Hidden from the generic group listing — UserMacroMenuContributor emits one
    // menu entry per defined macro instead of a single "Macro" leaf.
    Hidden = true)]
public class MacroCommand(IMacroManager macroManager, MacroRunner macroRunner) : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        if (parameters.Length != 1)
        {
            Console.WriteLine("Invalid Parametercount");
            return Task.CompletedTask;
        }

        var macro = macroManager.Get(parameters[0]);
        if (macro == null)
        {
            Console.Error.WriteLine($"[MacroCommand] Macro '{parameters[0]}' not found.");
            return Task.CompletedTask;
        }

        return macroRunner.Run(macro);
    }
}

[Command(
    "System.StopMacro",
    "Stop Macro",
    "User Macros",
    "({Name})",
    ["Name"],
    [typeof(string)],
    Platform = CommandPlatform.All,
    Icon = "\U000F04DB", // mdi-stop
    Description = "Cancel one running macro",
    // UserMacroMenuContributor emits one menu entry per defined macro.
    Hidden = true)]
public class StopMacroCommand(IMacroExecutionRegistry executionRegistry) : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        if (parameters.Length != 1)
        {
            Console.WriteLine("Invalid Parametercount");
            return Task.CompletedTask;
        }

        executionRegistry.Cancel(parameters[0]);
        return Task.CompletedTask;
    }
}

[Command(
    "System.StopMacros",
    "Stop Macros",
    "User Macros",
    Platform = CommandPlatform.All,
    Icon = "\U000F04DB", // mdi-stop
    Description = "Cancel all running macros")]
public class StopMacrosCommand(MacroRunner macroRunner) : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        // Cancels every running macro — the user-assignable Stop trigger.
        macroRunner.CancelAll();
        return Task.CompletedTask;
    }
}