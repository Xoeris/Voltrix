use std::{cell::RefCell, fs::File, io::Write, os::unix::io::OwnedFd};

use smithay::{
    desktop::{Window, space::SpaceElement},
    input::pointer::Focus,
    utils::{IsAlive, Logical, Point, Rectangle, SERIAL_COUNTER},
    wayland::{
        compositor::with_states,
        selection::{
            SelectionTarget,
            data_device::{
                clear_data_device_selection, current_data_device_selection_userdata,
                request_data_device_client_selection, set_data_device_selection,
            },
            primary_selection::{
                clear_primary_selection, current_primary_selection_userdata,
                request_primary_client_selection, set_primary_selection,
            },
        },
        xwayland_shell::{XWaylandShellHandler, XWaylandShellState},
    },
    xwayland::{
        X11Surface, X11Wm, XwmHandler,
        xwm::{Reorder, ResizeEdge as X11ResizeEdge, WmInputModel, WmWindowProperty, WmWindowType, XwmId},
    },
};
use tracing::{error, trace};

use crate::{AnvilState, focus::KeyboardFocusTarget, state::Backend};

use super::{
    FullscreenSurface, PointerMoveSurfaceGrab, PointerResizeSurfaceGrab, ResizeData, ResizeState,
    SurfaceData, TouchMoveSurfaceGrab, WindowElement, maximized_geometry, output_for_window, place_new_window,
};

#[derive(Debug, Default)]
struct OldGeometry(RefCell<Option<Rectangle<i32, Logical>>>);
impl OldGeometry {
    pub fn save(&self, geo: Rectangle<i32, Logical>) {
        *self.0.borrow_mut() = Some(geo);
    }

    pub fn save_if_empty(&self, geo: Rectangle<i32, Logical>) {
        let mut geometry = self.0.borrow_mut();
        if geometry.is_none() { *geometry = Some(geo); }
    }

    pub fn restore(&self) -> Option<Rectangle<i32, Logical>> {
        self.0.borrow_mut().take()
    }
}

impl<BackendData: Backend> XWaylandShellHandler for AnvilState<BackendData> {
    fn xwayland_shell_state(&mut self) -> &mut XWaylandShellState {
        &mut self.xwayland_shell_state
    }
}

/// Dumps everything the classifier looks at. Enable with `VOLTRIX_LOG_X11=1`, open the broken dropdown/viewer,
/// and read the `voltrix::x11` lines in the compositor log.
fn log_x11_surface(tag: &str, surface: &X11Surface) {
    static ENABLED: std::sync::OnceLock<bool> = std::sync::OnceLock::new();
    if !*ENABLED.get_or_init(|| std::env::var_os("VOLTRIX_LOG_X11").is_some()) {
        return;
    }
    let exe = surface
        .pid()
        .and_then(|pid| std::fs::read_link(format!("/proc/{pid}/exe")).ok())
        .and_then(|p| p.file_name().map(|n| n.to_string_lossy().into_owned()));
    tracing::info!(
        target: "voltrix::x11",
        "{tag}: id={} title={:?} class={:?} instance={:?} exe={:?} type={:?} override_redirect={} transient_for={:?} \
         decorated={} input={:?} fullscreen={} maximized={} geometry={:?} last_configure={:?} => popup={}",
        surface.window_id(),
        surface.title(),
        surface.class(),
        surface.instance(),
        exe,
        surface.window_type(),
        surface.is_override_redirect(),
        surface.is_transient_for(),
        surface.is_decorated(),
        surface.input_model(),
        surface.is_fullscreen(),
        surface.is_maximized(),
        surface.geometry(),
        surface.last_configure(),
        is_x11_popup_surface(surface),
    );
}

