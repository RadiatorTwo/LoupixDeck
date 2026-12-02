using System.Diagnostics;

namespace LoupixDeck.Services.SystemKeyboard;

/// <summary>What one press of the on-screen-keyboard command should do.</summary>
public enum DesktopKeyboardKind
{
    None,
    Program,
    Kde,
    WindowsOsk,
    MacViewer
}

/// <summary>A toggle decision. <see cref="Show"/> is the state to put the keyboard in.</summary>
public readonly record struct DesktopKeyboardRequest(DesktopKeyboardKind Kind, string Program, bool Show);

/// <summary>Facts the decision needs. Only the fields for the current platform are set.</summary>
public readonly record struct DesktopKeyboardState(
    bool IsWindows,
    bool IsMacOS,
    string LinuxProgram,
    bool LinuxProgramRunning,
    bool WindowsOskRunning,
    bool MacViewerRunning,
    bool KdePresent,
    bool KdeActive);

/// <summary>
/// Chooses how to show or hide the desktop's own on-screen keyboard. A standalone program wins
/// on Linux because it is a window: KDE's keyboard only enables an input method, and the panel
/// appears later, when a text field is focused.
/// </summary>
public static class DesktopKeyboardPlanner
{
    public const string WindowsProgram = "osk";
    public const string MacProgram = "KeyboardViewer";

    public static readonly string[] LinuxPrograms = ["squeekboard", "wvkbd-mobintl", "onboard", "florence"];

    public static DesktopKeyboardRequest Toggle(DesktopKeyboardState state)
    {
        if (state.IsWindows)
            return new(DesktopKeyboardKind.WindowsOsk, WindowsProgram, !state.WindowsOskRunning);

        if (state.IsMacOS)
            return new(DesktopKeyboardKind.MacViewer, MacProgram, !state.MacViewerRunning);

        if (!string.IsNullOrEmpty(state.LinuxProgram))
            return new(DesktopKeyboardKind.Program, state.LinuxProgram, !state.LinuxProgramRunning);

        if (state.KdePresent)
            return new(DesktopKeyboardKind.Kde, null, !state.KdeActive);

        return new(DesktopKeyboardKind.None, null, false);
    }
}

/// <summary>Shows or hides the desktop on-screen keyboard. One press toggles.</summary>
public static class DesktopKeyboard
{
    private const string KdeDestination = "org.kde.keyboard";
    private const string KdePath = "/VirtualKeyboard";
    private const string KdeInterface = "org.kde.kwin.VirtualKeyboard";

    public static DesktopKeyboardState Capture()
    {
        if (OperatingSystem.IsWindows())
            return new(true, false, null, false, IsRunning(DesktopKeyboardPlanner.WindowsProgram), false, false, false);

        if (OperatingSystem.IsMacOS())
            return new(false, true, null, false, false, IsRunning(DesktopKeyboardPlanner.MacProgram), false, false);

        string program = FindOnPath(DesktopKeyboardPlanner.LinuxPrograms);
        bool? kdeActive = ReadKdeProperty("active");
        return new(false, false, program, program != null && IsRunning(program), false, false,
            kdeActive.HasValue, kdeActive ?? false);
    }

    /// <summary>Runs one toggle. Returns false when no keyboard could be reached.</summary>
    public static bool Toggle()
    {
        DesktopKeyboardRequest request = DesktopKeyboardPlanner.Toggle(Capture());
        switch (request.Kind)
        {
            case DesktopKeyboardKind.Program:
                if (request.Show)
                    return StartOnPath(request.Program);
                StopProcess(request.Program);
                return true;

            case DesktopKeyboardKind.WindowsOsk:
                if (request.Show)
                    return StartShell(Path.Combine(Environment.SystemDirectory, "osk.exe"));
                StopProcess(request.Program);
                return true;

            case DesktopKeyboardKind.MacViewer:
                if (request.Show)
                    return Start("open", "-a", "KeyboardViewer");
                return Start("osascript", "-e", "tell application \"KeyboardViewer\" to quit");

            case DesktopKeyboardKind.Kde:
                if (!WriteKdeActive(request.Show))
                    return false;
                if (request.Show)
                {
                    CallKde("forceActivate");
                    if (ReadKdeProperty("available") == false)
                    {
                        Console.WriteLine(
                            "[DesktopKeyboard] KDE's virtual keyboard has no backend, so the panel stays hidden. " +
                            "Install squeekboard, wvkbd, onboard, or florence for a keyboard that appears on press.");
                    }
                }
                return true;

            default:
                Console.WriteLine("[DesktopKeyboard] No on-screen keyboard found.");
                return false;
        }
    }

