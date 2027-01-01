# LoupixDeck User Manual

This manual covers LoupixDeck v1.68.0 for regular users. Plugins release independently, so their command names and available features can differ by installed version.

## Index

1. [What LoupixDeck Is](#what-loupixdeck-is)
2. [Supported Devices](#supported-devices)
3. [Install and Start](#install-and-start)
4. [First Launch](#first-launch)
5. [The Main Window](#the-main-window)
6. [Profiles and Workspaces](#profiles-and-workspaces)
7. [Companion Devices](#companion-devices)
8. [Portable Profiles](#portable-profiles)
9. [Pages](#pages)
10. [Touch Buttons](#touch-buttons)
11. [Button Layers](#button-layers)
12. [Button States](#button-states)
13. [Commands and Command Sequences](#commands-and-command-sequences)
14. [Rotary Controls](#rotary-controls)
15. [Physical Buttons](#physical-buttons)
16. [Macros](#macros)
17. [Dynamic Text](#dynamic-text)
18. [Wallpapers](#wallpapers)
19. [Feedback and Haptics](#feedback-and-haptics)
20. [Screensaver](#screensaver)
21. [Profile Rules](#profile-rules)
22. [Plugins and Integrations](#plugins-and-integrations)
23. [Device Power and Window Commands](#device-power-and-window-commands)
24. [Automation and CLI](#automation-and-cli)
25. [AI Agents (MCP)](#ai-agents-mcp)
26. [Settings Reference](#settings-reference)
27. [Files and Backup](#files-and-backup)
28. [Troubleshooting](#troubleshooting)
29. [Notes and Limitations](#notes-and-limitations)

## What LoupixDeck Is

LoupixDeck is an open-source control deck app for Loupedeck and Razer Stream Controller devices. It lets you build profiles, workspaces, and pages of touch buttons, assign commands to knobs and physical buttons, create macros, display dynamic values, and connect to apps such as OBS, audio devices, lighting tools, monitoring tools, and Spotify Premium.

You do not need the official Loupedeck application to use LoupixDeck.

## Supported Devices

Current documented support:

| Device | Main controls |
| --- | --- |
| Loupedeck Live | 4 x 3 touch grid, side touch strips, 6 rotary encoders, 8 round buttons |
| Loupedeck Live S | 5 x 3 touch grid, 2 rotary encoders, 8 physical buttons |
| Razer Stream Controller | 4 x 3 touch grid, side panels, 6 rotary encoders, 8 LED buttons |
| Razer Stream Controller X | 5 x 3 physical-key panel; no dials, LED buttons, side strips, or haptic motor |
| Loupedeck CT | 4 x 3 touch grid, side strips, 6 side dials, centre wheel with round display, round and named physical keys |
| Logitech MX Creative Keypad (experimental) | 3 x 3 keys with a display in each, 2 buttons below them; no dials, LEDs, side strips, or haptic motor |

Multiple devices can run at the same time. If more than one device is connected, the main window shows a device selector. Two identical devices are separated reliably by USB serial number—including composite USB devices on Windows—so each keeps its own layout. Existing configuration files keep their names; connecting a second unit gives it a separate file instead of renaming the first unit's file.

The Stream Controller X's physical keys act like touches at the centre of their matching keys. Touch-button actions, including press-and-hold, work normally. Settings and controls for hardware the device does not have are hidden.

The CT's touch grid, side strips, and centre wheel are supported. The centre wheel has page-specific commands, modes, a live value display, and an editable round-screen canvas; see [Loupedeck CT centre wheel](#loupedeck-ct-centre-wheel). The on-screen physical-key legends and arrangement follow the hardware.

### MX Creative Keypad (experimental)

Support for the Logitech MX Creative Keypad (USB `046d:c354`) is experimental. The driver was written from the protocol notes of other open-source projects and has run on a keypad under Windows: keys, brightness, plugging it in and out, and video wallpapers. Linux and macOS were not tried with a device. The MX Creative Dialpad is not supported.

What is implemented:

- The nine keys show a touch page and run touch-button actions, including press-and-hold.
- The two buttons below the keys are assignable like the physical buttons of the other devices. They start as previous and next touch page. They have no light, so there is no LED colour to set.
- Brightness, and plugging the keypad in or out while the app runs.

The keypad is driven over USB HID. It has no serial port, so Settings shows no port for it.

Before you try it:

- Close Logi Options+ and its background service. It drives the keypad itself, and what happens when both programs talk to the keypad is not known.
- On Linux the keypad needs the udev rule that the current installer writes. Rerun the installer and reconnect the keypad.

**Please report how it goes**, whether it works or not, by [opening an issue](https://github.com/RadiatorTwo/LoupixDeck/issues/new). A recording of what the keypad sends helps most:

1. Quit LoupixDeck.
2. Start it with the environment variable `LOUPIXDECK_DEBUG_HID` set to `1`:

   ```powershell
   $env:LOUPIXDECK_DEBUG_HID = "1"; .\LoupixDeck.exe
   ```

   ```bash
   LOUPIXDECK_DEBUG_HID=1 loupixdeck
   ```

3. Wait about ten seconds, press every key and both buttons once, and change the page.
4. Quit LoupixDeck and attach `loupixdeck-startup.log` from the LoupixDeck user config directory (`.config/LoupixDeck` in your home folder, on Windows in your user profile folder).

The log then holds every HID report to and from the keypad as hex, in lines that start with `[MxKeypad]`. Image data is cut off after its first bytes. The file is written anew on every start, so copy it before you start the app again, and read it through before you post it: it also holds the rest of the start-up log.

If the keys stay dark or only some of them change, also try `LOUPIXDECK_MX_KEYPAD_SINGLE_KEYS=1`. LoupixDeck then sends every key as an image of its own instead of one image for all changed keys. That is slower, and it is the way another project reports as reliable. Say in the report which of the two worked.

## Install and Start

### Windows

Windows users have two download choices:

- `LoupixDeck-Setup-win-x64.exe`: native Windows installer.
- `LoupixDeck-win-x64.zip`: portable ZIP, useful when you do not want an installed app.

On Windows on ARM64 devices (e.g. Surface Pro X, Snapdragon laptops), download `LoupixDeck-Setup-win-arm64.exe` or `LoupixDeck-win-arm64.zip` instead; x64 emulation can leave windows blank. An existing x64 installation can be updated with the ARM64 setup in place, and the in-app updater selects the native ARM64 setup. On x64 machines it keeps selecting x64. The optional Interception driver is unavailable on ARM64, where macros use `SendInput`.

For most users, use the installer:

1. Download the setup for your architecture (`win-x64` or `win-arm64`) from the latest GitHub release.
2. Run the installer.
3. Choose the install location.
4. Choose whether to create Start menu and desktop shortcuts.
5. Choose whether LoupixDeck should start with Windows by enabling `Start on system startup`.
6. Choose whether to launch LoupixDeck when setup finishes.

The installer is self-contained, so you do not need to install the .NET runtime separately. LoupixDeck v1.22.0 and later run on .NET 10 internally; only people building the app from source need the .NET 10 SDK.

If you prefer the portable build:

1. Download the ZIP for your architecture (`win-x64` or `win-arm64`).
2. Extract it to a folder you control.
3. Run `LoupixDeck.exe`.

### Updating, Repairing, and Uninstalling on Windows

If LoupixDeck is already installed, the Windows setup detects the existing installation and shows the installed and available versions. You can update in place while preserving your settings, or repair a damaged installation.

The updater can install in place even when the installation folder was held open by a shell command. Shell commands now run from your home directory, so programs started by them should not lock the LoupixDeck installation folder. If an update still cannot proceed, the error identifies the program that must be closed. The installer and app use matching SkiaSharp builds; if the app cannot start, Windows now shows the startup error instead of closing silently.

The installer can register LoupixDeck to start with Windows using the `Start on system startup` checkbox. In v1.12.1 and later, you can also change this after installation from `Settings > General > Start with Windows` inside LoupixDeck.

LoupixDeck also registers an uninstaller in Windows `Installed apps`. Uninstalling removes the program, shortcuts, and registry entries. Your configuration and plugins are kept by default, so reinstalling later should preserve your layouts and integrations.

### Linux

Use the installer from the README:

```bash
curl -fsSL https://github.com/RadiatorTwo/LoupixDeck/releases/latest/download/install-loupixdeck.sh | bash
```

The installer installs the app, creates udev rules for every supported device—including the Razer Stream Controller X—and adds a desktop entry. When it runs in a terminal, release downloads show a progress bar. After install, launch it from your app menu or run:

```bash
loupixdeck
```

When upgrading from a pre-v1.28 release, the Linux installer moves previously bundled plugins and their `settings.json` files from the root-owned application directory into `~/.config/LoupixDeck/plugins`. The invoking user owns the migrated copies, so they can be managed by the Plugin Store. If a same-version or newer user copy already exists, it is kept instead.

#### SteamOS

In Desktop Mode, open Konsole and run the same installer command shown above as your normal user, without `sudo`. SteamOS replaces its read-only system image during system updates, so LoupixDeck is installed inside your home folder instead of under `/usr/local`:

- Application: `~/.local/lib/loupixdeck`
- Command-line launcher: `~/.local/bin/loupixdeck`
- Application-menu entry: `~/.local/share/applications/loupixdeck.desktop`

The app files stay owned by your user. Only the device-permission rule requires administrator rights. The installer writes `/etc/udev/rules.d/99-loupixdeck.rules` and adds it to the SteamOS keep list at `/etc/atomic-update.conf.d/loupixdeck.conf`, so a SteamOS update does not remove the device permissions. Other systems that provide the same keep-list directory receive this protection as well. If your SteamOS user does not have a password yet, run `passwd` before the installer so `sudo` can create the rule.

The home-folder installation is recognized by LoupixDeck's in-app updater and updates in the same way as the normal Linux script installation. A Flatpak is not provided because its sandbox would block device access, input simulation, application launching, and many plugins.

To compile and install the current `master` branch instead of downloading a release, first download the script and pass `--from-source`:

```bash
curl -fsSLO https://raw.githubusercontent.com/RadiatorTwo/LoupixDeck/master/install-loupixdeck.sh
bash install-loupixdeck.sh --from-source
```

This mode requires Git and the .NET 10 SDK. It builds LoupixDeck and the Plugin SDK; plugins are installed separately from the in-app Plugin Store. Without `--from-source`, the script retains its normal release-download behavior.

Add `--restart` to close a running LoupixDeck cleanly before replacing its files and start it again afterwards:

```bash
bash install-loupixdeck.sh --restart
```

The in-app Linux updater uses this option automatically. If the update is cancelled or fails while the previous installation is still available, the script starts that version again so LoupixDeck is not left closed. The installer supports `doas` as well as `sudo` for the steps that need administrator rights.

### macOS (experimental alpha)

macOS support is experimental and may have missing features or rough edges. Download `LoupixDeck-osx-arm64.dmg` for Apple Silicon or `LoupixDeck-osx-x64.dmg` for an Intel Mac, open the disk image, and drag LoupixDeck into **Applications**.

Keyboard and mouse actions require **System Settings > Privacy & Security > Accessibility** permission for LoupixDeck. The app asks on first use; without permission, macOS discards injected input. Recorded shortcuts display **⌘** and **⌥**, while saved assignments retain their existing identifiers.

Devices can be plugged in or removed while the app runs. Compatible platform-independent and macOS plugin packages are available in the Plugin Store. Use **Open release page** in the updater to download an update; if opening the browser fails, the dialog keeps the link visible for copying. The macOS application menu provides **About LoupixDeck** and **Quit**.

### Trying a virtual device

Run any supported model without hardware using `--virtual-device <slug>` or the `LOUPIXDECK_VIRTUAL_DEVICE` environment variable. For example:

```powershell
.\LoupixDeck.exe --virtual-device loupedeck-ct
```

On Linux use `./LoupixDeck --virtual-device loupedeck-ct`; on macOS use the executable inside `/Applications/LoupixDeck.app/Contents/MacOS/`. Model slugs are `loupedeck-live`, `loupedeck-live-s`, `loupedeck-ct`, `razer-stream-controller`, `razer-stream-controller-x`, and `mx-creative-keypad`. The former `LOUPIXDECK_FAKE_DEVICE` setting has been replaced.

The simulator opens automatically and mirrors the screens, LEDs, brightness, and vibration sent by the app. Click or drag a screen to touch it, scroll over a dial or the CT wheel to turn it, and click a dial or physical button to press it. On Stream Controller X and MX Creative Keypad, clicking the screen presses the corresponding key. Use the header's **Virtual device** button to reopen the selected simulator.

It works in release builds alongside real connected devices and saves to `config_<slug>_VIRTUAL.json`, separate from real-device layouts. Commands and plugins assigned to it still execute, so they can control real applications even though there is no hardware transport.

### Update notifications

LoupixDeck checks GitHub for a newer stable release shortly after it starts. The check runs in the background: no network connection, a timeout or a GitHub rate limit never delays startup or opens an error dialog; the result only goes to the log. Pre-releases and drafts are never offered.

When a new version exists, a short hint appears below the profile and workspace bar. If the window is minimized or in the tray, the operating system shows a notification instead. **Details** opens the update dialog with the release notes of every version between the installed and the latest one:

- **Update now** downloads the installer, checks it against the SHA-256 checksum GitHub publishes for the release file and only then starts it. On Windows the setup wizard opens; it closes LoupixDeck, installs the update and can start it again. On Linux, installs made with `install-loupixdeck.sh`—including the SteamOS home-folder install—run the script for the new version in a terminal window, where it asks for your password, closes LoupixDeck, installs and restarts it. If the update is cancelled or fails before replacement completes, the previous installation is started again when it is still available.
- **Later** closes the dialog and keeps the hint.
- **Skip this version** hides the hint until the next release comes out.

Installations that cannot update themselves (the portable Windows zip, package-manager or source builds) and releases without a matching installer get **Open release page** instead. An update never touches your configuration, macros, dial presets or asset store.

Turn the automatic check off under `Settings > General > Check for updates automatically`. **Check for updates** in the About dialog always works, even with the automatic check off, and also reports a version you skipped.

If a release has been published before its installer finishes uploading, the update dialog reports that it is not ready. LoupixDeck checks again every five minutes for up to an hour.

Before updating to v1.68.0 or later, keep a copy of your configuration folder. Editing commands can save them in a format older versions cannot read. See [Returning to a version before v1.68](#returning-to-a-version-before-v168) before downgrading.

### Runtime and performance

Current releases reuse images and buffers, scale decoded GIF/WebP frames to the displayed size, and avoid sending unchanged keys, side strips, and wheel pictures. These optimizations are automatic. Device animations and live updates pause while the device is off; hidden or minimized windows do no preview rendering. Animations continue through page changes where possible, and pages using the same video clip keep it playing instead of restarting it.

## First Launch

On start, LoupixDeck opens the main window first and brings supported USB devices online in the background. There is no separate splash screen. A connected device joins the window as soon as its link is ready; only devices whose links are ready appear in the device selector.

Starting with no device connected no longer opens a setup question. Even on a first start with no saved device, LoupixDeck opens the empty main window and waits for hot plug instead of asking you to choose a model. Update checks do not wait for hardware initialization. A device-less start also no longer leaves the About dialog, the Plugins window, and the update dialog unusable for the rest of the session: if no saved device context exists yet, plugging in the first device enables them without an app restart.

When several devices connect during startup, the first one that becomes available stays selected while the others join the selector. A later connection no longer takes the editor away from the device you are using.

On a fresh installation, the profile-template picker opens when the first device becomes available. Choose a template to get a working example, or cancel and build your own layout. Existing installations are not prompted. See [Profile templates](#profile-templates) for the templates and their setup requirements.

If no device is ready, the device area shows `No device connected` instead of empty profile and workspace selectors. Plug a supported deck in over USB and LoupixDeck picks it up automatically. If the deck is already plugged in, the vendor software or another program may still be holding its serial port. LoupixDeck retries a busy port with backoff and adds the device when the port becomes available, without requiring an app restart. Device actions stay disabled in the meantime, while `Quit` remains available. Starting minimized also works when no device is ready yet.

When the computer wakes from sleep or standby, LoupixDeck rebuilds the device connection and sends the current state again. Brightness, LED colours, the active touch page, and side-strip content are restored. The same state refresh happens after automatic reconnect or after you press `Reconnect` in `Settings > General`, so the display should not remain black after the link returns.

This also covers Modern Standby, hibernate, hybrid sleep, and Fast Startup, even when Windows does not report a normal resume event. After a wake, LoupixDeck keeps retrying the rebuilt connection for up to 30 seconds and retries repaint requests that have not reached the hardware. If you turned the device off yourself, it stays off rather than being switched back on by resume recovery.

If the app cannot talk to the device:

- Check that the device is plugged in directly or through a reliable hub.
- On Linux, make sure the udev rules were installed and reconnect the device.
- Open `Settings > General` and try `Reconnect`.

## The Main Window

The main window is a live editor for your connected device.

- Single-click a touch button, rotary control, or physical button to select it.
- Double-click the selected control to edit its image, text, symbol layers, states, and actions.
- Use page arrows near the device controls to move between pages.
- Use `+` and delete controls to add or remove pages.
- Edit the page name directly in the page name field.
- Open the left apps and commands panel or the right Folders panel from the header.
- Use the header buttons for `Settings`, `Macros`, `Plugins`, and `About`. For a selected virtual device, its button reopens the simulator. The Plugins window remains available even when no device is connected.
- On Windows and Linux, the header's `Quit` button asks before exiting. On macOS, use Quit in the application or menu-bar menu instead.
- On macOS the Dock icon is only shown while the window is open. Closing the window hides it to the menu bar, where the LoupixDeck icon's menu offers `Show` to bring it back and `Quit` to exit.

The header contains `DEVICE`, `PROFILE`, and `WORKSPACE` selectors alongside the action buttons. If only one device is connected, the device selector is hidden. The selectors move onto a second row when the window is too narrow. Settings, Macros, Plugins, and About have their own header buttons.

Changing profile or workspace from the header changes what the device shows and what the editor is editing. The selectors also update when a rule, command, or device button switches context for you.

Next to the `PROFILE` and `WORKSPACE` selectors there is a `⋮` button. It creates a new profile or workspace, renames the one currently selected, or deletes it after asking. A new profile or workspace is opened right away. The last profile of a device and the last workspace of a profile cannot be deleted.

The profile menu can also link an application to the active profile: pick it from the list, and the profile opens whenever that application is in front, as long as automatic switching is turned on. This creates a profile rule, which you can refine under `Settings > Profile Rules`. Remove the link from the same menu.

Switching to a device with a different physical layout resizes the main window to fit it. A maximized window stays maximized. The apps and commands panel keeps its open or closed state across device switches.

Both side panels are columns inside the main window. Opening one grows the window on that side while keeping the deck in place; if the screen edge prevents this, the window grows the other way or temporarily reduces the deck zoom. Closing the panel gives the space back. On Linux X11/XWayland, `LOUPIX_SIDEPANEL_EDGE=jump` restores the older immediate edge movement if the animated left edge causes trouble under your window manager.

### Device view zoom

Hold `Ctrl` and scroll, use `Ctrl +` / `Ctrl -`, or press the zoom strip's buttons to choose 50–300%. Click its percentage or press `Ctrl 0` to reset to 100%. The strip appears below the device while the pointer is over the window. Zooming keeps the window size and centres the device; scroll when the view no longer fits. Each device remembers its zoom for the current session and starts at 100% next time. Preview zoom does not change the image sent to hardware.

Hover a touch key to see its assigned command sequence. A key with commands but no visible artwork has a small corner dot in the editor. These hints do not appear on the physical device.

### Apps and commands panel

When a device is connected, the button at the left of the header opens a side panel with three tabs:

| Tab | What it contains |
| --- | --- |
| Commands | The same searchable command catalogue used by the button editors |
| Apps | Applications discovered on the computer, plus applications added manually |
| Dial presets | Built-in, plugin-provided, and user-created mappings for all three gestures of a rotary control, grouped by source |

Single-click a panel row to select it. To assign it, first select a compatible touch key, physical LED button, or dial and then double-click the row, or drag the row directly onto the control. An invalid target is outlined in red and is not changed. On a filled target, choose **Overwrite** or **Add to sequence**; adding keeps the existing artwork. A folder key also offers **Add to folder**. Command-picker groups stay expanded when a plugin finishes loading its menu, and the tighter rows keep more entries visible.

The Commands tab includes commands for every button type, including entries that only fit LED buttons or dials. A manual or plugin-requested refresh preserves the selected group, expanded submenus, and selected command, then scrolls them back into view. The panel lists and the folder panel scroll when their content exceeds the window height.

An application assigned to a touch key receives its launch command and, when available, an extracted app icon as an editable symbol layer. New icons use the layer defaults, including tint, gradient, outline, and shadow. Multicolour icons keep their original colours; single-colour icons take the tint. Existing keys are unchanged. A catalogue command receives its glyph and name unless it declares its own button layout. Physical LED buttons receive the command, while a dial receives the command and a side-strip label. In **Tap zones** mode a side strip accepts drops into the highlighted zone, with confirmation before replacing its content; an icon is centred within that zone. Some catalogue entries are dial-only because they configure all three rotary gestures together.

Assigning **Shell Command** or **Open Website** from the panel first asks for the command line or the web address; cancelling leaves the control unchanged. A touch key is labelled with the program name or the site, for example `notepad` or `youtube.com`. Open Website only opens `http://` and `https://` addresses; an address without a scheme is opened as `https://`.

Right-click an application in the panel to open the active profile whenever that application is in front, or to stop doing so. This is the same link as **Link application…** in the profile menu. An application whose process cannot be detected, such as a Flatpak or a program started through `Update.exe`, shows a disabled entry instead.

On Windows, the Apps tab scans Start Menu shortcuts, Microsoft Store apps, Steam libraries—including libraries on other drives—and Epic Games installations. Steam and Epic entries launch through their own launcher. On Linux, it scans XDG desktop entries, including Flatpak and Snap exports. Use the `+` button beside the app search field to add a portable program, script, or shortcut that discovery missed; hand-added entries remain after rescans and restarts. Use the refresh button to scan again.

Under `Settings > Apps`, choose the preferred layout for newly assigned apps: **Icon only** (the default), text only, or icon with text above or below. The same page sets the default **Single Instance** and **Show Running Indicator** options; both are off initially. These defaults affect new assignments. The optional indicator is a dot at the bottom left of a key: green while the app runs and orange while focused.

The Apps tab is also available inside touch, rotary, and physical-button editors and loads when first opened. Double-clicking or dragging an app adds its launch command to the selected sequence. In the touch editor this does not ask to replace the existing layers.

Linux app icons are resolved through the selected icon theme, its inherited themes, hicolor and pixmaps, then other installed themes. This includes Flatpak icon names and SVG icons, which are converted for display in the picker and on keys.

### Launching one application instance

After assigning an app from the picker or Apps panel, edit its `Launch Application` command and tick `Single Instance`. If a matching application window is already open, the button brings it to the front. Pressing the button while that window has focus does nothing. With the option off, each press launches the target as before; existing buttons keep this behavior.

`Process Name` identifies the application to find. The picker fills it with the program behind a Steam/Epic link, a desktop entry's executable, or a Flatpak id. It also resolves launcher scripts and symlinks where possible. You can correct it if the guessed name does not match the running app. Leaving it empty asks LoupixDeck to derive the name when the button runs; launcher URIs may need an explicit name. If no name can be derived, the target is launched without a single-instance check.

Window activation works on Windows and macOS. On Linux it uses compositor support on Hyprland, sway, niri, COSMIC, and KDE Plasma Wayland, or X11/XWayland. GNOME Wayland uses the **Activate Window By Title** GNOME Shell extension; Device Doctor can offer to install or enable it, or re-enable user extensions. The most recently used matching window is raised. When a running app is found but the session cannot focus its window, LoupixDeck leaves it running without launching another copy. If the process has no window, for example a tray-only app, the launcher can run again to ask that app to show itself. GNOME window activation here is separate from Profile Rules, which still fall back to `xprop` on GNOME. On KDE Plasma Wayland, Profile Rules read the focused window from KWin.

## Profiles and Workspaces

LoupixDeck organises layouts as:

`Device > Profile > Workspace > Pages`

A profile is a larger context, such as an app, activity, or setup. A workspace lives inside a profile and contains its own touch pages and rotary pages. This means one profile can hold several complete page sets without mixing them into one flat list.

For example, you might create:

| Profile | Workspaces |
| --- | --- |
| Streaming | Setup, Live, Moderation |
| Editing | Timeline, Color, Export |
| General | Home, Audio, System |

Open `Settings > Profiles & Workspaces` to manage this structure, or use the `⋮` menus in the header for the quick cases (new, rename, delete). From Settings you can:

- Add, rename, and delete profiles.
- Add, rename, and delete workspaces inside each profile.
- Activate a profile. It opens on that profile's Home workspace.
- Open a workspace so the device shows it and the editor edits its pages.
- Set a workspace as the profile's Home workspace.
- Set the Default profile that opens when LoupixDeck starts.

Drag the row handles to reorder profiles or workspaces. **Add profile** creates an empty profile; the **Import** menu offers templates, packages, Loupedeck profiles, and community profiles. Each profile/workspace row has a single action menu for its other operations.

Old layouts are migrated automatically. If you had pages before profiles and workspaces existed, they are placed in a `Default` profile with a `Home` workspace, so the app should behave as it did before.

Profiles and workspaces can also be changed from commands. The command picker has a `Profiles` group with commands such as `Activate Profile`, `Go to Workspace`, `Next Workspace`, `Previous Workspace`, and `Go to Home Workspace`. In the picker, profile and workspace choices are shown by their real names.

### Profile templates

Connect the device you want to configure, then choose **New profile from template…** in the main window's profile menu, or the template option in **Import** under `Settings > Profiles & Workspaces`. Select a template and press **Create**. It is built for that device's key grid, dials, and side displays, added as a new profile, saved, and activated. Existing profiles are kept; repeated creation gets a distinct profile name.

| Template | What to try and configure |
| --- | --- |
| Starter | Everyday media, clipboard, screenshot, clock, volume, and brightness controls; no plugin required |
| Feature tour | Two workspaces, two pages, nested folders, button states, a command sequence, typed text, a live clock, animated keys, and two dial pages with animated side displays where supported |
| Media | Current-track display, playback, track skipping, and volume; uses Media Session on Windows or MPRIS Media on Linux |
| OBS Studio | Recording, streaming, virtual camera, studio mode, replay buffer, scenes, and audio mutes; configure the OBS plugin's WebSocket connection and your scene names |
| DaVinci Resolve | Default Resolve shortcuts for playback, marks, edit tools, frames, zoom, and edit points; adjust assignments if you changed those shortcuts in Resolve |
| Home Assistant | Lights, climate, scenes, a sensor, and light-brightness dials; configure the plugin's server address and access token, then replace the example entity ids with your own |

Templates include themed page/folder wallpapers and matching side-display artwork where available. A device without dials, such as the Stream Controller X, gets a layout for its keys instead.

The picker only offers templates whose required plugins are available on the current platform. On macOS, it no longer offers a Media template that depends on the Linux-only MPRIS plugin.

Creating a template enables the plugins it uses for this device. If a required plugin is missing, LoupixDeck offers to open the Plugin Store; its assignments are already kept and enabled so they work after installation. Follow any **Restart required** message before expecting a staged plugin to run. This template workflow enables its required plugins deliberately; installing an unrelated plugin from the store still needs explicit enablement.

The first-start picker can remove the untouched empty default profile when the template takes its place, and sets the new profile as the startup profile. A profile containing your own layout is kept.

## Companion Devices

A companion group lets several connected decks share context without forcing them to show the same layout. Open `Settings > Companions`, create a group, choose one master, and add one or more companions. A device can belong to only one group. The page also shows which members are connected; identical devices that cannot report a usable serial number cannot be placed in a group when LoupixDeck cannot tell them apart.

The master owns the group's profiles, workspaces, and custom folders. A companion follows the master's profile and workspace changes—whether they come from the header, commands, or Profile Rules—but keeps its own regular touch pages, rotary pages, and round LED-button assignments inside that shared structure. Its original profiles are put aside while following and return when it leaves or the group is stopped.

On a companion, profile and workspace selectors are locked while it follows the master. Profiles, workspaces, Profile Rules, and folders are read-only; regular pages remain editable. Folder pages and keys are mirrored from the master, fitted to the companion's key count, and stored only on the master. Copy/cut of folders, folder-opening keys, and touch pages containing those keys is disabled on a following companion; copy them on the master instead. If the master is offline, the companion stays on its current context until the master returns.

Each group offers two optional navigation controls:

- **Follow pages**: `Off` lets every companion page independently; `Touch pages` follows the master's touch-page number when that position exists; `Touch and rotary pages` follows both touch and rotary positions. A companion can still page on its own between master page changes.
- **Follow into folders**: when the master opens or closes a custom folder, companions in the same workspace open or close its mirrored folder.

**Follow master page backgrounds** is a separate option, off by default. It follows the master's background, including video, side backgrounds, and an empty background. Turning it off, pausing the group, or losing the master restores the companion's own background.

The `Companions` command group is available on a master. It can move a particular companion to its next, previous, or named touch/rotary page; show every companion's start pages; change page-follow mode; pause or resume the group; and resync it. A pause lets companions switch profile and workspace independently until the group is resumed or LoupixDeck restarts. Resync rebuilds their shared structure from the master and applies its current context again.

Use the device picker's pause/resume control for a temporary pause; its hint identifies the master. **Stop group** persists across restarts and gives companions their own profiles again. **Start group** restores the existing mirrored structure. The master's `Companion.StopGroup`, `Companion.StartGroup`, and `Companion.ToggleStop` commands also work while the group is stopped.

A master's Profile Rules can also select touch and rotary pages for individual companions inside the rule's target workspace. See [Profile Rules](#profile-rules).

Deleting a profile, workspace, or folder on the master also removes the matching companion content below it. When that would discard configured companion pages or LED buttons, the confirmation lists the affected companions and content before anything is removed.

## Portable Profiles

You can move layouts between machines or devices with a `.loupixprofile` package. Open `Settings > Profiles & Workspaces` and choose **Export** in a profile or workspace's action menu, or export an individual touch/rotary page from `Settings > Pages`. The profile and workspace menus in the main-window header provide export actions too.

Every export opens a dialog where you can add a description and edit or browse for the output file. The dialog suggests a file name and remembers the folder used by the last successful export. The package includes the selected layout, its custom folders, images, and referenced macros, so the receiving machine does not need those assets prepared in advance. A whole-profile export also includes that profile's round LED-button commands and colours.

To use a package on another machine, choose the package option in **Import** under `Settings > Profiles & Workspaces`, or use either main-window header menu, then select the `.loupixprofile` file. LoupixDeck shows the package description and a preview before changing anything. Review:

- Whether the package came from a different device type or model.
- Which plugins the layout needs and whether they are installed or enabled for this device.
- Commands that cannot currently be resolved because their plugin is missing. These assignments are kept and can start working after the plugin is installed.
- Macro name conflicts. Keep the local macro (`Skip`), import under a suggested valid new name (`Rename`), or replace the local macro (`Replace`). **Skip all**, **Rename all**, and **Replace all** apply a choice to the remaining conflicts. References are updated to renamed macros.
- Companion pages included by a master. When this device leads a group, choose which local companion receives each part; otherwise only the package's main-device content is imported.

You can import as a copy, which adds a new profile or inserts a workspace/page into a chosen destination, or choose replace to overwrite an existing matching item. Replace creates an automatic backup first; that backup can be restored through the same import dialog. Replacing a profile keeps the target profile and matching workspace identities, so existing Profile Rules, macros, and companion pages remain linked wherever the imported profile still has the corresponding workspace. A warning appears if unmatched workspaces would remove companion content. An installed plugin is never enabled silently, but the preview can offer to enable an installed, disabled plugin for the current device.

The package is deliberately layout-focused. Enabled plugins, Profile Rules, app bindings, and the screensaver clip are device-wide settings and do not travel with the package. Check those settings separately on the receiving machine.

Profiles exported by v1.25.0 and later carry their LED-button row. When an older package has no such row, LoupixDeck creates the device's normal default LED buttons during import.

When a master exports a whole profile or workspace, the export dialog offers **Include the companions' own pages** if its companions have content there. This adds their touch/rotary pages and—for a profile—their LED buttons. Shared folders are already included with the master's layout. Import remaps companion targets to the selected local devices. Packages also find macros and plugin dependencies used only by rotary commands or dynamic-text layers.

### Community profiles

Open **Community Profiles** from the header, a profile/workspace menu, `Settings > Profiles & Workspaces`, or the starter picker. The catalogue from [LoupixDeck.Profiles](https://github.com/RadiatorTwo/LoupixDeck.Profiles) contains profiles, workspaces, and individual pages. By default it filters for the active device and operating system; layout-equivalent Live and Razer Stream Controller models count as compatible. **Show all devices** includes other layouts with a warning.

Use the screenshot arrows and counter to inspect multiple pictures. Downloading verifies the package against its catalogue checksum, then opens the normal import preview so you can review dependencies and the destination. A cached catalogue remains available offline; downloading a package still requires a connection.

### Importing a Loupedeck profile

For a profile exported from the Logitech/Loupedeck software, use **Import Loupedeck profile…** in the header menu or the **Import** menu under `Settings > Profiles & Workspaces` and select its `.lp5` file. This is a separate importer from `.loupixprofile` packages. Review the preview, choose the profile name and optional application link, and then import it as a new profile.

The importer brings over workspaces, touch pages, dial pages, round buttons, readable icons, and captions. On the Razer Stream Controller, dial pages are split into left/right columns with their icons on the side strips. Controls that do not fit on the target device move to additional pages at the end of their workspace.

Final Cut Pro shortcuts and supported dial actions convert to commands from the macOS **Final Cut Pro** plugin. It resolves shortcuts from Final Cut Pro's active command set, so remapping there applies without restarting LoupixDeck. The import preview offers the Store if the plugin is missing; unsupported colour wheels, 360° controls, and inspector actions remain marked as not imported. Keyboard imports use the portable `CtrlOrCmd` modifier where appropriate.

Supported conversions include keyboard shortcuts, typed text, multi-actions as command chains, page/workspace navigation, application launches, mouse clicks and scrolling, media/volume actions, audio-output switching, application-volume dials, OBS scenes, and supported Home Assistant, Spotify, and OBS plugin actions. A **Go back** action converts only when exactly one key opens that page; LoupixDeck does not keep page history.

The preview names missing plugins and lists actions that cannot be converted, with reasons. You can select and copy that list. Unsupported touch keys retain their original readable icon with a red **Not imported** placeholder; unsupported dials and round buttons remain empty. Recreate these actions manually. On a Loupedeck CT, custom wheel pages become wheel modes: each page's turn and press actions become the mode's rotate-left, rotate-right and press commands, and the page name becomes the mode label. A workspace's wheel pages are copied to every touch page of that workspace, in their original order. Pages still holding Loupedeck's default clock are skipped, and wheel screen templates other than the clock are listed as not imported (the mode keeps the automatic layout). On devices without a wheel, wheel pages are not imported. Supported plugin assignments are retained and can work after you install and enable the named plugins.

When an application link is available, enable it to open the new profile when that app is in front. If the app already opens another profile, the preview warns that selecting the link moves it to the imported profile. Automatic Profile Rules must be enabled for switching to take effect.

## Pages

Pages belong to the active workspace. When you switch workspace, LoupixDeck switches to that workspace's own touch and rotary pages.

Inside a workspace, LoupixDeck uses separate page sets for touch buttons and rotary controls.

Touch pages contain the touch grid layout. Rotary pages contain knob actions. Some devices, such as the Razer Stream Controller, can have independent left and right rotary pages.

From the main window you can quickly move between pages in the current workspace. From `Settings > Pages`, you can:

- Add touch pages.
- Add rotary pages.
- Remove pages, as long as at least one remains.
- Drag row handles to reorder pages.
- Edit a touch page wallpaper.
- Edit page-level commands.

Page rows show the wallpaper and whether it is their own, inherited, or absent. Their `…` menus contain wallpaper editing, page commands, duplicate, export, and delete.

The main pager has a **Duplicate** button beside add/delete. It copies the current touch or rotary page immediately after the original, activates it, and adds `(copy)` to the name. Commands and artwork are independent, image assets are shared, folder links are retained, and the startup-page reference stays on the original. A shared left/right rotary pager copies both visible columns. Right-clicking the pager also offers add/duplicate/delete; the name field has its own context menu.

In the page-name context menu, **Copy page** copies the complete page. **Paste page** replaces the current page, asking before overwriting content, while retaining its name, number, and existing rule/companion links. **Paste as new page** inserts a copy instead.

`Settings > General` also lets you choose the startup touch page used when the current workspace opens.

Page changes normally slide horizontally when triggered from the on-screen page buttons or page commands. In `Settings > General > Page switching`, turn off `Animate touch page transitions` or `Animate rotary page transitions` if you prefer instant page changes. LoupixDeck also falls back to an instant change when an animation is not possible, such as when the device is off, inside folders, on single-page sets, or on hardware without side displays.

To use a button as a page switch, bind it to `Toggle Touch Page by number` (`System.TogglePage(<N>)`) instead of `Go to Touch Page by number`. The first press goes to page `N`; pressing it again while page `N` is shown goes back to the page you were on before, including a page an app-switching rule opened. If a custom folder is open on page `N`, the press closes it and shows the page instead. While a plugin menu is open the round buttons are off, so they don't toggle pages then. If there is no earlier page in the current workspace, the second press does nothing.

`Cycle pages` is enabled by default in the same settings card. When enabled, next from the last page wraps to the first and previous from the first wraps to the last. Turn it off to make both touch-page and rotary-page navigation stop at their respective ends. This applies to page commands as well as the controls in the main window.

Pages have stable internal ids. Existing configuration files are migrated automatically when they are first loaded, including Profile Rule page targets that can be resolved. The visible layout behaves as before, while later page reordering no longer changes which page a saved reference means.

### Custom folders

Custom folders belong to the active workspace and can be nested without a fixed depth limit. Open the right-side **Folders** panel in the main window to manage them:

- Create a folder or a subfolder from the panel.
- Click a folder to open and edit it; double-click its name to rename it.
- Drag folders within the tree to reorder them or place them inside another folder.
- Use the search box to filter the tree.
- Drag a folder onto a touch key to assign a ready-made button that opens it.

Every folder owns one or more touch pages using the current device's real key grid. On a multipage folder the bottom-right key goes to the next page. The bottom-left key goes to the previous page, or back out of the folder on its first page. These navigation keys cannot be edited. Breadcrumbs show the open path; their pager lets you switch, name, add, duplicate, or delete folder pages. Adding a page moves any key displaced by the new navigation tile to a free slot. Opening a folder starts on its first page; returning from a child restores the parent's previous page. The panel can also return to the normal page without deleting or unassigning the folder.

Deleting a folder warns about nested folders, buttons that link to it, and affected companion content before clearing those links. On a following companion, both folder structure and folder pages are read-only mirrors of the master.

Use the built-in commands `Folder Back` to move up one level and `Close All Folders` to return directly to the normal page. `Go to Home Workspace` closes open folders too.

The folder panel header can hide the folder badge on keys for this workspace. Existing workspaces keep badges enabled. The panel's right-click menu offers the same folder operations without opening an editor.

To copy a folder, right-click it and choose `Copy`. Use `Paste as subfolder` on a destination folder, or paste onto the workspace row to create a top-level copy. The copy includes its name, all pages, and all subfolders. Keys inside it are remapped to open the copied subfolders.

You can paste into another workspace or device. The visible layout adapts to the destination's key count, while keys that do not fit remain saved. Copying a key that opens a folder also carries that folder with it: if the destination workspace lacks the folder, LoupixDeck creates a copy; if it already has it, the key links to that folder without duplicating it.

Pasting keys, dials, or folders can ask once to enable their installed plugins for the destination device. Accept to enable them immediately. Declining still completes the paste, leaving those plugins disabled; it does not install a missing plugin.

The workspace menu's **Convert to folder** copies its touch pages and folders into a chosen destination workspace; rotary pages are not included. A folder's **Convert to workspace** creates a workspace in the active profile. Both operations make a copy first, then offer to delete the original.

### Plugin folders

Some plugin commands open a temporary folder directly on the device, for example an audio mixer, an OBS scene picker, or a monitoring dashboard. The folder uses the active device's real key layout rather than assuming a 5×3 grid. The bottom-left key is reserved for Back; on 4×3 devices, entries stay within the twelve centre keys and do not overwrite the side strips.

Opening a different profile or workspace closes the current folder, including nested folders, and draws the selected layout. Leaving through the Back key instead returns to the previous folder level or the normal page. The `Folder Back` and `Close All Folders` commands work on plugin folders too: `Folder Back` goes back one plugin folder level first, and `Close All Folders` closes plugin folders and custom folders together.

A plugin folder can also supply side-strip content, dial labels, and value indicators. If it supplies none, the strips stay black. Parent folders stop updating the visible view while a subfolder is open. Changing touch pages closes an open plugin menu before drawing the new page. On a video-wallpaper page, the open folder sits on the clip's last frame.

## Touch Buttons

Single-click a touch button to select it. Double-click it to open the touch button editor.

Common button options:

- `Run while device is off`: lets the button still run while the device display is blanked by LoupixDeck.
- `Vibration enabled`: enables feedback for that button.
- `Pattern`: chooses the haptic/vibration pattern.
- `Background`: draws the selected state's background color below its layers. Turn it off to leave the key bare, so the page wallpaper shows through.
- Layers: controls what the button looks like.
- States: lets a button change between multiple visual/action states.
- Command sequence: controls what the button does when pressed.

Changes are saved when you close the editor.

### Button editor windows

The touch-button, rotary, and physical-button editors can be resized. Drag a window edge or corner if you need more room for the preview, command sequence, or settings. Each editor has a minimum size so its controls remain usable.

The command picker is wider in these editors. In the Touch Button editor, the behavior area has its own scroll bar, so a long command sequence scrolls inside that panel without pushing the main preview out of view. The color swatch remains visible beside its editor, even in tight layouts. Command rows and section headers keep a gutter beside the scroll bar, while the selected-row highlight still spans the full row. The Rotary and physical-button editors use the same clean picker layout without the old gray outer frame.

The touch button editor also has a **Parameters** tab beside **Properties** and **Commands**. It appears when a known command in the current sequence has parameters, and shows one card per such command. Text fields, key recorders where available, drop-downs, and checkboxes edit the same values as the command chip's pencil menu. Use **Commands** to add, remove, or reorder the sequence; use **Parameters** to adjust its values together.

The left panel scrolls when the window is short. The Layers list keeps a usable height, while a long **Behavior for State** section scrolls inside its own area. Image, animation, and wallpaper file pickers open in front of the editor.

### Editing and Rearranging Buttons

In v1.14.0 and later, the main window supports faster editing for buttons and side displays:

- Select a button with one click.
- Open it for editing with a double-click.
- Use `Ctrl+C`, `Ctrl+X`, and `Ctrl+V` to copy, cut, and paste the selected button.
- Press `Delete` to clear the selected button without changing the clipboard.
- Right-click a button to open a context menu with `Copy`, `Cut`, `Paste`, and `Clear`.
- Drag a configured button onto another button of the same kind. Dropping onto an empty slot moves it. Dropping onto a filled slot swaps the two buttons.
- Hold `Ctrl` while dragging to copy instead of move or swap.
- Press `Esc` while dragging to cancel the drag.

The drop-target ring previews the action before you release the mouse: green means move, amber means swap, blue means copy, and red means the drop is not valid. If a paste or `Ctrl`-drag copy would overwrite a configured target, LoupixDeck asks for confirmation first.

Dropping a button onto a folder key offers **Move to folder**, **Copy to folder**, or **Swap**. A paste or `Ctrl`-drag offers copying into the folder or overwriting the folder-opening key. Inserting searches every folder page for the first free slot; a full folder is left unchanged. These edits can be undone.

### Undo and redo

The main header has **Undo** and **Redo**. Use `Ctrl+Z` to undo and `Ctrl+Shift+Z` or `Ctrl+Y` to redo. Main-window history covers page, folder, and LED-button edits and returns to the affected context. Touch and rotary editors have their own histories; dragging a slider records one step. Undo history keeps the assets needed to restore an edit.

### Key layout templates

Use **Layout template** in the touch editor or a key's right-click menu to choose **Icon only**, **Icon + text at the top**, **Icon + text at the bottom**, or **Text only**. These templates arrange a key's layers; they are separate from the whole-profile templates.

If a template needs an icon and there is none, the symbol picker opens. The app asks before removing other layers and reports how many will be removed. A full-key background picture, dial indicators, and plugin-rendered layers are kept. Leftover layers from commands no longer assigned to the key can be removed.

Applying a template keeps existing text colours and icon tint/gradient choices. Geometry, outline, and shadow use the chosen layout and layer defaults.

**Apply to all keys on this page** applies the layout to every state of eligible keys on the visible page or open folder, with one confirmation showing the totals. Keys the template cannot handle are left as they are. Both package import and Loupedeck import offer a layout template and preview the affected-key and removed-layer counts. For `.lp5` imports, supported key labels become editable text; unmapped keys are left alone. Choose **None** to keep the imported layout.

## Button Layers

Touch buttons are built from layers. A button can contain image, text, symbol, and plugin-rendered layers.

Typical layer workflow:

1. Open a touch button.
2. Add or select a layer.
3. Use the preview to position and resize it.
4. Use the properties panel to edit color, text, size, rotation, opacity, outline, shadow, and other options.
5. Reorder layers so background images sit below text and symbols.

The editor has a live preview. Layers are useful because you can build a button from reusable pieces instead of flattening everything into one image.

The layer list shows the topmost layer first. **Move up** brings a layer towards the front; **Move down** sends it back.

### Layer selection and clipboard

Right-click the layer list or preview to copy, cut, paste, reorder, or delete layers. `Ctrl+C`, `Ctrl+X`, `Ctrl+V`, and `Delete` act on layers while no text field has focus. Copies work between buttons, states, dials, strips, and devices and receive independent names. Indicator and live layers can only be pasted into destinations that support them.

Use `Ctrl`/`Shift` in the layer list, or `Ctrl`-click in the preview, to select multiple layers. Copy/cut/paste/delete, reorder, arrow-key movement, and dragging apply to the selection. Properties and resizing apply to the clicked layer. With the preview or layer list focused, arrow keys move by one pixel, or ten with `Shift`, respecting an enabled snap grid. Editor zoom supports `Ctrl++`, `Ctrl+-`, `Ctrl+0`, and `Ctrl`+mouse wheel.

Double-click a text layer to focus and select its text field. A new text layer takes the assigned app's name when available. Its layer name follows text edits until manually renamed; runtime text updates do not rename it.

### Layer defaults

Open `Settings > Appearance > Layer defaults` to set defaults for new layers. Text defaults cover size, position, style, and font. Image/symbol defaults cover size and position; symbols also support tint/gradient, outline, and shadow. Each group is opt-in and initially off. Scaling adapts defaults to the destination key. A layer's **Use as default for new layers** context action saves its settings here. Existing layers keep their appearance. Default positioning applies to standalone layers; captions stay with their icon layout.

### Text fonts and live values

Each text layer has a font picker with **Default** followed by installed fonts. **Default** keeps the earlier Liberation Sans appearance. Choose the initial font for new layers under `Settings > Appearance > Layer defaults`. That choice is copied into each new layer; changing it later does not restyle existing layers. Fonts are selected from this machine's installed families, so make the required fonts available when moving a profile to another computer. Missing glyphs can fall back to system fonts, including emoji; text wraps within its layer.

Touch keys can show values reported by plugin commands through an **Indicator** arc and text layers. Use **+ Indicator**, then style its track, fill, thickness, angles, and rounded ends. For text, **Text source** offers **Own text**, **Value**, or **Value detail**. The editor uses a sample when no live value is available so you can style the result. Plugin commands may create these ordinary layers and a background colour on assignment, and declared button states can each have their own initial layers. Existing artwork is kept.

### Symbols, SVG images, and custom icon packs

The symbol picker has a source selector for **Curated**, **Material Design Icons (all)**, and **Material Design Light**. The full MDI source includes more than 7,000 icons, with search matching aliases and tags as well as names. The picker remembers the last source used. New symbol layers keep the icon's aspect ratio; existing layers retain their previous appearance. You can also select SVG files directly for ordinary image layers.

To add your own icons, use the picker's add-folder button and select a folder containing SVG or image files. Its pack appears after the built-in sources. Subfolders are scanned recursively; SVG, PNG, JPEG, WebP, BMP, and ICO files are supported. ICO files can also be selected for ordinary image layers. Categories come from subfolders or optional per-icon JSON side files containing `categories` and `tags` arrays. Search matches the file name, folder, and tags.

Selecting a pack icon copies it into LoupixDeck's asset store. Moving the source folder or removing the pack from the picker therefore does not break buttons already using it. Removing a pack only removes its registration; it leaves the source folder intact. Single-colour icons take the symbol tint and gradient, while multicolour icons keep their own colours. Change **Keep original colors** in the properties panel to override that choice.

If a folder is missing, empty, or contains only icon fonts, the picker explains the problem. Use individual SVG or bitmap files rather than font-only packs. Large packs load thumbnails in the background while the picker is open.

**Recently used** keeps the last 24 symbols across devices. This list is local UI history and is not exported in profiles or saved in device layouts. Raster icons show their pixel dimensions in the picker. Images larger than 256 pixels are downscaled when copied from an icon pack into the asset store; the source files stay unchanged. Older oversized assets are scaled in memory without rewriting them.

### Plugin-provided button layouts

Plugins can declare the initial layers for their commands, including icon-only, caption-only, custom layers, or no extra layers when the command draws the complete button itself. Assignment from the actions panel follows that layout. In the editor it is applied when adding the first command to a button with no layers yet. Plugin-supplied SVG and bitmap assets are copied into LoupixDeck, and the generated layers can be edited normally.

Animated plugin commands appear immediately in the editor, and removing them clears their drawing. Moving or hiding a plugin layer is retained if its plugin is temporarily disabled or missing. Two keys with the same plugin command can keep separate state when the plugin uses the host's per-button identity, for example for independent paging tiles.

### Animated image layers

An image layer can also show an animation. This is a property of a normal image layer, not a separate layer type: choose an animated source for an image layer and the button plays it in a loop.

- GIF and animated WebP sources are stored as-is.
- Video files (MP4, MOV, and similar) are converted once, at import time, into a small button-size looping GIF. This import step needs `ffmpeg` on your system `PATH`.
- Animated image/video content can also be used on side displays on devices that have them.
- Video import keeps the source aspect ratio. On square touch buttons, video is letterboxed inside the button. On tall side strips, video is scaled to the strip height at full width, so it stays centred instead of being squashed.
- Playback itself does not need `ffmpeg`. Frames are decoded once and cached, so animated buttons stay light at runtime.

Text and symbol layers can still sit on top of an animated image layer.

Plugin-rendered layers normally belong to the command that created them and are removed by unbinding that command. If an old render leaves behind a plugin layer whose command is no longer bound to the button, you can select and delete that leftover layer in the editor.

## Button States

Touch buttons can have multiple states. State-capable physical/LED buttons use the same model, with a per-state LED color instead of touch layers. This is useful for toggles, mode buttons, and buttons that should visually change after being pressed.

In the touch button editor you can:

- Add a state.
- Duplicate a state.
- Move states up or down.
- Set the default state.
- Delete a state.
- Give each state its own layers and command sequence.

Each state also has its own background color and `Background` checkbox. When enabled, the color covers the page wallpaper on that key. When disabled, the wallpaper shows through; if the page has no wallpaper, the key is shown as black in both the app and on the device. Existing configurations are migrated automatically: a deliberately chosen color stays enabled, while an untouched default background stays visually unchanged.

The `Transition after press` setting controls what happens when you press the button:

- Stay in the current state.
- Move to the next/previous state.
- Jump to a specific state.
- Return to the default state.

The transition is applied immediately at press time, using the state that was active for that press. The command sequence then continues running separately. This means a long macro, a macro with a delay, or an endless repeat loop does not keep the old visual state on screen until the command finishes. It also prevents a late transition from undoing a newer press. For example, a start/stop macro pair now changes state and works in two presses, even when one macro keeps running.

Some plugin commands declare the states they need. Assigning one creates the declared state structure and switches the button to externally controlled state changes. A plugin that reports per-button state uses that button's parameters, so two keys for different OBS scenes or sources can show different states. State is refreshed on assignment, when the editor closes, and when the plugin reports a change, including for inactive workspaces. Pasted buttons receive their current live state immediately.

A dropped stateful command keeps the artwork created by that drop instead of reusing the previous command's state icons. Dropping a command without declared states keeps the old states as ordinary editable states. A plugin can also fill the starting caption from a parameter, such as the scene name; this becomes normal editable text.

While the command manages the states, the state list, names, order, default, transitions, and reset rules are locked and the editor shows `States are managed by the assigned command`. You can still select each state and edit, move, hide, or arrange its layers. Removing or replacing the owning command asks whether to keep the generated states as normal editable states or discard them and return to a single state. Closing that prompt keeps the states. Editing only the command's parameters does not repeatedly ask to keep or discard states.

For LED buttons, **Reset to default on workspace change** is off by default and separate from resetting on restart. Switching workspaces can therefore either keep a selected state or return to its default. If an older version already overwrote a default state's command during restart, updating cannot recover that lost assignment; assign the command again.

The **Button States** command group sets or resets touch and LED states, including targets on other buttons. Choose a state by name or number; a matching name takes precedence. Reset commands can target one button or all buttons. Live S dial labels have corresponding set/reset commands; see [Live S dial labels](#live-s-dial-labels).

## Commands and Command Sequences

Most controls use command sequences. A sequence is a row of one or more commands that run in order.

To assign commands:

1. Open a touch button, physical button, rotary control, or page command editor.
2. Select the command strip you want to edit.
3. Open the command picker.
4. Select a group in the slim rail on the left: `Core`, `Macros`, or `Plugins`.
5. Select a command in the list on the right. Plugin sub-groups still open inline when needed.
6. Press `+ Add` in the footer to insert the selected command, or double-click/press `Enter` on a command as a shortcut.
7. Use the edit icon on a command chip to set parameters.
8. Drag chips to reorder them.
9. Use remove or clear to delete commands.

The picker shows the selected group's commands at full panel height. Rows use a compact two-line layout with an accent bar and separators. The footer identifies the selected command; `+ Add` stays disabled until a command is selected. Search with `Ctrl+K` still filters across all groups, including nested plugin commands, and shows each result's group path.

Plugin commands appear in the order in which the plugin registers them, so related toggle and one-way actions can stay together instead of being sorted arbitrarily.

Built-in command groups include:

| Group | Examples |
| --- | --- |
| Pages | Next/previous touch page, next/previous rotary page, go to page number, left/right rotary page commands on devices with side displays |
| Profiles | Activate profile, go to workspace, next/previous workspace, go to Home workspace |
| Other Devices | Switch profiles, workspaces, or pages on another device |
| Button States | Set/reset touch, LED, and Live S dial-label states |
| Macros | Type text, key combination or sequence, mouse click or scroll, keyboard-plus-mouse, Windows virtual desktops, run a named macro, stop macros |
| Shell | Run a shell command; open an HTTP or HTTPS website in the default browser |
| Button Control | Update a touch button at runtime, remove a named layer |
| Device Control | Device off/on/toggle/wakeup, toggle main window |
| Dynamic Text | Clock |
| User Macros | One entry per macro you create |
| Plugin groups | Commands supplied by installed plugins |

Some commands have parameters, such as a page number, key combination, date/time format, shell command, or target button index. Parameter fields appear in the command chip editor, opened with the pencil icon on the command chip.

For touch buttons, the [Parameters tab](#button-editor-windows) offers the same fields for the whole sequence. Empty text parameters stay empty and do not shift later values into the wrong parameter.

For the `Shell Command` chip, the chip label follows the command text while you edit it. If the field is empty, it returns to the `Shell Command` placeholder.

### Copying commands and preserving parameter values

Right-click a command chip to copy, cut, duplicate, remove, or paste after it. Right-click empty sequence space to paste at the end or copy the whole sequence. Click, `Ctrl`-click, and `Shift`-click select commands; copying a selection keeps its order and settings across devices and gestures. Tooltips show parameter values, shortened when needed, including on LED buttons and dial gestures.

In v1.68 and later, commands assigned or edited through the command editors, dial quick menu, presets, panel, and clipboard retain each parameter separately. Commas, parentheses, `&&`, leading/trailing spaces, and trailing empty lines remain part of the value. Enter text in the command's parameter fields rather than building a command string yourself. Macro variable substitution happens separately within each parameter, so a value containing a comma does not become extra arguments.

Older string assignments still load and remain unchanged until edited. Fields that explicitly accept raw command text—page wrappers, a macro's Command step, and a text layer's dynamic command—still use the legacy syntax and its separators. Those fields do not gain exact parameter handling merely by running a newer version. For backup and downgrade implications, see [Files and Backup](#files-and-backup).

### Commands for other devices

The **Other Devices** group is available for every button type and can target another device's profile, workspace, or page, including saved devices currently offline. An inactive target does nothing. Selecting a workspace in a different profile activates that profile as well. A following companion's locked profiles and workspaces are omitted. The **Profiles** group also has **Last Profile** to return to the previous profile.

`Open Website` accepts only `http://` and `https://` addresses and uses the system's default browser. If you omit the scheme, LoupixDeck adds `https://`. Other schemes are refused so the command cannot act as a general application launcher.

Shell commands start in your home directory, not in the LoupixDeck installation folder. Use absolute paths when a command refers to a program or file in a particular location; relative paths are resolved from your home directory.

The application picker in the touch editor lists manually added programs first. Use its **+** button if the scan missed an application. On Linux, application/file launches now handle paths containing spaces correctly.

In v1.17.0 and later, commands can provide their own default settings. When you add such a command, its settings popup is already filled with sensible values. You can still change those values for that one button, knob direction, physical button, or page command. Existing assignments are left as they were.

### Direct keyboard and mouse commands

The `Macros` group contains input commands that can run directly from any compatible touch key, physical button, dial gesture, or page command. You do not have to create a named macro first.

| Command | Use |
| --- | --- |
| Mouse Click | Click `Left`, `Right`, `Middle`, `X1`, or `X2` at the current pointer position |
| Mouse Scroll | Scroll the wheel; positive values scroll up and negative values scroll down |
| Keyboard + Mouse | Hold one or more keys while clicking a mouse button or scrolling |
| Key Combination | Press one chord, such as `Ctrl+Shift+S` |
| Key Sequence | Play several chords in order, such as `X, Alt, Ctrl+C` |
| Paste Text | Paste multiline text through the clipboard, then restore its previous contents |
| Previous Desktop / Next Desktop | Switch Windows virtual desktops; these two commands are Windows-only |

Use the record button beside the relevant parameter to capture a key combination, a sequence of combinations, or the modifier keys for `Keyboard + Mouse`. In sequence recording, press the chords one after another; `Undo Last` removes the most recent chord before you save. Key sequences insert a short gap between steps, and ordinary combinations are held briefly so applications can recognise them reliably. Mouse buttons X1 and X2 work with the normal Windows and Linux input backends and with the optional Windows Interception backend.

While recording one combination, the dialog also lists shortcuts. Everyday chords such as Copy and Save are written with `CtrlOrCmd`, so the same profile works on Windows, Linux, and macOS. Below those, the dialog lists shortcuts already set on this computer: KDE Plasma reads its global shortcuts, Windows reads a hotkey stored in a Desktop or Start menu shortcut, and macOS reads the All Applications menu shortcuts. Choosing a row fills the combination; Save still confirms it.

## Rotary Controls

Single-click a rotary control to select it. Double-click it to open its editor.

Each rotary control can have separate command sequences for:

- Rotate left.
- Rotate right.
- Button press.
- Strip tap: on a device with side strips, a tap on the knob's segment of a side strip in `Dial labels` mode. Left empty, the tap keeps its previous behavior, such as muting an audio segment. Set the strip style row's `Look` to `Strip tap button` to make the segment look and update like that command's touch key, for example a plugin's like toggle; a command that draws no key image keeps the dial look.

The **Turn** choice under the title sets how far one detent goes. **Default** is one step per click. **Slow 1/2** and **Slow 1/3** wait for two or three clicks in the same direction before one step; a pause or a change of direction starts that count again. **Fast 2x** and **Fast 3x** repeat the step on every click. **Accelerate** stays at one step at a normal pace and repeats it, up to ten, when the dial is spun quickly. **Invert direction** swaps left and right. A profile saved before this choice existed keeps one step per click, and saving it again leaves the new fields out while they stay at those defaults. The same choice applies to the CT centre wheel. A plugin that has taken over the dial, an open plugin folder, and the wheel's mode menu still follow the raw turn.

### Adjustment commands

A plugin adjustment command controls the whole dial: turning changes its value and pressing runs the plugin's reset action, such as resetting a value or toggling mute. Assign it to one turn direction; an empty opposite direction and an empty press slot borrow that command. An explicitly assigned gesture keeps its own action. Ordinary commands keep their normal separate-gesture behavior.

Fast turns pass the scaled tick count as one adjustment rather than replaying a plain command for each detent. The Turn choice above is what scales that count. On a device with side strips, a command that reports a scale value shows a bar (or an arc, see below) and value text. A text-only value keeps a caption without a bar. Changes made in the external application also refresh the dial when the plugin reports them.

Plugins may supply one-time migration rules for old per-gesture bindings. Matching dials across profiles and workspaces are rewritten to the new command, with a backup at `<config>.premigration.<timestamp>.bak` before saving. A failed migration leaves the file unchanged, and a completed rule is not rerun if you later rebuild a binding manually. Dials that do not match the rule are kept.

### Command groups

Some plugins offer command groups that configure a whole rotary in one step. In the rotary editor's command picker, a group entry is marked with a violet `Group` badge and a tooltip.

- Double-click the group to fill all three rotary slots at once: counter-clockwise maps to rotate left, clockwise to rotate right, and the click maps to press.
- Dragging the group onto the strips does the same. Dropping it anywhere applies the whole mapping, while a plain command drops into a single slot.
- Slots that the group does not define are left untouched, and every command can still be reassigned individually afterwards.

### Quick menu and dial presets

Right-click a dial in the main window to configure it without opening the full editor. The menu has separate submenus for `Turn left`, `Turn right`, and `Press`, each backed by the full compatible command catalogue. Use `Remove` to clear one gesture, or `Advanced settings…` to open the complete rotary editor. Clearing the final assigned gesture also clears the dial's side-strip label.

The `Presets` submenu applies a related set of rotary gestures in one step. Built-in presets cover touch-page navigation, rotary-page navigation, workspaces, display brightness, the mouse wheel, and—on Windows—virtual desktops. A preset can leave one of the three gestures empty.

Use `Save this dial as a preset…` to store the current dial under a name. User presets are shared across devices and profiles, appear in the main window's `Dial presets` panel, and can be renamed or deleted there. Built-in presets cannot be edited or removed. Applying a preset copies its commands to the dial; renaming or deleting that preset later does not change dials that already use it. Presets can be applied only to dials.

An enabled plugin can contribute presets for its own commands. The quick menu and action panel group presets under **Built-in**, each plugin's name, and **Yours**. Plugin presets are read-only: you can apply one, but not edit, rename, or delete it. They are read again whenever a preset surface is built, so presets can appear or disappear with live plugin state or after a device is connected, without restarting LoupixDeck. Applying one still copies its commands once; the configured dial does not keep a link to the plugin preset.

Indicator layers and value text work on touch keys too. A plugin command that reports a value (a usage gauge, a level) can be drawn by the key's own layers: add an indicator layer with `+ Indicator`, or set a text layer's *Text source* to `Value` or `Value detail`. Such commands usually bring these layers along when you assign them, and you can restyle each one like any other layer. While the command reports no value, these layers draw nothing.

On the Loupedeck CT, the centre wheel's own screen can also be restyled: right-click the wheel and choose `Edit appearance…` to edit it as a layer canvas, with an arc indicator layer and text layers that show the wheel's label and value. See [Loupedeck CT: Wheel Screen Appearance](CT_WHEEL_APPEARANCE.md).

For devices with side strips, each knob can also have a strip label. On the Razer Stream Controller, open a side strip and choose its mode for the current rotary page:

- `Dial labels` shows the adjacent knobs as separate labelled sections.
  The rotary editor's strip style row adds an `Icon` from the symbol picker (a symbol, or an icon pack image such as an app logo, which keeps its own colors unless it is single-colored), switches the `Indicator` from the default `Bar` to an `Arc` gauge, hides the value text with `Show value` while keeping the indicator, and sets an `Accent color` for the indicator fill and the icon. With an icon, the value text sits below the arc or between the icon and the bar; a knob without a value shows the icon with its label underneath. Knobs with none of these set look as before.
- `Tap zones` uses the layer canvas for static or animated content and independently assigned touch zones.
- `Plugin override` lets you choose an installed plugin provider to draw the whole strip.

A plugin override may be static or animated. Animated providers are paced by LoupixDeck's display scheduler per side. If a selected provider is unavailable, choose an installed provider again or switch back to `Dial labels` or `Tap zones`. Older versions called those modes `Segmented` and `FreeDraw`.

In **Tap zones**, value/indicator layers follow the neighbouring top, middle, or bottom dial. **Text source > Dial label** shows that dial's label and is also the name of the label source on the CT wheel. The preview identifies the linked dial and warns when it has no rotation command. Controls that do not apply to the chosen strip mode are hidden.

**Zone dividers** creates ordinary editable boundary layers: you can restyle, move, or delete them. Turning it off removes the generated dividers. Tap zones also receive configured vibration feedback.

Devices with separate side displays also offer left and right variants of the rotary page commands. Use the normal `Next Rotary Page`, `Previous Rotary Page`, or `Go to Rotary Page` commands when you want both rotary columns to move together. Use the left/right variants when you want to page only one side.

Use rotary controls for repeated actions such as volume up/down, scene switching, light brightness, timeline navigation, zooming, or page changes.

For device brightness, use `Brightness Up` and `Brightness Down` from the `Device Control` group. A common setup is to put `Brightness Down` on rotate left and `Brightness Up` on rotate right. Each command has a `Step` setting, pre-filled with `5`, which controls how much brightness changes per rotary click. Brightness is clamped to the 0 to 100 range.

### Live S dial labels

For a Live S rotary page, enable **Enable dial labels (Live S only)** in `Settings > Pages`. It is off by default. Labels overlay the touch keys next to the dials. On first enablement, choose whether to keep those keys' content clear of the labels; this reflows the display without rewriting the keys and can be reversed.

Double-click a label to edit its vertical text and states in the label editor. Its context menu offers edit/copy/cut/paste/clear for labels only. **Set Dial Label State** and **Reset Dial Label States** control the active state from commands.

### Loupedeck CT centre wheel

The CT's centre wheel is configured per touch page and follows profile, workspace, and touch-page switches. Double-click it in the device view, or choose **Advanced settings…** from its right-click menu, to set rotate-left, rotate-right, and press commands in the rotary editor. Turning runs the turn commands; a short tap on the round screen runs the press command. Adjustment commands can show a live value arc and text instead of only a label.

Each page can have multiple wheel modes. Use the wheel pager below the device to select, add, delete, and label modes. On the hardware, swipe up/down on the wheel screen to open the mode menu, turn the wheel or keep swiping to highlight a mode, and tap to select it. The menu closes after a few idle seconds. A horizontal swipe changes workspace: left goes to the next workspace and right to the previous one.

Choose **Edit appearance…** from the wheel's right-click menu or use the brush button in the wheel-modes bar. Each mode can have its own canvas with indicator, text, symbol, image, and animated-image layers. The round 240 x 240 display hides the square canvas's corners. The appearance editor has no button states, haptics, or command sequence; turn/press actions remain in the rotary editor.

Style the indicator's track/fill, thickness, angles, and rounded ends. Text sources include **Own text**, **Dial label**, **Value**, **Value detail**, and **Dynamic text command**. Dynamic text follows the selected command's update interval and plugin refreshes. An image-command layer can show a rendered command such as **Analog Clock**. GIF, WebP, and video layers play on the wheel; wheel video imports retain up to 30 fps and need `ffmpeg`. Animation pauses while the mode menu, screensaver, or device-off state is active.

On an unsplit wheel, **Reset** restores the default appearance layers, and **Use automatic layout** removes this mode's custom canvas to return to the automatic label/value display. On a split wheel, Reset affects the selected surface instead. Copy/paste and exported profile packages carry the canvas. See [Wheel Screen Appearance](CT_WHEEL_APPEARANCE.md) for detailed layer behavior.

A plugin can take over wheel rendering and claim touches or swipes. If it claims a gesture, the normal tap, workspace swipe, or mode menu does not run for that gesture. A renderer that declines or fails falls back to the normal appearance.

#### Split wheel segments

The wheel's `Split screen` selector can divide each mode into horizontal top/bottom halves, vertical left/right halves, four diagonal (X) sectors, or four cross (+) quadrants. Each segment has its own press sequence and appearance. Rotate-left/right commands, swipes, and the mode menu remain shared by the wheel.

Choose a split using the zone icons in the appearance editor. Tabs above the preview select a segment or `All segments`; clicking a segment in the preview selects it too, and hovering shows its hit area. Style segment text, images, animations, and live layers just as on the unsplit canvas. The adjacent divider toggle hides or shows the lines between segments.

The `All segments` surface holds layers spanning the whole wheel, such as a background, ring, or logo. In its layer list, move a layer above or below the `Segments` marker to place it in front of or behind the segments. These shared layers do not have separate press commands. The rotary editor shows both turn sequences at the top and the press/segment sequences beneath them in a grid.

Copy/paste carries the split and its artwork; clearing a wheel mode removes them. A mode with `Not split` behaves like an older unsplit mode. See the [wheel appearance guide](CT_WHEEL_APPEARANCE.md#split-wheel-surfaces) for the surface and reset controls.

## Physical Buttons

Physical buttons are edited similarly to touch buttons, but without the touch-screen layer editor. Double-click a physical button in the main window, then assign one or more commands.

On a new Loupedeck CT profile, Home opens that profile's Home workspace, Undo sends Ctrl+Z (Command+Z on macOS), Save sends Ctrl+S (Command+S on macOS), and Enter sends Enter. The keyboard key runs `On-screen keyboard`. A–D send the arrow key printed on them (Up, Down, Left, Right), and E sends Esc. Fn has no command, so it shifts the other controls. Most keys also come with an fn binding: fn+1 sends Tab, fn+6 Space, fn+7 Delete, fn+8 Backspace, fn+Undo redoes (Ctrl+Shift+Z), fn+Save saves as (Ctrl+Shift+S), and fn+A, B, C, D and E send Ctrl+A, Ctrl+X, Ctrl+C, Ctrl+D and Ctrl+V (Command on macOS). Every key starts lit: the round keys blue, Home green, Undo orange, Save yellow, the keyboard key red, Enter and Fn white, and A–E cyan. A profile that already has one of those keys keeps it as saved, including no command. The on-screen keyboard command shows or hides the desktop's own keyboard. On Linux it uses a standalone keyboard when one is installed (`wvkbd-mobintl`, `onboard`, or `florence`), because that appears as a window. Otherwise it toggles KDE Plasma's virtual keyboard, which shows when a text field is focused and only if Plasma has a keyboard backend. On Windows it toggles the On-Screen Keyboard. On macOS it toggles Keyboard Viewer. The same command can be assigned to any other control.

On a Loupedeck CT, either fn key shifts the other controls while it has no command of its own. Hold, the default, runs a control's fn binding only while fn is down. Latch, chosen in that fn key's editor, keeps the shift on until fn is pressed again. The fn key is drawn lit while the shift is on, and each shifted control shows the command the next press runs. The tooltip of a shifted control names its fn binding too, with the parameter values. A control that stores an fn binding is marked. Changing workspace turns the shift off. An fn key that already has its own command keeps that command and does not shift. Edit fn binding, in a control's editor, sets the shifted sequence for a key, a knob (turn, press, and strip tap), a physical button, or a wheel segment. Commands on a free-draw side strip's segments stay as they are.

While the shift is on, the LED buttons show which of them have an fn binding: those light in the fn binding colour (violet unless you pick another in the fn key's editor), and the others go dark until the shift ends. When the centre wheel, one of its turns, or one of its segments has an fn binding, the wheel screen shows a ring in the same colour along its edge. By default a dark button still runs its normal command. Turn on Dark buttons do nothing while fn is on, in the same editor, to skip them instead. Knobs, touch buttons, and the wheel are not affected by that option.

With Both fn keys together lock fn turned on in the fn key's editor, pressing both empty fn keys at the same time locks the shift on, and both fn keys light red. While the lock is on, swipes on the centre wheel do nothing, so turning the wheel cannot switch its page or mode by accident. Taps on the wheel still work. Press both fn keys together again to unlock. The lock stays on across a workspace change. New profiles have this option turned on. Profiles that existed before keep it off until you turn it on.

Device Control also has commands for the wheel screen, listed only for a device with a centre wheel: Disable, Enable, and Toggle Wheel Swipes block or allow swipes while taps keep working, and Disable, Enable, and Toggle Wheel Touch block or allow every touch on the wheel screen. Put them on any control or in a command sequence. What they set lasts until the app restarts.

On Loupedeck Live, Loupedeck CT, and Razer Stream Controller, the settings-window title uses the round-button number printed on the hardware. This is a display label; saved assignments and internal button indices are unchanged.

On devices with round LED buttons, their commands, states, and colours belong to the active profile. Switching profiles repaints that profile's LED row; switching workspaces within the same profile leaves it unchanged. Existing configurations are migrated by copying the former shared LED row into every existing profile. A newly created profile starts with dark LED buttons until you assign them.

Good uses include:

- Global navigation.
- Stop macros.
- Toggle device display.
- Switch pages.
- Trigger OBS, audio, or lighting commands.

## Macros

Open the macro editor with the `Macros` button in the main-window header.

Macros are reusable sequences. After creating a macro, it appears in the command picker under user macros and can be assigned to buttons, knobs, or page actions.

### Macro basics

In the macro editor you can:

- Add and remove macros.
- Rename macros.
- Choose what happens when a macro is triggered while already running.
- Add, edit, reorder, duplicate, copy, paste, and delete steps.
- Test a macro after a short countdown.
- Record real key presses where recording is supported.
- Set a global stop hotkey.

### Execution modes

The editor describes these modes:

| Mode | Meaning |
| --- | --- |
| Run Once | Ignore new triggers while the macro is already running |
| Restart On Trigger | Cancel the current run and start again |
| Allow Parallel | Let multiple copies run at the same time |

### Macro steps

Available step types include:

| Step | What it does |
| --- | --- |
| Type Text | Types text |
| Paste Text | Pastes text through the clipboard with an optional paste-key combination |
| Key Combination | Sends combinations such as `Ctrl+Shift+Esc` |
| Key Down / Key Up | Holds or releases a key |
| Delay | Waits for a number of milliseconds |
| Mouse | Clicks, presses, releases, moves, or scrolls |
| Command | Runs a LoupixDeck command |
| Set Variable | Stores a value for later use |
| If / Else / End If | Runs steps conditionally |
| Wait For | Waits until a condition becomes true, including until the triggering button is released |
| Prompt | Asks for a value while the macro runs |
| Repeat Start / Repeat End | Repeats a block of steps |

Prompts and variables allow more flexible macros. For example, a macro can ask for a name, store it, and then type text that includes that value.

Use **Operating system is** in a condition to branch for Windows, Linux, or macOS. `CtrlOrCmd` sends Ctrl on Windows/Linux and Command on macOS; `CmdOrCtrl` and `ControlOrCommand` are aliases. The portable modifier works in key combinations, sequences, keyboard/mouse commands, and macro steps.

**Paste Text** is useful for long or multiline text. It temporarily places the text on the clipboard, pastes it, then restores the previous clipboard contents. Windows preserves all formats and excludes the temporary text from clipboard history; Linux and macOS preserve text, files, and images. The macro step defaults to `Ctrl+V`/`Cmd+V`; choose another paste chord, such as `Ctrl+Shift+V` for a terminal. The standalone command also has a multiline text editor.

### Holding a key while the button is held

The **Wait For** step offers the condition **Trigger button released**, which pauses the macro until you let go of the button or touch that started it:

1. **Key Down** with the key you want to hold, for example `Ctrl`.
2. **Wait For** with condition **Trigger button released** and timeout `0`.
3. **Key Up** with the same key.

The key is now held for exactly as long as you hold the button. To repeat something while the button is held, put the steps in an infinite **Repeat** block and add a **Wait For** on **Trigger button released** with **Negate** enabled, a short timeout, and **On timeout: Fail**. Releasing the button ends the macro, and any key it still holds is released automatically.

This condition needs a real button press. When a macro is started another way, for example with the Test button in the editor, from a hotkey, or by a plugin, it counts as released and the wait continues immediately. A press whose release never arrives, for instance because the device was unplugged, counts as released after 30 seconds so no key can stay stuck.
### Key names

Key Combination, Key Down and Key Up take key names joined with `+`, for example `Ctrl+Shift+Esc`. The easiest way to fill them in is the **Capture** button next to the field: press the keys and LoupixDeck writes them down for you.

A key can be named in two ways:

- By the character it types, such as `Ü`, `Ä`, `ß`, `#` or `+` — so `Ctrl+Ü` and `Ctrl++` work. These are resolved through the keyboard layout that is active when the macro runs, which means the macro follows the layout rather than a fixed position.
- By its position on the keyboard, using the US legend: `Semicolon`, `LeftBracket`, `Minus`, `Oem102`, `Num5`, `PrintScreen`, `F13`. These always hit the same physical key, whatever the layout. Capture uses them for keys that type no character, such as the dead keys `^` and `´`.

Both spellings can be mixed in one combination.

The **ⓘ** button next to Capture opens a list of every key name that works on your system, grouped by kind and with the alternative spellings that mean the same key. The list stays open while you keep editing the macro, and its text can be selected and copied.

Media, volume, browser and launcher keys have names of their own: `PlayPause`, `NextTrack`, `PrevTrack`, `MediaStop`, `Mute`, `VolumeUp`, `VolumeDown`, `BrowserBack`, `BrowserForward`, `BrowserHome`, `LaunchMail`, `LaunchCalculator` and friends. On Windows these keys usually cannot be recorded with Capture, because the system reports them to applications in a different way than ordinary keys — type the name into the field instead. Note that `Pause` is the Pause/Break key; the media key is `PlayPause`.

### Macro input backends

On Windows, normal macros use `SendInput`. LoupixDeck can optionally use the Interception driver for applications that read raw input.

With the standard Windows backend, the final key press of a combination and every release are sent as one batch. This prevents a modifier such as `Win` from remaining held when the shortcut brings an elevated window to the foreground.

On Linux, macro execution uses `uinput`; recording may need access to `/dev/input/event*`.

On macOS, keyboard/mouse injection uses `CGEventPost` and requires Accessibility permission. The optional Interception backend is Windows x64 only.

## Dynamic Text

**Analog Clock** in the **Dynamic Text** group draws a clock face on a touch key. Set its `Seconds` parameter to `false` to hide the second hand; `DynamicText.AnalogClock(false)` is the equivalent command string. On a CT wheel canvas, choose it as an **Image command** layer. This draws an image rather than returning clock text.

Dynamic text commands provide text that updates automatically. The built-in clock command updates once per second.

A typical use is:

1. Add or select a text layer on a touch button.
2. Assign a dynamic text command such as `Clock`.
3. Set the format parameter if needed.

The default clock format is `HH:mm:ss`. You can use .NET date/time format strings such as `HH:mm`, `yyyy-MM-dd`, or `ddd HH:mm`.

Plugins can add more dynamic text providers, for example now-playing information, sensor values, or app state.

## Wallpapers

Touch pages can have wallpapers. Go to `Settings > Pages`, then use the wallpaper edit button for the page.

With no image or video selected, **Edit Wallpaper** offers a generated background: solid colour, linear gradient with an angle, or radial gradient with centre/radius controls. Add an optional middle colour or vignette. Generated backgrounds work on the main panel and the Razer's left/right panels and follow normal inheritance. An image or video takes precedence; removing it reveals the generated fill again.

**Copy page background** and **Paste page background** are available in Settings page menus and a touch page's name menu. They copy the resolved background, including an inherited image, video, generated fill, and placement, without changing keys. Pasting asks before replacing a page's own background.

**Inherit wallpaper from previous pages** is on by default. A page without its own wallpaper uses the nearest earlier page that has one. A folder starts looking from the page it was opened from. Turn inheritance off to make each page show only its own wallpaper. New pages and folders do not receive a copied wallpaper; the Settings thumbnails show the resolved inherited image. Wallpaper edits update the device immediately.

Wallpapers are separate from button layers. They are best for page-wide context, such as a color theme, app logo, or background image. Button layers still sit on top.

The main wallpaper can be a still image or a video clip. Select the main panel in `Edit Wallpaper`, press `Select`, and choose an image or a supported video such as MP4, WebM, MOV, MKV, M4V, or AVI. Video wallpaper options include frame rate, opacity, and three fitting modes:

- `Fit` preserves the aspect ratio and letterboxes the clip.
- `Fill` preserves the aspect ratio and crops the overflow.
- `Stretch` distorts the clip to fill the panel.

On devices with side displays, the main clip also covers those columns. A still wallpaper assigned directly to a side display remains on top of the video for that side. Side-display wallpaper slots accept still images, not separate video clips. Plugin strips, dial labels, and free-draw strips draw over a video wallpaper, and transparent areas of plugin strips reveal the page wallpaper.

Video wallpapers need `ffmpeg` on your system `PATH`. If `ffmpeg` or the selected clip is unavailable, LoupixDeck keeps using the slot's still image and logs the problem once. Short looping clips that are at most 15 seconds long and fit within the 96 MB decoded-frame cache are decoded once for a seamless loop; longer or larger clips stream through `ffmpeg` instead.

The main wallpaper can also come from a plugin, still or animated. When an installed plugin offers one, **Edit Wallpaper** shows a **Plugin** list. The plugin draws the whole background, side displays included, and the keys stay on top. Your image, clip, or generated background is kept and returns when you choose **None**, when the plugin is removed or disabled on every deck, or when it fails to draw. A page without a background of its own then inherits one again. A plugin that failed is tried again once you choose it again. A plugin wallpaper does not need `ffmpeg`.

Every frame of a moving wallpaper is sent to the device as a whole, so the device sets the frame rate. A Razer Stream Controller reaches about 30 frames per second and a Loupedeck Live S about 20. Several decks on one USB controller share its speed.

Buttons keep updating over the playing clip or plugin wallpaper, including animated button layers. Playback pauses while a screensaver, plugin full-display takeover, folder, exclusive touch-grid renderer, or the device-off state owns the display. Switching to a page using the same clip or plugin wallpaper keeps playback running; a different wallpaper changes the source. Page-name overlays no longer need repeated repaints over animation.

## Feedback and Haptics

Open `Settings > Feedback` to configure touch feedback and haptics. Touch buttons also have per-button vibration controls when the connected device supports vibration.

The Feedback page has:

- Touch flash: optional visual flash on touch-button press, with color and opacity controls.
- Press shrink: an optional press animation, off by default.
- Haptic: an enable toggle and one global effect picker.

In current releases, haptics use LoupixDeck's software vibration pulse. Older config files still load, but the old delay, duration, second-step, and firmware haptic controls are no longer part of the settings page.

The effect picker labels **Long Buzz (11.5s)** with its actual duration. Once the device starts this effect, the host cannot stop it early.

Feedback controls are capability-aware. For example, the haptic card and per-button vibration options are not shown for a device without a vibration motor; colour controls are likewise available only where that hardware supports them.

## Screensaver

Open `Settings > Screensaver`.

The screensaver fills the whole device display after the device is idle. It stops when the device receives input, and that first input only wakes the display — it does not also run the button or dial action.

Choose the **Source** first:

- **Video** plays a video or GIF file.
- **Plugin** plays an animation provided by an installed plugin.

Options include:

- Enable animated screensaver.
- Source (Video or Plugin).
- Select or clear the video (Video source).
- Choose the plugin providing the animation (Plugin source).
- Idle timeout in seconds.
- FPS limit.
- Loop continuously (Video source).

A **video** screensaver plays a clip you already have. LoupixDeck uses the `ffmpeg` package to take frames from that clip, and from a video wallpaper. Install `ffmpeg` and leave the `ffmpeg` command on your system `PATH`. If it is missing, the settings page shows a warning and the video does not play. A plugin is not required for your own clip.

A **plugin** screensaver does not need `ffmpeg`. The plugin draws the frames itself. Choose it only when an installed plugin provides an animation. Notes:

- The FPS limit only applies when the plugin does not declare a frame rate of its own.
- If the selected plugin is disabled or uninstalled, no screensaver plays and the normal page stays on screen. Selecting an available plugin again restores it.
- A plugin animation that reaches its end stops the screensaver and returns to the active page, just like a video that is not set to loop.

## Profile Rules

Open `Settings > Profile Rules`.

Profile Rules change context automatically when applications start or become active. They replace the older App Switching page.

You can:

- Enable or disable automatic profile and workspace switching.
- Add rules.
- Match by process name.
- Optionally match by part of the window title.
- Choose a profile.
- Choose a workspace.
- Optionally choose a page.
- On a group master, optionally choose touch and rotary pages for individual companions.
- Give each rule a priority.
- Trigger a rule when its process starts, not only when its window comes to the front. The window title filter does not apply to the process start.
- Choose what happens to the profile and pages when you leave matched apps.

The highest-priority matching rule wins. If rules have the same priority, list order breaks the tie.

If a rule leaves `Profile` empty, it keeps the current profile. If it leaves `Workspace` empty, it opens the chosen profile's Home workspace. What happens when no rule matches is set by `When leaving matched apps`:

| Option | Behavior |
| --- | --- |
| Keep the current profile | The profile is not changed. Whatever the last matching rule activated stays active until another rule matches. This is the default. |
| Return to the previous profile and pages | LoupixDeck goes back to the profile, workspace, touch page and dial pages that were shown before a rule first took over. Pages you opened by hand in the meantime are left too. If a rule was triggered by a process start and its window never matched, this happens when the app is closed. Pages a rule opened on companions are not restored. |
| Switch to a fixed fallback profile | LoupixDeck always activates the profile you pick in `Fallback profile`. |

With the other two options the workspace and page are not restored separately; they follow the profile that gets activated.

When you switch profile or workspace by hand, LoupixDeck pauses automatic switching until the foreground app changes. This prevents a rule from immediately pulling you back while you are deliberately working somewhere else.

Companion page targets belong to the selected workspace and are applied after the master changes context. A companion does not evaluate a separate copy of the master's rules. If a saved target no longer exists, the rule editor marks it so you can choose another page or remove the target.

Process matching is case-insensitive, and a trailing `.exe` is ignored. On Linux, foreground process names reported by the kernel can be truncated after 15 characters; current releases also match a longer configured name when its first 15 characters equal that reported value. On Wayland, when no process can be matched to the focused window, the reported name falls back to the application's Wayland identifier — an `app_id` such as `org.gnome.Nautilus` — and the rule matches that identifier instead of a process name. Profile Rules need a foreground-window source: X11 or XWayland through `xprop`, or a supported Wayland compositor (COSMIC, sway, niri, Hyprland, KDE Plasma) through its native focus tracking.

## Plugins and Integrations

LoupixDeck v1.28.0 and later install integrations separately from the app. Open **Plugins** using its main-window header button. The separate window remains usable without a connected device. Its left rail switches between installed plugins and the Plugin Store and shows the installed count plus a badge when updates are pending.

### Plugin Store

Search the store or browse its two-column tile grid. Each tile shows the plugin's description, author, published version, compatibility, and installed state. Release notes load on demand and can be read without installing anything.

Plugins with updates or changes waiting for restart are grouped first, followed by other installed plugins and then plugins not yet installed. Installing, updating, adopting, or removing a plugin keeps the current list positions instead of moving the tile you just used. Opening Plugins while plugin updates are pending takes you straight to the Store, including when several updates are waiting.

Use `Install`, `Update`, or `Remove` on a tile. Before an install or update starts, LoupixDeck shows that release's notes and waits for confirmation. It then displays download progress and verifies the package's SHA-256 checksum before opening the archive. A missing or mismatched checksum prevents installation, and `Cancel` stops a download in progress.

The store lists the plugins that ship a build for your operating system or a platform-independent one. It selects only releases whose `plugin.json` supports the current operating system and an SDK version provided by this LoupixDeck release. A plugin without a compatible release is labelled accordingly instead of being installed. Plugin releases are independent from LoupixDeck releases, so fixes can be delivered without updating the main app.

CPU architecture is checked too. A plugin limited to x64 is not offered on ARM64; an already installed incompatible copy remains listed as disabled with the reason. When a publisher provides separate x64/ARM64 packages, the Store selects the matching build and can replace a wrong-architecture installation with it. Voicemeeter is x64-only because of its native remote DLL.

**Open project page** beside **Release notes** opens the plugin's repository. Details can use the catalogue's repository link when the plugin supplies none. Project links from plugin details and imported packages accept only HTTP(S) addresses.

Installing a plugin does not enable it. Choose `Setup` to move to the installed-plugins page, select the device, and enable it explicitly. Its commands then appear in the side panel immediately, without restarting. The enabled state is saved as soon as it changes. Updating or removing a plugin also takes effect immediately when its files can be replaced safely. If the operating system has a loaded file locked, LoupixDeck stages the change, shows `Restart required`, and offers to restart before completing it on the next start. Updates preserve the plugin's `settings.json`.

The store also offers `Adopt` when it recognizes a hand-copied plugin, making that installation store-managed. `Check for app update` appears when the available plugin needs a newer LoupixDeck release.

Published versions now come from the catalogue, so `Refresh` needs one request instead of querying every plugin's GitHub releases. If the current catalogue cannot be fetched, the store can use a cached copy, marks it as possibly outdated, and shows when it was saved. A missing catalogue path no longer leaves the page waiting indefinitely, and an entry without a usable release is shown as unavailable.

The background plugin-update check follows the main app's automatic update-check setting. When compatible plugin updates are available, a hint appears in the main window; open it to go to the Plugin Store.

Plugins installed from a zip or copied into the user plugin folder still load. They are labelled `Manually installed`, and the store does not replace them automatically unless you choose `Adopt`. Use the installed-plugins page for manual installations and plugin-specific configuration.

### Upgrading from an older LoupixDeck release

Plugins that came with a pre-v1.28 installation are retained, including their settings, and become manageable by the store. The Windows installer already keeps plugins in the per-user configuration directory. On Linux, `install-loupixdeck.sh` moves previously bundled copies from the application directory to `~/.config/LoupixDeck/plugins`; an existing user copy of the same or a newer version wins, and its settings are kept.

New v1.28 installations contain no bundled plugins. Install only the integrations you need from the store.

### Missing or removed plugins

Removing a plugin does not erase its button, dial, physical-button, page-command, or macro assignments. Editors show the unresolved command as unavailable, and it starts working again after the owning plugin is installed and enabled. An unresolved command known to belong to a plugin is not treated as free-form shell text and is never executed as a shell command.

After startup, LoupixDeck checks saved configuration for commands owned by catalogue plugins that are not installed. It offers to open the Plugin Store with the first missing plugin highlighted. Declining the offer is remembered for that plugin; the assignments themselves remain unchanged.

### Installed plugins and settings

The installed-plugins page has a searchable list with each plugin's status dot, version, and pending-update state. The detail header names the device being configured and provides a picker when more than one device is running. The enable switch is also in this header because enablement is stored per device.

The window opens on the device currently selected in the main window. A plugin switched off only on that device is shown as **Disabled**; **Restart required** means a staged change needs the app to restart.

Plugin setting forms use the current interface language. If you switch plugins or close the window with unsaved changes, LoupixDeck asks before discarding them. An action supplied by a plugin shows its returned message without guessing that it succeeded; only a failed call is labelled as a failure.

From this page you can:

- Install a plugin from a zip file.
- Remove a plugin.
- Open the plugins folder.
- Select a plugin and edit its settings if it provides a settings UI.
- Enable or disable a plugin for the selected device. The choice is saved immediately and refreshes its commands and dial presets live.

The v1.68.0 Plugin Store catalogue includes these integrations. Platform availability is package-specific; check the entry for the operating system you use.

| Plugin | Platform |
| --- | --- |
| Anthem | Windows, Linux, macOS |
| Argus Monitor | Windows |
| Audio | Windows, Linux, macOS |
| Bluetooth | Windows, Linux |
| Claude | Windows, Linux, macOS |
| CoolerControl | Windows, Linux |
| Discord | Windows, Linux, macOS |
| Elgato Key Lights | Windows, Linux, macOS |
| Final Cut Pro | macOS |
| Gear | Windows, Linux |
| Govee Lights | Windows, Linux, macOS |
| Home Assistant | Windows, Linux, macOS |
| HWiNFO | Windows |
| IME Control | Windows |
| Kasa Smart Plugs | Windows, Linux, macOS |
| KDE Plasma | Linux |
| LibreHardwareMonitor | Windows |
| LinuxHwInfo | Linux |
| MPRIS Media | Linux |
| Microsoft Teams | Windows |
| Network | Linux |
| OBS Studio | Windows, Linux, macOS |
| PowerToys | Windows |
| Slack | Windows, Linux, macOS |
| Speedtest | Windows, Linux, macOS |
| SpotifyPremium | Windows, Linux, macOS |
| SteelSeries Sonar | Windows |
| Stopwatch | Windows, Linux, macOS |
| Systemd | Linux |
| Twitch | Windows |
| Media Session | Windows |
| Voicemeeter | Windows (x64 only) |
| Visual Studio Code | Windows, Linux, macOS |
| VTube Studio | Windows, Linux, macOS |
| Wacom | macOS |
| WLED | Windows, Linux, macOS |

For example, **Stopwatch** puts a timer on a touch key: tap to start/pause and hold to reset, with precision from minutes to milliseconds. **IME Control** switches the active window's input method on or off on Windows. Configure external applications and permissions in each plugin's settings before using its commands.

**Gear** controls supported mice on Windows/Linux, including DPI and polling rate, and can show battery information. **Microsoft Teams** supplies Windows meeting controls. **Final Cut Pro** on macOS reads the application's active command set; see [Importing a Loupedeck profile](#importing-a-loupedeck-profile).

Plugins can add commands, dynamic text, settings pages, folders, side-strip providers, or special integration behavior. The exact command names depend on the installed plugin version and what external app or service is configured.

LoupixDeck v1.68.0 provides Plugin SDK 1.38.0. Recent additions include colour settings and exact parameter values when a plugin executes another command. Existing plugins continue to work without rebuilding; a plugin using newer APIs needs a host that provides them, which the Store's compatibility checks take into account.

The Plugins page only shows plugins that can run on the current operating system. For example, Windows-only plugins are hidden on Linux instead of appearing as disabled rows with controls that cannot work.

Plugins can also provide default values for command settings. In current store versions, some Audio, Elgato, and Spotify commands use this for editable step sizes, so a rotary can move volume, light brightness, or a Spotify value faster or slower without special syntax.

On a multi-device setup, plugin button-state reads, state changes, and refresh requests apply across every device on which that plugin is enabled. A stateful plugin button on a secondary device therefore stays synchronized just like one on the primary device.

Installing, removing, enabling, disabling, or switching the active version of a plugin refreshes the command catalogue, dial presets, and side-strip providers for every connected device. You do not need to reconnect secondary devices for the refreshed plugin state to appear.

### Plugin requirements and notices

A plugin can report unmet system requirements, such as a missing external tool. The installed-plugins page marks it **Needs attention**, shows the requirement and any repair hint, and offers **Check again** to re-evaluate without restarting. Installing or enabling the plugin alone does not satisfy an external requirement.

The main window shows a dismissible notice with a **Details** action. A dismissed requirement notice returns when the set of unmet requirements changes. App updates, plugin updates, and requirements share this notice area. On Linux, Device Doctor rechecks plugin requirements at the start of each run and includes unmet ones as warnings. Plugins that do not report requirements continue to work as before.

A plugin can request another requirement check when its environment changes. Its `Needs attention` status and notice then update while it runs, without waiting for the Plugins window to reopen.

Plugins can also report a lost connection to the app they control. Their touch keys become dimmed with a disconnected symbol and return to normal when the connection recovers. The assignments remain and pressing a marked key still runs its command. This connection mark is separate from a missing or disabled plugin. OBS Studio uses it from plugin version 1.6.0.

Plugins can refresh their dynamic command submenus when scenes, devices, or other choices change. The host rebuilds those entries while preserving the command-panel selection and open submenus. A failed Store update restores the previous plugin version and preserves its saved settings.

### Media playback

Install **Media Session** on Windows or **MPRIS Media** on Linux for player controls and current-track information. MPRIS Media talks to players supporting MPRIS over D-Bus, including VLC, Spotify, Elisa, mpv, and supported browsers. These are the plugins used by the Media profile template on their respective platforms.

### Audio

The Audio plugin from the Plugin Store is available on Windows, Linux, and macOS; available controls depend on the platform. On Windows and Linux it can also work with the separate audio streams of running applications. Assign `Audio: Mixer` to a touch or physical button to open a live folder with one tile per application currently playing on any output device. Tap a tile to select that application; the first dial then changes its volume, and pressing the dial toggles mute. The selected tile is blue and muted tiles are red.

The mixer updates when applications start or stop playing. If the selected application disappears, another available tile becomes selected so the dial does not keep pointing at a missing stream. The display is only repainted when its content changes.

The Audio command group also offers per-application volume up/down, mute toggle, and exact-volume commands. A saved application binding uses its process identity so it can work again after the application restarts. Device commands can set an exact volume and, where supported, make a selected output device the system default.

Choose a sound folder in the Audio plugin settings to expose its files under `Audio > Play Sound`. Normally, pressing a sound button repeatedly starts overlapping copies. Enable `Stop on second press` in the plugin settings if a second press should stop that sound instead; this option is off by default. `Audio: Stop Sounds` stops every sound started by the plugin at once without affecting audio from other applications.

On Linux, MP3 and M4A playback uses an external player when a particular playback device is selected. Current releases only use players that accept that device explicitly; when no suitable player is installed, the plugin writes an explanation to the log instead of silently using the default output.

### SteelSeries Sonar

Install the Windows-only SteelSeries Sonar plugin from the Plugin Store. It exposes controls for the Sonar mixer, including the separate streaming and monitoring volumes used by stream mode. Enable it for the current device on the installed-plugins page; it is not offered on Linux.

### Twitch

The Windows-only Twitch plugin can send chat messages, create clips, run ads, set stream markers, clear chat, toggle slow or emote-only mode, and show the live viewer count. Install and configure it from the Plugin Store, then enable it for the device that should expose its commands.

### KDE Plasma

The Linux-only KDE Plasma plugin controls virtual desktops, windows, Activities, Overview, Night Color, and session actions. It is offered by the Plugin Store on Linux and requires Plugin SDK 1.23.0 or later.

### OBS Studio

The OBS plugin from the Plugin Store reports recording, replay-buffer, virtual-camera, streaming, and studio-mode status live through obs-websocket. Buttons using the corresponding toggle commands follow changes made inside OBS and resynchronize after either OBS or LoupixDeck restarts.

OBS plugin 1.3.0 fixes authenticated connections that could previously fail with `Authentication failed` even when the password was correct. `Test Connection` now reuses an existing connection while the saved host, port, and password are unchanged, so repeated tests no longer fail with `already Identified`; changing connection settings still starts a fresh session.

`Toggle Recording`, `Toggle Replay Buffer`, `Toggle Streaming`, `Toggle Virtual Camera`, and `Toggle Studio Mode` are stateful commands. Assigning one creates its button states automatically and draws the current-state indicator over your own background and layers. The matching one-way actions, such as `Start Recording` or `Stop Recording`, remain ordinary commands because they do not represent both sides of a toggle. `Pause Recording` resumes a paused recording when used again.

OBS commands are grouped by recording, replay buffer, streaming, virtual camera, and studio mode, with each toggle followed by its one-way actions. New actions include stream start/stop, studio-mode toggle, and `Trigger Transition`. The command picker also provides dynamic folders for:

- `Scenes` and `Preview Scenes`, including `Set Preview Scene` in the latter.
- `Audio`, with mute, unmute, and toggle-mute commands for each input.
- `Sources`, grouped first by scene and then by source, with show, hide, and toggle commands.

### Monitoring Plugins

Argus Monitor, HWiNFO, LibreHardwareMonitor, and LinuxHwInfo can show sensor readings on touch buttons when the matching Plugin Store integration is installed and enabled. LibreHardwareMonitor was bundled with LoupixDeck from v1.13.1 through v1.27.1; LinuxHwInfo was bundled in Linux releases from v1.25.0 through v1.27.1. From v1.28.0 onward, install either one from the store when needed.

In current releases, sensor commands render as monitoring tiles instead of plain text. A tile can show:

- Sensor name or header.
- Current value.
- Gauge bar.

You can put several sensor readings on one touch button by adding sensor commands to its sequence (`&&` separates them in legacy command text). LoupixDeck draws one row per sensor, up to four rows. If the button has only one sensor command, it uses a larger single-value tile layout.

Some monitoring plugins also offer a transparent background option. When enabled, the tile panel is removed so the page wallpaper shows through; text is outlined to stay readable.

### Plugin display takeover

Some plugins can temporarily render animated content directly on the device, including full-display video or other continuously changing scenes. While a plugin owns the whole display, a button press ends the stream. Switching profile or workspace also ends it. Turning the device off pauses the stream; turning it on again resumes it.

Plugins can also claim only selected surfaces. For example, a plugin may take over the touch grid while leaving rotary controls, physical buttons, or side displays available for their normal assignments. The exact surfaces depend on the plugin. Starting a plugin takeover stops a running screensaver, and the screensaver does not start while a takeover is active.

Monitoring plugin settings are device-specific. If you enable a plugin on one connected device, its commands and menu entries do not automatically appear on another device. Saved buttons still load, and re-enabling the plugin for that device restores the real command chips.

LibreHardwareMonitor setup has one extra requirement: LibreHardwareMonitor itself must be running in the background. In LibreHardwareMonitor, enable its HTTP web server in the settings. Current LibreHardwareMonitor versions use this HTTP server for external access; the LoupixDeck plugin does not need one exact LibreHardwareMonitor build, but it expects a version newer than v0.8.5. If you enable authentication for the HTTP server, enter the same username and password in the plugin settings. If authentication is off, leave those fields empty.

## Device Power and Window Commands

Device control commands can be assigned to buttons or run from automation:

| Command | Use |
| --- | --- |
| Device OFF | Blank display and LEDs |
| Device ON | Restore the configured page |
| Device Toggle | Toggle between off and on |
| Device Wakeup | Reconnect serial and restore display |
| Toggle Main Window | Show or hide the LoupixDeck window |
| Brightness Up / Brightness Down | Raise or lower display brightness by an editable step |
| Display Test Pattern | Show a diagnostic pattern on the device display |

These are useful for a sleep/wake button, a clean desk mode, or a button that brings the editor back when hidden.

### Following the monitors

Under `Settings > General > Display`, enable **Follow the monitors** and choose **Turn off** or **Dim**, with a target brightness for dimming. Dimming keeps LEDs, the page, and input working. Monitor wake restores only the state caused by this feature: a device you turned off yourself stays off, including after suspend/resume.

Monitor following works on Windows, macOS, and supported Linux sessions (GNOME, KDE/wlroots Wayland, and X11 with monitor-state reporting). If the desktop does not expose the required state, the option is disabled with an explanation. This is separate from the foreground-window detection used by Profile Rules.

On Windows, a running desktop screensaver also counts as monitors off. The separate **Start with the desktop screen saver** option under `Settings > Screensaver` runs the device screensaver with the Windows one, even when its normal idle trigger is disabled. While that screensaver is playing, the device stays on instead of following the monitor-off action.

On macOS, sleep blanks the device completely, including controls marked **Run while device is off**. After waking to a lock screen it stays off until unlock when **Turn off while locked** is enabled (the default). The lock option is shown only when session-lock monitoring is supported. With ordinary device-off mode, eligible controls can remain visible at reduced brightness; LED buttons are dimmer too.

### Display test patterns

Assign **Device Control > Display Test Pattern** to a button when you need to check a panel or its key alignment. Its submenu offers **Key grid**, **Pixel ruler**, **Colours**, and **Panel edges**. The unqualified command cycles through all four patterns: key grid shows frames, corner blocks and centring squares; pixel ruler counts inward from each key edge; colours shows red, green, blue and white quadrants with a grey ramp; and panel edges shows a full-panel frame, key boundaries and centring squares.

The test temporarily owns the display, so normal pages are not drawn over it. Press any device control to end it. LoupixDeck blanks the panel while handing the test display over and back, then restores the current page.

## Automation and CLI

While LoupixDeck is running, you can run the executable again to send a command to the running instance. It prints the answer and exits.

```powershell
.\LoupixDeck.exe nextpage
.\LoupixDeck.exe page 3
.\LoupixDeck.exe page "Build Status"
.\LoupixDeck.exe workspace Editing
.\LoupixDeck.exe updatebutton 6 "text=Build OK" backColor=LimeGreen
.\LoupixDeck.exe status
```

On Linux and macOS (on macOS the executable is `/Applications/LoupixDeck.app/Contents/MacOS/LoupixDeck`):

```bash
./LoupixDeck nextpage
./LoupixDeck page 3
./LoupixDeck page "Build Status"
./LoupixDeck workspace Editing
./LoupixDeck updatebutton 6 "text=Build OK" backColor=LimeGreen
./LoupixDeck status
```

`LoupixDeck help` lists every command, and `LoupixDeck help <command>` explains one. `help` and `version` work without a running app.

### Options

Options are written in front of the command.

| Option | Effect |
| --- | --- |
| `--device <deck>` or `-d <deck>` | Send the command to this deck instead of the main one. `<deck>` is its id, serial number, model or name, as `devices` lists them |
| `--json` | Answer a list (`devices`, `status`, `pages`, `profiles`, `macros`, `commands`, `version`) as JSON. It may also follow the command |

```bash
./LoupixDeck --device A1B2C3 page 3
./LoupixDeck -d "Loupedeck Live S" nextpage
./LoupixDeck status --json
```

### Answers and exit codes

A command that ran is answered with `OK:` and what was run, a list with the list. An answer that starts with `ERROR:` says why nothing was run, for example `ERROR: there is no touch page 9. There are 4.`

| Exit code | Meaning |
| --- | --- |
| `0` | Done |
| `1` | The command was refused or failed, or LoupixDeck could not be reached |
| `2` | LoupixDeck is not running |

LoupixDeck waits up to three seconds for a command before it answers. One that takes longer, such as a long macro, keeps running and is answered with `(still running)`. A command that ran is not proof that it had an effect: a plugin command with a wrong parameter, for example, only writes that to the log.

Only `show` starts LoupixDeck when it is not running. Every other command then answers `LoupixDeck is not running.`

On Windows, `LoupixDeck.exe` is a windowed program, so PowerShell and the command prompt do not wait for it. Typed at a prompt, the answer appears after the next prompt, and `$LASTEXITCODE` is not set. Pipe the output and the shell waits:

```powershell
.\LoupixDeck.exe status | Out-String
$state = .\LoupixDeck.exe status --json | Out-String | ConvertFrom-Json
.\LoupixDeck.exe page 9 | Out-Null; $LASTEXITCODE
```

A batch file waits without a pipe.

### Pages

| Command | Effect |
| --- | --- |
| `nextpage` / `previouspage` | Move to the next or previous touch page |
| `page <number\|name>` | Go to a touch page by number or by name |
| `togglepage <number\|name>` | Go to a touch page, or back to the previous one when it is already shown |
| `nextrotarypage` / `previousrotarypage` | Move to the next or previous dial page |
| `rotarypage <number>` | Go to a dial page |
| `nextrotarypage left` / `previousrotarypage right` / `rotarypage <number> left` | The same for one side only, on devices with a dial column on each side |
| `nextwheelpage` / `previouswheelpage` / `wheelpage <number>` | Switch the page of the centre wheel, on the Loupedeck CT |

A page name may contain spaces. When two pages have the same name, the answer lists their numbers.

### Profiles and workspaces

| Command | Effect |
| --- | --- |
| `profile <name\|id>` | Switch to a profile and open its Home workspace |
| `lastprofile` | Switch back to the profile used before |
| `workspace <name\|id>` | Switch to a workspace of the active profile |
| `nextworkspace` / `previousworkspace` | Move to the next or previous workspace of the active profile |
| `home` | Return to the Home workspace of the active profile |

### Device

| Command | Effect |
| --- | --- |
| `off` / `on` / `toggle-device` | Blank, restore, or toggle the device display |
| `wakeup` | Reconnect the device and restore the display |
| `brightness` | Show the display brightness |
| `brightness <0-100>` | Set the display brightness |
| `brightness up [step]` / `brightness down [step]` | Raise or lower the brightness by `step`; without it, by `5` |

### Buttons

| Command | Effect |
| --- | --- |
| `updatebutton <index> <property>=<value> ...` | Update a touch button of the shown page at runtime |
| `removelayer <index> <layer>` | Remove a named layer from a button of the shown page at runtime |

`<index>` counts the buttons of the shown touch page from 0.

Runtime button updates are not saved to the layout. That is intentional, so scripts can update button text, colors, and images frequently without rewriting the config.

| Property | Example |
| --- | --- |
| `text` | `"text=Build OK"` |
| `textColor` | `textColor=White` or `textColor=#FFFFFFFF` |
| `backColor` | `backColor=LimeGreen` |
| `image` | `image=C:\path\icon.png`; `image=clear` removes it |
| `layer` | `layer=StatusText` |

Quote an argument that contains a space. Underscores in `text` are still shown as spaces, so `text=Build_OK` keeps working.

### Macros

| Command | Effect |
| --- | --- |
| `macro <name>` | Run a macro |
| `stopmacro <name>` | Stop a running macro |
| `stopmacros` | Stop all running macros |

### Editing the layout

Everything an AI agent can edit through the [MCP server](#ai-agents-mcp) is a CLI command as well, whether that server is turned on or not: keys, dials, LED buttons, side strips, layers, button states, pages, folders, workspaces, profiles, profile rules, companions, macros, settings, plugins and packages. The command is the name of the tool with hyphens, and its parameters are written `name=value`:

```bash
./LoupixDeck set-button key=1 label=Build icon=hammer command=System.NextPage backgroundColor=#202020
./LoupixDeck set-button key=2 command=System.GotoPage parameters='{"Page":"3"}'
./LoupixDeck set-buttons edits='[{"key":3,"label":"A"},{"key":4,"label":"B"}]'
./LoupixDeck move-button key=3 toKey=10
./LoupixDeck edit-pages operation=add name=Media
./LoupixDeck edit-workspace operation=create workspace=Editing
./LoupixDeck wallpaper image=desk.jpg scaling=fill darken=30
./LoupixDeck wallpaper left colors=#102030,#405060
./LoupixDeck wallpaper page=3 clear
./LoupixDeck set-settings changes='{"brightness":60}'
./LoupixDeck search-icons light bulb
./LoupixDeck get-layout page=1
./LoupixDeck render-page out=page.png
./LoupixDeck undo
```

`LoupixDeck help` lists these commands under **Layout**, and `LoupixDeck help set-button` shows the parameters of one with the fields inside them. They are read from the tools, so the help always matches the version that is running.

- Keys, dials and pages are numbered from 1 here, unlike the index of `updatebutton`.
- A list of plain values may be written with commas. A value with fields is JSON; put it in single quotes for the shell.
- A word without a name turns a `true|false` parameter on (`clear`), picks one of the choices of a parameter (`edit-pages add name=Media`, `wallpaper left`), or is the value of the one parameter that is required (`search-icons light bulb`, `delete-macro Mute`).
- `wallpaper` is a shorter word for `set-wallpaper`.
- The answer is what the tool returns, usually JSON. An error starts with `ERROR:` and changes nothing.
- The edits are saved. Most are one undo step; the help of a command says when undo does not cover it.
- What an agent needs your approval for asks here too: assigning a command that runs a program or a macro, saving or deleting a macro, pressing a control, importing or exporting a package, enabling a plugin, and deleting a profile or workspace. The question appears in LoupixDeck and the command waits up to two minutes for the answer.
- A parameter that is described as a full path may be given relative to the folder the command is run in. A path inside a JSON value has to be a full one.

### Application

| Command | Effect |
| --- | --- |
| `show` | Show the LoupixDeck window and bring it to the front. Starts LoupixDeck when it is not running |
| `hide` | Hide the LoupixDeck window |
| `toggle` | Show the window, or hide it when it is shown |
| `quit` | Quit the running instance |

### Information

| Command | Effect |
| --- | --- |
| `devices` | List the running decks with the ids that `--device` takes |
| `status` | Show profile, workspace, open folder, pages and brightness of every running deck; with `--device`, of that one |
| `pages` | List the touch pages of the shown workspace |
| `profiles` | List the profiles and their workspaces |
| `macros` | List the macros |
| `commands [search]` | List the command ids with their parameters, built-in ones and those of the enabled plugins |
| `help [command]` | List the commands, or explain one |
| `version` | Show the version |

### Running any command

Every command id that `commands` lists can be run by name, built-in and plugin commands alike. Write its parameters after it, one argument each:

```bash
./LoupixDeck System.ObsStartRecord
./LoupixDeck System.SetTouchButtonState 1 Button3 On
./LoupixDeck System.DisplayTest grid
```

The command syntax of the editor is accepted as well, also as a chain. Quote it, because shells give parentheses and `&&` a meaning of their own:

```bash
./LoupixDeck "System.GotoPage(3) && System.NextRotaryPage"
```

A word that is neither a CLI command nor a command id is refused. It is not run as a program.

### Writing to the socket or pipe

The running instance listens on:

| Platform | IPC endpoint |
| --- | --- |
| Linux | Unix domain socket `$XDG_RUNTIME_DIR/loupixdeck_app.sock` (normally `/run/user/<uid>/`; `/tmp/loupixdeck-<uid>/` when there is no runtime directory) |
| macOS | Unix domain socket `$TMPDIR/loupixdeck_app.sock` (the per-user `/var/folders/…/T/` directory) |
| Windows | Named pipe `LoupixDeck_Pipe` |

Only the user running LoupixDeck can connect to the socket. Scripts can run the executable, or write to the socket directly: one UTF-8 request per connection, answered with a single text reply. A request is a line of text, which is split at spaces, or a JSON object with the arguments, which may then contain spaces:

```bash
printf 'nextpage' | nc -U "$XDG_RUNTIME_DIR/loupixdeck_app.sock"   # Linux
printf 'nextpage' | nc -U "$TMPDIR/loupixdeck_app.sock"            # macOS
printf '{"args":["page","Build Status"]}' | nc -U "$XDG_RUNTIME_DIR/loupixdeck_app.sock"
```

## AI Agents (MCP)

LoupixDeck can let AI agents on the same computer, such as Claude Code or Codex, read and edit your decks through the Model Context Protocol. You describe what you want, and the agent sets up the keys, dials, folders and pages.

It is off until you turn it on:

1. Open **Settings → AI agents (MCP)** and tick **Allow AI agents**.
2. For Claude Code, choose **Copy command for Claude Code** and run the command in a terminal. For other agents, add an HTTP MCP server with the copied address and send the token as `Authorization: Bearer <token>`.

The agent can edit any profile and workspace, also one the deck does not show right now, and draw a page to check the result. **Undo** takes back its edits to keys, dials, pages, folders, wallpapers and LED buttons. It does not cover settings, profile rules, macros, companion groups, or adding and deleting whole profiles and workspaces.

LoupixDeck asks you first when an agent wants to:

- assign a command that starts programs, opens a website, types or runs a macro
- create, change or delete a macro
- run the command of a control
- delete a profile or workspace
- change who belongs to a companion group
- save a package to a file

While an agent sets up many keys, choose **Allow for 10 min** or **Allow for 60 min** in the question. Until then agents assign commands and save macros without asking, also ones you have not seen, so use it only while you work with an agent you trust. The other questions still come. **Settings → AI agents (MCP) → Ask me again** ends it early, and so does turning access off, a new token or a restart.

The question for running a command offers the same two choices, for presses only: allowing assignments does not allow presses, and the other way round. Until then agents press controls without asking, so that an agent can try out what it built. A command or macro that an agent set up without a question, while you had allowed assignments, still asks on its first press and shows the steps of the macro. Each of the two has its own **Ask me again**.

Nothing happens if you do not answer within two minutes. While an editor or another dialog of LoupixDeck is open, agents cannot edit.

Agents see everything on your decks, including shortcuts, command lines, macros and the text they type, and send what they read to their AI provider. Do not keep passwords or tokens in them. The token gives full access to your layouts and settings; **New token** locks out every agent that used the old one.

The server only accepts connections from the same computer. After an update of LoupixDeck, reconnect the agent so that it sees new tools.

## Settings Reference

Settings are still saved when the settings window closes. Use the **Save** button at the bottom of the sidebar to write all current settings immediately without closing the window; a status message confirms the save time.

### General

- Language: English, German, or Spanish. The selection applies immediately and is shared by all connected devices.
- Check for updates automatically: look for a new release after startup (on by default). See [Update notifications](#update-notifications).
- Device name and connection state.
- Port and baudrate.
- Firmware and serial.
- Reconnect.
- Brightness.
- Follow the monitors: turn off or dim the device with the desktop's monitor state; see [Following the monitors](#following-the-monitors).
- Turn off while locked, when supported by the session (on by default).
- Dithering.
- Key alignment: adjust key size, horizontal and vertical spacing, and the first key's X/Y centre. Changes update the device live; use **Show test pattern on device** to line up the crosshair and border, or **Reset to device default** to discard an adjustment.
- Startup touch page.
- Start with Windows (Windows only).
- Close button behavior: minimize to tray or quit.
- Start minimized to tray.
- Start maximized with both side panels open; this cannot be combined with starting minimized.
- Page switching: show the page name overlay, animate rotary page transitions, animate touch page transitions, and choose whether next/previous navigation cycles at the ends.

English is the source language. If a translated string is unavailable, LoupixDeck falls back to its English text instead of showing a blank label. Built-in command names, group headings, category cards, and command chips are translated at display time, and command search matches the translated wording. Assignments, macros, and dial presets continue to store stable internal command ids, so changing the language does not rewrite them.

Plugins can ship their own translations. Their names, descriptions, command/group names, parameter names, and setting labels follow the selected language immediately without restarting. Each plugin has its own translation namespace; a missing entry falls back to English. Plugins without translation files keep their original text. Text drawn directly by a plugin follows its own translation/redraw support.

On Windows, `Start with Windows` controls whether LoupixDeck launches at login. The installer can set the same behavior during setup with `Start on system startup`, but v1.12.1 and later let you turn it on or off from this settings page. Use it together with `Start minimized to tray` if you want LoupixDeck to launch quietly after login.

Start-minimized and close-button behavior are shared across devices, like theme and language. Older per-device preferences migrate automatically.

`Dithering` is next to the brightness control. It is off by default. Turning it on smooths gradients and can reduce colour banding on the device displays, especially on the Razer Stream Controller. The setting repaints the current display immediately when changed.

Key alignment normally needs no changes: LoupixDeck uses the measured layout for the selected model, and existing configurations retain their previous layout. It is available for panels whose image is visibly offset or the wrong size. The test preview ends when the settings window closes or you press a device key.

### Apps

Defaults for new app assignments: preferred icon/text layout, Single Instance, and Show Running Indicator. Existing keys keep their settings. See [Apps and commands panel](#apps-and-commands-panel).

### Appearance

Layer defaults for new text, symbols, and images, with individually enabled groups. See [Layer defaults](#layer-defaults). Theme remains a shared app preference.

### Profiles & Workspaces

- Add, rename, and delete profiles.
- Add a profile from a ready-made template, or import a Loupedeck `.lp5` profile.
- Add, rename, and delete workspaces inside profiles.
- Activate a profile or workspace.
- Set a profile's Home workspace.
- Set the Default profile used at startup.

Use drag handles to reorder rows, the **Import** menu for templates/packages/community content, and each row's action menu for export and other operations.

### Companions

- Create, rename, and delete companion groups.
- Choose one master and one or more companions from connected devices.
- Choose whether companions follow touch pages, touch and rotary pages, or neither.
- Choose whether companions follow the master into custom folders.
- Optionally follow master page backgrounds.
- See whether each group member is currently connected.
- Pause, resume, or resync a group from the master's commands while LoupixDeck is running.
- Stop/start a group persistently across app restarts.

### Pages

- Choose whether pages inherit a wallpaper from the nearest earlier page that has one.
- Manage touch pages for the active workspace.
- Manage rotary pages for the active workspace.
- Enable optional Live S dial labels and choose whether adjacent key content stays clear of them.
- Reorder pages.
- Edit wallpapers.
- Edit page commands.

Custom folders are created and arranged from the right-side **Folders** panel in the main window rather than this settings page.

### Feedback

- Configure touch flash color and opacity.
- Enable haptic feedback and choose the global haptic effect.

### Screensaver

- On Windows, optionally start with the desktop screen saver independently of the normal idle trigger.
- Enable animated screensaver.
- Choose `Video` or `Plugin` as the source.
- Select a video/GIF or an installed plugin provider.
- Set idle timeout and FPS limit; looping applies to video sources.
- Install the `ffmpeg` package only for a video source. It takes frames from the clip. A plugin is not required for a clip you already have.

### Plugin Store

Plugin management and the Plugin Store now live in their own **Plugins** window rather than Settings. See [Plugins and Integrations](#plugins-and-integrations).

### Macro Driver

Windows x64 only. Shows Interception driver status and lets you install, uninstall, or enable use of the driver for keyboard and mouse macros. The page is hidden on Windows ARM64 because no compatible driver exists; `SendInput` remains available there.

Important: Interception is third-party software. It is not bundled with LoupixDeck, and commercial use may require a separate license from its author.

### Profile Rules

- Enable automatic profile and workspace switching.
- Add rules based on process name and optional title text.
- Choose profile, workspace, and optional page behavior.
- On a companion-group master, choose optional page targets for individual companions.
- Set rule priority.
- Trigger rules when a process starts.
- Choose what happens to the profile and pages when you leave matched apps.

### Linux Diagnostics (Device Doctor)

This page appears only on Linux under `Settings > Diagnostics`. It opens empty and does not inspect or change anything until you select **Run checks**. A normal run is read-only and groups its results into System, Desktop Session, Device Access, Input Injection, Input Recording, Plugins, and Installation.

The checks cover the Linux distribution and architecture, session type, detected compositor, active focus monitor, D-Bus, PipeWire, plugin folders, desktop integration, `/dev/uinput`, and access to `/dev/input/event*`. X11/XWayland and `xprop` checks run only when that focus backend is in use. Each attached supported deck is checked separately for its model and USB ids, serial node access, installed udev rule, the process holding its port, its current LoupixDeck connection, and the last connection attempt. Serial numbers shown in the page and report are shortened.

Plugin requirements are re-evaluated at the start of each run and unmet ones appear as warnings, with any repair hint the plugin supplied. The manifest check uses `plugin.json`; current releases no longer report valid plugins as broken because of the former filename mismatch.

Select a result to see its evidence, technical detail, and suggested solution. When the installer is the appropriate repair, Device Doctor locates the real `install-loupixdeck.sh` and shows the exact `sudo <path>` command for you to copy; it never runs that command by itself. After applying a fix, use **Run category again** or **Run this check again** instead of repeating the entire scan. Device checks are rebuilt for each run, so a newly connected deck can be diagnosed without restarting LoupixDeck.

The optional tests are also never started automatically and ask before acting:

- **Send test key** creates a temporary virtual keyboard, sends `F24` once, and removes it again.
- **Test key press** listens for the first keyboard event for up to ten seconds; it stores and injects nothing.
- **Show test pattern** draws a test pattern on a connected deck until you press a device key.
- **Test Plugin Store** loads the catalogue. This is the only diagnostic test that contacts the internet.

Use **Show report** to review the Markdown report before copying it to the clipboard or saving it as a `.md` file. The report replaces user names, home-directory paths, network addresses, machine ids, and serial-by-id links with placeholders, but you should still review it before sharing.

### Theme

- Dark.
- Light.
- System.

Current releases give cards, borders, and hint text distinct tones in both Light and Dark themes. The page-name placeholder in the main pager follows the same readable palette.

Theme is shared across the whole app and remembered across restarts, rather than being chosen independently by each device. Older per-device theme settings migrate automatically.

### AI agents (MCP)

Turn access for AI agents on or off, change the port (47816 by default), and copy the address and token. See [AI Agents (MCP)](#ai-agents-mcp).

### About

- Version.
- Project website link.
- Check for updates: asks GitHub for the latest release, even when the automatic check is off.

You can close the About window from its title-bar close button as well as from its dialog controls. Other dialogs can also be closed from the title bar without leaving the app stuck or keeping their menu entry disabled.

## Files and Backup

LoupixDeck stores configuration as JSON under `.config/LoupixDeck` in your home directory on all three platforms (normally `%USERPROFILE%\.config\LoupixDeck` on Windows and `~/.config/LoupixDeck` on Linux/macOS). If `HOME` is set, that value supplies the home directory; debug builds use its `debug` subdirectory. Back up the entire directory, including assets and plugin settings. Typical files include:

| File | Purpose |
| --- | --- |
| `config.json` | Legacy/default device configuration where used |
| `config_<device>.json` | Per-device layout and device settings |
| `macros.json` | Shared macro definitions |
| `custom-apps.json` | Applications added manually to the Apps panel |
| `dial-presets.json` | User-created dial presets shared across devices and profiles |
| `icon-packs.json` | Shared registrations of external icon-pack folders; placed icons are stored separately as assets |
| `ui-settings.json` | Shared language, theme, default font, startup/window preferences, recent symbols, and update preferences |
| `layer-defaults.json` | Shared layer appearance and defaults for newly assigned apps |
| `mcp.json` | Whether AI agents may connect, the port and the access token |
| `companions.json` | Global master and companion group definitions |
| Plugin config files | Integration-specific settings |

Per-device layout is scoped by serial number when possible. Existing file names stay stable: adding a second identical device creates a separate serial-scoped file rather than renaming the first device's file. The per-device layout contains that device's profiles, workspaces, stable page ids, custom folders, and device-specific settings. If a config file is corrupted, LoupixDeck creates a backup before writing a fresh file.

### Returning to a version before v1.68

Starting with v1.68, editing or assigning commands can write structured command arrays into device configurations, `macros.json`, and `dial-presets.json`. Unedited legacy command strings remain readable by older versions. An older app cannot read an array-form file: it may move the file to `<file>.corrupted.<date>.bak` and start with an empty configuration.

Before the first save that introduces this format into an existing file, LoupixDeck attempts a one-time backup beside it as `<file>.prestructured.YYYYMMDD_HHMMSS.bak`. It does not create another if such a backup already exists or the file already contains structured commands. A backup failure is logged but does not prevent saving, so verify that the backup exists and keep your own copy.

To downgrade, close LoupixDeck first, preserve the current config directory separately, and restore each needed prestructured backup to its original file name before starting the older app. Changes made after those backups are not included. A newly created file has no previous version to back up. Do not rely on reopening the current files in an older version as a conversion method.

## Troubleshooting

### Device is not detected

- On Linux, open `Settings > Diagnostics`, run the checks, and select **Device Access**. The page distinguishes missing permissions or rules from a port held by another process and provides the matching next step.
- If the deck is plugged in but the empty state remains, another program may be holding its serial port. LoupixDeck keeps retrying in the background; close the vendor application or service if you want to release the port immediately.
- A busy device does not appear in the selector until its serial link succeeds. You do not need to restart LoupixDeck after the port is released.
- Unplug and reconnect the device.
- Try `Settings > General > Reconnect`.
- If a device re-enumerates after a cable or power change, LoupixDeck re-resolves its serial port when exactly one device with the saved USB identity is present. Disconnect duplicate matching devices before retrying.
- On Linux, check that udev rules were installed and reconnect the device.
- If a Razer Stream Controller X is detected on Linux but its keys do nothing, rerun the current Linux installer and reconnect the device. A manual udev setup also needs this additional HID-raw rule:

  ```udev
  SUBSYSTEM=="hidraw", ATTRS{idVendor}=="1532", ATTRS{idProduct}=="0d09", MODE="0666"
  ```

- An MX Creative Keypad that is not detected on Linux needs its own HID-raw rule; it has no serial port. Its support is experimental, see [MX Creative Keypad (experimental)](#mx-creative-keypad-experimental):

  ```udev
  SUBSYSTEM=="hidraw", ATTRS{idVendor}=="046d", ATTRS{idProduct}=="c354", MODE="0666"
  ```

- Avoid unreliable USB hubs.

### Macros do not affect the target app

- On Windows, try the standard SendInput backend first. Interception is available only on x64.
- On macOS, check LoupixDeck's Accessibility permission under System Settings > Privacy & Security.
- If a Windows x64 target app reads raw input, consider the optional Interception driver.
- Some games or protected applications may block synthetic input.
- On Linux, check `uinput` and input group permissions.

### Macro recording does not work on Linux

Recording needs read access to `/dev/input/event*`. The installer attempts to handle this through group permissions, but you may need to log out and back in after group changes.

### Screensaver does not play

- Check the selected **Source** in `Settings > Screensaver`.
- For a video source: install the `ffmpeg` package and make sure `ffmpeg` is on `PATH`. It takes frames from the clip. A plugin is not required for a clip you already have.
- Try a lower FPS limit.
- Test with a simple local video file.
- For a plugin source: open the Plugins window, make sure the plugin is still installed and enabled for the current device, and check that it is selected in the screensaver picker.

### Video wallpaper does not play

- Make sure the clip is assigned to the page's main wallpaper rather than a left or right side slot.
- Install `ffmpeg` and make sure it is on `PATH`.
- Check that the selected video file still exists at its saved path.
- If one side remains static, check whether that side has its own still wallpaper, which intentionally appears over the main clip.
- Leave a screensaver, plugin display takeover, folder, or other exclusive touch-grid view; wallpaper playback pauses while one of them owns the display.

### Profile Rules do not work on Linux

- Run `Settings > Diagnostics` and check the detected compositor and active focus monitor.
- Native Wayland focus tracking supports COSMIC, sway, niri, Hyprland, and KDE Plasma, including native Wayland windows. Its connection reconnects after a compositor restart. KDE Plasma reports the focused window from a KWin script.
- GNOME, and sessions where native tracking cannot connect, fall back to `xprop`; only X11/XWayland windows can trigger rules through that backend. Install `xprop` when the diagnostics identify it as the active backend.
- If a focused app has no matched process name, use its reported Wayland `app_id` in the rule. Check the matching process/title and priority settings too.

### Wrong profile or workspace keeps opening

- Open `Settings > Profile Rules` and check whether automatic switching is enabled.
- Check the priority of matching rules. The highest-priority match wins.
- Check the `When leaving matched apps` setting; it decides whether the profile stays, returns to the previous profile and pages, or switches to a fixed fallback profile.
- If you just switched profile or workspace manually, automatic switching waits until the foreground app changes before taking over again.

### Plugin commands are missing

- Open **Plugins > Plugin Store** and install a missing catalogue plugin, or update it if a compatible release is available.
- Check any CPU-architecture reason shown for a disabled plugin. An x64-only native plugin cannot run in an ARM64 host; install a matching package when offered.
- For **Needs attention**, read the plugin's requirement details, apply its suggested fix, then choose **Check again**. On Linux, Device Doctor also reports those requirements.
- On the installed-plugins page, check whether the plugin is enabled for the current device.
- If you use more than one device, enable the plugin on the device where you want to use it.
- Restart LoupixDeck if the plugin page says some changes need a restart.
- An unavailable plugin command remains assigned and is not executed as shell text. Reinstalling and enabling its plugin restores it.
- A loaded plugin group with no currently available commands stays visible as a grey information row. For example, this can happen when an integration is enabled but no matching external device is connected.
- Confirm that external services such as OBS, Spotify, or monitoring tools are running and configured.
- For LibreHardwareMonitor, confirm that LibreHardwareMonitor is running in the background and that its HTTP web server is enabled. If the web server uses authentication, check the username and password in the plugin settings.

### Side strips or dials stop updating

Update to v1.43.1 or later if an older installation freezes its side strips or dial displays after repeated turns, especially in a plugin folder. Current releases recover from a missed or delayed device reply with a short pause rather than permanently stopping drawing. If a connection problem remains on Linux or macOS, `LOUPIXDECK_LEGACY_SERIAL=1` selects the older serial behavior for troubleshooting; the normal backend has lower idle CPU usage.

### Monitoring tiles look wrong or still use old settings

Sensor plugins changed from plain text output to tile rendering. If an old Argus, HWiNFO, or LibreHardwareMonitor button looks wrong after updating, remove the old sensor command or plugin-specific layer/settings from the button and add the sensor command again.

### Collecting crash logs

If LoupixDeck cannot start, current Windows releases first show the startup error in a message box instead of closing silently. If LoupixDeck closes unexpectedly after startup, start it with a diagnostics flag to record what happened:

```bash
./LoupixDeck --crashlog
```

On Windows:

```powershell
.\LoupixDeck.exe --crashlog
```

- `--crashlog` writes unhandled errors to a `crash.log` file in the LoupixDeck user config directory.
- `--firstchance` additionally logs every internal error as it is thrown. This is very noisy and is only meant for deep debugging. It implies `--crashlog`.

These flags cover managed errors. Native crashes are not captured this way; for those, the standard .NET minidump environment variables can be used instead. Attaching `crash.log` to a bug report helps a lot.

## Notes and Limitations

- The project is actively developed, so this manual may lag behind new features.
- macOS support is experimental; report platform-specific problems with the app and plugin versions.
- Plugin command lists can differ by installed version.
- Shell commands and macros are powerful. Only assign commands you trust.
- Runtime CLI updates are temporary and reset when the page is redrawn or the app restarts.