fn is_x11_popup_surface(surface: &X11Surface) -> bool {
    if surface.is_override_redirect() {
        return true;
    }
    let title = surface.title();
    let untitled = title.trim().is_empty();
    // Avalonia's PopupRoot (CEF <select> lists, context menus, tooltips) is a normal, non-override-redirect window
    // that is transient for its owner and carries the placeholder title "Window" (seen in the Aurevia log).
    if surface.is_transient_for().is_some() && (untitled || title.trim() == "Window") {
        return true;
    }
    // Chromium/CEF/Avalonia <select> lists and similar widgets are small, untitled, untyped top-levels that are not
    // marked override-redirect. Real applications always carry a title, so treat those as popups too.
    if untitled
        && !surface.is_fullscreen()
        && matches!(surface.window_type(), None | Some(WmWindowType::Normal))
    {
        let geo = surface.geometry();
        if (geo.size.w as i64) * (geo.size.h as i64) <= 1_000_000 {
            return true;
        }
    }
    match surface.window_type() {
        Some(
            WmWindowType::PopupMenu
            | WmWindowType::DropdownMenu
            | WmWindowType::Menu
            | WmWindowType::Combo
            | WmWindowType::Tooltip
            | WmWindowType::Notification
            | WmWindowType::Splash,
        ) => true,
        Some(WmWindowType::Utility | WmWindowType::Toolbar) => {
            untitled || surface.input_model() == WmInputModel::None
        }
        _ => false,
    }
}

fn is_x11_transient_or_dialog(surface: &X11Surface) -> bool {
    surface.is_transient_for().is_some()
        || matches!(
            surface.window_type(),
            Some(WmWindowType::Dialog | WmWindowType::Utility | WmWindowType::Toolbar)
        )
}

fn apply_x11_decorations(window: &WindowElement, surface: &X11Surface) {
    if window.is_popup() || surface.is_fullscreen() {
        window.set_extended_titlebar(false);
        window.set_ssd(false);
        return;
    }
    let is_transient = is_x11_transient_or_dialog(surface);
    let (app_id, title) = window.window_app_metadata();
    let exe_path = surface
        .pid()
        .and_then(|pid| std::fs::read_link(format!("/proc/{pid}/exe")).ok());
    // Unclassed transient X11 popups owned by Aurevia (raw CEF popups, if any) get a normal SSD titlebar;
    // Aurevia's main BrowserWindow has WM_CLASS/title and uses the Voltrix extended titlebar.
    let is_aurevia_cef_popup = app_id.trim().is_empty()
        && is_transient
        && exe_path
            .as_ref()
            .and_then(|p| p.file_name())
            .and_then(|n| n.to_str())
            .is_some_and(|n| n.eq_ignore_ascii_case("Aurevia"));
    if is_aurevia_cef_popup {
        window.set_extended_titlebar(false);
        window.set_ssd(true);
        return;
    }
    let is_voltrix_app = exe_path
        .as_ref()
        .is_some_and(|exe| exe.starts_with("/usr/lib/voltrix/"));
    let extended = !is_transient
        && !title.starts_with("Close ")
        && (is_voltrix_app || super::xdg::is_extended_titlebar_app(&app_id, &title));
    if extended {
        window.set_ssd(false);
        window.set_extended_titlebar(true);
    } else {
        window.set_extended_titlebar(false);
        // Smithay's is_decorated() == true means the client draws its own frame (_MOTIF_WM_HINTS decorations
        // == 0, e.g. Avalonia CSD); otherwise (Telegram, Spotify, Chromium) it expects the WM's titlebar and buttons.
        window.set_ssd(!surface.is_decorated());
    }
}

impl<BackendData: Backend> XwmHandler for AnvilState<BackendData> {
    fn xwm_state(&mut self, _xwm: XwmId) -> &mut X11Wm {
        self.xwm.as_mut().unwrap()
    }

    fn new_window(&mut self, _xwm: XwmId, _window: X11Surface) {}

    fn property_notify(&mut self, _xwm: XwmId, surface: X11Surface, property: WmWindowProperty) {
        log_x11_surface(&format!("property_notify({property:?})"), &surface);
        if let Some(window) = self.space.elements().find(|window| window.0.x11_surface() == Some(&surface)).cloned() {
            match property {
                WmWindowProperty::WindowType | WmWindowProperty::Hints | WmWindowProperty::TransientFor => {
                    let is_popup = is_x11_popup_surface(&surface);
                    window.set_role(if is_popup { super::WindowRole::Popup } else { super::WindowRole::Application });
                    if is_popup {
                        window.set_ssd(false);
                        window.decoration_state().launch_animation_pending = false;
                    }
                }
                WmWindowProperty::MotifHints | WmWindowProperty::Title | WmWindowProperty::Class => {
                    apply_x11_decorations(&window, &surface);
                }
                _ => {}
            }
        }
    }

