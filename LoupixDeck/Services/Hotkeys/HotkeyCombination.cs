using LoupixDeck.Services.Macros;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Hotkeys;

/// <summary>A key combination that works while another program has the focus, such as "Ctrl+Alt+D".</summary>
public sealed class HotkeyCombination
{
    private static readonly HashSet<string> Modifiers = ["ctrl", "shift", "alt", "altgr", "win"];

    private HotkeyCombination(HashSet<string> keys) => Keys = keys;

    /// <summary>The canonical names of its keys. Left and right Ctrl and Shift are the same key.</summary>
    public IReadOnlySet<string> Keys { get; }

    /// <summary>Hotkeys need a listener for the keyboard, which macOS has none for.</summary>
    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>Reads a combination. Null when it is empty, when the keyboard listener does not know one of
    /// its keys, or when it would fire while typing: a key other than F1 to F24 needs Ctrl, Alt or Win.</summary>
    public static HotkeyCombination Parse(string text)
    {
        HashSet<string> keys = [.. KeyNames.SplitCombination(text).Select(NameOf)];
        if (!keys.All(IsKnown))
            return null;

        List<string> others = [.. keys.Where(static k => !IsModifier(k))];
        bool safe = keys.Any(static k => IsModifier(k) && k != "shift") || others.Any(IsFunctionKey);
        return others.Count > 0 && safe ? new HotkeyCombination(keys) : null;
    }

    /// <summary>The name a key has in <see cref="Keys"/>.</summary>
    public static string NameOf(string key) => KeyNames.Canonicalize(key) switch
    {
        "rctrl" => "ctrl",
        "rshift" => "shift",
        string name => name
    };

    public static bool IsModifier(string name) => Modifiers.Contains(name);

    private static bool IsFunctionKey(string name) =>
        name.Length > 1 && name[0] == 'f' && int.TryParse(name.AsSpan(1), out _);

    private static bool IsKnown(string name) =>
        OperatingSystem.IsWindows() ? WindowsVkNames.IsKnown(name) : KeyNames.TryGetLinux(name, out _);
}
