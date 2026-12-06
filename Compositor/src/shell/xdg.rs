use std::cell::RefCell;

use smithay::{
    desktop::{
        PopupKeyboardGrab, PopupKind, PopupPointerGrab, PopupUngrabStrategy, Space, Window,
        WindowSurfaceType, find_popup_root_surface, get_popup_toplevel_coords, layer_map_for_output,
        space::SpaceElement,
    },
    input::{Seat, pointer::Focus},
    output::Output,
    reexports::{
        wayland_protocols::xdg::{decoration as xdg_decoration, shell::server::xdg_toplevel},
        wayland_server::{
            Resource,
            protocol::{wl_output, wl_seat, wl_surface::WlSurface},
        },
    },
    utils::{Logical, Point, Serial},
    wayland::{
        compositor::{self, with_states},
        seat::WaylandFocus,
        shell::xdg::{
            Configure, PopupSurface, PositionerState, ToplevelCachedState, ToplevelSurface, XdgShellHandler,
            XdgShellState,
        },
    },
};
use tracing::{trace, warn};

use crate::{
    focus::KeyboardFocusTarget,
    shell::{TouchMoveSurfaceGrab, TouchResizeSurfaceGrab},
    state::{AnvilState, Backend},
};

use super::{
    FullscreenSurface, PointerMoveSurfaceGrab, PointerResizeSurfaceGrab, ResizeData, ResizeEdge, ResizeState,
    SurfaceData, WindowElement, app_window_border::AppWindowBorder, fullscreen_output, maximized_geometry,
    output_for_window, place_new_window,
};

impl<BackendData: Backend> XdgShellHandler for AnvilState<BackendData> {
    fn xdg_shell_state(&mut self) -> &mut XdgShellState {
        &mut self.xdg_shell_state
    }

    fn new_toplevel(&mut self, surface: ToplevelSurface) {
        // Do not send a configure here, the initial configure
        // of a xdg_surface has to be sent during the commit if
        // the surface is not already configured
        let transient_parent = surface.parent();
        let transient_parent_window = transient_parent.as_ref()
            .and_then(|parent| self.window_for_surface(parent));
        let has_transient_parent = transient_parent.is_some();
        let window = WindowElement(Window::new_wayland_window(surface.clone()));
        let is_shell = self.shell_process.as_ref().is_some_and(|process| {
            surface
                .wl_surface()
                .client()
                .and_then(|client| client.get_credentials(&self.display_handle).ok())
                .is_some_and(|credentials| credentials.pid as u32 == process.id())
        });
        let is_lockscreen = self.locked && self.lock_process.as_ref().is_some_and(|process| {
            surface.wl_surface().client()
                .and_then(|client| client.get_credentials(&self.display_handle).ok())
                .is_some_and(|credentials| credentials.pid as u32 == process.id())
        });
        // get_toplevel precedes set_title/set_app_id on Wayland. Defer the
        // shell's background/overlay classification until its metadata arrives.
        window.set_role(if is_shell { super::WindowRole::ShellPending }
            else if is_lockscreen { super::WindowRole::Lockscreen }
            else { super::WindowRole::Application });
        if let Some(parent) = transient_parent_window.as_ref() {
            if let Some(parent_bounds) = self.space.element_bbox(parent) {
                let size = surface.with_pending_state(|state| state.size).unwrap_or(window.geometry().size);
                let mut location = Point::from((
                    parent_bounds.loc.x + (parent_bounds.size.w - size.w) / 2,
                    parent_bounds.loc.y + (parent_bounds.size.h - size.h) / 2,
                ));
                // Leave a subtle 2 px visual offset between an owner and its
                // Avalonia dialog, while keeping it centered over that owner.
                location += Point::from((2, 2));
                self.space.map_element(window.clone(), location, !is_shell && !is_lockscreen);
            } else {
                place_new_window(&mut self.space, self.pointer.current_location(), &window, !is_shell && !is_lockscreen);
            }
        } else {
            place_new_window(&mut self.space, self.pointer.current_location(), &window, !is_shell && !is_lockscreen);
        }
        if !is_shell && !is_lockscreen && !has_transient_parent {
            window.decoration_state().launch_animation_pending = true;
        }

        if is_lockscreen {
            if self.lock_window.is_none() {
                self.lock_window = Some(window.clone());
                self.seat.get_keyboard().unwrap().set_focus(self, Some(window.clone().into()), smithay::utils::SERIAL_COUNTER.next_serial());
            }
        } else if !is_shell && !self.locked {
            // Give a newly launched client keyboard focus as soon as its
            // toplevel is announced. Without this, focus can remain on the
            // fullscreen shell until another key (often Super) is pressed.
            self.space.raise_element(&window, true);
            self.seat.get_keyboard().unwrap().set_focus(
                self,
                Some(window.clone().into()),
                smithay::utils::SERIAL_COUNTER.next_serial(),
            );
            self.raise_shell_overlay();
        }

        compositor::add_post_commit_hook(surface.wl_surface(), |state: &mut Self, _, surface| {
            state.configure_shell_surface(surface);
            handle_toplevel_commit(&mut state.space, surface);
        });
    }

    fn parent_changed(&mut self, surface: ToplevelSurface) {
        let Some(parent_surface) = surface.parent() else { return; };
        let Some(parent) = self.window_for_surface(&parent_surface) else { return; };
        let Some(window) = self.window_for_surface(surface.wl_surface()) else { return; };
        let Some(parent_bounds) = self.space.element_bbox(&parent) else { return; };
        let size = surface.with_pending_state(|state| state.size).unwrap_or(window.geometry().size);
        let location = Point::from((
            parent_bounds.loc.x + (parent_bounds.size.w - size.w) / 2 + 2,
            parent_bounds.loc.y + (parent_bounds.size.h - size.h) / 2 + 2,
        ));
        // Avalonia sends set_parent after get_toplevel. Apply the transient
        // placement then and avoid the launch resize animation that can make
        // modal dialogs unmap during their first configure cycle.
        {
            let mut decoration = window.decoration_state();
            decoration.launch_animation_pending = false;
            decoration.animation = None;
        }
        self.space.map_element(window, location, true);
    }