    fn new_override_redirect_window(&mut self, _xwm: XwmId, _window: X11Surface) {}

    fn map_window_request(&mut self, _xwm: XwmId, window: X11Surface) {
        window.set_mapped(true).unwrap();
        log_x11_surface("map_window_request", &window);
        let is_popup = is_x11_popup_surface(&window);
        let is_transient = !is_popup && is_x11_transient_or_dialog(&window);
        let accepts_focus = !is_popup && window.input_model() != WmInputModel::None;
        let requested = window.last_configure();
        let transient_parent = window.is_transient_for().and_then(|parent_id| {
            self.space
                .elements()
                .find(|elem| elem.0.x11_surface().is_some_and(|s| s.window_id() == parent_id))
                .cloned()
        });

        let window = WindowElement(Window::new_x11_window(window));
        if is_popup {
            window.set_role(super::WindowRole::Popup);
            window.set_ssd(false);
            window.decoration_state().launch_animation_pending = false;
            let mut geo = requested;
            if geo.size.w <= 0 {
                geo.size.w = window.geometry().size.w.max(1);
            }
            if geo.size.h <= 0 {
                geo.size.h = window.geometry().size.h.max(1);
            }
            if let Some(xsurface) = window.0.x11_surface() {
                let _ = xsurface.configure(Some(geo));
            }
            // Never activate or steal focus when mapping X11 menus/popups/tooltips:
            // deactivating the parent causes CEF/Steam/Spotify to dismiss them immediately.
            self.space.map_element(window, geo.loc, false);
            self.raise_shell_overlay();
            return;
        }

        if is_transient {
            window.decoration_state().launch_animation_pending = false;
            let has_explicit_loc = (requested.loc.x != 0 || requested.loc.y != 0)
                && self.space.outputs().any(|o| {
                    self.space
                        .output_geometry(o)
                        .is_some_and(|og| og.contains(requested.loc))
                });
            let location = if has_explicit_loc {
                requested.loc
            } else if let Some(parent_bounds) = transient_parent.as_ref().and_then(|p| self.space.element_bbox(p)) {
                let size = if requested.size.w > 1 && requested.size.h > 1 {
                    requested.size
                } else {
                    window.geometry().size
                };
                smithay::utils::Point::from((
                    parent_bounds.loc.x + ((parent_bounds.size.w - size.w) / 2).max(0),
                    parent_bounds.loc.y + ((parent_bounds.size.h - size.h) / 2).max(0),
                ))
            } else {
                place_new_window(&mut self.space, self.pointer.current_location(), &window, accepts_focus);
                self.space.element_location(&window).unwrap_or(requested.loc)
            };
            let mut client_geo = Rectangle::new(
                location,
                if requested.size.w > 1 && requested.size.h > 1 {
                    requested.size
                } else {
                    window.geometry().size
                },
            );
            client_geo.size.w = client_geo.size.w.max(1);
            client_geo.size.h = client_geo.size.h.max(1);
            if let Some(xsurface) = window.0.x11_surface() {
                let _ = xsurface.configure(Some(client_geo));
                window.set_ssd(!xsurface.is_decorated());
            }
            self.space.map_element(window.clone(), location, accepts_focus);
            self.raise_shell_overlay();
            if accepts_focus && !self.locked {
                if let Some(keyboard) = self.seat.get_keyboard() {
                    keyboard.set_focus(self, Some(window.into()), SERIAL_COUNTER.next_serial());
                }
            }
            return;
        }

        place_new_window(&mut self.space, self.pointer.current_location(), &window, accepts_focus);
        window.decoration_state().launch_animation_pending = true;
        let bbox = self.space.element_bbox(&window).unwrap();
        let Some(xsurface) = window.0.x11_surface() else {
            unreachable!()
        };
        let xsurface_clone = xsurface.clone();
        xsurface.configure(Some(bbox)).unwrap();
        apply_x11_decorations(&window, &xsurface);
        let location = self.space.element_location(&window).unwrap_or_default();
        self.space.map_element(window.clone(), location, accepts_focus);

        // If the X11 app opened requesting maximized state OR with a saved
        // geometry already spanning the work area, promote it into true
        // Maximized state with a clean windowed restore_geometry.
        let is_game = super::is_game_window(&window);
        let should_maximize = (!xsurface_clone.is_fullscreen() || is_game)
            && output_for_window(&self.space, &window)
                .and_then(|o| self.space.output_geometry(&o))
                .map(maximized_geometry)
                .is_some_and(|work_area| {
                    xsurface_clone.is_maximized()
                        || (xsurface_clone.is_fullscreen() && is_game)
                        || super::is_maximized_like_size(bbox.size, work_area)
                        || super::is_maximized_like_size(requested.size, work_area)
                });
        if should_maximize {
            if is_game && xsurface_clone.is_fullscreen() {
                let _ = xsurface_clone.set_fullscreen(false);
            }
            self.maximize_request_x11(&xsurface_clone);
        }

        self.raise_shell_overlay();
        if accepts_focus && !self.locked && !self.space.elements().any(|e| e.alive() && e.is_popup()) {
            if let Some(keyboard) = self.seat.get_keyboard() {
                keyboard.set_focus(self, Some(window.into()), SERIAL_COUNTER.next_serial());
            }
        }
    }

