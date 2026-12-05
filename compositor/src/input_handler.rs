use std::{convert::TryInto, process::Command, sync::atomic::Ordering, time::{Duration, Instant}};

use crate::{AnvilState, focus::{KeyboardFocusTarget, PointerFocusTarget}, shell::FullscreenSurface};

#[cfg(feature = "udev")]
use crate::udev::UdevData;
#[cfg(feature = "udev")]
use smithay::{backend::renderer::DebugFlags, input::tablet};

use smithay::{
    backend::input::{
        self, Axis, AxisSource, Device, DeviceCapability, Event, GestureBeginEvent, GestureEndEvent,
        GesturePinchUpdateEvent as _, GestureSwipeUpdateEvent as _, InputBackend, InputEvent, InputTime,
        KeyState, KeyboardKeyEvent, PointerAxisEvent, PointerButtonEvent, TouchEvent,
    },
    desktop::{WindowSurface, WindowSurfaceType, layer_map_for_output, space::SpaceElement},
    input::{
        keyboard::{FilterResult, Keysym, ModifiersState, keysyms as xkb},
        pointer::{AxisFrame, ButtonEvent, GrabStartData as PointerGrabStartData, MotionEvent},
        pointer::{
            GestureHoldBeginEvent, GestureHoldEndEvent, GesturePinchBeginEvent, GesturePinchEndEvent,
            GesturePinchUpdateEvent, GestureSwipeBeginEvent, GestureSwipeEndEvent, GestureSwipeUpdateEvent,
        },
        tablet::{TabletDescriptor, TabletSeatTrait},
        touch::{DownEvent, UpEvent},
    },
    output::Scale,
    reexports::{
        wayland_protocols::xdg::{
            decoration::zv1::server::zxdg_toplevel_decoration_v1,
            shell::server::xdg_toplevel,
        },
        wayland_server::protocol::wl_pointer,
    },
    utils::{IsAlive, Logical, Point, Rectangle, SERIAL_COUNTER as SCOUNTER, Serial, Transform},
    wayland::{
        input_method::InputMethodSeat,
        keyboard_shortcuts_inhibit::KeyboardShortcutsInhibitorSeat,
        seat::WaylandFocus,
        shell::wlr_layer::Layer as WlrLayer,
        virtual_keyboard::{VirtualKeyboardBackend, VirtualKeyboardHandler, VirtualKeyboardSpecialEvent},
    },
};

use smithay::backend::input::AbsolutePositionEvent;

#[cfg(any(feature = "winit", feature = "x11"))]
use smithay::output::Output;
use tracing::{debug, error, info, warn};

use crate::state::Backend;
use smithay::reexports::calloop::timer::{TimeoutAction, Timer};
use std::cell::RefCell;
use std::sync::OnceLock;
#[cfg(feature = "udev")]
use smithay::{
    backend::{
        input::{
            PointerMotionEvent, ProximityState, TabletToolButtonEvent, TabletToolEvent,
            TabletToolProximityEvent, TabletToolTipEvent, TabletToolTipState,
        },
        session::Session,
    },
    input::pointer::RelativeMotionEvent,
    reexports::wayland_server::DisplayHandle,
    wayland::{
        pointer_constraints::{PointerConstraint, with_pointer_constraint},
    },
};

const WHEEL_TICK_MS: u64 = 6;          // emission interval (~165 Hz)
const WHEEL_EASE_SECS: f64 = 0.032;    // snappy ease-out without sluggish tail
const WHEEL_MAX_PENDING: f64 = 600.0;  // axis units (15 per notch)

#[derive(Default)]
struct WheelGlide {
    rem: [f64; 2], // pending axis units: [horizontal, vertical]
    carry120: [f64; 2], // fractional high-res (v120) units not yet whole
    dir: [Option<smithay::backend::input::AxisRelativeDirection>; 2],
    active: bool,
    last: Option<Instant>,
}

thread_local! {
    static WHEEL_GLIDE: RefCell<WheelGlide> = RefCell::new(WheelGlide::default());
}

fn smooth_wheel_enabled() -> bool {
    static ENABLED: OnceLock<bool> = OnceLock::new();
    *ENABLED.get_or_init(|| std::env::var("VOLTRIX_SMOOTH_SCROLL").map(|v| v == "1").unwrap_or(false))
}

impl<BackendData: Backend> AnvilState<BackendData> {
    fn hovered_or_active_app_window(&self) -> Option<crate::shell::WindowElement> {
        if let Some((window, _)) = self.space.element_under(self.pointer.current_location()) {
            if window.role() == crate::shell::WindowRole::Application {
                return Some(window.clone());
            }
        }

        let focused = self.seat.get_keyboard()
            .and_then(|keyboard| keyboard.current_focus())
            .and_then(|focus| match focus {
                KeyboardFocusTarget::Window(window) => self.space.elements()
                    .find(|candidate| candidate.0 == window)
                    .filter(|candidate| candidate.role() == crate::shell::WindowRole::Application)
                    .cloned(),
                _ => None,
            });
        focused.or_else(|| self.space.elements()
            .find(|window| window.role() == crate::shell::WindowRole::Application
                && window.decoration_state().is_active)
            .cloned())
    }

    fn focus_shortcut_window(&mut self, window: &crate::shell::WindowElement) {
        self.space.raise_element(window, true);
        self.raise_shell_overlay();
        if let Some(keyboard) = self.seat.get_keyboard() {
            keyboard.set_focus(self, Some(window.clone().into()), SCOUNTER.next_serial());
        }
    }

    fn is_background_area(&self, pos: Point<f64, Logical>) -> bool {
        if self.locked { return false; }
        let Some(output) = self.space.outputs().find(|output| self.space.output_geometry(output)
            .is_some_and(|geometry| geometry.contains(pos.to_i32_round()))) else { return false; };
        let Some(output_geo) = self.space.output_geometry(output) else { return false; };
        let Some((target, _)) = self.surface_under_for_button(pos) else { return true; };
        let Some(target_surface) = target.wl_surface().map(|surface| surface.into_owned()) else { return false; };

        if let Some(background) = self.space.elements().find(|window|
            window.role() == crate::shell::WindowRole::Background)
        {
            let mut is_background = false;
            background.with_surfaces(|surface, _| is_background |= surface == &target_surface);
            if is_background { return true; }
        }

        let layers = layer_map_for_output(output);
        if let Some(layer) = layers.layer_under(WlrLayer::Background, pos - output_geo.loc.to_f64()) {
            let layer_loc = layers.layer_geometry(layer).map(|geometry| geometry.loc).unwrap_or_default();
            if let Some((surface, _)) = layer.surface_under(
                pos - output_geo.loc.to_f64() - layer_loc.to_f64(),
                WindowSurfaceType::ALL,
            ) {
                return surface == target_surface;
            }
        }
        false
    }

    fn minimize_application_windows_to_dock(&mut self) {
        self.wallpaper_minimize_active = false;
        self.wallpaper_minimized_frames.clear();
        let windows = self.space.elements()
            .filter(|window| window.role() == crate::shell::WindowRole::Application)
            .cloned()
            .collect::<Vec<_>>();

        for window in windows {
            if window.decoration_state().animation.is_some_and(|animation| animation.unmap_on_finish) {
                continue;
            }
            let Some(geometry) = self.space.element_bbox(&window) else { continue; };
            let Some(output) = self.space.outputs_for_element(&window).first().cloned()
                .or_else(|| self.space.outputs().next().cloned()) else { continue; };
            let output_geometry = self.space.output_geometry(&output).unwrap_or_default();
            let target = window.decoration_state().icon_target.unwrap_or_else(|| crate::shell::ssd::dismiss_target(output_geometry));
            self.wallpaper_minimized_frames.insert(window.decoration_state().frame_id);
            {
                let mut decoration = window.decoration_state();
                decoration.minimize_restore_geometry = Some(geometry);
                decoration.minimized_target = Some(target);
            }
            window.start_black_hole_in(geometry, target, std::time::Duration::from_millis(220), 0.0, true, false);
        }
        self.wallpaper_minimize_active = !self.wallpaper_minimized_frames.is_empty();
    }

    fn restore_wallpaper_minimized_windows(&mut self) {
        self.wallpaper_minimize_active = false;
        let frame_ids = std::mem::take(&mut self.wallpaper_minimized_frames);
        if frame_ids.is_empty() { return; }

        let animating = self.space.elements()
            .filter(|window| frame_ids.contains(&window.decoration_state().frame_id))
            .filter_map(|window| {
                let animation = window.decoration_state().animation?;
                animation.unmap_on_finish.then_some((window.clone(), animation))
            })
            .collect::<Vec<_>>();
        for (window, animation) in animating {
            let target = window.decoration_state().minimize_restore_geometry
                .take()
                .unwrap_or(animation.from);
            // start_animation samples the current animated geometry before
            // replacing the minimize animation, so reversing mid-flight is smooth.
            window.start_animation(animation.to, target, false);
        }

        let mut restore = Vec::new();
        self.minimized_windows.retain(|(window, location, size)| {
            if !window.alive() { return false; }   // closed while minimized: there is nothing to restore
            if frame_ids.contains(&window.decoration_state().frame_id) {
                restore.push((window.clone(), *location, *size));
                false
            } else {
                true
            }
        });
        for (window, location, size) in restore {
            let target = smithay::utils::Rectangle::new(location, size);
            let from = window.decoration_state().minimized_target.take().unwrap_or(target);
            self.space.map_element(window.clone(), location, true);
            window.start_black_hole_out(from, target, std::time::Duration::from_millis(240), 0.0);
        }
    }

    // Allow in this method because of existing usage
    #[allow(clippy::uninlined_format_args)]
    /// Index of the display under the pointer, in the shell's display order (laptop panel first).
    fn pointer_display_index(&mut self) -> usize {
        let pointer = self.pointer.current_location();
        let mut outputs = self.space.outputs().cloned().collect::<Vec<_>>();
        outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
        crate::render::set_output_order(outputs.iter().map(|output| output.name()).collect());
        let output = self.space.output_under(pointer).next().cloned().or_else(|| outputs.first().cloned());
        output.as_ref().and_then(|target| outputs.iter().position(|candidate| candidate == target)).unwrap_or(0)
    }

    /// Screenshot and screen-recording shortcuts. The instant actions run here, in the compositor input path, so they never
    /// wait for the shell; the menu actions ask the shell on the pointer's display to show the Region / Window / Fullscreen menu.
    fn run_capture_action(&mut self, action: &'static str) {
        let Some(directory) = self.frame_asset_dir.clone() else { return; };
        let home = std::path::PathBuf::from(std::env::var_os("HOME").unwrap_or_default());
        let timestamp = {
            let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap_or_default();
            format!("{}_{:09}", now.as_secs(), now.subsec_nanos())
        };
        let recording = crate::render::RECORDING_ACTIVE.load(Ordering::SeqCst);
        match action {
            "screenshot" => {
                let index = self.pointer_display_index();
                let pictures = std::env::var_os("XDG_PICTURES_DIR").map(std::path::PathBuf::from).unwrap_or_else(|| home.join("Pictures"));
                let destination = pictures.join("Screenshots").join(format!("VOLTRIX_{timestamp}.png"));
                if let Some(parent) = destination.parent() { let _ = std::fs::create_dir_all(parent); }
                let request = directory.join("screenshot-request");
                let temporary = request.with_extension("tmp");
                // Line 2 (crop) empty, line 3 = display under the pointer: only that monitor is captured.
                if std::fs::write(&temporary, format!("{}\n\n{index}\n", destination.display())).is_ok() {
                    let _ = std::fs::rename(temporary, request);
                }
                let _ = std::fs::write(directory.join("hardware-control"), b"screenshot");
            }
            "screenrecord" | "screenrecord-menu" if recording => {
                let _ = std::fs::write(directory.join("record-stop"), b"1");
            }
            "screenrecord" => {
                let index = self.pointer_display_index();
                let videos = std::env::var_os("XDG_VIDEOS_DIR").map(std::path::PathBuf::from).unwrap_or_else(|| home.join("Videos"));
                let destination = videos.join("Screen Recordings").join(format!("VOLTRIX_{timestamp}.mp4"));
                let request = directory.join("record-request");
                let temporary = request.with_extension("tmp");
                if std::fs::write(&temporary, format!("{}\n\n{index}\n", destination.display())).is_ok() {
                    let _ = std::fs::rename(temporary, request);
                }
            }
            "screenshot-menu" | "screenrecord-menu" => {
                let index = self.pointer_display_index();
                let outputs = self.space.outputs().count();
                for display in 0..outputs {
                    let value: &[u8] = if display == index {
                        if action == "screenshot-menu" { b"capture-screenshot" } else { b"capture-record" }
                    } else { b"close" };
                    let _ = std::fs::write(directory.join(format!("launcher-toggle-{display}")), value);
                }
                let shell = self.space.elements().find(|window| window.is_shell_overlay()).cloned();
                if let (Some(shell), Some(keyboard)) = (shell, self.seat.get_keyboard()) {
                    keyboard.set_focus(self, Some(shell.into()), SCOUNTER.next_serial());
                }
            }
            _ => {}
        }
    }

