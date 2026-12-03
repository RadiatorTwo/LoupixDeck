// New code for LoupixDeck (MIT).
// The plugin host in loupedeckapp (plugin_host.py, plugin_port.py, dotnet/PluginApi) remains GPL-3 and is not included here.

using LoupixDeck.Commands.Base;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Commands;

namespace LoupixDeck.Services.LoupedeckPlugins;

/// <summary>Puts a running Loupedeck plugin's actions into the same command list as everything else.</summary>
public sealed class LoupedeckPluginCommandProvider : ICommandProvider
{
    private readonly ILoupedeckPluginHost _host;

    public LoupedeckPluginCommandProvider(ILoupedeckPluginHost host) => _host = host;

    public IEnumerable<RegisteredCommand> GetCommands()
    {
        foreach (var plugin in _host.Catalog)
        {
            foreach (var action in plugin.Actions)
            {
                var pluginName = plugin.Name;
                var actionName = action.Name;
                var adjustment = action.Adjustment;
                var commandName = "LoupedeckPlugin:" + pluginName + "/" + actionName;
                yield return new RegisteredCommand
                {
                    CommandName = commandName,
                    SupportedTargets = ButtonTargets.All,
                    IsAdjustmentCommand = adjustment,
                    IsDisplayCommand = true,
                    UpdateInterval = TimeSpan.FromSeconds(1),
                    Info = new CommandInfo
                    {
                        CommandName = commandName,
                        DisplayName = action.DisplayName,
                        Description = action.Description,
                        Group = string.IsNullOrEmpty(action.Group) ? plugin.DisplayName : action.Group,
                    },
                    Execute = (_, _, _, _) => _host.ExecuteAsync(pluginName, actionName, null),
                    ApplyAdjustment = adjustment
                        ? (_, _, delta) => _host.ExecuteAsync(pluginName, actionName, delta)
                        : null,
                    GetText = (_, _, _, _) =>
                    {
                        var label = _host.Label(pluginName, actionName);
                        return string.IsNullOrEmpty(label) ? action.DisplayName : label;
                    },
                };
            }
        }
    }
}
