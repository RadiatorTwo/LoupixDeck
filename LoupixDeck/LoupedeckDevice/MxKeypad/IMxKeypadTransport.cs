namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>
/// Carries whole HID reports to and from one MX Creative Keypad. The driver above it knows the
/// protocol and nothing about USB; a test puts a simulated keypad in its place.
///
/// One thread writes and reads. <see cref="IDisposable.Dispose"/> may come from any thread and
/// ends a <see cref="TryRead"/> that is waiting.
/// </summary>
public interface IMxKeypadTransport : IDisposable
{
    /// <summary>What this talks to, for log lines.</summary>
    string Description { get; }

    /// <summary>Opens the keypad.</summary>
    /// <exception cref="MxKeypadTransportException">It is not there, in use or not allowed.</exception>
    void Open();

    /// <summary>Writes one report. It starts with its report id and has the full length of
    /// that report.</summary>
    /// <exception cref="MxKeypadTransportException">The keypad is gone.</exception>
    void Write(byte[] report);

    /// <summary>
    /// Waits for the next report from the keypad, for at most <paramref name="timeoutMs"/>.
    /// </summary>
    /// <returns>False when nothing came in time.</returns>
    /// <exception cref="MxKeypadTransportException">The keypad is gone.</exception>
    bool TryRead(int timeoutMs, out byte[] report);
}

/// <summary>Why a transport gave up.</summary>
public enum MxKeypadTransportError
{
    /// <summary>No keypad is connected.</summary>
    NotFound,

    /// <summary>The system does not let this user open it (on Linux: the udev rule is missing).</summary>
    AccessDenied,

    /// <summary>Another program holds it.</summary>
    InUse,

    /// <summary>It was there and is gone, usually unplugged.</summary>
    Lost,

    /// <summary>Anything else.</summary>
    Failed
}

public sealed class MxKeypadTransportException(MxKeypadTransportError error, string message, Exception inner = null)
    : Exception(message, inner)
{
    public MxKeypadTransportError Error { get; } = error;
}
