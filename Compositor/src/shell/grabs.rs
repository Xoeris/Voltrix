use std::{cell::RefCell, fs, time::{Duration, Instant}};

use smithay::{
    desktop::{WindowSurface, space::SpaceElement},
    input::{
        pointer::{
            AxisFrame, ButtonEvent, GestureHoldBeginEvent, GestureHoldEndEvent, GesturePinchBeginEvent,
            GesturePinchEndEvent, GesturePinchUpdateEvent, GestureSwipeBeginEvent, GestureSwipeEndEvent,
            GestureSwipeUpdateEvent, GrabStartData as PointerGrabStartData, MotionEvent, PointerGrab,
            PointerInnerHandle, RelativeMotionEvent,
        },
        touch::{GrabStartData as TouchGrabStartData, TouchGrab},
    },
    reexports::wayland_protocols::xdg::shell::server::xdg_toplevel,
    utils::{IsAlive, Logical, Point, Rectangle, Serial, Size},
    wayland::{compositor::with_states, shell::xdg::SurfaceCachedState},
};
#[cfg(feature = "xwayland")]
use smithay::xwayland::xwm::ResizeEdge as X11ResizeEdge;

use super::{SurfaceData, WindowElement};
use crate::{
    focus::PointerFocusTarget,
    state::{AnvilState, Backend, WindowSnapPreview},
};

fn usable_output_geometry<BackendData: Backend>(
    data: &AnvilState<BackendData>,
    output: &smithay::output::Output,
) -> smithay::utils::Rectangle<i32, Logical> {
    let mut area = data.space.output_geometry(output).unwrap();
    area.loc.x += 72;
    area.loc.y += 12;
    area.size.w = (area.size.w - 84).max(3);
    area.size.h = (area.size.h - 24).max(3);
    area
}

fn grid_cell(area: smithay::utils::Rectangle<i32, Logical>, point: Point<f64, Logical>)
    -> smithay::utils::Rectangle<i32, Logical> {
    let column = (((point.x - area.loc.x as f64) / area.size.w as f64 * 3.0).floor() as i32).clamp(0, 2);
    let row = (((point.y - area.loc.y as f64) / area.size.h as f64 * 3.0).floor() as i32).clamp(0, 2);
    let gap = 12.min((area.size.w.min(area.size.h) - 3).max(0) / 2);
    let available_width = area.size.w - gap * 2;
    let available_height = area.size.h - gap * 2;
    let left = available_width * column / 3 + gap * column;
    let top = available_height * row / 3 + gap * row;
    let width = available_width * (column + 1) / 3 - available_width * column / 3;
    let height = available_height * (row + 1) / 3 - available_height * row / 3;
    smithay::utils::Rectangle::new(
        (area.loc.x + left, area.loc.y + top).into(),
        (width.max(1), height.max(1)).into(),
    )
}

/// How close the pointer must get to a side edge of a screen to offer a snap.
const EDGE_SNAP_DISTANCE: f64 = 24.0;

/// Windows 11 style drag zones: the side edges snap to a half of the screen,
/// and the top or bottom quarter of those edges snaps to a corner quadrant.
fn edge_snap_cell(
    output: Rectangle<i32, Logical>,
    area: Rectangle<i32, Logical>,
    point: Point<f64, Logical>,
) -> Option<Rectangle<i32, Logical>> {
    let bounds = output.to_f64();
    if !bounds.contains(point) { return None; }
    let on_left = point.x < bounds.loc.x + EDGE_SNAP_DISTANCE;
    let on_right = point.x >= bounds.loc.x + bounds.size.w - EDGE_SNAP_DISTANCE;
    if !on_left && !on_right { return None; }

    let gap = 12.min((area.size.w.min(area.size.h) - 2).max(0));
    let width = (area.size.w - gap) / 2;
    let height = (area.size.h - gap) / 2;
    let mut cell = area;
    cell.size.w = if on_left { width } else { area.size.w - gap - width };
    if on_right { cell.loc.x += width + gap; }
    if point.y < bounds.loc.y + bounds.size.h * 0.25 {
        cell.size.h = height;
    } else if point.y >= bounds.loc.y + bounds.size.h * 0.75 {
        cell.loc.y += height + gap;
        cell.size.h = area.size.h - gap - height;
    }
    Some(cell)
}

fn edge_snap_at<BackendData: Backend>(
    data: &AnvilState<BackendData>,
    point: Point<f64, Logical>,
) -> Option<Rectangle<i32, Logical>> {
    data.space.outputs().find_map(|output| {
        let geometry = data.space.output_geometry(output)?;
        edge_snap_cell(geometry, usable_output_geometry(data, output), point)
    })
}

