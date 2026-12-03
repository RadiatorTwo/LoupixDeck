using System.Runtime.Versioning;
using LoupixDeck.Services.AppActivation;
using Tmds.DBus;

namespace LoupixDeck.KWinActivate.Tests;

/// <summary>
/// The activate script is loaded and run through three bus calls. These tests lock that
/// order and the Plasma 5 path. They do not need Plasma.
/// </summary>
[SupportedOSPlatform("linux")]
public class KWinActivateSequenceTests
{
    [Fact]
    public async Task Plasma6_RunsTheScriptUnderScripting()
    {
        RecordingBus bus = new(id: 4);

        await KWinWindowActivator.RunLoadedAsync(bus, "/run/activate.js", CancellationToken.None);

        Assert.Equal(
            ["unload loupixdeck-activate", "load /run/activate.js loupixdeck-activate", "run /Scripting/Script4"],
            bus.Calls);
    }

    [Fact]
    public async Task Plasma5_FallsBackWhenTheScriptingPathIsMissing()
    {
        RecordingBus bus = new(id: 4);
        bus.FailPaths.Add("/Scripting/Script4");

        await KWinWindowActivator.RunLoadedAsync(bus, "/run/activate.js", CancellationToken.None);

        Assert.Equal(
            ["unload loupixdeck-activate", "load /run/activate.js loupixdeck-activate",
                "run /Scripting/Script4", "run /4"],
            bus.Calls);
    }

    [Fact]
    public async Task ARejectedScript_DoesNotRun()
    {
        RecordingBus bus = new(id: -1);

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => KWinWindowActivator.RunLoadedAsync(bus, "/run/activate.js", CancellationToken.None));

        Assert.Contains("-1", ex.Message);
        Assert.DoesNotContain(bus.Calls, call => call.StartsWith("run ", StringComparison.Ordinal));
    }

    private sealed class RecordingBus : IKwinActivateTransport
    {
        private readonly int _id;

        public RecordingBus(int id) => _id = id;

        public List<string> Calls { get; } = [];

        public HashSet<string> FailPaths { get; } = [];

        public Task UnloadAsync(string pluginName, CancellationToken cancellationToken)
        {
            Calls.Add($"unload {pluginName}");
            return Task.CompletedTask;
        }

        public Task<int> LoadAsync(string filePath, string pluginName, CancellationToken cancellationToken)
        {
            Calls.Add($"load {filePath} {pluginName}");
            return Task.FromResult(_id);
        }

        public Task RunAsync(string objectPath, CancellationToken cancellationToken)
        {
            Calls.Add($"run {objectPath}");
            if (FailPaths.Contains(objectPath))
                throw new DBusException("org.freedesktop.DBus.Error.UnknownObject", "No such object path");
            return Task.CompletedTask;
        }
    }
}