    fn process_common_key_action(&mut self, action: KeyAction) {
        match action {
            KeyAction::None => (),

            KeyAction::ToggleShowDesktop => {
                let was_visible = self.show_desktop_toggled || self.show_desktop_right_button_held;
                self.show_desktop_toggled = !self.show_desktop_toggled;
                self.refresh_show_desktop(was_visible);
            }

            KeyAction::AdvancedDrawer => {
                let pointer = self.pointer.current_location();
                let mut outputs = self.space.outputs().cloned().collect::<Vec<_>>();
                outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
                let target = self.space.output_under(pointer).next().cloned().or_else(|| outputs.first().cloned());
                let display_index = target.as_ref().and_then(|t| outputs.iter().position(|o| o == t)).unwrap_or(0);
                if let Some(directory) = &self.frame_asset_dir {
                    for index in 0..outputs.len() {
                        let action = if index == display_index { b"toggle".as_slice() } else { b"close".as_slice() };
                        let _ = std::fs::write(directory.join(format!("advanced-drawer-toggle-{index}")), action);
                    }
                }
                let shell = target.as_ref().and_then(|output| self.space.elements()
                    .find(|window| window.is_shell_overlay() && window.shell_output().as_ref() == Some(output)).cloned());
                if let (Some(shell), Some(keyboard)) = (shell, self.seat.get_keyboard()) {
                    keyboard.set_focus(self, Some(shell.into()), SCOUNTER.next_serial());
                }
            }
            KeyAction::ToggleLauncher => {
                // The shell's text field can only receive typing after its
                // Wayland surface also owns compositor keyboard focus.
                let pointer = self.pointer.current_location();
                let mut outputs = self.space.outputs().cloned().collect::<Vec<_>>();
                outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
                let output = self.space.output_under(pointer).next().cloned()
                    .or_else(|| outputs.first().cloned());
                let display_index = output.as_ref().and_then(|target| outputs.iter().position(|output| output == target)).unwrap_or(0);
                let shell = output.as_ref().and_then(|output| self.space.elements()
                    .find(|window| window.is_shell_overlay() && window.shell_output().as_ref() == Some(output)).cloned());
                if let (Some(shell), Some(keyboard)) = (shell, self.seat.get_keyboard()) {
                    keyboard.set_focus(self, Some(shell.into()), SCOUNTER.next_serial());
                }
                info!(display = display_index + 1, "Toggling the applications drawer on the pointer display");
                if let Some(directory) = &self.frame_asset_dir {
                    for index in 0..outputs.len() {
                        let action = if index == display_index { b"toggle".as_slice() } else { b"close".as_slice() };
                        if let Err(error) = std::fs::write(directory.join(format!("launcher-toggle-{index}")), action) {
                            warn!(%error, display = index + 1, "Could not send applications drawer action to display");
                        }
                    }
                }
            }

            KeyAction::ToggleRecentApps => {
                self.send_recent_apps_command(b"recent");
            }
            KeyAction::AltTabStep(delta) => {
                self.send_recent_apps_command(if delta < 0 { b"recent-alt-prev" } else { b"recent-alt-next" });
            }
            KeyAction::AltTabCommit => {
                self.send_recent_apps_command(b"recent-alt-commit");
            }
            KeyAction::AltTabCancel => {
                self.send_recent_apps_command(b"recent-close");
            }

            KeyAction::WorkspaceSwitch(n) => self.workspace_switch(n),
            KeyAction::WorkspaceMove(n) => self.workspace_move_focused(n),
            KeyAction::WorkspaceStep(delta) => self.workspace_step(delta),
            KeyAction::Capture(action) => self.run_capture_action(action),
            KeyAction::Hardware(action) => {
                let notification_directory = self.frame_asset_dir.clone();
                let wayland_display = self.socket_name.clone();
                // Device utilities run outside the compositor/input thread.
                std::thread::spawn(move || {
                    let installed = std::path::Path::new("/usr/local/bin/vlt.hardware");
                    let source = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("../manager/vlt.hardware");
                    let helper = if installed.exists() { installed.to_path_buf() } else { source };
                    let mut command = Command::new(helper);
                    command.arg(action);
                    if let Some(display) = wayland_display { command.env("WAYLAND_DISPLAY", display); }
                    if let Some(directory) = &notification_directory {
                        command.env("VOLTRIX_FRAME_ASSET_DIR", directory);
                    }
                    let succeeded = match command.status() {
                        Ok(status) if status.success() => true,
                        result => {
                            warn!(?result, action, "Hardware key action failed");
                            false
                        }
                    };
                    if !succeeded && action == "screenshot" { return; }
                    if let Some(directory) = notification_directory {
                        if let Err(error) = std::fs::write(directory.join("hardware-control"), action) {
                            warn!(%error, action, "Could not notify the desktop shell about a hardware key action");
                        }
                    }
                });
            }

            KeyAction::CancelScreenshot => {
                if let Some(directory) = &self.frame_asset_dir {
                    self.paused = false;
                    let _ = std::fs::remove_file(directory.join("screenshot-region-start"));
                    let _ = std::fs::remove_file(directory.join("screenshot-request"));
                    if let Err(error) = std::fs::write(directory.join("hardware-control"), b"screenshot-cancel") {
                        warn!(%error, "Could not send screenshot cancellation to shell");
                    }
                }
            }

            KeyAction::TogglePause => {
                self.paused = !self.paused;
                if let Some(directory) = &self.frame_asset_dir {
                    let _ = std::fs::write(directory.join("hardware-control"), if self.paused { &b"pause-on"[..] } else { &b"pause-off"[..] });
                }
            }

            KeyAction::Lock => self.set_locked(true),
            KeyAction::ToggleLegionMaxFan => toggle_legion_max_fan(),
            KeyAction::SetLegionFanTier(tier) => set_legion_fan_tier(tier),
            KeyAction::ToggleSessionManager => self.show_session_selector(),

            KeyAction::Quit => {
                info!("Quitting.");
                self.running.store(false, Ordering::SeqCst);
            }

            KeyAction::CloseFocusedWindow => {
                let focused = self.seat.get_keyboard()
                    .and_then(|keyboard| keyboard.current_focus())
                    .and_then(|focus| match focus {
                        KeyboardFocusTarget::Window(window) => Some(window),
                        _ => None,
                    });
                if let Some(focused) = focused {
                    let target = self.space.elements().find(|window| window.0 == focused).cloned();
                    if let Some(window) = target.filter(|window| {
                        if window.is_shell_surface() {
                            return false;
                        }
                        let (app_id, title) = window.window_app_metadata();
                        !app_id.eq_ignore_ascii_case("voltrix.desktop")
                            && !title.eq_ignore_ascii_case("Voltrix Desktop")
                    }) {
                        self.animate_close_window(&window);
                    }
                }
            }

            KeyAction::ToggleWindowMaximize => {
                if let Some(window) = self.hovered_or_active_app_window() {
                    self.focus_shortcut_window(&window);
                    window.toggle_maximized(self);
                }
            }

            KeyAction::ToggleWindowFullscreen => {
                if let Some(window) = self.hovered_or_active_app_window() {
                    self.focus_shortcut_window(&window);
                    self.toggle_window_fullscreen(&window);
                }
            }

            KeyAction::Run(cmd) => {
                info!(cmd, "Starting program");

                let resolved = if cmd == "voltrix-terminal" {
                    if std::path::Path::new("/usr/lib/voltrix/terminal/Voltrix.Terminal").exists() {
                        "/usr/lib/voltrix/terminal/Voltrix.Terminal".to_string()
                    } else {
                        "kitty".to_string()
                    }
                } else {
                    cmd.clone()
                };
                let native_wayland = resolved.ends_with("/Voltrix.Terminal");
                let mut child = Command::new(&resolved);
                if let Some(wayland) = self.socket_name.clone() {
                    child.env("WAYLAND_DISPLAY", wayland);
                }
                if native_wayland {
                    child.env_remove("DISPLAY");
                } else {
                    #[cfg(feature = "xwayland")]
                    if let Some(xdisp) = self.xdisplay {
                        child.env("DISPLAY", format!(":{xdisp}"));
                    }
                }
                if let Err(e) = child.spawn() {
                    error!(cmd = resolved, err = %e, "Failed to start program");
                }
            }

            KeyAction::TogglePreview => {
                self.show_window_preview = !self.show_window_preview;
            }

            KeyAction::ToggleDecorations => {
                for element in self.space.elements() {
                    if self.is_shell_overlay_window(element) { continue; }
                    #[allow(irrefutable_let_patterns)]
                    if let Some(toplevel) = element.0.toplevel() {
                        let mode_changed = toplevel.with_pending_state(|state| {
                            if let Some(current_mode) = state.decoration_mode {
                                let new_mode =
                                    if current_mode == zxdg_toplevel_decoration_v1::Mode::ClientSide {
                                        zxdg_toplevel_decoration_v1::Mode::ServerSide
                                    } else {
                                        zxdg_toplevel_decoration_v1::Mode::ClientSide
                                    };
                                state.decoration_mode = Some(new_mode);
                                true
                            } else {
                                false
                            }
                        });

                        if mode_changed && toplevel.is_initial_configure_sent() {
                            toplevel.send_pending_configure();
                        }
                    }
                }
            }

            KeyAction::RestoreMinimized => {
                if let Some((window, location, size)) = self.minimized_windows.pop() {
                    self.clear_wallpaper_minimized_frame(window.decoration_state().frame_id);
                    let target = smithay::utils::Rectangle::new(location, size);
                    let from = window.decoration_state().minimized_target.take().unwrap_or(target);
                    self.space.map_element(window.clone(), location, true);
                    window.start_animation(from, target, false);
                }
            }

            _ => unreachable!(
                "Common key action handler encountered backend specific action {:?}",
                action
            ),
        }
    }

    fn refresh_show_desktop(&mut self, was_visible: bool) {
        let visible = self.show_desktop_toggled || self.show_desktop_right_button_held;
        if was_visible == visible { return; }
        let outputs = self.space.outputs().cloned().collect::<Vec<_>>();
        for output in outputs {
            crate::render::set_show_desktop(&output, visible);
            self.backend_data.reset_buffers(&output);
        }
    }

    fn keyboard_key_to_action<B: InputBackend>(&mut self, evt: B::KeyboardKeyEvent) -> KeyAction {
        let device_name = evt.device().name().to_string();
        let keycode = evt.key_code();
        let state = evt.state();
        let keycode_raw: u32 = keycode.into();
        if state == KeyState::Released {
            let _ = self.volume_repeat_key.compare_exchange(keycode_raw, 0,
                std::sync::atomic::Ordering::SeqCst, std::sync::atomic::Ordering::SeqCst);
        }
        if matches!(keycode_raw, 42 | 50 | 54 | 62) {
            if state == KeyState::Pressed { self.shift_pressed_at = Some(Instant::now()); }
            else { self.shift_pressed_at = None; }
        }
        debug!(?keycode, ?state, "key");
        let serial = SCOUNTER.next_serial();
        let time = Event::time(&evt);
        let mut suppressed_keys = self.suppressed_keys.clone();
        let keyboard = self.seat.get_keyboard().unwrap();
        let mut logo_key_down = self.logo_key_down;
        let mut logo_key_used = self.logo_key_used;
        let mut alt_tab_active = self.alt_tab_active;
        let paused = self.paused;
        let physical_shift_held = self.shift_pressed_at.is_some_and(|pressed_at|
            pressed_at.elapsed() >= Duration::from_millis(75));
        let screenshot_pending = self.frame_asset_dir.as_ref().is_some_and(|directory|
            directory.join("screenshot-region-start").exists()
                || directory.join("screenshot-region-active").exists()
                || directory.join("capture-menu-active").exists());

        if self.locked {
            if self.lock_window.as_ref().is_some_and(|window| window.alive()) {
                keyboard.input::<(), _>(self, keycode, state, serial, time, |_, _, _| FilterResult::Forward);
            } else {
                keyboard.input::<(), _>(self, keycode, state, serial, time, |_, _, _| FilterResult::Intercept(()));
            }
            return KeyAction::None;
        }

        let inhibited = self
            .space
            .element_under(self.pointer.current_location())
            .and_then(|(window, _)| {
                let surface = window.wl_surface()?;
                self.seat.keyboard_shortcuts_inhibitor_for_surface(&surface)
            })
            .map(|inhibitor| inhibitor.is_active())
            .unwrap_or(false);

        let action = keyboard
            .input(self, keycode, state, serial, time, |_, modifiers, handle| {
                let keysym = handle.modified_sym();
                let is_logo_key = handle.raw_syms().iter().any(|raw| matches!(
                    raw.raw(),
                    xkb::KEY_Super_L | xkb::KEY_Super_R | xkb::KEY_Meta_L | xkb::KEY_Meta_R
                ));
                let is_alt_key = handle.raw_syms().iter().any(|raw| matches!(
                    raw.raw(),
                    xkb::KEY_Alt_L | xkb::KEY_Alt_R
                ));

                if paused {
                    if is_logo_key {
                        if state == KeyState::Pressed {
                            logo_key_down = true;
                            logo_key_used = false;
                        } else {
                            logo_key_down = false;
                            logo_key_used = false;
                        }
                        return FilterResult::Intercept(KeyAction::None);
                    }
                    if state == KeyState::Released {
                        return FilterResult::Intercept(KeyAction::None);
                    }
                    let action = paused_shortcut(*modifiers, handle.modified_sym(), keycode.into(), screenshot_pending, physical_shift_held);
                    if action.is_some() { suppressed_keys.push(handle.modified_sym()); }
                    return action.map(FilterResult::Intercept).unwrap_or(FilterResult::Intercept(KeyAction::None));
                }

                debug!(
                    ?state,
                    mods = ?modifiers,
                    keysym = ::xkbcommon::xkb::keysym_get_name(keysym),
                    "keysym"
                );

                // If the key is pressed and triggered a action
                // we will not forward the key to the client.
                // Additionally add the key to the suppressed keys
                // so that we can decide on a release if the key
                // should be forwarded to the client or not.
                if let KeyState::Pressed = state {
                    if is_logo_key {
                        logo_key_down = true;
                        logo_key_used = false;
                        suppressed_keys.push(keysym);
                        return FilterResult::Intercept(KeyAction::None);
                    }
                    if logo_key_down {
                        logo_key_used = true;
                    }
                    if alt_tab_active && keysym.raw() == xkb::KEY_Escape {
                        alt_tab_active = false;
                        suppressed_keys.push(keysym);
                        return FilterResult::Intercept(KeyAction::AltTabCancel);
                    }
                    if (!inhibited || alt_tab_active)
                        && modifiers.alt
                        && !modifiers.ctrl
                        && !modifiers.logo
                        && matches!(keysym.raw(), xkb::KEY_Tab | xkb::KEY_ISO_Left_Tab)
                    {
                        alt_tab_active = true;
                        suppressed_keys.push(keysym);
                        let delta = if modifiers.shift || keysym.raw() == xkb::KEY_ISO_Left_Tab { -1 } else { 1 };
                        return FilterResult::Intercept(KeyAction::AltTabStep(delta));
                    }
                    if !inhibited || is_reserved_super_shortcut(*modifiers, keysym) || is_reserved_show_desktop_shortcut(*modifiers, keysym)
                        || (screenshot_pending && keysym.raw() == xkb::KEY_Escape)
                        || hardcoded_f12_prtsc(*modifiers, keysym, keycode.into()).is_some()
                    {
                        let action = hardcoded_f12_prtsc(*modifiers, keysym, keycode.into())
                            .or_else(|| configured_device_action(&device_name, *modifiers, keysym.raw()))
                            .or_else(|| process_keyboard_shortcut(*modifiers, keysym, keycode.into(), screenshot_pending, physical_shift_held));

                        if action.is_some() {
                            suppressed_keys.push(keysym);
                        }

                        action
                            .map(FilterResult::Intercept)
                            .unwrap_or(FilterResult::Forward)
                    } else {
                        FilterResult::Forward
                    }
                } else {
                    if is_logo_key {
                        logo_key_down = false;
                        if !logo_key_used {
                            suppressed_keys.retain(|k| *k != keysym);
                            logo_key_used = false;
                            return FilterResult::Intercept(KeyAction::ToggleLauncher);
                        }
                        logo_key_used = false;
                    }
                    if alt_tab_active && (is_alt_key || !modifiers.alt) {
                        alt_tab_active = false;
                        suppressed_keys.retain(|k| *k != keysym);
                        return FilterResult::Intercept(KeyAction::AltTabCommit);
                    }
                    let suppressed = suppressed_keys.contains(&keysym);
                    if suppressed {
                        suppressed_keys.retain(|k| *k != keysym);
                        FilterResult::Intercept(KeyAction::None)
                    } else {
                        FilterResult::Forward
                    }
                }
            })
            .unwrap_or(KeyAction::None);

        if let KeyAction::Hardware(volume_action @ ("volume-up" | "volume-down")) = &action {
            let held = self.volume_repeat_key.clone();
            let already_repeating = held.swap(keycode_raw, std::sync::atomic::Ordering::SeqCst) == keycode_raw;
            let volume_action = *volume_action;
            let display = self.socket_name.clone();
            let directory = self.frame_asset_dir.clone();
            if !already_repeating { std::thread::spawn(move || {
                std::thread::sleep(Duration::from_millis(350));
                while held.load(std::sync::atomic::Ordering::SeqCst) == keycode_raw {
                    let mut command = Command::new("/usr/local/bin/vlt.hardware");
                    command.arg(volume_action);
                    if let Some(display) = &display { command.env("WAYLAND_DISPLAY", display); }
                    if let Some(directory) = &directory { command.env("VOLTRIX_FRAME_ASSET_DIR", directory); }
                    let _ = command.status();
                    if let Some(directory) = &directory {
                        let _ = std::fs::write(directory.join("hardware-control"), volume_action);
                    }
                    std::thread::sleep(Duration::from_millis(100));
                }
            }); }
        }
        self.suppressed_keys = suppressed_keys;
        self.logo_key_down = logo_key_down;
        self.logo_key_used = logo_key_used;
        self.alt_tab_active = alt_tab_active;
        action
    }

    /// Super + right button: resize the window under the pointer, like KDE Plasma's Alt + right-drag. The edge or corner that moves is
    /// chosen by where on the window the button went down, on a 3x3 grid: a corner cell resizes that corner, an edge cell that edge,
    /// and the middle cell the bottom-right corner. Maximized and fullscreen windows are left alone. Returns true when the resize
    /// grab was started; it ends, like every resize grab, when the last pointer button is released.
    fn start_super_resize(&mut self, location: Point<f64, Logical>, button: u32, serial: Serial) -> bool {
        use crate::shell::{PointerResizeSurfaceGrab, ResizeData, ResizeEdge, ResizeState, SurfaceData};
        let Some(window) = self.window_under(location).map(|(window, _)| window.clone()).filter(|window| !window.is_shell_surface()) else {
            return false;
        };
        {
            let decoration = window.decoration_state();
            if decoration.is_maximized || decoration.fullscreen_restore_geometry.is_some() { return false; }
        }
        let Some(surface) = window.wl_surface() else { return false; };
        let Some(bounds) = self.space.element_geometry(&window) else { return false; };
        let relative_x = (location.x - f64::from(bounds.loc.x)) / f64::from(bounds.size.w.max(1));
        let relative_y = (location.y - f64::from(bounds.loc.y)) / f64::from(bounds.size.h.max(1));
        let mut edges = ResizeEdge::NONE;
        if relative_x < 1.0 / 3.0 { edges |= ResizeEdge::LEFT; } else if relative_x > 2.0 / 3.0 { edges |= ResizeEdge::RIGHT; }
        if relative_y < 1.0 / 3.0 { edges |= ResizeEdge::TOP; } else if relative_y > 2.0 / 3.0 { edges |= ResizeEdge::BOTTOM; }
        if edges == ResizeEdge::NONE { edges = ResizeEdge::BOTTOM_RIGHT; }

        // The same starting state as a client's own resize request (resize_request_xdg / the X11 one): sizes include the
        // compositor-drawn titlebar, and the commit handler keeps the opposite edge in place while the window is resized.
        let initial_window_size = SpaceElement::geometry(&window.0).size;
        let Some(initial_window_location) = self.space.element_location(&window) else { return false; };
        smithay::wayland::compositor::with_states(&surface, |states| {
            if let Some(data) = states.data_map.get::<std::cell::RefCell<SurfaceData>>() {
                data.borrow_mut().resize_state = ResizeState::Resizing(ResizeData { edges, initial_window_location, initial_window_size });
            }
        });
        let pointer = self.pointer.clone();
        let start_data = PointerGrabStartData { focus: pointer.current_focus().map(|focus| (focus, location)), button, location };
        pointer.set_grab(self, PointerResizeSurfaceGrab {
            start_data, window, edges, initial_window_location, initial_window_size, last_window_size: initial_window_size,
        }, serial, smithay::input::pointer::Focus::Clear);
        true
    }