fn snap_to_neighbor_windows<BackendData: Backend>(
    data: &AnvilState<BackendData>,
    dragged: &WindowElement,
    mut candidate: Rectangle<i32, Logical>,
) -> Rectangle<i32, Logical> {
    const SNAP_DISTANCE: i32 = 48;
    const SIDEBAR_WIDTH: i32 = 60;
    let mut best_x: Option<(i32, i32)> = None;
    let mut best_y: Option<(i32, i32)> = None;
    fn consider(best: &mut Option<(i32, i32)>, current: i32, target: i32, distance: i32) {
        let delta = target - current;
        if delta.abs() <= distance && best.is_none_or(|(_, best_delta)| delta.abs() < best_delta.abs()) {
            *best = Some((target, delta));
        }
    }

    for output in data.space.outputs() {
        let Some(bounds) = data.space.output_geometry(output) else { continue; };
        let output_right = bounds.loc.x + bounds.size.w;
        let output_bottom = bounds.loc.y + bounds.size.h;
        let candidate_right = candidate.loc.x + candidate.size.w;
        let candidate_bottom = candidate.loc.y + candidate.size.h;

        if candidate.loc.y < output_bottom && bounds.loc.y < candidate_bottom {
            // The monitor's left edge, the Sidebar's outer edge, and its
            // inner edge are all useful alignment guides while dragging.
            consider(&mut best_x, candidate.loc.x, bounds.loc.x, SNAP_DISTANCE);
            consider(&mut best_x, candidate.loc.x, bounds.loc.x + SIDEBAR_WIDTH, SNAP_DISTANCE);
            consider(&mut best_x, candidate.loc.x, output_right - candidate.size.w, SNAP_DISTANCE);
        }
        if candidate.loc.x < output_right && bounds.loc.x < candidate_right {
            consider(&mut best_y, candidate.loc.y, bounds.loc.y, SNAP_DISTANCE);
            consider(&mut best_y, candidate.loc.y, output_bottom - candidate.size.h, SNAP_DISTANCE);
        }
    }

    for other in data.space.elements() {
        if other == dragged || other.is_shell_surface() || !other.alive() {
            continue;
        }
        let Some(target) = data.space.element_bbox(other) else { continue; };
        let candidate_right = candidate.loc.x + candidate.size.w;
        let target_right = target.loc.x + target.size.w;
        let candidate_bottom = candidate.loc.y + candidate.size.h;
        let target_bottom = target.loc.y + target.size.h;

        let vertical_overlap = candidate.loc.y < target_bottom && target.loc.y < candidate_bottom;
        if vertical_overlap {
            for snap_x in [target.loc.x - candidate.size.w, target_right] {
                consider(&mut best_x, candidate.loc.x, snap_x, SNAP_DISTANCE);
            }
        }

        let horizontal_overlap = candidate.loc.x < target_right && target.loc.x < candidate_right;
        if horizontal_overlap {
            for snap_y in [target.loc.y - candidate.size.h, target_bottom] {
                consider(&mut best_y, candidate.loc.y, snap_y, SNAP_DISTANCE);
            }
        }
    }

    if let Some((x, _)) = best_x { candidate.loc.x = x; }
    if let Some((y, _)) = best_y { candidate.loc.y = y; }
    candidate
}

// Called only on a completed mouse/touch drag; moving away cancels the snap.
fn maximize_top_edge_drop<BackendData: Backend>(
    data: &mut AnvilState<BackendData>,
    window: &WindowElement,
    point: Point<f64, Logical>,
) {
    let Some(location) = data.space.element_location(window) else { return; };
    let at_top = data.space.outputs().any(|output| {
        data.space.output_geometry(output).is_some_and(|geometry| {
            point.x >= geometry.loc.x as f64
                && point.x < (geometry.loc.x + geometry.size.w) as f64
                && point.y >= (geometry.loc.y - 8) as f64
                && point.y <= (geometry.loc.y + super::ssd::HEADER_BAR_HEIGHT) as f64
                && location.y <= geometry.loc.y
        })
    });
    let maximized = { window.decoration_state().is_maximized };
    if at_top && !maximized { window.toggle_maximized(data); }
}

pub(crate) fn apply_tile<BackendData: Backend>(data: &mut AnvilState<BackendData>, window: &WindowElement,
    geometry: smithay::utils::Rectangle<i32, Logical>) {
    let from = data.space.element_bbox(window).unwrap_or(geometry);
    {
        let mut state = window.decoration_state();
        if state.restore_geometry.is_none() { state.restore_geometry = Some(from); }
        state.is_snapped = true;
        state.is_maximized = false;
        state.maximized_output = None;
        state.last_title_click = None;
    }
    let mut client = geometry;
    if window.decoration_state().is_ssd {
        client.size.h = (client.size.h - super::ssd::HEADER_BAR_HEIGHT).max(1);
    }
    match window.0.underlying_surface() {
        WindowSurface::Wayland(surface) => {
            surface.with_pending_state(|state| {
                state.states.unset(xdg_toplevel::State::Maximized);
                state.size = Some(client.size);
            });
            surface.send_configure();
        }
        #[cfg(feature = "xwayland")]
        WindowSurface::X11(surface) => {
            let _ = surface.set_maximized(false);
            let _ = surface.configure(client);
        }
    }
    data.space.map_element(window.clone(), geometry.loc, true);
    window.start_animation(from, geometry, false);
}

fn tile_window_drop<BackendData: Backend>(data: &mut AnvilState<BackendData>, window: &WindowElement,
    point: Point<f64, Logical>) {
    let Some(output) = data.space.outputs().find(|output| {
        data.space.output_geometry(output).is_some_and(|rect| rect.contains(point.to_i32_round()))
    }).cloned() else { return; };
    let area = usable_output_geometry(data, &output);
    apply_tile(data, window, grid_cell(area, point));
}

pub struct PointerMoveSurfaceGrab<BackendData: Backend + 'static> {
    pub start_data: PointerGrabStartData<AnvilState<BackendData>>,
    pub window: WindowElement,
    pub initial_window_location: Point<i32, Logical>,
    pub(crate) drag_active: bool,
    pub(crate) free_drag: bool,
    pub(crate) last_pointer_location: Point<f64, Logical>,
    pub(crate) last_motion_at: Instant,
    pub(crate) velocity: Point<f64, Logical>,
}

fn publish_window_drag_state<BackendData: Backend>(data: &AnvilState<BackendData>, active: bool) {
    let Some(path) = data.frame_asset_dir.as_ref().map(|directory| directory.join("window-drag-active")) else {
        return;
    };
    if active {
        let _ = fs::write(path, b"1");
    } else {
        let _ = fs::remove_file(path);
    }
}

