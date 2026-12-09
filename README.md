# Voltrix

<img width="3840" height="2160" alt="Xoeris Voltrix Artwork (Compressed)" src="https://github.com/user-attachments/assets/32d0d369-6d35-4a33-8f32-06e02c8c8ed6" />


<p align="center">
  <a href="https://github.com/Xoeris/Voltrix"><img alt="GitHub" src="https://img.shields.io/badge/GitHub-Xoeris%2FVoltrix-181717?style=for-the-badge&logo=github&logoColor=white"></a>
  <a href="https://github.com/Xoeris/Voltrix/stargazers"><img alt="Stars" src="https://img.shields.io/github/stars/Xoeris/Voltrix?style=for-the-badge&logo=github&color=FFDE00"></a>
  <a href="LICENSE"><img alt="License: BSD 3-Clause" src="https://img.shields.io/badge/License-BSD%203--Clause-blue?style=for-the-badge"></a>
  <a href="https://youtu.be/2_8ysb_g2s8"><img alt="Showcase on YouTube" src="https://img.shields.io/badge/Showcase-YouTube-FF0000?style=for-the-badge&logo=youtube&logoColor=white"></a>
</p>

<p align="center">
  <img alt="Linux" src="https://img.shields.io/badge/Linux-FCC624?style=for-the-badge&logo=linux&logoColor=black">
  <img alt="Arch Linux" src="https://img.shields.io/badge/Arch_Linux-1793D1?style=for-the-badge&logo=archlinux&logoColor=white">
  <img alt="Wayland" src="https://img.shields.io/badge/Wayland-FFBC00?style=for-the-badge&logo=wayland&logoColor=black">
  <img alt="Rust" src="https://img.shields.io/badge/Rust-000000?style=for-the-badge&logo=rust&logoColor=white">
  <img alt=".NET 8" src="https://img.shields.io/badge/.NET_8-512BD4?style=for-the-badge&logo=dotnet&logoColor=white">
  <img alt="C#" src="https://img.shields.io/badge/C%23-239120?style=for-the-badge&logo=csharp&logoColor=white">
  <img alt="Avalonia" src="https://img.shields.io/badge/Avalonia-8B44AC?style=for-the-badge&logo=avaloniaui&logoColor=white">
  <img alt="Python" src="https://img.shields.io/badge/Python-3776AB?style=for-the-badge&logo=python&logoColor=white">
  <img alt="C++" src="https://img.shields.io/badge/C%2B%2B-00599C?style=for-the-badge&logo=cplusplus&logoColor=white">
  <img alt="Smithay" src="https://img.shields.io/badge/Smithay-DEA584?style=for-the-badge&logo=rust&logoColor=black">
  <img alt="OpenGL ES" src="https://img.shields.io/badge/OpenGL_ES-5586A4?style=for-the-badge&logo=opengl&logoColor=white">
  <img alt="PipeWire" src="https://img.shields.io/badge/PipeWire-1F2430?style=for-the-badge&logo=pipewire&logoColor=white">
  <img alt="systemd" src="https://img.shields.io/badge/systemd-FFFFFF?style=for-the-badge&logo=systemd&logoColor=black">
  <img alt="Chromium" src="https://img.shields.io/badge/Chromium_(CEF)-4285F4?style=for-the-badge&logo=googlechrome&logoColor=white">
  <img alt="Bash" src="https://img.shields.io/badge/Bash-4EAA25?style=for-the-badge&logo=gnubash&logoColor=white">
  <img alt="XWayland" src="https://img.shields.io/badge/XWayland-FFBC00?style=for-the-badge&logo=xorg&logoColor=black">
</p>

<p align="center">
  <a href="https://github.com/Xoeris/Voltrix/issues"><img alt="Issues" src="https://img.shields.io/github/issues/Xoeris/Voltrix?style=for-the-badge&logo=github"></a>
  <a href="https://github.com/Xoeris/Voltrix/pulls"><img alt="Pull requests" src="https://img.shields.io/github/issues-pr/Xoeris/Voltrix?style=for-the-badge&logo=github"></a>
  <a href="https://github.com/Xoeris/Voltrix/commits/main"><img alt="Last commit" src="https://img.shields.io/github/last-commit/Xoeris/Voltrix?style=for-the-badge&logo=git&logoColor=white"></a>
  <a href="https://github.com/Xoeris/Voltrix/fork"><img alt="Forks" src="https://img.shields.io/github/forks/Xoeris/Voltrix?style=for-the-badge&logo=github"></a>
  <a href="https://github.com/Xoeris/Voltrix/watchers"><img alt="Watchers" src="https://img.shields.io/github/watchers/Xoeris/Voltrix?style=for-the-badge&logo=github"></a>
</p>

A Wayland desktop for Linux: its own compositor written in Rust on Smithay, a desktop shell and a set of apps
written in C# with Avalonia. It replaces the display manager too, with its own session selector and lock screen.

Voltrix is still in development and mostly tested on Arch Linux. Keep your old desktop
installed and back up your data before using it every day.

## Preview

![Voltrix Desktop Preview](screenshots/Screenshot01.png)

| | |
| --- | --- |
| ![Voltrix Preview 2](screenshots/Screenshot02.png) | ![Voltrix Preview 3](screenshots/Screenshot03.png) |
| ![Voltrix Preview 4](screenshots/Screenshot04.png) | ![Voltrix Preview 5](screenshots/Screenshot05.png) |
| ![Voltrix Preview 6](screenshots/Screenshot06.png) | ![Voltrix Preview 7](screenshots/Screenshot07.png) |
| ![Voltrix Preview 8](screenshots/Screenshot08.png) | ![Voltrix Preview 9](screenshots/Screenshot09.png) |
| ![Voltrix Preview 10](screenshots/Screenshot10.png) | ![Voltrix Preview 11](screenshots/Screenshot11.png) |

## Showcase

