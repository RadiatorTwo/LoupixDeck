using System.Text;
using LoupixDeck.Models.Macros;

namespace LoupixDeck.Services.Macros;

/// <summary>
/// Per-run state for a single macro execution: user-defined variables and the set of
/// keys / mouse buttons currently held down. The held sets are authoritative so the
/// runner can release everything still pressed when the macro ends or is cancelled
/// (guaranteed cleanup), without double-releasing keys the macro already lifted itself.
/// </summary>
public sealed class MacroContext(MacroGlobalVariables globals = null)
{
    /// <summary>
    /// Case-insensitive store of the variables that belong to this run only. Values are kept as
    /// strings; numeric operations parse on demand. A name declared as a global variable (#794)
    /// never lands here: it is read from and written to the shared store.
    /// </summary>
    private readonly Dictionary<string, string> _variables = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads a variable: the global one when the name is declared, else the run's own.</summary>
    public bool TryGetVariable(ReadOnlySpan<char> name, out string value) =>
        (globals != null && globals.TryGet(name, out value)) ||
        _variables.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out value);

    /// <summary>Sets a variable: the global one when the name is declared, else the run's own.</summary>
    public void SetVariable(string name, string value) => UpdateVariable(name, _ => value);

    /// <summary>
    /// Replaces a variable's value in one step. <paramref name="update"/> gets the current value,
    /// or null when the variable was never set. It must not access variables itself.
    /// </summary>
    public void UpdateVariable(string name, Func<string, string> update)
    {
        if (globals?.TryUpdate(name, update) != true)
            _variables[name] = update(_variables.GetValueOrDefault(name));
    }

    /// <summary>
    /// The physical button / touch press that started this run (#185), or null when the macro
    /// was triggered some other way (editor test run, stop hotkey, plugin, IPC).
    /// </summary>
    public TriggerPress TriggerPress { get; init; }

    /// <summary>True while the button that triggered this macro is still held down.</summary>
    public bool IsTriggerHeld => TriggerPress?.IsHeld == true;

    /// <summary>
    /// Further triggers of this macro while it runs (#794), or null when the macro has no
    /// <see cref="ConditionType.TriggerButtonPressedAgain"/> condition.
    /// </summary>
    public MacroRetriggerSignal Retrigger { get; init; }

    // Insertion-ordered so cleanup can release in reverse acquisition order.
    private readonly List<string> _heldKeys = [];
    private readonly List<MouseButton> _heldButtons = [];

    public IReadOnlyList<string> HeldKeys => _heldKeys;
    public IReadOnlyList<MouseButton> HeldButtons => _heldButtons;

    public void MarkKeyDown(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        if (!_heldKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            _heldKeys.Add(key);
    }

    public void MarkKeyUp(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        _heldKeys.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
    }

    public void MarkButtonDown(MouseButton button)
    {
        if (!_heldButtons.Contains(button))
            _heldButtons.Add(button);
    }

    public void MarkButtonUp(MouseButton button)
    {
        _heldButtons.Remove(button);
    }

    /// <summary>
    /// Replaces <c>{name}</c> placeholders in <paramref name="template"/> with the matching
    /// variable value (case-insensitive). An unknown name expands to an empty string when it
    /// looks like a variable name (see <see cref="LooksLikeName"/>); any other unknown
    /// <c>{…}</c> block is left as-is, so script blocks such as PowerShell's
    /// <c>{$_.Name -like 'x*'}</c> survive (#705). Called lazily at use time so loop counters and
    /// mid-run mutations resolve to current values. Same rules as the former <c>{([^{}]+)}</c>
    /// pattern: nested braces and empty <c>{}</c> are left as-is.
    /// </summary>
    public string Expand(string template)
    {
        if (string.IsNullOrEmpty(template))
            return template;

        ReadOnlySpan<char> span = template;
        int firstOpen = span.IndexOf('{');
        if (firstOpen < 0)
            return template;

        var builder = new StringBuilder(template.Length);
        int i = 0;
        while (i < span.Length)
        {
            int openRel = span.Slice(i).IndexOf('{');
            if (openRel < 0)
            {
                builder.Append(span.Slice(i));
                break;
            }

            int open = i + openRel;
            builder.Append(span.Slice(i, openRel));

            int closeRel = span.Slice(open + 1).IndexOf('}');
            if (closeRel < 0)
            {
                builder.Append(span.Slice(open));
                break;
            }

            ReadOnlySpan<char> inner = span.Slice(open + 1, closeRel);
            if (inner.IsEmpty || inner.Contains('{'))
            {
                // "{}" or "{a{b}" — not a placeholder. Emit the '{' and keep scanning.
                builder.Append('{');
                i = open + 1;
                continue;
            }

            ReadOnlySpan<char> name = inner.Trim();
            if (TryGetVariable(name, out string value))
            {
                if (value != null)
                    builder.Append(value);
            }
            else if (!LooksLikeName(name))
            {
                builder.Append(span.Slice(open, closeRel + 2));
            }

            i = open + 1 + closeRel + 1;
        }

        return builder.ToString();
    }

    /// <summary>
    /// True when <paramref name="name"/> holds only letters, digits, <c>_</c>, <c>-</c> and
    /// spaces. Such an unknown placeholder still expands to an empty string, as it always did,
    /// so a macro that reads a variable before setting it behaves as before.
    /// </summary>
    private static bool LooksLikeName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty)
            return false;

        foreach (char c in name)
        {
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '-' && c != ' ')
                return false;
        }

        return true;
    }
}
