using LoupixDeck.WaylandFocus.Ipc;

namespace LoupixDeck.WaylandFocus.Sources;

/// <summary>
/// Focus source for KDE Plasma on Wayland. KWin has no focus-event socket.
/// <c>org.kde.KWin.queryWindowInfo</c> is the interactive window picker (it waits for a click),
/// so it cannot be polled. A script loaded through <c>org.kde.KWin /Scripting</c> instead
/// reports the active window, and later activations and title changes, by calling back over
/// the session bus. If the script never reports, or KWin rejects it, nothing is yielded and
/// <see cref="FocusStreamRunner"/> hands the session to the xprop fallback.
/// </summary>
/// <remarks>
/// The callback is three strings (class, title, pid). A number would arrive as a double or an
/// int depending on the Qt version; a string does not.
/// </remarks>
public sealed class KwinFocusSource : IFocusSource
{
    internal const string BusName = "org.loupixdeck.Focus";
    private const string ObjectPath = "/org/loupixdeck/Focus";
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
        SessionBus bus = await SessionBus.ConnectAsync(cancellationToken);
        try
        {
            await bus.RequestNameAsync(BusName, cancellationToken);
            await InstallScriptAsync(bus, cancellationToken);

            FocusInfo? previous = null;
            bool seen = false;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DBusMessage? message = await bus.ReadAsync(seen ? null : FirstReportTimeout, cancellationToken);
                if (message is null)
                    throw new InvalidOperationException("KWin did not report the focused window");

                if (message.Type != DBusMessage.MethodCall || message.Member != "FocusChanged"
                    || message.Path != ObjectPath)
                {
                    if (message.Type == DBusMessage.MethodCall)
                        await bus.ReplyEmptyAsync(message, cancellationToken);
                    continue;
                }

                FocusInfo? focus = ToFocus(message);
                await bus.ReplyEmptyAsync(message, cancellationToken);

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
            using CancellationTokenSource unload = new(TimeSpan.FromSeconds(2));
            try
            {
                await bus.CallAsync("org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting",
                    "unloadScript", "s", DBusWriter.Body(PluginName), unload.Token);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException)
            {
                // The script is gone when the bus name drops, even if the unload did not land.
            }

            await bus.DisposeAsync();
        }
    }

    /// <summary>Class, title and pid from the script, or null when nothing is focused.</summary>
    internal static FocusInfo? ToFocus(DBusMessage message)
    {
        if (message.Signature is not null && message.Signature != "sss")
            throw new InvalidOperationException($"KWin focus callback had signature '{message.Signature}'");

        (string cls, string title, string pidText) = message.ReadThreeStrings();
        int? pid = int.TryParse(pidText, out int parsed) && parsed > 0 ? parsed : null;
        string? appId = cls.Length == 0 ? null : cls;
        string? caption = title.Length == 0 ? null : title;
        if (appId is null && caption is null && pid is null)
            return null;

        return new FocusInfo(appId, caption, pid);
    }

    private static async Task InstallScriptAsync(SessionBus bus, CancellationToken cancellationToken)
    {
        string? directory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            directory = Path.GetTempPath();

        string path = Path.Combine(directory, "loupixdeck-kwin-focus.js");
        await File.WriteAllTextAsync(path, Script, cancellationToken);

        try
        {
            await bus.CallAsync("org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting",
                "unloadScript", "s", DBusWriter.Body(PluginName), cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // First run: nothing was loaded under this name.
        }

        DBusMessage loaded = await bus.CallAsync("org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting",
            "loadScript", "ss", DBusWriter.Body(path, PluginName), cancellationToken);
        int id = loaded.ReadInt32Body();
        if (id < 0)
            throw new InvalidOperationException("KWin did not load the focus script");

        try
        {
            await bus.CallAsync("org.kde.KWin", $"/Scripting/Script{id}", "org.kde.kwin.Script",
                "run", "", [], cancellationToken);
        }
        catch (InvalidOperationException)
        {
            await bus.CallAsync("org.kde.KWin", $"/{id}", "org.kde.kwin.Script",
                "run", "", [], cancellationToken);
        }
    }

    private static bool Same(FocusInfo? left, FocusInfo? right)
    {
        if (left is null || right is null)
            return left is null && right is null;

        return left.AppId == right.AppId && left.Title == right.Title && left.Pid == right.Pid;
    }
}
