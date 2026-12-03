// New code for LoupixDeck (MIT).
// A .NET Framework plugin is started with the separate GPL-3 Mono host when that host
// has been built. The host program is not compiled into this assembly.

using System.Text;

namespace LoupixDeck.Services.LoupedeckPlugins;

public readonly struct LoupedeckPluginCommand
{
    public string FileName { get; init; }
    public IReadOnlyList<string> Leading { get; init; }
    public bool MonoRegistry { get; init; }
}

/// <summary>Which program runs a plugin. Node for a Node plugin. Mono for a .NET Framework plugin when the Mono host is present, otherwise the .NET host.</summary>
public static class LoupedeckPluginLaunch
{
    public static bool IsFramework(string assemblyPath)
    {
        if (string.IsNullOrEmpty(assemblyPath) || !File.Exists(assemblyPath))
            return false;
        var data = File.ReadAllBytes(assemblyPath);
        return Contains(data, ".NETFramework,Version=");
    }

    public static bool MonoAvailable()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (File.Exists(Path.Combine(dir, "mono")) || File.Exists(Path.Combine(dir, "mono.exe")))
                return true;
        }
        return false;
    }

    public static LoupedeckPluginCommand Decide(string runtime, string entry, string hostDirectory, bool? monoAvailable = null)
    {
        if (runtime == "nodejs")
            return new LoupedeckPluginCommand { FileName = "node", Leading = [] };
        var monoExe = Path.Combine(hostDirectory, "mono", "LoupedeckHost.exe");
        var useMono = (monoAvailable ?? MonoAvailable()) && IsFramework(entry) && File.Exists(monoExe);
        if (useMono)
            return new LoupedeckPluginCommand { FileName = "mono", Leading = [monoExe], MonoRegistry = true };
        return new LoupedeckPluginCommand
        {
            FileName = "dotnet",
            Leading = [Path.Combine(hostDirectory, "LoupedeckHost.dll")],
        };
    }

    /// <summary>Stand-in DLLs for this plugin. A .NET Framework plugin gets the Mono build.</summary>
    public static string StandIns(string entry, string hostDirectory)
    {
        var mono = Path.Combine(hostDirectory, "mono");
        if (IsFramework(entry) && File.Exists(Path.Combine(mono, "WindowsInput.dll")))
            return mono;
        return hostDirectory;
    }

    private static bool Contains(byte[] data, string text)
    {
        var needle = Encoding.ASCII.GetBytes(text);
        for (var i = 0; i + needle.Length <= data.Length; i++)
        {
            var found = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (data[i + j] != needle[j])
                {
                    found = false;
                    break;
                }
            }
            if (found)
                return true;
        }
        return false;
    }
}
