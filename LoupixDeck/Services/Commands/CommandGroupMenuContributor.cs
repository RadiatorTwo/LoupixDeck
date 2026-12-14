using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Registry;
using LoupixDeck.Services.Companion;

namespace LoupixDeck.Services.Commands;

/// <summary>
/// Generic contributor for plain command groups (Pages, Device Control, Macros,
/// Dynamic Text, Audio, …). It lists every command of a group as a leaf,
/// filtered by <see cref="RegisteredCommand.SupportedTargets"/>. Groups that own
/// a specialized contributor (OBS, Cooler Control, Elgato, sensors) are skipped
/// here so they are not emitted twice.
/// </summary>
public class CommandGroupMenuContributor : IMenuContributor
{
    // Groups owned by a dedicated menu contributor (a plugin's IMenuContributor)
    // are skipped here so they are not also emitted as a plain command list.
    // Currently empty — all such integrations have moved into plugins.
    private static readonly HashSet<string> SpecializedGroups = new(StringComparer.Ordinal);

    private readonly ICommandRegistry _registry;
    private readonly IDeviceService _deviceService;
    private readonly IGroupCatalog _groupCatalog;

    private readonly ICompanionCoordinator _companions;
    private readonly ResolvedDevice _device;

    public CommandGroupMenuContributor(ICommandRegistry registry, IDeviceService deviceService, IGroupCatalog groupCatalog,
        ICompanionCoordinator companions, ResolvedDevice device)
    {
        _registry = registry;
        _deviceService = deviceService;
        _groupCatalog = groupCatalog;
        _companions = companions;
        _device = device;
    }

    public Task<IReadOnlyList<MenuEntry>> Contribute(ButtonTargets target)
    {
        var result = new List<MenuEntry>();

        // Side-display-targeting commands (e.g. per-side rotary paging) are only offered on
        // devices with separate side-display rotary areas; other devices never see them.
        var hasSideStrips = _deviceService.Device?.HasSideStrips == true;
        var hasDialLabels = _deviceService.Device is LoupedeckDevice.Device.LoupedeckLiveSDevice;
        bool hasWheel = _deviceService.Device?.HasWheel == true;

        var groups = _registry.GetAll()
            .Where(c => c.Info != null && !string.IsNullOrEmpty(c.Info.Group))
            .Where(c => !SpecializedGroups.Contains(c.Info.Group))
            .Where(c => !c.HiddenFromMenu)
            .Where(c => !c.RequiresSideStrips || hasSideStrips)
            .Where(c => !c.RequiresDialLabels || hasDialLabels)
            .Where(c => !c.RequiresWheel || hasWheel)
            .Where(c => !CompanionCommandPolicy.IsBlocked(_companions, _device.ScopeKey, c.CommandName))
            // Any overlap, so a combined target (the action panel's) lists every command that
            // fits at least one of its button types.
            .Where(c => (c.SupportedTargets & target) != 0)
            .GroupBy(c => c.Info.Group);

        foreach (var group in groups)
        {
            var groupInfo = _groupCatalog.Resolve(group.Key);
            var groupMenu = new MenuEntry(group.Key, string.Empty)
            {
                Icon = groupInfo.Icon,
                Description = groupInfo.Description,
                Section = groupInfo.Section,
                // An undeclared group takes the plugin of its commands, so its name can still
                // come from that plugin's strings.
                OwnerPluginId = groupInfo.OwnerPluginId ?? group.First().Info.OwnerPluginId
            };

            foreach (var command in group)
                groupMenu.Children.Add(new MenuEntry(command.Info.DisplayName, command.CommandName)
                {
                    Icon = command.Info.Icon,
                    Description = command.Info.Description,
                    OwnerPluginId = command.Info.OwnerPluginId
                });

            if (groupMenu.Children.Count > 0)
                result.Add(groupMenu);
        }

        return Task.FromResult<IReadOnlyList<MenuEntry>>(result);
    }
}