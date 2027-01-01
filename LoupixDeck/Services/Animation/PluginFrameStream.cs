using System.Diagnostics;
using LoupixDeck.PluginSdk;

namespace LoupixDeck.Services.Animation;

/// <summary>
/// The frames of a plugin's <see cref="IFullDisplayRenderer"/> as a wallpaper. Every call into the
/// plugin happens on a thread of its own, so a slow or blocked renderer holds up neither the device nor
/// the UI.
///
/// Reading is what drives it: a read returns the newest finished frame at once and asks for the next one,
/// which is drawn while the consumer sends the returned one to the device. Nobody reading means nothing is
/// drawn, which is how a paused wallpaper costs nothing. An unchanged picture comes back as
/// <see cref="VideoFrame.Repeat"/>, so the keys above it can still be redrawn.
/// </summary>
/// <param name="renderer">The plugin's renderer. It is started, asked and stopped here only.</param>
/// <param name="width">Width of a frame.</param>
/// <param name="height">Height of a frame.</param>
/// <param name="fps">The frame rate told to the plugin.</param>
/// <param name="firstFrame">Exactly one BGRA frame to show until the plugin has drawn, or null for black.</param>
public sealed class PluginFrameStream(IFullDisplayRenderer renderer, int width, int height, int fps, byte[] firstFrame)
    : IFrameStream
{
    private const int MaxFailuresInARow = 3;
    private static readonly TimeSpan MaxDelta = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(1);

    private readonly FullDisplaySurface _surface = new()
    {
        Width = width,
        Height = height,
        Stride = width * 4,
        PixelFormat = FullDisplayPixelFormat.Bgra8888
    };

    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wanted = new(0, 1);
    private readonly ManualResetEventSlim _stopped = new(true);

    // Three buffers: one is the newest finished frame, one may be held by the reader, which leaves one to
    // draw into. Which is which is guarded by the gate; the pixels are not.
    private readonly Lock _gate = new();
    private readonly byte[][] _buffers =
        [firstFrame ?? BlackFrame(width, height), new byte[width * height * 4], new byte[width * height * 4]];
    private int _latest;
    private int _reading = -1;
    private const long ProvisionalVersion = 1;
    private long _version = ProvisionalVersion;
    private long _readVersion;

    private volatile bool _ended;
    private volatile bool _disposed;

    public CancellationToken? Token => _disposed ? null : _stop.Token;

    /// <summary>Always true: the plugin starts on its own thread, and a failure there ends the stream.</summary>
    public bool Start()
    {
        _stopped.Reset();
        new Thread(Run) { IsBackground = true, Name = "Plugin wallpaper" }.Start();
        return true;
    }

    public Task<VideoFrame> ReadFreshestAsync(CancellationToken token) => Task.FromResult(Read(token));

    private VideoFrame Read(CancellationToken token)
    {
        if (_disposed || token.IsCancellationRequested)
            return default;
        // Ended is also set after Dispose, which may have come since the check above. That is no failure.
        if (_ended)
            return _disposed ? default : new VideoFrame(null, 0, ended: true);

        RequestNext();
        lock (_gate)
        {
            bool repeat = _version == _readVersion;
            _readVersion = _version;
            _reading = _latest;
            return new VideoFrame(_buffers[_latest], 0, ended: false, repeat: repeat, provisional: _version == ProvisionalVersion);
        }
    }

    /// <summary>Asks for one more frame, unless one is asked for already. Every read does that.</summary>
    public void RequestNext()
    {
        try
        {
            _wanted.Release();
        }
        catch (SemaphoreFullException)
        {
            // The plugin is still busy with the frame asked for before.
        }
    }

    public void Release(in VideoFrame frame)
    {
        lock (_gate)
            _reading = -1;
    }

    private void Run()
    {
        bool started = false;
        try
        {
            renderer.OnStart(_surface);
            started = true;
            Render();
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // The wallpaper was stopped.
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Wallpaper] the plugin could not draw: {ex.Message}");
        }
        finally
        {
            _ended = true;
            if (started)
                Stop();
            _stopped.Set();
        }
    }

    private void Stop()
    {
        try
        {
            renderer.OnStop();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Wallpaper] the plugin could not stop: {ex.Message}");
        }
    }

    /// <summary>Draws a frame whenever one is wanted. Returns only when the plugin failed too often.</summary>
    private void Render()
    {
        CancellationToken token = _stop.Token;
        long lastTick = Stopwatch.GetTimestamp();
        long? lastNumber = null;
        TimeSpan elapsed = TimeSpan.Zero;
        long count = 0;
        int failures = 0;

        while (true)
        {
            _wanted.Wait(token);
            token.ThrowIfCancellationRequested();

            long now = Stopwatch.GetTimestamp();
            TimeSpan delta = Stopwatch.GetElapsedTime(lastTick, now);
            lastTick = now;
            if (delta > MaxDelta)
                delta = MaxDelta;
            elapsed += delta;

            int target = FreeBuffer();
            FullDisplayFrameResult result;
            try
            {
                if (!renderer.IsActive)
                    continue;

                FullDisplayFrameContext context = new()
                {
                    FrameNumber = count++,
                    Elapsed = elapsed,
                    Delta = delta,
                    EffectiveFps = fps,
                    Surface = _surface,
                    CancellationToken = token
                };
                result = renderer.RenderFrame(_buffers[target], in context);
                failures = 0;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Console.WriteLine($"[Wallpaper] the plugin failed to draw a frame: {ex.Message}");
                if (++failures >= MaxFailuresInARow)
                    return;
                continue;
            }

            if (result.Drawn && result.FrameNumber != lastNumber)
            {
                lastNumber = result.FrameNumber;
                lock (_gate)
                {
                    _latest = target;
                    _version++;
                }
            }

            // The last frame stays until the wallpaper is stopped.
            if (result.IsFinal)
                token.WaitHandle.WaitOne();
        }
    }

    private int FreeBuffer()
    {
        lock (_gate)
        {
            int index = 0;
            while (index == _latest || index == _reading)
                index++;
            return index;
        }
    }

    private static byte[] BlackFrame(int width, int height)
    {
        byte[] frame = new byte[width * height * 4];
        for (int i = 3; i < frame.Length; i += 4)
            frame[i] = 255;
        return frame;
    }

    /// <summary>
    /// Stops the plugin and waits for it, but not forever: one that hangs in a frame is left behind and
    /// stopped by its own thread once it returns.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _stop.Cancel();
        if (!_stopped.Wait(StopTimeout))
            Console.WriteLine("[Wallpaper] the plugin is still drawing and was left behind.");
    }
}