    fn title_changed(&mut self, surface: ToplevelSurface) {
        self.configure_shell_surface(surface.wl_surface());
    }

    fn toplevel_destroyed(&mut self, surface: ToplevelSurface) {
        let parent_surface = surface.parent();
        let maybe = self.window_for_surface(surface.wl_surface());
        if let Some(elem) = maybe {
            let was_popup = elem.is_popup();
            self.space.unmap_elem(&elem);
            if !was_popup && !self.locked {
                if let Some(keyboard) = self.seat.get_keyboard() {
                    let had_focus = matches!(
                        keyboard.current_focus(),
                        Some(KeyboardFocusTarget::Window(ref focused)) if focused == &elem.0
                    );
                    if had_focus {
                        let fallback = parent_surface
                            .as_ref()
                            .and_then(|parent_wl| self.window_for_surface(parent_wl))
                            .filter(|candidate| smithay::utils::IsAlive::alive(candidate) && candidate.accepts_keyboard_focus())
                            .or_else(|| {
                                self.space
                                    .elements()
                                    .rev()
                                    .find(|candidate| {
                                        smithay::utils::IsAlive::alive(*candidate)
                                            && candidate.role() == crate::shell::WindowRole::Application
                                            && candidate.accepts_keyboard_focus()
                                    })
                                    .cloned()
                            });
                        if let Some(next) = fallback {
                            self.space.raise_element(&next, true);
                            self.raise_shell_overlay();
                            keyboard.set_focus(
                                self,
                                Some(next.into()),
                                smithay::utils::SERIAL_COUNTER.next_serial(),
                            );
                        } else {
                            keyboard.set_focus(self, None, smithay::utils::SERIAL_COUNTER.next_serial());
                        }
                    }
                }
            }
        }
        self.space.refresh();
    }

    fn app_id_changed(&mut self, surface: ToplevelSurface) {
        self.configure_shell_surface(surface.wl_surface());
    }

    fn new_popup(&mut self, surface: PopupSurface, _positioner: PositionerState) {
        // Do not send a configure here, the initial configure
        // of a xdg_surface has to be sent during the commit if
        // the surface is not already configured

        self.unconstrain_popup(&surface);

        if let Err(err) = self.popups.track_popup(PopupKind::from(surface)) {
            warn!("Failed to track popup: {}", err);
        }
    }

    fn reposition_request(&mut self, surface: PopupSurface, positioner: PositionerState, token: u32) {
        surface.with_pending_state(|state| {
            let geometry = positioner.get_geometry();
            state.geometry = geometry;
            state.positioner = positioner;
        });
        self.unconstrain_popup(&surface);
        surface.send_repositioned(token);
    }

    fn move_request(&mut self, surface: ToplevelSurface, seat: wl_seat::WlSeat, serial: Serial) {
        let seat: Seat<AnvilState<BackendData>> = Seat::from_resource(&seat).unwrap();
        self.move_request_xdg(&surface, &seat, serial)
    }

    fn show_window_menu(
        &mut self,
        surface: ToplevelSurface,
        _seat: wl_seat::WlSeat,
        _serial: Serial,
        _location: Point<i32, Logical>,
    ) {
        if let Some(window) = self.window_for_surface(surface.wl_surface()) {
            let location = self.pointer.current_location();
            self.open_window_titlebar_menu(&window, location);
        }
    }

    fn resize_request(
        &mut self,
        surface: ToplevelSurface,
        seat: wl_seat::WlSeat,
        serial: Serial,
        edges: xdg_toplevel::ResizeEdge,
    ) {
        let seat: Seat<AnvilState<BackendData>> = Seat::from_resource(&seat).unwrap();

        if let Some(touch) = seat.get_touch() {
            if touch.has_grab(serial) {
                let start_data = touch.grab_start_data().unwrap();
                tracing::info!(?start_data);

                // If the client disconnects after requesting a move
                // we can just ignore the request
                let Some(window) = self.window_for_surface(surface.wl_surface()) else {
                    tracing::info!("no window");
                    return;
                };

                // If the focus was for a different surface, ignore the request.
                if start_data.focus.is_none()
                    || !start_data
                        .focus
                        .as_ref()
                        .unwrap()
                        .0
                        .same_client_as(&surface.wl_surface().id())
                {
                    tracing::info!("different surface");
                    return;
                }
                // Resize requests are in client-surface dimensions. The
                // WindowElement geometry also includes our server-side titlebar.
                let geometry = SpaceElement::geometry(&window.0);
                let loc = self.space.element_location(&window).unwrap();
                let (initial_window_location, initial_window_size) = (loc, geometry.size);

                with_states(surface.wl_surface(), move |states| {
                    states
                        .data_map
                        .get::<RefCell<SurfaceData>>()
                        .unwrap()
                        .borrow_mut()
                        .resize_state = ResizeState::Resizing(ResizeData {
                        edges: edges.into(),
                        initial_window_location,
                        initial_window_size,
                    });
                });

                let grab = TouchResizeSurfaceGrab {
                    start_data,
                    window,
                    edges: edges.into(),
                    initial_window_location,
                    initial_window_size,
                    last_window_size: initial_window_size,
                };

                touch.set_grab(self, grab, serial);
                return;
            }
        }

        let pointer = seat.get_pointer().unwrap();

        // Check that this surface has a click grab.
        if !pointer.has_grab(serial) {
            return;
        }

        let start_data = pointer.grab_start_data().unwrap();

        let window = self.window_for_surface(surface.wl_surface()).unwrap();

        // If the focus was for a different surface, ignore the request.
        if start_data.focus.is_none()
            || !start_data
                .focus
                .as_ref()
                .unwrap()
                .0
                .same_client_as(&surface.wl_surface().id())
        {
            return;
        }

        // XDG configure sizes must exclude our compositor-drawn titlebar.
        let geometry = SpaceElement::geometry(&window.0);
        let loc = self.space.element_location(&window).unwrap();
        let (initial_window_location, initial_window_size) = (loc, geometry.size);

        with_states(surface.wl_surface(), move |states| {
            states
                .data_map
                .get::<RefCell<SurfaceData>>()
                .unwrap()
                .borrow_mut()
                .resize_state = ResizeState::Resizing(ResizeData {
                edges: edges.into(),
                initial_window_location,
                initial_window_size,
            });
        });

        let grab = PointerResizeSurfaceGrab {
            start_data,
            window,
            edges: edges.into(),
            initial_window_location,
            initial_window_size,
            last_window_size: initial_window_size,
        };

        pointer.set_grab(self, grab, serial, Focus::Clear);
    }

