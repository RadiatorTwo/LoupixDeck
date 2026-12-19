namespace LoupixDeck.Services.Hotkeys;

/// <summary>
/// Finds the hotkeys that a pressed key completes. A hotkey fires once per press, and only when no other
/// modifier is held, so "Ctrl+1" does not fire for "Ctrl+Shift+1". Thread-safe.
/// </summary>
/// <param name="isHeld">Whether a key is still down. The listener misses a release while the lock screen
/// is open, for example the one of Win+L, and the key would count as held from then on.</param>
public sealed class HotkeyMatcher(Func<string, bool> isHeld)
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _pressed = [];
    private IReadOnlyDictionary<string, HotkeyCombination> _hotkeys = new Dictionary<string, HotkeyCombination>();

    /// <summary>Replaces the hotkeys. The key is what <see cref="KeyDown"/> returns for them.</summary>
    public void Set(IReadOnlyDictionary<string, HotkeyCombination> hotkeys)
    {
        lock (_gate)
        {
            _hotkeys = hotkeys;
            _pressed.Clear();
        }
    }

    /// <returns>The hotkeys that this key completes.</returns>
    public IReadOnlyList<string> KeyDown(string key)
    {
        string name = HotkeyCombination.NameOf(key);
        lock (_gate)
        {
            _pressed.RemoveWhere(k => k != name && !isHeld(k));
            if (!_pressed.Add(name))
                return [];

            return [.. _hotkeys.Where(h => h.Value.Keys.Contains(name) && IsComplete(h.Value)).Select(static h => h.Key)];
        }
    }

    public void KeyUp(string key)
    {
        lock (_gate)
            _pressed.Remove(HotkeyCombination.NameOf(key));
    }

    private bool IsComplete(HotkeyCombination hotkey) =>
        hotkey.Keys.IsSubsetOf(_pressed) &&
        _pressed.All(k => !HotkeyCombination.IsModifier(k) || hotkey.Keys.Contains(k) ||
                          // Windows reports Ctrl along with AltGr.
                          (k == "ctrl" && hotkey.Keys.Contains("altgr")));
}
