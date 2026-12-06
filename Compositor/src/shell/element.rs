use std::{borrow::Cow, cell::{Cell, RefCell}, sync::atomic::{AtomicU64, Ordering}, time::{Duration, Instant}};

use smithay::{
    backend::{
        input::{ButtonState, InputTime},
        renderer::{
            ImportAll, ImportMem, Renderer, Texture,
            element::{
                AsRenderElements, Element, Id, Kind, RenderElement, solid::SolidColorRenderElement, surface::{WaylandSurfaceRenderElement, render_elements_from_surface_tree},
                memory::MemoryRenderBufferRenderElement,
                utils::{CropRenderElement, Relocate, RelocateRenderElement, RescaleRenderElement},
            },
            utils::{CommitCounter, DamageSet, OpaqueRegions},
        },
    },
    desktop::{
        Window, WindowSurface, WindowSurfaceType, space::SpaceElement, utils::OutputPresentationFeedback,
    },
    input::{
        Seat,
        pointer::{
            AxisFrame, ButtonEvent, CursorIcon, CursorImageStatus, GestureHoldBeginEvent, GestureHoldEndEvent, GesturePinchBeginEvent,
            GesturePinchEndEvent, GesturePinchUpdateEvent, GestureSwipeBeginEvent, GestureSwipeEndEvent,
            GestureSwipeUpdateEvent, MotionEvent, PointerTarget, RelativeMotionEvent,
        },
        tablet::tool::TabletToolTarget,
        touch::{FrameMarker, TouchTarget},
    },
    output::Output,
    reexports::{
        wayland_protocols::wp::presentation_time::server::wp_presentation_feedback,
        wayland_server::protocol::wl_surface::WlSurface,
    },
    render_elements,
    utils::{IsAlive, Logical, Physical, Point, Rectangle, Scale, Serial, user_data::UserDataMap},
    wayland::{compositor::SurfaceData as WlSurfaceData, dmabuf::DmabufFeedback, seat::WaylandFocus},
};

use super::ssd::{HEADER_BAR_HEIGHT, OUTLINE_WIDTH, OVERLAY_CONTROLS_WIDTH};
use crate::{AnvilState, focus::PointerFocusTarget, state::Backend};

fn is_authentication_title(title: &str) -> bool {
    title.starts_with("Voltrix Session")
        || title.starts_with("Voltrix Lock Screen")
        || title.starts_with("Voltrix Welcomer")
}

#[derive(Debug, Clone, PartialEq)]
pub struct WindowElement(pub Window);

