using System.Runtime.Loader;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using LoupixDeck.Controllers;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.FolderNavigation;

namespace LoupixDeck.Services.Plugins;

/// <summary>
/// Orchestrates plugin enable/disable/install/remove so they take effect WITHOUT a
/// restart. Every flow runs on the UI thread, serialized by a semaphore, and ends
/// with the same refresh: rebuild the command registry, rescan dynamic-text buttons,
/// and repaint the current touch page. Before unloading a plugin it tears down any
/// references that would pin its collectible load context (exclusive mode, folder
/// navigation). The collectible unload is best-effort — file deletion keeps the
/// <see cref="PluginInstaller"/> restart fallback for assemblies that stay locked.
/// </summary>
public interface IPluginReloadService
{
    Task<PluginActionResult> EnableAsync(string pluginId);
    Task<PluginActionResult> DisableAsync(string pluginId);

    /// <summary>Installs (or updates) from a zip and loads it live when possible.</summary>
    Task<PluginActionResult> InstallAsync(string zipPath);

    /// <summary>Unloads a plugin live, then deletes it (or defers the delete to restart).</summary>
    Task<PluginActionResult> RemoveAsync(LoadedPlugin plugin);
}

/// <inheritdoc cref="IPluginReloadService"/>
public sealed class PluginReloadService : IPluginReloadService
{
    private readonly IPluginManager _pluginManager;
    private readonly ICommandRegistry _commandRegistry;
    private readonly ISideStripProviderRegistry _sideStripRegistry;
    private readonly IScreensaverProviderRegistry _screensaverRegistry;
    private readonly IWallpaperProviderRegistry _wallpaperRegistry;
    private readonly IDynamicTextManager _dynamicText;
    private readonly Animation.IButtonAnimationManager _buttonAnimation;
    private readonly Animation.ISideDisplayAnimationManager _sideDisplayAnimation;
    private readonly IExclusiveModeService _exclusiveMode;
    private readonly IFolderNavigationService _folderNav;
    private readonly IDeviceController _deviceController;
    private readonly Screensaver.IScreensaverManager _screensaver;
    private readonly Animation.IWallpaperAnimationManager _wallpaperAnimation;
    private readonly IPluginInstaller _installer;
    private readonly Models.LoupedeckConfig _config;

    // Plugins are process-wide while every service this class refreshes is per device, so a
    // real load/unload has to reach the other running devices too — not just this one.
    private readonly IDeviceHostRegistry _hostRegistry;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public PluginReloadService(
        IPluginManager pluginManager,
        ICommandRegistry commandRegistry,
        ISideStripProviderRegistry sideStripRegistry,
        IScreensaverProviderRegistry screensaverRegistry,
        IWallpaperProviderRegistry wallpaperRegistry,
        IDynamicTextManager dynamicText,
        Animation.IButtonAnimationManager buttonAnimation,
        Animation.ISideDisplayAnimationManager sideDisplayAnimation,
        IExclusiveModeService exclusiveMode,
        IFolderNavigationService folderNav,
        IDeviceController deviceController,
        Screensaver.IScreensaverManager screensaver,
        Animation.IWallpaperAnimationManager wallpaperAnimation,
        IPluginInstaller installer,
        Models.LoupedeckConfig config,
        IDeviceHostRegistry hostRegistry)
    {
        _pluginManager = pluginManager;
        _commandRegistry = commandRegistry;
        _sideStripRegistry = sideStripRegistry;
        _screensaverRegistry = screensaverRegistry;
        _wallpaperRegistry = wallpaperRegistry;
        _dynamicText = dynamicText;
        _buttonAnimation = buttonAnimation;
        _sideDisplayAnimation = sideDisplayAnimation;
        _exclusiveMode = exclusiveMode;
        _folderNav = folderNav;
        _deviceController = deviceController;
        _screensaver = screensaver;
        _wallpaperAnimation = wallpaperAnimation;
        _installer = installer;
        _config = config;
        _hostRegistry = hostRegistry;
    }

