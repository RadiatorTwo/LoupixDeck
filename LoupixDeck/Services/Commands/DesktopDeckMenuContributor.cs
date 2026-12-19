using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.RemoteDeck;
// Both the app and the plugin SDK define IMenuContributor — this contributor implements the app-side one.
using IMenuContributor = LoupixDeck.Services.Commands.IMenuContributor;

namespace LoupixDeck.Services.Commands;

/// <summary>Adds an entry per desktop deck to the "Device Control" command group, which shows or hides
/// its window (issue #805).</summary>
public sealed class DesktopDeckMenuContributor(IGroupCatalog groupCatalog, IDesktopDeckSwitch decks) : IMenuContributor
{
    private const string GroupName = "Device Control";

    public Task<IReadOnlyList<MenuEntry>> Contribute(ButtonTargets target)
    {
        IReadOnlyList<RemoteDeviceInfo> known = decks.Decks;
        if (known.Count == 0)
            return Task.FromResult<IReadOnlyList<MenuEntry>>([]);

        GroupInfo info = groupCatalog.Resolve(GroupName);
        MenuEntry group = new(GroupName, string.Empty)
        {
            Icon = info.Icon,
            Description = info.Description,
            Section = info.Section
        };
        foreach (RemoteDeviceInfo deck in known)
        {
            group.Children.Add(new MenuEntry(Loc.Tr("DesktopDeckMenu_ToggleFmt", deck.Name), "DesktopDeck.Toggle")
            {
                Icon = info.Icon,
                Parameters = new Dictionary<string, string> { ["Deck"] = deck.Id }
            });
        }

        return Task.FromResult<IReadOnlyList<MenuEntry>>([group]);
    }
}
