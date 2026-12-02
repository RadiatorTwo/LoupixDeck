#nullable enable

using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using LoupixDeck.Services.AppActivation;
using LoupixDeck.WaylandFocus;
using Tmds.DBus;

namespace LoupixDeck.Services.ActiveWindow;

/// <summary>
/// The callback a KWin script reports the active window to. All arguments are strings because
/// KWin passes JavaScript numbers on as doubles, which would not match an integer signature.
/// </summary>
[DBusInterface(KWinFocusSource.CallbackInterface)]
public interface IKWinFocusCallback : IDBusObject
{
    Task ActivatedAsync(string pid, string resourceClass, string caption);
}

/// <summary>KWin's script loader, with its own lower-camel-case member names.</summary>
[DBusInterface("org.kde.kwin.Scripting")]
public interface IKWinScripting : IDBusObject
{
#pragma warning disable IDE1006 // D-Bus member names: Tmds.DBus derives them from the C# name minus "Async".
    Task<int> loadScriptAsync(string filePath, string pluginName);

    Task<bool> unloadScriptAsync(string pluginName);
#pragma warning restore IDE1006
}

/// <summary>One loaded KWin script.</summary>
[DBusInterface("org.kde.kwin.Script")]
public interface IKWinScript : IDBusObject
{
#pragma warning disable IDE1006 // D-Bus member names, see IKWinScripting.
    Task runAsync();
#pragma warning restore IDE1006
}