    private static string FindOnPath(string[] names)
    {
        string path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
            return null;

        foreach (string name in names)
        {
            foreach (string dir in path.Split(':', StringSplitOptions.RemoveEmptyEntries))
            {
                if (File.Exists(Path.Combine(dir, name)))
                    return name;
            }
        }

        return null;
    }

    private static bool IsRunning(string name)
    {
        Process[] found = Process.GetProcessesByName(name);
        try
        {
            return found.Length > 0;
        }
        finally
        {
            foreach (Process process in found)
                process.Dispose();
        }
    }

    private static void StopProcess(string name)
    {
        Process[] found = Process.GetProcessesByName(name);
        foreach (Process process in found)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static bool StartOnPath(string name)
    {
        string path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (string dir in path.Split(':', StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir, name);
                if (File.Exists(candidate))
                    return Start(candidate);
            }
        }

        return Start(name);
    }

    // osk.exe carries uiAccess=true in its manifest, so CreateProcess refuses it from a
    // non-elevated process (ERROR_ELEVATION_REQUIRED). ShellExecute handles that.
    private static bool StartShell(string fileName)
    {
        try
        {
            using Process process = Process.Start(new ProcessStartInfo(fileName) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                       or FileNotFoundException)
        {
            Console.WriteLine($"[DesktopKeyboard] Could not start {fileName}: {ex.Message}");
            return false;
        }
    }

    private static bool Start(string fileName, params string[] arguments)
    {
        try
        {
            ProcessStartInfo start = new(fileName) { UseShellExecute = false };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            return Process.Start(start) != null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                       or FileNotFoundException)
        {
            Console.WriteLine($"[DesktopKeyboard] Could not start {fileName}: {ex.Message}");
            return false;
        }
    }

    private static bool? ReadKdeProperty(string name)
    {
        string reply = CallKde("org.freedesktop.DBus.Properties.Get", "string:" + KdeInterface, "string:" + name);
        if (reply == null)
            return null;
        if (reply.Contains("boolean true", StringComparison.Ordinal))
            return true;
        if (reply.Contains("boolean false", StringComparison.Ordinal))
            return false;
        return null;
    }

    private static bool WriteKdeActive(bool active)
    {
        string value = active ? "variant:boolean:true" : "variant:boolean:false";
        return CallKde("org.freedesktop.DBus.Properties.Set", "string:" + KdeInterface, "string:active", value) != null;
    }

    /// <summary>Runs one session-bus call. Null when dbus-send is missing, times out, or KDE rejects it.</summary>
    private static string CallKde(string method, params string[] arguments)
    {
        try
        {
            ProcessStartInfo start = new("dbus-send")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add("--session");
            start.ArgumentList.Add("--print-reply");
            start.ArgumentList.Add("--dest=" + KdeDestination);
            start.ArgumentList.Add(KdePath);
            start.ArgumentList.Add(method);
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);

            using Process process = Process.Start(start);
            if (process == null)
                return null;

            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(2000))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                return null;
            }

            if (process.ExitCode != 0)
            {
                Console.WriteLine($"[DesktopKeyboard] {method} failed: {error.Result.Trim()}");
                return null;
            }

            return output.Result;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                       or FileNotFoundException)
        {
            Console.WriteLine($"[DesktopKeyboard] {method} failed: {ex.Message}");
            return null;
        }
    }
}
