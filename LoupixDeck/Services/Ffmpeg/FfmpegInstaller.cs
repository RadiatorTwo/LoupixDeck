using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using LoupixDeck.Localization;
using LoupixDeck.Services.Updates;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Ffmpeg;

/// <summary>How an install attempt ended.</summary>
public enum FfmpegInstallOutcome
{
    /// <summary>ffmpeg is installed and was found.</summary>
    Installed,

    /// <summary>The user closed the password prompt.</summary>
    Cancelled,

    /// <summary>Nothing worked; the reason is in the log.</summary>
    Failed,

    /// <summary>No way to install it here; the download page was opened instead.</summary>
    OpenedInstructions,
}

/// <summary>
/// Installs ffmpeg when the user asks for it (issue #737). LoupixDeck does not ship ffmpeg; this
/// only starts an install the user requested. It tries the system's package manager first
/// (winget, Homebrew, or apt/dnf/pacman/zypper through pkexec), and on Windows and Linux falls back
/// to an LGPL static build from BtbN/FFmpeg-Builds, unpacked into
/// <see cref="FfmpegDetector.InstallDirectory"/>. The fallback also covers read-only systems such as
/// SteamOS and a Flatpak, where no package can be installed.
/// </summary>
public static class FfmpegInstaller
{
    private const string BuildsApiUrl = "https://api.github.com/repos/BtbN/FFmpeg-Builds/releases/latest";

    /// <summary>Opened on macOS without Homebrew.</summary>
    public const string InstructionsUrl = "https://ffmpeg.org/download.html";

    /// <summary>pkexec exit code when the user dismissed the authentication dialog.</summary>
    private const int PkexecDismissed = 126;

    private const string LogPrefix = "[FfmpegInstall]";