    public Task<PluginActionResult> EnableAsync(string pluginId) => RunAsync(async () =>
    {
        EnsureEnabled(pluginId); // gate in LoadOne reads EnabledPlugins live

        // Plugins are process-wide (loaded once, shared by every device), while the enabled
        // set is per device. When another device already had this plugin enabled it is
        // running right now, and reloading it would shut that live instance down — every
        // other device's buttons would keep calling into the dead one until something
        // rebuilt their registries. Nothing has to load here; only this device's view of
        // the command list changes.
        var loaded = Find(pluginId);
        if (loaded is { Status: PluginLoadStatus.Loaded })
        {
            await RefreshAsync();
            return PluginActionResult.Ok($"Enabled '{Name(loaded, pluginId)}'.", requiresRestart: false,
                pluginId: pluginId);
        }

        loaded = _pluginManager.LoadPlugin(pluginId);
        await RefreshAllAsync();

        if (loaded == null)
            return PluginActionResult.Fail($"Could not find plugin '{pluginId}'.");

        var name = Name(loaded, pluginId);
        return loaded.Status == PluginLoadStatus.Loaded
            ? PluginActionResult.Ok($"Enabled '{name}'.", requiresRestart: false, pluginId: pluginId)
            : PluginActionResult.Fail(
                $"'{name}' could not be enabled: {loaded.FailureReason ?? loaded.Status.ToString()}");
    });

    public Task<PluginActionResult> DisableAsync(string pluginId) => RunAsync(async () =>
    {
        var plugin = Find(pluginId);
        var name = plugin != null ? Name(plugin, pluginId) : pluginId;

        // Tear down ownership first (needs the live context), drop the enable flag,
        // then re-resolve: with the flag off, LoadPlugin re-adds a Disabled entry
        // (no context) after unloading the live one — so the plugin stays visible in
        // the list and remains re-enableable, instead of vanishing.
        RemoveEnabled(pluginId);

        // Another device may still enable it. The plugin then has to stay loaded and
        // running for that device — unloading it here would leave its buttons dead until
        // a restart. This device's registry rebuild alone drops the commands, because
        // PluginCommandProvider filters by the per-device enabled set.
        bool unloads = !_pluginManager.IsEnabledOnAnyDevice(pluginId);

        if (unloads)
        {
            TearDownOwnershipEverywhere(plugin);
            _pluginManager.LoadPlugin(pluginId);
            await RefreshAllAsync();
        }
        else
        {
            TearDownOwnership(plugin);
            await RefreshAsync();
        }

        return PluginActionResult.Ok($"Disabled '{name}'.", requiresRestart: false, pluginId: pluginId);
    });

    public Task<PluginActionResult> InstallAsync(string zipPath) => RunAsync(async () =>
    {
        // File work (extract/validate/copy/stage) happens off the UI thread inside.
        var result = await _installer.InstallFromZipAsync(zipPath);
        if (!result.Success)
            return result;

        var id = result.PluginId;

        // The installer enabled the id in this device's config; write that out now, so the plugin is
        // still enabled on the next start instead of only wearing a ticked box until then.
        PersistEnabledPlugins();

        // Stop any currently-loaded old version so a live update reloads cleanly;
        // a no-op for a brand-new install (nothing loaded yet).
        var existing = Find(id);
        if (existing is { Status: PluginLoadStatus.Loaded })
        {
            TearDownOwnershipEverywhere(existing);
            _pluginManager.UnloadPlugin(id);
        }

        if (result.RequiresRestart)
        {
            // Staged update — old is unloaded (commands gone), new files swap on restart.
            await RefreshAllAsync();
            return result;
        }

        var loaded = _pluginManager.LoadPlugin(id);
        await RefreshAllAsync();

        var name = loaded != null ? Name(loaded, id) : id;
        if (loaded?.Status == PluginLoadStatus.Loaded)
            return PluginActionResult.Ok($"Installed and loaded '{name}'.", requiresRestart: false, pluginId: id);

        return PluginActionResult.Ok(
            $"{result.Message} It could not be loaded live ({loaded?.FailureReason ?? "unknown"}); restart to retry.",
            requiresRestart: true, pluginId: id);
    });

