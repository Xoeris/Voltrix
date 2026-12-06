# Voltrix Compositor

Voltrix is becoming a Linux Wayland desktop compositor with the Avalonia desktop dashboard launched as its shell client. The compositor is a native Rust/Smithay process; Avalonia remains the UI toolkit for Voltrix Desktop.

This initial implementation is based on Smithay's Anvil compositor so it can provide a real Wayland server, input handling, output rendering, and nested and DRM/udev backends. It is an early foundation, not yet a production desktop replacement. Anvil-derived window management and visuals still need to be replaced with Voltrix behavior.

When started by the compositor, the Avalonia shell requests a maximized window so its dashboard fills the output without entering fullscreen mode. Its sidebar stays visible while an integrated application drawer opens from the bottom edge on hover or opens with the Super key. Launched outside an Voltrix session, the desktop remains a normal resizable window. `Super+Return` opens XCU Terminal (`/usr/lib/voltrix/terminal/Voltrix.Terminal`, falling back to Kitty) as the default terminal shortcut.

Tap `Super` to open and focus the application drawer for immediate typing. Hold `Super` and left-drag an application window to move it freely. Add `Ctrl` while dragging to preview and drop into the row/column grid. Dragging consumes the Super gesture so releasing it does not open the drawer. `Super+Q` logs out to the configured login selector; `Super+L` locks the current session.

## Build

Install Rust stable and the Arch Linux development libraries:

```sh
sudo pacman -S --needed base-devel pkgconf wayland libxkbcommon libinput libseat systemd-libs libgbm libglvnd pixman libdisplay-info xorg-xwayland dotnet-runtime
make build
```

The Smithay source revision is pinned in `Cargo.toml`. Required native libraries can vary with enabled backends.

## Develop safely inside the current desktop

Run the development watcher from `Compositor/`:

```sh
make dev
```

It builds the desktop shell, lock screen, and compositor, then starts the nested backend. Changes under `Compositor/src`, `Launcher/`, or `Locker/` trigger another build and restart the nested compositor. Press Ctrl+C to stop it and its child apps.

For a one-time build without the watcher, run `make build`.

## Start as a login session

Build and install the compositor and Avalonia shell, then select **Voltrix** from the display manager. Run `make install` as your normal user; it builds with your Rustup toolchain and uses `sudo` only to copy files into system directories:

```sh
make install
```

The session uses the DRM/udev backend and requires a working logind/libseat setup; use the nested backend for development.

Do not start the DRM/udev backend from inside another graphical session. It is intended to own the active seat and display devices.

## DRM presentation diagnostics

On DRM outputs, the compositor waits for the render fence before submitting a
composited frame when the output is driven by NVIDIA or rendered on a GPU other
than the primary GPU. Set `VOLTRIX_RENDER_SYNC=0` or `VOLTRIX_RENDER_SYNC=1`
before starting Voltrix to override that per-output default for A/B diagnosis.
`VOLTRIX_DEBUG_PRESENT=1` enables per-frame present-path logs and warns when
multiple render calls occur between vblanks. The first frame on each output
also logs its connector, driver, render node, swapchain format, and sync choice.

## Lock screen

Click the lock icon in the sidebar or press `Super+L`. The compositor starts the separate Avalonia app in `Locker/`, renders it above application windows, and directs input to it. Unlock checks the current Unix account password through PAM (`login` service). The desktop shell can request locking; only the compositor-started lock screen process can request unlocking through the private session socket.

## Current status

- Smithay Anvil backend supplies the Wayland server and basic window handling.
- Avalonia Desktop can be started as a client through `VOLTRIX_SHELL`.
- `make dev` launches the nested compositor directly with `Launcher/bin/Release/net8.0/VoltDsk`. The compositor watches that shell's build output and restarts the shell after a rebuild. Rebuild the desktop with `dotnet build ../Launcher/VoltDsk.csproj -c Release` from this directory. Compositor changes require rebuilding and manually restarting the compositor.
- The shell fills the compositor output in maximized window state, not fullscreen.
- The always-visible sidebar and bottom-edge/Super application drawer share one Avalonia surface; Super is forwarded to the shell through a compositor signal.
- Nested mode is provided for development; DRM/udev mode is the login-session entry point.
- Voltrix-specific window management, settings, and session lifecycle are still in progress.

Smithay and the Anvil-derived source are MIT licensed; see `SMITHAY-LICENSE.txt`.

## Hardware function keys

Firmware-reported XF86 audio, microphone mute, monitor brightness, keyboard brightness, and playback keys are handled without modifiers. Audio uses the default PipeWire device (PulseAudio fallback), brightnessctl detects the backlight/keyboard LED device, and playerctl controls MPRIS playback. Utilities execute outside the compositor thread. On detected Lenovo 82YA hardware, plain F1/F2/F3 also mute/lower/raise audio and F5/F6 lower/raise display brightness, matching the confirmed keyboard layout. Other plain F keys are preserved for applications; firmware Fn mappings differ by keyboard and cannot be inferred universally. Ctrl/Alt/Super/Shift chords retain application shortcuts. Requires Python 3 and the relevant wpctl or pactl, brightnessctl, and playerctl utilities.