fn next_output_focus_order() -> u64 {
    static NEXT_OUTPUT_FOCUS_ORDER: AtomicU64 = AtomicU64::new(1);
    NEXT_OUTPUT_FOCUS_ORDER.fetch_add(1, Ordering::Relaxed)
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(crate) enum WindowRole {
    #[default]
    Application,
    Popup,
    ShellPending,
    Background,
    Overlay,
    VfxOverlay,
    SessionSelector,
    Lockscreen,
}

#[derive(Default)]
struct RoleState(Cell<WindowRole>);

#[derive(Default)]
struct ShellPlacement(RefCell<Option<(Output, Rectangle<i32, Logical>)>>);

#[derive(Clone, Copy)]
struct WindowAnimationTransform {
    origin: Point<i32, Physical>,
    scale: Scale<f64>,
    offset: Point<i32, Physical>,
    opacity: f32,
    /// The animated frame's top-left and the un-animated frame size in physical pixels, to scale a copy about the animated frame's centre.
    animated_location: Point<i32, Physical>,
    frame_physical: (f64, f64),
}

impl WindowAnimationTransform {
    fn for_output(
        animation: crate::shell::ssd::WindowAnimation,
        now: Instant,
        frame_size: smithay::utils::Size<i32, Logical>,
        outer_location: Point<i32, Physical>,
        scale: Scale<f64>,
        output_origin: Point<i32, Logical>,
    ) -> Self {
        let (animated_rect, opacity) = animation.frame(now);
        let sx = animated_rect.size.w / frame_size.w.max(1) as f64;
        let sy = animated_rect.size.h / frame_size.h.max(1) as f64;
        let animated_location = (Point::from(animated_rect.loc) - output_origin.to_f64())
            .to_physical_precise_round(scale);
        Self {
            origin: outer_location,
            scale: Scale::from((sx, sy)),
            offset: animated_location - outer_location,
            opacity,
            animated_location,
            frame_physical: (frame_size.w as f64 * scale.x, frame_size.h as f64 * scale.y),
        }
    }

    /// The same transform with the frame scaled by `factor` about its own centre (one sample of the zoom blur).
    fn ghost(&self, factor: f64) -> Self {
        let (width, height) = (self.frame_physical.0 * self.scale.x, self.frame_physical.1 * self.scale.y);
        let (centre_x, centre_y) = (self.animated_location.x as f64 + width / 2.0, self.animated_location.y as f64 + height / 2.0);
        let top_left = Point::<i32, Physical>::from(((centre_x - width * factor / 2.0).round() as i32, (centre_y - height * factor / 2.0).round() as i32));
        Self {
            scale: Scale::from((self.scale.x * factor, self.scale.y * factor)),
            offset: top_left - self.origin,
            ..*self
        }
    }
}

/// The copies a window is drawn as. Normally one. With zoom blur, seven copies from (1 - blur) to (1 + blur) of the animated size. The copy
/// drawn i-th from the bottom has weight 1/i, which makes the stack an equal-weight average of all seven (a radial blur, not a fade). The
/// list is ordered top first, the way the render list is. The weight multiplies the copy's alpha.
fn zoom_blur_variants(base: Option<WindowAnimationTransform>, blur: f32) -> Vec<(Option<WindowAnimationTransform>, f32)> {
    let Some(base) = base else { return vec![(None, 1.0)]; };
    if blur < 0.004 {
        return vec![(Some(base), 1.0)];
    }
    const COPIES: usize = 7;
    let mut variants = Vec::with_capacity(COPIES);
    for i in 0..COPIES {
        let factor = 1.0 + blur as f64 * ((i as f64 / (COPIES - 1) as f64) * 2.0 - 1.0);
        variants.push((Some(base.ghost(factor)), 1.0 / (i + 1) as f32));
    }
    variants.reverse();
    variants
}

/// Name of the program that owns a Wayland client connection (the executable's file name), cached per client.
/// Interpreters and launchers are ignored because their name says nothing about the application.
fn client_program_name(surface: &WlSurface) -> Option<String> {
    use smithay::reexports::wayland_server::{backend::ClientId, DisplayHandle, Resource};
    use std::{collections::HashMap, sync::{Mutex, OnceLock}};
    static CACHE: OnceLock<Mutex<HashMap<ClientId, Option<String>>>> = OnceLock::new();

    let client = surface.client()?;
    let mut cache = CACHE.get_or_init(Default::default).lock().ok()?;
    if cache.len() > 256 {
        cache.clear();
    }
    cache
        .entry(client.id())
        .or_insert_with(|| {
            let display = DisplayHandle::from(surface.handle().upgrade()?);
            let pid = client.get_credentials(&display).ok()?.pid;
            let executable = std::fs::read_link(format!("/proc/{pid}/exe")).ok()?;
            let name = executable.file_name()?.to_str()?.trim_end_matches(" (deleted)").to_string();
            const IGNORED: [&str; 12] = ["dotnet", "python", "python3", "java", "node", "bash", "sh", "env", "wine", "wine64", "electron", "mono"];
            (!name.is_empty() && !IGNORED.contains(&name.as_str())).then_some(name)
        })
        .clone()
}

impl WindowElement {
    pub(crate) fn shell_output(&self) -> Option<Output> {
        self.user_data().get::<ShellPlacement>()
            .and_then(|placement| placement.0.borrow().as_ref().map(|(output, _)| output.clone()))
    }

    pub(crate) fn place_shell_on(&self, output: &Output, geometry: Rectangle<i32, Logical>) -> bool {
        self.user_data().insert_if_missing(ShellPlacement::default);
        let mut placement = self.user_data().get::<ShellPlacement>().unwrap().0.borrow_mut();
        if placement.as_ref().is_some_and(|(previous, bounds)| previous == output && *bounds == geometry) {
            return false;
        }
        *placement = Some((output.clone(), geometry));
        true
    }

    pub(crate) fn role(&self) -> WindowRole {
        self.user_data().get::<RoleState>().map(|state| state.0.get()).unwrap_or_default()
    }

    pub(crate) fn set_role(&self, role: WindowRole) {
        self.user_data().insert_if_missing(RoleState::default);
        self.user_data().get::<RoleState>().unwrap().0.set(role);
        // Authentication and shell surfaces never have compositor app
        // chrome, even if an earlier xdg-decoration configure arrived before
        // their title identified their role.
        if role != WindowRole::Application {
            self.decoration_state().is_ssd = false;
        }
    }

    pub(crate) fn is_popup(&self) -> bool { self.role() == WindowRole::Popup }
    pub(crate) fn accepts_keyboard_focus(&self) -> bool {
        if self.is_popup() {
            return false;
        }
        #[cfg(feature = "xwayland")]
        if let Some(surface) = self.0.x11_surface() {
            if surface.is_override_redirect()
                || surface.input_model() == smithay::xwayland::xwm::WmInputModel::None
            {
                return false;
            }
        }
        true
    }
    pub(crate) fn is_shell_overlay(&self) -> bool { self.role() == WindowRole::Overlay }
    pub(crate) fn is_vfx_overlay(&self) -> bool { self.role() == WindowRole::VfxOverlay }
    pub(crate) fn is_session_selector(&self) -> bool { self.role() == WindowRole::SessionSelector }
    pub(crate) fn is_lockscreen(&self) -> bool { self.role() == WindowRole::Lockscreen }
    pub(crate) fn is_welcomer(&self) -> bool { self.window_title().starts_with("Voltrix Welcomer") }
    pub(crate) fn is_authentication_surface(&self) -> bool {
        matches!(self.role(), WindowRole::SessionSelector | WindowRole::Lockscreen)
            || is_authentication_title(&self.window_title())
    }
    pub(crate) fn is_shell_surface(&self) -> bool {
        matches!(self.role(), WindowRole::ShellPending | WindowRole::Background | WindowRole::Overlay | WindowRole::VfxOverlay | WindowRole::SessionSelector | WindowRole::Lockscreen)
    }
    pub(crate) fn window_app_metadata(&self) -> (String, String) {
        let (app_id, window_title) = match self.0.underlying_surface() {
            WindowSurface::Wayland(surface) => {
                let (app_id, title) = smithay::wayland::compositor::with_states(
                    surface.wl_surface(),
                    |states| {
                        states
                            .data_map
                            .get::<smithay::wayland::shell::xdg::XdgToplevelSurfaceData>()
                            .and_then(|data| data.lock().ok())
                            .map(|data| (data.app_id.clone().unwrap_or_default(), data.title.clone().unwrap_or_default()))
                    },
                )
                .unwrap_or_default();
                // Some toolkits (Avalonia on Wayland) cannot announce an application id. Without one the dock would treat
                // every window title as a different application, so windows of one app could never be grouped.
                let app_id = if app_id.trim().is_empty() {
                    client_program_name(surface.wl_surface()).unwrap_or(app_id)
                } else {
                    app_id
                };
                (app_id, title)
            }
            #[cfg(feature = "xwayland")]
            WindowSurface::X11(surface) => (surface.class(), surface.title()),
        };
        let label_source = if app_id.trim().is_empty() { &window_title } else { &app_id };
        let short_name = label_source
            .rsplit(['.', '/'])
            .next()
            .unwrap_or("Untitled")
            .trim_end_matches(".desktop");
        let mut chars = short_name.chars();
        let app_name = chars.next().map_or_else(
            || "Untitled".to_string(),
            |first| format!("{}{}", first.to_uppercase(), chars.as_str()),
        );
        let icon_lookup = if app_id.trim().is_empty() { &window_title } else { &app_id };
        let title = if window_title.trim().is_empty() { app_name } else { window_title.clone() };
        (icon_lookup.clone(), title)
    }

    /// Return the unmodified Wayland title used for per-display shell routing.
    /// `window_app_metadata().1` is intentionally a shortened app label and
    /// drops title suffixes such as `[1]`.
    /// A dialog/popup-like window that is transient for another window of the same client.
    pub(crate) fn is_transient_window(&self) -> bool {
        match self.0.underlying_surface() {
            WindowSurface::Wayland(surface) => surface.parent().is_some(),
            #[cfg(feature = "xwayland")]
            WindowSurface::X11(surface) => surface.is_transient_for().is_some(),
        }
    }

    pub(crate) fn is_fullscreen_window(&self) -> bool {
        if self.window_title().trim().eq_ignore_ascii_case("Media viewer") {
            return true;
        }
        match self.0.underlying_surface() {
            WindowSurface::Wayland(surface) => surface.with_pending_state(|s| {
                s.states.contains(
                    smithay::reexports::wayland_protocols::xdg::shell::server::xdg_toplevel::State::Fullscreen,
                )
            }),
            #[cfg(feature = "xwayland")]
            WindowSurface::X11(surface) => surface.is_fullscreen(),
        }
    }

    pub(crate) fn window_title(&self) -> String {
        match self.0.underlying_surface() {
            WindowSurface::Wayland(surface) => smithay::wayland::compositor::with_states(
                surface.wl_surface(),
                |states| {
                    states.data_map.get::<smithay::wayland::shell::xdg::XdgToplevelSurfaceData>()
                        .and_then(|data| data.lock().ok())
                        .and_then(|data| data.title.clone())
                        .unwrap_or_default()
                },
            ),
            #[cfg(feature = "xwayland")]
            WindowSurface::X11(surface) => surface.title(),
        }
    }

    pub(crate) fn output_focus_order(&self, output_name: &str) -> u64 {
        self.decoration_state().output_focus_order.get(output_name).copied().unwrap_or(0)
    }

    pub(crate) fn set_output_hovered(&self, output_name: &str, hovered: bool) {
        let mut state = self.decoration_state();
        if hovered {
            state.output_hovered.insert(output_name.to_owned());
        } else {
            state.output_hovered.remove(output_name);
        }
    }

    pub fn surface_under(
        &self,
        location: Point<f64, Logical>,
        window_type: WindowSurfaceType,
    ) -> Option<(PointerFocusTarget, Point<i32, Logical>)> {
        let (is_ssd, is_extended) = if self.role() == WindowRole::Application && !self.is_authentication_surface() {
            let state = self.decoration_state();
            (state.is_ssd, !state.is_ssd && state.extended_titlebar)
        } else {
            (false, false)
        };
        if is_ssd || is_extended {
            let mut frame_geometry = SpaceElement::geometry(&self.0);
            if is_ssd {
                frame_geometry.size.h += HEADER_BAR_HEIGHT;
            }
            let w = frame_geometry.size.w as f64;
            let h = frame_geometry.size.h as f64;
            if location.x < 0.0 || location.y < 0.0 || location.x >= w || location.y >= h {
                return None;
            }
            let border = 4.0;
            let on_resize_edge = location.x < border
                || location.x >= w - border
                || location.y < border
                || location.y >= h - border;
            let on_frame = if is_ssd {
                location.y < HEADER_BAR_HEIGHT as f64 || on_resize_edge
            } else {
                // Extended titlebar: only the overlaid top-right OS caption buttons
                // and 4px resize borders go to SSD; the rest of the titlebar goes to the app.
                (location.y < HEADER_BAR_HEIGHT as f64 && location.x >= w - OVERLAY_CONTROLS_WIDTH as f64)
                    || on_resize_edge
            };
            if on_frame {
                // The pointer/touch machinery subtracts this focus origin
                // from global coordinates before delivering them to SSD.
                // Returning the hit position here collapsed every frame
                // event to (0, 0), which made title-bar presses resize from
                // the top-left corner.
                return Some((PointerFocusTarget::SSD(SSD(self.clone())), Point::default()));
            }
        }
        let offset = if is_ssd {
            Point::from((0, HEADER_BAR_HEIGHT))
        } else {
            Point::default()
        };

        let surface_under = self.0.surface_under(location - offset.to_f64(), window_type);
        let (under, loc) = match self.0.underlying_surface() {
            WindowSurface::Wayland(_) => {
                surface_under.map(|(surface, loc)| (PointerFocusTarget::WlSurface(surface), loc))
            }
            #[cfg(feature = "xwayland")]
            WindowSurface::X11(s) => {
                surface_under.map(|(_, loc)| (PointerFocusTarget::X11Surface(s.clone()), loc))
            }
        }?;
        Some((under, loc + offset))
    }

    pub fn with_surfaces<F>(&self, processor: F)
    where
        F: FnMut(&WlSurface, &WlSurfaceData),
    {
        self.0.with_surfaces(processor);
    }

    pub fn send_frame<T, F>(
        &self,
        output: &Output,
        time: T,
        throttle: Option<Duration>,
        primary_scan_out_output: F,
    ) where
        T: Into<Duration>,
        F: FnMut(&WlSurface, &WlSurfaceData) -> Option<Output> + Copy,
    {
        self.0.send_frame(output, time, throttle, primary_scan_out_output)
    }

    pub fn send_dmabuf_feedback<'a, P, F>(
        &self,
        output: &Output,
        primary_scan_out_output: P,
        select_dmabuf_feedback: F,
    ) where
        P: FnMut(&WlSurface, &WlSurfaceData) -> Option<Output> + Copy,
        F: Fn(&WlSurface, &WlSurfaceData) -> &'a DmabufFeedback + Copy,
    {
        self.0
            .send_dmabuf_feedback(output, primary_scan_out_output, select_dmabuf_feedback)
    }

    pub fn take_presentation_feedback<F1, F2>(
        &self,
        output_feedback: &mut OutputPresentationFeedback,
        primary_scan_out_output: F1,
        presentation_feedback_flags: F2,
    ) where
        F1: FnMut(&WlSurface, &WlSurfaceData) -> Option<Output> + Copy,
        F2: FnMut(&WlSurface, &WlSurfaceData) -> wp_presentation_feedback::Kind + Copy,
    {
        self.0.take_presentation_feedback(
            output_feedback,
            primary_scan_out_output,
            presentation_feedback_flags,
        )
    }

    #[cfg(feature = "xwayland")]
    #[inline]
    pub fn is_x11(&self) -> bool {
        self.0.is_x11()
    }

    #[inline]
    pub fn is_wayland(&self) -> bool {
        self.0.is_wayland()
    }

    #[inline]
    pub fn wl_surface(&self) -> Option<Cow<'_, WlSurface>> {
        self.0.wl_surface()
    }

    #[inline]
    pub fn user_data(&self) -> &UserDataMap {
        self.0.user_data()
    }
}