    public static async Task<FfmpegInstallOutcome> InstallAsync(IProgress<string> status, CancellationToken cancellationToken)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (await TryWingetAsync(status, cancellationToken))
                {
                    return FfmpegInstallOutcome.Installed;
                }
            }
            else if (OperatingSystem.IsMacOS())
            {
                // No static build for macOS in the LGPL set we use, so Homebrew is the only route.
                return await InstallWithHomebrewAsync(status, cancellationToken);
            }
            else if (OperatingSystem.IsLinux())
            {
                FfmpegInstallOutcome? outcome = await TryLinuxPackageManagerAsync(status, cancellationToken);
                if (outcome is not null)
                {
                    return outcome.Value;
                }
            }

            return await DownloadStaticBuildAsync(status, cancellationToken)
                ? FfmpegInstallOutcome.Installed
                : FfmpegInstallOutcome.Failed;
        }
        catch (OperationCanceledException)
        {
            return FfmpegInstallOutcome.Cancelled;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{LogPrefix} failed: {ex.Message}");
            return FfmpegInstallOutcome.Failed;
        }
    }

    private static async Task<bool> TryWingetAsync(IProgress<string> status, CancellationToken cancellationToken)
    {
        status?.Report(Loc.Tr("Ffmpeg_StatusInstallingWith", "winget"));
        int exitCode = await RunAsync("winget",
            ["install", "--id", "Gyan.FFmpeg", "--exact", "--silent", "--disable-interactivity",
             "--accept-source-agreements", "--accept-package-agreements"],
            cancellationToken);

        // winget also exits non-zero for "already installed"; whether ffmpeg is there now is what counts.
        if (exitCode == -1)
        {
            return false;
        }

        return FfmpegDetector.Refresh();
    }

    private static async Task<FfmpegInstallOutcome> InstallWithHomebrewAsync(IProgress<string> status,
        CancellationToken cancellationToken)
    {
        string brew = new[] { "/opt/homebrew/bin/brew", "/usr/local/bin/brew" }.FirstOrDefault(File.Exists);
        if (brew is null)
        {
            DetachedProcess.OpenUrl(InstructionsUrl);
            return FfmpegInstallOutcome.OpenedInstructions;
        }

        status?.Report(Loc.Tr("Ffmpeg_StatusInstallingWith", "Homebrew"));
        await RunAsync(brew, ["install", "ffmpeg"], cancellationToken);
        return FfmpegDetector.Refresh() ? FfmpegInstallOutcome.Installed : FfmpegInstallOutcome.Failed;
    }

    /// <summary>
    /// Installs the distribution package through pkexec. Null means "not possible here, or it did
    /// not work": the caller then downloads a static build.
    /// </summary>
    private static async Task<FfmpegInstallOutcome?> TryLinuxPackageManagerAsync(IProgress<string> status,
        CancellationToken cancellationToken)
    {
        if (IsReadOnlyLinux())
        {
            Console.WriteLine($"{LogPrefix} read-only system, skipping the package manager.");
            return null;
        }

        string pkexec = FindOnPath("pkexec");
        if (pkexec is null)
        {
            return null;
        }

        (string tool, string[] args)? command = FindOnPath("apt-get") is { } apt
            ? (apt, ["install", "-y", "ffmpeg"])
            : FindOnPath("dnf") is { } dnf
                ? (dnf, ["install", "-y", "ffmpeg"])
                : FindOnPath("pacman") is { } pacman
                    ? (pacman, ["-S", "--noconfirm", "--needed", "ffmpeg"])
                    : FindOnPath("zypper") is { } zypper
                        ? (zypper, ["--non-interactive", "install", "ffmpeg"])
                        : null;
        if (command is null)
        {
            return null;
        }

        status?.Report(Loc.Tr("Ffmpeg_StatusInstallingWith", Path.GetFileName(command.Value.tool)));

        // pkexec clears the environment; apt needs to be told not to ask questions.
        List<string> arguments = Path.GetFileName(command.Value.tool) == "apt-get"
            ? ["env", "DEBIAN_FRONTEND=noninteractive", command.Value.tool]
            : [command.Value.tool];
        arguments.AddRange(command.Value.args);

        int exitCode = await RunAsync(pkexec, arguments, cancellationToken);
        if (exitCode == PkexecDismissed)
        {
            return FfmpegInstallOutcome.Cancelled;
        }

        return FfmpegDetector.Refresh() ? FfmpegInstallOutcome.Installed : null;
    }

    /// <summary>SteamOS, a Flatpak sandbox or an ostree system: packages cannot be installed the usual way.</summary>
    private static bool IsReadOnlyLinux()
    {
        if (File.Exists("/.flatpak-info") || File.Exists("/run/ostree-booted"))
        {
            return true;
        }

        try
        {
            return File.Exists("/etc/os-release")
                   && File.ReadLines("/etc/os-release").Any(static line => line.Trim() is "ID=steamos" or "ID=\"steamos\"");
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> DownloadStaticBuildAsync(IProgress<string> status, CancellationToken cancellationToken)
    {
        string platform = (OperatingSystem.IsWindows(), RuntimeInformation.OSArchitecture) switch
        {
            (true, Architecture.X64) => "win64",
            (true, Architecture.Arm64) => "winarm64",
            (false, Architecture.X64) when OperatingSystem.IsLinux() => "linux64",
            (false, Architecture.Arm64) when OperatingSystem.IsLinux() => "linuxarm64",
            _ => null,
        };
        if (platform is null)
        {
            Console.WriteLine($"{LogPrefix} no static build for {RuntimeInformation.OSArchitecture}.");
            return false;
        }

        status?.Report(Loc.Tr("Ffmpeg_StatusLookingForBuild"));
        string json = await FileDownloader.DownloadStringAsync(BuildsApiUrl, cancellationToken);
        (string name, string url, string sha256)? asset = PickAsset(json, platform);
        if (asset is null)
        {
            Console.WriteLine($"{LogPrefix} no {platform} LGPL build in the latest release.");
            return false;
        }

        string workDir = Path.Combine(Path.GetTempPath(), "loupixdeck-ffmpeg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            string archive = Path.Combine(workDir, asset.Value.name);
            Console.WriteLine($"{LogPrefix} downloading {asset.Value.url}");
            Progress<double> progress = new(fraction =>
                status?.Report(Loc.Tr("Ffmpeg_StatusDownloading", (int)(fraction * 100))));
            await FileDownloader.DownloadAsync(asset.Value.url, archive, progress, cancellationToken);

            if (asset.Value.sha256 is { } expected)
            {
                string actual = await FileDownloader.ComputeSha256Async(archive, cancellationToken);
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"{LogPrefix} checksum mismatch for {asset.Value.name}.");
                    return false;
                }
            }

            status?.Report(Loc.Tr("Ffmpeg_StatusUnpacking"));
            string extracted = Path.Combine(workDir, "x");
            Directory.CreateDirectory(extracted);
            if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                await Task.Run(() => ZipFile.ExtractToDirectory(archive, extracted), cancellationToken);
            }
            else if (await RunAsync("tar", ["-xJf", archive, "-C", extracted], cancellationToken) != 0)
            {
                Console.WriteLine($"{LogPrefix} tar could not unpack {asset.Value.name}.");
                return false;
            }

            string ffmpeg = Directory
                .EnumerateFiles(extracted, FfmpegDetector.ExecutableName("ffmpeg"), SearchOption.AllDirectories)
                .FirstOrDefault();
            if (ffmpeg is null)
            {
                Console.WriteLine($"{LogPrefix} the archive holds no ffmpeg executable.");
                return false;
            }

            Install(ffmpeg, extracted);
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch { /* temp folder, best effort */ }
        }

        return FfmpegDetector.Refresh();
    }

    /// <summary>
    /// The newest release-branch build (ffmpeg-n&lt;ver&gt;-latest-&lt;platform&gt;-lgpl-&lt;ver&gt;), else the
    /// master build. Only the static LGPL builds: the shared ones need their DLLs next to them, and
    /// the GPL ones are not what we want to point users at.
    /// </summary>
    private static (string name, string url, string sha256)? PickAsset(string json, string platform)
    {
        string extension = platform.StartsWith("win", StringComparison.Ordinal) ? ".zip" : ".tar.xz";
        Regex release = new($@"^ffmpeg-n(?<v>\d+(\.\d+)*)-latest-{platform}-lgpl-\k<v>{Regex.Escape(extension)}$");
        string master = $"ffmpeg-master-latest-{platform}-lgpl{extension}";

        using JsonDocument document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        (string name, string url, string sha256)? best = null;
        Version bestVersion = null;
        (string name, string url, string sha256)? fallback = null;
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            string name = asset.TryGetProperty("name", out JsonElement n) ? n.GetString() : null;
            string url = asset.TryGetProperty("browser_download_url", out JsonElement u) ? u.GetString() : null;
            if (name is null || url is null)
            {
                continue;
            }

            string digest = asset.TryGetProperty("digest", out JsonElement d) && d.ValueKind == JsonValueKind.String
                ? d.GetString()
                : null;
            string sha256 = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? digest["sha256:".Length..]
                : null;

            Match match = release.Match(name);
            if (match.Success && Version.TryParse(PadVersion(match.Groups["v"].Value), out Version version)
                              && (bestVersion is null || version > bestVersion))
            {
                best = (name, url, sha256);
                bestVersion = version;
            }
            else if (name == master)
            {
                fallback = (name, url, sha256);
            }
        }

        return best ?? fallback;
    }

    private static string PadVersion(string version)
    {
        return version.Contains('.') ? version : version + ".0";
    }

    /// <summary>
    /// Replaces <see cref="FfmpegDetector.InstallDirectory"/> with the build's programs. Staged in a
    /// sibling folder first, so a failed copy never leaves half a build behind.
    /// </summary>
    private static void Install(string ffmpeg, string extractedRoot)
    {
        string target = FfmpegDetector.InstallDirectory;
        string staging = target + ".new";
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, true);
        }

        Directory.CreateDirectory(staging);

        string binDir = Path.GetDirectoryName(ffmpeg) ?? extractedRoot;
        foreach (string tool in new[] { "ffmpeg", "ffprobe" })
        {
            string source = Path.Combine(binDir, FfmpegDetector.ExecutableName(tool));
            if (!File.Exists(source))
            {
                continue;
            }

            string destination = Path.Combine(staging, FfmpegDetector.ExecutableName(tool));
            File.Copy(source, destination);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(destination,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }

        // The build's licence travels with it.
        string license = Directory.EnumerateFiles(extractedRoot, "LICENSE*", SearchOption.AllDirectories).FirstOrDefault();
        if (license is not null)
        {
            File.Copy(license, Path.Combine(staging, Path.GetFileName(license)));
        }

        if (Directory.Exists(target))
        {
            Directory.Delete(target, true);
        }

        Directory.Move(staging, target);
        Console.WriteLine($"{LogPrefix} installed into {target}");
    }

    private static string FindOnPath(string tool)
    {
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, tool))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Runs a tool to its end and logs its output. -1 when it could not be started.</summary>
    private static async Task<int> RunAsync(string fileName, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{LogPrefix} could not start {fileName}: {ex.Message}");
            return -1;
        }

        if (process is null)
        {
            return -1;
        }

        using (process)
        {
            process.OutputDataReceived += static (_, e) => { if (e.Data is not null) Console.WriteLine($"{LogPrefix} {e.Data}"); };
            process.ErrorDataReceived += static (_, e) => { if (e.Data is not null) Console.WriteLine($"{LogPrefix} {e.Data}"); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { /* already gone */ }
                throw;
            }

            Console.WriteLine($"{LogPrefix} {Path.GetFileName(fileName)} exited with {process.ExitCode}");
            return process.ExitCode;
        }
    }
}