    fn ack_configure(&mut self, surface: WlSurface, configure: Configure) {
        if let Configure::Toplevel(configure) = configure {
            if let Some(serial) = with_states(&surface, |states| {
                if let Some(data) = states.data_map.get::<RefCell<SurfaceData>>() {
                    if let ResizeState::WaitingForFinalAck(_, serial) = data.borrow().resize_state {
                        return Some(serial);
                    }
                }

                None
            }) {
                // When the resize grab is released the surface
                // resize state will be set to WaitingForFinalAck
                // and the client will receive a configure request
                // without the resize state to inform the client
                // resizing has finished. Here we will wait for
                // the client to acknowledge the end of the
                // resizing. To check if the surface was resizing
                // before sending the configure we need to use
                // the current state as the received acknowledge
                // will no longer have the resize state set
                let is_resizing = with_states(&surface, |states| {
                    states
                        .cached_state
                        .get::<ToplevelCachedState>()
                        .current()
                        .last_acked
                        .as_ref()
                        .is_some_and(|c| c.state.states.contains(xdg_toplevel::State::Resizing))
                });

                if configure.serial >= serial && is_resizing {
                    with_states(&surface, |states| {
                        let mut data = states
                            .data_map
                            .get::<RefCell<SurfaceData>>()
                            .unwrap()
                            .borrow_mut();
                        if let ResizeState::WaitingForFinalAck(resize_data, _) = data.resize_state {
                            data.resize_state = ResizeState::WaitingForCommit(resize_data);
                        } else {
                            unreachable!()
                        }
                    });
                }
            }

            let window = self
                .space
                .elements()
                .find(|element| element.wl_surface().as_deref() == Some(&surface))
                .cloned();
            if let Some(window) = window {
                use xdg_decoration::zv1::server::zxdg_toplevel_decoration_v1::Mode;
                let title = window.window_title();
                let is_authentication_surface = is_authentication_title(&title);
                let is_shell = self.shell_process.as_ref().is_some_and(|process| {
                    surface
                        .client()
                        .and_then(|client| client.get_credentials(&self.display_handle).ok())
                        .is_some_and(|credentials| credentials.pid as u32 == process.id())
                });
                let is_voltrix_app = surface
                    .client()
                    .and_then(|client| client.get_credentials(&self.display_handle).ok())
                    .and_then(|cred| std::fs::read_link(format!("/proc/{}/exe", cred.pid)).ok())
                    .is_some_and(|exe| exe.starts_with("/usr/lib/voltrix/"));
                let is_eligible_app = !is_shell
                    && !window.is_shell_surface()
                    && !window.is_lockscreen()
                    && !is_authentication_surface
                    && !configure.state.states.contains(xdg_toplevel::State::Fullscreen);
                let is_ssd = is_eligible_app
                    && configure
                    .state
                    .decoration_mode
                    .map(|mode| mode == Mode::ServerSide)
                    .unwrap_or(false);
                let (app_id, _) = window.window_app_metadata();
                let is_transient = window
                    .0
                    .toplevel()
                    .and_then(|t| t.parent())
                    .is_some();
                let extended = is_eligible_app
                    && !is_transient
                    && !title.starts_with("Close ")
                    && (is_voltrix_app || is_extended_titlebar_app(&app_id, &title));
                if extended {
                    window.set_ssd(false);
                    window.set_extended_titlebar(true);
                } else {
                    window.set_extended_titlebar(false);
                    window.set_ssd(is_ssd);
                }
            }
        }
    }

