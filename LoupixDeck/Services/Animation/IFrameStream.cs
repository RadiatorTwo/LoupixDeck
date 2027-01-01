namespace LoupixDeck.Services.Animation;

/// <summary>
/// A source of full-panel BGRA frames that plays behind the keys of a page. The consumer asks for the
/// freshest frame on every tick and decides itself whether it has to go out.
/// </summary>
public interface IFrameStream : IDisposable
{
    /// <summary>Cancelled when the stream is disposed; null before <see cref="Start"/> and afterwards.</summary>
    CancellationToken? Token { get; }

    /// <summary>Starts producing frames. Returns false, having started nothing, when that is not possible.</summary>
    bool Start();

    /// <summary>
    /// The newest frame. It has to go back through <see cref="Release"/>. Without one
    /// (<see cref="VideoFrame.HasFrame"/> is false) the stream is not ready or was stopped;
    /// <see cref="VideoFrame.Ended"/> says that no more will come.
    /// </summary>
    Task<VideoFrame> ReadFreshestAsync(CancellationToken token);

    /// <summary>Hands a frame back once the consumer is done with its pixels.</summary>
    void Release(in VideoFrame frame);
}
