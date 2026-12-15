using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace LoupixDeck.Services.RemoteDeck;

public sealed record PairingCode(string Code, DateTimeOffset ExpiresAt);

/// <summary>Holds the one code that can pair a device right now.</summary>
public sealed class PairingCodes(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    private readonly Lock _gate = new();
    private PairingCode _current;
    private string _takeOverId;

    /// <summary>Creates a code; the previous one stops working.</summary>
    /// <param name="takeOverId">The known device the new one takes over, or null for a new device.</param>
    public PairingCode Issue(string takeOverId)
    {
        lock (_gate)
        {
            _current = new PairingCode(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)),
                time.GetUtcNow() + Lifetime);
            _takeOverId = takeOverId;
            return _current;
        }
    }

    /// <summary>Uses the code up. A wrong code leaves the valid one alone.</summary>
    public bool TryRedeem(string code, out string takeOverId)
    {
        lock (_gate)
        {
            takeOverId = null;
            if (_current == null || code == null || time.GetUtcNow() >= _current.ExpiresAt ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(_current.Code)))
            {
                return false;
            }

            takeOverId = _takeOverId;
            _current = null;
            return true;
        }
    }

    public void Cancel()
    {
        lock (_gate)
            _current = null;
    }
}