    fn fullscreen_request(&mut self, surface: ToplevelSurface, mut wl_output: Option<wl_output::WlOutput>) {
        if self.window_for_surface(surface.wl_surface()).is_some_and(|window| window.is_shell_surface() || window.is_lockscreen()) {
            self.configure_shell_surface(surface.wl_surface());
            if surface.is_initial_configure_sent() { surface.send_pending_configure(); }
            return;
        }
        if self.window_for_surface(surface.wl_surface()).as_ref().is_some_and(super::is_game_window) {
            self.maximize_request(surface);
            return;
        }
        // NOTE: This is only one part of the solution. We can set the
        // location and configure size here, but the surface should be rendered fullscreen
        // independently from its buffer size
        let wl_surface = surface.wl_surface();

        if let Some((output, geometry)) = fullscreen_output(wl_surface, wl_output.as_ref(), &mut self.space) {
            let client = match self.display_handle.get_client(wl_surface.id()) {
                Ok(client) => client,
                Err(_) => return,
            };
            for output in output.client_outputs(&client) {
                wl_output = Some(output);
            }
            let Some(window) = self.window_for_surface(wl_surface) else {
                warn!("Received fullscreen request for an unmapped surface");
                surface.with_pending_state(|state| {
                    state.states.set(xdg_toplevel::State::Fullscreen);
                    state.size = Some(geometry.size);
                    state.fullscreen_output = wl_output;
                });
                if surface.is_initial_configure_sent() { surface.send_pending_configure(); }
                return;
            };

            let restore_geometry = self.space.element_bbox(&window).unwrap_or_default();
            if restore_geometry.size.w > 1 && restore_geometry.size.h > 1 {
                {
                    let mut decoration = window.decoration_state();
                    if decoration.fullscreen_restore_geometry.is_none() {
                        decoration.fullscreen_restore_geometry = Some(restore_geometry);
                    }
                }
                window.start_animation(restore_geometry, geometry, false);
            }

            surface.with_pending_state(|state| {
                state.states.set(xdg_toplevel::State::Fullscreen);
                state.size = Some(geometry.size);
                state.fullscreen_output = wl_output;
            });
            output.user_data().insert_if_missing(FullscreenSurface::default);
            let fullscreen = output.user_data().get::<FullscreenSurface>().unwrap();
            let is_shell = self.shell_process.as_ref().is_some_and(|process| {
                wl_surface
                    .client()
                    .and_then(|client| client.get_credentials(&self.display_handle).ok())
                    .is_some_and(|credentials| credentials.pid as u32 == process.id())
            });
            let is_shell_overlay = is_shell && {
                let title = window.window_app_metadata().1;
                title.starts_with("Voltrix Overlay") || title.starts_with("Voltrix VFX")
            };
            let is_lockscreen = self.locked && self.lock_process.as_ref().is_some_and(|process| {
                wl_surface.client()
                    .and_then(|client| client.get_credentials(&self.display_handle).ok())
                    .is_some_and(|credentials| credentials.pid as u32 == process.id())
            });
            if is_shell_overlay {
                self.space.relocate_element(&window, geometry.loc);
                self.space.raise_element(&window, false);
            } else if is_shell {
                self.space.relocate_element(&window, geometry.loc);
                self.space.lower_element(&window);
                if !self.locked {
                    fullscreen.set_shell(window.clone());
                    for other in self.space.outputs() {
                        other.user_data().insert_if_missing(FullscreenSurface::default);
                        other.user_data().get::<FullscreenSurface>().unwrap().set_shell(window.clone());
                    }
                }
            } else if is_lockscreen {
                self.space.relocate_element(&window, geometry.loc);
                fullscreen.set(window.clone());
                self.lock_window = Some(window.clone());
            } else if !self.locked {
                if window.window_title().trim().eq_ignore_ascii_case("Media viewer") {
                    // Telegram's Media viewer is a semi-transparent fullscreen overlay; keep the
                    // desktop composited underneath instead of switching to opaque FullscreenSurface.
                    if fullscreen.get().as_ref() == Some(&window) {
                        fullscreen.clear();
                    }
                    self.space.relocate_element(&window, geometry.loc);
                    self.space.raise_element(&window, true);
                } else {
                    fullscreen.set(window.clone());
                }
            }
            if !is_shell && !is_lockscreen {
                self.backend_data.reset_buffers(&output);
            }
            trace!("Fullscreening: {:?}", window);
        }

        // The protocol demands us to always reply with a configure,
        // regardless of we fulfilled the request or not
        if surface.is_initial_configure_sent() {
            let animated_window = self.window_for_surface(surface.wl_surface())
                .filter(|window| window.decoration_state().animation.is_some());
            if let Some(window) = animated_window {
                // As with minimize, transform the existing buffer throughout
                // the motion; ask the client to resize only at the endpoint.
                window.decoration_state().animation_configure_pending = true;
            } else {
                surface.send_configure();
            }
        } else {
            // Will be sent during initial configure
        }
    }

    fn unfullscreen_request(&mut self, surface: ToplevelSurface) {
        if self.window_for_surface(surface.wl_surface()).is_some_and(|window| window.is_shell_surface()) {
            surface.with_pending_state(|state| state.states.unset(xdg_toplevel::State::Fullscreen));
            if surface.is_initial_configure_sent() { surface.send_pending_configure(); }
            return;
        }
        if self.window_for_surface(surface.wl_surface()).as_ref().is_some_and(super::is_game_window) {
            self.unmaximize_request(surface);
            return;
        }
        let ret = surface.with_pending_state(|state| {
            state.states.unset(xdg_toplevel::State::Fullscreen);
            state.size = None;
            state.fullscreen_output.take()
        });
        if let Some(output) = ret {
            let Some(output) = Output::from_resource(&output) else {
                warn!("Ignoring stale fullscreen output while restoring a window");
                if surface.is_initial_configure_sent() { surface.send_pending_configure(); }
                return;
            };
            let fullscreen_window = self.space.elements().find(|window| {
                window.wl_surface().map(|s| &*s == surface.wl_surface()).unwrap_or(false)
            }).cloned();
            if let Some(window) = fullscreen_window {
                let restore = window.decoration_state().fullscreen_restore_geometry.take();
                if let Some(restore) = restore {
                    let fullscreen_geometry = self.space.output_geometry(&output).unwrap_or(restore);
                    window.start_animation(fullscreen_geometry, restore, false);
                    self.space.relocate_element(&window, restore.loc);
                }
            }
            if let Some(fullscreen) = output.user_data().get::<FullscreenSurface>() {
                trace!("Unfullscreening: {:?}", fullscreen.get());
                if !self.locked { fullscreen.clear(); }
                self.backend_data.reset_buffers(&output);
            }
        }

        // The protocol demands us to always reply with a configure,
        // regardless of we fulfilled the request or not
        if surface.is_initial_configure_sent() {
            let animated_window = self.window_for_surface(surface.wl_surface())
                .filter(|window| window.decoration_state().animation.is_some());
            if let Some(window) = animated_window {
                // As with minimize, transform the existing buffer throughout
                // the motion; ask the client to resize only at the endpoint.
                window.decoration_state().animation_configure_pending = true;
            } else {
                surface.send_configure();
            }
        } else {
            // Will be sent during initial configure
        }
    }

    fn minimize_request(&mut self, surface: ToplevelSurface) {
        if let Some(window) = self.window_for_surface(surface.wl_surface()) {
            self.minimize_window(&window);
        }
    }

