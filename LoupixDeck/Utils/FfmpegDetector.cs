using System.Diagnostics;

namespace LoupixDeck.Utils;

/// <summary>
/// Finds the <c>ffmpeg</c> binary the video features use. ffmpeg is not bundled with the app
/// (issue #120); it is looked up, in this order, at the path set by hand in the settings, in
/// <see cref="InstallDirectory"/> (where the in-app download puts it, issue #737), and on PATH.
/// The result is cached; <see cref="Refresh"/> looks again, so an ffmpeg installed while the app
/// runs is picked up without a restart.
/// </summary>
public static class FfmpegDetector
{
    /// <summary><c>ui-settings.json</c> key of an ffmpeg executable chosen by hand. Optional.</summary>
    public const string CustomPathKey = "FfmpegPath";

    private static readonly Lock Gate = new();
    private static bool _probed;
    private static string _ffmpegPath;

    /// <summary>Folder in the LoupixDeck data folder that holds a downloaded ffmpeg build.</summary>
    public static string InstallDirectory => Path.Combine(FileDialogHelper.GetConfigDir(), "ffmpeg");

    /// <summary>True when an ffmpeg was found and <c>ffmpeg -version</c> exits cleanly.</summary>
    public static bool IsAvailable()
    {
        return ResolvedPath != null;
    }

    /// <summary>The ffmpeg executable that answered the probe, or null when none did.</summary>
    public static string ResolvedPath
    {
        get
        {
            lock (Gate)
            {
                if (!_probed)
                {
                    _ffmpegPath = Probe();
                    _probed = true;
                }

                return _ffmpegPath;
            }
        }
    }

    /// <summary>What to start as ffmpeg. Falls back to the bare name, so a call fails as it did before.</summary>
    public static string FfmpegPath => ResolvedPath ?? "ffmpeg";

    /// <summary>
    /// What to start as ffprobe: the one next to the resolved ffmpeg (a download ships both), else
    /// the first one on PATH, else the bare name.
    /// </summary>
    public static string FfprobePath
    {
        get
        {
            string ffmpeg = ResolvedPath;
            if (ffmpeg != null && Path.IsPathRooted(ffmpeg))
            {
                string sibling = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? string.Empty, ExecutableName("ffprobe"));
                if (File.Exists(sibling)) return sibling;
            }

            return SearchDirectories()
                       .Select(dir => Path.Combine(dir, ExecutableName("ffprobe")))
                       .FirstOrDefault(File.Exists)
                   ?? "ffprobe";
        }
    }

    /// <summary>Drops the cached result and looks for ffmpeg again. Blocks while it probes.</summary>
    public static bool Refresh()
    {
        lock (Gate)
        {
            _probed = false;
        }

        return IsAvailable();
    }

    /// <summary>The file name of a tool on this platform (<c>.exe</c> on Windows).</summary>
    public static string ExecutableName(string tool)
    {
        return OperatingSystem.IsWindows() ? tool + ".exe" : tool;
    }

    private static string Probe()
    {
        foreach (string candidate in Candidates().Distinct(PathComparer))
        {
            if (File.Exists(candidate) && Runs(candidate))
            {
                return candidate;
            }
        }

        // Last resort: let the OS resolve the bare name, as the app always did.
        return Runs("ffmpeg") ? "ffmpeg" : null;
    }

    private static IEnumerable<string> Candidates()
    {
        string custom = UiSettingsStore.GetString(CustomPathKey);
        if (!string.IsNullOrWhiteSpace(custom))
        {
            custom = custom.Trim().Trim('"');
            // A folder is accepted too: the user may point at the bin folder of a build.
            yield return Directory.Exists(custom) ? Path.Combine(custom, ExecutableName("ffmpeg")) : custom;
        }

        yield return Path.Combine(InstallDirectory, ExecutableName("ffmpeg"));

        foreach (string dir in SearchDirectories())
        {
            yield return Path.Combine(dir, ExecutableName("ffmpeg"));
        }
    }

    /// <summary>
    /// PATH of this process, plus the places a fresh install lands that this process cannot see
    /// yet: on Windows the user and machine PATH as stored now (a winget install changes them
    /// after the app started) and the winget links folder; on macOS the Homebrew folders, which
    /// an app started from Finder does not have on PATH.
    /// </summary>
    private static IEnumerable<string> SearchDirectories()
    {
        List<string> paths = [Environment.GetEnvironmentVariable("PATH")];
        if (OperatingSystem.IsWindows())
        {
            paths.Add(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User));
            paths.Add(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine));
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
            {
                paths.Add(Path.Combine(localAppData, "Microsoft", "WinGet", "Links"));
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            paths.Add("/opt/homebrew/bin");
            paths.Add("/usr/local/bin");
        }

        return paths
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .SelectMany(static p => p.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(static p => Environment.ExpandEnvironmentVariables(p.Trim('"')))
            .Where(static p => Path.IsPathRooted(p))
            .Distinct(PathComparer);
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static bool Runs(string fileName)
    {
        try
        {
            using Process process = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = "-version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (process == null) return false;

            // Drain both pipes so a chatty build cannot block on a full buffer.
            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(3000))
            {
                try { process.Kill(true); } catch { /* best effort */ }
                return false;
            }

            return process.ExitCode == 0;
        }
        catch
        {
            // Not there, not executable, or launching it failed.
            return false;
        }
    }
}
