// New code for LoupixDeck (MIT).
// The plugin host in loupedeckapp (plugin_host.py, plugin_port.py, dotnet/PluginApi) remains GPL-3 and is not included here.

using System.IO.Compression;

namespace LoupixDeck.Services.LoupedeckPlugins;

public sealed class LoupedeckInstallResult
{
    public bool Ok { get; init; }
    public string Name { get; init; } = "";
    public string Error { get; init; } = "";
    public string Runtime { get; init; } = "";
    public int OpenersRewritten { get; init; }
    public int ReferencesSwapped { get; init; }
}

/// <summary>Unpacks a .lplug4 the user already has. A path that escapes the plugin folder is refused.</summary>
public static class LoupedeckPluginInstaller
{
    public static LoupedeckInstallResult Install(string packagePath, string pluginsRoot, string shimAssemblyPath, string standInDirectory)
    {
        if (!File.Exists(packagePath))
            return Fail("the file is not there");

        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(packagePath);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return Fail(Path.GetFileName(packagePath) + " is not a Loupedeck plugin package");
        }

        using (archive)
        {
            var names = archive.Entries.Select(e => e.FullName.Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
            var entry = archive.Entries.FirstOrDefault(e =>
            {
                var name = e.FullName.Replace('\\', '/');
                return name == LoupedeckPackage.MetadataPath || name == LoupedeckPackage.MetadataAtRoot;
            });
            if (entry == null)
                return Fail(Path.GetFileName(packagePath) + " has no " + LoupedeckPackage.MetadataPath);

            string text;
            using (var reader = new StreamReader(entry.Open()))
                text = reader.ReadToEnd();
            var fields = LoupedeckPackage.Parse(text);
            fields.TryGetValue("name", out var name);
            if (!LoupedeckPackage.ValidName(name))
                return Fail("the package name cannot be installed");
            var start = LoupedeckPackage.EntryOf(fields, names);
            if (start.Length == 0)
                return Fail(name + " does not contain its entry point");

            Directory.CreateDirectory(pluginsRoot);
            var staging = Path.Combine(pluginsRoot, ".install-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                Extract(archive, staging);
                var destination = Path.Combine(pluginsRoot, name!);
                if (Directory.Exists(destination))
                    Directory.Delete(destination, recursive: true);
                Directory.Move(staging, destination);
                var info = LoupedeckPackage.Describe(fields, start);
                var entryFile = Path.Combine(destination, info.Entry.Replace('/', Path.DirectorySeparatorChar));
                var standIns = info.Runtime == "dotnet"
                    ? LoupedeckPluginLaunch.StandIns(entryFile, standInDirectory)
                    : standInDirectory;
                var conversion = info.Runtime == "dotnet"
                    ? LoupedeckPluginConverter.Apply(destination, shimAssemblyPath, standIns)
                    : new LoupedeckConversion();
                return new LoupedeckInstallResult
                {
                    Ok = true,
                    Name = info.Name,
                    Runtime = info.Runtime,
                    OpenersRewritten = conversion.OpenersRewritten,
                    ReferencesSwapped = conversion.ReferencesSwapped,
                };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
                return Fail("could not install " + name + ": " + ex.Message);
            }
        }
    }

    private static void Extract(ZipArchive archive, string destination)
    {
        var root = Path.GetFullPath(destination);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0)
                continue;
            var target = Path.GetFullPath(Path.Combine(root, name));
            if (!string.Equals(target, root, StringComparison.Ordinal) &&
                !target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("'" + entry.FullName + "' points outside the package");
            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static LoupedeckInstallResult Fail(string error) => new() { Error = error };
}
