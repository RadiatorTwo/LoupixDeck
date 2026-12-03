using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace LoupixDeck.Utils;

/// <summary>A row in the key recorder: what the user reads, and the combination Save will store.</summary>
public sealed record DesktopShortcut(string Label, string Combo);

/// <summary>
/// Shortcuts offered while recording one key combination. Everyday chords use CtrlOrCmd.
/// The machine list is the shortcuts this computer already has: KDE's global shortcut
/// file, a hotkey stored in a Windows shortcut, or macOS All Applications menu shortcuts.
/// A combination this program cannot send is left out.
/// </summary>
public static class DesktopShortcutCatalog
{
    private const int MachineLimit = 120;

    private static readonly string[] ModifierOrder = ["ctrl", "rctrl", "alt", "altgr", "shift", "rshift", "win"];

    private static readonly Dictionary<string, string> Spellings = new(StringComparer.Ordinal)
    {
        ["ctrl"] = "Ctrl", ["rctrl"] = "RCtrl", ["shift"] = "Shift", ["rshift"] = "RShift",
        ["alt"] = "Alt", ["altgr"] = "AltGr", ["win"] = "Win",
        ["esc"] = "Esc", ["del"] = "Del", ["ins"] = "Ins",
        ["pageup"] = "PageUp", ["pagedown"] = "PageDown", ["printscreen"] = "PrintScreen",
        ["volumedown"] = "VolumeDown", ["volumeup"] = "VolumeUp", ["mute"] = "Mute",
        ["playpause"] = "PlayPause", ["nexttrack"] = "NextTrack", ["prevtrack"] = "PrevTrack",
        ["mediastop"] = "MediaStop", ["backspace"] = "Backspace", ["enter"] = "Enter",
        ["space"] = "Space", ["tab"] = "Tab", ["home"] = "Home", ["end"] = "End",
        ["up"] = "Up", ["down"] = "Down", ["left"] = "Left", ["right"] = "Right",
        ["numlock"] = "NumLock", ["scrolllock"] = "ScrollLock", ["pause"] = "Pause",
        ["numplus"] = "NumPlus", ["numminus"] = "NumMinus", ["nummultiply"] = "NumMultiply",
        ["numdivide"] = "NumDivide", ["numdecimal"] = "NumDecimal"
    };

    /// <summary>Everyday chords. The label is a localization key.</summary>
    public static readonly (string LabelKey, string Combo)[] Common =
    [
        ("ShortcutPreset_Copy", "CtrlOrCmd+C"),
        ("ShortcutPreset_Paste", "CtrlOrCmd+V"),
        ("ShortcutPreset_Cut", "CtrlOrCmd+X"),
        ("ShortcutPreset_Undo", "CtrlOrCmd+Z"),
        ("ShortcutPreset_Redo", "CtrlOrCmd+Shift+Z"),
        ("ShortcutPreset_SelectAll", "CtrlOrCmd+A"),
        ("ShortcutPreset_Save", "CtrlOrCmd+S"),
        ("ShortcutPreset_Find", "CtrlOrCmd+F"),
        ("ShortcutPreset_New", "CtrlOrCmd+N"),
        ("ShortcutPreset_Open", "CtrlOrCmd+O"),
        ("ShortcutPreset_CloseTab", "CtrlOrCmd+W")
    ];

    private static readonly object MachineGate = new();
    private static Task<IReadOnlyList<DesktopShortcut>> _machine;

    /// <summary>
    /// <see cref="ReadMachine"/> off the UI thread, read once per session. Scanning the Start menu
    /// or waiting on <c>defaults</c> would otherwise hold up the recorder every time it opens.
    /// A shortcut set on this computer after the first read shows after a restart.
    /// </summary>
    public static Task<IReadOnlyList<DesktopShortcut>> ReadMachineAsync()
    {
        lock (MachineGate)
            return _machine ??= Task.Run<IReadOnlyList<DesktopShortcut>>(ReadMachine);
    }