    fn on_pointer_button<B: InputBackend>(&mut self, evt: B::PointerButtonEvent) {
        let serial = SCOUNTER.next_serial();
        let button = evt.button_code();

        let state = wl_pointer::ButtonState::from(evt.state());
        let pointer = self.pointer.clone();
        let location = pointer.current_location();
        if button == 0x110 && state == wl_pointer::ButtonState::Pressed {
            if let Some(icon) = self.pointed_icon() { crate::shell::ssd::record_launch_click(icon); }
            if self.is_background_area(location) {
                let now = Instant::now();
                let repeated = self.last_wallpaper_click.is_some_and(|(previous, point)| {
                    now.duration_since(previous) <= Duration::from_millis(400)
                        && (point.x - location.x).abs() <= 5.0
                        && (point.y - location.y).abs() <= 5.0
                });
                self.last_wallpaper_click = if repeated { None } else { Some((now, location)) };
                if repeated {
                    if self.wallpaper_minimize_active {
                        self.restore_wallpaper_minimized_windows();
                    } else {
                        self.minimize_application_windows_to_dock();
                    }
                }
            } else {
                self.last_wallpaper_click = None;
            }
        }
        if button == 0x111 {
            let was_visible = self.show_desktop_toggled || self.show_desktop_right_button_held;
            self.show_desktop_right_button_held = state == wl_pointer::ButtonState::Pressed
                && self.is_background_area(location);
            self.refresh_show_desktop(was_visible);
        }
        let bare_edge = self.is_bare_activation_edge(location);
        let pointer_locked = pointer.current_focus()
            .and_then(|focus| focus.wl_surface().map(|s| s.into_owned()))
            .is_some_and(|surface| {
                let mut locked = false;
                with_pointer_constraint(&surface, &pointer, |constraint| {
                    if let Some(c) = constraint && c.is_active() && matches!(&*c, PointerConstraint::Locked(_)) {
                        locked = true;
                    }
                });
                locked
            });
        if !pointer_locked {
            let under = self.surface_under_for_button(location);
            pointer.motion(
                self,
                under,
                &MotionEvent {
                    location,
                    serial,
                    time: evt.time(),
                },
            );
        }

        if wl_pointer::ButtonState::Pressed == state && !bare_edge && !pointer_locked {
            self.update_keyboard_focus(location, serial, true);
        };
        let move_window = state == wl_pointer::ButtonState::Pressed && button == 0x110 && self.logo_key_down;
        let window = if move_window {
            let regular = self.window_under(location)
                .map(|(window, _)| window.clone())
                .filter(|window| !window.is_shell_surface() && !window.is_popup());
            let fullscreen = if regular.is_none() {
                self.space.output_under(location).next().and_then(|output| {
                    let output_geometry = self.space.output_geometry(output)?;
                    let local = location - output_geometry.loc.to_f64();
                    let overlays_hit = output.user_data().get::<FullscreenSurface>().is_some_and(|fullscreen|
                        fullscreen.input_overlay_regions().iter().any(|region| region.contains(local.to_i32_round())))
                        || self.is_island_edge_position(location) || self.is_bottom_edge_position(location)
                        || self.is_right_edge_position(location);
                    if overlays_hit { return None; }
                    output.user_data().get::<FullscreenSurface>()
                        .filter(|fullscreen| !fullscreen.is_shell())
                        .and_then(|fullscreen| fullscreen.get())
                        .filter(|window| !window.is_shell_surface())
                })
            } else { None };
            regular.or(fullscreen)
        } else { None };
        let maximize_on_double_click = window.as_ref().is_some_and(|window| {
            let mut decoration = window.decoration_state();
            let now = std::time::Instant::now();
            let repeated = decoration.last_super_click.is_some_and(|(previous, point)| {
                now.duration_since(previous) <= std::time::Duration::from_millis(400)
                    && (point.x - location.x).abs() <= 5.0
                    && (point.y - location.y).abs() <= 5.0
            });
            decoration.last_super_click = if repeated { None } else { Some((now, location)) };
            repeated
        });
        let free_drag_requested = self.shift_pressed_at.is_some() || self.seat.get_keyboard()
            .is_some_and(|keyboard| keyboard.modifier_state().shift);
        let maximize_on_double_click = maximize_on_double_click && !free_drag_requested;
        if maximize_on_double_click {
            if let Some(window) = window.as_ref() {
                window.toggle_maximized(self);
            }
            self.logo_key_used = true;
        }
        let move_grabbed = if maximize_on_double_click { false } else { window.and_then(|window| {
            let free_drag = free_drag_requested;
            let restore = window.decoration_state().fullscreen_restore_geometry;
            let initial_window_location = if let Some(restore_geometry) = restore {
                let mut restore_client_geometry = restore_geometry;
                if window.decoration_state().is_ssd {
                    restore_client_geometry.size.h = (restore_client_geometry.size.h
                        - crate::shell::ssd::HEADER_BAR_HEIGHT).max(1);
                }
                match window.0.underlying_surface() {
                    WindowSurface::Wayland(surface) => {
                        <Self as smithay::wayland::shell::xdg::XdgShellHandler>::unfullscreen_request(self, surface.clone());
                        // The normal unfullscreen handler waits for its resize
                        // animation before sending the configure. Super+drag
                        // cancels that animation below, so send the restored
                        // client size now instead of leaving it fullscreen-sized.
                        surface.with_pending_state(|state| {
                            state.states.unset(xdg_toplevel::State::Fullscreen);
                            state.size = Some(restore_client_geometry.size);
                        });
                        surface.send_configure();
                    }
                    #[cfg(feature = "xwayland")]
                    WindowSurface::X11(surface) => {
                        self.set_fullscreen_x11(&surface, false);
                        if let Err(error) = surface.configure(restore_client_geometry) {
                            warn!(?error, "Could not configure restored X11 window for Super+drag");
                        }
                    }
                }
                // Restore to the saved normal geometry first. The move grab
                // applies pointer deltas only after the user actually moves,
                // so pressing Super+drag does not relocate the window to the
                // fullscreen cursor position.
                let restored_location = restore_geometry.loc;
                {
                    let mut state = window.decoration_state();
                    state.animation = None;
                    state.animation_configure_pending = false;
                    state.animation_x11_geometry = None;
                    state.animation_configure_sent_at = None;
                }
                self.space.map_element(window.clone(), restored_location, true);
                restored_location
            } else {
                self.space.element_location(&window)?
            };
            let start_data = PointerGrabStartData {
                focus: pointer.current_focus().map(|focus| (focus, location)),
                button,
                location,
            };
            let last_pointer_location = start_data.location;
            pointer.set_grab(self, crate::shell::PointerMoveSurfaceGrab {
                start_data, window, initial_window_location,
                drag_active: false,
                free_drag,
                last_pointer_location,
                last_motion_at: std::time::Instant::now(),
                velocity: (0.0, 0.0).into(),
            }, serial, smithay::input::pointer::Focus::Clear);
            Some(())
        }).is_some() };
        if move_grabbed {
            self.logo_key_used = true;
        }
        // Super + right button held and dragged resizes the window under the pointer (KDE Plasma style).
        if !move_grabbed && state == wl_pointer::ButtonState::Pressed && button == 0x111 && self.logo_key_down
            && self.start_super_resize(location, button, serial)
        {
            self.logo_key_used = true;
        }
        // Note: CSD / extended-titlebar windows receive right-clicks directly so in-app tabs can open
        // their own tab context menu; empty titlebar right-clicks open the Voltrix titlebar menu via
        // xdg_toplevel.show_window_menu or the `window-menu` dock-action IPC.
        pointer.button(
            self,
            &ButtonEvent {
                button,
                state: state.try_into().unwrap(),
                serial,
                time: evt.time(),
            },
        );
        pointer.frame(self);
    }

    fn send_recent_apps_command(&mut self, toggle_action: &[u8]) {
        let pointer = self.pointer.current_location();
        let mut outputs = self.space.outputs().cloned().collect::<Vec<_>>();
        outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
        let output = self.space.output_under(pointer).next().cloned()
            .or_else(|| outputs.first().cloned());
        let display_index = output.as_ref()
            .and_then(|target| outputs.iter().position(|output| output == target))
            .unwrap_or(0);
        let shell = output.as_ref().and_then(|output| self.space.elements()
            .find(|window| window.is_shell_overlay() && window.shell_output().as_ref() == Some(output)).cloned());
        if toggle_action != b"recent-alt-commit" && toggle_action != b"recent-close" {
            if let (Some(shell), Some(keyboard)) = (shell, self.seat.get_keyboard()) {
                keyboard.set_focus(self, Some(shell.into()), SCOUNTER.next_serial());
            }
        }
        if let Some(directory) = &self.frame_asset_dir {
            let append_mode = toggle_action.starts_with(b"recent-alt-") || toggle_action == b"recent-close";
            for index in 0..outputs.len() {
                let action = if index == display_index { toggle_action } else { b"close".as_slice() };
                let path = directory.join(format!("launcher-toggle-{index}"));
                let result = if append_mode && index == display_index {
                    use std::io::Write;
                    std::fs::OpenOptions::new()
                        .create(true)
                        .append(true)
                        .open(&path)
                        .and_then(|mut file| {
                            file.write_all(action)?;
                            file.write_all(b"\n")
                        })
                } else {
                    std::fs::write(&path, action)
                };
                if let Err(error) = result {
                    warn!(%error, display = index + 1, "Could not route Recent Apps to the pointer display");
                }
            }
        }
    }

    fn on_gesture_swipe_begin<B: InputBackend>(&mut self, evt: B::GestureSwipeBeginEvent) {
        self.swipe_gesture = crate::state::SwipeGestureState {
            fingers: evt.fingers(),
            dx: 0.0,
            dy: 0.0,
            triggered: false,
        };
        if self.swipe_gesture.fingers == 3 {
            return;
        }
        let serial = SCOUNTER.next_serial();
        let pointer = self.pointer.clone();
        pointer.gesture_swipe_begin(
            self,
            &GestureSwipeBeginEvent {
                serial,
                time: evt.time(),
                fingers: evt.fingers(),
            },
        );
    }

    fn on_gesture_swipe_update<B: InputBackend>(&mut self, evt: B::GestureSwipeUpdateEvent) {
        let delta = evt.delta();
        self.swipe_gesture.dx += delta.x;
        self.swipe_gesture.dy += delta.y;
        if self.swipe_gesture.fingers == 3 {
            if !self.swipe_gesture.triggered
                && self.swipe_gesture.dy.abs() >= 28.0
                && self.swipe_gesture.dy.abs() > self.swipe_gesture.dx.abs() * 1.15
            {
                self.swipe_gesture.triggered = true;
                let action = if self.swipe_gesture.dy < 0.0 { b"recent-open".as_slice() } else { b"recent-close".as_slice() };
                self.send_recent_apps_command(action);
            }
            return;
        }
        let pointer = self.pointer.clone();
        pointer.gesture_swipe_update(
            self,
            &GestureSwipeUpdateEvent {
                time: evt.time(),
                delta,
            },
        );
    }

    fn on_gesture_swipe_end<B: InputBackend>(&mut self, evt: B::GestureSwipeEndEvent) {
        let three_finger = self.swipe_gesture.fingers == 3;
        self.swipe_gesture = crate::state::SwipeGestureState::default();
        if three_finger {
            return;
        }
        let serial = SCOUNTER.next_serial();
        let pointer = self.pointer.clone();
        pointer.gesture_swipe_end(
            self,
            &GestureSwipeEndEvent {
                serial,
                time: evt.time(),
                cancelled: evt.cancelled(),
            },
        );
    }

    fn on_gesture_pinch_begin<B: InputBackend>(&mut self, evt: B::GesturePinchBeginEvent) {
        let serial = SCOUNTER.next_serial();
        let pointer = self.pointer.clone();
        pointer.gesture_pinch_begin(
            self,
            &GesturePinchBeginEvent {
                serial,
                time: evt.time(),
                fingers: evt.fingers(),
            },
        );
    }

    fn on_gesture_pinch_update<B: InputBackend>(&mut self, evt: B::GesturePinchUpdateEvent) {
        let pointer = self.pointer.clone();
        pointer.gesture_pinch_update(
            self,
            &GesturePinchUpdateEvent {
                time: evt.time(),
                delta: evt.delta(),
                scale: evt.scale(),
                rotation: evt.rotation(),
            },
        );
    }

    fn on_gesture_pinch_end<B: InputBackend>(&mut self, evt: B::GesturePinchEndEvent) {
        let serial = SCOUNTER.next_serial();
        let pointer = self.pointer.clone();
        pointer.gesture_pinch_end(
            self,
            &GesturePinchEndEvent {
                serial,
                time: evt.time(),
                cancelled: evt.cancelled(),
            },
        );
    }

    fn on_gesture_hold_begin<B: InputBackend>(&mut self, evt: B::GestureHoldBeginEvent) {
        let serial = SCOUNTER.next_serial();
        let pointer = self.pointer.clone();
        pointer.gesture_hold_begin(
            self,
            &GestureHoldBeginEvent {
                serial,
                time: evt.time(),
                fingers: evt.fingers(),
            },
        );
    }

    fn on_gesture_hold_end<B: InputBackend>(&mut self, evt: B::GestureHoldEndEvent) {
        let serial = SCOUNTER.next_serial();
        let pointer = self.pointer.clone();
        pointer.gesture_hold_end(
            self,
            &GestureHoldEndEvent {
                serial,
                time: evt.time(),
                cancelled: evt.cancelled(),
            },
        );
    }

    fn has_active_popup(&self) -> bool {
        if self.space.elements().any(|window| window.alive() && window.is_popup()) {
            return true;
        }
        if let Some(keyboard) = self.seat.get_keyboard() {
            if let Some(KeyboardFocusTarget::Window(window)) = keyboard.current_focus() {
                if let Some(surface) = window.wl_surface() {
                    if smithay::desktop::PopupManager::popups_for_surface(&surface).next().is_some() {
                        return true;
                    }
                }
            }
        }
        false
    }

    fn popup_under(&self, pos: Point<f64, Logical>) -> Option<(&crate::shell::WindowElement, Point<f64, Logical>)> {
        self.space.elements().rev().filter(|window| window.alive() && window.is_popup()).find_map(|window| {
            let bbox = self.space.element_bbox(window)?;
            if !bbox.to_f64().contains(pos) {
                return None;
            }
            let render_origin = self.space.element_location(window)? - window.geometry().loc;
            let input_point = pos - render_origin.to_f64();
            window.is_in_input_region(&input_point).then_some((window, render_origin.to_f64()))
        })
    }

    pub(crate) fn update_keyboard_focus(&mut self, location: Point<f64, Logical>, serial: Serial, activate: bool) {
        let keyboard = self.seat.get_keyboard().unwrap();
        if self.locked {
            let lock = self.space.output_under(location).next().and_then(|output| {
                self.space.elements().find(|window| window.is_lockscreen() && window.shell_output().as_ref() == Some(output)).cloned()
            }).or_else(|| self.lock_window.clone().filter(|window| window.alive()));
            if let Some(window) = lock.as_ref() { self.lock_window = Some(window.clone()); }
            keyboard.set_focus(self, lock.map(Into::into), serial);
            return;
        }
        let touch = self.seat.get_touch();
        let input_method = self.seat.input_method();
        // change the keyboard focus unless the pointer or keyboard is grabbed
        // We test for any matching surface type here but always use the root
        // (in case of a window the toplevel) surface for the focus.
        // So for example if a user clicks on a subsurface or popup the toplevel
        // will receive the keyboard focus. Directly assigning the focus to the
        // matching surface leads to issues with clients dismissing popups and
        // subsurface menus (for example firefox-wayland).
        // see here for a discussion about that issue:
        // https://gitlab.freedesktop.org/wayland/wayland/-/issues/294
        if !self.pointer.is_grabbed()
            && (!keyboard.is_grabbed() || input_method.keyboard_grabbed())
            && !touch.map(|touch| touch.is_grabbed()).unwrap_or(false)
        {
            // While an X11 override-redirect/menu popup or Wayland popup is open,
            // pure pointer motion must never steal keyboard focus away from the
            // owning application (crossing gaps, background, or the popup itself
            // would send FocusOut and dismiss Steam/Spotify menus before hover).
            if !activate && self.has_active_popup() {
                return;
            }
            let output = self.space.output_under(location).next().cloned();
            if let Some(output) = output.as_ref() {
                let output_geo = self.space.output_geometry(output).unwrap();
                let output_local = location - output_geo.loc.to_f64();
                let overlay_hit = self.is_island_edge_position(location) || self.is_bottom_edge_position(location)
                    || self.is_right_edge_position(location)
                    || output.user_data().get::<FullscreenSurface>().is_some_and(|fullscreen|
                        fullscreen.input_overlay_regions().iter().any(|region| region.contains(output_local.to_i32_round())));
                if overlay_hit {
                    if !activate && self.is_bare_activation_edge(location) {
                        return;
                    }
                    let overlay = self.space.elements().find(|window| self.is_shell_overlay_window(window) && window.shell_output().as_ref() == Some(output)).cloned();
                    if let Some(overlay) = overlay {
                        keyboard.set_focus(self, Some(overlay.clone().into()), serial);
                        return;
                    }
                }
                if self.popup_under(location).is_some() {
                    // Clicking or hovering an X11 popup/override-redirect menu must
                    // never steal keyboard focus or activation from its parent window.
                    return;
                }
                if let Some(window) = output
                    .user_data()
                    .get::<FullscreenSurface>()
                    .filter(|fullscreen| !fullscreen.is_shell())
                    .and_then(|f| f.get())
                {
                    if let Some((_, _)) =
                        window.surface_under(location - output_geo.loc.to_f64(), WindowSurfaceType::ALL)
                    {
                        #[cfg(feature = "xwayland")]
                        if activate {
                            if let Some(surface) = window.0.x11_surface() {
                                self.raise_x11_window(surface);
                            }
                        }
                        keyboard.set_focus(self, Some(window.into()), serial);
                        return;
                    }
                }

                let layers = layer_map_for_output(output);
                if let Some(layer) = layers
                    .layer_under(WlrLayer::Overlay, location - output_geo.loc.to_f64())
                    .or_else(|| layers.layer_under(WlrLayer::Top, location - output_geo.loc.to_f64()))
                {
                    if layer.can_receive_keyboard_focus() {
                        if let Some((_, _)) = layer.surface_under(
                            location
                                - output_geo.loc.to_f64()
                                - layers.layer_geometry(layer).unwrap().loc.to_f64(),
                            WindowSurfaceType::ALL,
                        ) {
                            keyboard.set_focus(self, Some(layer.clone().into()), serial);
                            return;
                        }
                    }
                }
            }

            if let Some((window, _)) = self.window_under(location).map(|(w, p)| (w.clone(), p)) {
                if window.is_popup() || !window.accepts_keyboard_focus() {
                    return;
                }
                let is_shell_background = output.as_ref().is_some_and(|output| {
                    output
                        .user_data()
                        .get::<FullscreenSurface>()
                        .is_some_and(|fullscreen| fullscreen.is_shell_window(&window))
                });
                if !activate && (is_shell_background || window.is_shell_surface()) {
                    return;
                }
                if activate && !is_shell_background && !window.is_shell_surface() {
                    self.space.raise_element(&window, true);
                    self.raise_shell_overlay();
                }
                #[cfg(feature = "xwayland")]
                if activate {
                    if let Some(surface) = window.0.x11_surface() {
                        self.raise_x11_window(surface);
                    }
                }
                keyboard.set_focus(self, Some(window.into()), serial);
                return;
            }

            if let Some(output) = output.as_ref() {
                let output_geo = self.space.output_geometry(output).unwrap();
                let layers = layer_map_for_output(output);
                if let Some(layer) = layers
                    .layer_under(WlrLayer::Bottom, location - output_geo.loc.to_f64())
                    .or_else(|| layers.layer_under(WlrLayer::Background, location - output_geo.loc.to_f64()))
                {
                    if layer.can_receive_keyboard_focus() {
                        if let Some((_, _)) = layer.surface_under(
                            location
                                - output_geo.loc.to_f64()
                                - layers.layer_geometry(layer).unwrap().loc.to_f64(),
                            WindowSurfaceType::ALL,
                        ) {
                            keyboard.set_focus(self, Some(layer.clone().into()), serial);
                        }
                    }
                }
            };
        }
    }

