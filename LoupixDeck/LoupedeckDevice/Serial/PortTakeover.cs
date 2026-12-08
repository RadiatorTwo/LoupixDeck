using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using LoupixDeck.Utils;

namespace LoupixDeck.LoupedeckDevice.Serial;

/// <summary>
/// Takes a deck's port over from Logi Plugin Service on Windows (issue #764).
///
/// Logi Plugin Service opens every Loupedeck it sees and keeps the port, and Logi Options+ starts
/// it again right after it ends, so waiting for the port to free never works. What does: stop the
/// service and open the port in the moment before it is back. The new instance then finds the
/// port taken and runs on without the deck, side by side with LoupixDeck, which is how the two
/// coexist when LoupixDeck simply gets there first.
///
/// Stopping another program is never done unasked. It happens once when the user asks for it
/// from the notice (<see cref="Request"/>), or on every connect when the user turned on
/// <see cref="Automatic"/>. The service runs as a normal process of the signed-in user, so no
/// elevation is needed; where it cannot be stopped, the failure is logged and nothing else
/// changes.
/// </summary>
public static class PortTakeover
{
    /// <summary><c>ui-settings.json</c> key; absent means off.</summary>
    private const string AutomaticKey = "TakePortFromLogiPluginService";

    /// <summary>
    /// Automatic takeovers on one port that may fail in a row before they stop. Without a cap a
    /// takeover that keeps losing the race would stop the service every few seconds for good,
    /// and with it the MX Master Actions Ring. A successful open resets the count.
    /// </summary>
    private const int MaxFailedTakeovers = 2;

    /// <summary>How long the port is retried after the service was stopped.</summary>
    private static readonly TimeSpan OpenWindow = TimeSpan.FromSeconds(3);

    private const int OpenRetryMs = 20;

    private static readonly ConcurrentDictionary<string, byte> Requested = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, int> FailedTakeovers = new(StringComparer.OrdinalIgnoreCase);

    private static bool? _automatic;

    /// <summary>Take the port over on every connect without asking. Global, off by default.</summary>
    public static bool Automatic
    {
        get => _automatic ??= UiSettingsStore.GetBool(AutomaticKey, false);
        set
        {
            _automatic = value;
            UiSettingsStore.Set(AutomaticKey, value);
            if (value)
                FailedTakeovers.Clear();
        }
    }

    /// <summary>Whether the port can be taken from <paramref name="holder"/>.</summary>
    public static bool CanTakeFrom(PortHolders.KnownHolder holder)
        => OperatingSystem.IsWindows() && (holder == PortHolders.LogiPluginService);

    /// <summary>
    /// Asks for one takeover of <paramref name="port"/>. It runs on the next connect attempt,
    /// which the reconnect loop makes on its own within a few seconds.
    /// </summary>
    public static void Request(string port)
    {
        if (string.IsNullOrEmpty(port))
            return;

        Requested[port] = 0;
        FailedTakeovers.TryRemove(port, out _);
        Console.WriteLine($"[Serial] Takeover of '{port}' from {PortHolders.LogiPluginService.DisplayName} requested.");
    }

    /// <summary>
    /// Opens <paramref name="port"/> through <paramref name="open"/> after stopping the holder,
    /// when a takeover is asked for and the holder runs. Returns false, having changed nothing,
    /// when no takeover applies; the caller then reports its original failure. Throws the last
    /// open failure when the holder was stopped but the port could still not be opened.
    /// </summary>
    internal static bool TryTakeOver(string port, Action open)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(port))
            return false;

        bool requested = Requested.TryRemove(port, out _);
        if (!requested)
        {
            if (!Automatic)
                return false;

            if (FailedTakeovers.TryGetValue(port, out int failed) && (failed >= MaxFailedTakeovers))
                return false;
        }

        PortHolders.KnownHolder holder = PortHolders.LogiPluginService;
        if (!StopHolder(port, holder))
            return false;

        try
        {
            OpenRightAway(open);
            FailedTakeovers.TryRemove(port, out _);
            Console.WriteLine($"[Serial] Took '{port}' over from {holder.DisplayName}.");
            return true;
        }
        catch
        {
            int count = FailedTakeovers.AddOrUpdate(port, 1, static (_, n) => n + 1);
            Console.WriteLine(requested || (count < MaxFailedTakeovers)
                ? $"[Serial] {holder.DisplayName} reopened '{port}' before LoupixDeck could."
                : $"[Serial] {holder.DisplayName} reopened '{port}' before LoupixDeck could; automatic takeover of this port stops until it opens again.");
            throw;
        }
    }

    /// <summary>Forgets failed takeovers of <paramref name="port"/> after it opened.</summary>
    internal static void NoteOpened(string port)
    {
        if (!string.IsNullOrEmpty(port))
            FailedTakeovers.TryRemove(port, out _);
    }

    /// <summary>Ends every process of <paramref name="holder"/>; true when at least one ended.</summary>
    private static bool StopHolder(string port, PortHolders.KnownHolder holder)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(holder.ProcessName);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        bool stopped = false;
        foreach (Process process in processes)
        {
            using (process)
            {
                try
                {
                    Console.WriteLine($"[Serial] Stopping {holder.DisplayName} (pid {process.Id}) to take '{port}' over.");
                    process.Kill();
                    process.WaitForExit(2000);
                    stopped = true;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Access denied: it runs elevated or as another user. Gone already: fine.
                    Console.WriteLine($"[Serial] Could not stop {holder.DisplayName} (pid {process.Id}): {ex.Message}");
                }
            }
        }

        return stopped;
    }

    /// <summary>
    /// Opens the port as soon as it frees. Options+ restarts the service within moments, so the
    /// gentle backoff of a normal connect would lose the race; this retries every
    /// <see cref="OpenRetryMs"/> ms for up to <see cref="OpenWindow"/>.
    /// </summary>
    private static void OpenRightAway(Action open)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                open();
                return;
            }
            catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException) && (watch.Elapsed < OpenWindow))
            {
                Thread.Sleep(OpenRetryMs);
            }
        }
    }
}
