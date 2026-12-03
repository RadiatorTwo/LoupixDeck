using System.Threading.Channels;
using Tmds.DBus;

namespace LoupixDeck.WaylandFocus.Sources;

/// <summary>
/// Focus source for KDE Plasma on Wayland. KWin has no focus-event socket.
/// <c>org.kde.KWin.queryWindowInfo</c> is the interactive window picker (it waits for a click),
/// so it cannot be polled. A script loaded through <c>org.kde.KWin /Scripting</c> instead
/// reports the active window, and later activations and title changes, by calling back over
/// the session bus. If KWin restarts, the script is gone while this connection stays up, so
/// the stream ends and <see cref="FocusStreamRunner"/> loads the script again. If the script
/// never reports, or KWin rejects it, nothing is yielded and the runner hands the session
/// to the xprop fallback.
/// </summary>
/// <remarks>
/// The callback is three strings (class, title, pid). A number would arrive as a double or an
/// int depending on the Qt version; a string does not.
/// </remarks>
public sealed class KwinFocusSource : IFocusSource
{
    internal const string BusName = "org.loupixdeck.Focus";
    private const string CallbackPath = "/org/loupixdeck/Focus";
    private const string KwinService = "org.kde.KWin";
    private const string PluginName = "loupixdeck-focus";
    private static readonly TimeSpan FirstReportTimeout = TimeSpan.FromSeconds(3);

    // Plasma 6 names first (activeWindow / windowActivated). Plasma 5 used activeClient /
    // clientActivated. captionChanged covers a rule that matches the window title.
    private const string Script = """
        var service = "org.loupixdeck.Focus";
        var path = "/org/loupixdeck/Focus";
        var iface = "org.loupixdeck.Focus";
        var tracked = null;
        function report(w) {
            var cls = "";
            var title = "";
            var pid = "0";
            if (w) {
                cls = (w.resourceClass || "").toString();
                title = (w.caption || "").toString();
                pid = String(w.pid || 0);
            }
            callDBus(service, path, iface, "FocusChanged", cls, title, pid);
        }
        function onCaption() { report(tracked); }
        function onActive(w) {
            if (tracked && tracked.captionChanged) {
                try { tracked.captionChanged.disconnect(onCaption); } catch (e) {}
            }
            tracked = w;
            if (w && w.captionChanged) {
                try { w.captionChanged.connect(onCaption); } catch (e) {}
            }
            report(w);
        }
        var plasma6 = typeof workspace.windowList === "function";
        var current = plasma6 ? workspace.activeWindow : workspace.activeClient;
        onActive(current);
        if (plasma6 && workspace.windowActivated) {
            workspace.windowActivated.connect(onActive);
        } else if (workspace.clientActivated) {
            workspace.clientActivated.connect(onActive);
        }
        """;

    public string Compositor => "kde";

    public async IAsyncEnumerable<FocusInfo?> WatchAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using Connection connection = new(Address.Session);
        await connection.ConnectAsync();
        // The script calls back the moment it loads, so the object and the name exist first.
        Channel<FocusInfo?> inbox = Channel.CreateUnbounded<FocusInfo?>();
        await connection.RegisterObjectAsync(new FocusCallback(inbox.Writer));

