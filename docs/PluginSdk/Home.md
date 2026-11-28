# LoupixDeck.PluginSdk Wiki

`LoupixDeck.PluginSdk` is the contracts-only library that third-party plugins
build against to extend the [LoupixDeck](https://github.com/RadiatorTwo/LoupixDeck)
core. It contains no application logic — only the interfaces, base classes and
value types the host and the plugin share. A plugin is a single .NET class
library that references this SDK, ships as a folder under the host's plugin
directory, and is loaded dynamically at startup.

- **SDK provided by LoupixDeck v1.68.0:** 1.38.0
- **Target frameworks:** `net9.0` and `net10.0`
- **Package:** `LoupixDeck.PluginSdk` (NuGet)
- **Package availability:** NuGet has SDK 1.37.0 as of 28 November 2026; [Getting Started](Getting-Started#2-reference-the-sdk) explains how to use the host's pinned 1.38.0 source until its package is published.
- **License:** MIT

## Contents

- [Getting Started](Getting-Started) — build your first plugin in ten minutes
- [Recent SDK additions](Recent-SDK-Additions): translations, live states, wheel segments, availability, menu refreshes, colour settings, and exact command execution through SDK 1.38
- [API Reference](API-Reference) — index of every public type
  - [LoupixPlugin](API-LoupixPlugin) — the plugin entry point
  - [Commands](API-Commands) — `IPluginCommand`, `IDisplayCommand`, descriptors, context
  - [Host Services](API-Host-Services) — `IPluginHost`, logging, settings, device and folder-grid info
- Advanced
  - [Dynamic Menus](Advanced-Menus) — `IMenuContributor`, `MenuNode`
  - [Plugin Dial Presets](Advanced-Dial-Presets) — reusable rotary configurations contributed by plugins
  - [Folder Navigation](Advanced-Folders) — `IFolderProvider`, `FolderEntry`, active-device grid, rotary overrides
  - [Exclusive Mode](Advanced-Exclusive-Mode) — `IExclusiveModeProvider`, `ExclusiveRenderMode`, HUD/screensaver takeovers
  - [Full-Display Renderer](Advanced-Full-Display-Renderer) — raw BGRA video and visualizer frames
  - [Plugin Screensavers and Animated Side Strips](Advanced-Screensavers-and-Side-Strips) — host-owned idle animations and per-side strip sessions
  - [Settings Page](Advanced-Settings-Page) — `IPluginSettingsPage`, schema, actions
- Operations
  - [Packaging & Distribution](Packaging-and-Distribution) — manifest, reusable release workflow, and Plugin Store catalogue entry
  - [Debugging](Debugging)

## Plugin lifecycle at a glance

```
host startup
   │
   ├─ scan plugin folder
   ├─ load each plugin assembly
   ├─ find the single concrete LoupixPlugin subclass
   ├─ check PluginMetadata.SdkVersion.Major matches SdkInfo.Version.Major
   │
   ├─ new MyPlugin()
   ├─ plugin.Initialize(host)            ← host hands over IPluginHost
   ├─ plugin.GetCommands()               ← commands registered
   ├─ plugin.GetDialPresets()            ← read whenever a preset surface is built
   │
   ├─ … runtime: user invokes commands, host calls IPluginCommand.Execute(ctx)
   │
   └─ on shutdown: plugin.Shutdown()
```

## When you only need to know one thing

Subclass [`LoupixPlugin`](API-LoupixPlugin), return a `PluginMetadata` with
`SdkVersion = SdkInfo.Version`, and yield one or more `IPluginCommand`
implementations from `GetCommands()`. Everything else is optional.
