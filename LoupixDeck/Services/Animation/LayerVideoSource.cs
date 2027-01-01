using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Services.Animation;

/// <summary>
/// Plays a clip behind the keys of a remote deck with layers. Unlike <see cref="WallpaperAnimationSource"/>
/// it has no keys to draw: the deck puts them on top itself.
/// </summary>
public sealed class LayerVideoSource : IAnimationSource, IDisposable
{
    private readonly Func<bool> _mayPlay;
    private readonly FullDisplayFrameWriter _writer;
    private readonly IFrameStream _stream;
    private double _opacity;
    private int _dirty = 1;
    private volatile bool _active;

    /// <param name="device">The deck.</param>
    /// <param name="createStream">Makes the frames for a width and a height, which are the deck's. The source owns them.</param>
    /// <param name="fps">Frames per second.</param>
    /// <param name="opacity">The dim, from 0 to 1.</param>
    /// <param name="mayPlay">Asked before every frame. While it is false, the last one stays.</param>
    public LayerVideoSource(RemoteDeckDevice device, Func<int, int, IFrameStream> createStream, int fps, double opacity,
        Func<bool> mayPlay)
    {
        _mayPlay = mayPlay;
        _opacity = opacity;
        TargetFps = WallpaperAnimationSource.ClampFps(fps);
        _writer = new FullDisplayFrameWriter(device, logPrefix: "[Wallpaper]", layer: FrameLayer.Background);
        _stream = createStream(_writer.FrameWidth, _writer.FrameHeight);
    }

    public int TargetFps { get; }

    /// <summary>False before the start and once the clip ended, because ffmpeg died.</summary>
    public bool IsActive => _active;

    public bool Start() => _active = _stream.Start();

    public void SetOpacity(double opacity)
    {
        Volatile.Write(ref _opacity, opacity);
        Volatile.Write(ref _dirty, 1);
    }

    public async Task RenderFrameAsync(AnimationRenderContext context)
    {
        if (!_active || !_mayPlay())
            return;

        VideoFrame frame = await _stream.ReadFreshestAsync(_stream.Token ?? context.CancellationToken).ConfigureAwait(false);
        if (frame.Ended)
        {
            _active = false;
            Console.WriteLine("[Wallpaper] frame stream ended, playback stopped.");
            return;
        }

        if (!frame.HasFrame)
            return;

        try
        {
            // The deck shows this frame already.
            if (frame.Repeat && Volatile.Read(ref _dirty) == 0)
                return;

            Volatile.Write(ref _dirty, 0);
            bool pushed = await _writer.PushAsync(frame.Buffer, context.CancellationToken,
                canvas => RemoteWallpaperRenderer.DrawDim(canvas, Volatile.Read(ref _opacity), _writer.FrameWidth, _writer.FrameHeight),
                _mayPlay).ConfigureAwait(false);
            if (!pushed)
                Volatile.Write(ref _dirty, 1);
        }
        finally
        {
            _stream.Release(frame);
        }
    }

    public void Dispose()
    {
        _active = false;
        _stream.Dispose();
        _writer.Dispose();
    }
}
