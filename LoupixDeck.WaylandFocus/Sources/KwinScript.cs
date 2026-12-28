using Tmds.DBus;

namespace LoupixDeck.WaylandFocus.Sources;

/// <summary>Loads and runs scripts inside of KWin.</summary>
internal static class KwinScript
{
    public const string KwinService = "org.kde.KWin";

    /// <summary>Runs a script, in place of the one that was loaded under the same name.</summary>
    /// <param name="connection">The session bus.</param>
    /// <param name="name">The name KWin knows the script by.</param>
    /// <param name="fileName">The file the script is written to, because KWin only loads files.</param>
    /// <param name="text">The script.</param>
    /// <param name="cancellationToken">Ends the wait for KWin.</param>
    public static async Task RunAsync(Connection connection, string name, string fileName, string text,
        CancellationToken cancellationToken)
    {
        string? directory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            directory = Path.GetTempPath();

        string path = Path.Combine(directory, fileName);
        await File.WriteAllTextAsync(path, text, cancellationToken);

        IKwinScripting scripting = connection.CreateProxy<IKwinScripting>(KwinService, "/Scripting");
        try
        {
            // Tmds.DBus 0.94 cannot cancel a call, so the token only bounds the wait.
            await scripting.unloadScriptAsync(name).WaitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is DBusException or InvalidOperationException)
        {
            // First run: nothing was loaded under this name.
        }

        int id = await scripting.loadScriptAsync(path, name).WaitAsync(cancellationToken);
        if (id < 0)
            throw new InvalidOperationException($"KWin did not load the script {name}");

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

    public static async Task UnloadAsync(Connection connection, string name)
    {
        try
        {
            IKwinScripting scripting = connection.CreateProxy<IKwinScripting>(KwinService, "/Scripting");
            await scripting.unloadScriptAsync(name).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            // The script is gone when the bus name drops, even if the unload did not land.
        }
    }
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