impl IsAlive for WindowElement {
    #[inline]
    fn alive(&self) -> bool {
        self.0.alive()
    }
}

#[derive(Debug, Clone, PartialEq)]
pub struct SSD(WindowElement);

impl IsAlive for SSD {
    #[inline]
    fn alive(&self) -> bool {
        self.0.alive()
    }
}

impl SSD {
    fn cursor_icon(&self, location: Point<f64, Logical>) -> CursorIcon {
        // Read the client window geometry directly. The WindowElement wrapper
        // borrows its decoration RefCell to account for the added title bar,
        // and cursor hit testing can run while that state is already borrowed.
        let geometry = SpaceElement::geometry(&self.0.0);
        let is_ssd = self.0.decoration_state().is_ssd;
        let width = geometry.size.w as f64;
        let height = (geometry.size.h + if is_ssd { HEADER_BAR_HEIGHT } else { 0 }) as f64;
        let border = 4.0;
        let left = location.x >= 0.0 && location.x < border;
        let right = location.x >= width - border && location.x < width;
        let top = location.y >= 0.0 && location.y < border;
        let bottom = location.y >= height - border && location.y < height;

        match (left, right, top, bottom) {
            (true, _, true, _) | (_, true, _, true) => CursorIcon::NwseResize,
            (_, true, true, _) | (true, _, _, true) => CursorIcon::NeswResize,
            (true, _, _, _) | (_, true, _, _) => CursorIcon::EwResize,
            (_, _, true, _) | (_, _, _, true) => CursorIcon::NsResize,
            _ => CursorIcon::Default,
        }
    }
}

impl WaylandFocus for SSD {
    #[inline]
    fn wl_surface(&self) -> Option<Cow<'_, WlSurface>> {
        self.0.wl_surface()
    }
}

