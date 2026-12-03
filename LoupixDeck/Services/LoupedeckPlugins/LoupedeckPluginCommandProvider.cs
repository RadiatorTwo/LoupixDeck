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
                var displayName = action.DisplayName;
                var commandName = "LoupedeckPlugin:" + pluginName + "/" + actionName;
                var hasIcon = LoupedeckPluginIcon.HasPackageIcon(
                    Path.Combine(LoupedeckPluginHost.PluginsRoot, pluginName), actionName);
                string Label()
                {
                    var label = _host.Label(pluginName, actionName);
                    return string.IsNullOrEmpty(label) ? displayName : label;
                }
                yield return new RegisteredCommand
                {
                    CommandName = commandName,
                    SupportedTargets = ButtonTargets.All,
                    IsAdjustmentCommand = adjustment,
                    // An icon is drawn with its label on the key. Without one, the label is text only.
                    IsDisplayCommand = !hasIcon,
                    IsImageDisplayCommand = hasIcon,
                    UpdateInterval = TimeSpan.FromSeconds(1),
                    Info = new CommandInfo
                    {
                        CommandName = commandName,
                        DisplayName = displayName,
                        Description = action.Description,
                        Group = string.IsNullOrEmpty(action.Group) ? plugin.DisplayName : action.Group,
                    },
                    Execute = (_, _, _, _) => _host.ExecuteAsync(pluginName, actionName, null),
                    ApplyAdjustment = adjustment
                        ? (_, _, delta) => _host.ExecuteAsync(pluginName, actionName, delta)
                        : null,
                    GetText = (_, _, _, _) => Label(),
                    RenderImage = hasIcon
                        ? (_, _, _, _, canvas) => Draw(canvas, _host.Icon(pluginName, actionName), Label())
                        : null,
                };
            }
        }
    }

    private static bool Draw(IRenderCanvas canvas, byte[] icon, string label)
    {
        if (icon == null || icon.Length == 0 || canvas.Width <= 0 || canvas.Height <= 0)
            return false;
        var band = string.IsNullOrEmpty(label) ? 0 : Math.Max(14, canvas.Height / 4);
        canvas.Clear(new PluginColor(0, 0, 0));
        canvas.DrawImage(icon, 0, 0, canvas.Width, canvas.Height - band);
        if (band > 0)
            canvas.DrawText(label, 1, canvas.Height - band, canvas.Width - 2, band, PluginColor.White,
                Math.Max(9, band * 0.55f), centered: true);
        return true;
    }
}
