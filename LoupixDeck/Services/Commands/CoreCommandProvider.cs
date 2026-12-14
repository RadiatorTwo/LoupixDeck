using LoupixDeck.Commands.Base;
using LoupixDeck.PluginSdk;
using LoupixDeck.Utils;
using Microsoft.Extensions.DependencyInjection;

namespace LoupixDeck.Services.Commands;

/// <summary>
/// Feeds the <see cref="ICommandRegistry"/> with the app's built-in commands by
/// wrapping the unchanged reflection-based <see cref="ISysCommandService"/>.
/// </summary>
public class CoreCommandProvider : ICommandProvider
{
    private readonly ISysCommandService _sysCommandService;
    private readonly IServiceProvider _serviceProvider;
    private bool _scanned;

    public CoreCommandProvider(ISysCommandService sysCommandService, IServiceProvider serviceProvider)
    {
        _sysCommandService = sysCommandService;
        _serviceProvider = serviceProvider;
    }

    public IEnumerable<RegisteredCommand> GetCommands()
    {
        // The reflection scan only needs to run once.
        if (!_scanned)
        {
            _sysCommandService.Initialize();
            _scanned = true;
        }

        var result = new List<RegisteredCommand>();

        foreach (var info in _sysCommandService.GetCommandInfos())
        {
            var name = info.CommandName;

            var isDisplay = false;
            var interval = TimeSpan.Zero;
            Func<string[], IReadOnlyList<SequenceCommand>, string, string, string> getText = null;

            if (_sysCommandService.TryGetCommandType(name, out var type)
                && typeof(IDynamicTextProvider).IsAssignableFrom(type))
            {
                try
                {
                    // Display providers are stateless w.r.t. their per-call
                    // parameters, so a single shared instance per command is
                    // sufficient (and cheaper than one per button).
                    var provider = (IDynamicTextProvider)ActivatorUtilities.CreateInstance(_serviceProvider, type);
                    isDisplay = true;
                    interval = provider.UpdateInterval;
                    // Core display commands don't compose from siblings and declare no states;
                    // ignore the sequence list, the rendered state name and the button key.
                    getText = (parms, _, _, _) => provider.GetText(parms);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"CoreCommandProvider: failed to instantiate display command '{name}': {ex.Message}");
                }
            }

            bool isImage = false;
            Func<string[], IReadOnlyList<SequenceCommand>, string, string, IRenderCanvas, bool> renderImage = null;

            if (_sysCommandService.TryGetCommandType(name, out Type imageType)
                && typeof(IDynamicImageProvider).IsAssignableFrom(imageType))
            {
                try
                {
                    IDynamicImageProvider imageProvider = (IDynamicImageProvider)ActivatorUtilities.CreateInstance(_serviceProvider, imageType);
                    isImage = true;
                    interval = imageProvider.UpdateInterval;
                    renderImage = (parms, _, _, _, canvas) =>
                    {
                        if (canvas is not SkiaRenderCanvas skia)
                            return false;

                        bool drawn = false;
                        skia.Draw(c => drawn = imageProvider.Render(parms, c, canvas.Width, canvas.Height));
                        return drawn;
                    };
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"CoreCommandProvider: failed to instantiate image command '{name}': {ex.Message}");
                }
            }

            var capturedName = name;
            result.Add(new RegisteredCommand
            {
                CommandName = name,
                Info = info,
                SupportedTargets = ResolveTargets(name, info.Group),
                HiddenFromMenu = info.Hidden,
                RequiresSideStrips = info.RequiresSideStrips,
                RequiresDialLabels = info.RequiresDialLabels,
                RequiresWheel = info.RequiresWheel,
                IsDisplayCommand = isDisplay,
                UpdateInterval = interval,
                Execute = (parameters, _, _, _) => _sysCommandService.ExecuteCommand(capturedName, parameters),
                GetText = getText,
                IsImageDisplayCommand = isImage,
                RenderImage = renderImage
            });
        }

        return result;
    }

    /// <summary>
    /// Maps a core command to the button types its group is offered on. This
    /// replaces the per-ViewModel hard-coded menu composition: the same mapping
    /// now drives every button type's command-selection menu.
    /// </summary>
    private static ButtonTargets ResolveTargets(string commandName, string group)
    {
        // Wakeup only makes sense from an external trigger (CLI, hotkey) — a
        // device button cannot fire it while the device is off.
        if (commandName == "System.DeviceWakeup")
            return ButtonTargets.None;

        return group switch
        {
            "Pages" => ButtonTargets.All,
            // Profile/workspace switching — assignable to every button type (issue #132).
            "Profiles" => ButtonTargets.All,
            "Device Control" => ButtonTargets.All,
            // Arbitrary shell command — assignable to every button type.
            "Shell" => ButtonTargets.All,
            // Mouse, key-combination and virtual-desktop actions are generic input
            // automation with no artwork of their own, so they are assignable to every
            // button type — a dial scrolling the wheel or an LED button sending a
            // shortcut is as valid as a touch button doing it.
            "Macros" => ButtonTargets.All,
            // User-defined macros (System.Macro) are generic input automation —
            // assignable to every button type.
            "User Macros" => ButtonTargets.All,
            // Companion paging and group control (issue #232) — assignable to every button type.
            // The commands stay hidden; CompanionMenuContributor offers them on a master only.
            "Companions" => ButtonTargets.All,
            // Switching another device's pages, profiles and workspaces (issue #666) — assignable to
            // every button type. The commands stay hidden; OtherDevicesMenuContributor offers them.
            "Other Devices" => ButtonTargets.All,
            // Switching another button's state (#651) — assignable to every button type.
            "Button States" => ButtonTargets.All,
            "Dynamic Text" => ButtonTargets.TouchButton,
            // "Button Control" and anything unmapped is not menu-assignable.
            _ => ButtonTargets.None
        };
    }
}
