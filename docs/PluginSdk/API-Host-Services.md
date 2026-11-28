# Host Services

`IPluginHost` is the only sanctioned bridge from a plugin back into the
LoupixDeck core. The host hands an instance to the plugin in `Initialize` and
exposes everything a plugin needs through it.

## IPluginHost

```csharp
public interface IPluginHost
{
    IPluginLogger   Logger        { get; }
    IPluginSettings Settings      { get; }
    FolderGridInfo  FolderGrid    { get; }
    DeviceInfo?     ActiveDevice  { get; }
    string          CurrentLanguage { get; }

    string Tr(string english);

    void RequestButtonRefresh(string commandName);
    void RequestRequirementsRefresh();
    void RefreshButtonStates(string commandName);
    void SetAvailable(bool available);
    void RequestMenuRefresh();
    void ExecuteCommand(string command);
    void ExecuteCommand(string name, IReadOnlyList<string> parameters);
    void OpenFolder(IFolderProvider provider);

    IFullDisplayRenderSession? RequestFullDisplayRenderer(IFullDisplayRenderer renderer);
    // display takeovers: see Exclusive Mode for RequestExclusiveMode /
    // ReleaseExclusiveMode / IsInExclusiveMode
}
```

| Member | Notes |
|---|---|
| `Logger` | Log sink scoped to this plugin — output is tagged with the plugin's `Id`. See [IPluginLogger](#ipluginlogger). |
| `Settings` | Per-plugin JSON-backed key/value store under `plugins/<plugin-id>/settings.json`. See [IPluginSettings](#ipluginsettings). |
| `FolderGrid` | Key grid of the active device for plugin folder layout. Use it instead of the legacy 5×3 `FolderLayout` constants. See [FolderGridInfo](#foldergridinfo). |
| `ActiveDevice` | Currently driven device, or `null` if none. Mirrored on `CommandContext.Device`. |
| `CurrentLanguage` / `Tr(english)` | Active language code and plugin-scoped translation of runtime English text, added in SDK 1.24.0. See [Plugin translations](Recent-SDK-Additions#plugin-translations). |
| `RequestButtonRefresh(commandName)` | Asks the host to re-render every touch button bound to `commandName`. Use after data backing an `IDisplayCommand` changes via push so the user sees the new value immediately instead of at the next poll tick. |
| `RequestRequirementsRefresh()` | Asks the host to call `IPluginRequirements.GetRequirements()` again. Use when a condition the plugin reports there changes while it runs, so the main window notice appears or clears straight away instead of the next time the Plugins window opens. SDK 1.34 and later; an older host throws `MissingMethodException`. |
| `RefreshButtonStates(commandName)` | Re-evaluates each button bound to this `IButtonStateCommand`, using its own parameters. Call when cached state data changes; the host does not poll. Added in SDK 1.34. |
| `SetAvailable(available)` | Reports connection availability for the plugin. Unavailable plugins have dimmed touch keys with a disconnected mark; assignments and command execution remain intact. Added in SDK 1.36. |
| `RequestMenuRefresh()` | Asks the host to rebuild this plugin's dynamic menus while preserving command-list selection. Bursts are coalesced and rebuilding runs off the caller's thread. Added in SDK 1.36. |
| `ExecuteCommand(command)` | Runs a command string through the host's command pipeline (`Plugin.Command(arg1,arg2)` syntax). Enables chaining across plugin boundaries — e.g. an action that triggers another plugin's command. |
| `ExecuteCommand(name, parameters)` | Executes a command with exact positional values, without parsing a command string. Preserves commas, parentheses, `&&`, spaces, and line breaks; a null value becomes an empty string. Added in SDK 1.38; older hosts throw `MissingMethodException`. Prefer this overload for user/external text. See [Exact command execution](Recent-SDK-Additions#exact-command-execution). |
| `OpenFolder(provider)` | Pushes a [folder navigation view](Advanced-Folders) onto the touch screen. The host calls `provider.OnEnter()` and starts rendering from `provider.BuildEntries()`. |
| `RequestFullDisplayRenderer(renderer)` | Takes the **whole display** over and streams raw BGRA frames from your [`IFullDisplayRenderer`](Advanced-Full-Display-Renderer) on the host's animation scheduler. Returns the ownership session, or `null` when the display is already taken. Release it in `Shutdown()`. |

The refresh and availability methods are safe to call from any thread. New host
members are unavailable on older hosts and can throw `MissingMethodException`;
declare the required SDK version. See [Recent SDK additions](Recent-SDK-Additions#availability-and-menu-refresh)
for connection and menu-refresh behavior.

Keep the `IPluginHost` you received in `Initialize` for the plugin's lifetime —
do not try to access host services from a static field or before `Initialize`
runs.

## FolderGridInfo

```csharp
public sealed record FolderGridInfo(int Columns, int Rows, int BackSlotIndex)
{
    public int TotalSlots => Columns * Rows;
    public int SlotForIndex(int entryIndex)
    {
        int slot = 0;
        for (int i = 0; i <= entryIndex; i++)
        {
            if (slot == BackSlotIndex) slot++;
            if (slot >= TotalSlots) return -1;
            if (i == entryIndex) return slot;
            slot++;
        }
        return -1;
    }
}
```

Read `FolderGrid` when building entries for a plugin folder. `BackSlotIndex` is
reserved by the host, and `SlotForIndex` converts a zero-based content index to
the next usable device slot while skipping it. The method returns `-1` when no
more entries fit. This API was added in SDK 1.22.0; existing plugins can keep
using the older contracts without a rebuild.

## IPluginLogger

```csharp
public interface IPluginLogger
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
}
```

All log output is scoped to the owning plugin. Use `Error` with the actual
exception object (not just `ex.Message`) so the host can record the full stack
trace.

> **Always log inside `Execute`.** Exceptions thrown from `Execute` are caught
> by the host but appear as a generic execution failure without context. Wrap
> risky calls in `try/catch` and call `Logger.Error("what was being attempted", ex)`
> yourself.

## IPluginSettings

```csharp
public interface IPluginSettings
{
    T?   Get<T>(string key, T? defaultValue = default);
    void Set<T>(string key, T value);
    bool Contains(string key);
    void Remove(string key);
    void Save();
}
```

Isolated per-plugin store backed by `plugins/<plugin-id>/settings.json`.
Plugins never write into the core's `config.json`.

- `Set<T>` updates the in-memory state; nothing is persisted until `Save()` is
  called.
- `Get<T>` returns `defaultValue` when the key is absent or the stored value
  cannot be deserialized to `T`.
- JSON numeric values come back as `long` / `double` — read `PluginSettingKind.Number`
  values with `Get<long>("key")`.

### Example

```csharp
public override void Initialize(IPluginHost host)
{
    _host = host;
    _endpoint = host.Settings.Get<string>("endpoint", "http://localhost:4455")!;
    _pollSec  = host.Settings.Get<long>("pollSec", 5L);
}

private void UpdateEndpoint(string newEndpoint)
{
    _host.Settings.Set("endpoint", newEndpoint);
    _host.Settings.Save();
}
```

For user-editable settings rendered by the host, expose them via
[`IPluginSettingsPage`](Advanced-Settings-Page) — the host then reads and writes
the same `IPluginSettings` keys for you.

## DeviceInfo

```csharp
public sealed record DeviceInfo(string Name, string VendorId, string ProductId, string Slug);
```

Read-only description of the currently driven device. The `Slug` is a stable,
filesystem-safe identifier (use it when caching per-device state). Plugins use
this to adapt to hardware variants without referencing any core type.