    // Use the same input regions and geometry origins for keyboard focus,
    // pointer delivery and Super-drag. Transparent overlay pixels pass through.
    fn is_island_edge_position(&self, pos: Point<f64, Logical>) -> bool {
        self.space.outputs().any(|output| {
            let Some(geometry) = self.space.output_geometry(output) else { return false; };
            let x = pos.x - f64::from(geometry.loc.x);
            let y = pos.y - f64::from(geometry.loc.y);
            let width = 312.5_f64.min((f64::from(geometry.size.w) - 92.0).max(0.0));
            let center = (f64::from(geometry.size.w) + 60.0) / 2.0;
            y >= 0.0 && y < 10.0 && ((x >= center - width / 2.0 && x <= center + width / 2.0)
                || (x >= f64::from(geometry.size.w) - 296.0 && x <= f64::from(geometry.size.w) - 16.0))
        })
    }

    fn is_bottom_edge_position(&self, pos: Point<f64, Logical>) -> bool {
        let Some(output) = self.space.outputs().find(|output| self.space.output_geometry(output)
            .is_some_and(|geometry| geometry.contains(pos.to_i32_round()))) else { return false; };
        let Some(geometry) = self.space.output_geometry(output) else { return false; };
        let local_y = pos.y - f64::from(geometry.loc.y);
        local_y >= f64::from(geometry.size.h - 10) && local_y < f64::from(geometry.size.h)
    }

    fn is_right_edge_position(&self, pos: Point<f64, Logical>) -> bool {
        let Some(output) = self.space.outputs().find(|output| self.space.output_geometry(output)
            .is_some_and(|geometry| geometry.contains(pos.to_i32_round()))) else { return false; };
        let Some(geometry) = self.space.output_geometry(output) else { return false; };
        let local_x = pos.x - f64::from(geometry.loc.x);
        local_x >= f64::from(geometry.size.w - 10) && local_x < f64::from(geometry.size.w)
    }

    fn is_bare_activation_edge(&self, pos: Point<f64, Logical>) -> bool {
        if !(self.is_island_edge_position(pos) || self.is_bottom_edge_position(pos)
            || self.is_right_edge_position(pos)) { return false; }
        let Some(output) = self.space.outputs().find(|output| self.space.output_geometry(output)
            .is_some_and(|geometry| geometry.contains(pos.to_i32_round()))) else { return false; };
        let Some(geometry) = self.space.output_geometry(output) else { return false; };
        let local = (pos - geometry.loc.to_f64()).to_i32_round();
        !output.user_data().get::<FullscreenSurface>().is_some_and(|fullscreen|
            fullscreen.input_overlay_regions().iter().any(|region| region.contains(local)))
    }

    fn surface_under_for_button(&self, pos: Point<f64, Logical>)
        -> Option<(PointerFocusTarget, Point<f64, Logical>)> {
        self.surface_under_with_edge_routing(pos, !self.is_bare_activation_edge(pos))
    }

    pub(crate) fn window_under(&self, pos: Point<f64, Logical>) -> Option<(&crate::shell::WindowElement, Point<f64, Logical>)> {
        let output = self.space.outputs().find(|output| self.space.output_geometry(output)
            .is_some_and(|geometry| geometry.contains(pos.to_i32_round())))?;
        let output_geo = self.space.output_geometry(output)?;
        let overlay_hit = output.user_data().get::<FullscreenSurface>().is_some_and(|fullscreen|
            fullscreen.input_overlay_regions().iter().any(|region| region.contains((pos - output_geo.loc.to_f64()).to_i32_round())))
            || self.is_island_edge_position(pos) || self.is_bottom_edge_position(pos)
            || self.is_right_edge_position(pos);
        self.space.elements().rev().find_map(|window| {
            if window.is_vfx_overlay() { return None; }
            if window.is_shell_overlay() && !overlay_hit { return None; }
            if crate::shell::fullscreen_output_for_window(&self.space, window)
                .is_some_and(|owner| &owner != output)
            {
                return None;
            }
            let bbox = self.space.element_bbox(window)?;
            let render_origin = self.space.element_location(window)? - window.geometry().loc;
            let (is_maximized, animation, maximized_output) = {
                let state = window.decoration_state();
                (state.is_maximized, state.animation, state.maximized_output.clone())
            };
            if is_maximized {
                let owner = maximized_output.as_deref()
                    .and_then(|name| self.space.outputs().find(|candidate| candidate.name() == name).cloned())
                    .or_else(|| crate::shell::output_for_window(&self.space, window))?;
                if &owner != output { return None; }
            }
            let input_point = {
                if is_maximized && animation.is_none() {
                    // A maximized window belongs to one output. Do not test it
                    // against the bounds of whichever output contains the
                    // pointer. Its owner stays fixed through configure/resize.
                    let window_output_geo = self.space.output_geometry(output)?;
                    let target = crate::shell::maximized_geometry(window_output_geo);
                    let scale = f64::min(
                        target.size.w as f64 / bbox.size.w.max(1) as f64,
                        target.size.h as f64 / bbox.size.h.max(1) as f64,
                    );
                    let rendered_size = (
                        (bbox.size.w as f64 * scale).round() as i32,
                        (bbox.size.h as f64 * scale).round() as i32,
                    );
                    let rendered_location = Point::from((
                        target.loc.x + (target.size.w - rendered_size.0) / 2,
                        target.loc.y + (target.size.h - rendered_size.1) / 2,
                    ));
                    let hit_bbox = Rectangle::new(rendered_location, rendered_size.into());
                    if !hit_bbox.to_f64().contains(pos) { return None; }

                    // Rendering fits the old client buffer into the maximize
                    // bounds while the client processes its configure. Apply
                    // the inverse transform for hit testing so pointer events
                    // land at the same visible position as the rendered app.
                    let source_point = Point::from((
                        bbox.loc.x as f64 + (pos.x - rendered_location.x as f64) / scale,
                        bbox.loc.y as f64 + (pos.y - rendered_location.y as f64) / scale,
                    ));
                    source_point - render_origin.to_f64()
                } else {
                    if !bbox.to_f64().contains(pos) { return None; }
                    pos - render_origin.to_f64()
                }
            };
            window.is_in_input_region(&input_point)
                .then_some((window, pos - input_point))
        })
    }

    pub fn surface_under(
        &self,
        pos: Point<f64, Logical>,
    ) -> Option<(PointerFocusTarget, Point<f64, Logical>)> {
        self.surface_under_with_edge_routing(pos, true)
    }

    fn surface_under_with_edge_routing(
        &self,
        pos: Point<f64, Logical>,
        route_edge: bool,
    ) -> Option<(PointerFocusTarget, Point<f64, Logical>)> {
        let output = self.space.outputs().find(|o| {
            let geometry = self.space.output_geometry(o).unwrap();
            geometry.contains(pos.to_i32_round())
        })?;
        let output_geo = self.space.output_geometry(output).unwrap();
        if self.locked {
            return self.space.elements().find(|window| window.is_lockscreen() && window.shell_output().as_ref() == Some(output)).and_then(|window| {
                let window_geo = self.space.element_geometry(window)?;
                let relative = pos - output_geo.loc.to_f64();
                let lock_local = Point::from((
                    relative.x * window_geo.size.w as f64 / output_geo.size.w.max(1) as f64,
                    relative.y * window_geo.size.h as f64 / output_geo.size.h.max(1) as f64,
                ));
                window.surface_under(lock_local, WindowSurfaceType::ALL)
                    .map(|(surface, loc)| (surface, loc.to_f64() + output_geo.loc.to_f64()))
            });
        }
        let layers = layer_map_for_output(output);
        let output_local = pos - output_geo.loc.to_f64();
        let overlay_hit = (route_edge && (self.is_island_edge_position(pos) || self.is_bottom_edge_position(pos)
            || self.is_right_edge_position(pos)))
            || output.user_data().get::<FullscreenSurface>().is_some_and(|fullscreen|
                fullscreen.input_overlay_regions().iter().any(|region| region.contains(output_local.to_i32_round())));
        let overlay_window = self.space.elements().find(|window| self.is_shell_overlay_window(window) && window.shell_output().as_ref() == Some(output)).cloned();
        if let Some(overlay) = overlay_window {
            if overlay_hit {
                if let Some((surface, loc)) = overlay.surface_under(output_local, WindowSurfaceType::ALL) {
                    return Some((surface, loc.to_f64() + output_geo.loc.to_f64()));
                }
            }
        }

        let mut under = None;
        if let Some(focus) = route_edge
            .then(|| self.popup_under(pos))
            .flatten()
            .and_then(|(popup, origin)| {
                popup
                    .surface_under(pos - origin, WindowSurfaceType::ALL)
                    .map(|(surface, loc)| (surface, loc.to_f64() + origin))
            })
        {
            under = Some(focus);
        } else if let Some((surface, loc)) = output
            .user_data()
            .get::<FullscreenSurface>()
            .filter(|fullscreen| !fullscreen.is_shell())
            .and_then(|f| f.get())
            .and_then(|w| w.surface_under(pos - output_geo.loc.to_f64(), WindowSurfaceType::ALL))
        {
            under = Some((surface, loc.to_f64() + output_geo.loc.to_f64()));
        } else if let Some(focus) = layers
            .layer_under(WlrLayer::Overlay, pos - output_geo.loc.to_f64())
            .or_else(|| layers.layer_under(WlrLayer::Top, pos - output_geo.loc.to_f64()))
            .and_then(|layer| {
                let layer_loc = layers.layer_geometry(layer).unwrap().loc;
                layer
                    .surface_under(
                        pos - output_geo.loc.to_f64() - layer_loc.to_f64(),
                        WindowSurfaceType::ALL,
                    )
                    .map(|(surface, loc)| {
                        (
                            PointerFocusTarget::from(surface),
                            loc.to_f64() + layer_loc.to_f64() + output_geo.loc.to_f64(),
                        )
                    })
            })
        {
            under = Some(focus)
        } else if let Some(focus) = route_edge.then(|| self.window_under(pos)).flatten().and_then(|(window, origin)| {
            window.surface_under(pos - origin, WindowSurfaceType::ALL)
                .map(|(surface, loc)| (surface, loc.to_f64() + origin))
        }) {
            under = Some(focus);
        } else if let Some(focus) = layers
            .layer_under(WlrLayer::Bottom, pos - output_geo.loc.to_f64())
            .or_else(|| layers.layer_under(WlrLayer::Background, pos - output_geo.loc.to_f64()))
            .and_then(|layer| {
                let layer_loc = layers.layer_geometry(layer).unwrap().loc;
                layer
                    .surface_under(
                        pos - output_geo.loc.to_f64() - layer_loc.to_f64(),
                        WindowSurfaceType::ALL,
                    )
                    .map(|(surface, loc)| {
                        (
                            PointerFocusTarget::from(surface),
                            loc.to_f64() + layer_loc.to_f64() + output_geo.loc.to_f64(),
                        )
                    })
            })
        {
            under = Some(focus)
        };
        under
    }

    /// Smooth mouse-wheel scrolling for every client. Wheel notches are accumulated and re-emitted as small
    /// high-resolution (v120) wheel steps on a short timer (exponential ease-out), so apps glide instead of jumping.
    /// Returns true when the event was consumed. Disable with VOLTRIX_SMOOTH_SCROLL=0.
    fn try_smooth_wheel<B: InputBackend>(&mut self, evt: &B::PointerAxisEvent) -> bool {
        if evt.source() != AxisSource::Wheel || !smooth_wheel_enabled() {
            return false;
        }
        // Ctrl/Alt/Super + wheel are zoom/shortcut gestures that need real notches: leave them untouched.
        if self.seat.get_keyboard().is_some_and(|k| {
            let m = k.modifier_state();
            m.ctrl || m.alt || m.logo
        }) {
            return false;
        }
        let amount = |axis: Axis| {
            evt.amount(axis)
                .unwrap_or_else(|| evt.amount_v120(axis).unwrap_or(0.0) * 15.0 / 120.0)
        };
        let (h, v) = (amount(Axis::Horizontal), amount(Axis::Vertical));
        if h == 0.0 && v == 0.0 {
            return false;
        }
        let start = WHEEL_GLIDE.with(|g| {
            let mut g = g.borrow_mut();
            for (i, (value, axis)) in [(h, Axis::Horizontal), (v, Axis::Vertical)].into_iter().enumerate() {
                if value == 0.0 {
                    continue;
                }
                // Reversing direction drops what is left of the old glide so the page reacts at once.
                if g.rem[i] != 0.0 && value.signum() != g.rem[i].signum() {
                    g.rem[i] = 0.0;
                    g.carry120[i] = 0.0;
                }
                g.rem[i] = (g.rem[i] + value).clamp(-WHEEL_MAX_PENDING, WHEEL_MAX_PENDING);
                g.dir[i] = Some(evt.relative_direction(axis));
            }
            if g.active {
                false
            } else {
                g.active = true;
                g.last = None;
                true
            }
        });
        if start {
            // First slice goes out immediately (no added latency); the timer carries the rest.
            if self.wheel_glide_tick() {
                let tick = Duration::from_millis(WHEEL_TICK_MS);
                let _ = self.handle.insert_source(Timer::from_duration(tick), move |_, _, state| {
                    if state.wheel_glide_tick() {
                        TimeoutAction::ToDuration(tick)
                    } else {
                        TimeoutAction::Drop
                    }
                });
            }
        }
        true
    }

    /// Emits one eased slice of the pending wheel distance. Returns true while more remains.
    fn wheel_glide_tick(&mut self) -> bool {
        let now = Instant::now();
        let (d, v120, dirs, more) = WHEEL_GLIDE.with(|g| {
            let mut g = g.borrow_mut();
            let dt = g
                .last
                .map(|l| now.duration_since(l).as_secs_f64())
                .unwrap_or(WHEEL_TICK_MS as f64 / 1000.0)
                .clamp(0.001, 0.05);
            g.last = Some(now);
            let k = 1.0 - (-dt / WHEEL_EASE_SECS).exp();
            let mut out = [0.0f64; 2];
            let mut hi = [0i32; 2];
            for i in 0..2 {
                let r = g.rem[i];
                // A sliver left over is sent whole so the glide ends exactly.
                let step = if r.abs() < 0.5 { r } else { r * k };
                g.rem[i] -= step;
                out[i] = step;
                // One notch is 15 axis units = 120 v120 units. Send the same total as high-res wheel steps so
                // clients scroll exactly one notch's worth per tick, just spread over time.
                let acc = g.carry120[i] + step * (120.0 / 15.0);
                let whole = acc.trunc();
                g.carry120[i] = acc - whole;
                hi[i] = whole as i32;
            }
            let more = g.rem.iter().any(|r| r.abs() > 0.001);
            if !more {
                for i in 0..2 {
                    hi[i] += g.carry120[i].round() as i32;
                    g.carry120[i] = 0.0;
                }
                g.rem = [0.0; 2];
                g.active = false;
                g.last = None;
            }
            (out, hi, g.dir, more)
        });
        if d[0] != 0.0 || d[1] != 0.0 || v120[0] != 0 || v120[1] != 0 {
            let mut frame = AxisFrame::new(InputTime::now()).source(AxisSource::Wheel);
            for (i, axis) in [Axis::Horizontal, Axis::Vertical].into_iter().enumerate() {
                if d[i] == 0.0 && v120[i] == 0 {
                    continue;
                }
                if let Some(dir) = dirs[i] {
                    frame = frame.relative_direction(axis, dir);
                }
                frame = frame.value(axis, d[i]);
                if v120[i] != 0 {
                    frame = frame.v120(axis, v120[i]);
                }
            }
            let pointer = self.pointer.clone();
            pointer.axis(self, frame);
            pointer.frame(self);
        }
        more
    }

    fn on_pointer_axis<B: InputBackend>(&mut self, evt: B::PointerAxisEvent) {
        if self.try_smooth_wheel::<B>(&evt) {
            return;
        }
        let horizontal_amount = evt
            .amount(input::Axis::Horizontal)
            .unwrap_or_else(|| evt.amount_v120(input::Axis::Horizontal).unwrap_or(0.0) * 15.0 / 120.);
        let vertical_amount = evt
            .amount(input::Axis::Vertical)
            .unwrap_or_else(|| evt.amount_v120(input::Axis::Vertical).unwrap_or(0.0) * 15.0 / 120.);
        let horizontal_amount_discrete = evt.amount_v120(input::Axis::Horizontal);
        let vertical_amount_discrete = evt.amount_v120(input::Axis::Vertical);

        {
            let mut frame = AxisFrame::new(evt.time()).source(evt.source());
            if horizontal_amount != 0.0 {
                frame = frame.relative_direction(Axis::Horizontal, evt.relative_direction(Axis::Horizontal));
                frame = frame.value(Axis::Horizontal, horizontal_amount);
                if let Some(discrete) = horizontal_amount_discrete {
                    frame = frame.v120(Axis::Horizontal, discrete as i32);
                }
            }
            if vertical_amount != 0.0 {
                frame = frame.relative_direction(Axis::Vertical, evt.relative_direction(Axis::Vertical));
                frame = frame.value(Axis::Vertical, vertical_amount);
                if let Some(discrete) = vertical_amount_discrete {
                    frame = frame.v120(Axis::Vertical, discrete as i32);
                }
            }
            if evt.source() == AxisSource::Finger {
                if evt.amount(Axis::Horizontal) == Some(0.0) {
                    frame = frame.stop(Axis::Horizontal);
                }
                if evt.amount(Axis::Vertical) == Some(0.0) {
                    frame = frame.stop(Axis::Vertical);
                }
            }
            let pointer = self.pointer.clone();
            pointer.axis(self, frame);
            pointer.frame(self);
        }
    }

