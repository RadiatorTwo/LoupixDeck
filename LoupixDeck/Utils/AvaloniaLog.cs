using Avalonia;
using Avalonia.Logging;

namespace LoupixDeck.Utils;

/// <summary>
/// Writes what Avalonia reports about rendering and the platform to the console, which a release
/// build redirects to the startup log. Avalonia's own trace output only reaches a debugger, so a
/// window that stayed empty used to leave no hint at all (issue #822).
/// </summary>
internal static class AvaloniaLog
{
    // A failing render loop reports the same exception every frame, for as long as the app runs.
    // Every message is written once, and the number of different ones is limited.
    private const int MaxMessages = 200;

    private static readonly Lock Gate = new();
    private static readonly HashSet<string> Written = [];

    internal static AppBuilder LogToConsole(this AppBuilder builder) =>
        builder.LogToDelegate(Write, static area => area switch
        {
            // Warnings here are about single controls and are common in a healthy app.
            LogArea.Property or LogArea.Binding or LogArea.Layout or LogArea.Control => LogEventLevel.Error,
            _ => LogEventLevel.Warning
        });

    private static void Write(string message)
    {
        lock (Gate)
        {
            if (Written.Count >= MaxMessages || !Written.Add(message))
                return;

            Console.WriteLine($"[Avalonia] {DateTime.Now:HH:mm:ss} {message}");
            if (Written.Count == MaxMessages)
                Console.WriteLine("[Avalonia] Too many different messages, no more are written.");
        }
    }
}