    fn maximize_request(&mut self, surface: ToplevelSurface) {
        // NOTE: This should use layer-shell when it is implemented to
        // get the correct maximum size
        let Some(window) = self.window_for_surface(surface.wl_surface()) else {
            warn!("Received maximize request for an unmapped surface");
            surface.with_pending_state(|state| {
                state.states.set(xdg_toplevel::State::Maximized);
                state.size = None;
            });
            if surface.is_initial_configure_sent() { surface.send_pending_configure(); }
            return;
        };
        let Some(output) = output_for_window(&self.space, &window) else {
            warn!("Ignoring maximize geometry because no output is available");
            surface.with_pending_state(|state| {
                state.states.unset(xdg_toplevel::State::Maximized);
                state.size = None;
            });
            if surface.is_initial_configure_sent() { surface.send_pending_configure(); }
            return;
        };
        let Some(output_geometry) = self.space.output_geometry(&output) else {
            warn!("Ignoring maximize geometry for a disconnected output");
            surface.with_pending_state(|state| {
                state.states.unset(xdg_toplevel::State::Maximized);
                state.size = None;
            });
            if surface.is_initial_configure_sent() { surface.send_pending_configure(); }
            return;
        };
        let geometry = maximized_geometry(output_geometry);
        let from_geometry = self.space.element_bbox(&window).unwrap_or(geometry);
        let should_capture_restore = {
            let decoration = window.decoration_state();
            !decoration.is_maximized && decoration.restore_geometry.is_none()
        };
        let restore_geometry = should_capture_restore.then(|| {
            let cur = self.space.element_bbox(&window);
            match cur {
                Some(b) if b.size.w > 1 && b.size.h > 1 && !super::is_maximized_like_size(b.size, geometry) => b,
                _ => super::default_restore_geometry(geometry),
            }
        });
        {
            let mut decoration = window.decoration_state();
            if let Some(restore_geometry) = restore_geometry {
                decoration.restore_geometry = Some(restore_geometry);
            }
            decoration.is_maximized = true;
            decoration.maximized_output = Some(output.name());
        }
        // Keep the compositor-side geometry animation while sending the
        // client's target-size configure immediately. This preserves the
        // visual transition without leaving the client on stale geometry.
        window.start_animation(from_geometry, geometry, false);

        let is_ssd = window.decoration_state().is_ssd;
        surface.with_pending_state(|state| {
            state.states.set(xdg_toplevel::State::Maximized);
            let mut client_size = geometry.size;
            if is_ssd {
                client_size.h = (client_size.h - super::ssd::HEADER_BAR_HEIGHT).max(1);
            }
            state.size = Some(client_size);
        });
        self.space.map_element(window, geometry.loc, true);
        self.backend_data.reset_buffers(&output);

        // Apply maximize synchronously so the client receives one immediate
        // configure for the target size. Deferring it until an animation ends
        // left some clients with stale geometry during repeated maximize
        // requests and could panic while dispatching their next Wayland event.
        if surface.is_initial_configure_sent() { surface.send_configure(); }
    }

    fn unmaximize_request(&mut self, surface: ToplevelSurface) {
        let mut restore_client_size = None;
        let mut output_to_reset = None;
        if let Some(window) = self.window_for_surface(surface.wl_surface()) {
            output_to_reset = output_for_window(&self.space, &window);
            let from_geometry = self.space.element_bbox(&window).unwrap_or_default();
            let restore = {
                let mut decoration = window.decoration_state();
                decoration.is_maximized = false;
                decoration.maximized_output = None;
                decoration.restore_geometry.take()
            };
            if let Some(geometry) = restore {
                let mut client_size = geometry.size;
                if window.decoration_state().is_ssd {
                    client_size.h = (client_size.h - super::ssd::HEADER_BAR_HEIGHT).max(1);
                }
                restore_client_size = Some(client_size);
                window.start_animation(from_geometry, geometry, false);
                self.space.relocate_element(&window, geometry.loc);
            }
        }
        surface.with_pending_state(|state| {
            state.states.unset(xdg_toplevel::State::Maximized);
            state.size = restore_client_size;
        });

        // The protocol demands us to always reply with a configure,
        // regardless of we fulfilled the request or not
        if surface.is_initial_configure_sent() {
            let animated_window = self.window_for_surface(surface.wl_surface())
                .filter(|window| window.decoration_state().animation.is_some());
            if let Some(window) = animated_window {
                // As with minimize, transform the existing buffer throughout
                // the motion; ask the client to resize only at the endpoint.
                window.decoration_state().animation_configure_pending = true;
            } else {
                surface.send_configure();
            }
        } else {
            // Will be sent during initial configure
        }
        if let Some(output) = output_to_reset {
            self.backend_data.reset_buffers(&output);
        }
    }

    fn grab(&mut self, surface: PopupSurface, seat: wl_seat::WlSeat, serial: Serial) {
        let seat: Seat<AnvilState<BackendData>> = Seat::from_resource(&seat).unwrap();
        let kind = PopupKind::Xdg(surface);
        if let Some(root) = find_popup_root_surface(&kind).ok().and_then(|root| {
            self.space
                .elements()
                .find(|w| w.wl_surface().map(|s| *s == root).unwrap_or(false))
                .cloned()
                .map(KeyboardFocusTarget::from)
                .or_else(|| {
                    self.space
                        .outputs()
                        .find_map(|o| {
                            let map = layer_map_for_output(o);
                            map.layer_for_surface(&root, WindowSurfaceType::TOPLEVEL).cloned()
                        })
                        .map(KeyboardFocusTarget::LayerSurface)
                })
        }) {
            let ret = self.popups.grab_popup(root, kind, &seat, serial);

            if let Ok(mut grab) = ret {
                if let Some(keyboard) = seat.get_keyboard() {
                    if keyboard.is_grabbed()
                        && !(keyboard.has_grab(serial)
                            || keyboard.has_grab(grab.previous_serial().unwrap_or(serial)))
                    {
                        grab.ungrab(PopupUngrabStrategy::All);
                        return;
                    }
                    keyboard.set_focus(self, grab.current_grab(), serial);
                    keyboard.set_grab(self, PopupKeyboardGrab::new(&grab), serial);
                }
                if let Some(pointer) = seat.get_pointer() {
                    if pointer.is_grabbed()
                        && !(pointer.has_grab(serial)
                            || pointer.has_grab(grab.previous_serial().unwrap_or_else(|| grab.serial())))
                    {
                        grab.ungrab(PopupUngrabStrategy::All);
                        return;
                    }
                    pointer.set_grab(self, PopupPointerGrab::new(&grab), serial, Focus::Keep);
                }
            }
        }
    }
}

