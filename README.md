# LoupixDeck

[![.NET Release](https://github.com/RadiatorTwo/LoupixDeck/actions/workflows/release.yml/badge.svg)](https://github.com/RadiatorTwo/LoupixDeck/actions/workflows/release.yml)
[![Windows](https://img.shields.io/badge/Windows-supported-0078D4?logo=windows)](https://github.com/RadiatorTwo/LoupixDeck/releases/latest)
[![Linux](https://img.shields.io/badge/Linux-supported-FCC624?logo=linux&logoColor=black)](https://github.com/RadiatorTwo/LoupixDeck/releases/latest)
[![macOS](https://img.shields.io/badge/macOS-alpha-999999?logo=apple)](https://github.com/RadiatorTwo/LoupixDeck/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

**An open-source control deck application for Loupedeck and Razer Stream Controller devices and the Logitech MX Creative Keypad.**

Create custom touch pages, rotary controls, folders, macros and application-aware layouts on **Windows and Linux**—without the official vendor software. Experimental alpha builds are also available for **macOS**.

Built with [Avalonia](https://avaloniaui.net/) and [.NET 10](https://dotnet.microsoft.com/).

![LoupixDeck main window with a Razer Stream Controller](docs/screenshots/main.png)

[**Download latest release**](https://github.com/RadiatorTwo/LoupixDeck/releases/latest) · [**Read the user manual**](docs/USER_MANUAL.md) · [**Report a bug**](https://github.com/RadiatorTwo/LoupixDeck/issues/new) · [**Plugin SDK**](https://github.com/RadiatorTwo/LoupixDeck.PluginSdk)

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/radiatortwo)

---

## Why LoupixDeck?

- **Cross-platform:** native support for Windows and Linux, including SteamOS, plus experimental macOS builds
- **Your layout, your way:** profiles, workspaces, pages, nested folders and per-page wallpapers
- **Powerful controls:** layered buttons, multiple states, rotary actions, macros and app-focus switching
- **Multiple devices:** use several supported controllers at the same time, even identical models
- **Extensible:** install integrations from the built-in Plugin Store or create your own
- **Portable:** export and share profiles, workspaces or individual pages as `.loupixprofile` packages
- **Ready-made profiles:** start with a device-sized template for everyday controls, a feature tour, media, OBS, Resolve or Home Assistant
- **AI agents:** let an agent such as Claude Code or Codex edit your layouts through a built-in MCP server ([guide](docs/USER_MANUAL.md#ai-agents-mcp))
- **Multilingual:** English, German and Spanish interfaces

## Supported devices

| Device | Status | Controls |
| --- | :---: | --- |
| **Loupedeck Live** | ✅ Supported | 4×3 touch grid, 2 touch strips, 6 dials, 8 round buttons |
| **Loupedeck Live S** | ✅ Supported | 5×3 touch grid, 2 dials, 8 physical buttons |
| **Razer Stream Controller** | ✅ Supported | 4×3 touch grid, 2 side panels, 6 dials, 8 LED buttons |
| **Razer Stream Controller X** | ✅ Supported | 5×3 physical key grid |
| **Loupedeck CT** | ✅ Supported | 4×3 touch grid, wheel display, 6 dials and additional buttons |
| **Logitech MX Creative Keypad** | 🧪 Experimental | 3×3 key grid with a display in each key, 2 buttons |

The Stream Controller X has physical keys instead of a touchscreen; LoupixDeck maps each key to the corresponding display position and supports press-and-hold actions.

The MX Creative Keypad has nine keys with a display in each, which show a touch page like any other, with wallpapers, folders, animations and press-and-hold. The two buttons below the keys are assignable and start as previous and next page. Brightness and hot-plug work as on the other devices. The keypad is driven over USB HID, so it has no serial port to set up. Close Logi Options+ before you start LoupixDeck: it drives the keypad itself.

> **Support for the MX Creative Keypad is experimental.** Its driver was written from the protocol notes of other open-source projects and has run on a keypad under Windows only; Linux and macOS were not tried with a device. If you own one, please [report how it goes](https://github.com/RadiatorTwo/LoupixDeck/issues/new), whether it works or not; the [User Manual](docs/USER_MANUAL.md#mx-creative-keypad-experimental) explains how to record what the keypad sends. The MX Creative Dialpad is not supported.

Multiple devices can run in one LoupixDeck instance. Devices are separated by USB serial number and retain their own configuration.

## Install

Release builds are self-contained—the .NET runtime is included.

### Windows

Download the latest release and choose one of these packages:

| Package | Recommended for |
| --- | --- |
| `LoupixDeck-Setup-win-x64.exe` | Normal installation |
| `LoupixDeck-win-x64.zip` | Portable use |
| `LoupixDeck-Setup-win-arm64.exe` | Normal installation on Windows on ARM |
| `LoupixDeck-win-arm64.zip` | Portable use on Windows on ARM |

On Windows on ARM devices (e.g. Surface Pro X, Snapdragon laptops) use the `arm64` packages: the x64 build
shows blank windows under emulation. The in-app updater picks the matching setup automatically.

For the portable version, extract the archive and run `LoupixDeck.exe`.

Signing of the Windows executables is described in the [code signing policy](https://loupixdeck.com/code-signing/).

[**Download for Windows**](https://github.com/RadiatorTwo/LoupixDeck/releases/latest)

### Linux

Run the installer as your normal user—do **not** prefix the command with `sudo`:

```bash
curl -fsSL https://github.com/RadiatorTwo/LoupixDeck/releases/latest/download/install-loupixdeck.sh | bash
```

The installer downloads the latest release, installs LoupixDeck, configures the required device permissions and creates an application-menu entry. Start it from your application menu or run:

```bash
loupixdeck
```

If hardware access, macro input or the desktop integration does not work, open **Settings → Diagnostics**. The Linux-only Device Doctor runs read-only checks for the system, session, devices, input permissions, plugins and installation, then offers copyable repair commands and a sanitized Markdown report.

<details>
<summary>Inspect the installer before running it</summary>

```bash
curl -fsSLO https://github.com/RadiatorTwo/LoupixDeck/releases/latest/download/install-loupixdeck.sh
less install-loupixdeck.sh
bash install-loupixdeck.sh
```

</details>

<details>
<summary>Install the current master branch</summary>

This requires Git and the .NET 10 SDK:

```bash
bash install-loupixdeck.sh --from-source
```

Add `--restart` to close a running instance before installation and launch it again afterwards.

</details>

#### SteamOS

Use the same command in **Konsole while in Desktop Mode**. The installer automatically uses a SteamOS-compatible installation inside your home directory and registers the device-permission rule so it survives system updates.

Only the device-permission step needs administrator rights. If you have never configured a SteamOS password, run `passwd` first.

> A Flatpak is not provided because sandboxing blocks hardware access, input simulation, application launching and functionality required by many plugins.

### macOS (experimental alpha)

> **macOS support is an experimental alpha.** It is not yet tested as thoroughly as Windows and Linux. Expect missing features and rough edges. Bug reports and hardware test results are very welcome.

Download the disk image for your Mac from the latest release:

| Package | Recommended for |
| --- | --- |
| `LoupixDeck-osx-arm64-unsigned.dmg` | Apple Silicon (M1 and later) |
| `LoupixDeck-osx-x64-unsigned.dmg` | Intel Macs |

Open the disk image and drag LoupixDeck into your **Applications** folder.

These disk images are **not signed with an Apple Developer ID and not notarised**, so macOS blocks the first start. Open LoupixDeck once, then go to **System Settings → Privacy & Security**, scroll down to **Security** and choose **Open Anyway**.

A release that also carries `LoupixDeck-osx-arm64.dmg` and `LoupixDeck-osx-x64.dmg` without `-unsigned` in the name offers the same version signed and notarised; those start without that step.

Macros and direct keyboard/mouse input need the **Accessibility** permission. LoupixDeck asks for it on first use; you can also grant it under **System Settings → Privacy & Security → Accessibility**. Without this permission, macOS silently discards the injected input. macOS ties the permission to the exact build of an unsigned app: after every update of an unsigned build, remove LoupixDeck from that list and add it again.

[**Download for macOS**](https://github.com/RadiatorTwo/LoupixDeck/releases/latest)

macOS builds are sponsored by [**Web Engineer**](https://www.web-engineer.co.uk/) ([@web-engineer](https://github.com/web-engineer)).

## First steps

1. Connect a supported device and start LoupixDeck.
2. Open the **Apps and Commands** panel from the top-left corner.
3. Drag an application or command onto a button—or select a control and double-click the item.
4. Select a button to customize its image, text, symbol, actions and states.
5. Add profiles, workspaces, pages and folders as your setup grows.
6. Press **Plugins** in the header, then choose **Plugin Store** to install integrations.

LoupixDeck can also start with no device connected. It opens the main window without asking for a model and waits for a supported deck to be plugged in.

On a fresh installation, a template picker opens when the first device connects. Later, use **New profile from template…** in the profile menu or the **Import** menu under **Settings → Profiles & Workspaces**. Templates add a new profile, enable their required plugins for the device, and offer the Plugin Store for missing ones. See [Profile templates](docs/USER_MANUAL.md#profile-templates) for setup details.

For a complete walkthrough, see the [User Manual](docs/USER_MANUAL.md).

The header provides direct buttons for Settings, Macros, Plugins and About. The Commands/Apps and Folders panels now open inside the main window. Zoom the device preview with **Ctrl + mouse wheel** or **Ctrl + / -**, and reset with **Ctrl 0**; preview zoom does not change the hardware image.

## What you can build

### Buttons and visual layouts

- Combine image, animated image, text and symbol layers
- Move and edit layers with a live preview
- Select multiple layers, copy/paste them across controls, and undo/redo edits
- Add outlines, colors, transparency and symbols from a curated list or the full Material Design Icons and Material Design Light sets
- Add custom SVG/image icon folders to the symbol picker; placed icons are copied into the app and can keep their own colors or take a tint
- Edit a touch button's command parameters together in the **Parameters** tab
- Apply icon/text layout templates to a key, a visible page or an import, with a preview before removing layers
- Choose installed fonts per text layer and a default for new layers; add live value indicators and text
- Set opt-in text, symbol, and image defaults under **Settings → Appearance → Layer defaults**; choose new app-key layouts and launch defaults under **Settings → Apps**
- Use image/video wallpapers, generated gradients, and optional touch flash or press shrink
- Give a button several named states with separate visuals and actions

### Pages and folders

- Organize layouts as **Profile → Workspace → Page**
- Create nested, multipage custom folders in the **Folders** panel and drag them onto touch keys
- Copy folders with their subfolders across workspaces or devices; pasted folder keys carry missing folders with them
- Navigate with breadcrumbs in the application and an automatic Back button on the device
- Duplicate or copy/paste touch and rotary pages; convert a workspace's touch pages into a folder or a folder into a workspace
- Use plugin-provided dynamic folders for live content such as audio sessions or OBS scenes

### Rotary controls

- Assign separate actions to rotate left, rotate right, click and press
- Run multi-command sequences from any gesture
- Apply built-in, plugin-provided or user-created dial presets, grouped by source
- Assign related plugin actions as a group
- Use plugin adjustment commands for a whole dial, with tick-aware turning, a press action and live value indicators on side strips
- Use independent rotary pages where supported
- Choose **Dial labels**, **Tap zones**, or **Plugin override** for side strips; optionally enable Live S dial-label overlays per rotary page
- Configure the CT centre wheel per touch page, switch wheel modes with gestures, and edit its round display with live text, images and animation ([wheel guide](docs/USER_MANUAL.md#loupedeck-ct-centre-wheel))
- Split the CT wheel into two or four separately pressable segments, each with its own commands and artwork

### Macros and direct input

The visual macro editor supports keyboard and mouse input, delays, commands, variables, conditions, loops, wait conditions and prompts. **Paste Text** pastes multiline content and restores the clipboard. Use `CtrlOrCmd` for portable shortcuts and **Operating system is** conditions for platform-specific steps.

For simpler actions, buttons and dials can directly send mouse clicks, scrolling, keyboard/mouse chords, key combinations and multi-step key sequences.

| Platform | Input backend |
| --- | --- |
| Linux | `uinput` |
| macOS (alpha) | `CGEventPost` (needs the Accessibility permission) |
| Windows | `SendInput` |
| Windows | Optional Interception driver for raw-input applications |

### Application-aware layouts

LoupixDeck can automatically switch pages when the foreground application changes. Rules can match the process name and, optionally, part of the window title.

| Platform | Status |
| --- | --- |
| Windows | ✅ Supported |
| Linux X11 / XWayland | ✅ Supported via `xprop` |
| Linux Wayland (COSMIC, sway, niri, Hyprland, KDE Plasma) | ✅ Supported via native focus tracking |
| Linux Wayland (other compositors, without XWayland) | ❌ Not available |

Native focus tracking reconnects after a compositor restart. On KDE Plasma a KWin script reports the focused window over the session bus; if KWin does not accept it, the session falls back to `xprop`. GNOME, and any session where native tracking cannot connect, use that `xprop` fallback for XWayland windows. Linux Diagnostics reports which monitor is running.

Application buttons also have a **Single Instance** option: bring a running app to the front instead of starting it again. The picker fills in its **Process Name**, which you can adjust if needed. Window activation supports Windows, macOS, and Linux backends including KDE Plasma Wayland. See [Launch Application](docs/USER_MANUAL.md#launching-one-application-instance) for matching and fallback behavior; window activation and Profile Rules do not have identical compositor support.

### Integrations

Built-in commands and plugins cover:

- OBS Studio via obs-websocket
- Elgato Key Lights
- Audio devices, per-application mixing and sound playback on Windows and Linux
- SteelSeries Sonar on Windows
- Twitch chat and stream control with on-button feedback on Windows
- KDE Plasma desktops, windows, Activities and session controls on Linux
- Media Session on Windows and MPRIS Media on Linux
- Home Assistant and PowerToys integrations from the Plugin Store
- Cooler Control and Linux hardware information
- Argus Monitor on Windows
- Shell commands, page navigation and device power
- Runtime text, color and button-state updates

### More features

- **Multi-device support:** hot-plug devices and target them individually
- **Companion devices:** let companions follow a master's profiles/workspaces, mirror its read-only folders, and keep their own regular pages; optionally follow backgrounds, pause temporarily, or stop the group across restarts
- **Portable profiles:** export and import profiles, workspaces or pages
- **Screensavers:** use a video, GIF or plugin-provided renderer
- **Follow the monitors:** turn off or dim the deck when desktop monitors sleep, preserving a manual off state
- **Wallpapers:** inherit from the nearest earlier page or keep each page independent
- **Native haptics:** configure vibration effects on supported touch controls
- **CLI automation:** control a running instance from scripts and external tools
- **Automatic recovery:** corrupted configuration files are backed up before replacement

## Screenshots

![Animated keys over a looping video wallpaper on a Razer Stream Controller](docs/screenshots/animation.webp)

Keys can play animated GIF and WebP images or short video clips, and a page can use a looping video as its wallpaper (video needs ffmpeg). Every animation runs at the same time, and the page wallpaper continues across the side strips of the Razer Stream Controller.

| Touch button editor | Action panel |
| --- | --- |
| ![Layer-based touch button editor with states, gradients and shadows](docs/screenshots/touch_editor.png) | ![Action panel with apps, commands and dial presets](docs/screenshots/command.png) |

| Macro editor | Plugin Store |
| --- | --- |
| ![Visual macro editor with conditions, loops and variables](docs/screenshots/macro.png) | ![Plugin Store with installable plugins](docs/screenshots/plugin_store.png) |

## Plugins

Plugins can add commands, live text, settings pages, integrations, screensavers, dynamic folders and animated side strips.

Open the separate **Plugins** window using its header button. Its searchable installed list shows status and version, lets you choose the device being configured, and keeps plugin settings available even when no deck is connected. Enabling remains an explicit per-device action.

The **Plugin Store** page uses a searchable tile grid and one catalogue request to check published versions. You can read release notes on demand, install, update, remove or adopt a hand-copied plugin, cancel a download, and restart when a staged change needs it. Downloads are checked against their published checksums, while settings and missing command assignments survive updates or temporary removal.

Plugins can ship translations that follow the app's language immediately. Plugins reporting unmet system requirements are marked **Needs attention**, with repair hints and **Check again**; Linux Diagnostics includes those requirements too. App updates, plugin updates and requirements share the main-window notice area. The Store lists installed plugins with updates first.

The Store also checks CPU architecture, chooses matching x64/ARM64 packages, and shows why an installed incompatible plugin is disabled. **Open project page** links to the plugin repository, and Store actions preserve the tile order. See the [current integration catalogue](docs/USER_MANUAL.md#installed-plugins-and-settings) for platform availability, including macOS packages.

Plugin commands can report live state per button and refresh their menus when external choices change. A plugin reporting a lost connection has dimmed touch keys with a disconnected symbol; they return to normal when it reconnects. Pasting content can ask once to enable the installed plugins it needs on the destination device.

Want to create a plugin?

- [Plugin SDK repository](https://github.com/RadiatorTwo/LoupixDeck.PluginSdk)
- [`LoupixDeck.PluginSdk` on NuGet](https://www.nuget.org/packages/LoupixDeck.PluginSdk)
- [Plugin SDK documentation](https://github.com/RadiatorTwo/LoupixDeck.PluginSdk/wiki)

## Portable profiles

Export a complete profile, a workspace or a single page from the row menus under **Settings → Profiles & Workspaces** or **Settings → Pages**; profile and workspace exports plus **Import Package…** are also available from the main-window header menus. Profile and workspace packages include their custom folders and, optionally, the pages of a master's companions.

Before importing, LoupixDeck shows missing plugins and commands, device compatibility warnings and macro-name conflicts. You can add the package as a copy or replace an existing item; replacement can automatically create a backup first.

The `.loupixprofile` format is a regular ZIP archive containing only the required configuration, macros and assets.

Browse **Community Profiles** from the header or profile/workspace menus for shared profiles, workspaces, and pages. Downloads are checksum-verified and open the regular import preview. See [Community profiles](docs/USER_MANUAL.md#community-profiles).

### Command values and downgrades

From v1.68, newly assigned or edited commands retain parameter values separately, including commas, parentheses, spaces, and line breaks. Raw command text fields keep their legacy syntax. Older app versions cannot read files containing the new bindings. Keep a config backup and follow [the downgrade instructions](docs/USER_MANUAL.md#returning-to-a-version-before-v168) before returning to a version before v1.68.

### Importing from the Loupedeck software

**Import Loupedeck profile…** (header menu and the **Import** menu under **Settings → Profiles & Workspaces**) converts a `.lp5` profile exported from the Logitech/Loupedeck software: workspaces, touch pages, dial pages (split into left and right columns on the Razer Stream Controller, with the dial icons drawn on the side strips), round buttons, key icons and captions. Keyboard shortcuts, multi-actions, page and workspace switches, application launches, mouse clicks and wheel, media and volume actions are translated, as are supported Audio, Home Assistant, Spotify, OBS, and Final Cut Pro actions. The preview names missing plugins and unsupported actions; unsupported keys retain their readable icon with a red **Not imported** placeholder. Controls that do not fit move to extra pages. An optional application link opens the imported profile automatically. See the [import walkthrough](docs/USER_MANUAL.md#importing-a-loupedeck-profile) for limits and setup.

## CLI and automation

Start the LoupixDeck executable again while the application is running to send it a command:

```bash
# Linux and macOS (on macOS the executable is
# /Applications/LoupixDeck.app/Contents/MacOS/LoupixDeck)
./LoupixDeck nextpage
./LoupixDeck page 3
./LoupixDeck page "Build Status"
./LoupixDeck workspace Editing
./LoupixDeck brightness 60
./LoupixDeck macro "Mute everything"
./LoupixDeck updatebutton 6 "text=Build OK" backColor=LimeGreen
./LoupixDeck wallpaper image=desk.jpg scaling=fill darken=30
./LoupixDeck set-button key=1 label=Build icon=hammer command=System.NextPage
./LoupixDeck edit-pages operation=add name=Media
./LoupixDeck System.ObsStartRecord
./LoupixDeck status --json

# Target a specific device by id, serial number or name
./LoupixDeck --device A1B2C3 page 3
./LoupixDeck -d "Loupedeck Live S" nextpage
```

```powershell
# Windows
.\LoupixDeck.exe nextpage
.\LoupixDeck.exe page 3
.\LoupixDeck.exe updatebutton 6 "text=Build OK" backColor=LimeGreen
.\LoupixDeck.exe status --json | Out-String | ConvertFrom-Json
```

Everything the [MCP server](docs/USER_MANUAL.md#ai-agents-mcp) lets an AI agent edit is a CLI command too, such as `set-button`, `edit-pages`, `set-settings` or `render-page`.

`LoupixDeck help` lists every command and `LoupixDeck help <command>` explains one; both work without a running app. The answer is printed, and the exit code tells a script what happened: `0` done, `1` refused or failed, `2` LoupixDeck is not running. Only `show` starts LoupixDeck when it is not running. See the [CLI reference](docs/USER_MANUAL.md#automation-and-cli) for all commands.

On Windows, `LoupixDeck.exe` is a windowed program, so PowerShell and the command prompt do not wait for it: typed at a prompt, the answer appears after the next prompt. Pipe the output (`| Out-String`, `| more`) or call it from a batch file, and the shell waits and the exit code is set.

| Platform | IPC endpoint |
| --- | --- |
| Linux | Unix domain socket `$XDG_RUNTIME_DIR/loupixdeck_app.sock` (normally `/run/user/<uid>/`; `/tmp/loupixdeck-<uid>/` when there is no runtime directory) |
| macOS | Unix domain socket `$TMPDIR/loupixdeck_app.sock` (the per-user `/var/folders/…/T/` directory) |
| Windows | Named pipe `LoupixDeck_Pipe` |

Only the user running LoupixDeck can connect to the socket. Scripts can call the executable as above, or write to the socket directly: one UTF-8 request per connection, answered with a single text reply that starts with `ERROR:` when nothing was run. A request is either a line of text, split at spaces, or a JSON object whose arguments may contain spaces.

```bash
printf 'nextpage' | nc -U "$XDG_RUNTIME_DIR/loupixdeck_app.sock"   # Linux
printf 'nextpage' | nc -U "$TMPDIR/loupixdeck_app.sock"            # macOS
printf '{"args":["page","Build Status"]}' | nc -U "$XDG_RUNTIME_DIR/loupixdeck_app.sock"
```

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then clone the repository:

```bash
git clone https://github.com/RadiatorTwo/LoupixDeck.git
cd LoupixDeck
git submodule update --init --recursive
```

### Linux

```bash
dotnet publish LoupixDeck/LoupixDeck.csproj -c Release -r linux-x64 --self-contained true \
  /p:PublishSingleFile=true \
  /p:PublishTrimmed=false \
  /p:EnableCompressionInSingleFile=true \
  /p:IncludeNativeLibrariesForSelfExtract=true \
  -o publish/linux-x64
```

### Windows

```powershell
dotnet publish LoupixDeck/LoupixDeck.csproj -c Release -r win-x64 --self-contained true `
  /p:PublishSingleFile=true `
  /p:PublishTrimmed=false `
  /p:EnableCompressionInSingleFile=true `
  -o publish/win-x64
```

<details>
<summary>Manual Linux device and macro permissions</summary>

The installer configures these permissions automatically. For a manual source installation, macro execution needs write access to `/dev/uinput`, and macro recording needs read access to `/dev/input/event*`.

Create a uinput rule:

```text
KERNEL=="uinput", SUBSYSTEM=="misc", GROUP="input", MODE="0660", OPTIONS+="static_node=uinput"
```

Add your user to the `input` group, then log out and back in:

```bash
sudo usermod -aG input "$USER"
```

If the device itself is inaccessible, add rules for its VID/PID:

| Device | VID:PID |
| --- | --- |
| Loupedeck Live | `2ec2:0004` |
| Loupedeck Live S | `2ec2:0006` |
| Loupedeck CT | `2ec2:0003` / `2ec2:0007` |
| Razer Stream Controller | `1532:0d06` |
| Razer Stream Controller X | `1532:0d09` |
| MX Creative Keypad (experimental) | `046d:c354` |

Example for Loupedeck Live S:

```text
SUBSYSTEM=="usb", ATTRS{idVendor}=="2ec2", ATTRS{idProduct}=="0006", MODE="0666"
SUBSYSTEM=="tty", ATTRS{idVendor}=="2ec2", ATTRS{idProduct}=="0006", MODE="0666"
```

The Stream Controller X also needs access to its HID interface:

```text
SUBSYSTEM=="hidraw", ATTRS{idVendor}=="1532", ATTRS{idProduct}=="0d09", MODE="0666"
```

The MX Creative Keypad has no serial port. It needs access to its HID interfaces and no other rule (not tried with a device yet):

```text
SUBSYSTEM=="hidraw", ATTRS{idVendor}=="046d", ATTRS{idProduct}=="c354", MODE="0666"
```

Reload the rules and reconnect the device:

```bash
sudo udevadm control --reload-rules
sudo udevadm trigger
```

</details>

### Debugging without a device

Any supported model can run as a virtual device, with no hardware attached:

```bash
./LoupixDeck --virtual-device loupedeck-ct
# or
LOUPIXDECK_VIRTUAL_DEVICE=loupedeck-ct ./LoupixDeck
```

| Device | Slug |
| --- | --- |
| Loupedeck Live | `loupedeck-live` |
| Loupedeck Live S | `loupedeck-live-s` |
| Loupedeck CT | `loupedeck-ct` |
| Razer Stream Controller | `razer-stream-controller` |
| Razer Stream Controller X | `razer-stream-controller-x` |
| MX Creative Keypad | `mx-creative-keypad` |

The app runs exactly as with real hardware, but nothing is sent to a serial port. A simulator window shows the frames the app sends, decoded from the same bytes the panel would receive. It also shows the LED colours, the brightness and the vibration. The simulator also takes input:

- Click or drag on a screen to touch it. On the Stream Controller X and the MX Creative Keypad, a click presses the key.
- Scroll over a dial or the CT wheel to turn it.
- Click a dial or button to press it. Hold the click to hold the press.

The window opens on its own and can be reopened with the header's **Virtual device** button when that virtual unit is selected. The option works in Release builds and on every platform. It runs alongside any connected devices. Assigned commands and plugins still control their external applications.

The virtual device uses its own configuration file (`config_<slug>_VIRTUAL.json`) and never changes the configuration of a real device.

## Troubleshooting

Enable managed crash logging:

```bash
./LoupixDeck --crashlog
```

Logs are written to the LoupixDeck user configuration directory. For very noisy first-chance exception logging, use `--firstchance`. Native crashes require the .NET minidump environment variables instead.

On Linux, run **Settings → Diagnostics** first for device access, udev, `uinput`, input-recording, D-Bus, Plugin Store and installation checks. Individual checks and categories can be rerun after applying a suggested fix.

For setup and usage help, check the [User Manual](docs/USER_MANUAL.md) or [open an issue](https://github.com/RadiatorTwo/LoupixDeck/issues/new).

<details>
<summary>Optional Interception driver on Windows</summary>

The optional [Interception](https://github.com/oblitum/Interception) driver can inject keyboard and mouse input at driver level for applications that read raw input.

- It is not bundled with LoupixDeck.
- It is downloaded only when installed from Settings.
- It is free for non-commercial use; commercial use requires a separate license from its author.
- Without it, macros use the standard Windows `SendInput` backend.

</details>

## Contributing

Bug reports, hardware testing, translations, documentation improvements and pull requests are welcome.

Please read [CONTRIBUTING.md](CONTRIBUTING.md) before submitting a change. If you are unsure whether an idea fits the project, open an issue first.

## Project status

LoupixDeck is actively developed and suitable for daily use on the devices marked as supported above. Support for the MX Creative Keypad is experimental, and macOS support is an experimental alpha.

## Credits

macOS builds are sponsored by [**Web Engineer**](https://www.web-engineer.co.uk/) ([@web-engineer](https://github.com/web-engineer)).

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

The [code signing policy](https://loupixdeck.com/code-signing/) names what is signed and the committers, reviewers and approvers. The [privacy policy](https://loupixdeck.com/privacy/) lists the network requests LoupixDeck makes and the third-party policies that apply.

## License

LoupixDeck is available under the [MIT License](LICENSE). Third-party components remain subject to their own licenses.

The Loupedeck profile import is a C# port of [loupedeck-to-loupixdeck](https://github.com/Vencite/loupedeck-to-loupixdeck) by Vencite, used under the MIT License (Copyright (c) 2026 Vencite).

The MX Creative Keypad is reached through [HidSharp](https://www.nuget.org/packages/HidSharp) by James F. Bellinger, used under the Apache License 2.0 (Copyright 2010-2025 James F. Bellinger). Its driver ports parts of [node-logitech-mx-creative-console](https://github.com/Julusian/node-logitech-mx-creative-console) (Copyright (c) 2024 Julian Waller) and of [keydeck](https://github.com/martijnvanonz/keydeck) (Copyright (c) 2026 Martijn van Onzenoort), both used under the MIT License.

The bundled icon fonts come from [Pictogrammers](https://pictogrammers.com/): Material Design Icons under the Pictogrammers Free License, Material Design Light under the SIL Open Font License 1.1. `tools/UpdateMdiFont/update-mdi-font.ps1` checks and updates both fonts.