    fn touch_location_transformed<B: InputBackend, E: AbsolutePositionEvent<B>>(
        &self,
        evt: &E,
    ) -> Option<Point<f64, Logical>> {
        let output = self
            .space
            .outputs()
            .find(|output| output.name().starts_with("eDP"))
            .or_else(|| self.space.outputs().next());

        let output = output?;
        let output_geometry = self.space.output_geometry(output)?;

        let transform = output.current_transform();
        let size = transform.invert().transform_size(output_geometry.size);
        Some(
            transform.transform_point_in(evt.position_transformed(size), &size.to_f64())
                + output_geometry.loc.to_f64(),
        )
    }

    fn on_touch_down<B: InputBackend>(&mut self, evt: B::TouchDownEvent) {
        let Some(handle) = self.seat.get_touch() else {
            return;
        };

        let Some(touch_location) = self.touch_location_transformed(&evt) else {
            return;
        };

        let serial = SCOUNTER.next_serial();
        self.update_keyboard_focus(touch_location, serial, true);

        let under = self.surface_under(touch_location);
        handle.down(
            self,
            under,
            &DownEvent {
                slot: evt.slot(),
                location: touch_location,
                serial,
                time: evt.time(),
            },
        );
    }

    fn on_touch_up<B: InputBackend>(&mut self, evt: B::TouchUpEvent) {
        let Some(handle) = self.seat.get_touch() else {
            return;
        };
        let serial = SCOUNTER.next_serial();
        handle.up(
            self,
            &UpEvent {
                slot: evt.slot(),
                serial,
                time: evt.time(),
            },
        )
    }

    fn on_touch_motion<B: InputBackend>(&mut self, evt: B::TouchMotionEvent) {
        let Some(handle) = self.seat.get_touch() else {
            return;
        };
        let Some(touch_location) = self.touch_location_transformed(&evt) else {
            return;
        };

        let under = self.surface_under(touch_location);
        handle.motion(
            self,
            under,
            &smithay::input::touch::MotionEvent {
                slot: evt.slot(),
                location: touch_location,
                time: evt.time(),
            },
        );
    }

    fn on_touch_frame<B: InputBackend>(&mut self, _evt: B::TouchFrameEvent) {
        let Some(handle) = self.seat.get_touch() else {
            return;
        };
        handle.frame(self);
    }

    fn on_touch_cancel<B: InputBackend>(&mut self, _evt: B::TouchCancelEvent) {
        let Some(handle) = self.seat.get_touch() else {
            return;
        };
        handle.cancel(self);
    }

    fn on_device_added<B: InputBackend>(&mut self, device: B::Device) {
        let dh = &self.display_handle;
        if device.has_capability(DeviceCapability::TabletTool) {
            self.seat
                .tablet_seat()
                .add_wp_tablet(dh, &TabletDescriptor::from(&device));
        }
        if device.has_capability(DeviceCapability::Touch) && self.seat.get_touch().is_none() {
            self.seat.add_touch();
        }
    }

    fn on_device_removed<B: InputBackend>(&mut self, device: B::Device) {
        if device.has_capability(DeviceCapability::TabletTool) {
            let tablet_seat = self.seat.tablet_seat();

            tablet_seat.remove_tablet(&TabletDescriptor::from(&device));

            // If there are no tablets in seat we can remove all tools
            if tablet_seat.count_tablets() == 0 {
                tablet_seat.clear_tools();
            }
        }
    }
}

#[cfg(any(feature = "winit", feature = "x11"))]
impl<BackendData: Backend> AnvilState<BackendData> {
    pub fn process_input_event_windowed<B: InputBackend>(&mut self, event: InputEvent<B>, output_name: &str) {
        crate::state::record_user_activity();
        match event {
            InputEvent::Keyboard { event } => match self.keyboard_key_to_action::<B>(event) {
                KeyAction::ScaleUp => {
                    let output = self
                        .space
                        .outputs()
                        .find(|o| o.name() == output_name)
                        .unwrap()
                        .clone();

                    let current_scale = output.current_scale().fractional_scale();
                    let new_scale = current_scale + 0.25;
                    output.change_current_state(None, None, Some(Scale::Fractional(new_scale)), None);

                    crate::shell::fixup_positions(&mut self.space, self.pointer.current_location());
                    self.backend_data.reset_buffers(&output);
                }

                KeyAction::ScaleDown => {
                    let output = self
                        .space
                        .outputs()
                        .find(|o| o.name() == output_name)
                        .unwrap()
                        .clone();

                    let current_scale = output.current_scale().fractional_scale();
                    let new_scale = f64::max(1.0, current_scale - 0.25);
                    output.change_current_state(None, None, Some(Scale::Fractional(new_scale)), None);

                    crate::shell::fixup_positions(&mut self.space, self.pointer.current_location());
                    self.backend_data.reset_buffers(&output);
                }

                KeyAction::RotateOutput => {
                    let output = self
                        .space
                        .outputs()
                        .find(|o| o.name() == output_name)
                        .unwrap()
                        .clone();

                    let current_transform = output.current_transform();
                    let new_transform = match current_transform {
                        Transform::Normal => Transform::_90,
                        Transform::_90 => Transform::_180,
                        Transform::_180 => Transform::_270,
                        Transform::_270 => Transform::Flipped,
                        Transform::Flipped => Transform::Flipped90,
                        Transform::Flipped90 => Transform::Flipped180,
                        Transform::Flipped180 => Transform::Flipped270,
                        Transform::Flipped270 => Transform::Normal,
                    };
                    tracing::info!(?current_transform, ?new_transform, output = ?output.name(), "changing output transform");
                    output.change_current_state(None, Some(new_transform), None, None);
                    crate::shell::fixup_positions(&mut self.space, self.pointer.current_location());
                    self.backend_data.reset_buffers(&output);
                }

                action => match action {
                    KeyAction::None
                    | KeyAction::Quit
                    | KeyAction::CloseFocusedWindow
                    | KeyAction::ToggleLauncher
                    | KeyAction::AdvancedDrawer
                    | KeyAction::ToggleRecentApps
                    | KeyAction::AltTabStep(_)
                    | KeyAction::AltTabCommit
                    | KeyAction::AltTabCancel
                    | KeyAction::WorkspaceSwitch(_)
                    | KeyAction::WorkspaceMove(_)
                    | KeyAction::WorkspaceStep(_)
                    | KeyAction::ToggleShowDesktop
                    | KeyAction::Lock
                    | KeyAction::ToggleLegionMaxFan
                    | KeyAction::SetLegionFanTier(_)
                    | KeyAction::ToggleSessionManager
                    | KeyAction::Hardware(_)
                    | KeyAction::Capture(_)
                    | KeyAction::CancelScreenshot
                    | KeyAction::TogglePause
                    | KeyAction::Run(_)
                    | KeyAction::TogglePreview
                    | KeyAction::ToggleDecorations
                    | KeyAction::ToggleWindowMaximize
                    | KeyAction::ToggleWindowFullscreen
                    | KeyAction::RestoreMinimized => self.process_common_key_action(action),

                    _ => tracing::warn!(
                        ?action,
                        output_name,
                        "Key action unsupported on on output backend.",
                    ),
                },
            },

            InputEvent::PointerMotionAbsolute { event } => {
                let output = self
                    .space
                    .outputs()
                    .find(|o| o.name() == output_name)
                    .unwrap()
                    .clone();
                self.on_pointer_move_absolute_windowed::<B>(event, &output)
            }
            InputEvent::PointerButton { event } => self.on_pointer_button::<B>(event),
            InputEvent::PointerAxis { event } => self.on_pointer_axis::<B>(event),

            InputEvent::GestureSwipeBegin { event, .. } => self.on_gesture_swipe_begin::<B>(event),
            InputEvent::GestureSwipeUpdate { event, .. } => self.on_gesture_swipe_update::<B>(event),
            InputEvent::GestureSwipeEnd { event, .. } => self.on_gesture_swipe_end::<B>(event),
            InputEvent::GesturePinchBegin { event, .. } => self.on_gesture_pinch_begin::<B>(event),
            InputEvent::GesturePinchUpdate { event, .. } => self.on_gesture_pinch_update::<B>(event),
            InputEvent::GesturePinchEnd { event, .. } => self.on_gesture_pinch_end::<B>(event),
            InputEvent::GestureHoldBegin { event, .. } => self.on_gesture_hold_begin::<B>(event),
            InputEvent::GestureHoldEnd { event, .. } => self.on_gesture_hold_end::<B>(event),

            InputEvent::TouchDown { event } => self.on_touch_down::<B>(event),
            InputEvent::TouchUp { event } => self.on_touch_up::<B>(event),
            InputEvent::TouchMotion { event } => self.on_touch_motion::<B>(event),
            InputEvent::TouchFrame { event } => self.on_touch_frame::<B>(event),
            InputEvent::TouchCancel { event } => self.on_touch_cancel::<B>(event),
            InputEvent::DeviceAdded { device } => self.on_device_added::<B>(device),
            InputEvent::DeviceRemoved { device } => self.on_device_removed::<B>(device),
            _ => (), // other events are not handled in anvil (yet)
        }
    }

    fn on_pointer_move_absolute_windowed<B: InputBackend>(
        &mut self,
        evt: B::PointerMotionAbsoluteEvent,
        output: &Output,
    ) {
        let output_geo = self.space.output_geometry(output).unwrap();

        let mut local = evt.position_transformed(output_geo.size);
        // Keep absolute cursor coordinates inside the last output pixel.
        // The pointer may report the inclusive physical edge (x == width or
        // y == height), while Wayland output hit-testing uses a half-open
        // rectangle and would otherwise route that event to no surface.
        let last_inside = 0.51;
        local.x = local.x.clamp(0.0, (f64::from(output_geo.size.w) - last_inside).max(0.0));
        local.y = local.y.clamp(0.0, (f64::from(output_geo.size.h) - last_inside).max(0.0));
        let pos = local + output_geo.loc.to_f64();
        let serial = SCOUNTER.next_serial();

        let pointer = self.pointer.clone();
        let under = self.surface_under(pos);
        pointer.motion(
            self,
            under,
            &MotionEvent {
                location: pos,
                serial,
                time: evt.time(),
            },
        );
        pointer.frame(self);
    }

    pub fn release_all_keys(&mut self) {
        let keyboard = self.seat.get_keyboard().unwrap();
        for keycode in keyboard.pressed_keys() {
            keyboard.input(
                self,
                keycode,
                KeyState::Released,
                SCOUNTER.next_serial(),
                InputTime::now(),
                |_, _, _| FilterResult::Forward::<bool>,
            );
        }
    }
}

#[cfg(feature = "udev")]
impl AnvilState<UdevData> {
    pub fn process_input_event<B: InputBackend>(&mut self, dh: &DisplayHandle, event: InputEvent<B>) {
        crate::state::record_user_activity();
        match event {
            InputEvent::Keyboard { event, .. } => match self.keyboard_key_to_action::<B>(event) {
                #[cfg(feature = "udev")]
                KeyAction::VtSwitch(vt) => {
                    info!(to = vt, "Trying to switch vt");
                    if let Some(session) = self.backend_data.session.as_mut() {
                        if let Err(err) = session.change_vt(vt) {
                            error!(vt, "Error switching vt: {}", err);
                        }
                    }
                }
                KeyAction::Screen(num) => {
                    let geometry = self
                        .space
                        .outputs()
                        .nth(num)
                        .map(|o| self.space.output_geometry(o).unwrap());

                    if let Some(geometry) = geometry {
                        let x = geometry.loc.x as f64 + geometry.size.w as f64 / 2.0;
                        let y = geometry.size.h as f64 / 2.0;
                        let location = (x, y).into();
                        let pointer = self.pointer.clone();
                        let under = self.surface_under(location);
                        pointer.motion(
                            self,
                            under,
                            &MotionEvent {
                                location,
                                serial: SCOUNTER.next_serial(),
                                time: InputTime::now(),
                            },
                        );
                        pointer.frame(self);
                    }
                }
                KeyAction::ScaleUp => {
                    let pos = self.pointer.current_location().to_i32_round();
                    let output = self
                        .space
                        .outputs()
                        .find(|o| self.space.output_geometry(o).unwrap().contains(pos))
                        .cloned();

                    if let Some(output) = output {
                        let (output_location, scale) = (
                            self.space.output_geometry(&output).unwrap().loc,
                            output.current_scale().fractional_scale(),
                        );
                        let new_scale = scale + 0.25;
                        output.change_current_state(None, None, Some(Scale::Fractional(new_scale)), None);

                        let rescale = scale / new_scale;
                        let output_location = output_location.to_f64();
                        let mut pointer_output_location = self.pointer.current_location() - output_location;
                        pointer_output_location.x *= rescale;
                        pointer_output_location.y *= rescale;
                        let pointer_location = output_location + pointer_output_location;

                        crate::shell::fixup_positions(&mut self.space, pointer_location);
                        let pointer = self.pointer.clone();
                        let under = self.surface_under(pointer_location);
                        pointer.motion(
                            self,
                            under,
                            &MotionEvent {
                                location: pointer_location,
                                serial: SCOUNTER.next_serial(),
                                time: InputTime::now(),
                            },
                        );
                        pointer.frame(self);
                        self.backend_data.reset_buffers(&output);
                    }
                }
                KeyAction::ScaleDown => {
                    let pos = self.pointer.current_location().to_i32_round();
                    let output = self
                        .space
                        .outputs()
                        .find(|o| self.space.output_geometry(o).unwrap().contains(pos))
                        .cloned();

                    if let Some(output) = output {
                        let (output_location, scale) = (
                            self.space.output_geometry(&output).unwrap().loc,
                            output.current_scale().fractional_scale(),
                        );
                        let new_scale = f64::max(1.0, scale - 0.25);
                        output.change_current_state(None, None, Some(Scale::Fractional(new_scale)), None);

                        let rescale = scale / new_scale;
                        let output_location = output_location.to_f64();
                        let mut pointer_output_location = self.pointer.current_location() - output_location;
                        pointer_output_location.x *= rescale;
                        pointer_output_location.y *= rescale;
                        let pointer_location = output_location + pointer_output_location;

                        crate::shell::fixup_positions(&mut self.space, pointer_location);
                        let pointer = self.pointer.clone();
                        let under = self.surface_under(pointer_location);
                        pointer.motion(
                            self,
                            under,
                            &MotionEvent {
                                location: pointer_location,
                                serial: SCOUNTER.next_serial(),
                                time: InputTime::now(),
                            },
                        );
                        pointer.frame(self);
                        self.backend_data.reset_buffers(&output);
                    }
                }
                KeyAction::RotateOutput => {
                    let pos = self.pointer.current_location().to_i32_round();
                    let output = self
                        .space
                        .outputs()
                        .find(|o| self.space.output_geometry(o).unwrap().contains(pos))
                        .cloned();

                    if let Some(output) = output {
                        let current_transform = output.current_transform();
                        let new_transform = match current_transform {
                            Transform::Normal => Transform::_90,
                            Transform::_90 => Transform::_180,
                            Transform::_180 => Transform::_270,
                            Transform::_270 => Transform::Flipped,
                            Transform::Flipped => Transform::Flipped90,
                            Transform::Flipped90 => Transform::Flipped180,
                            Transform::Flipped180 => Transform::Flipped270,
                            Transform::Flipped270 => Transform::Normal,
                        };
                        output.change_current_state(None, Some(new_transform), None, None);
                        crate::shell::fixup_positions(&mut self.space, self.pointer.current_location());
                        self.backend_data.reset_buffers(&output);
                    }
                }
                KeyAction::ToggleTint => {
                    let mut debug_flags = self.backend_data.debug_flags();
                    debug_flags.toggle(DebugFlags::TINT);
                    self.backend_data.set_debug_flags(debug_flags);
                }

                action => match action {
                    KeyAction::None
                    | KeyAction::Quit
                    | KeyAction::CloseFocusedWindow
                    | KeyAction::ToggleLauncher
                    | KeyAction::AdvancedDrawer
                    | KeyAction::ToggleRecentApps
                    | KeyAction::AltTabStep(_)
                    | KeyAction::AltTabCommit
                    | KeyAction::AltTabCancel
                    | KeyAction::WorkspaceSwitch(_)
                    | KeyAction::WorkspaceMove(_)
                    | KeyAction::WorkspaceStep(_)
                    | KeyAction::ToggleShowDesktop
                    | KeyAction::Lock
                    | KeyAction::ToggleLegionMaxFan
                    | KeyAction::SetLegionFanTier(_)
                    | KeyAction::ToggleSessionManager
                    | KeyAction::Hardware(_)
                    | KeyAction::Capture(_)
                    | KeyAction::CancelScreenshot
                    | KeyAction::TogglePause
                    | KeyAction::Run(_)
                    | KeyAction::TogglePreview
                    | KeyAction::ToggleDecorations
                    | KeyAction::ToggleWindowMaximize
                    | KeyAction::ToggleWindowFullscreen
                    | KeyAction::RestoreMinimized => self.process_common_key_action(action),

                    _ => unreachable!(),
                },
            },
            InputEvent::PointerMotion { event, .. } => self.on_pointer_move::<B>(dh, event),
            InputEvent::PointerMotionAbsolute { event, .. } => self.on_pointer_move_absolute::<B>(dh, event),
            InputEvent::PointerButton { event, .. } => self.on_pointer_button::<B>(event),
            InputEvent::PointerAxis { event, .. } => self.on_pointer_axis::<B>(event),
            InputEvent::TabletToolAxis { event, .. } => self.on_tablet_tool_axis::<B>(event),
            InputEvent::TabletToolProximity { event, .. } => self.on_tablet_tool_proximity::<B>(dh, event),
            InputEvent::TabletToolTip { event, .. } => self.on_tablet_tool_tip::<B>(event),
            InputEvent::TabletToolButton { event, .. } => self.on_tablet_button::<B>(event),
            InputEvent::GestureSwipeBegin { event, .. } => self.on_gesture_swipe_begin::<B>(event),
            InputEvent::GestureSwipeUpdate { event, .. } => self.on_gesture_swipe_update::<B>(event),
            InputEvent::GestureSwipeEnd { event, .. } => self.on_gesture_swipe_end::<B>(event),
            InputEvent::GesturePinchBegin { event, .. } => self.on_gesture_pinch_begin::<B>(event),
            InputEvent::GesturePinchUpdate { event, .. } => self.on_gesture_pinch_update::<B>(event),
            InputEvent::GesturePinchEnd { event, .. } => self.on_gesture_pinch_end::<B>(event),
            InputEvent::GestureHoldBegin { event, .. } => self.on_gesture_hold_begin::<B>(event),
            InputEvent::GestureHoldEnd { event, .. } => self.on_gesture_hold_end::<B>(event),

            InputEvent::TouchDown { event } => self.on_touch_down::<B>(event),
            InputEvent::TouchUp { event } => self.on_touch_up::<B>(event),
            InputEvent::TouchMotion { event } => self.on_touch_motion::<B>(event),
            InputEvent::TouchFrame { event } => self.on_touch_frame::<B>(event),
            InputEvent::TouchCancel { event } => self.on_touch_cancel::<B>(event),

            InputEvent::DeviceAdded { device } => self.on_device_added::<B>(device),
            InputEvent::DeviceRemoved { device } => self.on_device_removed::<B>(device),
            _ => {
                // other events are not handled in anvil (yet)
            }
        }
    }

