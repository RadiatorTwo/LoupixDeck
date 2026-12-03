// New code for LoupixDeck (MIT).
// The plugin host in loupedeckapp (plugin_host.py, plugin_port.py, dotnet/PluginApi) remains GPL-3 and is not included here.

using System.Text.RegularExpressions;

namespace LoupixDeck.Services.LoupedeckPlugins;

/// <summary>The flat fields of a LoupedeckPackage.yaml that decide how a plugin starts.</summary>
public sealed class LoupedeckPackageInfo
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Version { get; init; } = "";
    public string Runtime { get; init; } = "";
    public string Entry { get; init; } = "";
}

/// <summary>Reads a .lplug4 package's metadata. Nested YAML is skipped; the fields used here are flat.</summary>
public static class LoupedeckPackage
{
    public const string MetadataPath = "metadata/LoupedeckPackage.yaml";
    public const string MetadataAtRoot = "LoupedeckPackage.yaml";

    private static readonly Regex NamePattern = new("^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant);

    public static bool ValidName(string name) => !string.IsNullOrEmpty(name) && NamePattern.IsMatch(name);

    /// <summary>Top-level <c>key: value</c> pairs. Indented lines, comments, and blanks are ignored.</summary>
    public static Dictionary<string, string> Parse(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line[0] == ' ' || line[0] == '\t' || line[0] == '#' || line[0] == '-')
                continue;
            var split = line.IndexOf(':');
            if (split <= 0)
                continue;
            var value = line[(split + 1)..].Trim();
            var comment = value.IndexOf(" #", StringComparison.Ordinal);
            if (comment >= 0)
                value = value[..comment].TrimEnd();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
                value = value[1..^1];
            fields[line[..split].Trim()] = value;
        }
        return fields;
    }

    public static string RuntimeOf(IReadOnlyDictionary<string, string> fields)
    {
        if (fields.TryGetValue("pluginRuntime", out var runtime) &&
            runtime.Equals("nodejs", StringComparison.OrdinalIgnoreCase))
            return "nodejs";
        return fields.ContainsKey("pluginFileName") ? "dotnet" : "";
    }

    /// <summary>The file that starts the plugin, relative to the package root, or empty when it is not in the package.</summary>
    public static string EntryOf(IReadOnlyDictionary<string, string> fields, IReadOnlySet<string> names)
    {
        var runtime = RuntimeOf(fields);
        if (runtime == "nodejs")
        {
            fields.TryGetValue("entryPoint", out var entry);
            entry = Normalize(entry);
            return !string.IsNullOrEmpty(entry) && names.Contains(entry) ? entry : "";
        }
        if (runtime != "dotnet")
            return "";

        fields.TryGetValue("pluginFileName", out var dll);
        dll = Normalize(dll);
        if (string.IsNullOrEmpty(dll))
            return "";
        foreach (var key in new[] { "pluginFolderLinux", "pluginFolderMac", "pluginFolderWin" })
        {
            if (!fields.TryGetValue(key, out var folder))
                continue;
            folder = Normalize(folder);
            if (folder.Length == 0)
                continue;
            var path = folder + "/" + dll;
            if (names.Contains(path))
                return path;
        }
        return names.Contains(dll) ? dll : "";
    }

    /// <summary>Turns <c>./bin\win/</c> into <c>bin/win</c>. A <c>.</c> folder is the package root.</summary>
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        var parts = new List<string>();
        foreach (var part in path.Trim().Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
                continue;
            if (part == "..")
            {
                if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(part);
        }
        return string.Join('/', parts);
    }

    public static LoupedeckPackageInfo Describe(IReadOnlyDictionary<string, string> fields, string entry)
    {
        fields.TryGetValue("name", out var name);
        fields.TryGetValue("displayName", out var display);
        fields.TryGetValue("version", out var version);
        return new LoupedeckPackageInfo
        {
            Name = name ?? "",
            DisplayName = string.IsNullOrEmpty(display) ? name ?? "" : display,
            Version = version ?? "",
            Runtime = RuntimeOf(fields),
            Entry = entry,
        };
    }
}
