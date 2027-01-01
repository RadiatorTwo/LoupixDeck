using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Models;
using LoupixDeck.Services;
using LoupixDeck.Services.Animation;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.WallpaperProviderTests;

/// <summary>A remote deck with two pages and the plugins given, for what plays on a device.</summary>
internal sealed class Playback : IDisposable
{
    private readonly Workspace _workspace = new();

    public Playback(bool layered, params PluginSdk.IWallpaperProvider[] providers) : this(layered, out _, providers)
    {
    }

    public Playback(bool layered, out PluginsOnly plugins, params PluginSdk.IWallpaperProvider[] providers)
    {
        Profile profile = new();
        profile.Workspaces.Add(_workspace);
        Config.Profiles.Add(profile);
        Config.ActiveProfileId = profile.Id;
        Config.ActiveWorkspaceId = _workspace.Id;
        for (int i = 0; i < 2; i++)
            _workspace.TouchButtonPages.Add(new TouchButtonPage(12) { Geometry = RemoteDeckShape.Default.Geometry });
        _workspace.CurrentTouchPageIndex = 0;

        Registry = PluginsOnly.Registry(out plugins, providers);
        Resolver = new WallpaperPlaybackResolver(Registry, Scheduler, static () => false);
        Device = new RemoteDeckDevice(Link);
        Link.Connect(Client, null, layered);
        Screen(300, 600);
    }

    public LoupedeckConfig Config { get; } = new();
    public AnimationScheduler Scheduler { get; } = new();
    public WallpaperProviderRegistry Registry { get; }
    public WallpaperPlaybackResolver Resolver { get; }
    public RemoteDeckLink Link { get; } = new("id", RemoteDeckShape.Default);
    public RemoteDeckDevice Device { get; }
    public RemoteClient Client { get; } = new();

    public WallpaperSlot Slot(int page) => _workspace.TouchButtonPages[page].MainWallpaper;

    public void GoTo(int page) => _workspace.CurrentTouchPageIndex = page;

    public void Screen(int width, int height) =>
        Link.Receive(Client, new RemoteDeckMessage { Type = "screen", Width = width, Height = height });

    public static async Task Eventually(Func<bool> condition)
    {
        long start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            Assert.True(Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(5), "Not within five seconds.");
            await Task.Delay(10);
        }
    }

    public void Dispose() => Scheduler.Dispose();

    /// <summary>Confirms every frame, as a deck does once it has shown it.</summary>
    internal sealed class RemoteClient : IRemoteDeckSession
    {
        public ConcurrentQueue<byte[]> Frames { get; } = new();

        public void Send(RemoteDeckMessage message, SendLane lane = SendLane.Keys)
        {
        }

        public void SendBinary(byte[] message, SendLane lane = SendLane.Keys, Action sent = null)
        {
            if (message[0] == 3)
                Frames.Enqueue(message);
            if (sent != null)
                _ = Task.Run(sent);
        }
    }
}

/// <summary>A service that does nothing and answers with the given values or defaults.</summary>
public class Nothing : DispatchProxy
{
    private Dictionary<string, object> _answers;

    protected override object Invoke(MethodInfo targetMethod, object[] args) =>
        _answers.TryGetValue(targetMethod!.Name, out object answer) ? answer
        : targetMethod.ReturnType is { IsValueType: true } type && type != typeof(void) ? Activator.CreateInstance(type)
        : null;

    public static T But<T>(params (string Name, object Value)[] answers) where T : class
    {
        T proxy = Create<T, Nothing>();
        ((Nothing)(object)proxy)._answers = answers.ToDictionary(static a => a.Name, static a => a.Value);
        return proxy;
    }
}