impl<BackendData: Backend> PointerGrab<AnvilState<BackendData>> for PointerMoveSurfaceGrab<BackendData> {
    fn motion(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        _focus: Option<(PointerFocusTarget, Point<f64, Logical>)>,
        event: &MotionEvent,
    ) {
        // While the grab is active, no client has pointer focus
        handle.motion(data, None, event);

        self.free_drag = data.logo_key_down && (data.shift_pressed_at.is_some()
            || data.seat.get_keyboard().is_some_and(|keyboard| keyboard.modifier_state().shift));
        if self.free_drag
        {
            data.snap_preview = None;
            data.logo_key_used = true;
        }
        let now = Instant::now();
        let elapsed = now.saturating_duration_since(self.last_motion_at).as_secs_f64().clamp(1.0 / 240.0, 0.08);
        let motion = event.location - self.last_pointer_location;
        let instant_velocity = (motion.x / elapsed, motion.y / elapsed);
        self.velocity = (
            (self.velocity.x * 0.28 + instant_velocity.0 * 0.72).clamp(-2200.0, 2200.0),
            (self.velocity.y * 0.28 + instant_velocity.1 * 0.72).clamp(-2200.0, 2200.0),
        ).into();
        self.last_pointer_location = event.location;
        self.last_motion_at = now;

        let delta = event.location - self.start_data.location;
        if delta.x.abs() + delta.y.abs() <= 8.0 { return; }
        if !self.drag_active {
            self.drag_active = true;
            publish_window_drag_state(data, true);
        }
        let super_ctrl = !self.free_drag && data.logo_key_down
            && data.seat.get_keyboard().is_some_and(|keyboard| keyboard.modifier_state().ctrl);
        let output = data.space.outputs().find(|output| {
            data.space.output_geometry(output).is_some_and(|rect| rect.contains(event.location.to_i32_round()))
        }).cloned();
        let edge_cell = edge_snap_at(data, event.location);
        data.snap_preview = if self.free_drag { None } else { output.as_ref().and_then(|output| {
            let output_geometry = data.space.output_geometry(output)?;
            let area = usable_output_geometry(data, output);
            if super_ctrl {
                Some(WindowSnapPreview { geometry: grid_cell(area, event.location), slide_from_top: false })
            } else if let Some(geometry) = edge_cell {
                Some(WindowSnapPreview { geometry, slide_from_top: false })
            } else if data.space.element_location(&self.window).is_some_and(|location| location.y <= output_geometry.loc.y)
                && event.location.y <= (output_geometry.loc.y + 48) as f64
                && event.location.x >= output_geometry.loc.x as f64
                && event.location.x < (output_geometry.loc.x + output_geometry.size.w) as f64
            {
                Some(WindowSnapPreview { geometry: area, slide_from_top: true })
            } else {
                None
            }
        }) };
        let restore = {
            let mut decoration = self.window.decoration_state();
            decoration.last_title_click = None;
            // Dragging a maximized or snapped window gives it back its old size.
            let snapped = std::mem::take(&mut decoration.is_snapped);
            if decoration.is_maximized || snapped {
                decoration.is_maximized = false;
                decoration.maximized_output = None;
                decoration.animation = None;
                decoration.restore_geometry.take()
            } else { None }
        };
        if let Some(geometry) = restore {
            let current = data.space.element_bbox(&self.window).unwrap_or(geometry);
            let fraction = ((self.start_data.location.x - current.loc.x as f64)
                / current.size.w.max(1) as f64).clamp(0.0, 1.0);
            self.initial_window_location = (
                (self.start_data.location.x - geometry.size.w as f64 * fraction) as i32,
                (self.start_data.location.y - 20.0) as i32,
            ).into();
            let mut client_geometry = geometry;
            client_geometry.loc = self.initial_window_location;
            if self.window.decoration_state().is_ssd {
                client_geometry.size.h = (client_geometry.size.h - super::ssd::HEADER_BAR_HEIGHT).max(1);
            }
            match self.window.0.underlying_surface() {
                WindowSurface::Wayland(surface) => {
                    surface.with_pending_state(|state| {
                        state.states.unset(xdg_toplevel::State::Maximized);
                        state.size = Some(client_geometry.size);
                    });
                    surface.send_configure();
                }
                #[cfg(feature = "xwayland")]
                WindowSurface::X11(surface) => {
                    let _ = surface.set_maximized(false);
                    let _ = surface.configure(client_geometry);
                }
            }
        }
        let requested_location = (self.initial_window_location.to_f64() + delta).to_i32_round();
        let new_location = if super_ctrl || self.free_drag {
            requested_location
        } else {
            let current_location = data.space.element_location(&self.window).unwrap_or(requested_location);
            let mut candidate = data.space.element_bbox(&self.window).unwrap_or_else(|| {
                Rectangle::new(requested_location, self.window.geometry().size)
            });
            candidate.loc += requested_location - current_location;
            snap_to_neighbor_windows(data, &self.window, candidate).loc
        };

        data.space.map_element(self.window.clone(), new_location, true);

    }

    fn relative_motion(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        focus: Option<(PointerFocusTarget, Point<f64, Logical>)>,
        event: &RelativeMotionEvent,
    ) {
        handle.relative_motion(data, focus, event);
    }

