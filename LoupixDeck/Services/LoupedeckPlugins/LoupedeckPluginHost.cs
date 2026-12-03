// New code for LoupixDeck (MIT).
// The .NET plugin program it starts is Loupedeck.PluginHost, which remains GPL-3 and is not compiled into this assembly.

using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using LoupixDeck.Services.Mouse;
using Microsoft.Extensions.DependencyInjection;
using LoupixDeck.Utils;
using Newtonsoft.Json.Linq;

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

    /// <summary>Unpacks a .lplug4 the user already has and starts it.</summary>
    Task<LoupedeckInstallResult> InstallAsync(string packagePath);

    void Start();

    Task ExecuteAsync(string plugin, string action, int? clicks);

    string Label(string plugin, string action);

    /// <summary>PNG for the action: a picture the plugin sent, or the package's own icon.</summary>
    byte[] Icon(string plugin, string action);
}

/// <summary>
/// Installs and runs Loupedeck .lplug4 plugins. Node plugins run under Node. A .NET plugin
/// runs in the separate GPL-3 host program, which is not compiled into this assembly.
/// </summary>
public sealed class LoupedeckPluginHost : ILoupedeckPluginHost
{
    private readonly IDeviceHostRegistry _devices;
    private readonly object _gate = new();
    private readonly Dictionary<string, Running> _running = new(StringComparer.Ordinal);
    private IReadOnlyList<LoupedeckLoadedPlugin> _catalog = [];
    private int _started;

    public event Action CatalogChanged;

    public LoupedeckPluginHost(IDeviceHostRegistry devices) => _devices = devices;

    public IReadOnlyList<LoupedeckLoadedPlugin> Catalog => _catalog;

    public static string PluginsRoot => Path.Combine(FileDialogHelper.GetConfigDir(), "loupedeck-plugins");

    /// <summary>The folder the GPL-3 host program and its stand-ins are copied into.</summary>
    public static string HostDirectory()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "plugin-host");
        return File.Exists(Path.Combine(dir, "LoupedeckHost.dll")) ? dir : "";
    }

    public Task<LoupedeckInstallResult> InstallAsync(string packagePath)
    {
        return Task.Run(() =>
        {
            var result = LoupedeckPluginInstaller.Install(
                packagePath, PluginsRoot, ShimPath(), StandInDirectory());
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

    public byte[] Icon(string plugin, string action)
    {
        Running running;
        lock (_gate)
            _running.TryGetValue(plugin, out running);
        var supplied = running?.Link?.Image(action);
        if (supplied is { Length: > 0 })
            return supplied;
        return LoupedeckPluginIcon.ForPackage(running?.Directory ?? Path.Combine(PluginsRoot, plugin), action);
    }

    private async Task RunDirectoryAsync(string directory, int attempt)
    {
        var info = ReadInstalled(directory);
        if (info == null)
            return;

        var entry = Path.Combine(directory, info.Entry.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(entry))
        {
            Console.WriteLine($"[Loupedeck] {info.Name}: entry point is missing");
            Publish(info, []);
            return;
        }

        var command = LoupedeckPluginLaunch.Decide(info.Runtime, entry, HostDirectory());
        if (info.Runtime == "dotnet" && !File.Exists(command.Leading.Count > 0 ? command.Leading[0] : ""))
        {
            Console.WriteLine($"[Loupedeck] {info.Name}: the .NET plugin host is not beside the app");
            Publish(info, []);
            return;
        }
        if (info.Runtime != "nodejs" && info.Runtime != "dotnet")
        {
            Publish(info, []);
            return;
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var listener = LoupedeckPluginListener.Start();
        var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = command.FileName,
            WorkingDirectory = Path.GetDirectoryName(entry) ?? directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in command.Leading)
            process.StartInfo.ArgumentList.Add(argument);
        process.StartInfo.ArgumentList.Add(entry);
        if (command.MonoRegistry)
            process.StartInfo.Environment["MONO_REGISTRY_PATH"] = Path.Combine(directory, ".data", "registry");
        process.StartInfo.Environment["LPS_SERVER_URL"] = listener.Url;
        process.StartInfo.Environment["LPS_SESSION_TOKEN"] = token;
        process.StartInfo.Environment["LPS_PLUGIN_NAME"] = info.Name;
        process.StartInfo.Environment["LPS_PLUGIN_PACKAGE_DIRECTORY_PATH"] = directory;
        process.StartInfo.Environment["LPS_PLUGIN_DATA_DIRECTORY"] = Path.Combine(directory, ".data");
        process.EnableRaisingEvents = true;

        var running = new Running { Directory = directory };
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
            link.OnEvent = (name, parameters) => OnPluginEvent(link, name, parameters);
            link.ActionsUpdated += () => Publish(info, link.Actions);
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

    private void OnPluginEvent(LoupedeckPluginLink link, string name, JObject parameters)
    {
        var provider = _devices.Primary?.Provider;
        var keyboard = provider?.GetService<IUInputKeyboard>();
        var mouse = provider?.GetService<IVirtualMouse>();
        switch (name)
        {
            case "SendKeyboardShortcut":
                var combo = parameters.Value<string>("combo");
                if (keyboard != null && !string.IsNullOrWhiteSpace(combo))
                    keyboard.SendKeyCombination(KeyNames.SplitCombination(combo));
                break;
            case "SendText":
                var text = parameters.Value<string>("text");
                if (keyboard != null && !string.IsNullOrEmpty(text))
                    keyboard.SendText(text);
                break;
            case "KeyState":
                var key = parameters.Value<string>("key");
                if (keyboard == null || string.IsNullOrEmpty(key))
                    break;
                if (parameters.Value<bool?>("down") == true)
                    keyboard.KeyDown(key);
                else
                    keyboard.KeyUp(key);
                break;
            case "Scroll":
                var clicks = parameters.Value<int?>("clicks") ?? 0;
                if (mouse != null && clicks != 0 && parameters.Value<bool?>("horizontal") != true)
                    mouse.Scroll(clicks);
                break;
            case "ActionListChanged":
                _ = link.RefreshActionsAsync();
                break;
        }
    }

    private static string ShimPath()
    {
        var api = Path.Combine(HostDirectory(), "PluginApi.dll");
        if (File.Exists(api))
            return api;
        return Path.Combine(AppContext.BaseDirectory, "Loupedeck.LinuxHost.dll");
    }

    private static string StandInDirectory()
    {
        var host = HostDirectory();
        return host.Length > 0 ? host : Path.Combine(PluginsRoot, "_standins");
    }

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
        public string Directory { get; init; }
        public Process Process { get; set; }
        public LoupedeckPluginLink Link { get; set; }
        public bool Stopped { get; set; }
    }
}