impl<BackendData: Backend> PointerTarget<AnvilState<BackendData>> for SSD {
    fn enter(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        event: &MotionEvent,
    ) {
        let cursor_icon = self.cursor_icon(event.location);
        let mut state = self.0.decoration_state();
        if state.is_ssd || state.extended_titlebar {
            state.header_bar.pointer_enter(event.location);
            data.cursor_status = CursorImageStatus::Named(cursor_icon);
        }
    }
    fn motion(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        event: &MotionEvent,
    ) {
        let cursor_icon = self.cursor_icon(event.location);
        let mut state = self.0.decoration_state();
        if state.is_ssd || state.extended_titlebar {
            state.header_bar.pointer_enter(event.location);
            data.cursor_status = CursorImageStatus::Named(cursor_icon);
        }
    }
    fn relative_motion(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &RelativeMotionEvent,
    ) {
    }
    fn button(
        &self,
        seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        event: &ButtonEvent,
    ) {
        if event.state == ButtonState::Pressed && event.button == 0x110 {
            // Release the decoration RefCell borrow before dispatching the
            // click. The handler may query the window geometry, which also
            // reads decoration state through `WindowElement::bbox`.
            let header_bar = {
                let decoration = self.0.decoration_state();
                (decoration.is_ssd || decoration.extended_titlebar).then(|| decoration.header_bar.clone())
            };
            if let Some(header_bar) = header_bar {
                header_bar.clicked(seat, data, &self.0, event.serial);
            }
        } else if event.state == ButtonState::Pressed && event.button == 0x111 {
            // Never call `data.pointer.current_location()` inside `PointerTarget::button`:
            // Smithay's `PointerHandle::button` already holds the pointer mutex on this thread,
            // so calling `current_location()` self-deadlocks the entire compositor.
            let local_loc = {
                let decoration = self.0.decoration_state();
                let controls_start = (decoration.header_bar.width as i32 - OVERLAY_CONTROLS_WIDTH).max(0) as f64;
                decoration
                    .is_ssd
                    .then_some(decoration.header_bar.pointer_loc)
                    .flatten()
                    .filter(|loc| {
                        loc.y >= 4.0
                            && loc.y < HEADER_BAR_HEIGHT as f64
                            && loc.x >= 4.0
                            && loc.x < controls_start
                    })
            };
            if let Some(local_loc) = local_loc {
                let origin = data
                    .space
                    .element_location(&self.0)
                    .unwrap_or_default()
                    .to_f64();
                data.open_window_titlebar_menu(&self.0, origin + local_loc);
            }
        }
    }
    fn axis(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _frame: AxisFrame,
    ) {
    }
    fn frame(&self, _seat: &Seat<AnvilState<BackendData>>, _data: &mut AnvilState<BackendData>) {}
    fn leave(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        _serial: Serial,
        _time: InputTime,
    ) {
        let mut state = self.0.decoration_state();
        if state.is_ssd || state.extended_titlebar {
            state.header_bar.pointer_leave();
        }
        data.cursor_status = CursorImageStatus::default_named();
    }
    fn gesture_swipe_begin(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &GestureSwipeBeginEvent,
    ) {
    }
    fn gesture_swipe_update(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &GestureSwipeUpdateEvent,
    ) {
    }
    fn gesture_swipe_end(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &GestureSwipeEndEvent,
    ) {
    }
    fn gesture_pinch_begin(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &GesturePinchBeginEvent,
    ) {
    }
    fn gesture_pinch_update(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &GesturePinchUpdateEvent,
    ) {
    }
    fn gesture_pinch_end(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &GesturePinchEndEvent,
    ) {
    }
    fn gesture_hold_begin(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &GestureHoldBeginEvent,
    ) {
    }
    fn gesture_hold_end(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &GestureHoldEndEvent,
    ) {
    }
}

impl<BackendData: Backend> TouchTarget<AnvilState<BackendData>> for SSD {
    fn down(
        &self,
        seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        event: &smithay::input::touch::DownEvent,
    ) {
        let cursor_icon = self.cursor_icon(event.location);
        let mut state = self.0.decoration_state();
        if state.is_ssd {
            state.header_bar.pointer_enter(event.location);
            data.cursor_status = CursorImageStatus::Named(cursor_icon);
            state.header_bar.touch_down(seat, data, &self.0, event.serial);
        }
    }

    fn up(
        &self,
        seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        _event: &smithay::input::touch::UpEvent,
    ) {
        let mut state = self.0.decoration_state();
        if state.is_ssd {
            state.header_bar.touch_up(seat, data, &self.0);
        }
    }

    fn motion(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        event: &smithay::input::touch::MotionEvent,
    ) {
        let cursor_icon = self.cursor_icon(event.location);
        let mut state = self.0.decoration_state();
        if state.is_ssd {
            state.header_bar.pointer_enter(event.location);
            data.cursor_status = CursorImageStatus::Named(cursor_icon);
        }
    }

    fn frame(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _marker: FrameMarker,
    ) {
    }

    fn cancel(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _marker: FrameMarker,
    ) {
    }

    fn shape(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &smithay::input::touch::ShapeEvent,
    ) {
    }

    fn orientation(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _event: &smithay::input::touch::OrientationEvent,
    ) {
    }

    fn last_frame(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
    ) -> Option<FrameMarker> {
        // It would be more correct to store the marker on frame and cancel,
        // but since we're ignoring those anyway, no need for the added complexity.
        None
    }
}

impl<BackendData: Backend> TabletToolTarget<AnvilState<BackendData>> for SSD {
    fn proximity_in(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _tool_descriptor: &smithay::backend::input::TabletToolDescriptor,
        _tablet: &smithay::input::tablet::Tablet,
        _serial: Serial,
    ) {
    }

    fn proximity_out(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _tool_descriptor: &smithay::backend::input::TabletToolDescriptor,
    ) {
        let mut state = self.0.decoration_state();
        if state.is_ssd {
            state.header_bar.pointer_leave();
        }
    }

    fn down(
        &self,
        seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        _tool_descriptor: &smithay::backend::input::TabletToolDescriptor,
        event: &smithay::input::tablet::tool::DownEvent,
    ) {
        let mut state = self.0.decoration_state();
        if state.is_ssd {
            state.header_bar.touch_down(seat, data, &self.0, event.serial);
        }
    }

    fn up(
        &self,
        seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        _tool_descriptor: &smithay::backend::input::TabletToolDescriptor,
        _event: &smithay::input::tablet::tool::UpEvent,
    ) {
        let mut state = self.0.decoration_state();
        if state.is_ssd {
            state.header_bar.touch_up(seat, data, &self.0);
        }
    }

    fn motion(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        _tool_descriptor: &smithay::backend::input::TabletToolDescriptor,
        event: &smithay::input::tablet::tool::MotionEvent,
    ) {
        let cursor_icon = self.cursor_icon(event.location);
        let mut state = self.0.decoration_state();
        if state.is_ssd {
            state.header_bar.pointer_enter(event.location);
            data.cursor_status = CursorImageStatus::Named(cursor_icon);
        }
    }

    fn button(
        &self,
        seat: &Seat<AnvilState<BackendData>>,
        data: &mut AnvilState<BackendData>,
        _tool_descriptor: &smithay::backend::input::TabletToolDescriptor,
        event: &smithay::input::tablet::tool::ButtonEvent,
    ) {
        let header_bar = {
            let decoration = self.0.decoration_state();
            decoration.is_ssd.then(|| decoration.header_bar.clone())
        };
        if let Some(header_bar) = header_bar {
            header_bar.clicked(seat, data, &self.0, event.serial);
        }
    }

    fn axis(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _tool_descriptor: &smithay::backend::input::TabletToolDescriptor,
        _frame: smithay::input::tablet::tool::AxisFrame,
    ) {
    }

    fn frame(
        &self,
        _seat: &Seat<AnvilState<BackendData>>,
        _data: &mut AnvilState<BackendData>,
        _tool_descriptor: &smithay::backend::input::TabletToolDescriptor,
        _time: InputTime,
    ) {
    }
}

impl SpaceElement for WindowElement {
    fn geometry(&self) -> Rectangle<i32, Logical> {
        let mut geo = SpaceElement::geometry(&self.0);
        if self.decoration_state().is_ssd {
            geo.size.h += HEADER_BAR_HEIGHT;
        }
        geo
    }
    fn bbox(&self) -> Rectangle<i32, Logical> {
        let mut bbox = SpaceElement::bbox(&self.0);
        if self.decoration_state().is_ssd {
            bbox.size.h += HEADER_BAR_HEIGHT;
        }
        bbox
    }
    fn is_in_input_region(&self, point: &Point<f64, Logical>) -> bool {
        if self.decoration_state().is_ssd {
            point.y < HEADER_BAR_HEIGHT as f64
                || SpaceElement::is_in_input_region(
                    &self.0,
                    &(*point - Point::from((0.0, HEADER_BAR_HEIGHT as f64))),
                )
        } else {
            SpaceElement::is_in_input_region(&self.0, point)
        }
    }
    fn z_index(&self) -> u8 {
        match self.role() {
            WindowRole::Background | WindowRole::ShellPending => 0,
            WindowRole::Overlay | WindowRole::VfxOverlay => 250,
            WindowRole::SessionSelector => 255,
            WindowRole::Lockscreen => 255,
            WindowRole::Popup => 200,
            // Pinned to top: draws and takes input above other apps, whatever was focused last.
            WindowRole::Application if self.decoration_state().pinned_top => 150,
            WindowRole::Application => 100,
        }
    }