    fn button(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &ButtonEvent,
    ) {
        handle.button(data, event);
        self.free_drag = data.logo_key_down && (data.shift_pressed_at.is_some()
            || data.seat.get_keyboard().is_some_and(|keyboard| keyboard.modifier_state().shift));
        if handle.current_pressed().is_empty() {
            // This callback already holds the pointer lock. Querying the
            // global PointerHandle here would lock it again and deadlock.
            let pointer = handle.current_location();
            let moved = (pointer.x - self.start_data.location.x).abs()
                + (pointer.y - self.start_data.location.y).abs() > 8.0;
            if self.drag_active {
                self.drag_active = false;
                publish_window_drag_state(data, false);
            }
            data.snap_preview = None;
            if moved {
                let super_ctrl = !self.free_drag && data.logo_key_down
                    && data.seat.get_keyboard().is_some_and(|keyboard| keyboard.modifier_state().ctrl);
                if super_ctrl {
                    data.logo_key_used = true;
                    tile_window_drop(data, &self.window, pointer);
                } else if let Some(geometry) = (!self.free_drag)
                    .then(|| edge_snap_at(data, pointer)).flatten()
                {
                    apply_tile(data, &self.window, geometry);
                } else if !self.free_drag {
                    let idle = self.last_motion_at.elapsed().as_secs_f64();
                    let decay = (-idle / 0.18).exp();
                    let release_velocity = (self.velocity.x * decay, self.velocity.y * decay);
                    let speed = release_velocity.0.hypot(release_velocity.1);
                    if speed > 55.0 {
                        let current_loc = data.space.element_location(&self.window);
                        let current_bbox = data.space.element_bbox(&self.window);
                        if let (Some(current_loc), Some(mut projected)) = (current_loc, current_bbox) {
                            let original_bbox_loc = projected.loc;
                            let inertia = 0.20;
                            let dx = (release_velocity.0 * inertia).round().clamp(-260.0, 260.0) as i32;
                            let dy = (release_velocity.1 * inertia).round().clamp(-260.0, 260.0) as i32;
                            projected.loc += Point::from((dx, dy));
                            let snapped = snap_to_neighbor_windows(data, &self.window, projected);
                            let target_loc = current_loc + (snapped.loc - original_bbox_loc);
                            if target_loc != current_loc {
                                let size = self.window.geometry().size;
                                self.window.start_animation(
                                    Rectangle::new(current_loc, size),
                                    Rectangle::new(target_loc, size),
                                    false,
                                );
                                if let Some(animation) = self.window.decoration_state().animation.as_mut() {
                                    animation.duration = Duration::from_millis(420);
                                }
                                data.space.map_element(self.window.clone(), target_loc, true);
                            }
                        }
                    }
                    maximize_top_edge_drop(data, &self.window, pointer);
                }
            }
            // No more buttons are pressed, release the grab.
            handle.unset_grab(self, data, event.serial, event.time, true);
        }
    }

    fn axis(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        details: AxisFrame,
    ) {
        handle.axis(data, details)
    }

    fn frame(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
    ) {
        handle.frame(data);
    }

    fn gesture_swipe_begin(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GestureSwipeBeginEvent,
    ) {
        handle.gesture_swipe_begin(data, event);
    }

    fn gesture_swipe_update(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GestureSwipeUpdateEvent,
    ) {
        handle.gesture_swipe_update(data, event);
    }

    fn gesture_swipe_end(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GestureSwipeEndEvent,
    ) {
        handle.gesture_swipe_end(data, event);
    }

    fn gesture_pinch_begin(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GesturePinchBeginEvent,
    ) {
        handle.gesture_pinch_begin(data, event);
    }

    fn gesture_pinch_update(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GesturePinchUpdateEvent,
    ) {
        handle.gesture_pinch_update(data, event);
    }

    fn gesture_pinch_end(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GesturePinchEndEvent,
    ) {
        handle.gesture_pinch_end(data, event);
    }

    fn gesture_hold_begin(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GestureHoldBeginEvent,
    ) {
        handle.gesture_hold_begin(data, event);
    }

    fn gesture_hold_end(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GestureHoldEndEvent,
    ) {
        handle.gesture_hold_end(data, event);
    }

    fn start_data(&self) -> &PointerGrabStartData<AnvilState<BackendData>> {
        &self.start_data
    }

    fn unset(&mut self, _data: &mut AnvilState<BackendData>) {}
}

pub struct TouchMoveSurfaceGrab<BackendData: Backend + 'static> {
    pub start_data: TouchGrabStartData<AnvilState<BackendData>>,
    pub window: WindowElement,
    pub initial_window_location: Point<i32, Logical>,
}

impl<BackendData: Backend> TouchGrab<AnvilState<BackendData>> for TouchMoveSurfaceGrab<BackendData> {
    fn down(
        &mut self,
        _data: &mut AnvilState<BackendData>,
        _handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
        _focus: Option<(
            <AnvilState<BackendData> as smithay::input::SeatHandler>::TouchFocus,
            Point<f64, Logical>,
        )>,
        _event: &smithay::input::touch::DownEvent,
    ) {
    }

    fn up(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
        event: &smithay::input::touch::UpEvent,
    ) {
        if event.slot != self.start_data.slot {
            return;
        }

        if let Some(location) = data.space.element_location(&self.window) {
            let delta = location - self.initial_window_location;
            if delta.x.abs() + delta.y.abs() > 8 {
                let point = self.start_data.location + delta.to_f64();
                if let Some(geometry) = edge_snap_at(data, point) {
                    apply_tile(data, &self.window, geometry);
                } else {
                    maximize_top_edge_drop(data, &self.window, point);
                }
            }
        }
        data.snap_preview = None;
        handle.up(data, event);
        handle.unset_grab(self, data);
    }