/// <summary>
/// Focus source for KDE Plasma on Wayland. KWin has no focus event stream over IPC, but it runs
/// JavaScript: a small script connected to <c>workspace.windowActivated</c> reports each active
/// window (its pid, window class and caption) back to a D-Bus object this source registers on the
/// session bus. Unlike the xprop path this sees native Wayland windows too, such as games running
/// on Wine's Wayland driver.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class KWinFocusSource : IFocusSource
{
    internal const string CallbackInterface = "io.github.loupixdeck.KWinFocus";
    private const string CallbackPath = "/io/github/loupixdeck/KWinFocus";
    private const string KWinService = "org.kde.KWin";

    // LoupixDeck runs one instance per session, so one fixed name: loading unloads whatever a
    // crashed or killed run left in KWin, which would otherwise report to a dead bus name.
    private const string PluginName = "loupixdeck-focus";
    private static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan UnloadTimeout = TimeSpan.FromSeconds(2);

    public string Compositor => "kwin";

    public async IAsyncEnumerable<FocusInfo?> WatchAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Channel<FocusInfo?> events = Channel.CreateUnbounded<FocusInfo?>(new UnboundedChannelOptions
        {
            SingleReader = true
        });

        using Connection connection = new(Address.Session);
        (string scriptPath, string? privateDirectory) = ScriptPath();
        IKWinScripting scripting = connection.CreateProxy<IKWinScripting>(KWinService, "/Scripting");
        IDisposable? ownerWatch = null;
        bool loaded = false;
        try
        {
            using (CancellationTokenSource setup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                setup.CancelAfter(SetupTimeout);
                try
                {
                    ConnectionInfo info = await connection.ConnectAsync().WaitAsync(setup.Token);
                    await connection.RegisterObjectAsync(new Callback(events.Writer)).WaitAsync(setup.Token);
                    await File.WriteAllTextAsync(scriptPath, BuildScript(info.LocalName), setup.Token);

                    // The stream ends when KWin leaves the bus (a compositor restart) or the bus
                    // connection drops, so the runner reconnects instead of waiting on a dead script.
                    string? kwinOwner = await connection.ResolveServiceOwnerAsync(KWinService).WaitAsync(setup.Token);
                    ownerWatch = await connection.ResolveServiceOwnerAsync(KWinService,
                        change =>
                        {
                            if (change.NewOwner != kwinOwner)
                                events.Writer.TryComplete(new IOException("KWin left the session bus"));
                        },
                        error => events.Writer.TryComplete(error)).WaitAsync(setup.Token);
                    connection.StateChanged += (_, change) =>
                    {
                        if (change.State is ConnectionState.Disconnecting or ConnectionState.Disconnected)
                            events.Writer.TryComplete(new IOException("The session bus connection closed"));
                    };

                    await scripting.unloadScriptAsync(PluginName).WaitAsync(setup.Token);
                    int id = await scripting.loadScriptAsync(scriptPath, PluginName).WaitAsync(setup.Token);
                    if (id < 0)
                        throw new InvalidOperationException("KWin did not load the focus script");
                    loaded = true;

                    await RunScriptAsync(connection, id, setup.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"KWin focus script setup did not complete within {SetupTimeout.TotalSeconds:0} seconds");
                }
            }

            await foreach (FocusInfo? focus in events.Reader.ReadAllAsync(cancellationToken))
                yield return focus;
        }
        finally
        {
            ownerWatch?.Dispose();
            if (loaded)
            {
                try { await scripting.unloadScriptAsync(PluginName).WaitAsync(UnloadTimeout); }
                catch (Exception ex) when (ex is DBusException or ObjectDisposedException
                                               or InvalidOperationException or TimeoutException)
                {
                    // KWin may be gone already (a compositor restart); nothing is left to unload then.
                }
            }

            try
            {
                if (privateDirectory is null)
                    File.Delete(scriptPath);
                else
                    Directory.Delete(privateDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Starts the loaded script. Plasma 6 registers it under /Scripting/Script&lt;id&gt;, Plasma 5
    /// under /&lt;id&gt;. If both fail, the Plasma 6 error is the one worth reporting.
    /// </summary>
    private static async Task RunScriptAsync(Connection connection, int id, CancellationToken token)
    {
        try
        {
            await connection.CreateProxy<IKWinScript>(KWinService, $"/Scripting/Script{id}").runAsync().WaitAsync(token);
        }
        catch (DBusException plasma6Error)
        {
            try
            {
                await connection.CreateProxy<IKWinScript>(KWinService, $"/{id}").runAsync().WaitAsync(token);
            }
            catch (DBusException)
            {
                throw plasma6Error;
            }
        }
    }

    /// <summary>
    /// Where the script goes: <c>$XDG_RUNTIME_DIR</c>, which only the user can reach. Without it,
    /// a new private temp directory, never a predictable name in the shared temp folder that
    /// another user could create first.
    /// </summary>
    private static (string Path, string? PrivateDirectory) ScriptPath()
    {
        string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrEmpty(runtime) && Directory.Exists(runtime))
            return (Path.Combine(runtime, PluginName + ".js"), null);

        string directory = Directory.CreateTempSubdirectory("loupixdeck-").FullName;
        return (Path.Combine(directory, PluginName + ".js"), directory);
    }

    /// <summary>
    /// The script. The bus name goes in as a JSON literal, so it cannot break out of the string.
    /// It reports once at start (the window active now) and then on every activation; an empty
    /// pid and class mean no window is active. Plasma 6 names first, Plasma 5's as the fallback.
    /// </summary>
    internal static string BuildScript(string busName)
    {
        StringBuilder script = new();
        script.Append("const service = ").Append(JsonSerializer.Serialize(busName)).Append(";\n");
        script.Append("const path = ").Append(JsonSerializer.Serialize(CallbackPath)).Append(";\n");
        script.Append("const iface = ").Append(JsonSerializer.Serialize(CallbackInterface)).Append(";\n");
        script.Append("""
            const plasma6 = typeof workspace.windowList === "function";
            function report(w) {
                if (!w) {
                    callDBus(service, path, iface, "Activated", "", "", "");
                    return;
                }
                callDBus(service, path, iface, "Activated", String(w.pid || ""),
                    String(w.resourceClass || ""), String(w.caption || ""));
            }
            if (plasma6) {
                workspace.windowActivated.connect(report);
                report(workspace.activeWindow);
            } else {
                workspace.clientActivated.connect(report);
                report(workspace.activeClient);
            }
            """);
        return script.ToString();
    }

    /// <summary>Turns each report into a <see cref="FocusInfo"/>; the pipeline resolves the process name.</summary>
    private sealed class Callback(ChannelWriter<FocusInfo?> writer) : IKWinFocusCallback
    {
        public ObjectPath ObjectPath => CallbackPath;

        public Task ActivatedAsync(string pid, string resourceClass, string caption)
        {
            int? processId = int.TryParse(pid, out int value) && value > 0 ? value : null;
            FocusInfo? focus = processId is null && string.IsNullOrEmpty(resourceClass)
                ? null
                : new FocusInfo(
                    string.IsNullOrEmpty(resourceClass) ? null : resourceClass,
                    string.IsNullOrEmpty(caption) ? null : caption,
                    processId);
            writer.TryWrite(focus);
            return Task.CompletedTask;
        }
    }
}