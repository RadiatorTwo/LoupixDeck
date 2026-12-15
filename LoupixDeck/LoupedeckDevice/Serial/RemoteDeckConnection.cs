using System.Diagnostics;
using System.Text;

namespace LoupixDeck.LoupedeckDevice.Serial;

/// <summary>
/// Takes the place of the serial port for a remote deck. Keys and presses do not pass through here: the
/// device class handles them. Every other command is acknowledged and dropped. It is ready from
/// <see cref="Connect"/> to <see cref="Close"/>, also while the phone is away for a moment.
/// </summary>
public sealed class RemoteDeckConnection(string name, string serial) : ISerialConnection
{
    private static readonly byte[] Version = [1, 0, 0];

    private volatile bool _ready;

    public event EventHandler<ConnectionEventArgs> Connected;
    public event EventHandler<ConnectionEventArgs> Disconnected;
    public event EventHandler<MessageEventArgs> MessageReceived;

    public bool IsReady => _ready;

    public void Connect()
    {
        _ready = true;
        Connected?.Invoke(this, new ConnectionEventArgs(name));
    }

    public void Send(ReadOnlySpan<byte> data) => Acknowledge(data);

    public void SendMaskedInPlace(byte[] buffer, int payloadOffset, int payloadLength) =>
        Acknowledge(buffer.AsSpan(payloadOffset, payloadLength));

    public void Close()
    {
        if (!_ready)
            return;

        _ready = false;
        Disconnected?.Invoke(this, new ConnectionEventArgs(name));
    }

    /// <summary>Answers a packet of [length, command, transaction id, data…] like the firmware does.</summary>
    private void Acknowledge(ReadOnlySpan<byte> packet)
    {
        if (!_ready || packet.Length < 3)
            return;

        Constants.Command command = (Constants.Command)packet[1];
        LogDroppedDrawing(command);
        byte[] reply = command switch
        {
            Constants.Command.SERIAL => Encoding.ASCII.GetBytes(serial),
            Constants.Command.VERSION => Version,
            _ => []
        };
        byte[] answer = [(byte)Math.Min(3 + reply.Length, 0xFF), packet[1], packet[2], .. reply];
        MessageReceived?.Invoke(this, new MessageEventArgs(answer));
    }

    [Conditional("DEBUG")]
    private static void LogDroppedDrawing(Constants.Command command)
    {
        if (command is Constants.Command.FRAMEBUFF or Constants.Command.DRAW)
            Console.WriteLine($"[RemoteDeck] A drawing command ({command}) did not reach the device class.");
    }
}