    fn motion(
        &mut self,
        data: &mut AnvilState<BackendData>,
        _handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
        _focus: Option<(
            <AnvilState<BackendData> as smithay::input::SeatHandler>::TouchFocus,
            Point<f64, Logical>,
        )>,
        event: &smithay::input::touch::MotionEvent,
    ) {
        if event.slot != self.start_data.slot {
            return;
        }

        let delta = event.location - self.start_data.location;
        let new_location = self.initial_window_location.to_f64() + delta;
        data.space
            .map_element(self.window.clone(), new_location.to_i32_round(), true);
        data.snap_preview = if delta.x.abs() + delta.y.abs() > 8.0 {
            edge_snap_at(data, event.location)
                .map(|geometry| WindowSnapPreview { geometry, slide_from_top: false })
        } else {
            None
        };
    }

    fn frame(
        &mut self,
        _data: &mut AnvilState<BackendData>,
        _handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
    ) {
    }

    fn cancel(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
    ) {
        data.snap_preview = None;
        handle.cancel(data);
        handle.unset_grab(self, data);
    }

    fn shape(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
        event: &smithay::input::touch::ShapeEvent,
    ) {
        handle.shape(data, event);
    }

    fn orientation(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
        event: &smithay::input::touch::OrientationEvent,
    ) {
        handle.orientation(data, event);
    }

    fn start_data(&self) -> &smithay::input::touch::GrabStartData<AnvilState<BackendData>> {
        &self.start_data
    }

    fn unset(&mut self, _data: &mut AnvilState<BackendData>) {}
}

bitflags::bitflags! {
    #[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
    pub struct ResizeEdge: u32 {
        const NONE = 0;
        const TOP = 1;
        const BOTTOM = 2;
        const LEFT = 4;
        const TOP_LEFT = 5;
        const BOTTOM_LEFT = 6;
        const RIGHT = 8;
        const TOP_RIGHT = 9;
        const BOTTOM_RIGHT = 10;
    }
}

impl From<xdg_toplevel::ResizeEdge> for ResizeEdge {
    #[inline]
    fn from(x: xdg_toplevel::ResizeEdge) -> Self {
        Self::from_bits(x as u32).unwrap()
    }
}

impl From<ResizeEdge> for xdg_toplevel::ResizeEdge {
    #[inline]
    fn from(x: ResizeEdge) -> Self {
        Self::try_from(x.bits()).unwrap()
    }
}

#[cfg(feature = "xwayland")]
impl From<X11ResizeEdge> for ResizeEdge {
    #[inline]
    fn from(edge: X11ResizeEdge) -> Self {
        match edge {
            X11ResizeEdge::Bottom => ResizeEdge::BOTTOM,
            X11ResizeEdge::BottomLeft => ResizeEdge::BOTTOM_LEFT,
            X11ResizeEdge::BottomRight => ResizeEdge::BOTTOM_RIGHT,
            X11ResizeEdge::Left => ResizeEdge::LEFT,
            X11ResizeEdge::Right => ResizeEdge::RIGHT,
            X11ResizeEdge::Top => ResizeEdge::TOP,
            X11ResizeEdge::TopLeft => ResizeEdge::TOP_LEFT,
            X11ResizeEdge::TopRight => ResizeEdge::TOP_RIGHT,
        }
    }
}

#[cfg(feature = "xwayland")]
impl From<ResizeEdge> for X11ResizeEdge {
    fn from(edge: ResizeEdge) -> Self {
        match edge {
            ResizeEdge::BOTTOM => X11ResizeEdge::Bottom,
            ResizeEdge::BOTTOM_LEFT => X11ResizeEdge::BottomLeft,
            ResizeEdge::BOTTOM_RIGHT => X11ResizeEdge::BottomRight,
            ResizeEdge::LEFT => X11ResizeEdge::Left,
            ResizeEdge::RIGHT => X11ResizeEdge::Right,
            ResizeEdge::TOP => X11ResizeEdge::Top,
            ResizeEdge::TOP_LEFT => X11ResizeEdge::TopLeft,
            ResizeEdge::TOP_RIGHT => X11ResizeEdge::TopRight,
            _ => X11ResizeEdge::Bottom,
        }
    }
}

/// Information about the resize operation.
#[derive(Debug, Clone, Copy, Eq, PartialEq)]
pub struct ResizeData {
    /// The edges the surface is being resized with.
    pub edges: ResizeEdge,
    /// The initial window location.
    pub initial_window_location: Point<i32, Logical>,
    /// The initial window size (geometry width and height).
    pub initial_window_size: Size<i32, Logical>,
}

/// State of the resize operation.
#[derive(Debug, Clone, Copy, Eq, PartialEq, Default)]
pub enum ResizeState {
    /// The surface is not being resized.
    #[default]
    NotResizing,
    /// The surface is currently being resized.
    Resizing(ResizeData),
    /// The resize has finished, and the surface needs to ack the final configure.
    WaitingForFinalAck(ResizeData, Serial),
    /// The resize has finished, and the surface needs to commit its final state.
    WaitingForCommit(ResizeData),
}

pub struct PointerResizeSurfaceGrab<BackendData: Backend + 'static> {
    pub start_data: PointerGrabStartData<AnvilState<BackendData>>,
    pub window: WindowElement,
    pub edges: ResizeEdge,
    pub initial_window_location: Point<i32, Logical>,
    pub initial_window_size: Size<i32, Logical>,
    pub last_window_size: Size<i32, Logical>,
}

