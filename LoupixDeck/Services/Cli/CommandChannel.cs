using Avalonia.Threading;
using LoupixDeck.Models;
using LoupixDeck.Services.Commands;
using Microsoft.Extensions.DependencyInjection;

namespace LoupixDeck.Services.Cli;

/// <summary>
/// Answers one request of the CLI channel: finds the verb or command it names, runs it on the
/// UI thread and returns the text the client prints. An answer that starts with <c>ERROR:</c>
/// means nothing was run.
/// </summary>
internal static class CommandChannel
{
    /// <summary>How long a request may take before the client is told so. Far more than any verb needs.</summary>
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(30);

    public static string Dispatch(string raw)
    {
        // A connection that sends nothing is another start asking whether the app runs.
        if (string.IsNullOrWhiteSpace(raw))
            return "ERROR: empty command";

        Console.WriteLine($"[CLI] received: {raw}");
        try
        {
            CliRequest request = CliRequest.Parse(raw);

            // The root container is made on the UI thread once Avalonia runs. Before that there is
            // no dispatcher to hand the request to, and nothing to shut down either.
            if (Program.RootServices is not { } root)
            {
                if (CliVerbs.TryFind(request.Args, out CliVerb early, out _) && early.Name == "quit")
                    Environment.Exit(0);

                return "ERROR: app not ready yet";
            }

            Task<string> answer = Dispatcher.UIThread.InvokeAsync(() => Run(root, request));
            return answer.Wait(AnswerTimeout) ? answer.Result : "ERROR: LoupixDeck did not answer in time";
        }
        catch (Exception ex)
        {
            Exception cause = ex is AggregateException { InnerException: { } inner } ? inner : ex;
            if (cause is not CliException)
                Console.WriteLine($"[CLI] request failed: {cause}");

            return $"ERROR: {cause.Message}";
        }
    }

    private static Task<string> Run(IServiceProvider root, CliRequest request)
    {
        IDeviceHostRegistry devices = root.GetRequiredService<IDeviceHostRegistry>();
        DeviceHost host = devices.Primary;
        if (request.Device != null)
        {
            // "--device <serialOrSlug> <command…>" routes the command to that device's own
            // services (issue #116 phase 3b); without it the main device is the target.
            host = FindDevice(devices, request.Device) ?? throw new CliException($"no device matching '{request.Device}'");
            Console.WriteLine($"[CLI] routed to device {host.Device.ScopeKey}");
        }

        if (CliVerbs.TryFind(request.Args, out CliVerb verb, out IReadOnlyList<string> rest))
        {
            if (verb.NeedsDevice && host == null)
                throw new CliException("no deck is running");

            return verb.Run(new CliCall(host, rest, request.Json));
        }

        // Anything else is a command in the command syntax, such as System.ObsStartRecord.
        CliCall call = new(host, request.Args, request.Json);
        return CliVerbs.Execute(call, ReadCommands(call, request.Text));
    }

    /// <summary>
    /// Reads a chain of commands in the command syntax and refuses one the app does not know.
    /// A button hands such text to the shell, which is what a button is for; from a terminal it
    /// is a mistyped word, and running it as a program would be the last thing its author meant.
    /// </summary>
    private static CommandBinding ReadCommands(CliCall call, string text)
    {
        ICommandRegistry registry = call.Service<ICommandRegistry>();
        CommandBinding commands = CommandBinding.FromLegacy(text);
        foreach (CommandCall command in commands)
        {
            if (registry.Contains(command.Name))
                continue;

            if (registry.GetMissingPluginOwner(command.Name) is { } owner)
                throw new CliException($"'{command.Name}' belongs to the plugin '{owner.PluginId}', which is not installed or not enabled");

            string known = registry.GetAll().Select(static c => c.CommandName)
                .FirstOrDefault(name => string.Equals(name, command.Name, StringComparison.OrdinalIgnoreCase));
            throw new CliException(known == null
                ? $"unknown command '{command.Name}'"
                : $"unknown command '{command.Name}'. Did you mean '{known}'?");
        }

        return commands;
    }

    /// <summary>A running deck by id, serial or model, or by the name it is shown with.</summary>
    /// <summary>A deck by its id, serial number or model, then by the name the user gave it, then by the name of its model.</summary>
    private static DeviceHost FindDevice(IDeviceHostRegistry devices, string selector)
    {
        string name = selector.Trim();
        return devices.Find(name)
               ?? devices.Hosts.FirstOrDefault(h => string.Equals(h.Device.OwnName, name, StringComparison.OrdinalIgnoreCase))
               ?? devices.Hosts.FirstOrDefault(h => string.Equals(h.Device.Info.Name, name, StringComparison.OrdinalIgnoreCase));
    }
}
