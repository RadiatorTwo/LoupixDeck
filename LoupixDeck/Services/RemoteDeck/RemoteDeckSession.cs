using System.Net.WebSockets;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// One connection of an authenticated device. Sending only queues, so a slow network never blocks the
/// caller.
/// </summary>
public sealed class RemoteDeckSession : IRemoteDeckSession
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    private readonly WebSocket _socket;
    private readonly RemoteDeckServerOptions _options;
    private readonly SendQueue _outgoing = new();
    private readonly CancellationTokenSource _lifetime;
    private long _lastReceived = Environment.TickCount64;
    private WebSocketCloseStatus _closeStatus;
    private volatile bool _closing;

    internal RemoteDeckSession(WebSocket socket, RemoteDevice device, RemoteDeckServerOptions options, CancellationToken stopping)
    {
        _socket = socket;
        _options = options;
        Device = device;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping);
    }

    public RemoteDevice Device { get; }

    /// <summary>A message the session does not answer itself. Raised on the receiving thread.</summary>
    internal event Action<RemoteDeckMessage> Received;

    /// <summary>Queues a message. Does nothing once the session is closing.</summary>
    public void Send(RemoteDeckMessage message, SendLane lane = SendLane.Keys) =>
        _outgoing.Add(new Outgoing(RemoteDeckProtocol.Write(message), WebSocketMessageType.Text, null), lane);

    /// <inheritdoc />
    public void SendBinary(byte[] message, SendLane lane = SendLane.Keys, Action sent = null) =>
        _outgoing.Add(new Outgoing(message, WebSocketMessageType.Binary, sent), lane);

    /// <summary>Sends <paramref name="reason"/> after everything queued so far and closes the connection.</summary>
    /// <param name="reason">Why the device is rejected, or null when it should connect again.</param>
    public void Close(string reason)
    {
        _closeStatus = reason == null ? WebSocketCloseStatus.EndpointUnavailable : WebSocketCloseStatus.PolicyViolation;
        _closing = true;
        if (reason != null)
            Send(RemoteDeckSocket.Rejected(reason));
        _outgoing.Complete();
        try { _lifetime.CancelAfter(CloseTimeout); }
        catch (ObjectDisposedException) { /* already ended */ }
    }

    /// <summary>Runs the connection until either side ends it.</summary>
    internal async Task RunAsync()
    {
        Task sending = SendLoopAsync();
        Task checking = CheckLoopAsync();
        try
        {
            await ReceiveLoopAsync();
        }
        finally
        {
            _outgoing.Complete();
            await _lifetime.CancelAsync();
            await Task.WhenAll(sending, checking);
            _lifetime.Dispose();
        }
    }

    private async Task ReceiveLoopAsync()
    {
        while (await RemoteDeckSocket.ReceiveAsync(_socket, _lifetime.Token) is { } received)
        {
            Interlocked.Exchange(ref _lastReceived, Environment.TickCount64);
            if (_closing)
                continue;

            if (received.Message == null)
                Close(RejectReasons.BadMessage);
            else if (received.Message.Type == RemoteDeckMessageTypes.Ping)
                Send(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Pong, N = received.Message.N });
            else
                Received?.Invoke(received.Message);
        }
    }

    private async Task SendLoopAsync()
    {
        try
        {
            while (await _outgoing.TakeAsync(_lifetime.Token) is { } next)
            {
                await _socket.SendAsync(next.Data, next.Type, true, _lifetime.Token);
                next.Sent?.Invoke();
            }

            if (_closing)
                await _socket.CloseOutputAsync(_closeStatus, null, _lifetime.Token);
        }
        catch (Exception ex) when (RemoteDeckSocket.IsConnectionEnd(ex))
        {
            await CancelQuietlyAsync();
        }
    }

    private async Task CheckLoopAsync()
    {
        long number = 0;
        try
        {
            using PeriodicTimer timer = new(_options.PingInterval);
            while (await timer.WaitForNextTickAsync(_lifetime.Token))
            {
                if (Environment.TickCount64 - Interlocked.Read(ref _lastReceived) > _options.SilenceTimeout.TotalMilliseconds)
                {
                    Console.WriteLine($"[RemoteDeck] '{Device.Name}' does not answer any more.");
                    await CancelQuietlyAsync();
                    return;
                }

                Send(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Ping, N = ++number });
            }
        }
        catch (OperationCanceledException)
        {
            // The session ended.
        }
    }

    private async Task CancelQuietlyAsync()
    {
        try { await _lifetime.CancelAsync(); }
        catch (ObjectDisposedException) { /* already ended */ }
    }
}
