using LoupixDeck.Controllers;
using LoupixDeck.Models;
using Microsoft.Extensions.DependencyInjection;

namespace LoupixDeck.Services.Cli;

/// <summary>A word the CLI understands, such as <c>nextpage</c>.</summary>
/// <param name="Group">The heading it is listed under in the help.</param>
/// <param name="Name">The word itself, lower case.</param>
/// <param name="Arguments">Its arguments as the help shows them, or empty.</param>
/// <param name="Summary">One line on what it does.</param>
/// <param name="Run">Does it and returns the answer. Runs on the UI thread.</param>
internal sealed record CliVerb(string Group, string Name, string Arguments, string Summary, Func<CliCall, Task<string>> Run)
{
    /// <summary>Other words for the same verb.</summary>
    public string[] Aliases { get; init; } = [];

    /// <summary>False for a verb that works without a deck, such as <c>quit</c>.</summary>
    public bool NeedsDevice { get; init; } = true;

    /// <summary>
    /// Set for a verb the executable answers itself, with or without a running app: its
    /// arguments and whether JSON is wanted. <see cref="Run"/> is then not used.
    /// </summary>
    public Func<IReadOnlyList<string>, bool, string> Local { get; init; }

    /// <summary>More than fits the one line, for the help of this verb alone.</summary>
    public string Details { get; init; }

    /// <summary>Writes <see cref="Details"/> when asked, for a verb whose help takes work to put together.</summary>
    public Func<string> Explain { get; init; }

    public string Usage => Arguments.Length == 0 ? Name : $"{Name} {Arguments}";
}

/// <summary>One verb being run: the deck it is for and its arguments.</summary>
internal sealed class CliCall(DeviceHost host, IReadOnlyList<string> args, bool json, IDeviceHostRegistry devices, bool deviceGiven)
{
    /// <summary>All running decks.</summary>
    public IDeviceHostRegistry Devices => devices;

    /// <summary>True when the request names its deck with <c>--device</c>.</summary>
    public bool DeviceGiven => deviceGiven;

    /// <summary>The folder the executable was called in, or null when the request does not say.</summary>
    public string WorkingDirectory { get; init; }

    /// <summary>A file the caller names, as a full path. A relative one is read from where the executable was called.</summary>
    public string FullPath(string path) =>
        Path.IsPathFullyQualified(path) ? path
        : WorkingDirectory != null ? Path.GetFullPath(path, WorkingDirectory)
        : throw new CliException($"give the full path of '{path}'");

    /// <summary>The deck the request is for. Only for a verb that needs one.</summary>
    public DeviceHost Host => host ?? throw new CliException("no deck is running");

    /// <summary>The arguments after the verb.</summary>
    public IReadOnlyList<string> Args => args;

    /// <summary>True when the answer is wanted as JSON.</summary>
    public bool Json => json;

    public IDeviceController Controller => Host.Controller;

    public LoupedeckConfig Config => Host.Controller.Config;

    public T Service<T>() => Host.Provider.GetRequiredService<T>();

    /// <summary>The arguments from <paramref name="from"/> on as one value: a name may hold spaces.</summary>
    public string Rest(int from = 0) => string.Join(' ', args.Skip(from));

    /// <summary>Refuses arguments a verb does not take.</summary>
    public void ExpectArguments(int most, string usage)
    {
        if (args.Count > most)
            throw new CliException($"too many arguments. Usage: {usage}");
    }
}
