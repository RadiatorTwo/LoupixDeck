namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>A key went down or came up.</summary>
public readonly record struct MxKeypadKeyChange(int Id, bool Down);

/// <summary>
/// Turns the keypad's reports, each of which lists every key held at that moment, into single
/// presses and releases. One instance tracks one group of keys (the LCD keys or the side buttons).
/// </summary>
public sealed class MxKeypadHeldKeys
{
    private readonly SortedSet<int> _held = [];

    /// <summary>The keys that are down, in ascending order.</summary>
    public IReadOnlyCollection<int> Held => _held;

    /// <summary>
    /// Takes the keys held now and returns what changed since the report before: the releases
    /// first, then the presses, each in ascending order.
    /// </summary>
    public IReadOnlyList<MxKeypadKeyChange> Update(IEnumerable<int> held)
    {
        SortedSet<int> now = [.. held];
        List<MxKeypadKeyChange> changes = [];

        foreach (int id in _held)
        {
            if (!now.Contains(id))
                changes.Add(new MxKeypadKeyChange(id, false));
        }

        foreach (int id in now)
        {
            if (!_held.Contains(id))
                changes.Add(new MxKeypadKeyChange(id, true));
        }

        _held.Clear();
        _held.UnionWith(now);
        return changes;
    }

    /// <summary>Releases every held key, for when nobody will report it coming up any more.</summary>
    public IReadOnlyList<MxKeypadKeyChange> ReleaseAll() => Update([]);
}
