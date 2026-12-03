// New tests for LoupixDeck. The plugin host in loupedeckapp remains GPL-3 and is not included here.

using System.IO.Compression;
using System.Net.WebSockets;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Newtonsoft.Json.Linq;
using LoupixDeck.Services.LoupedeckPlugins;

namespace LoupixDeck.LoupedeckPlugins.Tests;

public class LoupedeckPluginTests
{
    [Fact]
    public void ParseKeepsFlatFieldsOnly()
    {
        var fields = LoupedeckPackage.Parse("""
            name: Demo
            displayName: "Demo Plugin"
            version: 1.0 # released
            pluginRuntime: nodejs
            entryPoint: index.mjs
            pluginCapabilities:
              - something
            """);

        Assert.Equal("Demo", fields["name"]);
        Assert.Equal("Demo Plugin", fields["displayName"]);
        Assert.Equal("1.0", fields["version"]);
        Assert.Equal("nodejs", LoupedeckPackage.RuntimeOf(fields));
        Assert.Equal("", fields["pluginCapabilities"]);
        Assert.False(fields.ContainsKey("something"));
        Assert.Equal("index.mjs", LoupedeckPackage.EntryOf(fields, new HashSet<string> { "index.mjs" }));
        var dotnet = new Dictionary<string, string>
        {
            ["pluginFileName"] = "WeatherPlugin.dll",
            ["pluginFolderWin"] = "./bin/",
            ["pluginFolderMac"] = @".\bin\",
        };
        Assert.Equal("bin/WeatherPlugin.dll", LoupedeckPackage.EntryOf(dotnet, new HashSet<string> { "bin/WeatherPlugin.dll" }));
    }

    [Fact]
    public void InstallRejectsAPathThatEscapesTheFolder()
    {
        var root = NewRoot();
        var package = Path.Combine(root, "bad.lplug4");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            Write(archive, "metadata/LoupedeckPackage.yaml", "name: Bad\npluginRuntime: nodejs\nentryPoint: index.mjs\n");
            Write(archive, "index.mjs", "export {}\n");
            Write(archive, "../outside.txt", "nope");
        }

        var result = LoupedeckPluginInstaller.Install(package, Path.Combine(root, "plugins"), Shim(), "");