    /// <summary>Shortcuts configured on this computer, or an empty list when none can be read.</summary>
    public static List<DesktopShortcut> ReadMachine()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return ReadWindowsMachine();
            if (OperatingSystem.IsMacOS())
                return ReadMacMachine();
            if (OperatingSystem.IsLinux())
                return ReadKdeFile();
        }
        catch (Exception ex)
        {
            // A broken shortcut file must not stop the recorder from opening.
            Console.WriteLine($"[Shortcuts] Could not read desktop shortcuts: {ex.Message}");
        }

        return new List<DesktopShortcut>();
    }

    /// <summary>
    /// Parses KDE's <c>kglobalshortcutsrc</c>. Each entry is
    /// <c>action=current,default,name</c>, and current may list alternatives separated by a tab.
    /// An application's launch shortcut is the <c>_launch</c> entry of its <c>.desktop</c> group,
    /// written <c>[services][org.kde.dolphin.desktop]</c> on Plasma 6, and is named after that group.
    /// Other entries that start with an underscore are KConfig metadata, not shortcuts.
    /// shortcut: a chord that itself contains a comma is skipped, the file's usual entry has three comma-separated fields.
    /// </summary>
    public static List<DesktopShortcut> ReadKde(string text, int limit = MachineLimit)
    {
        List<DesktopShortcut> found = new();
        if (string.IsNullOrEmpty(text) || limit <= 0)
            return found;

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        string section = "";
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            if (line[0] == '[')
            {
                // A nested group such as [services][org.kde.dolphin.desktop] is named by its last part.
                int open = line.LastIndexOf('[');
                int end = line.IndexOf(']', open);
                section = end > open + 1 ? line[(open + 1)..end] : "";
                continue;
            }

            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            string action = line[..eq].Trim();
            bool launch = action == "_launch";
            if (action.StartsWith('_') && !launch)
                continue;

            string[] fields = line[(eq + 1)..].Split(',');
            // KConfig writes a tab as the two characters '\' and 't'.
            string combo = FirstSendable(UnescapeKde(fields[0]));
            if (combo == null || !seen.Add(combo))
                continue;

            string display = fields.Length >= 3 ? UnescapeKde(fields[^1]).Trim() : "";
            string pretty = PrettySection(section);
            string label;
            if (launch)
            {
                // Plasma 5 names the application in the third field. Plasma 6 writes the chord only.
                label = display.Length > 0 ? display : pretty;
                if (label.Length == 0)
                    continue;
            }
            else
            {
                if (display.Length == 0)
                    display = action;
                label = pretty.Length == 0 ? display : pretty + ": " + display;
            }
            found.Add(new DesktopShortcut(label, combo));
            if (found.Count >= limit)
                break;
        }

        return found;
    }

    /// <summary>
    /// The hotkey stored in a Windows <c>.lnk</c> header, or null when the shortcut has none
    /// or uses a key this program cannot send. Only the 76-byte Shell Link header is read.
    /// </summary>
    public static string WindowsHotkeyCombo(ReadOnlySpan<byte> lnk)
    {
        if (lnk.Length < 76)
            return null;

        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(lnk);
        if (headerSize < 76)
            return null;

        ushort hotkey = BinaryPrimitives.ReadUInt16LittleEndian(lnk.Slice(64, 2));
        if (hotkey == 0)
            return null;

        string key = VirtualKeyName(hotkey & 0xFF);
        if (key == null)
            return null;

        int mods = hotkey >> 8;
        List<string> tokens = new();
        // HOTKEYF_CONTROL 0x02, HOTKEYF_ALT 0x04, HOTKEYF_SHIFT 0x01. The extended flag is not a key.
        if ((mods & 0x02) != 0)
            tokens.Add("ctrl");
        if ((mods & 0x04) != 0)
            tokens.Add("alt");
        if ((mods & 0x01) != 0)
            tokens.Add("shift");
        tokens.Add(KeyNames.Canonicalize(key));
        return JoinCombo(tokens);
    }

    /// <summary>
    /// Menu shortcuts from a macOS preferences export (<c>defaults export</c> XML), or from a
    /// fragment that is only the <c>NSUserKeyEquivalents</c> dict. <c>@</c> is Command,
    /// <c>$</c> Shift, <c>~</c> Option, <c>^</c> Control.
    /// </summary>
    public static List<DesktopShortcut> ReadMacUserKeyEquivalents(string text, int limit = MachineLimit)
    {
        List<DesktopShortcut> found = new();
        if (string.IsNullOrWhiteSpace(text) || limit <= 0)
            return found;

        string body = SliceEquivalents(text);
        if (body.Length == 0)
            return found;

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in KeyStringPairs().Matches(body))
        {
            string label = XmlDecode(match.Groups[1].Value).Trim();
            string combo = MapMacEquivalent(XmlDecode(match.Groups[2].Value).Trim());
            if (label.Length == 0 || combo == null || !seen.Add(combo))
                continue;

            found.Add(new DesktopShortcut(label, combo));
            if (found.Count >= limit)
                break;
        }

        return found;
    }

    // shortcut: GNOME gsettings keybindings are not read, add them when a GNOME session can be checked.
    private static List<DesktopShortcut> ReadKdeFile()
    {
        string configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(configHome))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            configHome = Path.Combine(home, ".config");
        }

        string path = Path.Combine(configHome, "kglobalshortcutsrc");
        if (!File.Exists(path))
            return new List<DesktopShortcut>();

        return ReadKde(File.ReadAllText(path));
    }

    private static List<DesktopShortcut> ReadWindowsMachine()
    {
        Environment.SpecialFolder[] roots =
        [
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.CommonDesktopDirectory,
            Environment.SpecialFolder.StartMenu,
            Environment.SpecialFolder.CommonStartMenu
        ];

        List<DesktopShortcut> found = new();
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        int examined = 0;
        foreach (Environment.SpecialFolder root in roots)
        {
            string directory = Environment.GetFolderPath(root);
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                continue;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.lnk", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true
                });
            }
            catch (IOException)
            {
                continue;
            }

            foreach (string file in files)
            {
                if (examined++ >= 2000 || found.Count >= MachineLimit)
                    return found;

                try
                {
                    using FileStream stream = File.OpenRead(file);
                    byte[] header = new byte[76];
                    if (stream.Read(header, 0, header.Length) < header.Length)
                        continue;

                    string combo = WindowsHotkeyCombo(header);
                    if (combo == null || !seen.Add(combo))
                        continue;

                    found.Add(new DesktopShortcut(Path.GetFileNameWithoutExtension(file), combo));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        return found;
    }

    // shortcut: only All Applications menu shortcuts (the global domain) are read, per-app menu shortcuts stay out until a Mac can show which plist holds them.
    private static List<DesktopShortcut> ReadMacMachine()
    {
        using Process process = new();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "defaults",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        process.StartInfo.ArgumentList.Add("export");
        process.StartInfo.ArgumentList.Add("-g");
        process.StartInfo.ArgumentList.Add("-");

        if (!process.Start())
            return new List<DesktopShortcut>();

        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(3000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            return new List<DesktopShortcut>();
        }

        return ReadMacUserKeyEquivalents(stdout.GetAwaiter().GetResult());
    }

    private static string FirstSendable(string current)
    {
        foreach (string alternative in current.Split('\t'))
        {
            if (alternative.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
                continue;

            string combo = MapCombo(alternative);
            if (combo != null)
                return combo;
        }

        return null;
    }

    private static string MapCombo(string accel)
    {
        List<string> tokens = new();
        foreach (string part in KeyNames.SplitCombination(accel))
        {
            string token = MapKdeToken(part);
            if (token == null)
                return null;

            tokens.Add(token);
        }

        return JoinCombo(tokens);
    }

    /// <summary>KConfig escapes: <c>\t</c> is a tab, <c>\\</c> is a backslash.</summary>
    private static string UnescapeKde(string value)
    {
        if (string.IsNullOrEmpty(value) || value.IndexOf('\\') < 0)
            return value;

        System.Text.StringBuilder builder = new(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 >= value.Length)
            {
                builder.Append(value[i]);
                continue;
            }

            char next = value[++i];
            builder.Append(next switch
            {
                't' => '\t',
                'n' => '\n',
                'r' => '\r',
                _ => next
            });
        }

        return builder.ToString();
    }

    private static string MapKdeToken(string raw)
    {
        string token = raw.Trim();
        if (token.Length == 0)
            return null;

        if (token.Equals("Plus", StringComparison.OrdinalIgnoreCase))
            token = "+";
        else
            token = token.Replace(" ", "");

        string canonical = KeyNames.Canonicalize(token);
        if (canonical.Length == 0 || !CanSend(canonical))
            return null;

        return canonical;
    }

    private static string MapMacEquivalent(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return null;

        List<string> tokens = new();
        int i = 0;
        for (; i < raw.Length; i++)
        {
            string modifier = raw[i] switch
            {
                '^' => "ctrl",
                '~' => "alt",
                '$' => "shift",
                '@' => "win",
                _ => null
            };
            if (modifier == null)
                break;

            tokens.Add(modifier);
        }

        // One character remains: the key the menu item types.
        if (i != raw.Length - 1)
            return null;

        string key = KeyNames.Canonicalize(raw[i].ToString());
        if (key.Length == 0)
            return null;

        tokens.Add(key);
        return JoinCombo(tokens);
    }

    private static string JoinCombo(List<string> canonical)
    {
        if (canonical == null || canonical.Count == 0)
            return null;

        List<string> keys = new();
        foreach (string token in canonical)
        {
            if (!CanSend(token))
                return null;

            if (!IsModifier(token))
                keys.Add(token);
        }

        if (keys.Count == 0)
            return null;

        List<string> parts = new();
        foreach (string modifier in ModifierOrder)
        {
            if (canonical.Contains(modifier))
                parts.Add(Spell(modifier));
        }

        foreach (string key in keys)
            parts.Add(Spell(key));

        return string.Join("+", parts);
    }

    private static bool IsModifier(string canonical) =>
        canonical is "ctrl" or "rctrl" or "alt" or "altgr" or "shift" or "rshift" or "win";

    private static bool CanSend(string name)
    {
        if (OperatingSystem.IsMacOS())
            return KeyNames.TryGetMacOs(name, out _) || KeyNames.TryGetCharacter(name, out _);

        if (OperatingSystem.IsWindows())
            return KeyNames.TryGetWindows(name, out _, out _) || KeyNames.TryGetCharacter(name, out _);

        return KeyNames.TryGetLinux(name, out _) || KeyNames.TryGetCharacter(name, out _);
    }

    private static string Spell(string canonical)
    {
        if (canonical.Length == 1)
            return canonical.ToUpperInvariant();

        if (canonical[0] == 'f'
            && canonical.Length is 2 or 3
            && int.TryParse(canonical.AsSpan(1), out int functionKey)
            && functionKey is >= 1 and <= 24)
            return "F" + functionKey;

        if (Spellings.TryGetValue(canonical, out string spelled))
            return spelled;

        return char.ToUpperInvariant(canonical[0]) + canonical[1..];
    }

    private static string PrettySection(string section)
    {
        if (section.StartsWith("org.kde.", StringComparison.Ordinal))
            section = section["org.kde.".Length..];
        if (section.EndsWith(".desktop", StringComparison.Ordinal))
            section = section[..^".desktop".Length];
        return section;
    }

    private static string VirtualKeyName(int virtualKey) => virtualKey switch
    {
        >= 0x30 and <= 0x39 => ((char)virtualKey).ToString(),
        >= 0x41 and <= 0x5A => ((char)virtualKey).ToString(),
        >= 0x70 and <= 0x87 => "F" + (virtualKey - 0x6F),
        >= 0x60 and <= 0x69 => "Num" + (virtualKey - 0x60),
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x13 => "Pause",
        0x1B => "Esc",
        0x20 => "Space",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2C => "PrintScreen",
        0x2D => "Ins",
        0x2E => "Del",
        0x6A => "NumMultiply",
        0x6B => "NumPlus",
        0x6D => "NumMinus",
        0x6E => "NumDecimal",
        0x6F => "NumDivide",
        0x90 => "NumLock",
        0x91 => "ScrollLock",
        _ => null
    };

    private static string SliceEquivalents(string text)
    {
        int marker = text.IndexOf("NSUserKeyEquivalents", StringComparison.Ordinal);
        if (marker < 0)
            return text;

        int dict = text.IndexOf("<dict>", marker, StringComparison.Ordinal);
        if (dict < 0)
            return "";

        int depth = 1;
        int i = dict + "<dict>".Length;
        while (i < text.Length)
        {
            int open = text.IndexOf("<dict>", i, StringComparison.Ordinal);
            int close = text.IndexOf("</dict>", i, StringComparison.Ordinal);
            if (close < 0)
                return "";

            if (open >= 0 && open < close)
            {
                depth++;
                i = open + "<dict>".Length;
                continue;
            }

            depth--;
            if (depth == 0)
                return text.Substring(dict, close + "</dict>".Length - dict);

            i = close + "</dict>".Length;
        }

        return "";
    }

    private static string XmlDecode(string text) => text
        .Replace("&lt;", "<", StringComparison.Ordinal)
        .Replace("&gt;", ">", StringComparison.Ordinal)
        .Replace("&quot;", "\"", StringComparison.Ordinal)
        .Replace("&apos;", "'", StringComparison.Ordinal)
        .Replace("&amp;", "&", StringComparison.Ordinal);

    private static Regex KeyStringPairs() => new(
        @"<key>\s*(.*?)\s*</key>\s*<string>\s*(.*?)\s*</string>",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);
}