    public Task<PluginActionResult> RemoveAsync(LoadedPlugin plugin) => RunAsync(async () =>
    {
        var id = plugin?.Manifest?.Id;

        // Tear down + unload live so commands stop now.
        TearDownOwnershipEverywhere(plugin);
        if (!string.IsNullOrWhiteSpace(id))
            _pluginManager.UnloadPlugin(id);

        // Drop every remaining reference into the old context — the registries'
        // RegisteredCommands and the dynamic-text entries, on EVERY device — BEFORE
        // nudging the GC, otherwise the assembly stays rooted and the folder can't be
        // deleted live.
        foreach (var host in OtherHosts())
        {
            host.Provider.GetRequiredService<ICommandRegistry>().Initialize();
            host.Provider.GetRequiredService<IDynamicTextManager>().Rescan();
            host.Provider.GetRequiredService<Animation.IButtonAnimationManager>().Rescan();
            host.Provider.GetRequiredService<Animation.ISideDisplayAnimationManager>().Rescan();
        }

        _commandRegistry.Initialize();
        _dynamicText.Rescan();
        _buttonAnimation.Rescan();
        _sideDisplayAnimation.Rescan();
        TryCollectUnloaded();

        // Now attempt the delete; a cleanly-collected plugin is removed live, a
        // still-locked one falls back to the .pending-removals marker (next startup).
        var result = _installer.Remove(plugin);

        // Remove drops the id from this device's enabled set (unless it reverts to a built-in);
        // persist that with the same guarantee an install gets.
        PersistEnabledPlugins();

        // Deleting a copy that overrode a built-in reverts to the bundled version —
        // load it back live now that the override is gone. When the delete was
        // deferred (locked files) the override still shadows it until the restart.
        if (result.Success && plugin.BundledFallbackVersion != null &&
            !string.IsNullOrWhiteSpace(id) && !Directory.Exists(plugin.Directory))
        {
            _pluginManager.LoadPlugin(id);
        }

        await RefreshAllAsync();
        return result;
    });

    // ───────── internals ─────────

    /// <summary>Registry rebuild + dynamic-text rescan + current-page repaint, plus
    /// side-strip, screensaver and wallpaper provider rebuild and re-attachment (so a reloaded provider
    /// re-binds and orphaned bindings fall back to segmented / to no screensaver).</summary>
    private async Task RefreshAsync()
    {
        _commandRegistry.Initialize();
        _sideStripRegistry.Rebuild();
        _screensaverRegistry.Rebuild();
        _wallpaperRegistry.Rebuild();
        _dynamicText.Rescan();
        _buttonAnimation.Rescan();
        _sideDisplayAnimation.Rescan();
        // Ends in the side strips and the wheel, which re-attach their providers on the way.
        await _deviceController.RedrawCurrentTouchPage();
    }

    /// <summary>
    /// The same refresh on every running device. A plugin that actually loads or unloads
    /// changes the command objects behind EVERY device's registry, not just this one's:
    /// without this the other devices keep calling into the old instance until a restart.
    /// </summary>
    private async Task RefreshAllAsync()
    {
        await RefreshAsync();

        foreach (var host in OtherHosts())
        {
            host.Provider.GetRequiredService<ICommandRegistry>().Initialize();
            host.Provider.GetRequiredService<ISideStripProviderRegistry>().Rebuild();
            host.Provider.GetRequiredService<IScreensaverProviderRegistry>().Rebuild();
            host.Provider.GetRequiredService<IWallpaperProviderRegistry>().Rebuild();
            host.Provider.GetRequiredService<IDynamicTextManager>().Rescan();
            host.Provider.GetRequiredService<Animation.IButtonAnimationManager>().Rescan();
            host.Provider.GetRequiredService<Animation.ISideDisplayAnimationManager>().Rescan();
            await host.Controller.RedrawCurrentTouchPage();
        }
    }

    /// <summary>Every running device except the one this service belongs to.</summary>
    private IEnumerable<DeviceHost> OtherHosts()
    {
        foreach (var host in _hostRegistry?.Hosts ?? [])
        {
            if (!ReferenceEquals(host.Controller, _deviceController))
                yield return host;
        }
    }

    /// <summary>
    /// Releases references into the plugin's load context so it can actually unload:
    /// exclusive mode if this plugin owns it, and folder navigation entirely if any
    /// folder is open (a plugin adapter chain may be on the stack).
    /// </summary>
    private void TearDownOwnership(LoadedPlugin plugin) =>
        TearDownOwnership(plugin, _exclusiveMode, _deviceController, _screensaver, _wallpaperAnimation, _folderNav);

