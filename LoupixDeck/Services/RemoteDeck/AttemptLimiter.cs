using System.Net;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>Blocks an address for a minute after five failed greetings within a minute.</summary>
public sealed class AttemptLimiter(TimeProvider time)
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<IPAddress, Queue<DateTimeOffset>> _failures = [];

    public bool IsBlocked(IPAddress address)
    {
        lock (_gate)
        {
            Prune();
            return _failures.TryGetValue(Normalize(address), out Queue<DateTimeOffset> times) && times.Count >= MaxFailures;
        }
    }

    public void Fail(IPAddress address)
    {
        lock (_gate)
        {
            Prune();
            IPAddress key = Normalize(address);
            if (!_failures.TryGetValue(key, out Queue<DateTimeOffset> times))
                _failures[key] = times = new Queue<DateTimeOffset>();

            // The block counts from the last failure, so all entries get its time.
            times.Enqueue(time.GetUtcNow());
            if (times.Count < MaxFailures)
                return;

            times.Clear();
            for (int i = 0; i < MaxFailures; i++)
                times.Enqueue(time.GetUtcNow());
        }
    }

    private void Prune()
    {
        DateTimeOffset oldest = time.GetUtcNow() - Window;
        foreach ((IPAddress key, Queue<DateTimeOffset> times) in _failures.ToList())
        {
            while (times.Count > 0 && times.Peek() <= oldest)
                times.Dequeue();
            if (times.Count == 0)
                _failures.Remove(key);
        }
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