    fn set_activate(&self, activated: bool) {
        let mut state = self.decoration_state();
        state.is_active = activated;
        if activated {
            let order = next_output_focus_order();
            for focus_order in state.output_focus_order.values_mut() {
                *focus_order = order;
            }
        }
        SpaceElement::set_activate(&self.0, activated);
    }
    fn output_enter(&self, output: &Output, overlap: Rectangle<i32, Logical>) {
        let mut state = self.decoration_state();
        let active = state.is_active;
        let entry = state.output_focus_order.entry(output.name());
        if let std::collections::hash_map::Entry::Vacant(entry) = entry {
            entry.insert(if active { next_output_focus_order() } else { 0 });
        }
        SpaceElement::output_enter(&self.0, output, overlap);
    }
    fn output_leave(&self, output: &Output) {
        SpaceElement::output_leave(&self.0, output);
    }
    #[profiling::function]
    fn refresh(&self) {
        SpaceElement::refresh(&self.0);
    }
}

render_elements!(
    pub WindowBaseRenderElement<R> where R: ImportAll + ImportMem;
    Window=WaylandSurfaceRenderElement<R>,
    Decoration=SolidColorRenderElement,
    Avalonia=MemoryRenderBufferRenderElement<R>,
);

impl<R: Renderer> std::fmt::Debug for WindowBaseRenderElement<R> {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Window(arg0) => f.debug_tuple("Window").field(arg0).finish(),
            Self::Decoration(arg0) => f.debug_tuple("Decoration").field(arg0).finish(),
            Self::Avalonia(arg0) => f.debug_tuple("Avalonia").field(arg0).finish(),
            Self::_GenericCatcher(arg0) => f.debug_tuple("_GenericCatcher").field(arg0).finish(),
        }
    }
}

render_elements!(
    pub WindowRenderElement<R> where R: ImportAll + ImportMem;
    Base=WindowBaseRenderElement<R>,
    Rounded=UniqueRenderElement<CropRenderElement<WindowBaseRenderElement<R>>>,
    Animated=UniqueRenderElement<RelocateRenderElement<RescaleRenderElement<CropRenderElement<WindowBaseRenderElement<R>>>>>,
);

#[derive(Debug)]
struct UniqueRenderElement<E> {
    id: Id,
    inner: E,
    alpha: f32,
}

impl<E: Element> UniqueRenderElement<E> {
    fn new(inner: E, alpha: f32) -> Self {
        Self { id: Id::new(), inner, alpha }
    }
}

impl<E: Element> Element for UniqueRenderElement<E> {
    fn id(&self) -> &Id { &self.id }
    fn current_commit(&self) -> CommitCounter { self.inner.current_commit() }
    fn src(&self) -> Rectangle<f64, smithay::utils::Buffer> { self.inner.src() }
    fn transform(&self) -> smithay::utils::Transform { self.inner.transform() }
    fn geometry(&self, scale: Scale<f64>) -> Rectangle<i32, Physical> { self.inner.geometry(scale) }
    fn damage_since(&self, scale: Scale<f64>, commit: Option<CommitCounter>) -> DamageSet<i32, Physical> {
        self.inner.damage_since(scale, commit)
    }
    fn opaque_regions(&self, scale: Scale<f64>) -> OpaqueRegions<i32, Physical> {
        if self.alpha >= 1.0 { self.inner.opaque_regions(scale) } else { OpaqueRegions::default() }
    }
    fn alpha(&self) -> f32 { self.inner.alpha() * self.alpha }
    fn kind(&self) -> smithay::backend::renderer::element::Kind { self.inner.kind() }
    fn is_framebuffer_effect(&self) -> bool { self.inner.is_framebuffer_effect() }
}

impl<R, E> RenderElement<R> for UniqueRenderElement<E>
where
    R: Renderer,
    E: RenderElement<R>,
{
    fn draw(
        &self,
        frame: &mut R::Frame<'_, '_>,
        src: Rectangle<f64, smithay::utils::Buffer>,
        dst: Rectangle<i32, Physical>,
        damage: &[Rectangle<i32, Physical>],
        opaque_regions: &[Rectangle<i32, Physical>],
        cache: Option<&smithay::utils::user_data::UserDataMap>,
    ) -> Result<(), R::Error> {
        self.inner.draw(frame, src, dst, damage, opaque_regions, cache)
    }

    fn underlying_storage(&self, renderer: &mut R) -> Option<smithay::backend::renderer::element::UnderlyingStorage<'_>> {
        self.inner.underlying_storage(renderer)
    }

    fn capture_framebuffer(
        &self,
        frame: &mut R::Frame<'_, '_>,
        src: Rectangle<f64, smithay::utils::Buffer>,
        dst: Rectangle<i32, Physical>,
        cache: &smithay::utils::user_data::UserDataMap,
    ) -> Result<(), R::Error> {
        self.inner.capture_framebuffer(frame, src, dst, cache)
    }
}

impl<R: Renderer> std::fmt::Debug for WindowRenderElement<R> {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Base(element) => f.debug_tuple("Base").field(element).finish(),
            Self::Rounded(element) => f.debug_tuple("Rounded").field(element).finish(),
            Self::Animated(element) => f.debug_tuple("Animated").field(element).finish(),
            Self::_GenericCatcher(element) => f.debug_tuple("_GenericCatcher").field(element).finish(),
        }
    }
}

impl<R> AsRenderElements<R> for WindowElement
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Texture + Send + 'static,
{
    type RenderElement = WindowRenderElement<R>;

    fn render_elements<C: From<Self::RenderElement>>(
        &self,
        renderer: &mut R,
        location: Point<i32, Physical>,
        scale: Scale<f64>,
        alpha: f32,
    ) -> Vec<C> {
        self.render_elements_with_output_origin(renderer, location, scale, alpha, Point::from((0, 0)), None)
    }
}

