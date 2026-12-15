using System.Net.WebSockets;
using System.Threading.Channels;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// One connection of an authenticated device. Sending only queues, so a slow network never blocks the
/// caller.
/// </summary>
public sealed class RemoteDeckSession
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    private readonly WebSocket _socket;
    private readonly RemoteDeckServerOptions _options;
    private readonly Channel<byte[]> _outgoing = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _lifetime;
    private long _lastReceived = Environment.TickCount64;
    private volatile bool _closing;

    internal RemoteDeckSession(WebSocket socket, RemoteDevice device, RemoteDeckServerOptions options, CancellationToken stopping)
    {
        _socket = socket;
        _options = options;
        Device = device;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping);
    }

    public RemoteDevice Device { get; }

    /// <summary>Queues a message. Does nothing once the session is closing.</summary>
    public void Send(RemoteDeckMessage message) => _outgoing.Writer.TryWrite(RemoteDeckProtocol.Write(message));

    /// <summary>Sends <paramref name="reason"/> after everything queued so far and closes the connection.</summary>
    public void Close(string reason)
    {
        _closing = true;
        Send(RemoteDeckSocket.Rejected(reason));
        _outgoing.Writer.TryComplete();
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
            _outgoing.Writer.TryComplete();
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
        }
    }

    private async Task SendLoopAsync()
    {
        try
        {
            await foreach (byte[] message in _outgoing.Reader.ReadAllAsync(_lifetime.Token))
                await _socket.SendAsync(message, WebSocketMessageType.Text, true, _lifetime.Token);

            if (_closing)
                await _socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, null, _lifetime.Token);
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