    fn on_pointer_move<B: InputBackend>(&mut self, _dh: &DisplayHandle, evt: B::PointerMotionEvent) {
        let mut pointer_location = self.pointer.current_location();
        let serial = SCOUNTER.next_serial();

        let pointer = self.pointer.clone();
        let under = self.surface_under(pointer_location);

        let mut pointer_locked = false;
        let mut pointer_confined = false;
        let mut confine_region = None;
        if let Some((surface, surface_loc)) = under
            .as_ref()
            .and_then(|(target, l)| Some((target.wl_surface()?, l)))
        {
            with_pointer_constraint(&surface, &pointer, |constraint| match constraint {
                Some(constraint) if constraint.is_active() => {
                    // Constraint does not apply if not within region
                    if !constraint
                        .region()
                        .is_none_or(|x| x.contains((pointer_location - *surface_loc).to_i32_round()))
                    {
                        return;
                    }
                    match &*constraint {
                        PointerConstraint::Locked(_locked) => {
                            pointer_locked = true;
                        }
                        PointerConstraint::Confined(confine) => {
                            pointer_confined = true;
                            confine_region = confine.region().cloned();
                        }
                    }
                }
                _ => {}
            });
        } else if let Some(focus) = pointer.current_focus()
            && let Some(surface) = focus.wl_surface()
        {
            with_pointer_constraint(&surface, &pointer, |constraint| {
                if let Some(constraint) = constraint
                    && constraint.is_active()
                    && matches!(&*constraint, PointerConstraint::Locked(_))
                {
                    pointer_locked = true;
                }
            });
        }

        pointer.relative_motion(
            self,
            under.clone(),
            &RelativeMotionEvent {
                delta: evt.delta(),
                delta_unaccel: evt.delta_unaccel(),
                time: evt.time(),
            },
        );

        // If pointer is locked, only emit relative motion
        if pointer_locked {
            pointer.frame(self);
            return;
        }

        // Clamp delta, such that the pointer never moves out of bounds
        let mut delta = self.clamp_coords(pointer_location + evt.delta()) - pointer_location;

        // Clamp the individual x and y components of delta to respect confinement regions
        if pointer_confined {
            if let Some((_, surface_loc)) = &under {
                if let Some(region) = &confine_region {
                    // Clamp delta.x
                    if !region.contains(
                        (pointer_location + Point::new(delta.x, 0f64) - *surface_loc).to_i32_round(),
                    ) {
                        delta.x = 0f64;
                    }

                    // Clamp delta.y
                    if !region.contains(
                        (pointer_location + Point::new(0f64, delta.y) - *surface_loc).to_i32_round(),
                    ) {
                        delta.y = 0f64;
                    }
                }
            }
        }

        pointer_location += delta;
        let new_under = self.surface_under(pointer_location);

        // If confined, don't move pointer if it would go outside surface
        if pointer_confined {
            if let Some((surface, _)) = &under {
                if new_under.as_ref().and_then(|(under, _)| under.wl_surface()) != surface.wl_surface() {
                    pointer.frame(self);
                    return;
                }
            }
        }

        pointer.motion(
            self,
            new_under.clone(),
            &MotionEvent {
                location: pointer_location,
                serial,
                time: evt.time(),
            },
        );
        pointer.frame(self);
        self.update_keyboard_focus(pointer_location, serial, false);
        self.sync_cursor_output();

        // If pointer is now in a constraint region, activate it
        // TODO Anywhere else pointer is moved needs to do this
        if let Some((under, surface_location)) =
            new_under.and_then(|(target, loc)| Some((target.wl_surface()?.into_owned(), loc)))
        {
            with_pointer_constraint(&under, &pointer, |constraint| match constraint {
                Some(constraint) if !constraint.is_active() => {
                    let point = (pointer_location - surface_location).to_i32_round();
                    if constraint.region().is_none_or(|region| region.contains(point)) {
                        constraint.activate();
                    }
                }
                _ => {}
            });
        }
    }

    fn on_pointer_move_absolute<B: InputBackend>(
        &mut self,
        _dh: &DisplayHandle,
        evt: B::PointerMotionAbsoluteEvent,
    ) {
        let serial = SCOUNTER.next_serial();

        let geometries = crate::state::pointer_outputs(&self.space).iter()
            .filter_map(|o| self.space.output_geometry(o)).collect::<Vec<_>>();
        let max_x = geometries.iter().map(|geometry| geometry.loc.x + geometry.size.w).max().unwrap_or(0);
        let max_y = geometries.iter().map(|geometry| geometry.size.h).max().unwrap_or(0);

        let mut pointer_location = (evt.x_transformed(max_x), evt.y_transformed(max_y)).into();

        // clamp to screen limits
        pointer_location = self.clamp_coords(pointer_location);

        let pointer = self.pointer.clone();
        let under = self.surface_under(pointer_location);

        pointer.motion(
            self,
            under,
            &MotionEvent {
                location: pointer_location,
                serial,
                time: evt.time(),
            },
        );
        pointer.frame(self);
        self.update_keyboard_focus(pointer_location, serial, false);
        self.sync_cursor_output();
    }

    fn on_tablet_tool_axis<B: InputBackend>(&mut self, evt: B::TabletToolAxisEvent) {
        let tablet_seat = self.seat.tablet_seat();

        if let Some(pointer_location) = self.touch_location_transformed(&evt) {
            let pointer = self.pointer.clone();
            let under = self.surface_under(pointer_location);
            let tool = tablet_seat.get_tool(&evt.tool());
            let time = InputTime::now();

            pointer.motion(
                self,
                under.clone(),
                &MotionEvent {
                    location: pointer_location,
                    serial: SCOUNTER.next_serial(),
                    time,
                },
            );

            if let Some(tool) = tool {
                let frame = tablet::tool::AxisFrame {
                    pressure: evt.pressure_has_changed().then(|| evt.pressure()),
                    distance: evt.distance_has_changed().then(|| evt.distance()),
                    tilt: evt.tilt_has_changed().then(|| evt.tilt()),
                    rotation: evt.rotation_has_changed().then(|| evt.rotation()),
                    slider: evt.slider_has_changed().then(|| evt.slider_position()),
                    wheel: evt
                        .wheel_has_changed()
                        .then(|| (evt.wheel_delta(), evt.wheel_delta_discrete())),
                };

                tool.axis(self, frame);

                tool.motion(
                    self,
                    under,
                    &tablet::tool::MotionEvent {
                        location: pointer_location,
                        serial: SCOUNTER.next_serial(),
                        time,
                    },
                );

                tool.frame(self, time);
            }

            pointer.frame(self);
        }
    }

    fn on_tablet_tool_proximity<B: InputBackend>(
        &mut self,
        dh: &DisplayHandle,
        evt: B::TabletToolProximityEvent,
    ) {
        let tablet_seat = self.seat.tablet_seat();

        if let Some(pointer_location) = self.touch_location_transformed(&evt) {
            let tool = evt.tool();

            let pointer = self.pointer.clone();
            let under = self.surface_under(pointer_location);
            let tablet = tablet_seat.get_tablet(&TabletDescriptor::from(&evt.device()));
            let tool = tablet_seat
                .get_tool(&tool)
                .unwrap_or_else(|| tablet_seat.add_wp_tool(self, dh, &tool));

            pointer.motion(
                self,
                under.clone(),
                &MotionEvent {
                    location: pointer_location,
                    serial: SCOUNTER.next_serial(),
                    time: evt.time(),
                },
            );
            pointer.frame(self);

            if let Some(tablet) = tablet {
                let frame = tablet::tool::AxisFrame {
                    pressure: evt.pressure_has_changed().then(|| evt.pressure()),
                    distance: evt.distance_has_changed().then(|| evt.distance()),
                    tilt: evt.tilt_has_changed().then(|| evt.tilt()),
                    rotation: evt.rotation_has_changed().then(|| evt.rotation()),
                    slider: evt.slider_has_changed().then(|| evt.slider_position()),
                    wheel: evt
                        .wheel_has_changed()
                        .then(|| (evt.wheel_delta(), evt.wheel_delta_discrete())),
                };

                match evt.state() {
                    ProximityState::In => {
                        tool.proximity_in(
                            self,
                            under,
                            tablet,
                            &tablet::tool::ProximityInEvent {
                                location: pointer_location,
                                axis: Some(frame),
                                serial: SCOUNTER.next_serial(),
                                time: evt.time(),
                            },
                        );
                    }
                    ProximityState::Out => {
                        tool.proximity_out(
                            self,
                            &tablet::tool::ProximityOutEvent {
                                serial: SCOUNTER.next_serial(),
                                time: evt.time(),
                            },
                        );
                    }
                }

                // Doing this in an idle handler would allow other events (e.g. buttons) to be
                // sent as part of the same frame, which is closer to what the protocol
                // expect, and let well behaved clients accumulate events.
                tool.frame(self, evt.time());
            }
        }
    }

    fn on_tablet_tool_tip<B: InputBackend>(&mut self, evt: B::TabletToolTipEvent) {
        let tool = self.seat.tablet_seat().get_tool(&evt.tool());

        if let Some(tool) = tool {
            let serial = SCOUNTER.next_serial();

            match evt.tip_state() {
                TabletToolTipState::Down => {
                    tool.down(
                        self,
                        &tablet::tool::DownEvent {
                            serial,
                            time: evt.time(),
                        },
                    );

                    // change the keyboard focus
                    self.update_keyboard_focus(self.pointer.current_location(), serial, true);
                }
                TabletToolTipState::Up => {
                    tool.up(
                        self,
                        &tablet::tool::UpEvent {
                            serial,
                            time: evt.time(),
                        },
                    );
                }
            }

            tool.frame(self, evt.time());
        }
    }

    fn on_tablet_button<B: InputBackend>(&mut self, evt: B::TabletToolButtonEvent) {
        let tool = self.seat.tablet_seat().get_tool(&evt.tool());

        if let Some(tool) = tool {
            tool.button(
                self,
                &tablet::tool::ButtonEvent {
                    serial: SCOUNTER.next_serial(),
                    button: evt.button(),
                    state: evt.button_state(),
                    time: evt.time(),
                },
            );

            tool.frame(self, evt.time());
        }
    }

    fn clamp_coords(&self, pos: Point<f64, Logical>) -> Point<f64, Logical> {
        let geometries = crate::state::pointer_outputs(&self.space).iter()
            .filter_map(|o| self.space.output_geometry(o)).collect::<Vec<_>>();
        if geometries.is_empty() {
            return pos;
        }

        let (pos_x, pos_y) = pos.into();
        let max_x = geometries.iter().map(|geometry| geometry.loc.x + geometry.size.w).max().unwrap_or(0);
        // Leave the cursor in the final hit-testable pixel. Clamping to the
        // inclusive edge makes `to_i32_round()` produce `width`/`height`,
        // which is outside every output and drops edge hover events.
        const LAST_INSIDE: f64 = 0.51;
        let clamped_x = pos_x.clamp(0.0, (max_x as f64 - LAST_INSIDE).max(0.0));
        let max_y = geometries.iter()
            .find(|geometry| geometry.contains((clamped_x as i32, 0)))
            .map(|geometry| geometry.size.h);

        if let Some(max_y) = max_y {
            let clamped_y = pos_y.clamp(0.0, (max_y as f64 - LAST_INSIDE).max(0.0));
            (clamped_x, clamped_y).into()
        } else {
            (clamped_x, pos_y).into()
        }
    }
}