    fn mapped_override_redirect_window(&mut self, _xwm: XwmId, window: X11Surface) {
        log_x11_surface("mapped_override_redirect_window", &window);
        let location = window.last_configure().loc;
        let window = WindowElement(Window::new_x11_window(window));
        window.set_role(super::WindowRole::Popup);
        window.set_ssd(false);
        window.decoration_state().launch_animation_pending = false;
        // Map override-redirect menus/dropdowns/tooltips above normal apps (z_index = 200)
        // WITHOUT activating them, so the parent window keeps _NET_WM_STATE_FOCUSED and
        // X11 keyboard focus and does not immediately dismiss the popup.
        self.space.map_element(window, location, false);
        self.raise_shell_overlay();
    }

    fn unmapped_window(&mut self, _xwm: XwmId, window: X11Surface) {
        let maybe = self
            .space
            .elements()
            .find(|e| matches!(e.0.x11_surface(), Some(w) if w == &window))
            .cloned();
        let was_popup = maybe.as_ref().is_some_and(WindowElement::is_popup);
        let transient_parent = window.is_transient_for();
        if let Some(elem) = maybe {
            self.space.unmap_elem(&elem);
            if !was_popup && !self.locked {
                if let Some(keyboard) = self.seat.get_keyboard() {
                    let had_focus = matches!(
                        keyboard.current_focus(),
                        Some(KeyboardFocusTarget::Window(ref focused)) if focused == &elem.0
                    );
                    if had_focus {
                        let fallback = transient_parent
                            .and_then(|parent_id| {
                                self.space
                                    .elements()
                                    .find(|e| {
                                        e.alive()
                                            && e.accepts_keyboard_focus()
                                            && e.0.x11_surface().is_some_and(|s| s.window_id() == parent_id)
                                    })
                                    .cloned()
                            })
                            .or_else(|| {
                                self.space
                                    .elements()
                                    .rev()
                                    .find(|e| {
                                        e.alive()
                                            && e.role() == super::WindowRole::Application
                                            && e.accepts_keyboard_focus()
                                    })
                                    .cloned()
                            });
                        keyboard.set_focus(self, fallback.map(Into::into), SERIAL_COUNTER.next_serial());
                    }
                }
            }
        }
        if !window.is_override_redirect() {
            window.set_mapped(false).unwrap();
        }
    }

    fn destroyed_window(&mut self, _xwm: XwmId, _window: X11Surface) {}