impl WindowElement {
    /// Render a window whose coordinates are relative to an output-local
    /// viewport. Animation rectangles are stored in desktop-global logical
    /// coordinates, so the output origin must be restored when the first
    /// drawable frame starts its launch animation.
    pub(crate) fn render_elements_with_output_origin<R, C>(
        &self,
        renderer: &mut R,
        location: Point<i32, Physical>,
        scale: Scale<f64>,
        alpha: f32,
        output_origin: Point<i32, Logical>,
        output_focus_order: Option<(&str, u64)>,
    ) -> Vec<C>
    where
        R: Renderer + ImportAll + ImportMem,
        R::TextureId: Clone + Texture + Send + 'static,
        C: From<WindowRenderElement<R>>,
    {
        // The compositor is drawing this window bent into its funnel from a copy (udev::update_window_warps).
        if crate::render::is_warped(self.decoration_state().frame_id) { return Vec::new(); }
        let window_geo = SpaceElement::geometry(&self.0);
        let (app_id, window_title) = self.window_app_metadata();
        let is_shell_or_auth_surface = self.role() != WindowRole::Application
            || is_authentication_title(&window_title);
        let (is_ssd, is_extended) = if is_shell_or_auth_surface {
            (false, false)
        } else {
            let state = self.decoration_state();
            (state.is_ssd, !state.is_ssd && state.extended_titlebar)
        };

        // Protocol creation/empty commits precede the first drawable buffer.
        // Keep the launch animation pending until content can be drawn, then
        // render that first frame through the same animated path as later frames.
        let launch_pending = { self.decoration_state().launch_animation_pending };
        if launch_pending && !is_shell_or_auth_surface {
            let content: Vec<WindowBaseRenderElement<R>> = AsRenderElements::render_elements(
                &self.0, renderer, location, scale, alpha,
            );
            if content.is_empty() { return Vec::new(); }
            let target = Rectangle::new(
                location.to_f64().to_logical(scale).to_i32_round() + window_geo.loc + output_origin,
                (window_geo.size.w, window_geo.size.h + if is_ssd { HEADER_BAR_HEIGHT } else { 0 }).into(),
            );
            {
                let mut state = self.decoration_state();
                state.launch_animation_pending = false;
            }
            self.start_launch_animation(target, output_origin);
        }
        // The desktop shell owns its panel shapes. Keep its surface intact:
        // slicing it into rounded window bands repeats texture imports and
        // defeats damage tracking for every panel animation.
        // Client-drawn app windows (Chromium/Electron/CEF with their own frame, e.g. Claude Desktop) are neither
        // SSD nor extended-titlebar, so they used to take the fast path below and got no rounding or outline.
        // In Rounded theme send plain applications through the decorated path too.
        // Only real, titled, non-fullscreen applications get the rounded frame. Untitled surfaces are menus/dropdowns/
        // viewers, and fullscreen windows must stay square and untouched.
        let is_client_drawn_app = !is_shell_or_auth_surface
            && !is_ssd
            && !is_extended
            && is_rounded_theme_enabled()
            && !window_title.trim().is_empty()
            && !self.is_fullscreen_window()
            && !self.is_transient_window();
        if !is_ssd && !is_extended && !is_client_drawn_app && (self.decoration_state().animation.is_none() || is_shell_or_auth_surface) {
            let mut elements: Vec<WindowBaseRenderElement<R>> = AsRenderElements::render_elements(
                &self.0, renderer, location, scale, alpha,
            );
            // Un-decorated application windows use this fast path during
            // normal rendering. XDG popups (dialogs, menus, and their
            // subsurface overlays) are managed separately from the toplevel
            // surface tree. Render them before the parent because earlier
            // elements are drawn on top in this compositor.
            let mut popup_elements = Vec::new();
            if let WindowSurface::Wayland(surface) = self.0.underlying_surface() {
                for (popup, popup_offset) in
                    smithay::desktop::PopupManager::popups_for_surface(surface.wl_surface())
                {
                    let offset = (window_geo.loc + popup_offset - popup.geometry().loc)
                        .to_physical_precise_round(scale);
                    let popup_render_elements = render_elements_from_surface_tree::<
                        R,
                        WaylandSurfaceRenderElement<R>,
                    >(
                        renderer,
                        popup.wl_surface(),
                        location + offset,
                        scale,
                        alpha,
                        Kind::Unspecified,
                    );
                    popup_elements.extend(
                        popup_render_elements
                            .into_iter()
                            .map(WindowBaseRenderElement::Window),
                    );
                }
            }
            popup_elements.extend(elements);
            return popup_elements.into_iter()
                .map(|element| C::from(WindowRenderElement::Base(element)))
                .collect();
        }
        // Space passes the surface origin: mapped location minus geometry.loc.
        // Client shadows lie outside geometry; frame and clipping start at the
        // visible geometry origin, while buffer rendering keeps its own origin.
        let outer_location = location + window_geo.loc.to_physical_precise_round(scale);
        let (header_bar, outline_buffers) = {
            let mut state = self.decoration_state();
            if is_ssd || is_extended {
                let frame_id = state.frame_id;
                state.header_bar.redraw(window_geo.size.w as u32, frame_id, &app_id, &window_title);
            }
            let full_height = window_geo.size.h + if is_ssd { HEADER_BAR_HEIGHT } else { 0 };
            let output_active = output_focus_order.is_some_and(|(output_name, active_order)| {
                active_order > 0 && state.output_focus_order.get(output_name) == Some(&active_order)
            });
            let output_hovered = output_focus_order.is_some_and(|(output_name, _)| {
                state.output_hovered.contains(output_name)
            });
            let active = if output_focus_order.is_some_and(|(_, active_order)| active_order > 0) {
                output_active
            } else {
                state.is_active
            };
            state.outline.update(window_geo.size.w, full_height, OUTLINE_WIDTH, active, output_hovered, is_ssd || is_extended || is_client_drawn_app);
            (
                (is_ssd || is_extended).then(|| state.header_bar.clone()),
                state.outline.edges.clone(),
            )
        };

        let mut rounded = Vec::new();
        let mut surface_location = location;
        if is_ssd {
            surface_location.y += (scale.y * HEADER_BAR_HEIGHT as f64) as i32;
        }
        let frame_size: smithay::utils::Size<i32, Logical> = (
            window_geo.size.w,
            window_geo.size.h + if is_ssd { HEADER_BAR_HEIGHT } else { 0 },
        ).into();
        let animation = self.decoration_state().animation;
        let animation_transform = animation.map(|animation| {
            WindowAnimationTransform::for_output(
                animation, Instant::now(), frame_size, outer_location, scale, output_origin,
            )
        });
        let mut popup_elements = Vec::new();
        let blur = animation.map(|animation| animation.blur(Instant::now())).unwrap_or(0.0);
        let variants = zoom_blur_variants(animation_transform, blur);
        // Rounded theme outline = 4 anti-aliased corner rings + 4 straight segments BETWEEN the corners, all drawn
        // uncropped on top of the window. (Previously the straight edges were cropped by the corner staircase, which
        // made them 1-2px thin right where they meet the curve, and the ring was clipped on the right/bottom.)
        let w_phys = (frame_size.w as f64 * scale.x).round() as i32;
        let h_phys = (frame_size.h as f64 * scale.y).round() as i32;
        let ring_active = is_rounded_theme_enabled() && w_phys >= 48 && h_phys >= 48
            && std::env::var_os("VOLTRIX_NO_RING").is_none();
        if ring_active {
            let r = window_corner_radius(w_phys, h_phys, scale);
            let t = ((OUTLINE_WIDTH as f64 * scale.x).round() as i32).max(2);
            let color = outline_buffers[0].color();
            // Straight segments (physical x, y, w, h), overlapping the corners by 1px at each end.
            let segments = [
                (r - 1, 0, w_phys - 2 * r + 2, t),
                (r - 1, h_phys - t, w_phys - 2 * r + 2, t),
                (0, r - 1, t, h_phys - 2 * r + 2),
                (w_phys - t, r - 1, t, h_phys - 2 * r + 2),
            ];
            // Precompute symmetric anti-aliased corner arc spans (physical x, y, w, h, alpha_factor) for all 4 corners.
            let rf = r as f64;
            let r_in = (r - t).max(0) as f64;
            let mut corner_spans: Vec<(i32, i32, i32, i32, f32)> = Vec::with_capacity((r as usize) * 12);
            for k in 0..r {
                let dy = k as f64 + 0.5;
                let fx_out = (rf - (rf * rf - dy * dy).max(0.0).sqrt()).clamp(0.0, rf);
                let fx_in = (rf - (r_in * r_in - dy * dy).max(0.0).sqrt()).clamp(fx_out, rf);
                let x_start = (fx_out.floor() as i32).clamp(0, r - 1);
                let x_end = (fx_in.ceil() as i32).clamp(x_start + 1, r);
                let y_top = r - 1 - k;
                let y_bot = h_phys - r + k;
                let mut push_sym = |x: i32, w: i32, cov: f32| {
                    if w <= 0 || cov <= 0.02 { return; }
                    // TL, TR, BL, BR
                    corner_spans.push((x, y_top, w, 1, cov));
                    corner_spans.push((w_phys - x - w, y_top, w, 1, cov));
                    corner_spans.push((x, y_bot, w, 1, cov));
                    corner_spans.push((w_phys - x - w, y_bot, w, 1, cov));
                };
                if x_end - x_start == 1 {
                    let cov = (fx_in - fx_out).clamp(0.0, 1.0) as f32;
                    push_sym(x_start, 1, cov);
                } else {
                    let cov_out = ((x_start + 1) as f64 - fx_out).clamp(0.0, 1.0) as f32;
                    let cov_in = (fx_in - (x_end - 1) as f64).clamp(0.0, 1.0) as f32;
                    push_sym(x_start, 1, cov_out);
                    let mid_w = x_end - x_start - 2;
                    if mid_w > 0 {
                        push_sym(x_start + 1, mid_w, 1.0);
                    }
                    push_sym(x_end - 1, 1, cov_in);
                }
            }
            let full = Rectangle::new(outer_location, (w_phys, h_phys).into());
            for (variant, weight) in variants.iter() {
                let a = alpha * weight * variant.map(|v| v.opacity).unwrap_or(1.0);
                if a <= 0.004 { continue; }
                let mut parts: Vec<WindowBaseRenderElement<R>> = Vec::with_capacity(4 + corner_spans.len());
                for &(sx, sy, sw, sh) in segments.iter() {
                    let buf = smithay::backend::renderer::element::solid::SolidColorBuffer::new(
                        (
                            ((sw as f64 / scale.x).ceil() as i32).max(1),
                            ((sh as f64 / scale.y).ceil() as i32).max(1),
                        ),
                        color,
                    );
                    parts.push(WindowBaseRenderElement::Decoration(
                        SolidColorRenderElement::from_buffer(&buf, outer_location + Point::from((sx, sy)), scale, a, Kind::Unspecified),
                    ));
                }
                for &(sx, sy, sw, sh, cov) in corner_spans.iter() {
                    let ea = a * cov;
                    if ea <= 0.004 { continue; }
                    let buf = smithay::backend::renderer::element::solid::SolidColorBuffer::new(
                        (
                            ((sw as f64 / scale.x).ceil() as i32).max(1),
                            ((sh as f64 / scale.y).ceil() as i32).max(1),
                        ),
                        color,
                    );
                    parts.push(WindowBaseRenderElement::Decoration(
                        SolidColorRenderElement::from_buffer(&buf, outer_location + Point::from((sx, sy)), scale, ea, Kind::Unspecified),
                    ));
                }
                if variant.is_none() {
                    rounded.extend(parts.into_iter().map(WindowRenderElement::Base));
                } else {
                    rounded.extend(crop_window_elements(parts, scale, full, 1.0, *variant));
                }
            }
        }
        let regions: Vec<_> = square_window_regions(outer_location, frame_size, scale)
            .into_iter().map(|(region, coverage)| (region, coverage, variants.clone())).collect();
        for (region_index, (region, region_coverage, variants)) in regions.into_iter().enumerate() {
          for (variant_index, (variant, weight)) in variants.iter().enumerate() {
            let coverage = region_coverage * weight;
            let effective_alpha = alpha * coverage * variant.map(|v| v.opacity).unwrap_or(1.0);
            if effective_alpha <= 0.004 {
                continue;
            }
            let outline_locations = [
                outer_location,
                outer_location + Point::from((0, (frame_size.h as f64 * scale.y).round() as i32 - (OUTLINE_WIDTH as f64 * scale.y).round() as i32)),
                outer_location,
                outer_location + Point::from(((frame_size.w as f64 * scale.x).round() as i32 - (OUTLINE_WIDTH as f64 * scale.x).round() as i32, 0)),
            ];
            let mut elements = if let Some(header_bar) = &header_bar {
                if is_extended {
                    header_bar.render_overlay_controls::<R, WindowBaseRenderElement<R>>(
                        renderer, outer_location, scale, effective_alpha,
                    )
                } else {
                    AsRenderElements::<R>::render_elements::<WindowBaseRenderElement<R>>(
                        header_bar, renderer, outer_location, scale, effective_alpha,
                    )
                }
            } else {
                Vec::new()
            };
            // Keep the outline at the bottom of the input list so reverse
            // render order draws it over both the titlebar and client.
            let mut outline = Vec::new();
            for (buffer, base_location) in outline_buffers.iter().zip(outline_locations).filter(|_| !ring_active) {
                outline.push(WindowBaseRenderElement::Decoration(
                    SolidColorRenderElement::from_buffer(buffer, base_location, scale, effective_alpha, Kind::Unspecified),
                ));
            }
            outline.append(&mut elements);
            elements = outline;
            rounded.extend(crop_window_elements(elements, scale, region, coverage, *variant));
            if variant_index == 0 && region_index == 0 { if let WindowSurface::Wayland(surface) = self.0.underlying_surface() {
                for (popup, popup_offset) in smithay::desktop::PopupManager::popups_for_surface(surface.wl_surface()) {
                    let offset = (window_geo.loc + popup_offset - popup.geometry().loc)
                    .to_physical_precise_round(scale);
                    let popups = render_elements_from_surface_tree::<R, WaylandSurfaceRenderElement<R>>(
                        renderer, popup.wl_surface(), surface_location + offset, scale, effective_alpha, Kind::Unspecified,
                    );
                    popup_elements.extend(popups.into_iter().map(WindowBaseRenderElement::Window));
                }
            } }
            let toplevel_elements: Vec<WindowBaseRenderElement<R>> = if let WindowSurface::Wayland(surface) = self.0.underlying_surface() {
                render_elements_from_surface_tree::<R, WaylandSurfaceRenderElement<R>>(
                    renderer, surface.wl_surface(), surface_location, scale, effective_alpha, Kind::Unspecified,
                ).into_iter().map(WindowBaseRenderElement::Window).collect()
            } else {
                AsRenderElements::render_elements(&self.0, renderer, surface_location, scale, effective_alpha)
            };
            rounded.extend(crop_window_elements(toplevel_elements, scale, region, coverage, *variant));
          }
        }
        let mut elements = popup_elements.into_iter().map(WindowRenderElement::Base).collect::<Vec<_>>();
        elements.extend(rounded);
        elements.into_iter().map(C::from).collect()
    }
}

