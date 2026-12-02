# Voltrix Release Notes

This file summarizes notable, user-facing changes in Voltrix. It is maintained as public product documentation and intentionally excludes private planning, contributor workflow, and development-process notes.

Voltrix is in active development and does not yet publish tagged version numbers. Entries are grouped by date until versioned releases are available. Newest updates appear first. For usage and installation instructions, see [`README.md`](README.md).

## Unreleased

- **Fullscreen Wallpaper Blur on Maximized Windows**: Instead of blurring only around the margins of maximized application windows, Voltrix now blurs the entire wallpaper (both static backgrounds in `launcher` and live video wallpapers via `mpvpaper` in the compositor's dual-Kawase pipeline) whenever any window is maximized, without bleeding window surfaces or leaving thin gap strips.
- **Dynamic & Animated Cursor Themes in All Voltrix Apps**: All Voltrix applications (`launcher`, `locker`, `vaulter`, `settings`, `filewave`, `ariasphere`, `xoarx`, `codeeditor`, `musify`, `terminal`, `security`, etc.) now dynamically load and render the active cursor theme (including Xoeris `.xcurs` packages and animated `.ani`/`.gif` cursors), hot-reloading cursor shapes live when changed via `vlt set cursor` without requiring app restarts.
- **Extended Audio Format Compatibility**: `vlt set audio lock` and `vlt set audio unlock` now support any standard audio file format (including `.ogg`, `.oga`, `.wav`, `.mp3`, `.flac`, `.opus`, `.m4a`, `.aac`), routing playback cleanly through Ariasphere and PipeWire.

- Added custom cursor management and Xoeris cursor formats (`.xcur` / `.xcurs`): `vlt set cursor <name> "<file>"` across all 15 cursor slots (`.cur`, `.ani`, `.png`, `.jpg`, `.gif`, `.xcur` with animation and hotspot support), `vlt set cursor theme "<file.xcurs>"`, `vlt set cursor status|reset`, and `vlt convert zip-to-xcurs "<in.zip>" "<out.xcurs>"`, backed by multi-size XCursor generation, `wp_cursor_shape_v1`, live compositor `reload-cursor`, and accurate named-cursor hotspots.
- Added `vlt set open-lid autostart|none|status` (and the **Opening the lid will** option in **Settings -> Power & thermal**) on laptops to enable or disable turning the laptop on automatically when opening the lid (Flip to Boot) via Linux `firmware-attributes`, platform sysfs attributes, or the Lenovo UEFI `FBSWIF` NVRAM variable, while also ensuring ACPI lid wakeup is enabled.
- Kept the **Tray-System** outlined border container (`SidebarTrayBorder`) permanently visible in the **Sidebar** (`VoltDsk`) even when no tray applications are active.
- Ensured all desktop app audio streams automatically route to **Ariasphere** (`ariasphere_sink`) and recovered apps stuck muted or at near-zero volume from stale WirePlumber `stream-properties` (`VoltMgr/vlt.hardware`: watches `sink-input` creation, strips dead `easyeffects_sink` targets, unmutes stuck muted streams, and skips internal DSP/Ariasphere output streams to prevent feedback loops).

- Ensured **Filewave**, **Musify**, **XoArx**, and **Horizone IDE** always stay installed under `/usr/lib/voltrix/` across partial `Install.sh --components` builds and appear cleanly across AppRegistry/Launcher and the Desktop App Drawer via their desktop entries and bundled icons.
- Changed Ariasphere preset files from `.fac` to **`.xafx`** (while preserving legacy `.fac` file import compatibility) and added **Save as Current Preset** (`SAVECURRENT`, `Ctrl+S` in `VoltAfx`, `vlt.afx save`, and Sidebar Audio Panel) so edits overwrite the active custom preset or user preset override directly.
- Fixed a PipeWire/WirePlumber audio self-loop where `ariasphere_processed_output` could route back into `ariasphere_sink` instead of physical speakers (`node.dont-fallback` + `node.dont-reconnect` + `PartOf=pipewire.service wireplumber.service` in `voltrix-ariasphere`, plus skipping `ariasphere`/`fxsound`/`dsp` streams in `vlt.hardware`).
- Pinned **Ariasphere Audio FX** to the **MiniDock** and implemented the Sidebar Audio panel's **Ariasphere Settings** section (`DSP Processing` On/Bypass, `System FX Routing`, `Peak Guard`, preset selector with Shift-click factory reset, live `Clarity`, `Ambience`, `Surround Sound`, `Dynamic Boost`, and `Bass Boost` sliders, downstream hardware output selection while routed, and app launcher).
- Added **Ariasphere Audio FX (`VoltAfx`)**: system-wide real-time 48 kHz PipeWire audio enhancement powered by the FxSound `DfxDsp` engine (`Clarity`, `Ambience`, `Surround Sound`, `Dynamic Boost`, `Bass Boost`, 5–31 band graphic equalizer with rotary frequency sweep dials, mirrored spectrum visualizer, `Master Gain`, `Volume Leveling`, `Filter Q`, `Balance`, `Peak Guard`, 13 factory `.fac` presets + custom presets, Compact View, and `vlt afx` CLI) styled in the `VoltMsc` dark-glass UI theme.
- Wi-Fi and Bluetooth action buttons show “Unpair + Disconnect” while hovered with Shift held; Shift-click performs the existing forget/unpair action.
- Marquee now scrolls in a clipped overlay without changing the source label text or surrounding layout.
- Hover marquee now scrolls continuously from right to left at a 16 ms update cadence and loops without pauses.
- Fixed hover marquee rendering so long text scrolls within its stationary label bounds.
- Long, clipped single-line text now scrolls as a marquee while hovered across Voltrix apps.
- Fixed a pause when opening the Hardware panel by moving slow GPU telemetry and hardware-name probes off the UI thread.
- Performance panel now displays model labels for CPU, GPU, memory, network, and storage hardware. GPU utilization falls back to `nvidia-smi` when DRM busy telemetry is unavailable.
- Unified the Performance panel header with the other Sidebar panels and staggered the Fans/Performance flyout animations by 50 ms, with Performance starting first on entry and exit.
- Reduced Performance-panel usage text by 15%, wrapped long values, and aligned Sidebar panel descriptions with their titles.
- Fixed the Init.sh nested preview opening as a black screen when launched from the Voltrix Desktop.
- Fixed Session Selector and Lockscreen briefly showing/driving Voltrix app-window decorations when the pointer reaches their top edge.
- Fixed Init.sh preview builds when terminal launchers omit the user's Cargo directory from `PATH`.
- Audio device panel now detects native PipeWire devices through `wpctl` when the PulseAudio compatibility interface is unavailable; device selection and volume controls use the detected backend.
- Fixed `voltrix start` to enter the managed PAM session, kept Session and Lockscreen surfaces fullscreen without draggable app borders, and restricted the seven-tap Recovery gesture to those surfaces or detected failed/frozen sessions (never a healthy Desktop).
- Recovery remains active when switching away from TTY8; return to its existing console with Ctrl+Alt+F8.
- Recovery menu lists all Voltrix and recovery commands across pages navigated with Ctrl+Left and Ctrl+Right.
- Recovery menu supports `97` for manual commands, `98` for previous page, and `99` for next page.
- Recovery menu pages now appear as a compact single-line tab bar with the active tab marked.
- Recovery option 97 can run arbitrary executables such as `codex resume` as the authenticated TTY user, with that user's home and login environment.
- Seven Super-key taps on any active virtual terminal now open authenticated Recovery on that same VT; Ctrl+Alt+F8 continues to open the dedicated recovery VT.
- Fixed same-VT recovery startup passing `ttyN` instead of a numeric VT to `chvt`.
- Recovery manual command entry can run tools such as `codex resume` as the authenticated user using that user's home and login environment.
- Ctrl+Alt+F8 now provides an emergency recovery switch through a root-owned keyboard watcher independent of the compositor.
- Fixed the Session Selector falling back to ordinary app-window behavior when its Avalonia client PID differs from the compositor's launcher PID.

### Added

- Added a direct systemd PAM login on tty1 with the Voltrix Session Selector as the initial password screen. It verifies the current user using PAM `login`, then hands the running compositor to Desktop; `Super+M` returns to the selector.

### Changed

- Voltrix no longer depends on a third-party login manager for tty1 startup. The existing lock screen remains available from Desktop with `Super+L`.

### Fixed

- Fixed hovered marquee labels becoming transparent by rendering the scrolling text directly inside its clipped control instead of hiding it behind an overlay popup. Wallpaper settings now remember the latest static and live selections independently per Desktop, Lockscreen, and Session Selector; added `latest` restore commands and made the Desktop `static`/`live` shortcuts switch between its saved choices.
- Fixed per-monitor overlay input mapping and NVIDIA/secondary-GPU presentation stutter by aligning monitor indices, waiting for required render fences, and keeping one repaint timer per output.
- Prevented display scaling from enlarging the desktop beyond the visible output by aligning integer-only Wayland clients with the fractional output scale and reconfiguring fullscreen and maximized surfaces after a scale change.

### Changed

- `voltrix set wallpaper` now applies wallpaper changes to the Desktop, Lockscreen, and Session Selector together. Use `voltrix set desktop wallpaper` to change only the desktop wallpaper.
- Moved user state and runtime artifacts into XDG-compliant locations under `voltrix`.

### Added

- Added automatic reconnection for saved Wi-Fi and paired Bluetooth devices, preferring the last active device and falling back to another available device. New audio outputs become the default sink when detected.
- Added `voltrix help`; running `voltrix` without arguments now prints a short help hint.
- Added project documentation describing Voltrix components, build and installation options, preview modes, session controls, wallpaper and hardware commands, configuration locations, and troubleshooting.
- Added an MIT license for original Voltrix code and a third-party notices guide describing dependency and asset license boundaries.

## 2026-11-07

### Added

- Added Show Desktop controls: hold the right mouse or touchpad button over the desktop to temporarily reveal the wallpaper, or use `Super+Esc` to toggle the view.
- Added live Wi-Fi signal-strength indicators and Bluetooth device-count and headset-battery indicators to the Sidebar.
- Added release inertia and eased magnetic snapping when moving windows.

### Changed

- Updated the Island dashboard with calendar navigation, live media details and visualizer, system performance information, and weather forecasts.
- Improved Island and Dock behavior, task previews, quick settings, and transition screens between the desktop, lock screen, and session selector.
- Updated wallpaper animation controls and reduced unnecessary work when opening the app drawer.

### Fixed

- Applied display scale changes through Voltrix's compositor socket rather than `wlr-randr`, which expects an output-management protocol Voltrix does not currently provide.
- Made `voltrix set display off` set a supported system backlight to zero and report when no controllable backlight is available.
- Corrected screenshot orientation on the nested Winit backend.
- Improved app popup stacking, window launch sizing, lock-screen startup recovery, and Dock hover and dismissal behavior.
- Fixed several Sidebar alignment and status-indicator layout issues.

## 2026-11-06

### Added

- Added a recent-apps view and app-task cycling from Dock icons.
- Added lock-screen and session-selector wallpaper settings through the `voltrix` command.

### Changed

- Updated the Sidebar silhouette and reserved workspace around maximized windows; restored rounded Dock corners.
- Refined Dock edge activation and dismissal, including bottom-edge drag handling.

### Fixed

- Audio output and input selections now remain active across audio card rescans instead of reverting to the saved startup device.
- Fixed Desktop crashes when hovering long labels by preventing the marquee from copying Avalonia's active pointer pseudoclass.
- Kept the hardware volume control usable during compositor restarts by falling back to the current PipeWire output when per-monitor mapping is unavailable.
- Raising a muted audio output or input now clears mute as part of the volume adjustment.
- Improved backdrop blur alignment, scaling, and live updates across desktop overlays.
- Corrected region screenshot orientation and selection interactions.

## Earlier development

Earlier Voltrix development introduced the Wayland desktop session, Avalonia-based shell applications, Dock, Sidebar, Island, app drawer, lock screen, session selector, screenshot workflows, wallpaper controls, and the `voltrix` command interface. This section will be replaced by versioned release entries as project releases are published.

## Writing future entries

Describe changes from the user's perspective: what is new, improved, or fixed and any visible behavior changes. Include relevant compatibility notes, migration steps, or known limitations. Keep private planning and internal workflow details out of this file.

Fixed: Added shared live application registry and `voltrix scan applications [refresh|force]`, plus Wi-Fi/Bluetooth discovery commands and persistent scan intervals.