    fn configure_request(
        &mut self,
        _xwm: XwmId,
        window: X11Surface,
        x: Option<i32>,
        y: Option<i32>,
        w: Option<u32>,
        h: Option<u32>,
        _reorder: Option<Reorder>,
    ) {
        let mut geo = window.last_configure();
        let allow_move = is_x11_popup_surface(&window)
            || is_x11_transient_or_dialog(&window)
            || !window.is_mapped();
        let mut moved = false;
        if allow_move {
            if let Some(x) = x {
                geo.loc.x = x;
                moved = true;
            }
            if let Some(y) = y {
                geo.loc.y = y;
                moved = true;
            }
        }
        if let Some(w) = w {
            geo.size.w = w as i32;
        }
        if let Some(h) = h {
            geo.size.h = h as i32;
        }
        let _ = window.configure(geo);
        if moved {
            let elem = self
                .space
                .elements()
                .find(|e| matches!(e.0.x11_surface(), Some(w) if w == &window))
                .cloned();
            if let Some(elem) = elem {
                self.space.relocate_element(&elem, geo.loc);
            }
        }
    }

    fn configure_notify(
        &mut self,
        _xwm: XwmId,
        window: X11Surface,
        geometry: Rectangle<i32, Logical>,
        _above: Option<u32>,
    ) {
        let Some(elem) = self
            .space
            .elements()
            .find(|e| matches!(e.0.x11_surface(), Some(w) if w == &window))
            .cloned()
        else {
            return;
        };
        self.space.relocate_element(&elem, geometry.loc);
    }

    fn minimize_request(&mut self, _xwm: XwmId, window: X11Surface) {
        let elem = self
            .space
            .elements()
            .find(|e| matches!(e.0.x11_surface(), Some(w) if w == &window))
            .cloned();
        if let Some(elem) = elem {
            self.minimize_window(&elem);
        }
    }

    fn maximize_request(&mut self, _xwm: XwmId, window: X11Surface) {
        self.maximize_request_x11(&window);
    }

    fn unmaximize_request(&mut self, _xwm: XwmId, window: X11Surface) {
        let Some(elem) = self
            .space
            .elements()
            .find(|e| matches!(e.0.x11_surface(), Some(w) if w == &window))
            .cloned()
        else {
            return;
        };

        let from_geometry = self.space.element_bbox(&elem).unwrap_or_default();
        let output_to_reset = crate::shell::output_for_window(&self.space, &elem);
        if let Err(error) = window.set_maximized(false) {
            tracing::warn!(?error, "Could not clear X11 maximize state");
            return;
        }
        {
            let mut decoration = elem.decoration_state();
            decoration.is_maximized = false;
            decoration.maximized_output = None;
            decoration.restore_geometry = None;
        }
        if let Some(old_geo) = window
            .user_data()
            .get::<OldGeometry>()
            .and_then(|data| data.restore())
        {
            elem.start_animation(from_geometry, old_geo, false);
            let mut client_geometry = old_geo;
            if elem.decoration_state().is_ssd {
                client_geometry.size.h = (client_geometry.size.h - super::ssd::HEADER_BAR_HEIGHT).max(1);
            }
            elem.decoration_state().animation_x11_geometry = Some(client_geometry);
            self.space.map_element(elem, old_geo.loc, false);
        }
        if let Some(output) = output_to_reset {
            self.backend_data.reset_buffers(&output);
        }
    }

    fn resize_request(&mut self, _xwm: XwmId, window: X11Surface, button: u32, edges: X11ResizeEdge) {
        self.resize_request_x11(&window, button, edges);
    }

    fn move_request(&mut self, _xwm: XwmId, window: X11Surface, _button: u32) {
        self.move_request_x11(&window);
    }

    fn fullscreen_request(&mut self, _xwm: XwmId, window: X11Surface) {
        self.set_fullscreen_x11(&window, true);
    }

    fn unfullscreen_request(&mut self, _xwm: XwmId, window: X11Surface) {
        self.set_fullscreen_x11(&window, false);
    }

    fn allow_selection_access(&mut self, xwm: XwmId, _selection: SelectionTarget) -> bool {
        if let Some(keyboard) = self.seat.get_keyboard() {
            if let Some(KeyboardFocusTarget::Window(w)) = keyboard.current_focus() {
                if let Some(surface) = w.x11_surface() {
                    return surface.xwm_id().unwrap() == xwm;
                }
            }
        }
        false
    }

