// New code for LoupixDeck (MIT).
// The plugin host in loupedeckapp (plugin_host.py, plugin_port.py, dotnet/PluginApi) remains GPL-3 and is not included here.

using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.LoupedeckPlugins;

public sealed class LoupedeckLoadedPlugin
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Runtime { get; init; } = "";
    public IReadOnlyList<LoupedeckAction> Actions { get; init; } = [];
}

public interface ILoupedeckPluginHost
{
    event Action CatalogChanged;

    IReadOnlyList<LoupedeckLoadedPlugin> Catalog { get; }

    /// <summary>Unpacks a .lplug4 the user already has and starts it when it is a Node plugin.</summary>
    Task<LoupedeckInstallResult> InstallAsync(string packagePath);

    void Start();

    Task ExecuteAsync(string plugin, string action, int? clicks);

    string Label(string plugin, string action);
}

/// <summary>
/// Installs and runs Loupedeck .lplug4 plugins. Node plugins speak the public websocket
/// protocol. A .NET plugin is converted at install and kept on disk; this host does not
/// load its assembly.
/// </summary>
public sealed class LoupedeckPluginHost : ILoupedeckPluginHost
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Running> _running = new(StringComparer.Ordinal);
    private IReadOnlyList<LoupedeckLoadedPlugin> _catalog = [];
    private int _started;

    public event Action CatalogChanged;

    public IReadOnlyList<LoupedeckLoadedPlugin> Catalog => _catalog;

    public static string PluginsRoot => Path.Combine(FileDialogHelper.GetConfigDir(), "loupedeck-plugins");

    public Task<LoupedeckInstallResult> InstallAsync(string packagePath)
    {
        return Task.Run(() =>
        {
            var result = LoupedeckPluginInstaller.Install(
                packagePath, PluginsRoot, ShimPath(), Path.Combine(PluginsRoot, "_standins"));
            if (result.Ok)
                _ = RunDirectoryAsync(Path.Combine(PluginsRoot, result.Name), attempt: 1);
            return result;
        });
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        if (!Directory.Exists(PluginsRoot))
            return;
        foreach (var directory in Directory.GetDirectories(PluginsRoot))
        {
            if (Path.GetFileName(directory).StartsWith('.'))
                continue;
            _ = RunDirectoryAsync(directory, attempt: 1);
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) => StopAll();
    }

    public Task ExecuteAsync(string plugin, string action, int? clicks)
    {
        Running running;
        lock (_gate)
            _running.TryGetValue(plugin, out running);
        var link = running?.Link;
        return link == null ? Task.CompletedTask : link.ExecuteAsync(action, clicks);
    }

    public string Label(string plugin, string action)
    {
        Running running;
        lock (_gate)
            _running.TryGetValue(plugin, out running);
        return running?.Link?.Label(action) ?? "";
    }

    private async Task RunDirectoryAsync(string directory, int attempt)
    {
        var info = ReadInstalled(directory);
        if (info == null)
            return;
        if (info.Runtime != "nodejs")
        {
            Publish(info, []);
            return;
        }

        var entry = Path.Combine(directory, info.Entry.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(entry))
        {
            Console.WriteLine($"[Loupedeck] {info.Name}: entry point is missing");
            Publish(info, []);
            return;
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var listener = LoupedeckPluginListener.Start();
        var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "node",
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.ArgumentList.Add(entry);
        process.StartInfo.Environment["LPS_SERVER_URL"] = listener.Url;
        process.StartInfo.Environment["LPS_SESSION_TOKEN"] = token;
        process.StartInfo.Environment["LPS_PLUGIN_NAME"] = info.Name;
        process.StartInfo.Environment["LPS_PLUGIN_PACKAGE_DIRECTORY_PATH"] = directory;
        process.EnableRaisingEvents = true;

        var running = new Running();
        process.Exited += (_, _) =>
        {
            if (running.Stopped || attempt >= 3)
                return;
            Console.WriteLine($"[Loupedeck] {info.Name} stopped; starting it again");
            _ = Task.Delay(TimeSpan.FromSeconds(2 * attempt))
                .ContinueWith(_ => RunDirectoryAsync(directory, attempt + 1));
        };

        try
        {
            if (!process.Start())
                return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Loupedeck] {info.Name}: node did not start ({ex.Message})");
            Publish(info, []);
            return;
        }

        lock (_gate)
        {
            if (_running.TryGetValue(info.Name, out var previous))
            {
                previous.Stopped = true;
                Kill(previous.Process);
            }
            running.Process = process;
            _running[info.Name] = running;
        }
        _ = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();

        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var socket = await listener.AcceptAsync(cancel.Token);
            var link = await LoupedeckPluginLink.AcceptAsync(socket, token, info.Name, CancellationToken.None);
            running.Link = link;
            Publish(info, link.Actions);
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException)
        {
            Console.WriteLine($"[Loupedeck] {info.Name}: {ex.Message}");
            running.Stopped = true;
            Kill(process);
            Publish(info, []);
        }
        finally
        {
            await listener.DisposeAsync();
        }
    }

    private static void Kill(Process process)
    {
        if (process == null)
            return;
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private void Publish(LoupedeckPackageInfo info, IReadOnlyList<LoupedeckAction> actions)
    {
        lock (_gate)
        {
            var next = _catalog.Where(p => !string.Equals(p.Name, info.Name, StringComparison.Ordinal)).ToList();
            next.Add(new LoupedeckLoadedPlugin
            {
                Name = info.Name,
                DisplayName = info.DisplayName,
                Runtime = info.Runtime,
                Actions = actions,
            });
            next.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
            _catalog = next;
        }
        try
        {
            CatalogChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Loupedeck] catalog listener failed: {ex.Message}");
        }
    }

    private static LoupedeckPackageInfo ReadInstalled(string directory)
    {
        var metadata = Path.Combine(directory, "metadata", "LoupedeckPackage.yaml");
        if (!File.Exists(metadata))
            metadata = Path.Combine(directory, "LoupedeckPackage.yaml");
        if (!File.Exists(metadata))
            return null;
        var fields = LoupedeckPackage.Parse(File.ReadAllText(metadata));
        var names = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory, path).Replace(Path.DirectorySeparatorChar, '/'))
            .ToHashSet(StringComparer.Ordinal);
        var entry = LoupedeckPackage.EntryOf(fields, names);
        var info = LoupedeckPackage.Describe(fields, entry);
        return LoupedeckPackage.ValidName(info.Name) ? info : null;
    }

    private static string ShimPath() => Path.Combine(AppContext.BaseDirectory, "Loupedeck.LinuxHost.dll");

    private void StopAll()
    {
        lock (_gate)
        {
            foreach (var running in _running.Values)
            {
                running.Stopped = true;
                Kill(running.Process);
            }
        }
    }

    private sealed class Running
    {
        public Process Process { get; set; }
        public LoupedeckPluginLink Link { get; set; }
        public bool Stopped { get; set; }
    }
}