    /// <summary>
    /// The same teardown on every running device. Each of these services is per device, so
    /// a strip provider, screensaver or open folder on ANOTHER device roots the load context
    /// just as well and would keep a real unload from ever completing.
    /// </summary>
    private void TearDownOwnershipEverywhere(LoadedPlugin plugin)
    {
        TearDownOwnership(plugin);

        foreach (var host in OtherHosts())
        {
            TearDownOwnership(plugin,
                host.Provider.GetRequiredService<IExclusiveModeService>(),
                host.Controller,
                host.Provider.GetRequiredService<Screensaver.IScreensaverManager>(),
                host.Provider.GetRequiredService<Animation.IWallpaperAnimationManager>(),
                host.Provider.GetRequiredService<IFolderNavigationService>());
        }
    }

    private static void TearDownOwnership(LoadedPlugin plugin, IExclusiveModeService exclusiveMode,
        IDeviceController deviceController, Screensaver.IScreensaverManager screensaver,
        Animation.IWallpaperAnimationManager wallpaperAnimation, IFolderNavigationService folderNav)
    {
        if (plugin == null)
            return;

        var current = exclusiveMode.Current;
        if (current != null && Owns(plugin, current))
            exclusiveMode.Exit(current);

        // A live side-strip provider attached to a strip roots this plugin's load
        // context. Detach all (cheap; the refresh re-attaches the still-loaded ones).
        deviceController.DetachAllSideStripProviders();

        // A running plugin screensaver holds a live IFullDisplayRenderer, which roots the load
        // context exactly like a strip session does (issue #124). Stop it synchronously — the
        // fire-and-forget stop on the input path would race the unload. StopRunning keeps the
        // idle countdown armed, so the screensaver returns once the provider is back.
        screensaver.StopRunning();

        // The same for a plugin's wallpaper, whose renderer and provider root the context too.
        wallpaperAnimation.StopPluginPlayback();

        if (folderNav.IsActive)
            folderNav.ExitAll().GetAwaiter().GetResult(); // completes synchronously
    }

    /// <summary>
    /// The standard collectible-AssemblyLoadContext unload nudge: two collections
    /// around a finalizer drain so a cleanly-unloaded plugin's assembly is reclaimed
    /// and its files unlocked. Best-effort — a plugin that leaks a reference simply
    /// isn't collected, and the caller falls back to the pending-removal marker.
    /// </summary>
    private static void TryCollectUnloaded()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static bool Owns(LoadedPlugin plugin, object obj)
    {
        if (plugin?.LoadContext == null || obj == null)
            return false;

        var objContext = AssemblyLoadContext.GetLoadContext(obj.GetType().Assembly);
        return ReferenceEquals(objContext, plugin.LoadContext);
    }

    private LoadedPlugin Find(string id) =>
        _pluginManager.Plugins.FirstOrDefault(
            p => string.Equals(p.Manifest?.Id, id, StringComparison.OrdinalIgnoreCase));

    private void EnsureEnabled(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;

        _config.EnabledPlugins ??= [];
        if (!_config.EnabledPlugins.Any(e => string.Equals(e, id, StringComparison.OrdinalIgnoreCase)))
            _config.EnabledPlugins.Add(id);

        PersistEnabledPlugins();
    }

    private void RemoveEnabled(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;

        _config.EnabledPlugins?.RemoveAll(e => string.Equals(e, id, StringComparison.OrdinalIgnoreCase));

        PersistEnabledPlugins();
    }

    /// <summary>
    /// Writes this device's config now that its enabled set changed. The enabled ids used to ride along
    /// with whatever saved the config later, which loses them when that save writes another device's
    /// config or never happens: the plugin then shows a ticked box for the rest of the session and comes
    /// back disabled. <see cref="Models.LoupedeckConfig.EnabledPlugins"/> is a plain list, so no change
    /// notification would trigger a save on its own.
    /// </summary>
    private void PersistEnabledPlugins()
    {
        try
        {
            _deviceController.SaveConfig();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"PluginReloadService: could not save the enabled plugins: {ex.Message}");
        }
    }

    private static string Name(LoadedPlugin plugin, string fallbackId) =>
        string.IsNullOrWhiteSpace(plugin?.Manifest?.Name) ? fallbackId : plugin.Manifest.Name;

    private async Task<PluginActionResult> RunAsync(Func<Task<PluginActionResult>> action)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return Dispatcher.UIThread.CheckAccess()
                ? await action()
                : await Dispatcher.UIThread.InvokeAsync(action);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"PluginReloadService: operation failed: {ex.Message}");
            return PluginActionResult.Fail($"Plugin operation failed: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }
}