    fn send_selection(&mut self, _xwm: XwmId, selection: SelectionTarget, mime_type: String, fd: OwnedFd) {
        match selection {
            SelectionTarget::Clipboard => {
                let screenshot = current_data_device_selection_userdata(&self.seat)
                    .and_then(|userdata| userdata.as_ref().cloned());
                if let Some(bytes) = screenshot {
                    std::thread::spawn(move || {
                        if let Err(err) = File::from(fd).write_all(bytes.as_slice()) {
                            error!(?err, "Failed to provide screenshot clipboard to Xwayland");
                        }
                    });
                } else if let Err(err) = request_data_device_client_selection(&self.seat, mime_type, fd) {
                    error!(?err, "Failed to request current wayland clipboard for Xwayland");
                }
            }
            SelectionTarget::Primary => {
                if let Err(err) = request_primary_client_selection(&self.seat, mime_type, fd) {
                    error!(?err, "Failed to request current wayland primary selection for Xwayland");
                }
            }
        }
    }

    fn new_selection(&mut self, _xwm: XwmId, selection: SelectionTarget, mime_types: Vec<String>) {
        trace!(?selection, ?mime_types, "Got Selection from X11");
        match selection {
            SelectionTarget::Clipboard => set_data_device_selection(&self.display_handle, &self.seat, mime_types, None),
            SelectionTarget::Primary => set_primary_selection(&self.display_handle, &self.seat, mime_types, None),
        }
    }

    fn cleared_selection(&mut self, _xwm: XwmId, selection: SelectionTarget) {
        match selection {
            SelectionTarget::Clipboard => {
                if current_data_device_selection_userdata(&self.seat).is_some() {
                    clear_data_device_selection(&self.display_handle, &self.seat)
                }
            }
            SelectionTarget::Primary => {
                if current_primary_selection_userdata(&self.seat).is_some() {
                    clear_primary_selection(&self.display_handle, &self.seat)
                }
            }
        }
    }

    fn disconnected(&mut self, _xwm: XwmId) {
        self.xwm = None;
    }
}

impl<BackendData: Backend> AnvilState<BackendData> {
    pub(crate) fn raise_x11_window(&mut self, window: &X11Surface) {
        let Some(xwm) = self.xwm.as_mut() else {
            tracing::warn!("Cannot raise an X11 window because XWayland is disconnected");
            return;
        };
        if let Err(error) = xwm.raise_window(window) {
            tracing::warn!(?error, "Could not raise X11 window");
        }
        // Keep pinned X11 windows above in the X server too, or X delivers their clicks to the raised one.
        for element in self.space.elements().filter(|element| element.decoration_state().pinned_top) {
            if let Some(Err(error)) = element.0.x11_surface().map(|surface| xwm.raise_window(surface)) {
                tracing::warn!(?error, "Could not keep pinned X11 window on top");
            }
        }
    }