        Assert.False(result.Ok);
        Assert.False(File.Exists(Path.Combine(root, "outside.txt")));
    }

    [Fact]
    public void InstallUnpacksANodePlugin()
    {
        var root = NewRoot();
        var result = LoupedeckPluginInstaller.Install(NodePackage(root), Path.Combine(root, "plugins"), Shim(), "");

        Assert.True(result.Ok);
        Assert.Equal("Demo", result.Name);
        Assert.Equal("nodejs", result.Runtime);
        Assert.True(File.Exists(Path.Combine(root, "plugins", "Demo", "index.mjs")));
    }

    [Fact]
    public async Task APluginIntroducesItselfAndRunsAnAction()
    {
        await using var listener = LoupedeckPluginListener.Start();
        using var client = new ClientWebSocket();
        var connected = client.ConnectAsync(new Uri(listener.Url), CancellationToken.None);
        var socket = await listener.AcceptAsync(CancellationToken.None);
        await connected;

        var executed = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var speaking = SpeakAsync(client, "secret", "Demo", executed);
        var link = await LoupedeckPluginLink.AcceptAsync(socket, "secret", "Demo", CancellationToken.None);

        Assert.Equal(["Go"], link.Actions.Select(a => a.Name).ToArray());
        await link.ExecuteAsync("Go", null);
        var call = await executed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Go", call["parameters"]!["actionName"]!.Value<string>());
        await speaking;
    }

    [Fact]
    public void ProcessStartIsPointedAtTheSystemOpener()
    {
        var root = NewRoot();
        var plugin = Path.Combine(root, "Plugin.dll");
        WriteOpener(plugin);

        var conversion = LoupedeckPluginConverter.Apply(root, Shim(), "");

        Assert.Equal(1, conversion.OpenersRewritten);
        Assert.True(File.Exists(Path.Combine(root, ".orig", "Plugin.dll")));
        using var module = ModuleDefinition.ReadModule(plugin);
        var call = module.GetType("Opener").Methods.Single(m => m.Name == "Go").Body.Instructions
            .Single(i => i.OpCode == OpCodes.Call);
        var target = (MethodReference)call.Operand;
        Assert.Equal("Loupedeck.LinuxHost.ProcessShim", target.DeclaringType.FullName);
    }

    [Fact]
    public void ADotNetPluginCallsTheGplHostOpener()
    {
        var api = PluginApiPath();
        var root = NewRoot();
        var plugin = Path.Combine(root, "Plugin.dll");
        WriteOpener(plugin);

        var conversion = LoupedeckPluginConverter.Apply(root, api, "");

        Assert.Equal(1, conversion.OpenersRewritten);
        Assert.False(File.Exists(Path.Combine(root, "Loupedeck.LinuxHost.dll")));
        using var module = ModuleDefinition.ReadModule(plugin);
        var call = module.GetType("Opener").Methods.Single(m => m.Name == "Go").Body.Instructions
            .Single(i => i.OpCode == OpCodes.Call);
        var target = (MethodReference)call.Operand;
        Assert.Equal("Loupedeck.LinuxHost.ProcessShim", target.DeclaringType.FullName);
        Assert.Equal("PluginApi", target.DeclaringType.Scope.Name);
    }

    [Fact]
    public void APackageIconIsThePngForThatAction()
    {
        var root = NewRoot();
        Directory.CreateDirectory(Path.Combine(root, "actionicons"));
        File.WriteAllText(Path.Combine(root, "actionicons", "Weather.Commands.WeatherCommand___Locations.svg"),
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"16\" height=\"16\"><rect width=\"16\" height=\"16\" fill=\"#3366ff\"/></svg>");

        var png = LoupedeckPluginIcon.ForPackage(root, "Weather.Commands.WeatherCommand|Locations");

        Assert.NotNull(png);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png.Take(4));
        Assert.Null(LoupedeckPluginIcon.Source(root, "missing"));
    }

    [Fact]
    public void AFrameworkPluginUsesTheMonoHost()
    {
        var root = NewRoot();
        var dll = Path.Combine(root, "Plugin.dll");
        File.WriteAllBytes(dll, System.Text.Encoding.ASCII.GetBytes("prefix .NETFramework,Version=v4.7.2 suffix"));
        Directory.CreateDirectory(Path.Combine(root, "mono"));
        File.WriteAllBytes(Path.Combine(root, "mono", "LoupedeckHost.exe"), [1]);
        File.WriteAllBytes(Path.Combine(root, "mono", "WindowsInput.dll"), [1]);

        var command = LoupedeckPluginLaunch.Decide("dotnet", dll, root, monoAvailable: true);

        Assert.Equal("mono", command.FileName);
        Assert.True(command.MonoRegistry);
        Assert.Equal(Path.Combine(root, "mono"), LoupedeckPluginLaunch.StandIns(dll, root));
    }

    [Fact]
    public void AnAssemblyReferenceCanBePointedAtAStandIn()
    {
        var root = NewRoot();
        var standIns = Path.Combine(root, "standins");
        Directory.CreateDirectory(standIns);
        var standIn = Path.Combine(standIns, "WindowsInput.dll");
        var assembly = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("WindowsInput", new Version(1, 2, 3, 0)), "WindowsInput", ModuleKind.Dll);
        assembly.Write(standIn);

        var plugin = Path.Combine(root, "plugin");
        Directory.CreateDirectory(plugin);
        WriteReference(Path.Combine(plugin, "Sample.dll"));

        var swapped = LoupedeckPluginConverter.SwapReference(plugin, "WindowsInput", standIn);

        Assert.Equal(1, swapped);
        using var module = ModuleDefinition.ReadModule(Path.Combine(plugin, "Sample.dll"));
        var reference = module.AssemblyReferences.Single(r => r.Name == "WindowsInput");
        Assert.Equal(new Version(1, 2, 3, 0), reference.Version);
        Assert.False(reference.HasPublicKey);
        Assert.True(File.Exists(Path.Combine(plugin, "WindowsInput.dll")));
    }

    private static async Task SpeakAsync(ClientWebSocket socket, string token, string plugin, TaskCompletionSource<JObject> executed)
    {
        await SendAsync(socket, new JObject
        {
            ["id"] = 1,
            ["name"] = "InitConnection",
            ["messageType"] = "Request",
            ["parameters"] = new JObject { ["sessionToken"] = token, ["pluginName"] = plugin },
        });
        while (socket.State == WebSocketState.Open)
        {
            var message = await ReadAsync(socket);
            if (message == null)
                return;
            if (message.Value<string>("messageType") != "Request")
                continue;
            var name = message.Value<string>("name");
            if (name == "ExecuteCommand")
                executed.TrySetResult(message);
            var data = name == "GetActionList"
                ? new JObject
                {
                    ["commands"] = new JArray
                    {
                        new JObject
                        {
                            ["name"] = "Go",
                            ["displayName"] = "Go",
                            ["description"] = "Goes",
                            ["groupName"] = "Demo",
                        },
                    },
                    ["adjustments"] = new JArray(),
                }
                : new JObject { ["text"] = "Live" };
            await SendAsync(socket, new JObject
            {
                ["id"] = message["id"],
                ["name"] = name,
                ["messageType"] = "Response",
                ["data"] = data,
                ["failed"] = false,
            });
            if (name == "ExecuteCommand")
                return;
        }
    }

    private static async Task SendAsync(ClientWebSocket socket, JObject body)
    {
        var bytes = Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None));
        await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
    }

    private static async Task<JObject?> ReadAsync(ClientWebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;
            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
                break;
        }
        return JObject.Parse(Encoding.UTF8.GetString(message.ToArray()))!;
    }

    private static void WriteOpener(string path)
    {
        var assembly = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("Plugin", new Version(1, 0, 0, 0)), "Plugin", ModuleKind.Dll);
        var module = assembly.MainModule;
        var type = new TypeDefinition("", "Opener", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var method = new MethodDefinition("Go", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
        type.Methods.Add(method);
        module.Types.Add(type);
        var start = module.ImportReference(typeof(System.Diagnostics.Process).GetMethod("Start", [typeof(string)])!);
        var il = method.Body.GetILProcessor();
        il.Append(il.Create(OpCodes.Ldstr, "https://example.com"));
        il.Append(il.Create(OpCodes.Call, start));
        il.Append(il.Create(OpCodes.Pop));
        il.Append(il.Create(OpCodes.Ret));
        assembly.Write(path);
    }

    private static void WriteReference(string path)
    {
        var assembly = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("Sample", new Version(1, 0, 0, 0)), "Sample", ModuleKind.Dll);
        var reference = new AssemblyNameReference("WindowsInput", new Version(9, 0, 0, 0))
        {
            PublicKeyToken = [1, 2, 3, 4, 5, 6, 7, 8],
        };
        assembly.MainModule.AssemblyReferences.Add(reference);
        assembly.Write(path);
    }

    private static string NodePackage(string root)
    {
        var package = Path.Combine(root, "Demo.lplug4");
        using var archive = ZipFile.Open(package, ZipArchiveMode.Create);
        Write(archive, "metadata/LoupedeckPackage.yaml",
            "name: Demo\ndisplayName: Demo\npluginRuntime: nodejs\nentryPoint: index.mjs\n");
        Write(archive, "index.mjs", "export {}\n");
        return package;
    }

    private static void Write(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(text);
    }

    private static string Shim() => typeof(Loupedeck.LinuxHost.ProcessShim).Assembly.Location;

    private static string PluginApiPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LoupixDeck.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        foreach (var configuration in new[] { "Debug", "Release" })
        {
            var path = Path.Combine(dir.FullName, "Loupedeck.PluginHost", "core", "bin", configuration, "net10.0", "PluginApi.dll");
            if (File.Exists(path))
                return path;
        }
        throw new FileNotFoundException("PluginApi.dll was not built");
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "loupix-lplug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