impl<BackendData: Backend> PointerGrab<AnvilState<BackendData>> for PointerResizeSurfaceGrab<BackendData> {
    fn motion(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        _focus: Option<(PointerFocusTarget, Point<f64, Logical>)>,
        event: &MotionEvent,
    ) {
        // While the grab is active, no client has pointer focus
        handle.motion(data, None, event);

        // It is impossible to get `min_size` and `max_size` of dead toplevel, so we return early.
        if !self.window.alive() {
            handle.unset_grab(self, data, event.serial, event.time, true);
            return;
        }

        let (mut dx, mut dy) = (event.location - self.start_data.location).into();

        let mut new_window_width = self.initial_window_size.w;
        let mut new_window_height = self.initial_window_size.h;

        let left_right = ResizeEdge::LEFT | ResizeEdge::RIGHT;
        let top_bottom = ResizeEdge::TOP | ResizeEdge::BOTTOM;

        if self.edges.intersects(left_right) {
            if self.edges.intersects(ResizeEdge::LEFT) {
                dx = -dx;
            }

            new_window_width = (self.initial_window_size.w as f64 + dx).round() as i32;
        }

        if self.edges.intersects(top_bottom) {
            if self.edges.intersects(ResizeEdge::TOP) {
                dy = -dy;
            }

            new_window_height = (self.initial_window_size.h as f64 + dy).round() as i32;
        }

        let (min_size, max_size) = if let Some(surface) = self.window.wl_surface() {
            with_states(&surface, |states| {
                let mut guard = states.cached_state.get::<SurfaceCachedState>();
                let data = guard.current();
                (data.min_size, data.max_size)
            })
        } else {
            ((0, 0).into(), (0, 0).into())
        };

        let min_width = min_size.w.max(1);
        let min_height = min_size.h.max(1);
        let max_width = if max_size.w == 0 { i32::MAX } else { max_size.w };
        let max_height = if max_size.h == 0 { i32::MAX } else { max_size.h };

        new_window_width = new_window_width.max(min_width).min(max_width);
        new_window_height = new_window_height.max(min_height).min(max_height);

        let new_size = (new_window_width, new_window_height).into();
        if new_size == self.last_window_size {
            return;
        }
        self.last_window_size = new_size;

        match &self.window.0.underlying_surface() {
            WindowSurface::Wayland(xdg) => {
                xdg.with_pending_state(|state| {
                    state.states.set(xdg_toplevel::State::Resizing);
                    state.size = Some(self.last_window_size);
                });
                xdg.send_pending_configure();
            }
            #[cfg(feature = "xwayland")]
            WindowSurface::X11(x11) => {
                let mut location = self.initial_window_location;
                if self.edges.intersects(ResizeEdge::LEFT) {
                    location.x += self.initial_window_size.w - self.last_window_size.w;
                }
                if self.edges.intersects(ResizeEdge::TOP) {
                    location.y += self.initial_window_size.h - self.last_window_size.h;
                }
                data.space.map_element(self.window.clone(), location, true);
                // Keep the old surface configure active until the X11 client
                // has repainted at the new size. A plain configure makes
                // XWayland stretch its old buffer for the repaint interval.
                x11.configure_with_sync(
                    Rectangle::new(location, self.last_window_size),
                    Some(std::time::Duration::from_millis(100)),
                )
                    .unwrap();
            }
        }
    }

    fn relative_motion(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        focus: Option<(PointerFocusTarget, Point<f64, Logical>)>,
        event: &RelativeMotionEvent,
    ) {
        handle.relative_motion(data, focus, event);
    }

    fn button(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &ButtonEvent,
    ) {
        handle.button(data, event);
        if handle.current_pressed().is_empty() {
            // No more buttons are pressed, release the grab.
            handle.unset_grab(self, data, event.serial, event.time, true);

            // If toplevel is dead, we can't resize it, so we return early.
            if !self.window.alive() {
                return;
            }

            match &self.window.0.underlying_surface() {
                WindowSurface::Wayland(xdg) => {
                    xdg.with_pending_state(|state| {
                        state.states.unset(xdg_toplevel::State::Resizing);
                        state.size = Some(self.last_window_size);
                    });
                    xdg.send_pending_configure();
                    if self.edges.intersects(ResizeEdge::TOP_LEFT) {
                        let geometry = SpaceElement::geometry(&self.window.0);
                        let mut location = data.space.element_location(&self.window).unwrap();

                        if self.edges.intersects(ResizeEdge::LEFT) {
                            location.x = self.initial_window_location.x
                                + (self.initial_window_size.w - geometry.size.w);
                        }
                        if self.edges.intersects(ResizeEdge::TOP) {
                            location.y = self.initial_window_location.y
                                + (self.initial_window_size.h - geometry.size.h);
                        }

                        data.space.map_element(self.window.clone(), location, true);
                    }

                    with_states(&self.window.wl_surface().unwrap(), |states| {
                        let mut data = states
                            .data_map
                            .get::<RefCell<SurfaceData>>()
                            .unwrap()
                            .borrow_mut();
                        if let ResizeState::Resizing(resize_data) = data.resize_state {
                            data.resize_state = ResizeState::WaitingForFinalAck(resize_data, event.serial);
                        } else {
                            panic!("invalid resize state: {:?}", data.resize_state);
                        }
                    });
                }
                #[cfg(feature = "xwayland")]
                WindowSurface::X11(x11) => {
                    let mut location = data.space.element_location(&self.window).unwrap();
                    if self.edges.intersects(ResizeEdge::TOP_LEFT) {
                        let geometry = SpaceElement::geometry(&self.window.0);

                        if self.edges.intersects(ResizeEdge::LEFT) {
                            location.x = self.initial_window_location.x
                                + (self.initial_window_size.w - geometry.size.w);
                        }
                        if self.edges.intersects(ResizeEdge::TOP) {
                            location.y = self.initial_window_location.y
                                + (self.initial_window_size.h - geometry.size.h);
                        }

                        data.space.map_element(self.window.clone(), location, true);
                    }
                    // Finish at the exact final size immediately. A live
                    // resize sync may still be waiting on a client repaint;
                    // queueing another sync here can leave its last size
                    // buffered after the pointer is released.
                    x11.configure(Rectangle::new(location, self.last_window_size))
                        .unwrap();

                    let Some(surface) = self.window.wl_surface() else {
                        // X11 Window got unmapped, abort
                        return;
                    };
                    with_states(&surface, |states| {
                        let mut data = states
                            .data_map
                            .get::<RefCell<SurfaceData>>()
                            .unwrap()
                            .borrow_mut();
                        if let ResizeState::Resizing(resize_data) = data.resize_state {
                            data.resize_state = ResizeState::WaitingForCommit(resize_data);
                        } else {
                            panic!("invalid resize state: {:?}", data.resize_state);
                        }
                    });
                }
            }
        }
    }