fn is_rounded_theme_enabled() -> bool {
    use std::sync::Mutex;
    static CACHE: Mutex<Option<(Instant, bool)>> = Mutex::new(None);
    let now = Instant::now();
    if let Ok(mut guard) = CACHE.lock() {
        if let Some((last, val)) = *guard {
            if now.duration_since(last) < Duration::from_millis(500) {
                return val;
            }
        }
        let val = std::env::var_os("HOME")
            .map(|h| std::path::PathBuf::from(h).join(".config/voltrix/theme.json"))
            .and_then(|p| std::fs::read_to_string(p).ok())
            .map(|s| !s.contains("\"sharped\""))
            .unwrap_or(true);
        *guard = Some((now, val));
        return val;
    }
    false
}

/// Logical corner radius of app windows in Rounded theme.
const WINDOW_CORNER_RADIUS: f64 = 18.0;

fn window_corner_radius(width: i32, height: i32, scale: Scale<f64>) -> i32 {
    ((WINDOW_CORNER_RADIUS * scale.x.min(scale.y)).round() as i32)
        .clamp(4, (width.min(height) / 4).max(4))
}

/// Conservative horizontal inset (physical px) per corner row: index 0 is the row next to the straight
/// side, r-1 the row at the window edge. Uses the row edge nearest the corner, so the cropped content
/// always lies inside the true circle; the AA ring (>= 2px thick) covers the gap.
fn corner_insets(r: i32) -> Vec<i32> {
    let rf = r as f64;
    (0..r)
        .map(|k| {
            let dy = (k + 1) as f64;
            (rf - (rf * rf - dy * dy).max(0.0).sqrt()).ceil() as i32
        })
        .collect()
}

