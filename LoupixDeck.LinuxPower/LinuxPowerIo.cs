using System.Diagnostics;

namespace LoupixDeck.LinuxPower;

public sealed class LinuxPowerIo : IPowerIo
{
    public bool HasTool(string file) => !string.IsNullOrEmpty(Find(file));

    public string Capture(string file, string arguments)
    {
        var path = Find(file);
        if (path == null)
            return "";
        using var process = Process.Start(new ProcessStartInfo(path, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        });
        if (process == null)
            return "";
        var text = process.StandardOutput.ReadToEnd();
        process.WaitForExit(3000);
        return text;
    }

    public IDisposable? Hold(string file, string arguments)
    {
        var path = Find(file);
        if (path == null)
            return null;
        var process = Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = false });
        return process == null ? null : new Held(process);
    }

    public Task<int> Start(string file, string arguments)
    {
        var path = Find(file);
        if (path == null)
            return Task.FromResult(127);
        var process = Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = false });
        return Task.FromResult(process == null ? 127 : 0);
    }

    public bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    public string Read(string path) => File.Exists(path) ? File.ReadAllText(path) : "";
    public void Write(string path, string text) => File.WriteAllText(path, text);

    public IEnumerable<string> Directories(string path) =>
        Directory.Exists(path) ? Directory.GetDirectories(path) : [];

    private static string? Find(string file)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, file);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private sealed class Held : IDisposable
    {
        private readonly Process _process;

        public Held(Process process) => _process = process;

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                    _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            _process.Dispose();
        }
    }
}