impl<BackendData: Backend> AnvilState<BackendData> {
    pub(crate) fn reconfigure_shell_surfaces(&mut self) {
        let surfaces = self.space.elements()
            .filter(|window| window.is_shell_surface() || window.is_lockscreen())
            .filter_map(|window| window.wl_surface().map(|surface| surface.into_owned()))
            .collect::<Vec<_>>();
        for surface in surfaces { self.configure_shell_surface(&surface); }
    }

    pub(crate) fn configure_shell_surface(&mut self, surface: &WlSurface) {
        use super::WindowRole;
        use xdg_decoration::zv1::server::zxdg_toplevel_decoration_v1::Mode;
        let Some(window) = self.space.elements()
            .find(|window| window.wl_surface().as_deref() == Some(surface)).cloned() else { return; };
        let title = window.window_title();
        // get_toplevel, set_app_id and set_title arrive separately. Wait for
        // the title and re-evaluate placement when its display suffix changes.
        if title.is_empty() { return; }
        // Avalonia can create authentication clients through child processes,
        // so their Wayland peer PID may not match the launcher. The dedicated
        // title identifies these surfaces even before the mode flags and
        // initial configure handoff have settled.
        let is_session_selector = title.starts_with("Voltrix Session") || title.starts_with("Voltrix Welcomer");
        // Like the selector, Avalonia may create the lock client through a
        // child process whose Wayland PID differs from the launcher handle.
        let is_lock_title = title.starts_with("Voltrix Lock Screen") || title.starts_with("Voltrix Vaultscreen");
        // Title-based authentication recognition must happen before this guard:
        // a child-PID Lock Screen can initially be classified as Application.
        // Returning early leaves its app-window resize border active at the top edge.
        if !window.is_shell_surface() && !window.is_lockscreen()
            && !is_session_selector && !is_lock_title { return; }
        let role = match title.as_str() {
            _ if window.is_lockscreen() || is_lock_title => WindowRole::Lockscreen,
            _ if is_session_selector => WindowRole::SessionSelector,
            title if title.starts_with("Voltrix VFX") => WindowRole::VfxOverlay,
            title if title.starts_with("Voltrix Overlay") => WindowRole::Overlay,
            title if title.starts_with("Voltrix Desktop Background") => WindowRole::Background,
            _ => return,
        };
        let output = if matches!(role, WindowRole::Lockscreen | WindowRole::SessionSelector) && !title.contains('[') {
            crate::state::preferred_visible_output(&self.space)
        } else {
            let index = super::shell_display_index(&title);
            let mut outputs = self.space.outputs().cloned().collect::<Vec<_>>();
            outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
            outputs.get(index).cloned()
        };
        let Some(output) = output else { return; };
        let Some(geometry) = self.space.output_geometry(&output) else { return; };
        let changed_role = window.role() != role;
        let previous_output = window.shell_output();
        if !window.place_shell_on(&output, geometry) && !changed_role { return; }
        if let Some(previous) = previous_output.filter(|previous| previous != &output) {
            if let Some(fullscreen) = previous.user_data().get::<FullscreenSurface>() {
                if fullscreen.get().as_ref() == Some(&window) { fullscreen.clear(); }
            }
            self.backend_data.reset_buffers(&previous);
        }
        window.set_role(role);
        {
            let mut decoration = window.decoration_state();
            decoration.is_ssd = false;
            decoration.outline = AppWindowBorder::default();
            decoration.animation = None;
            decoration.launch_animation_pending = false;
        }
        self.space.relocate_element(&window, geometry.loc);
        if let Some(toplevel) = window.0.toplevel() {
            toplevel.with_pending_state(|state| {
                state.states.unset(xdg_toplevel::State::Maximized);
                // Shell and authentication roots use the same sizing model as
                // Desktop: remain normal undecorated toplevels, then let the
                // compositor place their content at the output bounds. Asking
                // the client to enter fullscreen lets its backend show its own
                // fullscreen controls when the pointer reaches the top edge.
                state.states.unset(xdg_toplevel::State::Fullscreen);
                state.fullscreen_output = None;
                state.size = Some(geometry.size);
                state.bounds = Some(geometry.size);
                // Match Desktop shell configuration: advertise server-side
                // decorations to clients, while the Voltrix role explicitly
                // suppresses Voltrix's own app frame. ClientSide here lets
                // Avalonia choose its client decoration path, which can add
                // fullscreen/close controls to these authentication windows.
                state.decoration_mode = Some(Mode::ServerSide);
            });
            if toplevel.is_initial_configure_sent() { toplevel.send_pending_configure(); }
        }
        if role == WindowRole::Lockscreen {
            self.lock_window = Some(window.clone());
            if let Some(keyboard) = self.seat.get_keyboard() {
                keyboard.set_focus(self, Some(window.clone().into()), smithay::utils::SERIAL_COUNTER.next_serial());
            }
            output.user_data().insert_if_missing(FullscreenSurface::default);
            output.user_data().get::<FullscreenSurface>().unwrap().set(window.clone());
        } else if role == WindowRole::SessionSelector {
            if let Some(keyboard) = self.seat.get_keyboard() {
                keyboard.set_focus(self, Some(window.clone().into()), smithay::utils::SERIAL_COUNTER.next_serial());
            }
            output.user_data().insert_if_missing(FullscreenSurface::default);
            output.user_data().get::<FullscreenSurface>().unwrap().set(window.clone());
        } else if matches!(role, WindowRole::Overlay | WindowRole::VfxOverlay) {
            self.space.raise_element(&window, false);
        } else {
            self.space.lower_element(&window);
            output.user_data().insert_if_missing(FullscreenSurface::default);
            output.user_data().get::<FullscreenSurface>().unwrap().set_shell(window.clone());
            if crate::state::SESSION_SELECTOR_ACTIVE.load(std::sync::atomic::Ordering::Relaxed) {
                if let Some(keyboard) = self.seat.get_keyboard() {
                    keyboard.set_focus(self, Some(window.clone().into()), smithay::utils::SERIAL_COUNTER.next_serial());
                }
            }
        }
        self.space.refresh();
        self.backend_data.reset_buffers(&output);
        tracing::info!(?role, %title, output = %output.name(), ?geometry, voltrix_ssd = false, "Configured per-display shell surface");
    }

}