thread_local! {
    static RING_CACHE: RefCell<std::collections::HashMap<(i32, i32, [u8; 4]), Vec<smithay::backend::renderer::element::memory::MemoryRenderBuffer>>> =
        RefCell::new(std::collections::HashMap::new());
}

/// Four anti-aliased quarter-ring textures (TL, TR, BL, BR), r x r px, premultiplied ARGB.
fn corner_ring_buffers(r: i32, t: i32, rgba: [f32; 4]) -> Vec<smithay::backend::renderer::element::memory::MemoryRenderBuffer> {
    use smithay::backend::{allocator::Fourcc, renderer::element::memory::MemoryRenderBuffer};
    let col = [
        (rgba[0].clamp(0.0, 1.0) * 255.0).round() as u8,
        (rgba[1].clamp(0.0, 1.0) * 255.0).round() as u8,
        (rgba[2].clamp(0.0, 1.0) * 255.0).round() as u8,
        (rgba[3].clamp(0.0, 1.0) * 255.0).round() as u8,
    ];
    let key = (r, t, col);
    if let Some(hit) = RING_CACHE.with(|c| c.borrow().get(&key).cloned()) { return hit; }
    let n = r as usize;
    // Coverage of the ring (inner radius r-t, outer radius r, centre (r,r)) per pixel, 8x8 supersampled.
    let mut cov = vec![0f32; n * n];
    let (outer, inner) = (r as f64, (r - t).max(0) as f64);
    const S: usize = 8;
    for y in 0..n {
        for x in 0..n {
            let mut hits = 0;
            for sy in 0..S {
                for sx in 0..S {
                    let px = x as f64 + (sx as f64 + 0.5) / S as f64;
                    let py = y as f64 + (sy as f64 + 0.5) / S as f64;
                    let d = ((px - outer).powi(2) + (py - outer).powi(2)).sqrt();
                    if d <= outer && d >= inner { hits += 1; }
                }
            }
            cov[y * n + x] = hits as f32 / (S * S) as f32;
        }
    }
    let make = |flip_x: bool, flip_y: bool| {
        let mut bytes = Vec::with_capacity(n * n * 4);
        for y in 0..n {
            for x in 0..n {
                let sx = if flip_x { n - 1 - x } else { x };
                let sy = if flip_y { n - 1 - y } else { y };
                let a = cov[sy * n + sx] * (col[3] as f32 / 255.0);
                // Argb8888 little-endian byte order: B, G, R, A (premultiplied).
                bytes.push((col[2] as f32 * a).round() as u8);
                bytes.push((col[1] as f32 * a).round() as u8);
                bytes.push((col[0] as f32 * a).round() as u8);
                bytes.push((a * 255.0).round() as u8);
            }
        }
        MemoryRenderBuffer::from_slice(&bytes, Fourcc::Argb8888, (r, r), 1, smithay::utils::Transform::Normal, None)
    };
    let out = vec![make(false, false), make(true, false), make(false, true), make(true, true)];
    RING_CACHE.with(|c| c.borrow_mut().insert(key, out.clone()));
    out
}

fn square_window_regions(
    location: Point<i32, Physical>,
    window_size: smithay::utils::Size<i32, Logical>,
    scale: Scale<f64>,
) -> Vec<(Rectangle<i32, Physical>, f32)> {
    let width = (window_size.w as f64 * scale.x).round() as i32;
    let height = (window_size.h as f64 * scale.y).round() as i32;
    if !is_rounded_theme_enabled() || width < 48 || height < 48 {
        return vec![(Rectangle::new(location, (width, height).into()), 1.0)];
    }
    let r = window_corner_radius(width, height, scale);
    let insets = corner_insets(r);
    let mut out = Vec::new();

    // Top band, topmost row first. Rows with equal inset are merged into one rect to keep the
    // per-frame crop count low at larger radii.
    let mut row = 0;
    while row < r {
        let inset = insets[(r - 1 - row) as usize];
        let mut end = row + 1;
        while end < r && insets[(r - 1 - end) as usize] == inset { end += 1; }
        out.push((
            Rectangle::new(location + Point::from((inset, row)), ((width - inset * 2).max(1), end - row).into()),
            1.0,
        ));
        row = end;
    }
    let mid_h = height - r * 2;
    if mid_h > 0 {
        out.push((Rectangle::new(location + Point::from((0, r)), (width, mid_h).into()), 1.0));
    }
    // Bottom band, row next to the middle first.
    let mut k = 0;
    while k < r {
        let inset = insets[k as usize];
        let mut end = k + 1;
        while end < r && insets[end as usize] == inset { end += 1; }
        out.push((
            Rectangle::new(
                location + Point::from((inset, height - r + k)),
                ((width - inset * 2).max(1), end - k).into(),
            ),
            1.0,
        ));
        k = end;
    }
    out
}

fn crop_window_elements<R>(
    elements: Vec<WindowBaseRenderElement<R>>,
    scale: Scale<f64>,
    region: Rectangle<i32, Physical>,
    coverage: f32,
    animation: Option<WindowAnimationTransform>,
) -> Vec<WindowRenderElement<R>>
where
    R: ImportAll + ImportMem,
    R::TextureId: 'static,
{
    let mut rounded = Vec::with_capacity(elements.len());
    for element in elements {
        if let Some(cropped) = CropRenderElement::from_element(element, scale, region) {
            if let Some(animation) = animation {
                let rescaled = RescaleRenderElement::from_element(cropped, animation.origin, animation.scale);
                let relocated = RelocateRenderElement::from_element(rescaled, animation.offset, Relocate::Relative);
                rounded.push(WindowRenderElement::Animated(UniqueRenderElement::new(
                    relocated,
                    coverage * animation.opacity,
                )));
            } else {
                rounded.push(WindowRenderElement::Rounded(UniqueRenderElement::new(cropped, coverage)));
            }
        }
    }
    rounded
}