        // None is DoNotQueue only. The default would replace another LoupixDeck's claim.
        bool ownName = false;
        IDisposable? ownerWatch = null;
        try
        {
            await connection.RegisterServiceAsync(BusName, ServiceRegistrationOptions.None);
            ownName = true;
            // The first callback is the owner already on the bus, not a restart.
            string? kwinOwner = null;
            object ownerGate = new();
            ownerWatch = await connection.ResolveServiceOwnerAsync(KwinService, change =>
            {
                lock (ownerGate)
                {
                    if (OwnerLost(ref kwinOwner, change.NewOwner))
                        inbox.Writer.TryComplete();
                }
            }, _ =>
            {
                if (!cancellationToken.IsCancellationRequested)
                    inbox.Writer.TryComplete();
            });
            await InstallScriptAsync(connection, cancellationToken);

            FocusInfo? previous = null;
            bool seen = false;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FocusInfo? focus = await ReadAsync(inbox.Reader, seen, cancellationToken);

                if (!seen || !Same(previous, focus))
                {
                    seen = true;
                    previous = focus;
                    yield return focus;
                }
            }
        }
        finally
        {
            try
            {
                ownerWatch?.Dispose();
            }
            catch (Exception)
            {
                // Stopping the watch must not replace the failure that brought us here.
            }

            if (ownName)
                await UnloadAsync(connection);
        }
    }

    /// <summary>
    /// The first callback names whoever owns KWin now. A later owner, including none, means
    /// KWin restarted and the script is gone.
    /// </summary>
    internal static bool OwnerLost(ref string? known, string? newOwner)
    {
        if (known == null)
        {
            known = newOwner ?? "";
            return newOwner == null;
        }

        return (newOwner ?? "") != known;
    }

    /// <summary>Class, title and pid from the script, or null when nothing is focused.</summary>
    internal static FocusInfo? ToFocus(string cls, string title, string pidText)
    {
        int? pid = int.TryParse(pidText, out int parsed) && parsed > 0 ? parsed : null;
        string? appId = cls.Length == 0 ? null : cls;
        string? caption = title.Length == 0 ? null : title;
        if (appId is null && caption is null && pid is null)
            return null;

        return new FocusInfo(appId, caption, pid);
    }

    private static async Task<FocusInfo?> ReadAsync(ChannelReader<FocusInfo?> reader, bool seen,
        CancellationToken cancellationToken)
    {
        try
        {
            if (seen)
                return await reader.ReadAsync(cancellationToken);

            using CancellationTokenSource first = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            first.CancelAfter(FirstReportTimeout);
            try
            {
                return await reader.ReadAsync(first.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException("KWin did not report the focused window");
            }
        }
        catch (ChannelClosedException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    private static async Task InstallScriptAsync(Connection connection, CancellationToken cancellationToken)
    {
        string? directory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            directory = Path.GetTempPath();

        string path = Path.Combine(directory, "loupixdeck-kwin-focus.js");
        await File.WriteAllTextAsync(path, Script, cancellationToken);

        IKwinScripting scripting = connection.CreateProxy<IKwinScripting>(KwinService, "/Scripting");
        try
        {
            // Tmds.DBus 0.94 cannot cancel a call, so the token only bounds the wait.
            await scripting.unloadScriptAsync(PluginName).WaitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is DBusException or InvalidOperationException)
        {
            // First run: nothing was loaded under this name.
        }

        int id = await scripting.loadScriptAsync(path, PluginName).WaitAsync(cancellationToken);
        if (id < 0)
            throw new InvalidOperationException("KWin did not load the focus script");

        try
        {
            IKwinScript script = connection.CreateProxy<IKwinScript>(KwinService, $"/Scripting/Script{id}");
            await script.runAsync().WaitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is DBusException or InvalidOperationException)
        {
            IKwinScript script = connection.CreateProxy<IKwinScript>(KwinService, $"/{id}");
            await script.runAsync().WaitAsync(cancellationToken);
        }
    }

    private static async Task UnloadAsync(Connection connection)
    {
        try
        {
            IKwinScripting scripting = connection.CreateProxy<IKwinScripting>(KwinService, "/Scripting");
            await scripting.unloadScriptAsync(PluginName).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            // The script is gone when the bus name drops, even if the unload did not land.
        }
    }

    private static bool Same(FocusInfo? left, FocusInfo? right)
    {
        if (left is null || right is null)
            return left is null && right is null;

        return left.AppId == right.AppId && left.Title == right.Title && left.Pid == right.Pid;
    }

    private sealed class FocusCallback : ILoupixFocus
    {
        private readonly ChannelWriter<FocusInfo?> _writer;

        public FocusCallback(ChannelWriter<FocusInfo?> writer) => _writer = writer;

        public ObjectPath ObjectPath { get; } = CallbackPath;

        public Task FocusChangedAsync(string cls, string title, string pid)
        {
            _writer.TryWrite(ToFocus(cls, title, pid));
            return Task.CompletedTask;
        }
    }
}

/// <summary>The object the KWin script calls. Public because Tmds only exports a public interface.</summary>
[DBusInterface(KwinFocusSource.BusName)]
public interface ILoupixFocus : IDBusObject
{
    Task FocusChangedAsync(string cls, string title, string pid);
}

/// <summary>KWin's script loader. Public because Tmds emits its proxy in another assembly.</summary>
[DBusInterface("org.kde.kwin.Scripting")]
public interface IKwinScripting : IDBusObject
{
    // Tmds keeps this casing: the member is the C# name minus "Async".
#pragma warning disable IDE1006
    Task unloadScriptAsync(string pluginName);

    Task<int> loadScriptAsync(string filePath, string pluginName);
#pragma warning restore IDE1006
}

/// <summary>One loaded KWin script. Public because Tmds emits its proxy in another assembly.</summary>
[DBusInterface("org.kde.kwin.Script")]
public interface IKwinScript : IDBusObject
{
#pragma warning disable IDE1006
    Task runAsync();
#pragma warning restore IDE1006
}
