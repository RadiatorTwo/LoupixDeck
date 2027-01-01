using LoupixDeck.PluginSdk;

namespace LoupixDeck.WallpaperProviderTests;

/// <summary>A plugin renderer whose behaviour a test sets. Draws a plain picture per frame by default.</summary>
internal sealed class FakeRenderer : IFullDisplayRenderer
{
    public const int FrameBytes = Width * Height * 4;
    public const int Width = 4;
    public const int Height = 2;

    private int _rendered;
    private int _stopped;

    public int TargetFps { get; init; } = 30;
    public volatile bool Active = true;
    public bool IsActive => Active;

    public Action<FullDisplaySurface> Starting { get; init; } = static _ => { };

    /// <summary>Gets the number of the call, from 1, and the buffer. Null draws that number into every byte.</summary>
    public Func<int, byte[], FullDisplayFrameContext, FullDisplayFrameResult> Rendering { get; init; }

    public int Rendered => Volatile.Read(ref _rendered);
    public bool Stopped => Volatile.Read(ref _stopped) != 0;
    public List<int> Threads { get; } = [];
    public List<string> Calls { get; } = [];

    public void OnStart(FullDisplaySurface surface)
    {
        Log("start");
        Starting(surface);
    }

    public FullDisplayFrameResult RenderFrame(byte[] buffer, in FullDisplayFrameContext frame)
    {
        Log("render");
        int call = Interlocked.Increment(ref _rendered);
        if (Rendering != null)
            return Rendering(call, buffer, frame);

        buffer.AsSpan(0, FrameBytes).Fill((byte)call);
        return FullDisplayFrameResult.Frame(call);
    }

    public void OnStop()
    {
        Log("stop");
        Volatile.Write(ref _stopped, 1);
    }

    private void Log(string call)
    {
        lock (Calls)
        {
            Calls.Add(call);
            Threads.Add(Environment.CurrentManagedThreadId);
        }
    }
}
