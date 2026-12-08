using System.Diagnostics;

namespace LoupixDeck.LoupedeckDevice.Serial;

/// <summary>
/// Names the program that most likely holds a deck's serial port when opening it is denied
/// (issue #764).
///
/// Windows has no plain API that tells which process has a COM port open. Walking every
/// process's handle table would, but it needs undocumented calls that can hang on some handle
/// types. The programs that grab a deck's port are few and well known, so a running one of them
/// is named instead. The answer is a likely holder, not a proven one, and the texts built from it
/// say so.
/// </summary>
public static class PortHolders
{
    /// <summary>A known program that opens a deck's port on its own.</summary>
    /// <param name="ProcessName">Process name without ".exe", as <see cref="Process.GetProcessesByName(string)"/> takes it.</param>
    /// <param name="DisplayName">Product name shown to the user; not translated.</param>
    public sealed record KnownHolder(string ProcessName, string DisplayName);

    /// <summary>
    /// Logi Plugin Service: the plugin host of Logi Options+ and of the current Loupedeck app. It
    /// opens every Loupedeck it sees, at boot and 0.3 s after each replug, and keeps the port.
    /// </summary>
    public static readonly KnownHolder LogiPluginService = new("LogiPluginService", "Logi Plugin Service");

    private static readonly KnownHolder[] Known = [LogiPluginService];

    /// <summary>
    /// The first known holder that is running, or null when none is (or not on Windows, where a
    /// denied open has other causes and the diagnostics name the real owner).
    /// </summary>
    public static KnownHolder FindLikelyHolder()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        foreach (KnownHolder holder in Known)
        {
            if (IsRunning(holder))
                return holder;
        }

        return null;
    }

    /// <summary>Whether a process of <paramref name="holder"/> runs in any session.</summary>
    public static bool IsRunning(KnownHolder holder)
    {
        Process[] processes = [];
        try
        {
            processes = Process.GetProcessesByName(holder.ProcessName);
            return processes.Length > 0;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        finally
        {
            foreach (Process process in processes)
                process.Dispose();
        }
    }
}
