using System.Globalization;
using Tmds.DBus;

namespace LoupixDeck.WaylandFocus.Sources;

/// <summary>A screen and the part of it that a maximized window fills, in the coordinates of KWin.</summary>
public readonly record struct KwinWorkArea(int X, int Y, int Width, int Height, int AreaX, int AreaY, int AreaWidth, int AreaHeight);

/// <summary>
/// Follows what the panels of KWin leave free on Wayland. KWin does not tell X11 windows: there is no
/// <c>_NET_WORKAREA</c>. Only a script inside of KWin gets to know it, which calls back over the session bus.
/// </summary>
public sealed class KwinWorkAreas : IDisposable
{
    internal const string Interface = "org.loupixdeck.WorkAreas";
    private const string CallbackPath = "/org/loupixdeck/WorkAreas";
    private const string PluginName = "loupixdeck-workareas";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    // Plasma 6 names first; it takes a screen and a desktop, Plasma 5 takes their numbers. A panel is a
    // window that appears, goes or changes its size. KWin applies its space a little later, and several
    // signals come at once, so a timer reports.
    private const string Script = """
        var plasma6 = typeof workspace.windowList === "function";
        var last = "";
        function text(r) {
            return [r.x, r.y, r.width, r.height].map(function (v) { return Math.round(v); }).join(" ");
        }
        function report() {
            var screens = [];
            if (plasma6) {
                screens = workspace.screens;
            } else {
                for (var n = 0; n < workspace.numScreens; n++) screens.push(n);
            }
            var found = [];
            for (var i = 0; i < screens.length; i++) {
                found.push(text(workspace.clientArea(KWin.ScreenArea, screens[i], workspace.currentDesktop)) + " " +
                    text(workspace.clientArea(KWin.MaximizeArea, screens[i], workspace.currentDesktop)));
            }
            var now = found.join(";");
            if (now === last) return;
            last = now;
            callDBus("SERVICE", "/org/loupixdeck/WorkAreas", "org.loupixdeck.WorkAreas", "Report", now);
        }
        var timer = new QTimer();
        timer.singleShot = true;
        timer.interval = 400;
        timer.timeout.connect(report);
        function later() { timer.start(); }
        function watch(w) {
            if (!w || !w.dock) return;
            if (w.frameGeometryChanged) w.frameGeometryChanged.connect(later);
            later();
        }
        function gone(w) { if (!w || w.dock) later(); }
        var windows = plasma6 ? workspace.windowList() : workspace.clientList();
        for (var i = 0; i < windows.length; i++) watch(windows[i]);
        (plasma6 ? workspace.windowAdded : workspace.clientAdded).connect(watch);
        (plasma6 ? workspace.windowRemoved : workspace.clientRemoved).connect(gone);
        if (workspace.screensChanged) workspace.screensChanged.connect(later);
        if (workspace.virtualScreenGeometryChanged) workspace.virtualScreenGeometryChanged.connect(later);
        report();
        """;

    private readonly Connection _connection;

    private KwinWorkAreas(Connection connection) => _connection = connection;

    /// <summary>Begins to follow. Throws when KWin cannot be asked.</summary>
    /// <param name="changed">Gets the areas of all screens, now and after each change. Called on any thread.</param>
    public static async Task<KwinWorkAreas> StartAsync(Action<IReadOnlyList<KwinWorkArea>> changed)
    {
        using CancellationTokenSource timeout = new(Timeout);
        Connection connection = new(Address.Session);
        try
        {
            ConnectionInfo info = await connection.ConnectAsync().WaitAsync(timeout.Token);
            await connection.RegisterObjectAsync(new Callback(changed));
            await KwinScript.RunAsync(connection, PluginName, "loupixdeck-kwin-workareas.js",
                Script.Replace("SERVICE", info.LocalName), timeout.Token);
            return new KwinWorkAreas(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Takes the script out of KWin. Waits a moment for that, because the process may end next.</summary>
    public void Dispose()
    {
        _ = Task.Run(() => KwinScript.UnloadAsync(_connection, PluginName)).Wait(TimeSpan.FromSeconds(1));
        _connection.Dispose();
    }

    /// <summary>Eight numbers per screen, the screens separated by semicolons. Anything else is left out.</summary>
    internal static IReadOnlyList<KwinWorkArea> Parse(string text)
    {
        List<KwinWorkArea> areas = [];
        foreach (string entry in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = entry.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int[] values = new int[8];
            if (parts.Length == values.Length && !parts.Where((part, i) =>
                    !int.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out values[i])).Any())
            {
                areas.Add(new KwinWorkArea(values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7]));
            }
        }

        return areas;
    }

    private sealed class Callback(Action<IReadOnlyList<KwinWorkArea>> changed) : ILoupixWorkAreas
    {
        public ObjectPath ObjectPath { get; } = CallbackPath;

        public Task ReportAsync(string areas)
        {
            changed(Parse(areas));
            return Task.CompletedTask;
        }
    }
}

/// <summary>The object the KWin script calls. Public because Tmds only exports a public interface.</summary>
[DBusInterface(KwinWorkAreas.Interface)]
public interface ILoupixWorkAreas : IDBusObject
{
    Task ReportAsync(string areas);
}