/// Possible results of a keyboard action
#[allow(dead_code)] // some of these are only read if udev is enabled
#[derive(Debug)]
enum KeyAction {
    /// Toggle Lenovo Legion maximum fan speed (Alt+Shift+F)
    ToggleLegionMaxFan,
    SetLegionFanTier(u8),
    /// Quit the compositor
    Quit,
    /// Ask the focused application window to close.
    CloseFocusedWindow,
    ToggleWindowMaximize,
    ToggleWindowFullscreen,
    /// Toggle the integrated Voltrix application drawer
    ToggleLauncher,
    /// Super+A: the advanced app drawer (groups, categories, folders) on the pointer display.
    AdvancedDrawer,
    ToggleRecentApps,
    AltTabStep(i32),
    AltTabCommit,
    AltTabCancel,
    /// Workspaces (Ctrl+Alt+1..9 switch, Ctrl+Alt+Shift+1..9 move the focused window, Ctrl+Alt+Left/Right step).
    WorkspaceSwitch(usize),
    WorkspaceMove(usize),
    WorkspaceStep(i32),
    ToggleShowDesktop,
    Lock,
    ToggleSessionManager,
    Hardware(&'static str),
    /// Screenshot / screen-recording actions: screenshot, screenshot-menu, screenrecord, screenrecord-menu.
    Capture(&'static str),
    CancelScreenshot,
    TogglePause,
    /// Trigger a vt-switch
    VtSwitch(i32),
    /// run a command
    Run(String),
    /// Switch the current screen
    Screen(usize),
    ScaleUp,
    ScaleDown,
    TogglePreview,
    RotateOutput,
    ToggleTint,
    ToggleDecorations,
    RestoreMinimized,
    /// Do nothing more
    None,
}

// ── Capture shortcuts ─────────────────────────────────────────────────────────────────────────────────────────────
// Defaults can be replaced per action in ~/.config/voltrix/shortcuts.tsv ("action<TAB>Combo,Combo" or "action<TAB>none");
// `vlt set shortcut ACTION "Ctrl+Shift+P"` writes it. Because it lives in the Voltrix config directory it travels
// with the active configuration/keymap bundle. An action present in the file replaces all of its defaults.

const CAPTURE_ACTIONS: [(&str, &[&str]); 4] = [
    ("screenshot", &["Print", "Ctrl+Shift+P"]),
    ("screenshot-menu", &["Shift+Print", "Ctrl+Alt+P"]),
    ("screenrecord", &["Ctrl+Super+R"]),
    ("screenrecord-menu", &["Ctrl+Super+Shift+R", "Ctrl+Alt+R"]),
];

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
struct Combo { ctrl: bool, alt: bool, shift: bool, logo: bool, key: u32 }

fn normalize_key(raw: u32) -> u32 { if (0x41..=0x5a).contains(&raw) { raw + 0x20 } else { raw } }

fn parse_combo(text: &str) -> Option<Combo> {
    let mut combo = Combo { ctrl: false, alt: false, shift: false, logo: false, key: 0 };
    let parts = text.split('+').map(str::trim).filter(|part| !part.is_empty()).collect::<Vec<_>>();
    let (key, modifiers) = parts.split_last()?;
    for modifier in modifiers {
        match modifier.to_ascii_lowercase().as_str() {
            "ctrl" | "control" => combo.ctrl = true,
            "alt" => combo.alt = true,
            "shift" => combo.shift = true,
            "super" | "logo" | "win" | "meta" => combo.logo = true,
            _ => return None,
        }
    }
    let name = match key.to_ascii_lowercase().as_str() { "prtsc" | "printscreen" | "print_screen" => "Print".to_string(), other => other.to_string() };
    let symbol = ::xkbcommon::xkb::keysym_from_name(&name, ::xkbcommon::xkb::KEYSYM_CASE_INSENSITIVE);
    if symbol.raw() == 0 { return None; }
    combo.key = normalize_key(symbol.raw());
    Some(combo)
}

fn capture_combos() -> Vec<(&'static str, Vec<Combo>)> {
    use std::sync::{Mutex, OnceLock};
    static CACHE: OnceLock<Mutex<(std::time::Instant, Vec<(&'static str, Vec<Combo>)>)>> = OnceLock::new();
    let cache = CACHE.get_or_init(|| Mutex::new((std::time::Instant::now() - Duration::from_secs(10), Vec::new())));
    let Ok(mut guard) = cache.lock() else { return Vec::new(); };
    if guard.0.elapsed() >= Duration::from_secs(1) {
        let overrides = std::env::var_os("XDG_CONFIG_HOME").map(std::path::PathBuf::from)
            .or_else(|| std::env::var_os("HOME").map(|home| std::path::PathBuf::from(home).join(".config")))
            .and_then(|root| std::fs::read_to_string(root.join("voltrix/shortcuts.tsv")).ok())
            .unwrap_or_default();
        let mut table = Vec::new();
        for (action, defaults) in CAPTURE_ACTIONS {
            let configured = overrides.lines().find_map(|line| {
                let (name, combos) = line.split_once('\t')?;
                (name.trim() == action).then(|| combos.trim().to_string())
            });
            let combos = match configured {
                Some(text) if text.eq_ignore_ascii_case("none") => Vec::new(),
                Some(text) => text.split(',').filter_map(parse_combo).collect(),
                None => defaults.iter().filter_map(|text| parse_combo(text)).collect(),
            };
            table.push((action, combos));
        }
        *guard = (std::time::Instant::now(), table);
    }
    guard.1.clone()
}

fn shortcut_action(modifiers: ModifiersState, keysym: Keysym, keycode: u32) -> Option<KeyAction> {
    match_capture_shortcut(modifiers, keysym, keycode).map(KeyAction::Capture)
}

fn match_capture_shortcut(modifiers: ModifiersState, keysym: Keysym, keycode: u32) -> Option<&'static str> {
    let pressed = if matches!(keycode, 99 | 107 | 210 | 218) || matches!(keysym.raw(), xkb::KEY_Print | xkb::KEY_Sys_Req) {
        xkb::KEY_Print
    } else {
        normalize_key(keysym.raw())
    };
    capture_combos().into_iter().find_map(|(action, combos)| combos.iter().any(|combo|
        combo.key == pressed && combo.ctrl == modifiers.ctrl && combo.alt == modifiers.alt
            && combo.shift == modifiers.shift && combo.logo == modifiers.logo).then_some(action))
}

// Device bindings are read at key press so profile activation also works
// without rebuilding the seat's shared XKB keymap.
fn configured_device_action(device: &str, modifiers: ModifiersState, symbol: u32) -> Option<KeyAction> {
    let root = std::env::var_os("XDG_CONFIG_HOME").map(std::path::PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|home| std::path::PathBuf::from(home).join(".config")))?;
    let text = std::fs::read_to_string(root.join("voltrix/device-keymap.tsv")).ok()?;
    let pressed = normalize_key(symbol);
    let mut shift_screenshot_fallback: Option<KeyAction> = None;
    for line in text.lines() {
        let fields = line.split('\t').collect::<Vec<_>>();
        if fields.len() != 3 || fields[0] != device { continue; }
        let Some(combo) = parse_combo(fields[1]) else { continue; };
        if combo.key != pressed { continue; }
        let exact = combo.ctrl == modifiers.ctrl && combo.alt == modifiers.alt
            && combo.shift == modifiers.shift && combo.logo == modifiers.logo;
        if exact {
            return match fields[2] {
                "screenshot" => Some(KeyAction::Capture("screenshot")),
                "screenshot-menu" | "screenshot-region" => Some(KeyAction::Capture("screenshot-menu")),
                "screenrecord" => Some(KeyAction::Capture("screenrecord")),
                "screenrecord-menu" => Some(KeyAction::Capture("screenrecord-menu")),
                "recent-apps" => Some(KeyAction::ToggleRecentApps),
                "calculator" => Some(KeyAction::Run("qalculate-gtk".into())),
                "mute" => Some(KeyAction::Hardware("mute")),
                "mic-mute" => Some(KeyAction::Hardware("mic-mute")),
                "volume-down" => Some(KeyAction::Hardware("volume-down")),
                "volume-up" => Some(KeyAction::Hardware("volume-up")),
                "brightness-down" => Some(KeyAction::Hardware("brightness-down")),
                "brightness-up" => Some(KeyAction::Hardware("brightness-up")),
                "play-pause" => Some(KeyAction::Hardware("play-pause")),
                "pause" => Some(KeyAction::Hardware("pause")),
                "stop" => Some(KeyAction::Hardware("stop")),
                "previous" => Some(KeyAction::Hardware("previous")),
                "next" => Some(KeyAction::Hardware("next")),
                _ => None,
            };
        }
        // Mirror PrtSc / Shift+PrtSc: any unmodified device key bound to `screenshot`
        // opens `screenshot-menu` when pressed with Shift alone.
        if modifiers.shift && !modifiers.ctrl && !modifiers.alt && !modifiers.logo
            && !combo.ctrl && !combo.alt && !combo.shift && !combo.logo
            && fields[2] == "screenshot"
        {
            shift_screenshot_fallback = Some(KeyAction::Capture("screenshot-menu"));
        }
    }
    shift_screenshot_fallback
}

fn hardware_key_action(key: u32) -> Option<&'static str> {
    let reported = match key {
        xkb::KEY_XF86AudioMute => Some("mute"),
        xkb::KEY_XF86AudioLowerVolume => Some("volume-down"),
        xkb::KEY_XF86AudioRaiseVolume => Some("volume-up"),
        xkb::KEY_XF86AudioMicMute => Some("mic-mute"),
        xkb::KEY_XF86MonBrightnessDown => Some("brightness-down"),
        xkb::KEY_XF86MonBrightnessUp => Some("brightness-up"),
        xkb::KEY_XF86KbdBrightnessDown => Some("keyboard-down"),
        xkb::KEY_XF86KbdBrightnessUp => Some("keyboard-up"),
        xkb::KEY_XF86AudioPlay => Some("play-pause"),
        xkb::KEY_XF86AudioPause => Some("pause"),
        xkb::KEY_XF86AudioStop => Some("stop"),
        xkb::KEY_XF86AudioPrev => Some("previous"),
        xkb::KEY_XF86AudioNext => Some("next"),
        _ => None,
    };
    reported
}

fn is_legion_82ya() -> bool {
    static LAPTOP_PROFILE: std::sync::OnceLock<bool> = std::sync::OnceLock::new();
    *LAPTOP_PROFILE.get_or_init(|| {
        let vendor = std::fs::read_to_string("/sys/class/dmi/id/sys_vendor").unwrap_or_default();
        let model = std::fs::read_to_string("/sys/class/dmi/id/product_name").unwrap_or_default();
        vendor.trim().eq_ignore_ascii_case("LENOVO") && model.trim() == "82YA"
    })
}

fn hardware_key_action_for_keycode(keycode: u32, keysym: u32) -> Option<&'static str> {
    // Accept raw evdev codes and XKB's evdev+8 form. Some laptop firmware
    // reports SysRq/Print with an unrelated keysym (often `s`).
    let _ = keycode;   // Print / SysRq are capture shortcuts now (see match_capture_shortcut)
    hardware_key_action(keysym)
}

fn hardcoded_f12_prtsc(modifiers: ModifiersState, keysym: Keysym, keycode: u32) -> Option<KeyAction> {
    // Hardcoded on every keyboard: F12 -> PrtSc (instant screenshot), Shift+F12 -> Shift+PrtSc (region/menu screenshot).
    // Linux evdev KEY_F12 (88) maps to XKB keycode 96.
    let is_f12 = keysym.raw() == xkb::KEY_F12 || keycode == 96;
    if !is_f12 || modifiers.ctrl || modifiers.alt || modifiers.logo {
        return None;
    }
    Some(KeyAction::Capture(if modifiers.shift { "screenshot-menu" } else { "screenshot" }))
}

fn process_keyboard_shortcut(modifiers: ModifiersState, keysym: Keysym, keycode: u32, screenshot_pending: bool, physical_shift_held: bool) -> Option<KeyAction> {
    if let Some(action) = hardcoded_f12_prtsc(modifiers, keysym, keycode) {
        return Some(action);
    }
    if modifiers.alt
        && modifiers.shift
        && !modifiers.ctrl
        && !modifiers.logo
        && has_legion_custom_and_max_fan()
    {
        if matches!(keysym.raw(), xkb::KEY_f | xkb::KEY_F) {
            return Some(KeyAction::ToggleLegionMaxFan);
        }
        if let Some(tier) = match keysym.raw() {
            xkb::KEY_1 | xkb::KEY_exclam => Some(1),
            xkb::KEY_2 | xkb::KEY_at => Some(2),
            xkb::KEY_3 | xkb::KEY_numbersign => Some(3),
            xkb::KEY_4 | xkb::KEY_dollar => Some(4),
            _ => None,
        } {
            return Some(KeyAction::SetLegionFanTier(tier));
        }
    }
    if screenshot_pending && keysym.raw() == xkb::KEY_Escape {
        return Some(KeyAction::CancelScreenshot);
    }
    if is_reserved_show_desktop_shortcut(modifiers, keysym) {
        return Some(KeyAction::ToggleShowDesktop);
    }
    if modifiers.logo && !modifiers.ctrl && !modifiers.alt && !modifiers.shift && keysym.raw() == xkb::KEY_Tab {
        return Some(KeyAction::ToggleRecentApps);
    }
    if modifiers.ctrl && modifiers.alt && !modifiers.logo {
        const SHIFTED: [u32; 9] = [xkb::KEY_exclam, xkb::KEY_at, xkb::KEY_numbersign, xkb::KEY_dollar, xkb::KEY_percent,
            xkb::KEY_asciicircum, xkb::KEY_ampersand, xkb::KEY_asterisk, xkb::KEY_parenleft];
        let raw = keysym.raw();
        let digit = if (xkb::KEY_1..=xkb::KEY_9).contains(&raw) { Some((raw - xkb::KEY_1) as usize) }
            else { SHIFTED.iter().position(|k| *k == raw) };
        if let Some(n) = digit {
            return Some(if modifiers.shift { KeyAction::WorkspaceMove(n) } else { KeyAction::WorkspaceSwitch(n) });
        }
        if raw == xkb::KEY_Right { return Some(KeyAction::WorkspaceStep(1)); }
        if raw == xkb::KEY_Left { return Some(KeyAction::WorkspaceStep(-1)); }
    }
    if modifiers.logo && !modifiers.ctrl && !modifiers.alt
        && matches!(keysym.raw(), xkb::KEY_f | xkb::KEY_F)
    {
        return Some(if modifiers.shift { KeyAction::ToggleWindowFullscreen } else { KeyAction::ToggleWindowMaximize });
    }
    // Super+A opens the advanced app drawer. Like other Super combinations it marks the Super key as used, so releasing
    // Super on its own still toggles the ordinary drawer only when nothing else was pressed.
    if modifiers.logo
        && !modifiers.ctrl
        && !modifiers.alt
        && !modifiers.shift
        && matches!(keysym.raw(), xkb::KEY_a | xkb::KEY_A)
    {
        return Some(KeyAction::AdvancedDrawer);
    }
    // On the Legion Slim 5 16IRH8, bare PrtSc is emitted by firmware as
    // Super+Shift+S; Fn+PrtSc emits KEY_SYSRQ. The bare key must remain an
    // immediate full screenshot; Shift+Fn+PrtSc selects a region.
    if is_legion_82ya()
        && modifiers.logo
        && modifiers.shift
        && !modifiers.ctrl
        && !modifiers.alt
        && matches!(keysym.raw(), xkb::KEY_s | xkb::KEY_S)
    {
        return Some(KeyAction::Capture(if physical_shift_held { "screenshot-menu" } else { "screenshot" }));
    }
    if let Some(action) = shortcut_action(modifiers, keysym, keycode) {
        return Some(action);
    }
    if !modifiers.ctrl && !modifiers.alt && !modifiers.logo && !modifiers.shift {
        if let Some(action) = hardware_key_action_for_keycode(keycode, keysym.raw()) {
            return Some(KeyAction::Hardware(action));
        }
    }
    let is_q = matches!(keysym.raw(), xkb::KEY_q | xkb::KEY_Q);
    if modifiers.logo && !modifiers.shift && matches!(keysym.raw(), xkb::KEY_m | xkb::KEY_M) {
        Some(KeyAction::ToggleSessionManager)
    } else if modifiers.logo && matches!(keysym.raw(), xkb::KEY_l | xkb::KEY_L) {
        Some(KeyAction::Lock)
    } else if modifiers.ctrl && modifiers.shift && is_q {
        Some(KeyAction::CloseFocusedWindow)
    } else if modifiers.ctrl && is_q {
        Some(KeyAction::None)
    } else if modifiers.logo && keysym == Keysym::q
    {
        // logo + q = quit
        Some(KeyAction::Quit)
    } else if (xkb::KEY_XF86Switch_VT_1..=xkb::KEY_XF86Switch_VT_12).contains(&keysym.raw()) {
        // VTSwitch
        Some(KeyAction::VtSwitch(
            (keysym.raw() - xkb::KEY_XF86Switch_VT_1 + 1) as i32,
        ))
    } else if modifiers.logo && keysym == Keysym::Return {
        // run XCU Terminal (falls back to kitty when not installed)
        Some(KeyAction::Run("voltrix-terminal".into()))
    } else if modifiers.logo && (xkb::KEY_1..=xkb::KEY_9).contains(&keysym.raw()) {
        Some(KeyAction::Screen((keysym.raw() - xkb::KEY_1) as usize))
    } else if modifiers.logo && modifiers.shift && keysym == Keysym::M {
        Some(KeyAction::ScaleDown)
    } else if modifiers.logo && modifiers.shift && keysym == Keysym::P {
        Some(KeyAction::ScaleUp)
    } else if modifiers.logo && modifiers.shift && keysym == Keysym::W {
        Some(KeyAction::TogglePreview)
    } else if modifiers.logo && modifiers.shift && keysym == Keysym::R {
        Some(KeyAction::RotateOutput)
    } else if modifiers.logo && modifiers.shift && keysym == Keysym::T {
        Some(KeyAction::ToggleTint)
    } else if modifiers.logo && modifiers.shift && keysym == Keysym::D {
        Some(KeyAction::ToggleDecorations)
    } else {
        None
    }
}

fn paused_shortcut(modifiers: ModifiersState, keysym: Keysym, keycode: u32, screenshot_pending: bool, physical_shift_held: bool) -> Option<KeyAction> {
    let raw = keysym.raw();
    if is_reserved_show_desktop_shortcut(modifiers, keysym) {
        return Some(KeyAction::ToggleShowDesktop);
    }
    if raw == xkb::KEY_Escape {
        return Some(if screenshot_pending { KeyAction::CancelScreenshot } else { KeyAction::TogglePause });
    }
    if let Some(action) = hardcoded_f12_prtsc(modifiers, keysym, keycode) {
        return Some(action);
    }
    if let Some(action) = shortcut_action(modifiers, keysym, keycode) {
        return Some(action);
    }
    if modifiers.logo && matches!(raw, xkb::KEY_l | xkb::KEY_L) { return Some(KeyAction::Lock); }
    if modifiers.logo && matches!(raw, xkb::KEY_m | xkb::KEY_M) { return Some(KeyAction::ToggleSessionManager); }
    if is_legion_82ya() && modifiers.logo && modifiers.shift && matches!(raw, xkb::KEY_s | xkb::KEY_S) {
        return Some(KeyAction::Capture(if physical_shift_held { "screenshot-menu" } else { "screenshot" }));
    }
    if modifiers.alt
        && modifiers.shift
        && !modifiers.ctrl
        && !modifiers.logo
        && has_legion_custom_and_max_fan()
    {
        if matches!(raw, xkb::KEY_f | xkb::KEY_F) {
            return Some(KeyAction::ToggleLegionMaxFan);
        }
        if let Some(tier) = match raw {
            xkb::KEY_1 | xkb::KEY_exclam => Some(1),
            xkb::KEY_2 | xkb::KEY_at => Some(2),
            xkb::KEY_3 | xkb::KEY_numbersign => Some(3),
            xkb::KEY_4 | xkb::KEY_dollar => Some(4),
            _ => None,
        } {
            return Some(KeyAction::SetLegionFanTier(tier));
        }
    }
    None
}

fn has_legion_custom_and_max_fan() -> bool {
    let has_max = std::path::Path::new("/sys/devices/platform/legion/fan_fullspeed").exists()
        || std::path::Path::new("/sys/devices/platform/legion/fan_maxspeed").exists()
        || std::path::Path::new("/sys/bus/platform/drivers/ideapad_acpi/VPC2004:00/fan_mode").exists();
    if !has_max {
        return false;
    }
    let direct = std::path::Path::new("/sys/devices/platform/legion/hwmon");
    if let Ok(entries) = std::fs::read_dir(direct) {
        for entry in entries.flatten() {
            if entry.path().join("pwm1_auto_point1_pwm").exists() {
                return true;
            }
        }
    }
    if let Ok(entries) = std::fs::read_dir("/sys/class/hwmon") {
        for entry in entries.flatten() {
            if entry.path().join("pwm1_auto_point1_pwm").exists() {
                return true;
            }
        }
    }
    false
}