Watch the Voltrix showcase on YouTube: [Voltrix Showcase](https://youtu.be/2_8ysb_g2s8)

## What you get

**The desktop.** A dock with pinned and running apps, an app drawer, a sidebar with quick panels (Wi-Fi, Bluetooth,
battery, displays, audio, fans and performance), a Dynamic Island at the top for media and notifications, and a tray.
Modes let you keep separate desktops (sidebar items, wallpaper, tray) and switch between them; you can rename them,
change their icon and colour, or add your own. The audio panel sets output and input devices and the volume of each
app.

Panels are blurred by the compositor on the GPU. Corners can be rounded (default) or sharp, and app windows get the
same rounded corners and borders. The accent colour is shared by every Voltrix app.

**Windows.** Maximise, fullscreen, minimise to the dock, a recent-apps view (`Super+Tab`) and cycling through an app's
windows. Games from Steam, Proton and Wine are maximised to fit the screen instead of covering the dock, and get their
own dock icon and title.

**Login and locking.** Voltrix runs straight from systemd on tty1, so no other display manager is needed. The session
selector checks your password with PAM, then turns into the desktop. `Super+L` locks, `Super+M` goes back to the
selector. If the session keeps failing, a recovery terminal starts on tty8.

**Apps.** Settings, Filewave (file manager, also used as the file picker for browsers and GTK/Qt apps through
`xdg-desktop-portal`), a terminal, HIDE (code and text editor), XoArx (zip, tar.gz and iso archives), Musify (music),
Medialux (video), Aurevia (web browser), Ariasphere (system-wide equaliser and audio effects on PipeWire, using
FxSound's DSP), a keychain that implements the Secret Service API, and a
GRUB theme and Plymouth boot logo.

**Other.** Screenshots and screen recording with sound, reconnecting to the last Wi-Fi network and Bluetooth device,
switching audio to a newly connected device, per-device keyboard profiles, custom cursors, lid and power button
actions, and the `vlt` command, which controls nearly all of it from a terminal.

## Requirements

Voltrix currently targets Linux on `linux-x64` and uses Wayland. Building from source requires:

- .NET SDK 8 and .NET SDK 10 (Settings targets .NET 10, the other apps .NET 8).
- A stable Rust toolchain with Cargo, plus `make` and a C toolchain.
- Wayland, libinput, libseat, DRM/GBM, EGL/OpenGL, Pixman, XKBCommon, and Xwayland development libraries required by the compositor build.
- `pkg-config` and the native development packages for the target distribution.

### Interactive terminal installer

Run the terminal-only, numbered setup wizard from Kitty or another Linux terminal. It requires an interactive terminal: double-clicking `Installer.sh` in a file manager will not work because there is no terminal for its menus and prompts. Open a terminal, change to the project directory, then run:

```bash
./Installer.sh
```

It walks through installing, then lets you pick wallpapers, audio and display settings and your profile, and has a menu
for the `vlt` commands. Installing from it runs `Install.sh`.

Runtime integrations are optional and depend on the feature being used. These can include PipeWire/PulseAudio tools (`wpctl` or `pactl`), `brightnessctl`, `playerctl`, `xcalib`, `mpvpaper`, FFmpeg, and ImageMagick. Some controls are hardware- or compositor-dependent.

The desktop hardware watcher uses `pactl` for audio sink hotplug. NetworkManager and BlueZ manage Wi-Fi and Bluetooth connections directly; Voltrix does not issue reconnect or radio-power commands during transient link drops. The watcher starts with the desktop shell; an already running shell loads an installed update on its next start.

The scripts are written for Arch Linux. On other distributions, install the equivalent SDKs, libraries and tools with your package manager.

## Build and install

Build everything into `build/`:

```bash
./Build.sh
```

To build only some apps, list them: `./Build.sh --components desktop,settings`. The names are `desktop`,
`lockscreen`, `filewave`, `arx`, `msc` (Musify), `aur` (Aurevia), `medialux`, `afx` (Ariasphere), `hide`,
`terminal`, `settings` and `launcher`. The compositor, session manager, recovery and app registry are always built.
`Install.sh` takes the same option, and `--no-restart` installs without restarting the session; run `vlt reload`
afterwards to load it.

The `Recovery/` subproject provides the independent terminal recovery command
and service, and is included in the normal build/install. See [Recovery](Recovery/README.md)
for every recovery command. Set `VOLTRIX_RECOVERY_SOURCE` to use a different source location.

Install Voltrix as a separate login session. The installer uses `sudo` when it is not run as root:

```bash
./Install.sh
```

The installer configures a Voltrix-owned systemd PAM session on tty1. Its own
fullscreen Session Selector authenticates the selected user with PAM, then hands
the live compositor to the Voltrix Desktop. No third-party login manager is
used. By default the installer selects the invoking user; pass `--user NAME` to
choose explicitly:

```bash
sudo ./Install.sh --enable-session-service --user <username>
```

Installation enables `voltrix.service` and sets `graphical.target`, but does not
start the service. Reboot, or run `sudo systemctl start voltrix` from a TTY. If a
different display manager owns `display-manager.service`, the installer prints
the exact command to replace it; add `--replace-display-manager` only when you
intend to disable that manager. To disable the direct session and restore the
saved default target, run `sudo ./Install.sh --disable-session-service`.

At boot, systemd opens a PAM/logind session for the selected user and starts the
Voltrix compositor with the Session Selector as its only visible surface. The
selector verifies the user's password through PAM `login`; after successful
authentication, it switches the same compositor to the Desktop shell. `Super+M`
returns to the selector and `Super+L` opens the lock screen. The Linux user
session already exists behind the selector, so this is not a pre-login security
boundary; full disk encryption is recommended. Never put the password in a
config file.

After repeated service failures, systemd starts the static, authenticated
`voltrix.recovery.service` on TTY8. It does not restart Voltrix automatically;
use `voltrix.recovery start voltrix` to retry. Ctrl+Alt+F2 remains the text login
fallback. See [direct session setup](Manager/README.md) and [recovery](Recovery/README.md).

### Preview without replacing the current desktop

Use the nested preview from an existing graphical session:

```bash
./Preview.sh
```

Or use the preview and session-selector modes exposed by `Init.sh`:

```bash
./Init.sh
./Init.sh --session
```

The direct DRM/udev login session is started by `voltrix.service` on tty1, not over another active compositor.

### Restart after changes

`Restart.sh` must be run inside the currently active Voltrix session. It builds and installs the current tree, then asks the running Voltrix session to restart so the new session processes load the installed build:

```bash
./Restart.sh
```

The equivalent in-session command is `vlt restart`.

## Keyboard and session controls

The compositor and shell provide common desktop actions, including Super-based app/window controls, app-task cycling, the recent-apps view, screenshots, and region screenshots. Screenshot key handling may depend on the keyboard firmware; on some keyboards the physical Print Screen key is emitted as a modified key such as `Fn+Print Screen`.

The lock and logout shortcuts are `Super+L` and `Super+M`. `Super+Tab` opens the recent-apps interface. Bare Print Screen captures the screen immediately; Shift+Print Screen starts region selection, and Escape cancels an active selection. Some keyboard firmware reports Print Screen under a different key or modifier combination, so behavior may vary by device.

On Lenovo Legion laptops with the `legion_laptop` driver, `Alt+Shift+1` to `Alt+Shift+4` set a fan tier (Quiet, Balanced, High, Performance) and `Alt+Shift+F` toggles full fan speed. Both switch the power mode to Custom first, because the firmware only follows the fan curve there; turning full speed off restores the previous mode. Full speed only works on AC power, and Voltrix shows a notice when the charger is unplugged.

## `vlt` command reference

Run `vlt help` or `vlt -h` for the installed command's usage. Running `vlt` without arguments prints a short help hint. Paths containing spaces should be quoted. Wallpaper and profile changes are stored for the current user; some display and hardware actions require a supported output or utility.

### Session

```bash
vlt start
vlt stop
vlt stop all
vlt pause
vlt reload     # reload the System UI (keeps running apps)
vlt restart    # full compositor switch / session restart
vlt kill
vlt reboot
vlt shutdown
```

`vlt start` starts the installed direct PAM session through systemd. From a
TTY, use `sudo vlt start` if systemd requests administrator authorization.
Use `vlt start emulation` for a development preview inside the current
graphical desktop.

- `start` starts the installed systemd session service; it does not launch a second compositor.
- `stop` logs out of the current Voltrix session; `stop all` requests a fresh session restart.
- `pause` toggles the Voltrix pause state.
- `restart` restarts the active Voltrix session.
- `kill` forcibly terminates the current user's Voltrix compositor sessions. **This can leave the display unusable if no other compositor or display manager can recover it.** It requires typing `CONTINUE` at the confirmation prompt.
- `reboot` and `shutdown` invoke the system reboot and power-off actions.

The Dock app context menu offers `Pin app to Dock` or `Unpin app from Dock` based on the app's current state. `Close app` hides its windows into Tray-System when a matching tray application is registered; otherwise, it minimizes the windows to the Dock.

### Developer mode and logs

Developer mode persists in the XDG config directory and enables trace-level compositor logging, full Rust backtraces, and developer-only commands. Enabling or disabling it updates a running compositor immediately when the command is run from that session; otherwise the setting applies at the next start.

```bash
vlt developer enable
vlt start emulation
vlt logs all                 # follow all current log files
vlt logs crash               # follow crash and panic messages
vlt logs errors
vlt logs warnings
vlt logs save
vlt logs save "/path/to/name.xtf"
vlt logs clipboard           # Enter copies captured lines; Ctrl+C saves them
vlt developer disable
```

The windowed emulation runs as a separate nested compositor and writes its log under `~/.local/state/voltrix/`. `vlt logs save` gathers the current log files into a timestamped `.xtf` file in the home directory. Clipboard capture uses `wl-copy`, `xclip`, or `xsel` when available. All `vlt logs` commands and `vlt start emulation` require developer mode.

### Desktop, lock-screen, and session-selector wallpaper

`vlt set wallpaper` applies wallpaper choices to all three surfaces: the Desktop, Lockscreen, and Session Selector. Voltrix remembers the most recently selected static and live wallpaper for each surface, including image/color and animated-file choices. `latest` restores that saved choice. The desktop `static` and `live` shortcuts switch between its saved static and live choices.

```bash
vlt set wallpaper static
vlt set wallpaper static latest        # restore each surface's latest static choice
vlt set wallpaper live latest          # restore each surface's latest live choice
vlt set wallpaper color "#FFFFFF"
vlt set wallpaper drawable "/path/to/image.svg"
vlt set wallpaper animation "/path/to/video.mp4"
vlt set wallpaper animation                 # toggle playback on all three surfaces

vlt set desktop wallpaper static       # switch to the latest static choice
vlt set desktop wallpaper live
vlt set desktop wallpaper color "#FFFFFF"
vlt set desktop wallpaper drawable "/path/to/image.svg"
vlt set desktop wallpaper animation "/path/to/video.mp4"
vlt set desktop wallpaper animation         # toggle desktop playback

vlt set lockscreen wallpaper static
vlt set lockscreen wallpaper static latest
vlt set lockscreen wallpaper live latest
vlt set lockscreen wallpaper color "#FFFFFF"
vlt set lockscreen wallpaper drawable "/path/to/image.png"
vlt set lockscreen wallpaper animation "/path/to/video.mp4"
vlt set lockscreen wallpaper animation      # toggle pause/resume

vlt set session wallpaper static
vlt set session wallpaper static latest
vlt set session wallpaper live latest
vlt set session wallpaper color "#FFFFFF"
vlt set session wallpaper drawable "/path/to/image.png"
vlt set session wallpaper animation "/path/to/video.mp4"
vlt set session wallpaper animation         # toggle pause/resume
```

Supported image and animation formats depend on the installed decoders and playback utilities. Animation playback may require `mpvpaper` and FFmpeg. Wallpaper files must exist and be readable by the user running the session.

### Audio and display

```bash
vlt set audio volume "50"
vlt set audio output "speaker name or id"
vlt set audio mute

vlt set time "gmt+7"               # set system timezone by GMT/UTC offset (e.g. "gmt + 7", "gmt-5", -12 to +14)
vlt set time auto                  # enable NTP time sync and auto-detect timezone
vlt set usb max                    # enable USB 3.0+, fast charging, Thunderbolt file transfer, and MTP optimization
vlt set usb balance|status         # restore balanced USB power management or inspect USB state

vlt set color accent "#FF5A5F"   # global accent colour of every Voltrix app (live); "reset" restores the default
vlt get color accent
vlt set theme rounded|sharped    # switch desktop & window corner theme (default: rounded)
vlt get theme

vlt set display brightness "75"
vlt set display fps auto         # cap compositor FPS ("auto" for native refresh rate, or 24–360)
vlt set display monitor "1"
vlt set display rotation "90"
vlt set display size "1,25"
vlt set display padding top "50"
vlt set display margin top "50"
vlt set display effect invert
vlt set display off
```

Display scaling, monitor selection, rotation, and FPS capping are applied through Voltrix's compositor IPC and config (`~/.config/voltrix/display-fps.conf`); they do not depend on `wlr-randr` or the wlr output-management protocol. The internal panel's refresh rate follows `refresh_hz` in `~/.config/voltrix/display.json` (for example `{"refresh_hz": 60}`), applied at startup and within two seconds of the file changing; the panel's supported rates are published to `$XDG_RUNTIME_DIR/voltrix/panel-rates`. Brightness requires supported backlight hardware and `brightnessctl`. `vlt set display off` detects the motherboard/system vendor from DMI (`/sys/class/dmi/id/`) to pick the matching backlight driver + `bl_power` blanking on laptops, and falls back to VESA DPMS power-off (`ddcutil setvcp D6 04`) on desktop motherboards without an internal backlight. Audio supports the available `wpctl` or `pactl` integration.

### User profile

```bash
vlt set profile username "old_name" "new_name"
vlt set profile password "new-password"
vlt set profile password - # prompt twice without putting the password in shell history/process arguments
vlt set profile drawable "/path/to/profile-image.png"
vlt set profile animation "/path/to/profile-animation.mp4"
vlt set profile bio "A short profile description"
```

Changing a Unix username or password modifies the system account and may invoke `sudo`; use those commands carefully. Use `vlt set profile password -` for hidden password prompts without putting the password in shell history or process arguments. Prefer the system's interactive account-management tools for sensitive changes.

### Application and device discovery

`vlt scan applications` compares persisted file size and modification time and parses only changed desktop entries. If nothing changed, it leaves the registry cache untouched. `vlt scan applications refresh` reparses current entries and replaces the registry. `vlt scan applications force` ignores all old metadata and regenerates it in one pass. Failed regeneration preserves the previous cache. Both the Desktop drawer and standalone launcher use this registry and reload within about one second, without a compositor restart. Desktop IDs follow XDG directory precedence, including hidden overrides and Flatpak/Snap exports. The cache is `$XDG_CACHE_HOME/voltrix/applications.json` (normally `~/.cache/voltrix/applications.json`).

`vlt scan wifi` and `vlt scan bluetooth` run discovery once and refresh an open device panel. Use `vlt scan wifi interval "1000"` or `vlt scan bluetooth interval "1000"` to persist a recurring interval in milliseconds. The existing user hardware watcher performs scheduled discovery, including when panels are closed. Intervals are a delay after a completed discovery; backend scan time and rate limits still apply. Zero requests back-to-back bounded scans and can consume more power. Negative intervals are rejected. The settings are stored in `~/.config/voltrix/scan-intervals.json` (or the corresponding XDG config directory). Bluetooth devices still need to be discoverable, and scans do not automatically pair them.

### Autorun-System

Autorun-System starts included applications in background mode each time the Desktop session starts, including `vlt reload`, `vlt restart` and `vlt stop` followed by `vlt start`. Its first hardcoded inclusion is native EasyEffects, when `easyeffects` is installed on PATH. Voltrix detects the supported service-mode flag, skips an already running process for the current user, and suppresses duplicate EasyEffects XDG autostart entries. No installation or restart is performed for EasyEffects. Launch diagnostics are saved to `~/.local/state/voltrix/autorun-system.log`. Its virtual sinks/sources remain excluded from automatic audio-device selection.

### Radio power and connection controls

These commands require sudo and save system-wide settings in `/etc/voltrix/radio.json`.
Settings reapply at boot, adapter discovery, and NetworkManager connection activation.

```sh
vlt set autosuspend bluetooth true
vlt set autosuspend bluetooth false
vlt set autosuspend wifi true
vlt set autosuspend wifi false
vlt set connection bluetooth max
vlt set connection bluetooth balance
vlt set connection wifi max
vlt set connection wifi capped "100mbps"
```

Bluetooth `max` disables USB autosuspend; `balance` permits it. These modes do not
increase Bluetooth transmit power or change codecs. Wi-Fi autosuspend controls
runtime device power management and Wi-Fi power saving where supported by the driver.
Wi-Fi `max` disables power saving and removes Voltrix bandwidth limits. A cap uses
upload shaping and download packet policing, separately per Wi-Fi adapter and per
direction. Download policing drops excess packets; actual throughput can be lower.
Rates are positive whole Mbps, for example `100mbps`. Settings do not guarantee
radio link speed or override driver capabilities.

### Lock and unlock audio events

Set custom sound effects for locking (`Super+L` Lockscreen and the Vaultscreen) and unlocking (Lockscreen, Session, and Vaultscreen → Desktop):

```
vlt set audio lock "/path/to/file"
vlt set audio unlock "/path/to/file"
vlt set audio lock|unlock none|reset
vlt set audio status
```

Sounds are stored in `~/.config/voltrix/audio-events.json` and played non-blockingly through Ariasphere (`ariasphere_sink`) when running, falling back to the default audio sink.

### Custom cursors (`.xcur` and `.xcurs`)
Customize individual cursor slots or apply a full **Xoeris Custom Cursor Style (`.xcurs`)** theme:

```
vlt set cursor <name> "/path/to/cursor_file"
vlt set cursor theme "/path/to/cursor.xcurs"
vlt set cursor status|reset
vlt convert zip-to-xcurs "/path/to/zip" "/path/to/xcurs"
```

- Supported `<name>` slots (15): `normal_select`, `help_select`, `working_in_background`, `busy`, `precision_select`, `text_select`, `handwriting`, `unavailable`, `vertical_resize`, `horizontal_resize`, `diagonal_resize_1`, `diagonal_resize_2`, `move`, `alternate_select`, `link_select`.
- Supported cursor file formats: `.cur`, `.ani`, `.png`, `.jpg`/`.jpeg`, `.gif` (static and animated), and `.xcur` (Xoeris Custom Cursor Extension).
- `.xcurs` is a custom-header (`XCURS\x00` + metadata JSON + SHA-256 checksum) ZIP archive storing `<Theme>.xcurs/<slot>.<ext>` entries; `vlt convert zip-to-xcurs` converts cursor `.zip` packs (including flat, nested, and Windows `Install.inf` packs) into `.xcurs`.
- Generated XCursor binaries (24, 32, and 48 px with preserved hotspots and animation frame delays) are installed into `~/.local/share/icons/voltrix-custom/` (linked from `~/.icons/default/index.theme`, GTK 3/4 `settings.ini`, and `gsettings`), and the Voltrix compositor reloads cursors live over its control socket and exposes `wp_cursor_shape_v1`.

### Laptop lid and power button
Laptops only (a battery and a lid switch must both exist; desktops and VMs are refused):

```
vlt set close-lid shutdown|sleep|none
vlt set open-lid autostart|none|status
vlt set power-button shutdown|sleep|none
```

`close-lid` and `power-button` apply on battery and while charging. They are written to `/etc/systemd/logind.conf.d/90-voltrix-power.conf` (overriding older files such as `60-voltrix-lid.conf`) and logind is told to reload with SIGHUP, so sessions keep running. The docked case (lid closed with an external display) stays "do nothing".

`open-lid autostart` enables firmware-level Flip to Boot (automatically powering the laptop on when the lid opens, and ensuring ACPI lid wakeup is enabled) via Linux `firmware-attributes` (`FlipToBoot`, `PowerOnLidOpen`, `PowerOnWhenLidIsOpened`), platform driver attributes (`flip_to_boot`), or the Lenovo UEFI `FBSWIF` NVRAM variable (`open-lid none` disables it; `open-lid status` shows the current state and backend). Settings > Power & thermal shows these choices on a laptop and hides unsupported ones.

### Blur quality
```
vlt set blur realtime|high|balanced|wallpaper|off
vlt get blur
```
`realtime` blurs on the GPU inside the compositor. `high` and `balanced` instead capture a small copy of what is behind
the panels, blur it on the CPU and hand it to the shell; they only capture when something behind a panel changed, and
slow down when capturing gets expensive.

| Level | Behaviour |
|---|---|
| `realtime` | **GPU blur in the compositor** (dual-Kawase shader passes), drawn every frame under the panels; no readback, no file. Needs the new compositor (`vlt restart`). If the GL driver refuses the shaders the panels fall back to tint only; set `balanced` to return to the CPU path |
| `high` | Live capture, up to ~20 updates a second, 384 px wide |
| `balanced` | Live capture, ~10 updates a second, 256 px wide (default) |
| `wallpaper` | No capture: panels show your wallpaper, blurred once when it changes |
| `off` | No blur: solid tinted panels |

The setting lives in `~/.config/voltrix/blur.json` and is picked up within a second.

### Screenshots and screen recording
| Action | Default keys | What it does |
|---|---|---|
| `screenshot` | `PrtSc`, `Ctrl+Shift+P` | Instant full-screen screenshot to `~/Pictures/Screenshots` (also copied to the clipboard) |
| `screenshot-menu` | `Shift+PrtSc`, `Ctrl+Alt+P` | Capture menu: **Region**, **Window**, **Fullscreen** |
| `screenrecord` | `Ctrl+Super+R` | Starts an instant full-screen recording to `~/Videos/Screen Recordings`; press again to stop. A red dot and `mm:ss` timer appears top right on the recorded screen but is not in the video |
| `screenrecord-menu` | `Ctrl+Super+Shift+R`, `Ctrl+Alt+R` | Same menu for recording (also stops a running recording) |

`Esc` cancels a menu, region or window selection. Window mode lists the application windows on the display and highlights the one under the pointer.

**Sound in recordings.** In the recording menu (`Ctrl+Super+Shift+R` / `Ctrl+Alt+R`) the **Audio** button cycles System sound, Microphone, System + mic and Off, and remembers the choice; the instant `Ctrl+Super+R` recording uses the same choice. Recordings include audio: `vlt set recording audio system|mic|both|none` chooses what (default `system`, the sound the computer plays through the default output; `mic` is the default microphone; `both` mixes them; `none` records silently). It applies to the next recording and follows the default output and input at the moment a recording starts. If no PipeWire/PulseAudio server answers, the recording is made without sound instead of failing. `vlt get recording audio` shows the setting.

Override any binding with `vlt set shortcut ACTION "Ctrl+Shift+P, Alt+P"` (an action you set replaces all of its defaults; `reset` restores them, `none` disables it); `vlt get shortcuts` shows what is active. The file is `~/.config/voltrix/shortcuts.tsv`, inside the Voltrix config directory, so it is part of the active configuration bundle. Device keys can also use the action names `screenshot`, `screenshot-menu`, `screenrecord`, `screenrecord-menu` in `device-keymap.tsv`.
Recording runs inside the compositor and sends the frames to `ffmpeg` (H.264, 30 fps).

## Architecture and flows

The diagrams follow `Compositor/src` (Rust), `Manager` (session selector and the `vlt` script), `Launcher` (the desktop shell) and the build and install scripts. The compositor and the shell are separate processes: they share files and Unix sockets under `$XDG_RUNTIME_DIR`, not a library.

### Architecture

```mermaid
flowchart TD
    Sd["systemd voltrix.service on tty1, PAM session"] --> Comp["voltrix-compositor, Rust, Smithay"]
    Comp --> Sel["Session Selector, VoltMgr"]
    Comp --> Desk["VoltDsk desktop shell, Launcher"]
    Comp --> Lock["Lock screen, or the vault unlock screen"]
    Comp --> Wall["Wallpaper helper"]
    Comp --> Xw["Xwayland for X11 apps"]
    Desk --> Apps["Apps: Settings, Filewave, terminal, HIDE, XoArx, Musify, Medialux, Aurevia, Ariasphere, keychain"]
    Vlt["vlt CLI, Python"] --> Cfg[("~/.config/voltrix: theme, blur, modes, keymaps")]
    Vlt --> Comp
    Vlt --> Desk
    Desk --> Cfg
    Comp --> Cfg
    Rec["voltrix.recovery.service on tty8"] -.->|"after repeated failures"| Sd
```

The compositor starts the shell, wallpaper, lock and selector as child processes and gives them `WAYLAND_DISPLAY`, `XDG_CURRENT_DESKTOP=Voltrix`, `VOLTRIX_SESSION=1` and a per-compositor frame directory in `VOLTRIX_FRAME_ASSET_DIR`.

### Boot, login and handoff

```mermaid
sequenceDiagram
    participant S as systemd
    participant C as Compositor
    participant L as Session Selector
    participant P as PAM login
    participant D as Desktop shell
    S->>C: start on tty1 with a logind session
    C->>L: spawn as the only visible surface
    L->>P: verify the password for the current user
    alt wrong password
        P-->>L: refused, stay on the selector
    else ok
        L->>C: start-desktop request with its own pid
        C->>C: check selector is active and the caller is the selector's process
        opt first run
            C->>D: start the Welcomer instead
        end
        C->>D: start the desktop shell on the same Wayland socket
    end
    Note over C,D: Super+M returns to the selector with the desktop kept running behind it. Super+L starts the lock screen.
    S-->>S: repeated service failures start voltrix.recovery.service on tty8
```

The selector is not a pre-login boundary, because the Linux user session already exists while it is shown. Full disk encryption is recommended.

### Compositor and shell file IPC

```mermaid
flowchart LR
    subgraph Shell["VoltDsk"]
        B["PublishBlurRegions"]
        O["PublishOverlayRegions"]
        M["Mode switch animation"]
        W["Zenith wave"]
        Rdy["Desktop ready marker"]
    end
    subgraph Dir["$XDG_RUNTIME_DIR/voltrix-frame-PID/"]
        F1["blur-regions-N.tsv"]
        F2["overlay-regions-N.tsv"]
        F3["mode-transition-N"]
        F4["zenith-wave-N"]
        F5["desktop-ready"]
        F6["ui-request"]
    end
    subgraph Comp["Compositor"]
        R1["GPU dual-Kawase blur and glass masks"]
        R2["Input regions: clicks reach overlays"]
        R3["Mode transition shader"]
        R4["Wave overlay"]
    end
    B -->|"atomic write and rename"| F1 --> R1
    O --> F2 --> R2
    M --> F3 --> R3
    W --> F4 --> R4
    Rdy --> F5
    CLI["vlt set mode"] --> F6 --> Shell
```

Transition and wave files count only when they are newer than 400 ms and 250 ms, so a stale file never draws. Every interactive overlay must be listed in the overlay file or Wayland clicks pass through it, and every glass panel must be listed in the blur file to get blur.

### Blur frame sync

```mermaid
sequenceDiagram
    participant D as Shell, render thread
    participant F as blur-regions-N.tsv
    participant C as Compositor
    D->>D: vsync tick, RefreshBackdropFrame
    D->>F: write regions, then rename into place
    D->>C: commit the shell surface
    C->>F: sync_blur_regions_from_disk on that commit
    C->>C: latch the regions to the output
    C->>C: draw frame N with blur matching the panels in frame N
```

### Switching a mode

```mermaid
flowchart TD
    A["vlt set mode gaming"] --> B{"Same as current-mode.json?"}
    B -->|yes| Z["Already in that mode"]
    B -->|no| C{"A voltrix-frame dir with workspace-state or dock-state.tsv?"}
    C -->|"yes, shell running"| D["Write ui-request: mode gaming"]
    D --> E["Shell plays the transition and swaps the mode files"]
    C -->|"no shell"| F["Copy the mode-scoped files from the config dir into the old mode's folder"]
    F --> G["Copy the new mode's files into the config dir"]
    G --> H["Write current-mode.json"]
```

### The vlt command

```mermaid
flowchart TD
    U["vlt args"] --> Main["main: match the first words"]
    Main --> G1["set and get: theme, blur, cursor, wallpaper, time, audio, display, keymap, config"]
    Main --> G2["session: restart, reload, logs, developer mode"]
    Main --> G3["hardware: vlt.hardware, vlt.radio, vlt.usb, vlt.power, vlt.audio"]
    Main --> G4["afx: audio effects"]
    G1 --> Ex{"Exit code 0 and a command that changes config?"}
    G2 --> Ex
    G3 --> Ex
    Ex -->|yes| Sync["Run vlt.config sync"]
    Ex -->|no| End["Return the code"]
    Sync --> End
    G2 -->|"direct session"| Sys["systemctl on voltrix.service, not killing children"]
    G1 -->|"input change"| Sock["Send reload-input to the compositor's Unix socket"]
```

### Build and install

```mermaid
flowchart TD
    A["./Build.sh, optionally --components"] --> B["Compositor with Cargo"]
    A --> C["Avalonia apps with dotnet publish into build/"]
    A --> D["Session manager, recovery, app registry, always built"]
    B & C & D --> E["./Install.sh, same --components option"]
    E --> F["Copy into system paths, install voltrix.service and PAM config"]
    F --> G{"--no-restart?"}
    G -->|yes| H["vlt reload loads the new build"]
    G -->|no| I["Ask the running session to restart"]
    P["./Preview.sh"] --> J["Nested compositor inside the current desktop"]
    R["./Restart.sh, inside Voltrix"] --> A
```

### User flows

```mermaid
flowchart LR
    subgraph L1["Log in"]
        a1["Boot, selector appears"] --> a2["Type the password"] --> a3["Desktop starts, first run shows the Welcomer"]
    end
    subgraph L2["Work in a mode"]
        b1["Pick a mode on the sidebar rail"] --> b2["Transition plays"] --> b3["Sidebar items, wallpaper and tray change"]
    end
    subgraph L3["Tune the look"]
        c1["Settings, Appearance"] --> c2["Blur quality, panel material, theme, cursor, accent"] --> c3["Shell and compositor re-read the config files"]
    end
    subgraph L4["Something broke"]
        d1["Session fails repeatedly"] --> d2["Recovery terminal on tty8"] --> d3["voltrix.recovery start voltrix"]
    end
```

## Configuration and data

Voltrix uses the standard XDG configuration and runtime locations when available. Preferences and user data are stored under `~/.config/voltrix` and `~/.local/share/voltrix`; session state and compositor IPC are kept under `$XDG_RUNTIME_DIR`, and session logs are stored under `~/.local/state/voltrix`. Session-selector state may be kept in a temporary per-user directory. Screenshots are saved under `~/Pictures/Screenshots`.

The installer places system files under `/usr/local/bin`, `/usr/lib/voltrix`, `/usr/lib/voltrix-session`, `/usr/lib/voltrix-launcher`, and `/usr/share/wayland-sessions`. These installed executable and session paths retain their established names for compatibility; user-facing branding and Voltrix user data use the `Voltrix`/`voltrix` name.

### Named configurations and keymaps

```bash
vlt set config new                 # capture current preferences as ~/voltrix/voltrix.conf
vlt set config new "work"          # capture current preferences as ~/voltrix/work.conf
vlt set config active "work"       # restore an existing configuration
vlt set config                    # open the active configuration in nano, then apply edits
vlt set keymap new "typing"        # add a profile to ~/voltrix/keymap.conf
vlt set keymap active "typing"     # activate an existing profile
vlt set keymap                     # edit ~/voltrix/keymap.conf with nano
```

Configuration files are editable JSON bundles of the files under the user’s Voltrix configuration directory. Text files use `text` entries; artwork uses `base64` entries. Creating a named configuration captures the current settings without activating it. Activation saves the outgoing configuration, validates the incoming bundle, keeps a recovery copy at `~/voltrix/.config-backup.json`, and restores the selected preferences. Successful Voltrix commands synchronize the active bundle; preferences changed through the desktop are captured when switching configurations or opening the configuration editor. Running components load restored preferences on their next refresh or start.

All keyboard profiles live in `~/voltrix/keymap.conf`, with `profiles` and `active` fields. Each profile contains XKB `rules`, `model`, `layout`, `variant`, and `options`. For example, set `layout` to `us` and `options` to `caps:escape`. A profile must be created before activation. Activation updates the running compositor through IPC and persists the chosen keyboard settings for future sessions. A compositor started before this feature was installed needs to be restarted by the user before live activation is available.

Device-specific key actions can be added to a named keymap profile using `bindings`:

```json
"bindings": [
  {"device": "Telink Wireless Gaming Keyboard", "key": "F1", "action": "mute"},
  {"device": "Telink Wireless Gaming Keyboard", "key": "F7", "action": "recent-apps"}
]
```

Device names match exactly; keys use XKB names such as `F1` or `Insert`. Bindings apply without modifiers. Supported media actions include `mute`, `mic-mute`, `volume-down`, `volume-up`, `brightness-down`, `brightness-up`, `play-pause`, `screenshot` (full screen), and `screenshot-region`. Activate changes with `vlt set keymap active NAME`. A compositor containing device-binding support must be running; afterward profile edits apply without another session restart.

### Supported device keymap profiles

Voltrix ships device profiles in `Manager/device-profiles/`. These are repository-maintained JSON defaults installed under `/usr/share/voltrix/device-profiles/`; a profile can be selected without creating it first:

```bash
vlt set keymap list
vlt set keymap active "lenovo-ls5-16IRH8"
vlt set keymap                   # edit your local profile copy
```

`lenovo-ls5-16IRH8` describes the Lenovo Legion Slim 5 16IRH8 (DMI vendor `LENOVO`, product `82YA`). Its bindings match the named laptop input interfaces, so they do not remap an external keyboard. Selection is manual; hardware metadata describes the intended device and does not trigger automatic activation. Modifier shortcuts continue to work normally.

| Laptop key | Profile action |
| --- | --- |
| F1 | Speaker mute |
| F2 / F3 | Volume down / up |
| F4 | Microphone mute |
| F5 / F6 | Brightness down / up |
| F7 | Recent Apps when the device emits F7 |
| Insert | Media play/pause |
| Print Screen | Existing compositor screenshot handling |
| Dedicated media events | Existing play/pause, stop, previous and next handling |

Esc, Tab, Caps Lock, Shift, Super, Ctrl, Alt and navigation keys keep their normal functions. Fn is handled by keyboard firmware. This is a partial support profile: the reported F7 firmware `p` sequence needs raw event verification; plain `p` is not remapped. F8 airplane, F9 Lenovo Star, F10 touchpad, F11 workspace manager and F12 calculator actions are not configured. See the profile's `notes` field for limitations.

To contribute another device:

1. Add `Manager/device-profiles/<stable-device-name>.json`, using the Lenovo profile as an example. Keep `format: "voltrix-keymap-v1"` and include XKB settings, a description, hardware metadata, exact input device names, bindings and known limitations.
2. Obtain input device names from `/proc/bus/input/devices` or `/sys/class/input/event*/device/name`. Verify each physical key's emitted event, including Fn and firmware mode differences. Use XKB symbol names such as `F1` and `Insert` in bindings.
3. Use actions supported by `apply_keymap` in `Manager/vlt.config` and `configured_device_action` in `Compositor/src/input_handler.rs`. New actions must be implemented in both places. Never map ordinary letters to firmware actions without distinguishing the actual firmware chord.
4. Document the device and limitations here, run the installer, then verify the profile on the real hardware and check that other keyboards and modified shortcuts are unaffected.

The installer includes all JSON files in this directory. Built-in defaults are imported into `~/voltrix/keymap.conf` when selected or edited; existing local profiles with the same name are preserved. Profile activation replaces the active bindings rather than merging profiles. Keep an external keyboard's bindings in your local copy if you want both device sets active together. A compositor built before device-binding support requires a new login session once; subsequent binding changes are read on key presses.

### Apply keymap edits

```bash
vlt reload     # reload System UI, active keymap profile, and audio (keeps running apps)
```

Run this inside Voltrix after editing the active keymap profile in `~/voltrix/keymap.conf` to republish device bindings, reload XKB settings, and refresh the System UI without closing running apps.

## Credits

Voltrix and its subprojects use open-source SDKs, libraries and third-party APIs. License texts and notices are in [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

- **XIME**, by **Xoeris** ([`https://github.com/Xoeris/XIME`](https://github.com/Xoeris/XIME)). Shared native C++ and .NET media, lyrics, track-matching, graphics, and utilities library used by `musify`, `medialux`, and `launcher`.
- **Wayland Compositor (`Compositor/`)**:
  - **Smithay** (including Anvil-derived compositor code; see [`Compositor/SMITHAY-LICENSE.txt`](Compositor/SMITHAY-LICENSE.txt)), by **The Smithay Developers** ([`https://github.com/Smithay/smithay`](https://github.com/Smithay/smithay), MIT).
  - **Wayland / libinput / Pixman / Xwayland**, by **freedesktop.org & Contributors** ([`https://gitlab.freedesktop.org/wayland/wayland`](https://gitlab.freedesktop.org/wayland/wayland), [`https://gitlab.freedesktop.org/libinput/libinput`](https://gitlab.freedesktop.org/libinput/libinput)).
  - **libseat / seatd**, by **Kenny Levinsen & Contributors** ([`https://git.sr.ht/~kennylevinsen/seatd`](https://git.sr.ht/~kennylevinsen/seatd)).
- **Desktop Shell & Avalonia Apps (`Launcher/`, `Drawer/`, `Locker/`, `Settings/`, `Manager/`, `Filewave/`, `HIDE/`, `Musify/`, `Medialux/`, `Ariasphere/`, `Aurevia/`, `XoArx/`, `XCU/`)**:
  - **.NET Runtime & SDK**, by **Microsoft & .NET Foundation** ([`https://github.com/dotnet/runtime`](https://github.com/dotnet/runtime), MIT).
  - **Avalonia UI** (`Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Wayland`), by **AvaloniaUI OÜ & Contributors** ([`https://github.com/AvaloniaUI/Avalonia`](https://github.com/AvaloniaUI/Avalonia), MIT).
  - **Inter Font** (`Avalonia.Fonts.Inter`), by **Rasmus Andersson** ([`https://github.com/rsms/inter`](https://github.com/rsms/inter), SIL OFL 1.1).
  - **SkiaSharp & HarfBuzzSharp**, by **Microsoft / Mono & Contributors** ([`https://github.com/mono/SkiaSharp`](https://github.com/mono/SkiaSharp), MIT).
  - **Tmds.DBus.Protocol**, by **Tom Deseyn** ([`https://github.com/tmds/Tmds.DBus`](https://github.com/tmds/Tmds.DBus), MIT).
- **Media, Lyrics & Playback (`Musify/`, `Medialux/`, `HIDE/`)**:
  - **LibVLC & LibVLCSharp**, by **VideoLAN** ([`https://code.videolan.org/videolan/LibVLCSharp`](https://code.videolan.org/videolan/LibVLCSharp), [`https://code.videolan.org/videolan/vlc`](https://code.videolan.org/videolan/vlc), LGPL-2.1).
  - **FFmpeg**, by **The FFmpeg Developers** ([`https://github.com/FFmpeg/FFmpeg`](https://github.com/FFmpeg/FFmpeg)).
  - **TagLib#**, by **Mono / TagLib# Contributors** ([`https://github.com/mono/taglib-sharp`](https://github.com/mono/taglib-sharp), LGPL-2.1).
  - **Entity Framework Core**, by **Microsoft & .NET Foundation** ([`https://github.com/dotnet/efcore`](https://github.com/dotnet/efcore), MIT) and **SQLite**, by **D. Richard Hipp & Contributors** ([`https://github.com/sqlite/sqlite`](https://github.com/sqlite/sqlite)).
  - **yt-dlp** (optional downloader backend), by **yt-dlp Contributors** ([`https://github.com/yt-dlp/yt-dlp`](https://github.com/yt-dlp/yt-dlp), Unlicense).
  - **Third-Party Metadata & Lyrics APIs**, **LRCLIB** by **tranxuanthang** ([`https://github.com/tranxuanthang/lrclib`](https://github.com/tranxuanthang/lrclib)), **MusicBrainz** by **MetaBrainz Foundation** ([`https://github.com/metabrainz/musicbrainz-server`](https://github.com/metabrainz/musicbrainz-server)), and **Deezer API** by **Deezer** ([`https://developers.deezer.com/`](https://developers.deezer.com/)).
- **Audio DSP (`Ariasphere/`)**:
  - **FxSound `DfxDsp` Engine & Factory Presets**, originally by **FxSound LLC** ([`https://github.com/fxsound2/fxsound-app`](https://github.com/fxsound2/fxsound-app)) and adapted via **`fxsound-linux-macos`** (GNU AGPL-3.0-or-later; see `Ariasphere/native/LICENSE`).
- **System & Platform Services**:
  - **systemd / logind**, by **systemd Contributors** ([`https://github.com/systemd/systemd`](https://github.com/systemd/systemd)).
  - **PipeWire**, by **Wim Taymans & PipeWire Contributors** ([`https://gitlab.freedesktop.org/pipewire/pipewire`](https://gitlab.freedesktop.org/pipewire/pipewire)).
  - **BlueZ**, by **The BlueZ Project** ([`https://github.com/bluez/bluez`](https://github.com/bluez/bluez)).
  - **NetworkManager**, by **NetworkManager Contributors** ([`https://gitlab.freedesktop.org/NetworkManager/NetworkManager`](https://gitlab.freedesktop.org/NetworkManager/NetworkManager)).
  - **UPower**, by **freedesktop.org / UPower Contributors** ([`https://gitlab.freedesktop.org/upower/upower`](https://gitlab.freedesktop.org/upower/upower)).

## Troubleshooting

- **The direct session does not start:** switch to TTY2 with Ctrl+Alt+F2, log in, and inspect `systemctl status voltrix` and `journalctl -u voltrix.service -b`.
- **The nested preview does not start:** check the console output and confirm the current desktop exposes a working Wayland or X11 display. Run `./Build.sh` first if no build exists.
- **A hardware control has no effect:** check that the device/output is supported and that its required helper utility is installed. The compositor and `vlt.hardware` may log details to the session log under `~/.local/state/voltrix/`.
- **X11 apps don't open:** XWayland writes its startup log to
  `$XDG_RUNTIME_DIR/voltrix-xwayland-<compositor-pid>.log`, and the compositor log quotes its last lines if it exits.
- **The lock screen does not start:** inspect `journalctl -u voltrix.service -b` and verify the installed lock screen executable and `login` PAM stack.

## Contributing

Bug reports, fixes, features, documentation and device keymap profiles are welcome. See [`CONTRIBUTING.md`](CONTRIBUTING.md) for how to report problems, build and test with the nested preview, and submit pull requests. When reporting a bug, include your distribution, GPU and driver, display backend, steps to reproduce, and relevant session logs, and avoid attaching logs that contain private information.

By contributing, you agree that your contribution is licensed under the BSD 3-Clause License.

## License

Original Voltrix code is licensed under the BSD 3-Clause License; see [`LICENSE`](LICENSE). Copyright (c) 2026 Xoeris.

Voltrix uses third-party software and assets under their own licenses. See [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) and the notices distributed with dependencies. The project license does not relicense those materials.

### Forks and credit

Anyone may fork, modify and redistribute Voltrix, including for commercial use. The BSD 3-Clause License requires that redistributions keep the copyright notice, conditions and disclaimer, and that the names of Xoeris and its contributors are not used to endorse derived products without permission.

If you publish a fork or a project based on Voltrix, please also credit it clearly, for example in your README:

> Based on Voltrix by Xoeris.
