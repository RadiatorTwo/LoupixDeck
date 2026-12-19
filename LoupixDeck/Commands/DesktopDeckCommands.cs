using LoupixDeck.Commands.Base;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Commands;

// Hidden: the picker offers it per deck through DesktopDeckMenuContributor (issue #805).
[Command("DesktopDeck.Toggle", "Show/Hide Desktop Deck", "Device Control",
    parameterTemplate: "({Deck})",
    parameterNames: ["Deck"],
    parameterTypes: [typeof(string)],
    Hidden = true,
    Description = "Show a desktop deck, or hide it when it is visible")]
public sealed class ToggleDesktopDeckCommand(IDesktopDeckSwitch decks) : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        string id = parameters is { Length: 1 } ? parameters[0].Trim() : null;
        if (string.IsNullOrEmpty(id))
            Console.WriteLine("Usage: DesktopDeck.Toggle(deckId)");
        else
            decks.Toggle(id);
        return Task.CompletedTask;
    }
}