    pub fn set_fullscreen_x11(&mut self, window: &X11Surface, fullscreen: bool) {
        let mapped_elem = self.space.elements()
            .find(|e| matches!(e.0.x11_surface(), Some(w) if w == window))
            .cloned();
        if mapped_elem.as_ref().is_some_and(super::is_game_window) {
            if fullscreen {
                let _ = window.set_fullscreen(false);
                self.maximize_request_x11(window);
            } else {
                let _ = window.set_fullscreen(false);
                if let Some(elem) = mapped_elem {
                    if elem.decoration_state().is_maximized {
                        let _ = window.set_maximized(false);
                        let restore_geo = elem.decoration_state().restore_geometry.take();
                        let mut decoration = elem.decoration_state();
                        decoration.is_maximized = false;
                        decoration.maximized_output = None;
                        drop(decoration);
                        if let Some(geo) = restore_geo {
                            let _ = window.configure(geo);
                            self.space.map_element(elem, geo.loc, false);
                        }
                    }
                }
            }
            return;
        }
        if fullscreen {
            if let Some(elem) = mapped_elem.clone() {
            let output = output_for_window(&self.space, &elem)
                // The window hasn't been mapped yet, use the primary output instead
                .or_else(|| self.space.outputs().next().cloned())
                // Assumes that at least one output exists
                .expect("No outputs found");
            let geometry = self.space.output_geometry(&output).unwrap();

            if let Err(error) = window.set_fullscreen(true) {
                tracing::warn!(?error, "Could not set X11 fullscreen state");
                return;
            }
            if let Err(error) = window.configure(geometry) {
                tracing::warn!(?error, "Could not configure X11 fullscreen geometry");
            }
            self.space.map_element(elem.clone(), geometry.loc, false);
            let restore_geometry = self.space.element_bbox(&elem).unwrap_or_default();
            elem.decoration_state().fullscreen_restore_geometry = Some(restore_geometry);
            elem.start_animation(restore_geometry, geometry, false);
            elem.set_ssd(false);
            elem.set_extended_titlebar(false);
            elem.decoration_state().animation_x11_geometry = Some(geometry);
            output.user_data().insert_if_missing(FullscreenSurface::default);
            if !self.locked {
                output.user_data().get::<FullscreenSurface>().unwrap().set(elem.clone());
            }
            self.backend_data.reset_buffers(&output);
            trace!("Fullscreening: {:?}", elem);
            }
        } else if let Some(elem) = mapped_elem {
            let from_geometry = self.space.element_bbox(&elem).unwrap_or_default();
            if let Err(error) = window.set_fullscreen(false) {
                tracing::warn!(?error, "Could not clear X11 fullscreen state");
                return;
            }
            let restore_geometry = elem.decoration_state().fullscreen_restore_geometry.take();
            // Restore the client's decoration preference after fullscreen.
            apply_x11_decorations(&elem, &window);
            let fullscreen_output = self.space.outputs().find(|o| {
                o.user_data()
                    .get::<FullscreenSurface>()
                    .and_then(|f| f.get())
                .map(|w| &w == &elem)
                    .unwrap_or(false)
            }).cloned();
            if let Some(output) = fullscreen_output {
                trace!("Unfullscreening: {:?}", elem);
                output.user_data().get::<FullscreenSurface>().unwrap().clear();
                if let Some(geometry) = restore_geometry {
                    elem.start_animation(from_geometry, geometry, false);
                    let mut client_geometry = geometry;
                    if elem.decoration_state().is_ssd {
                        client_geometry.size.h = (client_geometry.size.h - super::ssd::HEADER_BAR_HEIGHT).max(1);
                    }
                    elem.decoration_state().animation_x11_geometry = Some(client_geometry);
                    self.space.relocate_element(&elem, geometry.loc);
                }
                self.backend_data.reset_buffers(&output);
            }
        }
    }

