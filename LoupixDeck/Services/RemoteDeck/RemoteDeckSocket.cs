using System.Net.WebSockets;

namespace LoupixDeck.Services.RemoteDeck;

/// <param name="Message">The control message, or null when the client sent something that is none.</param>
internal sealed record ReceivedMessage(RemoteDeckMessage Message);

/// <summary>Reading and refusing, shared by the greeting and the session.</summary>
internal static class RemoteDeckSocket
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    public static RemoteDeckMessage Rejected(string reason) => new()
    {
        Type = RemoteDeckMessageTypes.Rejected, Protocol = RemoteDeckProtocol.Version, Reason = reason
    };

    /// <summary>The next message, or null when the connection ended. A message over the limit ends it.
    /// Cancelling aborts the connection.</summary>
    public static async Task<ReceivedMessage> ReceiveAsync(WebSocket socket, CancellationToken cancellation)
    {
        byte[] buffer = new byte[RemoteDeckProtocol.MaxClientMessageBytes];
        int length = 0;
        try
        {
            while (true)
            {
                ValueWebSocketReceiveResult result = await socket.ReceiveAsync(buffer.AsMemory(length), cancellation);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (socket.State == WebSocketState.CloseReceived)
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellation);
                    return null;
                }

                length += result.Count;
                if (result.EndOfMessage)
                {
                    return result.MessageType == WebSocketMessageType.Text &&
                           RemoteDeckProtocol.TryParse(buffer.AsSpan(0, length), out RemoteDeckMessage message)
                        ? new ReceivedMessage(message)
                        : new ReceivedMessage(null);
                }

                if (length == buffer.Length)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, null, cancellation);
                    return null;
                }
            }
        }
        catch (Exception ex) when (IsConnectionEnd(ex))
        {
            return null;
        }
    }

    /// <summary>Sends the reason, closes and gives the client a moment to read it.</summary>
    public static async Task RejectAsync(WebSocket socket, string reason)
    {
        using CancellationTokenSource timeout = new(CloseTimeout);
        try
        {
            await socket.SendAsync(RemoteDeckProtocol.Write(Rejected(reason)), WebSocketMessageType.Text, true, timeout.Token);
            await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, null, timeout.Token);
            while (await ReceiveAsync(socket, timeout.Token) != null) { }
        }
        catch (Exception ex) when (IsConnectionEnd(ex))
        {
            // The client is gone already.
        }
    }

    public static bool IsConnectionEnd(Exception ex) =>
        ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException;
}
