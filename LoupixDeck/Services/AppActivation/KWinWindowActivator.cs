using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Tmds.DBus;

namespace LoupixDeck.Services.AppActivation;

/// <summary>
/// Focuses a window on KDE Plasma (Wayland), where KWin exposes no window list over IPC but
/// runs JavaScript on request: a small script is loaded through <c>org.kde.KWin /Scripting</c>
/// and finds and activates the window inside KWin itself.
/// </summary>
/// <remarks>
/// <para>
/// The script has no channel back, so it decides on its own: a matching window that is already
/// active is left alone, otherwise the first match is activated. Whether the application runs at
/// all is decided by the caller from /proc before this is called.
/// </para>
/// <para>
/// KWin loads a script file asynchronously after <c>run</c>, so a script is unloaded before the
/// next one is loaded rather than right after it ran. The calls go through Tmds.DBus. Tmds 0.94
/// cannot cancel a proxy call, so each wait is bounded with <see cref="Task.WaitAsync"/>.
/// </para>
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed class KWinWindowActivator
{
    private const string PluginName = "loupixdeck-activate";
    internal const string ServiceName = "org.kde.KWin";
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>True on a Plasma Wayland session, where this is the way to focus a window.</summary>
    public static bool IsKdeWayland()
        => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
           && (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty)
           .Contains("KDE", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Activates the first window owned by one of <paramref name="processIds"/> or whose window
    /// class or desktop file name equals <paramref name="name"/>, unless one already is active.
    /// </summary>
    public async Task ActivateAsync(string name, IReadOnlyCollection<int> processIds, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            string path = ScriptPath();
            await File.WriteAllTextAsync(path, BuildScript(name, processIds), cancellationToken);
            await using TmdsKwinActivationBus bus = await TmdsKwinActivationBus.ConnectAsync(cancellationToken);
            await RunLoadedAsync(bus, path, cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Unload, load, then run. Plasma 6 registers the script at <c>/Scripting/Script{id}</c>;
    /// Plasma 5 used <c>/{id}</c>. A missing Plasma 6 path is the only reason to try the old one.
    /// </summary>
    internal static async Task RunLoadedAsync(IKwinActivateTransport bus, string scriptPath,
        CancellationToken cancellationToken)
    {
        await bus.UnloadAsync(PluginName, cancellationToken);
        int id = await bus.LoadAsync(scriptPath, PluginName, cancellationToken);
        if (id < 0)
            throw new InvalidOperationException($"KWin did not load the script: {id}");

        try
        {
            await bus.RunAsync($"/Scripting/Script{id}", cancellationToken);
        }
        catch (Exception ex) when (ex is DBusException or InvalidOperationException)
        {
            await bus.RunAsync($"/{id}", cancellationToken);
        }
    }

    private static string ScriptPath()
    {
        string directory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            directory = Path.GetTempPath();
        return Path.Combine(directory, "loupixdeck-kwin-activate.js");
    }

    /// <summary>
    /// The script. Values go in as JSON literals, so no window class or name can break out of
    /// the string. Plasma 6 names are tried first, Plasma 5's (<c>clientList</c>,
    /// <c>activeClient</c>) are the fallback.
    /// </summary>
    internal static string BuildScript(string name, IReadOnlyCollection<int> processIds)
    {
        StringBuilder script = new();
        script.Append("const pids = ").Append(JsonSerializer.Serialize(processIds)).Append(";\n");
        script.Append("const name = ").Append(JsonSerializer.Serialize(name.ToLowerInvariant())).Append(";\n");
        script.Append("""
            const plasma6 = typeof workspace.windowList === "function";
            const windows = plasma6 ? workspace.windowList() : workspace.clientList();
            const active = plasma6 ? workspace.activeWindow : workspace.activeClient;
            const lower = value => (value || "").toString().toLowerCase();
            const matches = w => !!w && w.normalWindow !== false && (
                pids.indexOf(w.pid) >= 0 ||
                lower(w.resourceClass) === name ||
                lower(w.resourceName) === name ||
                lower(w.desktopFileName) === name);
            if (!matches(active)) {
                for (let i = 0; i < windows.length; i++) {
                    const w = windows[i];
                    if (!matches(w)) continue;
                    if (w.minimized) w.minimized = false;
                    if (plasma6) workspace.activeWindow = w; else workspace.activeClient = w;
                    break;
                }
            }
            """);
        return script.ToString();
    }
}

/// <summary>The three calls that load and run the activate script. The test records them.</summary>
internal interface IKwinActivateTransport
{
    Task UnloadAsync(string pluginName, CancellationToken cancellationToken);

    Task<int> LoadAsync(string filePath, string pluginName, CancellationToken cancellationToken);

    Task RunAsync(string objectPath, CancellationToken cancellationToken);
}

/// <summary>Session-bus implementation of <see cref="IKwinActivateTransport"/>.</summary>
[SupportedOSPlatform("linux")]
internal sealed class TmdsKwinActivationBus : IKwinActivateTransport, IAsyncDisposable
{
    private readonly Connection _connection;

    private TmdsKwinActivationBus(Connection connection) => _connection = connection;

    public static async Task<TmdsKwinActivationBus> ConnectAsync(CancellationToken cancellationToken)
    {
        Connection connection = new(Address.Session);
        await connection.ConnectAsync().WaitAsync(cancellationToken);
        return new TmdsKwinActivationBus(connection);
    }

    public async Task UnloadAsync(string pluginName, CancellationToken cancellationToken)
    {
        IKwinActivateScripting scripting = _connection.CreateProxy<IKwinActivateScripting>(
            KWinWindowActivator.ServiceName, "/Scripting");
        await scripting.unloadScriptAsync(pluginName).WaitAsync(KWinWindowActivator.Timeout, cancellationToken);
    }

    public async Task<int> LoadAsync(string filePath, string pluginName, CancellationToken cancellationToken)
    {
        IKwinActivateScripting scripting = _connection.CreateProxy<IKwinActivateScripting>(
            KWinWindowActivator.ServiceName, "/Scripting");
        return await scripting.loadScriptAsync(filePath, pluginName)
            .WaitAsync(KWinWindowActivator.Timeout, cancellationToken);
    }

    public async Task RunAsync(string objectPath, CancellationToken cancellationToken)
    {
        IKwinActivateScript script = _connection.CreateProxy<IKwinActivateScript>(
            KWinWindowActivator.ServiceName, objectPath);
        await script.runAsync().WaitAsync(KWinWindowActivator.Timeout, cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _connection.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>KWin's script loader. Public because Tmds emits its proxy in another assembly.</summary>
[DBusInterface("org.kde.kwin.Scripting")]
public interface IKwinActivateScripting : IDBusObject
{
    // Tmds keeps this casing: the member is the C# name minus "Async".
#pragma warning disable IDE1006
    Task unloadScriptAsync(string pluginName);

    Task<int> loadScriptAsync(string filePath, string pluginName);
#pragma warning restore IDE1006
}

/// <summary>One loaded KWin script. Public because Tmds emits its proxy in another assembly.</summary>
[DBusInterface("org.kde.kwin.Script")]
public interface IKwinActivateScript : IDBusObject
{
#pragma warning disable IDE1006
    Task runAsync();
#pragma warning restore IDE1006
}