    fn axis(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        details: AxisFrame,
    ) {
        handle.axis(data, details)
    }

    fn frame(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
    ) {
        handle.frame(data);
    }

    fn gesture_swipe_begin(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GestureSwipeBeginEvent,
    ) {
        handle.gesture_swipe_begin(data, event);
    }

    fn gesture_swipe_update(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GestureSwipeUpdateEvent,
    ) {
        handle.gesture_swipe_update(data, event);
    }

    fn gesture_swipe_end(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GestureSwipeEndEvent,
    ) {
        handle.gesture_swipe_end(data, event);
    }

    fn gesture_pinch_begin(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GesturePinchBeginEvent,
    ) {
        handle.gesture_pinch_begin(data, event);
    }

    fn gesture_pinch_update(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GesturePinchUpdateEvent,
    ) {
        handle.gesture_pinch_update(data, event);
    }

    fn gesture_pinch_end(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GesturePinchEndEvent,
    ) {
        handle.gesture_pinch_end(data, event);
    }

    fn gesture_hold_begin(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GestureHoldBeginEvent,
    ) {
        handle.gesture_hold_begin(data, event);
    }

    fn gesture_hold_end(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut PointerInnerHandle<'_, AnvilState<BackendData>>,
        event: &GestureHoldEndEvent,
    ) {
        handle.gesture_hold_end(data, event);
    }

    fn start_data(&self) -> &PointerGrabStartData<AnvilState<BackendData>> {
        &self.start_data
    }

    fn unset(&mut self, _data: &mut AnvilState<BackendData>) {}
}

pub struct TouchResizeSurfaceGrab<BackendData: Backend + 'static> {
    pub start_data: TouchGrabStartData<AnvilState<BackendData>>,
    pub window: WindowElement,
    pub edges: ResizeEdge,
    pub initial_window_location: Point<i32, Logical>,
    pub initial_window_size: Size<i32, Logical>,
    pub last_window_size: Size<i32, Logical>,
}

impl<BackendData: Backend> TouchGrab<AnvilState<BackendData>> for TouchResizeSurfaceGrab<BackendData> {
    fn down(
        &mut self,
        _data: &mut AnvilState<BackendData>,
        _handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
        _focus: Option<(
            <AnvilState<BackendData> as smithay::input::SeatHandler>::TouchFocus,
            Point<f64, Logical>,
        )>,
        _event: &smithay::input::touch::DownEvent,
    ) {
    }

    fn up(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
        event: &smithay::input::touch::UpEvent,
    ) {
        if event.slot != self.start_data.slot {
            return;
        }
        handle.unset_grab(self, data);

        // If toplevel is dead, we can't resize it, so we return early.
        if !self.window.alive() {
            return;
        }

        match self.window.0.underlying_surface() {
            WindowSurface::Wayland(xdg) => {
                xdg.with_pending_state(|state| {
                    state.states.unset(xdg_toplevel::State::Resizing);
                    state.size = Some(self.last_window_size);
                });
                xdg.send_pending_configure();
                if self.edges.intersects(ResizeEdge::TOP_LEFT) {
                    let geometry = SpaceElement::geometry(&self.window.0);
                    let mut location = data.space.element_location(&self.window).unwrap();

                    if self.edges.intersects(ResizeEdge::LEFT) {
                        location.x =
                            self.initial_window_location.x + (self.initial_window_size.w - geometry.size.w);
                    }
                    if self.edges.intersects(ResizeEdge::TOP) {
                        location.y =
                            self.initial_window_location.y + (self.initial_window_size.h - geometry.size.h);
                    }

                    data.space.map_element(self.window.clone(), location, true);
                }

                with_states(&self.window.wl_surface().unwrap(), |states| {
                    let mut data = states
                        .data_map
                        .get::<RefCell<SurfaceData>>()
                        .unwrap()
                        .borrow_mut();
                    if let ResizeState::Resizing(resize_data) = data.resize_state {
                        data.resize_state = ResizeState::WaitingForFinalAck(resize_data, event.serial);
                    } else {
                        panic!("invalid resize state: {:?}", data.resize_state);
                    }
                });
            }
            #[cfg(feature = "xwayland")]
            WindowSurface::X11(x11) => {
                let mut location = data.space.element_location(&self.window).unwrap();
                if self.edges.intersects(ResizeEdge::TOP_LEFT) {
                    let geometry = SpaceElement::geometry(&self.window.0);

                    if self.edges.intersects(ResizeEdge::LEFT) {
                        location.x =
                            self.initial_window_location.x + (self.initial_window_size.w - geometry.size.w);
                    }
                    if self.edges.intersects(ResizeEdge::TOP) {
                        location.y =
                            self.initial_window_location.y + (self.initial_window_size.h - geometry.size.h);
                    }

                    data.space.map_element(self.window.clone(), location, true);
                }
                // Do not leave the final touch resize behind a pending sync
                // request from an earlier motion event.
                x11.configure(Rectangle::new(location, self.last_window_size))
                    .unwrap();

                let Some(surface) = self.window.wl_surface() else {
                    // X11 Window got unmapped, abort
                    return;
                };
                with_states(&surface, |states| {
                    let mut data = states
                        .data_map
                        .get::<RefCell<SurfaceData>>()
                        .unwrap()
                        .borrow_mut();
                    if let ResizeState::Resizing(resize_data) = data.resize_state {
                        data.resize_state = ResizeState::WaitingForCommit(resize_data);
                    } else {
                        panic!("invalid resize state: {:?}", data.resize_state);
                    }
                });
            }
        }
    }

