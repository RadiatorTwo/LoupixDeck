using Avalonia.Threading;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Services.FolderNavigation;
using LoupixDeck.Services.Screensaver;

namespace LoupixDeck.Services.Animation;

/// <inheritdoc cref="IButtonAnimationManager"/>
public sealed class ButtonAnimationManager : IButtonAnimationManager, IDisposable
{
    // Tick rate contributed by an animated image entry. Capped low on purpose: re-rendering a 90×90
    // button takes the global Skia gate, and the source dirty-checks frames anyway, so a higher rate
    // would just add contention without visible benefit. Plugins request their own rate.
    private const int ImageFps = 15;

    private readonly IPageManager _pageManager;
    private readonly ICommandRegistry _commandRegistry;
    private readonly IAnimationScheduler _scheduler;
    private readonly IAnimatedImageCache _cache;
    private readonly IExclusiveModeService _exclusiveMode;
    private readonly IFolderNavigationService _folderNav;
    private readonly IScreensaverManager _screensaver;

    private readonly ButtonAnimationSource _source;

    private readonly Lock _gate = new();
    private bool _started;
    private bool _disposed;
    private volatile bool _screensaverActive;

    // Bumped by every rescan on the UI thread. A decode that finishes after a newer rescan started
    // drops its result instead of replacing the newer one, e.g. on two quick state changes.
    private int _generation;

    public ButtonAnimationManager(
        IPageManager pageManager,
        ICommandRegistry commandRegistry,
        IAnimationScheduler scheduler,
        IAnimatedImageCache cache,
        IExclusiveModeService exclusiveMode,
        IFolderNavigationService folderNav,
        IScreensaverManager screensaver,
        IDeviceService deviceService,
        LoupedeckConfig config,
        IDeviceRouter router,
        IServiceProvider deviceProvider,
        IWallpaperAnimationManager wallpaper)
    {
        _pageManager = pageManager;
        _commandRegistry = commandRegistry;
        _scheduler = scheduler;
        _cache = cache;
        _exclusiveMode = exclusiveMode;
        _folderNav = folderNav;
        _screensaver = screensaver;

        _source = new ButtonAnimationSource(deviceService, config, router, deviceProvider, wallpaper);
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
        }

        _pageManager.TouchLayoutChanged += OnTouchLayoutChanged;
        _screensaver.Started += OnScreensaverStarted;
        _screensaver.Stopped += OnScreensaverStopped;
        _exclusiveMode.StateChanged += OnTakeoverStateChanged;
        _folderNav.StateChanged += OnTakeoverStateChanged;