fn set_legion_fan_tier(tier: u8) {
    use std::sync::atomic::Ordering;
    // Pressing the active tier again turns it off, like Alt+Shift+F: default curve and the previous power mode.
    let turning_off = FAN_TIER.load(Ordering::Relaxed) == tier;
    if turning_off {
        FAN_TIER.store(0, Ordering::Relaxed);
        let _ = std::process::Command::new("notify-send")
            .args(["-a", "Voltrix Legion", "-t", "2000", "Legion Fan Control", "Fan Speed: Auto"])
            .spawn();
        std::thread::spawn(|| {
            let write = |path: &std::path::Path, val: &str| {
                if path.exists() && std::fs::write(path, val).is_err() { sudo_tee(path, val); }
            };
            if let Some(dir) = legion_fan_hwmon() {
                for i in 1..=10u32 {
                    let val = format!("{}\n", (i * 25).clamp(30, 255));
                    write(&dir.join(format!("pwm1_auto_point{i}_pwm")), &val);
                    write(&dir.join(format!("pwm2_auto_point{i}_pwm")), &val);
                }
            }
            if !MAX_FAN_ON.load(Ordering::Relaxed) { restore_previous_profile(&write); }
        });
        return;
    }
    FAN_TIER.store(tier, Ordering::Relaxed);
    MAX_FAN_ON.store(false, Ordering::Relaxed);

    let (pwm_target, label) = match tier {
        1 => (51u32, "Fan Speed: 15% - 25% (Quiet)"),
        2 => (102u32, "Fan Speed: 35% - 45% (Balanced)"),
        3 => (153u32, "Fan Speed: 50% - 65% (High)"),
        4 => (210u32, "Fan Speed: 75% - 90% (Performance)"),
        _ => return,
    };

    let _ = std::process::Command::new("notify-send")
        .args(["-a", "Voltrix Legion", "-t", "2000", "Legion Fan Control", label])
        .spawn();

    std::thread::spawn(move || {
        const LEGION_BASE: &str = "/sys/devices/platform/legion";
        const IDEAPAD_PATH: &str = "/sys/bus/platform/drivers/ideapad_acpi/VPC2004:00/fan_mode";

        let write_sysfs = |path: &std::path::Path, val: &str| {
            if !path.exists() {
                return;
            }
            if std::fs::write(path, val).is_err() {
                if let Ok(mut child) = std::process::Command::new("sudo")
                    .args(["-n", "tee", &path.to_string_lossy()])
                    .stdin(std::process::Stdio::piped())
                    .stdout(std::process::Stdio::null())
                    .stderr(std::process::Stdio::null())
                    .spawn()
                {
                    if let Some(mut stdin) = child.stdin.take() {
                        use std::io::Write;
                        let _ = stdin.write_all(val.as_bytes());
                    }
                    let _ = child.wait();
                }
            }
        };

        let find_hwmon = || -> Option<std::path::PathBuf> {
            let direct = std::path::Path::new(LEGION_BASE).join("hwmon");
            if let Ok(entries) = std::fs::read_dir(&direct) {
                for entry in entries.flatten() {
                    if entry.path().join("pwm1_auto_point1_pwm").exists() {
                        return Some(entry.path());
                    }
                }
            }
            if let Ok(entries) = std::fs::read_dir("/sys/class/hwmon") {
                for entry in entries.flatten() {
                    if entry.path().join("pwm1_auto_point1_pwm").exists() {
                        return Some(entry.path());
                    }
                }
            }
            None
        };

        let val = format!("{pwm_target}\n");
        let write_pwm = |hwmon: &std::path::Path| {
            for i in 1..=10u32 {
                write_sysfs(&hwmon.join(format!("pwm1_auto_point{i}_pwm")), &val);
                write_sysfs(&hwmon.join(format!("pwm2_auto_point{i}_pwm")), &val);
            }
        };

        // The EC only follows the fan curve in the Custom power mode (it ignores it in Balanced etc.).
        enter_custom_profile(&write_sysfs);
        std::thread::sleep(std::time::Duration::from_millis(300));

        let hwmon = find_hwmon();
        write_sysfs(&std::path::Path::new(LEGION_BASE).join("fan_maxspeed"), "0\n");
        write_sysfs(&std::path::Path::new(LEGION_BASE).join("fan_fullspeed"), "0\n");
        if let Some(ref dir) = hwmon {
            write_pwm(dir);
            std::thread::sleep(std::time::Duration::from_millis(150));
            write_pwm(dir);
        }
        write_sysfs(std::path::Path::new(IDEAPAD_PATH), "0\n");

        std::thread::sleep(std::time::Duration::from_millis(250));
        for attr in [
            "cpu_shortterm_powerlimit",
            "cpu_longterm_powerlimit",
            "cpu_peak_powerlimit",
            "gpu_ctgp_powerlimit",
            "gpu_ppab_powerlimit",
            "gpu_temperature_limit",
        ] {
            let p = std::path::Path::new(LEGION_BASE).join(attr);
            if let Ok(cur) = std::fs::read_to_string(&p) {
                write_sysfs(&p, cur.trim());
            }
        }
        write_sysfs(&std::path::Path::new(LEGION_BASE).join("lockfancontroller"), "0\n");
        if let Some(ref dir) = hwmon {
            write_pwm(dir);
        }
        write_sysfs(std::path::Path::new(IDEAPAD_PATH), "0\n");
    });
}

/// True when a mains or USB-C adapter reports online, or when no adapter is exposed at all (desktops).
fn on_ac_power() -> bool {
    let Ok(entries) = std::fs::read_dir("/sys/class/power_supply") else { return true; };
    let mut saw_mains = false;
    for entry in entries.flatten() {
        let path = entry.path();
        if std::fs::read_to_string(path.join("type")).map(|t| matches!(t.trim(), "Mains" | "USB")).unwrap_or(false) {
            saw_mains = true;
            if std::fs::read_to_string(path.join("online")).map(|v| v.trim() == "1").unwrap_or(false) {
                return true;
            }
        }
    }
    !saw_mains
}

/// Alt+Shift+F state; shared with the fan tiers so the two never fight over the power mode.
static MAX_FAN_ON: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
/// Active Alt+Shift+1-4 tier, 0 when none.
static FAN_TIER: std::sync::atomic::AtomicU8 = std::sync::atomic::AtomicU8::new(0);
/// The power mode in use before a fan shortcut switched to Custom; restored when the last one turns off.
static FAN_PREVIOUS_PROFILE: std::sync::Mutex<Option<String>> = std::sync::Mutex::new(None);
const PLATFORM_PROFILE: &str = "/sys/class/platform-profile/platform-profile-0/profile";

/// Switches to Custom (the EC only follows full speed and the fan curve there), remembering the mode to go back to.
fn enter_custom_profile(write_sysfs: &dyn Fn(&std::path::Path, &str)) {
    let profile = std::path::Path::new(PLATFORM_PROFILE);
    let Ok(current) = std::fs::read_to_string(profile) else { return };
    let current = current.trim().to_string();
    if current == "custom" { return; }
    if let Ok(mut previous) = FAN_PREVIOUS_PROFILE.lock() {
        previous.get_or_insert(current);
    }
    write_sysfs(profile, "custom\n");
}

fn restore_previous_profile(write_sysfs: &dyn Fn(&std::path::Path, &str)) {
    if let Some(previous) = FAN_PREVIOUS_PROFILE.lock().ok().and_then(|mut p| p.take()) {
        write_sysfs(std::path::Path::new(PLATFORM_PROFILE), &format!("{previous}\n"));
    }
}

fn toggle_legion_max_fan() {
    use std::sync::atomic::Ordering;

    let next_on = !MAX_FAN_ON.load(Ordering::Relaxed);
    // The Legion EC keeps the fans down on battery whatever full speed or the fan curve
    // say (tested on the Legion Slim 5 16IRH8), so say so instead of silently doing nothing.
    if next_on && !on_ac_power() {
        let _ = std::process::Command::new("notify-send")
            .args(["-a", "Voltrix Legion", "-t", "3000", "Legion Fan Control", "Full fan speed needs the charger"])
            .spawn();
        return;
    }
    MAX_FAN_ON.store(next_on, Ordering::Relaxed);
    if next_on { FAN_TIER.store(0, Ordering::Relaxed); }

    let label = if next_on {
        "Maximum Fan Speed: ON"
    } else {
        "Maximum Fan Speed: OFF"
    };
    let _ = std::process::Command::new("notify-send")
        .args(["-a", "Voltrix Legion", "-t", "2000", "Legion Fan Control", label])
        .spawn();

    // Run the exact Legion Slim 5 EC sequence off the compositor thread:
    // Pass 1: fan_maxspeed/fan_fullspeed -> PWM 0..255 points (double-commit) -> ideapad_acpi/fan_mode (2/0)
    // Sleep 250ms -> Pass 2: Full EC power-limit + PWM + ideapad_acpi/fan_mode commit (exact LWT sequence).
    std::thread::spawn(move || {
        const LEGION_BASE: &str = "/sys/devices/platform/legion";
        const IDEAPAD_PATH: &str = "/sys/bus/platform/drivers/ideapad_acpi/VPC2004:00/fan_mode";

        let write_sysfs = |path: &std::path::Path, val: &str| {
            if !path.exists() {
                return;
            }
            if std::fs::write(path, val).is_err() {
                if let Ok(mut child) = std::process::Command::new("sudo")
                    .args(["-n", "tee", &path.to_string_lossy()])
                    .stdin(std::process::Stdio::piped())
                    .stdout(std::process::Stdio::null())
                    .stderr(std::process::Stdio::null())
                    .spawn()
                {
                    if let Some(mut stdin) = child.stdin.take() {
                        use std::io::Write;
                        let _ = stdin.write_all(val.as_bytes());
                    }
                    let _ = child.wait();
                }
            }
        };

        let find_hwmon = || -> Option<std::path::PathBuf> {
            let direct = std::path::Path::new(LEGION_BASE).join("hwmon");
            if let Ok(entries) = std::fs::read_dir(&direct) {
                for entry in entries.flatten() {
                    if entry.path().join("pwm1_auto_point1_pwm").exists() {
                        return Some(entry.path());
                    }
                }
            }
            if let Ok(entries) = std::fs::read_dir("/sys/class/hwmon") {
                for entry in entries.flatten() {
                    if entry.path().join("pwm1_auto_point1_pwm").exists() {
                        return Some(entry.path());
                    }
                }
            }
            None
        };

        let write_pwm = |hwmon: &std::path::Path| {
            for i in 1..=10u32 {
                let pwm = if next_on { 255 } else { (i * 25).clamp(30, 255) };
                let val = format!("{pwm}\n");
                write_sysfs(&hwmon.join(format!("pwm1_auto_point{i}_pwm")), &val);
                write_sysfs(&hwmon.join(format!("pwm2_auto_point{i}_pwm")), &val);
            }
        };

        let flag = if next_on { "1\n" } else { "0\n" };
        let fan_mode = if next_on { "2\n" } else { "0\n" };
        let hwmon = find_hwmon();

        if next_on {
            enter_custom_profile(&write_sysfs);
        }

        // Pass 1 (matches LWT SetMaxFanSpeedAsync)
        write_sysfs(&std::path::Path::new(LEGION_BASE).join("fan_maxspeed"), flag);
        write_sysfs(&std::path::Path::new(LEGION_BASE).join("fan_fullspeed"), flag);
        if let Some(ref dir) = hwmon {
            write_pwm(dir);
            std::thread::sleep(std::time::Duration::from_millis(150));
            write_pwm(dir);
        }
        write_sysfs(std::path::Path::new(IDEAPAD_PATH), fan_mode);

        // Wait 250ms -> Pass 2 (matches LWT SetCustomPowerLimitsAsync)
        std::thread::sleep(std::time::Duration::from_millis(250));
        for attr in [
            "cpu_shortterm_powerlimit",
            "cpu_longterm_powerlimit",
            "cpu_peak_powerlimit",
            "gpu_ctgp_powerlimit",
            "gpu_ppab_powerlimit",
            "gpu_temperature_limit",
        ] {
            let p = std::path::Path::new(LEGION_BASE).join(attr);
            if let Ok(cur) = std::fs::read_to_string(&p) {
                write_sysfs(&p, cur.trim());
            }
        }
        write_sysfs(&std::path::Path::new(LEGION_BASE).join("fan_maxspeed"), flag);
        write_sysfs(&std::path::Path::new(LEGION_BASE).join("fan_fullspeed"), flag);
        write_sysfs(&std::path::Path::new(LEGION_BASE).join("lockfancontroller"), "0\n");
        if let Some(ref dir) = hwmon {
            write_pwm(dir);
        }
        write_sysfs(std::path::Path::new(IDEAPAD_PATH), fan_mode);

        if !next_on {
            restore_previous_profile(&write_sysfs);
        }
    });
}

fn is_reserved_super_shortcut(modifiers: ModifiersState, keysym: Keysym) -> bool {
    modifiers.logo
        && !modifiers.ctrl
        && !modifiers.alt
        && ((!modifiers.shift && matches!(keysym.raw(), xkb::KEY_l | xkb::KEY_L | xkb::KEY_m | xkb::KEY_M | xkb::KEY_Tab))
            || matches!(keysym.raw(), xkb::KEY_f | xkb::KEY_F))
}

fn is_reserved_show_desktop_shortcut(modifiers: ModifiersState, keysym: Keysym) -> bool {
    modifiers.logo
        && !modifiers.ctrl
        && !modifiers.alt
        && !modifiers.shift
        && keysym.raw() == xkb::KEY_Escape
}

impl<BackendData: Backend> VirtualKeyboardHandler for AnvilState<BackendData> {
    fn process_virtual_keyboard_event(&mut self, event: InputEvent<VirtualKeyboardBackend>) {
        let keyboard = self.seat.get_keyboard().unwrap();

        match event {
            // The device's keycodes only mean anything under its own keymap, so
            // activate it before processing events. Anvil never switches back;
            // a real compositor should track which device the seat keymap came
            // from and restore its configured one when a physical key arrives.
            InputEvent::DeviceAdded { device }
            | InputEvent::Special(VirtualKeyboardSpecialEvent::KeymapChanged { device }) => {
                let Some(keymap) = device.keymap() else {
                    return;
                };
                if let Err(err) = keyboard.set_keymap_from_keymap_file(self, keymap) {
                    warn!(?err, "Failed to apply virtual keyboard keymap");
                }
            }
            InputEvent::Keyboard { event } => {
                match self.keyboard_key_to_action::<VirtualKeyboardBackend>(event) {
                    action @ (KeyAction::None
                    | KeyAction::Lock
                    | KeyAction::ToggleLegionMaxFan
                    | KeyAction::SetLegionFanTier(_)
                    | KeyAction::ToggleSessionManager
                    | KeyAction::Quit
                    | KeyAction::ToggleLauncher
                    | KeyAction::AdvancedDrawer
                    | KeyAction::ToggleRecentApps
                    | KeyAction::AltTabStep(_)
                    | KeyAction::AltTabCommit
                    | KeyAction::AltTabCancel
                    | KeyAction::WorkspaceSwitch(_)
                    | KeyAction::WorkspaceMove(_)
                    | KeyAction::WorkspaceStep(_)
                    | KeyAction::ToggleShowDesktop
                    | KeyAction::Hardware(_)
                    | KeyAction::CancelScreenshot
                    | KeyAction::TogglePause
                    | KeyAction::Run(_)
                    | KeyAction::TogglePreview
                    | KeyAction::ToggleDecorations) => self.process_common_key_action(action),
                    // VT switching and output changes are out-of-scope for virtual keyboards.
                    action => debug!(?action, "ignoring key action from a virtual keyboard"),
                }
            }
            InputEvent::Special(VirtualKeyboardSpecialEvent::Modifiers {
                mods_depressed,
                mods_latched,
                mods_locked,
                group,
                ..
            }) => {
                keyboard.with_xkb_state(self, |mut context| {
                    context.set_modifier_mask(mods_depressed, mods_latched, mods_locked, group)
                });
            }
            _ => (),
        }
    }
}

#[cfg(test)]
mod capture_shortcut_tests {
    use super::*;

    #[test]
    fn combos_parse_modifiers_and_keys() {
        let combo = parse_combo("Ctrl+Super+Shift+R").unwrap();
        assert!(combo.ctrl && combo.logo && combo.shift && !combo.alt);
        assert_eq!(combo.key, normalize_key(xkb::KEY_r));
        assert_eq!(parse_combo("PrtSc").unwrap().key, xkb::KEY_Print);
        assert_eq!(parse_combo("Shift+Print").unwrap().shift, true);
        let plain = ModifiersState::default();
        assert!(matches!(hardcoded_f12_prtsc(plain, Keysym::new(xkb::KEY_F12), 96), Some(KeyAction::Capture("screenshot"))));
        let shifted = ModifiersState { shift: true, ..ModifiersState::default() };
        assert!(matches!(hardcoded_f12_prtsc(shifted, Keysym::new(xkb::KEY_F12), 96), Some(KeyAction::Capture("screenshot-menu"))));
        let ctrled = ModifiersState { ctrl: true, ..ModifiersState::default() };
        assert!(hardcoded_f12_prtsc(ctrled, Keysym::new(xkb::KEY_F12), 96).is_none());
        assert!(parse_combo("Hyper+R").is_none());
        assert!(parse_combo("").is_none());
    }

    #[test]
    fn default_table_has_no_duplicate_combos() {
        let mut seen = Vec::new();
        for (_, defaults) in CAPTURE_ACTIONS {
            for text in defaults {
                let combo = parse_combo(text).expect("default combo parses");
                assert!(!seen.contains(&combo), "duplicate default {text}");
                seen.push(combo);
            }
        }
    }
}

#[cfg(test)]
mod lock_shortcut_tests {
    use super::*;

    #[test]
    fn only_super_l_locks_ctrl_l_reaches_the_app() {
        let press = |modifiers| process_keyboard_shortcut(modifiers, Keysym::l, 46, false, false);
        assert!(press(ModifiersState { ctrl: true, ..Default::default() }).is_none());
        assert!(process_keyboard_shortcut(ModifiersState { ctrl: true, ..Default::default() }, Keysym::m, 50, false, false).is_none());
        assert!(matches!(press(ModifiersState { logo: true, ..Default::default() }), Some(KeyAction::Lock)));
    }
}

fn sudo_tee(path: &std::path::Path, val: &str) {
    if let Ok(mut child) = std::process::Command::new("sudo")
        .args(["-n", "tee", &path.to_string_lossy()])
        .stdin(std::process::Stdio::piped())
        .stdout(std::process::Stdio::null())
        .stderr(std::process::Stdio::null())
        .spawn()
    {
        if let Some(mut stdin) = child.stdin.take() {
            use std::io::Write;
            let _ = stdin.write_all(val.as_bytes());
        }
        let _ = child.wait();
    }
}

fn legion_fan_hwmon() -> Option<std::path::PathBuf> {
    ["/sys/devices/platform/legion/hwmon", "/sys/class/hwmon"].iter().find_map(|dir| {
        std::fs::read_dir(dir).ok()?.flatten().map(|e| e.path()).find(|p| p.join("pwm1_auto_point1_pwm").exists())
    })
}
