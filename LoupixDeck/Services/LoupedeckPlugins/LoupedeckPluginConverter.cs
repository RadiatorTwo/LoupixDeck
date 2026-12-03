// New code for LoupixDeck (MIT).
// The plugin host it rewrites calls into is the separate GPL-3 program under Loupedeck.PluginHost.
// That program is not compiled into this assembly. Its sources remain GPL-3.

using Mono.Cecil;
using Mono.Cecil.Cil;

namespace LoupixDeck.Services.LoupedeckPlugins;

/// <summary>What an install changed in a .NET plugin's assemblies.</summary>
public sealed class LoupedeckConversion
{
    public int OpenersRewritten { get; init; }
    public int ReferencesSwapped { get; init; }
}

/// <summary>
/// Rewrites a Windows or macOS plugin so the calls that open a file or an address go through
/// <see cref="Loupedeck.LinuxHost.ProcessShim"/>, and so a named assembly reference can be
/// pointed at a stand-in DLL dropped in beside the plugin. The first copy of each file is kept
/// under <c>.orig</c>.
/// </summary>
public static class LoupedeckPluginConverter
{
    /// <summary>Assemblies a Linux stand-in can replace, when that DLL is present.</summary>
    public static readonly string[] StandInNames =
    [
        "WindowsInput",
        "AudioSwitcher.AudioApi",
        "AudioSwitcher.AudioApi.CoreAudio",
    ];

    public static LoupedeckConversion Apply(string pluginDirectory, string shimAssemblyPath, string standInDirectory)
    {
        var openers = 0;
        var swapped = 0;
        if (!Directory.Exists(pluginDirectory) || !File.Exists(shimAssemblyPath))
            return new LoupedeckConversion();

        var assemblies = Assemblies(pluginDirectory).ToList();
        using var shim = ModuleDefinition.ReadModule(shimAssemblyPath);
        foreach (var path in assemblies)
            openers += RedirectOpeners(path, pluginDirectory, shim);

        if (!string.IsNullOrEmpty(standInDirectory) && Directory.Exists(standInDirectory))
        {
            foreach (var name in StandInNames)
            {
                var standIn = Path.Combine(standInDirectory, name + ".dll");
                if (!File.Exists(standIn))
                    continue;
                swapped += SwapReference(pluginDirectory, name, standIn);
            }
        }

        // PluginApi already contains ProcessShim, and the plugin host process loads that
        // assembly. The small opener is a separate assembly a plugin has to have beside it.
        if (!string.Equals(shim.Assembly.Name.Name, "PluginApi", StringComparison.Ordinal))
        {
            var destination = Path.Combine(pluginDirectory, "Loupedeck.LinuxHost.dll");
            if (!File.Exists(destination))
                File.Copy(shimAssemblyPath, destination);
        }

        return new LoupedeckConversion { OpenersRewritten = openers, ReferencesSwapped = swapped };
    }

    /// <summary>Points every reference to <paramref name="assemblyName"/> at the stand-in's version and clears its strong name.</summary>
    public static int SwapReference(string pluginDirectory, string assemblyName, string standInPath)
    {
        var count = 0;
        using var standIn = ModuleDefinition.ReadModule(standInPath);
        var identity = standIn.Assembly.Name;
        foreach (var path in Assemblies(pluginDirectory))
        {
            if (string.Equals(Path.GetFileNameWithoutExtension(path), assemblyName, StringComparison.OrdinalIgnoreCase))
                continue;
            ModuleDefinition module;
            try
            {
                module = ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true });
            }
            catch (BadImageFormatException)
            {
                continue;
            }
            using (module)
            {
                var hits = module.AssemblyReferences.Where(r => r.Name == assemblyName).ToList();
                if (hits.Count == 0)
                    continue;
                foreach (var reference in hits)
                {
                    reference.Version = identity.Version;
                    reference.PublicKeyToken = Array.Empty<byte>();
                    reference.PublicKey = null;
                    reference.HasPublicKey = false;
                }
                Backup(pluginDirectory, path);
                module.Write(path);
                count++;
            }
        }

        var copy = Path.Combine(pluginDirectory, assemblyName + ".dll");
        if (!string.Equals(Path.GetFullPath(copy), Path.GetFullPath(standInPath), StringComparison.Ordinal))
        {
            if (File.Exists(copy))
                Backup(pluginDirectory, copy);
            File.Copy(standInPath, copy, overwrite: true);
        }
        return count;
    }

    private static int RedirectOpeners(string path, string pluginDirectory, ModuleDefinition shim)
    {
        ModuleDefinition module;
        try
        {
            module = ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true });
        }
        catch (BadImageFormatException)
        {
            return 0;
        }
        using (module)
        {
            var count = 0;
            foreach (var type in module.GetTypes())
            {
                foreach (var method in type.Methods.Where(m => m.HasBody))
                {
                    foreach (var instruction in method.Body.Instructions)
                    {
                        if (instruction.Operand is not MethodReference target)
                            continue;
                        if (target.Name != "Start" || target.DeclaringType.FullName != "System.Diagnostics.Process")
                            continue;
                        var replacement = Match(shim, target);
                        if (replacement == null)
                            continue;
                        var imported = module.ImportReference(replacement);
                        Rescope(module, imported.DeclaringType, shim.Assembly.Name.Name);
                        instruction.OpCode = OpCodes.Call;
                        instruction.Operand = imported;
                        count++;
                    }
                }
            }
            if (count == 0)
                return 0;
            Backup(pluginDirectory, path);
            module.Write(path);
            return count;
        }
    }

    /// <summary>Keeps a single reference to an assembly when the rewrite added a second one.</summary>
    private static void Rescope(ModuleDefinition module, TypeReference imported, string assemblyName)
    {
        var refs = module.AssemblyReferences.Where(r => r.Name == assemblyName).ToList();
        if (refs.Count < 2)
            return;
        var keep = refs[0];
        foreach (var extra in refs.Skip(1))
        {
            foreach (var type in module.GetTypeReferences().Where(t => t.Scope == extra))
                type.Scope = keep;
            if (imported.Scope == extra)
                imported.Scope = keep;
            module.AssemblyReferences.Remove(extra);
        }
    }

    private static MethodDefinition Match(ModuleDefinition shim, MethodReference target)
    {
        var type = shim.GetType("Loupedeck.LinuxHost.ProcessShim");
        if (type == null)
            return null;
        var signature = string.Join(",", target.Parameters.Select(p => p.ParameterType.FullName));
        return type.Methods.FirstOrDefault(m =>
            m.Name == "Start" && m.IsStatic && !target.HasThis &&
            string.Join(",", m.Parameters.Select(p => p.ParameterType.FullName)) == signature);
    }

    private static IEnumerable<string> Assemblies(string root)
    {
        foreach (var path in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path);
            if (relative.StartsWith(".orig" + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.StartsWith(".orig/", StringComparison.Ordinal))
                continue;
            if (string.Equals(Path.GetFileName(path), "Loupedeck.LinuxHost.dll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(path), "PluginApi.dll", StringComparison.OrdinalIgnoreCase))
                continue;
            if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                yield return path;
        }
    }

    private static void Backup(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        var kept = Path.Combine(root, ".orig", relative);
        if (File.Exists(kept))
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
        File.Copy(path, kept);
    }
}
