using LoupixDeck.Models.Macros;

namespace LoupixDeck.Services.Macros;

/// <summary>
/// Current values of the declared global macro variables (#794), shared by all macros on all
/// devices. Values are kept in memory only: they survive a macro run, not an app restart.
/// A name that is not declared is unknown here, and the calling run treats it as local.
/// </summary>
public sealed class MacroGlobalVariables
{
    private sealed class Entry
    {
        public string InitialValue;
        public string Value;
    }

    private readonly Lock _lock = new();
    private Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Applies the declarations. A variable whose name and start value did not change keeps its
    /// current value, so saving an unrelated macro edit does not reset running counters.
    /// </summary>
    public void Configure(IEnumerable<MacroGlobalVariable> declarations)
    {
        Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            foreach (MacroGlobalVariable declaration in declarations ?? [])
            {
                if (string.IsNullOrWhiteSpace(declaration?.Name))
                    continue;

                string name = declaration.Name.Trim();
                string initial = declaration.InitialValue ?? string.Empty;
                bool unchanged = _entries.TryGetValue(name, out Entry existing) && existing.InitialValue == initial;
                entries.TryAdd(name, unchanged ? existing : new Entry { InitialValue = initial, Value = initial });
            }

            _entries = entries;
        }
    }

    /// <summary>Reads a declared variable. Returns false when the name is not declared.</summary>
    public bool TryGet(ReadOnlySpan<char> name, out string value)
    {
        lock (_lock)
        {
            bool found = _entries.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out Entry entry);
            value = entry?.Value;
            return found;
        }
    }

    /// <summary>Sets a declared variable. Returns false when the name is not declared.</summary>
    public bool TrySet(string name, string value) => TryUpdate(name, _ => value);

    /// <summary>
    /// Replaces the value of a declared variable in one step, so two macros that count at the same
    /// time lose no update. Returns false when the name is not declared.
    /// </summary>
    public bool TryUpdate(string name, Func<string, string> update)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(name, out Entry entry))
                return false;

            entry.Value = update(entry.Value) ?? string.Empty;
            return true;
        }
    }
}