pub(super) fn is_extended_titlebar_app(app_id: &str, title: &str) -> bool {
    let id = app_id.to_ascii_lowercase();
    let t = title.to_ascii_lowercase();
    const EXTENDED_IDS: [&str; 17] = [
        "musify",
        "voltmsc",
        "medialux",
        "voltrix.securitycenter",
        "hide",
        "horizone",
        "aurevia",
        "ariasphere",
        "voltafx",
        "filewave",
        "voltrix.filewave",
        "voltrix.terminal",
        "xcu",
        "voltrix.settings",
        "voltset",
        "voltarx",
        "xoarx",
    ];
    if EXTENDED_IDS.iter().any(|key| id.contains(key)) {
        return true;
    }
    t == "musify"
        || t == "medialux"
        || t == "voltrix security center"
        || t.ends_with("— filewave")
        || t == "filewave"
        || t == "settings"
        || t == "voltarx"
        || t.contains("aurevia")
        || t.contains("ariasphere")
}

fn is_authentication_title(title: &str) -> bool {
    title.starts_with("Voltrix Session")
        || title.starts_with("Voltrix Lock Screen")
        || title.starts_with("Voltrix Welcomer")
}

impl<BackendData: Backend> AnvilState<BackendData> {
    pub fn resize_request_xdg(
        &mut self,
        surface: &ToplevelSurface,
        seat: &Seat<Self>,
        serial: Serial,
        edges: xdg_toplevel::ResizeEdge,
    ) {
        let pointer = seat.get_pointer().unwrap();
        if !pointer.has_grab(serial) { return; }
        let start_data = pointer.grab_start_data().unwrap();
        let Some(window) = self.window_for_surface(surface.wl_surface()) else { return; };
        if start_data.focus.as_ref().is_none_or(|(focus, _)| !focus.same_client_as(&surface.wl_surface().id())) { return; }
        let geometry = SpaceElement::geometry(&window.0);
        let location = self.space.element_location(&window).unwrap();
        let (initial_window_location, initial_window_size) = (location, geometry.size);
        with_states(surface.wl_surface(), move |states| {
            states.data_map.get::<RefCell<SurfaceData>>().unwrap().borrow_mut().resize_state = ResizeState::Resizing(ResizeData {
                edges: edges.into(), initial_window_location, initial_window_size,
            });
        });
        let grab = PointerResizeSurfaceGrab {
            start_data, window, edges: edges.into(), initial_window_location,
            initial_window_size, last_window_size: initial_window_size,
        };
        pointer.set_grab(self, grab, serial, Focus::Clear);
    }

    pub fn move_request_xdg(&mut self, surface: &ToplevelSurface, seat: &Seat<Self>, serial: Serial) {
        if let Some(touch) = seat.get_touch() {
            if touch.has_grab(serial) {
                let start_data = touch.grab_start_data().unwrap();

                // If the client disconnects after requesting a move
                // we can just ignore the request
                let Some(window) = self.window_for_surface(surface.wl_surface()) else {
                    return;
                };

                // If the focus was for a different surface, ignore the request.
                if start_data.focus.is_none()
                    || !start_data
                        .focus
                        .as_ref()
                        .unwrap()
                        .0
                        .same_client_as(&surface.wl_surface().id())
                {
                    return;
                }

                let mut initial_window_location = self.space.element_location(&window).unwrap();

                // If surface is maximized then unmaximize it
                let changed = surface.with_pending_state(|state| {
                    if state.states.unset(xdg_toplevel::State::Maximized) {
                        state.size = None;
                        true
                    } else {
                        false
                    }
                });
                if changed {
                    surface.send_configure();

                    // NOTE: In real compositor mouse location should be mapped to a new window size
                    // For example, you could:
                    // 1) transform mouse pointer position from compositor space to window space (location relative)
                    // 2) divide the x coordinate by width of the window to get the percentage
                    //   - 0.0 would be on the far left of the window
                    //   - 0.5 would be in middle of the window
                    //   - 1.0 would be on the far right of the window
                    // 3) multiply the percentage by new window width
                    // 4) by doing that, drag will look a lot more natural
                    //
                    // but for anvil needs setting location to pointer location is fine
                    initial_window_location = start_data.location.to_i32_round();
                }

                let grab = TouchMoveSurfaceGrab {
                    start_data,
                    window,
                    initial_window_location,
                };

                touch.set_grab(self, grab, serial);
                return;
            }
        }

        let pointer = seat.get_pointer().unwrap();

        // Check that this surface has a click grab.
        if !pointer.has_grab(serial) {
            return;
        }

        let start_data = pointer.grab_start_data().unwrap();

        // If the client disconnects after requesting a move
        // we can just ignore the request
        let Some(window) = self.window_for_surface(surface.wl_surface()) else {
            return;
        };

        // If the focus was for a different surface, ignore the request.
        if start_data.focus.is_none()
            || !start_data
                .focus
                .as_ref()
                .unwrap()
                .0
                .same_client_as(&surface.wl_surface().id())
        {
            return;
        }

        let Some(mut initial_window_location) = self.space.element_location(&window) else { return; };
        // Tab tear-off (Windows 11 style): the app opened this window while the button that went down on one of its
        // OTHER windows is still held, and hands that drag over. Carry the new window with its first tab under the
        // pointer instead of moving it by the offset from where the press started.
        let pressed_root = start_data.focus.as_ref().and_then(|(focus, _)| focus.wl_surface()).map(|pressed| {
            let mut root = pressed.into_owned();
            while let Some(parent) = smithay::wayland::compositor::get_parent(&root) { root = parent; }
            root
        });
        if pressed_root.as_ref().is_some_and(|root| root != surface.wl_surface()) {
            const TAB_GRAB: (i32, i32) = (110, 18); // pointer position inside the new window: over its first tab
            let pointer_now = pointer.current_location().to_i32_round();
            let under_pointer = Point::<i32, Logical>::from((pointer_now.x - TAB_GRAB.0, pointer_now.y - TAB_GRAB.1));
            self.space.map_element(window.clone(), under_pointer, true);
            // The grab moves by (pointer - press point), so start from where the press point maps to.
            initial_window_location = under_pointer - (pointer_now - start_data.location.to_i32_round());
            tracing::info!(?under_pointer, "tab tear-off: carrying the new window under the pointer");
        }
        let last_pointer_location = start_data.location;

        let grab = PointerMoveSurfaceGrab {
            start_data,
            window,
            initial_window_location,
            drag_active: false,
            free_drag: false,
            last_pointer_location,
            last_motion_at: std::time::Instant::now(),
            velocity: (0.0, 0.0).into(),
        };

        pointer.set_grab(self, grab, serial, Focus::Clear);
    }

