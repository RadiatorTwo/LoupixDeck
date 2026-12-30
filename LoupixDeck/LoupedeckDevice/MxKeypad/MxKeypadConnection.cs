using System.Text;
using LoupixDeck.LoupedeckDevice.Serial;

namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>
/// Takes the place of the serial port for an MX Creative Keypad. The keypad does not speak the
/// Loupedeck protocol, so nothing the device class sends this way reaches it: drawing,
/// brightness and keys go through the <see cref="MxKeypadSession"/> this connection owns, and
/// every Loupedeck command is acknowledged and dropped.
///
/// It is ready exactly while the keypad is open. A keypad that cannot be opened, or that goes
/// away, raises <see cref="Disconnected"/>, which is what makes the device class try again.
/// </summary>
public sealed class MxKeypadConnection(
    string name,
    string serial,
    Func<IMxKeypadTransport> createTransport,
    MxKeypadScreen screen,
    MxKeypadOptions options = null) : ISerialConnection
{
    // The keypad's own firmware version is not read; the device class only needs three bytes.
    private static readonly byte[] Version = [0, 0, 0];

    private readonly Lock _gate = new();
    private MxKeypadSession _session;
    private volatile bool _ready;
    private int _brightness = -1;

    public event EventHandler<ConnectionEventArgs> Connected;
    public event EventHandler<ConnectionEventArgs> Disconnected;
    public event EventHandler<MessageEventArgs> MessageReceived;

    /// <summary>An LCD key went down (true) or came up. Slots count from 0 at the top left, row by row.</summary>
    public event Action<int, bool> KeyChanged;

    /// <summary>A side button went down (true) or came up: 0 is the left one, 1 the right one.</summary>
    public event Action<int, bool> SideButtonChanged;

    /// <summary>The keypad could not be opened; raised before <see cref="Disconnected"/>.</summary>
    public event Action<MxKeypadTransportException> OpenFailed;

    public bool IsReady => _ready;

    public void Connect()
    {
        MxKeypadSession session = null;
        try
        {
            session = new MxKeypadSession(createTransport(), screen, options);
            session.KeyChanged += (slot, down) => KeyChanged?.Invoke(slot, down);
            session.SideButtonChanged += (index, down) => SideButtonChanged?.Invoke(index, down);
            session.Lost += error => OnLost(session, error);

            int brightness;
            lock (_gate)
                brightness = _brightness;
            if (brightness >= 0)
                session.SetBrightness(brightness);

            // Before it is opened, so a keypad that is lost right away is still this one's.
            lock (_gate)
                _session = session;

            session.Open();
        }
        catch (Exception ex)
        {
            lock (_gate)
                _session = null;
            session?.Dispose();

            MxKeypadTransportException error = ex as MxKeypadTransportException
                ?? new MxKeypadTransportException(MxKeypadTransportError.Failed,
                    $"The keypad could not be opened: {ex.Message}", ex);
            OpenFailed?.Invoke(error);
            Disconnected?.Invoke(this, new ConnectionEventArgs(name, error));
            return;
        }

        lock (_gate)
        {
            // Lost again already: that was reported, and the next attempt follows.
            if (!ReferenceEquals(_session, session))
                return;

            _ready = true;
        }

        Connected?.Invoke(this, new ConnectionEventArgs(name));
    }

    /// <summary>The backlight in percent; 0 turns the keys black. Kept for a keypad that is not open yet.</summary>
    public void SetBrightness(int percent)
    {
        MxKeypadSession session;
        lock (_gate)
        {
            _brightness = Math.Clamp(percent, 0, 100);
            session = _session;
        }

        session?.SetBrightness(percent);
    }

    public void Send(ReadOnlySpan<byte> data) => Acknowledge(data);

    public void SendMaskedInPlace(byte[] buffer, int payloadOffset, int payloadLength) =>
        Acknowledge(buffer.AsSpan(payloadOffset, payloadLength));

    public void Close()
    {
        MxKeypadSession session;
        lock (_gate)
        {
            session = _session;
            _session = null;
            _ready = false;
        }

        if (session == null)
            return;

        session.Dispose();
        Disconnected?.Invoke(this, new ConnectionEventArgs(name));
    }

    private void OnLost(MxKeypadSession session, Exception error)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session))
                return;

            _session = null;
            _ready = false;
        }

        session.Dispose();
        Disconnected?.Invoke(this, new ConnectionEventArgs(name, error));
    }

    /// <summary>Answers a packet of [length, command, transaction id, data…] like a Loupedeck's firmware does.</summary>
    private void Acknowledge(ReadOnlySpan<byte> packet)
    {
        if (!_ready || packet.Length < 3)
            return;

        byte[] reply = (Constants.Command)packet[1] switch
        {
            Constants.Command.SERIAL => Encoding.ASCII.GetBytes(serial ?? string.Empty),
            Constants.Command.VERSION => Version,
            _ => []
        };
        byte[] answer = [(byte)Math.Min(3 + reply.Length, 0xFF), packet[1], packet[2], .. reply];
        MessageReceived?.Invoke(this, new MessageEventArgs(answer));
    }
}