        _scheduler.Register(_source);
        Rescan();
    }

    private void OnTouchLayoutChanged()
    {
        // A key that comes back on screen waits for its next touch instead of playing on.
        _source.StopTouchPlaybacks();
        Rescan();
    }

    public void PlayTouchAnimations(TouchButton button)
    {
        // Posted for the layer collections, and to run after the state change the same touch may
        // have posted before: the layers of the state now showing are the ones to play.
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || button?.Layers == null) return;
            if (_pageManager.CurrentTouchButtonPage?.TouchButtons?.Contains(button) != true) return;

            bool started = false;
            foreach (LayerBase layer in button.Layers)
            {
                if (layer is not ImageLayer { IsAnimated: true, PlayOnTouch: true } image) continue;
                _source.PlayTouched(image);
                started = true;
            }

            if (started)
                _scheduler.RequestFrame(_source);
        });
    }

    public void Rescan()
    {
        if (_disposed) return;

        var page = _pageManager.CurrentTouchButtonPage;

        // Enumerate the page and create plugin layers on the UI thread (layer collections are
        // editor-bound), then hand the heavy decode off to a background task.
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;

            var specs = BuildSpecs(page, out var referenced);

            // Each spec pins the plugin layer of the state that was active when it was built, so a
            // state switch invalidates it — follow the button and rebuild when that happens. An
            // image layer belongs to one state only, so the same goes for animated images.
            ResubscribeStateChanges(specs, page);
            int generation = Interlocked.Increment(ref _generation);

            _ = Task.Run(() =>
            {
                try
                {
                    var entries = Materialize(specs);
                    _cache.Trim(referenced);
                    lock (_gate)
                    {
                        if (generation != _generation) return;
                        _source.SetEntries(entries);
                    }

                    UpdateEnabled();
                    if (_source.IsActive)
                        _scheduler.RequestFrame(_source);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"ButtonAnimationManager: rescan failed: {ex.Message}");
                }
            });
        });
    }

    /// <summary>Buttons whose active-state changes force a rebuild of the animation entries.</summary>
    private readonly List<StatefulButton> _stateSubscriptions = [];

    /// <summary>Follows exactly the buttons that render an animated command with declared states, and
    /// those with several states of which at least one holds an animated image layer.</summary>
    private void ResubscribeStateChanges(List<Spec> specs, TouchButtonPage page)
    {
        UnsubscribeStateChanges();

        foreach (TouchButton button in page?.TouchButtons ?? [])
        {
            if (button?.States is not { Count: > 1 } states) continue;
            if (!states.Any(s => s?.Layers?.Any(l => l is ImageLayer { IsAnimated: true }) == true)) continue;

            button.ActiveStateChanged += OnActiveStateChanged;
            _stateSubscriptions.Add(button);
        }

        foreach (Spec spec in specs)
        {
            if (spec.Command?.DeclaresStates != true || spec.Button == null) continue;
            if (_stateSubscriptions.Contains(spec.Button)) continue;

            spec.Button.ActiveStateChanged += OnActiveStateChanged;
            _stateSubscriptions.Add(spec.Button);
        }
    }

    private void UnsubscribeStateChanges()
    {
        foreach (StatefulButton button in _stateSubscriptions)
            button.ActiveStateChanged -= OnActiveStateChanged;

        _stateSubscriptions.Clear();
    }

    private void OnActiveStateChanged(object sender, EventArgs e) => Rescan();

    /// <summary>UI-thread pass: reads layers/bindings and creates owner-keyed plugin layers.</summary>
    private List<Spec> BuildSpecs(TouchButtonPage page, out HashSet<string> referenced)
    {
        referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var specs = new List<Spec>();

        if (page?.TouchButtons == null)
            return specs;

        foreach (var button in page.TouchButtons)
        {
            if (button == null) continue;

            // Animated image layers.
            if (button.Layers != null)
            {
                foreach (var layer in button.Layers)
                {
                    if (layer is ImageLayer { IsAnimated: true } img &&
                        !string.IsNullOrWhiteSpace(img.AnimatedAssetPath))
                    {
                        specs.Add(new Spec { Button = button, ImageLayer = img, AnimPath = img.AnimatedAssetPath });
                        referenced.Add(img.AnimatedAssetPath);
                    }
                }
            }

            // Animated plugin command bound to the button.
            if (!CommandBinding.IsNullOrEmpty(button.Command))
            {
                CommandBinding chain = button.Command;
                var name = chain.First?.Name;
                var command = string.IsNullOrEmpty(name) ? null : _commandRegistry.Get(name);
                if (command is { IsAnimatedImageCommand: true, RenderAnimatedFrame: not null })
                {
                    var ownerKey = PluginLayerKey.For(button.Command);
                    var layer = button.GetOrCreatePluginLayer(ownerKey, command.CommandName);
                    specs.Add(new Spec
                    {
                        Button = button,
                        Command = command,
                        Parameters = chain.First.GetParameters(),
                        SequenceCommands = chain.ToSequence(),
                        OwnerKey = ownerKey,
                        PluginLayer = layer,
                        DesiredFps = command.AnimatedTargetFps > 0 ? command.AnimatedTargetFps : 0
                    });
                }
            }
        }

        return specs;
    }

    /// <summary>Background pass: decodes animated images (cached) and builds the source entries.</summary>
    private List<ButtonAnimationSource.Entry> Materialize(List<Spec> specs)
    {
        var entries = new List<ButtonAnimationSource.Entry>(specs.Count);

        foreach (var spec in specs)
        {
            if (spec.ImageLayer != null)
            {
                var anim = _cache.Get(spec.AnimPath);
                if (anim == null) continue;

                // Seed the first frame so a controller page redraw shows content immediately,
                // before the source's first tick (no blank flash). Field swap, no notify.
                if (spec.ImageLayer.CachedImage == null && anim.Frames.Length > 0)
                    spec.ImageLayer.SetAnimationFrame(anim.Frames[0]);

                entries.Add(new ButtonAnimationSource.ImageEntry
                {
                    Button = spec.Button,
                    Layer = spec.ImageLayer,
                    Anim = anim,
                    DesiredFps = ImageFps
                });
            }
            else if (spec.Command != null && spec.PluginLayer != null)
            {
                entries.Add(new ButtonAnimationSource.PluginEntry
                {
                    Button = spec.Button,
                    Command = spec.Command,
                    Parameters = spec.Parameters,
                    SequenceCommands = spec.SequenceCommands,
                    OwnerKey = spec.OwnerKey,
                    Layer = spec.PluginLayer,
                    DesiredFps = spec.DesiredFps
                });
            }
        }

        return entries;
    }

    // ── takeover / pause coordination ──────────────────────────────────────────

    private void OnScreensaverStarted()
    {
        _screensaverActive = true;
        _source.SetEnabled(false);
    }

    private void OnScreensaverStopped()
    {
        _screensaverActive = false;
        UpdateEnabled();
        if (_source.IsActive)
            _scheduler.RequestFrame(_source);
    }

    private void OnTakeoverStateChanged()
    {
        UpdateEnabled();
        if (_source.IsActive)
            _scheduler.RequestFrame(_source);
    }

    /// <summary>Enabled only when no other feature owns the touch grid (mirrors the controller's veto).
    /// An exclusive provider that left the grid out of its scope (#127) does not stop these frames.</summary>
    private void UpdateEnabled()
    {
        var enabled = !_screensaverActive && !_folderNav.IsActive &&
                      !_exclusiveMode.Owns(ExclusiveControlScope.TouchButtons);
        _source.SetEnabled(enabled);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _pageManager.TouchLayoutChanged -= OnTouchLayoutChanged;
        UnsubscribeStateChanges();
        _screensaver.Started -= OnScreensaverStarted;
        _screensaver.Stopped -= OnScreensaverStopped;
        _exclusiveMode.StateChanged -= OnTakeoverStateChanged;
        _folderNav.StateChanged -= OnTakeoverStateChanged;

        try { _scheduler.Unregister(_source); } catch { /* best effort */ }
        try { _source.Dispose(); } catch { /* best effort */ }
    }

    /// <summary>Intermediate captured on the UI thread before the background decode pass.</summary>
    private sealed class Spec
    {
        public TouchButton Button { get; init; }

        // Image animation
        public ImageLayer ImageLayer { get; init; }
        public string AnimPath { get; init; }

        // Plugin animation
        public RegisteredCommand Command { get; init; }
        public string[] Parameters { get; init; }
        public IReadOnlyList<SequenceCommand> SequenceCommands { get; init; }
        public string OwnerKey { get; init; }
        public PluginLayer PluginLayer { get; init; }
        public int DesiredFps { get; init; }
    }
}
