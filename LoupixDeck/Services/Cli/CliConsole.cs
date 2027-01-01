#if WINDOWS
using System.Runtime.InteropServices;
#endif

namespace LoupixDeck.Services.Cli;

/// <summary>
/// Writes the answer to a command where the person who typed it sees it.
/// </summary>
/// <remarks>
/// On Linux and macOS that is simply standard output. On Windows the executable is a GUI
/// program and has no console of its own: output that is redirected to a pipe or a file
/// arrives there, and otherwise the terminal the command was typed in is borrowed. That
/// terminal does not wait for a GUI program, so the answer appears after its next prompt;
/// a script that reads the output or the exit code waits as usual.
/// </remarks>
internal static partial class CliConsole
{
    private static bool _prepared;

    public static void WriteLine(string text)
    {
        Prepare();
        Console.Out.WriteLine(text);
        Console.Out.Flush();
    }

    private static void Prepare()
    {
        if (_prepared)
            return;

        _prepared = true;
#if WINDOWS
        // This file's Windows part only compiles with WINDOWS; the analyzer needs the guard spelled out.
        if (!OperatingSystem.IsWindows())
            return;

        nint output = GetStdHandle(StandardOutput);
        if (output != 0 && output != -1)
            return;

        if (!AttachConsole(AttachParentProcess))
            return;

        try
        {
            StreamWriter writer = new(Console.OpenStandardOutput(), Console.OutputEncoding) { AutoFlush = true };
            Console.SetOut(writer);
            Console.SetError(writer);

            // The prompt is already back on the line the cursor is on.
            writer.WriteLine();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No console after all: the answer is lost, the exit code still tells.
        }
#endif
    }

#if WINDOWS
    private const int StandardOutput = -11;
    private const int AttachParentProcess = -1;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int nStdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int dwProcessId);
#endif
}
