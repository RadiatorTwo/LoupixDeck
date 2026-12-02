using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace LoupixDeck.WaylandFocus.Ipc;

/// <summary>
/// A session-bus connection that can call methods and own one well-known name.
/// Written here so <see cref="Sources.KwinFocusSource"/> can receive the KWin script's
/// callbacks without taking a dependency. Authentication is EXTERNAL, which is what a
/// same-user unix socket uses.
/// </summary>
internal sealed class SessionBus : IAsyncDisposable
{
    private const uint NameFlagDoNotQueue = 4;
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly Queue<DBusMessage> _inbox = new();
    private uint _serial = 1;

    private SessionBus(Socket socket)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: false);
    }

    public static async Task<SessionBus> ConnectAsync(CancellationToken cancellationToken)
    {
        string? address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        const string prefix = "unix:path=";
        int at = address?.IndexOf(prefix, StringComparison.Ordinal) ?? -1;
        if (address is null || at < 0)
            throw new InvalidOperationException("DBUS_SESSION_BUS_ADDRESS is not a unix path socket");

        string path = address[(at + prefix.Length)..];
        int comma = path.IndexOf(',');
        if (comma >= 0)
            path = path[..comma];

        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken);
        SessionBus bus = new(socket);
        try
        {
            await bus.AuthenticateAsync(cancellationToken);
            return bus;
        }
        catch
        {
            bus.Dispose();
            throw;
        }
    }

    public async Task RequestNameAsync(string name, CancellationToken cancellationToken)
    {
        DBusMessage reply = await CallAsync("org.freedesktop.DBus", "/org/freedesktop/DBus",
            "org.freedesktop.DBus", "RequestName", "su",
            DBusWriter.StringAndUInt32(name, NameFlagDoNotQueue), cancellationToken);

        uint result = reply.ReadUInt32Body();
        if (result != 1)
            throw new InvalidOperationException($"could not own {name} on the session bus (result {result})");
    }

    public async Task<DBusMessage> CallAsync(string destination, string path, string iface, string member,
        string signature, byte[] body, CancellationToken cancellationToken)
    {
        uint serial = _serial++;
        byte[] frame = DBusMessage.EncodeCall(serial, destination, path, iface, member, signature, body);
        await _stream.WriteAsync(frame, cancellationToken);

        while (true)
        {
            DBusMessage message = await ReadFrameAsync(cancellationToken);
            if (message.ReplySerial == serial
                && message.Type is DBusMessage.MethodReturn or DBusMessage.Error)
            {
                if (message.Type == DBusMessage.Error)
                {
                    string detail = message.Body.Length > 0 ? message.ReadStringBody() : "";
                    throw new InvalidOperationException(
                        detail.Length == 0 ? message.ErrorName : $"{message.ErrorName}: {detail}");
                }

                return message;
            }

            _inbox.Enqueue(message);
        }
    }

    /// <summary>The next message, waiting up to <paramref name="timeout"/> when it is set.</summary>
    public async Task<DBusMessage?> ReadAsync(TimeSpan? timeout, CancellationToken cancellationToken)
    {
        if (_inbox.Count > 0)
            return _inbox.Dequeue();

        if (timeout is null)
            return await ReadFrameAsync(cancellationToken);

        using CancellationTokenSource timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(timeout.Value);
        try
        {
            return await ReadFrameAsync(timer.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task ReplyEmptyAsync(DBusMessage call, CancellationToken cancellationToken)
    {
        if ((call.Flags & 0x1) != 0 || string.IsNullOrEmpty(call.Sender))
            return;

        byte[] frame = DBusMessage.EncodeReturn(_serial++, call.Sender, call.Serial);
        await _stream.WriteAsync(frame, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        await Task.CompletedTask;
    }

    public void Dispose()
    {
        _stream.Dispose();
        _socket.Dispose();
    }

    private async Task AuthenticateAsync(CancellationToken cancellationToken)
    {
        string uid = getuid().ToString(CultureInfo.InvariantCulture);
        string hex = Convert.ToHexString(Encoding.ASCII.GetBytes(uid)).ToLowerInvariant();
        byte[] hello = Encoding.ASCII.GetBytes($"\0AUTH EXTERNAL {hex}\r\n");
        await _stream.WriteAsync(hello, cancellationToken);

        string line = await ReadLineAsync(cancellationToken);
        if (!line.StartsWith("OK", StringComparison.Ordinal))
            throw new InvalidOperationException($"session bus rejected authentication: {line}");

        await _stream.WriteAsync(Encoding.ASCII.GetBytes("BEGIN\r\n"), cancellationToken);

        DBusMessage welcome = await CallAsync("org.freedesktop.DBus", "/org/freedesktop/DBus",
            "org.freedesktop.DBus", "Hello", "", [], cancellationToken);
        if (welcome.Body.Length == 0)
            throw new InvalidOperationException("session bus Hello returned no unique name");
    }

    private async Task<DBusMessage> ReadFrameAsync(CancellationToken cancellationToken)
    {
        byte[] header = new byte[16];
        await ReadExactAsync(header, cancellationToken);
        int length = DBusMessage.FrameLength(header);
        byte[] message = new byte[length];
        header.CopyTo(message, 0);
        if (length > 16)
            await ReadExactAsync(message.AsMemory(16), cancellationToken);
        return DBusMessage.Decode(message);
    }

    private async Task ReadExactAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await _stream.ReadAsync(buffer[read..], cancellationToken);
            if (n == 0)
                throw new IOException("session bus closed the connection");
            read += n;
        }
    }

    private async Task<string> ReadLineAsync(CancellationToken cancellationToken)
    {
        byte[] one = new byte[1];
        using MemoryStream line = new();
        while (true)
        {
            await ReadExactAsync(one, cancellationToken);
            if (one[0] == (byte)'\n')
                break;
            line.WriteByte(one[0]);
        }

        return Encoding.ASCII.GetString(line.ToArray()).TrimEnd('\r');
    }

    [DllImport("libc")]
    private static extern uint getuid();
}