    pub fn resize_request_x11(&mut self, window: &X11Surface, _button: u32, edges: X11ResizeEdge) {
        // luckily anvil only supports one seat anyway...
        let start_data = self.pointer.grab_start_data().unwrap();

        let Some(element) = self
            .space
            .elements()
            .find(|e| matches!(e.0.x11_surface(), Some(w) if w == window))
        else {
            return;
        };

        // Resize sizes belong to the X11 client surface, while the wrapper's
        // geometry includes the compositor-drawn titlebar.
        let geometry = SpaceElement::geometry(&element.0);
        let loc = self.space.element_location(element).unwrap();
        let (initial_window_location, initial_window_size) = (loc, geometry.size);

        with_states(&element.wl_surface().unwrap(), move |states| {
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
            window: element.clone(),
            edges: edges.into(),
            initial_window_location,
            initial_window_size,
            last_window_size: initial_window_size,
        };

        let pointer = self.pointer.clone();
        pointer.set_grab(self, grab, SERIAL_COUNTER.next_serial(), Focus::Clear);
    }


}

impl<BackendData: Backend> AnvilState<BackendData> {
    pub fn maximize_request_x11(&mut self, window: &X11Surface) {
        let Some(elem) = self
            .space
            .elements()
            .find(|e| matches!(e.0.x11_surface(), Some(w) if w == window))
            .cloned()
        else {
            return;
        };

        let Some(old_geo) = self.space.element_bbox(&elem) else {
            tracing::warn!("Ignoring X11 maximize request for a window without geometry");
            return;
        };
        let Some(output) = output_for_window(&self.space, &elem) else {
            tracing::warn!("Ignoring X11 maximize request because no output is available");
            return;
        };
        let Some(output_geometry) = self.space.output_geometry(&output) else {
            tracing::warn!("Ignoring X11 maximize request for a disconnected output");
            return;
        };
        let geometry = maximized_geometry(output_geometry);
        let mut client_geometry = geometry;
        if elem.decoration_state().is_ssd {
            client_geometry.size.h = (client_geometry.size.h - super::ssd::HEADER_BAR_HEIGHT).max(1);
        }
        if let Err(error) = window.set_maximized(true) {
            tracing::warn!(?error, "Could not set X11 maximize state");
            return;
        }
        if let Err(error) = window.configure(client_geometry) {
            tracing::warn!(?error, "Could not configure X11 maximized geometry");
        }
        let restore_geo = if old_geo.size.w <= 1 || old_geo.size.h <= 1 || super::is_maximized_like_size(old_geo.size, geometry) {
            super::default_restore_geometry(geometry)
        } else {
            old_geo
        };
        {
            let mut decoration = elem.decoration_state();
            if !decoration.is_maximized && decoration.restore_geometry.is_none() {
                decoration.restore_geometry = Some(restore_geo);
            }
            decoration.is_maximized = true;
            decoration.maximized_output = Some(output.name());
        }
        elem.start_animation(old_geo, geometry, false);
        window.user_data().insert_if_missing(OldGeometry::default);
        if let Some(old_geometry) = window.user_data().get::<OldGeometry>() {
            old_geometry.save_if_empty(restore_geo);
        }
        self.space.map_element(elem, geometry.loc, false);
        self.backend_data.reset_buffers(&output);
    }

    pub fn move_request_x11(&mut self, window: &X11Surface) {
        let Some(element) = self.space.elements()
            .find(|e| matches!(e.0.x11_surface(), Some(w) if w == window)).cloned()
        else { return; };
        let Some(initial_window_location) = self.space.element_location(&element) else { return; };
        if let Some(touch) = self.seat.get_touch() {
            if let Some(start_data) = touch.grab_start_data() {
                touch.set_grab(self, TouchMoveSurfaceGrab {
                    start_data, window: element, initial_window_location,
                }, SERIAL_COUNTER.next_serial());
                return;
            }
        }
        let Some(start_data) = self.pointer.grab_start_data() else { return; };
        let mut initial_window_location = initial_window_location;
        // Tab tear-off (Windows 11 style), as in move_request_xdg: the press began on another X11 window, so this is a
        // new window taking over a held tab drag. Carry it with its first tab under the pointer.
        let pressed_other = matches!(&start_data.focus, Some((crate::focus::PointerFocusTarget::X11Surface(pressed), _)) if pressed != window);
        if pressed_other {
            const TAB_GRAB: (i32, i32) = (110, 18);
            let pointer_now = self.pointer.current_location().to_i32_round();
            let under_pointer = Point::<i32, Logical>::from((pointer_now.x - TAB_GRAB.0, pointer_now.y - TAB_GRAB.1));
            self.space.map_element(element.clone(), under_pointer, true);
            initial_window_location = under_pointer - (pointer_now - start_data.location.to_i32_round());
            tracing::info!(?under_pointer, "tab tear-off (X11): carrying the new window under the pointer");
        }
        let last_pointer_location = start_data.location;
        let grab = PointerMoveSurfaceGrab {
            start_data, window: element, initial_window_location,
            drag_active: false,
            free_drag: false,
            last_pointer_location,
            last_motion_at: std::time::Instant::now(),
            velocity: (0.0, 0.0).into(),
        };
        let pointer = self.pointer.clone();
        pointer.set_grab(self, grab, SERIAL_COUNTER.next_serial(), Focus::Clear);
    }
}