    fn unconstrain_popup(&self, popup: &PopupSurface) {
        let Ok(root) = find_popup_root_surface(&PopupKind::Xdg(popup.clone())) else {
            return;
        };
        let Some(window) = self.window_for_surface(&root) else {
            return;
        };

        let mut outputs_for_window = self.space.outputs_for_element(&window);
        if outputs_for_window.is_empty() {
            return;
        }

        // Get a union of all outputs' geometries.
        let Some(mut outputs_geo) = outputs_for_window
            .pop()
            .and_then(|output| self.space.output_geometry(&output)) else {
            return;
        };
        for output in outputs_for_window {
            let Some(geometry) = self.space.output_geometry(&output) else { continue; };
            outputs_geo = outputs_geo.merge(geometry);
        }

        let Some(window_geo) = self.space.element_geometry(&window) else { return; };

        // The target geometry for the positioner should be relative to its parent's geometry, so
        // we will compute that here.
        let mut target = outputs_geo;
        target.loc -= get_popup_toplevel_coords(&PopupKind::Xdg(popup.clone()));
        target.loc -= window_geo.loc;

        popup.with_pending_state(|state| {
            state.geometry = state.positioner.get_unconstrained_geometry(target);
        });
    }
}

/// Should be called on `WlSurface::commit` of xdg toplevel
fn handle_toplevel_commit(space: &mut Space<WindowElement>, surface: &WlSurface) -> Option<()> {
    let window = space
        .elements()
        .find(|w| w.wl_surface().as_deref() == Some(surface))
        .cloned()?;

    let mut window_loc = space.element_location(&window)?;
    let geometry = SpaceElement::geometry(&window.0);

    // If a regular Wayland app committed an initial buffer already spanning
    // the work area without entering Maximized state, promote it to true
    // Maximized state with a clean centered restore_geometry so maximize /
    // unmaximize state and window size always stay in sync.
    if window.role() == super::WindowRole::Application
        && !window.is_popup()
        && geometry.size.w > 1
        && geometry.size.h > 1
    {
        // Once only: a restore configures the client after its animation, so its next frames are still work-area sized
        // and would re-maximize the window (Super+F "restore did nothing").
        let (already_maximized, has_fs_restore) = {
            let mut dec = window.decoration_state();
            let checked = std::mem::replace(&mut dec.open_size_checked, true);
            (dec.is_maximized || checked, dec.fullscreen_restore_geometry.is_some())
        };
        let is_transient = window.0.toplevel().is_some_and(|t| t.parent().is_some());
        let is_fullscreen = has_fs_restore
            || window.0.toplevel().is_some_and(|t| {
                t.with_pending_state(|s| s.states.contains(xdg_toplevel::State::Fullscreen))
            });
        if !already_maximized && !is_transient && !is_fullscreen {
            if let Some(output) = output_for_window(space, &window) {
                if let Some(output_geo) = space.output_geometry(&output) {
                    let work_area = maximized_geometry(output_geo);
                    if super::is_maximized_like_size(geometry.size, work_area) {
                        let is_ssd = {
                            let mut dec = window.decoration_state();
                            if dec.restore_geometry.is_none() {
                                dec.restore_geometry = Some(super::default_restore_geometry(work_area));
                            }
                            dec.is_maximized = true;
                            dec.maximized_output = Some(output.name());
                            dec.is_ssd
                        };
                        if let Some(toplevel) = window.0.toplevel() {
                            toplevel.with_pending_state(|state| {
                                state.states.set(xdg_toplevel::State::Maximized);
                                let mut client_size = work_area.size;
                                if is_ssd {
                                    client_size.h = (client_size.h - super::ssd::HEADER_BAR_HEIGHT).max(1);
                                }
                                state.size = Some(client_size);
                            });
                            if toplevel.is_initial_configure_sent() {
                                toplevel.send_pending_configure();
                            }
                        }
                        space.relocate_element(&window, work_area.loc);
                        window_loc = work_area.loc;
                    }
                }
            }
        }
    }

    let new_loc: Point<Option<i32>, Logical> = with_states(window.wl_surface().as_deref()?, |states| {
        let data = states.data_map.get::<RefCell<SurfaceData>>()?.borrow_mut();

        if let ResizeState::Resizing(resize_data) = data.resize_state {
            let edges = resize_data.edges;
            let loc = resize_data.initial_window_location;
            let size = resize_data.initial_window_size;

            // If the window is being resized by top or left, its location must be adjusted
            // accordingly.
            edges.intersects(ResizeEdge::TOP_LEFT).then(|| {
                let new_x = edges
                    .intersects(ResizeEdge::LEFT)
                    .then_some(loc.x + (size.w - geometry.size.w));

                let new_y = edges
                    .intersects(ResizeEdge::TOP)
                    .then_some(loc.y + (size.h - geometry.size.h));

                (new_x, new_y).into()
            })
        } else {
            None
        }
    })?;

    if let Some(new_x) = new_loc.x {
        window_loc.x = new_x;
    }
    if let Some(new_y) = new_loc.y {
        window_loc.y = new_y;
    }

    if new_loc.x.is_some() || new_loc.y.is_some() {
        // If TOP or LEFT side of the window got resized, we have to move it
        space.map_element(window, window_loc, false);
    }

    Some(())
}
