// New code for LoupixDeck (MIT).
// The plugin host in loupedeckapp (plugin_host.py, plugin_port.py, dotnet/PluginApi) remains GPL-3 and is not included here.

using System.Diagnostics;

namespace Loupedeck.LinuxHost;

/// <summary>
/// Opens a file or address with the system opener. A converted plugin calls this
/// instead of <see cref="Process.Start(string)"/>, which would launch the program directly.
/// </summary>
public static class ProcessShim
{
    public static Process Start(string fileName) => Open(fileName, "");

    public static Process Start(string fileName, string arguments) => Open(fileName, arguments);

    private static Process Open(string fileName, string arguments)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return null!;

        string program;
        string args;
        if (OperatingSystem.IsLinux())
        {
            program = "xdg-open";
            args = Quote(fileName);
        }
        else if (OperatingSystem.IsMacOS())
        {
            program = "open";
            args = Quote(fileName);
        }
        else
        {
            program = "cmd";
            args = "/c start \"\" " + Quote(fileName);
        }

        if (!string.IsNullOrEmpty(arguments))
            args += " " + arguments;

        return Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = false })!;
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
}
