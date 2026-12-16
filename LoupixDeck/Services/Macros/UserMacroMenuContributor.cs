using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
// Both the app and the plugin SDK define IMenuContributor — this contributor implements the app-side one.
using IMenuContributor = LoupixDeck.Services.Commands.IMenuContributor;

namespace LoupixDeck.Services.Macros;

/// <summary>
/// Lists every user-defined macro as a leaf in a dedicated "User Macros" menu group.
/// Selecting an entry inserts <c>System.Macro(MacroName)</c> into the button command
/// (the CommandBuilder substitutes the entry's Name as the first parameter). A "Stop Macro"
/// folder lists the macros again to insert <c>System.StopMacro(MacroName)</c> (#794).
/// </summary>
public class UserMacroMenuContributor : IMenuContributor
{
    public const string GroupName = "User Macros";

    private readonly IMacroManager _macroManager;

    public UserMacroMenuContributor(IMacroManager macroManager)
    {
        _macroManager = macroManager;
    }

    public Task<IReadOnlyList<MenuEntry>> Contribute(ButtonTargets target)
    {
        var macros = _macroManager.Macros;
        if (macros.Count == 0)
            return Task.FromResult<IReadOnlyList<MenuEntry>>([]);

        var group = new MenuEntry(GroupName, string.Empty);
        var stopFolder = new MenuEntry("Stop Macro", string.Empty)
        {
            Icon = "\U000F04DB", // mdi-stop
            Description = "Cancel one running macro"
        };
        foreach (var macro in macros.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            group.Children.Add(new MenuEntry(macro.Name, "System.Macro"));
            stopFolder.Children.Add(new MenuEntry(macro.Name, "System.StopMacro"));
        }

        group.Children.Add(stopFolder);

        return Task.FromResult<IReadOnlyList<MenuEntry>>([group]);
    }
}
