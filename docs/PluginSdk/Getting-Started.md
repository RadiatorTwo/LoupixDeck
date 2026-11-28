# Getting Started

This walkthrough builds a minimal LoupixDeck plugin that contributes a single
command — clicking the assigned button writes a line to the host log.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- An IDE that supports .NET 10 (Rider, Visual Studio 2022 17.14+, or VS Code with
  the C# Dev Kit)
- LoupixDeck installed locally so you can drop the built plugin into its plugin
  folder and watch it load
- Access to nuget.org for the published `LoupixDeck.PluginSdk` package

## 1. Create the project

```powershell
dotnet new classlib -n MyPlugin -f net10.0
cd MyPlugin
```

## 2. Reference the SDK

LoupixDeck v1.68.0 provides SDK 1.38.0. As of 28 November 2026, NuGet offers
SDK 1.37.0, which works with this host and is sufficient for the example below:

```powershell
dotnet add package LoupixDeck.PluginSdk --version 1.37.0
```

For SDK 1.38's exact command-execution overload, use its NuGet package once
published. Until then, clone the SDK repository separately, check out commit
`5e1cfd0b22c14ff0f8ce45eb782e1e5090ab794a` (the SDK pinned by host v1.68.0),
and run `dotnet build -c Release` there. From your plugin directory, install
the generated package, replacing the source path with your SDK checkout:

```powershell
dotnet add package LoupixDeck.PluginSdk --version 1.38.0 --source "<absolute-path-to-sdk>/nupkg"
```

Declare the version actually referenced in your manifest. See [Recent SDK additions](Recent-SDK-Additions)
for the host releases required by newer APIs.

Alternatively, with the .NET 10 SDK installed, scaffold the project using the
published plugin tool:

```powershell
dotnet tool install -g LoupixDeck.PluginTool
loupix new Hello
```

This creates `LoupixDeck.Plugin.Hello` with a project, manifest, plugin class,
README, and release workflow, referencing the latest stable SDK on NuGet.
Choose a contract version supported by the host you intend to test against.
From that project's directory, `loupix pack` builds Store files in `dist/` and
`loupix install` installs a local test copy; restart LoupixDeck to load it.
`loupix install --debug` targets a Debug build's plugin folder. See
[Plugin tool and architectures](Recent-SDK-Additions#plugin-tool-and-architecture-aware-packaging).

> **Important:** Do **not** copy the SDK DLL into your plugin's output folder.
> The host provides the SDK assembly — bundling it causes load conflicts. The
> default NuGet behavior is correct; do not set `<Private>true</Private>`.

## 3. Write the plugin

Replace the generated `Class1.cs` with `MyPlugin.cs`:

```csharp
using LoupixDeck.PluginSdk;

namespace MyPlugin;

public sealed class HelloPlugin : LoupixPlugin
{
    private IPluginHost _host = null!;

    public override PluginMetadata Metadata { get; } = new()
    {
        Id = "hello",
        Name = "Hello Plugin",
        Version = new Version(1, 0, 0),
        SdkVersion = SdkInfo.Version,
        Author = "you",
        Description = "Minimal example plugin."
    };

    public override void Initialize(IPluginHost host)
    {
        _host = host;
        _host.Logger.Info("Hello plugin loaded.");
    }

    public override IEnumerable<IPluginCommand> GetCommands()
    {
        yield return new SayHelloCommand(() => _host);
    }
}

internal sealed class SayHelloCommand(Func<IPluginHost> hostAccessor) : IPluginCommand
{
    public CommandDescriptor Descriptor { get; } = new()
    {
        CommandName = "Hello.SayHello",
        DisplayName = "Say hello",
        Group = "Hello"
    };

    public ButtonTargets SupportedTargets => ButtonTargets.All;

    public Task Execute(CommandContext ctx)
    {
        hostAccessor().Logger.Info($"Hello from {ctx.Target}!");
        return Task.CompletedTask;
    }
}
```

A few rules baked into this sample:

- Exactly **one** concrete `LoupixPlugin` subclass per assembly. The host picks
  it by reflection and ignores everything else.
- `Metadata.SdkVersion` is always `SdkInfo.Version`. The host refuses to load a
  plugin whose `SdkVersion.Major` doesn't match its own.
- `CommandDescriptor.CommandName` is the **stable identifier** persisted into
  user button configurations. Treat it as a public API — renaming it later
  breaks every config that referenced it.

## 4. Add the manifest

Create `plugin.json` next to the `.csproj`. The loader and Plugin Store read
this before loading the assembly, so its identity and versions must match the
plugin's `Metadata`:

```json
{
  "id": "hello",
  "name": "Hello Plugin",
  "version": "1.0.0",
  "sdkVersion": "1.23.0",
  "entryAssembly": "MyPlugin.dll",
  "platform": "All",
  "author": "you",
  "description": "Minimal example plugin."
}
```

## 5. Build

```powershell
dotnet build -c Release
```

The output lands in `bin/Release/net10.0/MyPlugin.dll`.

## 6. Install into LoupixDeck

Create a folder named after `Metadata.Id` inside the host's plugin directory
(see [Debugging](Debugging) for the exact path on each OS) and copy the DLL and
manifest into it:

```
%AppData%\LoupixDeck\plugins\hello\
├── plugin.json
└── MyPlugin.dll
```

Start LoupixDeck. Open the command-selection menu on any button — the
**Hello → Say hello** entry should appear. Assign it, press the button, and the
host log shows the line.

## Next steps

- For text that updates on a button (clock, sensor value, scene name) → see
  [`IDisplayCommand`](API-Commands#idisplaycommand).
- For settings UI (API keys, endpoints) → see
  [Settings Page](Advanced-Settings-Page).
- For dynamic menus listing remote state (OBS scenes, sensors) → see
  [Dynamic Menus](Advanced-Menus).
- To offer a reusable set of rotary actions → see
  [Plugin Dial Presets](Advanced-Dial-Presets).
- To publish through the Plugin Store → see
  [Packaging & Distribution](Packaging-and-Distribution).
- To attach a debugger and iterate quickly → see [Debugging](Debugging).
