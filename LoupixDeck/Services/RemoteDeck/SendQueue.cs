using System.Net.WebSockets;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>What goes first when several messages wait. Each lane keeps its own order.</summary>
public enum SendLane
{
    /// <summary>Keys, dials and everything else that must not wait.</summary>
    Keys,

    /// <summary>Moving content.</summary>
    Frames,

    /// <summary>Pieces of wallpapers.</summary>
    Wallpapers
}

/// <param name="Data">The message.</param>
/// <param name="Type">Text or binary.</param>
/// <param name="Sent">Called once the message was handed to the connection, or null.</param>
public sealed record Outgoing(byte[] Data, WebSocketMessageType Type, Action Sent);

/// <summary>The messages of one connection that wait to be sent, for a single reader.</summary>
public sealed class SendQueue
{
    private readonly Lock _gate = new();
    private readonly Queue<Outgoing>[] _lanes = [.. Enum.GetValues<SendLane>().Select(static _ => new Queue<Outgoing>())];
    private readonly SemaphoreSlim _available = new(0);
    private bool _completed;

    public void Add(Outgoing message, SendLane lane)
    {
        lock (_gate)
        {
            if (_completed)
                return;
            _lanes[(int)lane].Enqueue(message);
        }

        _available.Release();
    }

    /// <summary>Takes no more messages. Of those that wait, only the first lane is still sent.</summary>
    public void Complete()
    {
        lock (_gate)
        {
            if (_completed)
                return;
            _completed = true;
        }

        _available.Release();
    }

    /// <summary>Waits for the next message; null when the queue is complete and empty.</summary>
    public async Task<Outgoing> TakeAsync(CancellationToken token)
    {
        while (true)
        {
            await _available.WaitAsync(token);
            lock (_gate)
            {
                foreach (Queue<Outgoing> lane in _completed ? _lanes.Take(1) : _lanes)
                {
                    if (lane.TryDequeue(out Outgoing message))
                        return message;
                }

                if (_completed)
                    return null;
            }
        }
    }
}