    fn motion(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
        _focus: Option<(
            <AnvilState<BackendData> as smithay::input::SeatHandler>::TouchFocus,
            Point<f64, Logical>,
        )>,
        event: &smithay::input::touch::MotionEvent,
    ) {
        if event.slot != self.start_data.slot {
            return;
        }

        // It is impossible to get `min_size` and `max_size` of dead toplevel, so we return early.
        if !self.window.alive() {
            handle.unset_grab(self, data);
            return;
        }

        let (mut dx, mut dy) = (event.location - self.start_data.location).into();

        let mut new_window_width = self.initial_window_size.w;
        let mut new_window_height = self.initial_window_size.h;

        let left_right = ResizeEdge::LEFT | ResizeEdge::RIGHT;
        let top_bottom = ResizeEdge::TOP | ResizeEdge::BOTTOM;

        if self.edges.intersects(left_right) {
            if self.edges.intersects(ResizeEdge::LEFT) {
                dx = -dx;
            }

            new_window_width = (self.initial_window_size.w as f64 + dx).round() as i32;
        }

        if self.edges.intersects(top_bottom) {
            if self.edges.intersects(ResizeEdge::TOP) {
                dy = -dy;
            }

            new_window_height = (self.initial_window_size.h as f64 + dy).round() as i32;
        }

        let (min_size, max_size) = if let Some(surface) = self.window.wl_surface() {
            with_states(&surface, |states| {
                let mut guard = states.cached_state.get::<SurfaceCachedState>();
                let data = guard.current();
                (data.min_size, data.max_size)
            })
        } else {
            ((0, 0).into(), (0, 0).into())
        };

        let min_width = min_size.w.max(1);
        let min_height = min_size.h.max(1);
        let max_width = if max_size.w == 0 { i32::MAX } else { max_size.w };
        let max_height = if max_size.h == 0 { i32::MAX } else { max_size.h };

        new_window_width = new_window_width.max(min_width).min(max_width);
        new_window_height = new_window_height.max(min_height).min(max_height);

        let new_size = (new_window_width, new_window_height).into();
        if new_size == self.last_window_size {
            return;
        }
        self.last_window_size = new_size;

        match self.window.0.underlying_surface() {
            WindowSurface::Wayland(xdg) => {
                xdg.with_pending_state(|state| {
                    state.states.set(xdg_toplevel::State::Resizing);
                    state.size = Some(self.last_window_size);
                });
                xdg.send_pending_configure();
            }
            #[cfg(feature = "xwayland")]
            WindowSurface::X11(x11) => {
                let location = data.space.element_location(&self.window).unwrap();
                x11.configure_with_sync(
                    Rectangle::new(location, self.last_window_size),
                    Some(std::time::Duration::from_millis(100)),
                )
                    .unwrap();
            }
        }
    }

    fn frame(
        &mut self,
        _data: &mut AnvilState<BackendData>,
        _handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
    ) {
    }

    fn cancel(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
    ) {
        handle.cancel(data);
        handle.unset_grab(self, data);
    }

    fn shape(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
        event: &smithay::input::touch::ShapeEvent,
    ) {
        handle.shape(data, event);
    }

    fn orientation(
        &mut self,
        data: &mut AnvilState<BackendData>,
        handle: &mut smithay::input::touch::TouchInnerHandle<'_, AnvilState<BackendData>>,
        event: &smithay::input::touch::OrientationEvent,
    ) {
        handle.orientation(data, event);
    }

    fn start_data(&self) -> &smithay::input::touch::GrabStartData<AnvilState<BackendData>> {
        &self.start_data
    }

    fn unset(&mut self, _data: &mut AnvilState<BackendData>) {}
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rect(x: i32, y: i32, w: i32, h: i32) -> Rectangle<i32, Logical> {
        Rectangle::new((x, y).into(), (w, h).into())
    }

    fn snap(x: f64, y: f64) -> Option<Rectangle<i32, Logical>> {
        edge_snap_cell(rect(0, 0, 1920, 1080), rect(72, 12, 1836, 1056), (x, y).into())
    }

    #[test]
    fn side_edges_snap_to_halves() {
        assert_eq!(snap(0.0, 540.0), Some(rect(72, 12, 912, 1056)));
        assert_eq!(snap(1919.0, 540.0), Some(rect(996, 12, 912, 1056)));
    }

    #[test]
    fn corners_snap_to_quadrants() {
        assert_eq!(snap(0.0, 0.0), Some(rect(72, 12, 912, 522)));
        assert_eq!(snap(1919.0, 0.0), Some(rect(996, 12, 912, 522)));
        assert_eq!(snap(0.0, 1079.0), Some(rect(72, 546, 912, 522)));
        assert_eq!(snap(1919.0, 1079.0), Some(rect(996, 546, 912, 522)));
    }

    #[test]
    fn away_from_the_side_edges_does_not_snap() {
        assert_eq!(snap(960.0, 540.0), None);
        assert_eq!(snap(960.0, 0.0), None);
        assert_eq!(snap(24.0, 540.0), None);
        assert_eq!(snap(2000.0, 540.0), None);
    }
}
