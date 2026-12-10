use smithay::{
    backend::{
        allocator::Fourcc,
        renderer::{
        ImportAll, ImportMem, Renderer,
        element::{
            AsRenderElements, Kind,
            memory::{MemoryRenderBuffer, MemoryRenderBufferRenderElement},
            solid::{SolidColorBuffer, SolidColorRenderElement},
        },
        },
    },
    desktop::WindowSurface,
    input::Seat,
    utils::{Logical, Point, Serial},
};

use std::{
    cell::{RefCell, RefMut},
    collections::HashMap,
    path::PathBuf,
    sync::{atomic::{AtomicU64, Ordering}, Arc, Mutex, OnceLock},
    time::{Duration, Instant, SystemTime},
};

use crate::{AnvilState, state::Backend};

use super::app_window_border::AppWindowBorder;
use super::{ResizeEdge, WindowBaseRenderElement, WindowElement};

pub struct WindowState {
    pub frame_id: u64,
    pub is_ssd: bool,
    /// Windows 11-style "Extend Contents to Titlebar": client renders its own
    /// top bar/tabs from y=0 with no stacked SSD bar, while the compositor
    /// overlays the OS caption buttons on the top-right and keeps the window
    /// outline + edge resize handles.
    pub extended_titlebar: bool,
    pub is_active: bool,
    pub is_hovered: bool,
    /// Last-focus sequence per output. The keyboard seat is global, but the
    /// visible active window and raise order belong to each monitor.
    pub output_focus_order: HashMap<String, u64>,
    /// Hover state is also scoped to an output so pointer updates on one
    /// monitor cannot overwrite another monitor's window decoration state.
    pub output_hovered: std::collections::HashSet<String>,
    pub is_maximized: bool,
    pub pinned_top: bool,
    /// The first sized commit has been checked for "opened already maximized-sized"; later ones never are.
    pub open_size_checked: bool,
    /// Output that owns this maximize operation. Bounds can overlap another
    /// display while a client applies its configure or an animation runs.
    pub maximized_output: Option<String>,
    pub launch_animation_pending: bool,
    pub launch_animation_deadline: Option<Instant>,
    pub last_title_click: Option<(Instant, Point<f64, Logical>)>,
    pub last_super_click: Option<(Instant, Point<f64, Logical>)>,
    pub restore_geometry: Option<smithay::utils::Rectangle<i32, Logical>>,
    /// Snapped to a half, quadrant or grid cell; the next drag restores `restore_geometry`.
    pub is_snapped: bool,
    pub fullscreen_restore_geometry: Option<smithay::utils::Rectangle<i32, Logical>>,
    pub animation: Option<WindowAnimation>,
    pub animation_configure_pending: bool,
    pub animation_configure_sent_at: Option<Instant>,
    pub animation_x11_geometry: Option<smithay::utils::Rectangle<i32, Logical>>,
    pub minimized_target: Option<smithay::utils::Rectangle<i32, Logical>>,
    /// Where this window's Dock / MiniDock / FavDock / tray icon was last clicked: it shrinks into and grows out of it.
    pub icon_target: Option<smithay::utils::Rectangle<i32, Logical>>,
    pub minimize_restore_geometry: Option<smithay::utils::Rectangle<i32, Logical>>,
    pub header_bar: HeaderBar,
    pub outline: AppWindowBorder,
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum AnimationCurve {
    Smooth,
    BlackHoleIn,
    BlackHoleOut,
}

/// See `WindowAnimation::funnel`. `far_*` is the window's edge away from the icon, `near_*` the edge facing it.
#[derive(Clone, Copy, Debug)]
pub struct Funnel { pub far_y: f64, pub near_y: f64, pub far_w: f64, pub near_w: f64, pub far_cx: f64, pub near_cx: f64, pub below: bool }

impl Funnel {
    /// Width at `u` (0 = far edge, 1 = near edge) and the centre line there; concave sides like a gravity well.
    pub fn row(&self, u: f64) -> (f64, f64) {
        let k = 1.0 - u;
        ((self.near_w + (self.far_w - self.near_w) * k.powf(2.2)).max(1.0), self.far_cx + (self.near_cx - self.far_cx) * (1.0 - k * k))
    }

    pub fn bounds(&self) -> smithay::utils::Rectangle<f64, Logical> {
        let left = (self.far_cx - self.far_w / 2.0).min(self.near_cx - self.near_w / 2.0);
        let right = (self.far_cx + self.far_w / 2.0).max(self.near_cx + self.near_w / 2.0);
        let (top, bottom) = (self.far_y.min(self.near_y), self.far_y.max(self.near_y));
        smithay::utils::Rectangle::new((left, top).into(), (right - left, bottom - top).into())
    }
}

#[derive(Clone, Copy)]
pub struct WindowAnimation {
    pub from: smithay::utils::Rectangle<i32, Logical>,
    pub to: smithay::utils::Rectangle<i32, Logical>,
    pub started: Instant,
    pub duration: Duration,
    pub unmap_on_finish: bool,
    pub close_on_finish: bool,
    /// Zoom-blur amount at the start and at the end (0 = sharp; 0.1 = copies of the window from 90 % to 110 % of its size are averaged).
    pub blur_from: f32,
    pub blur_to: f32,
    /// Keep the window fully opaque for the whole animation (the workspace zoom never fades).
    pub no_fade: bool,
    pub curve: AnimationCurve,
}

/// Scales `rect` about its own centre by `factor` (used for pure Shrink / Grow app window animations).
pub fn centered_scaled_rect(rect: smithay::utils::Rectangle<i32, Logical>, factor: f64) -> smithay::utils::Rectangle<i32, Logical> {
    let w = (rect.size.w as f64 * factor).round().max(1.0) as i32;
    let h = (rect.size.h as f64 * factor).round().max(1.0) as i32;
    let x = rect.loc.x + (rect.size.w - w) / 2;
    let y = rect.loc.y + (rect.size.h - h) / 2;
    smithay::utils::Rectangle::new((x, y).into(), (w, h).into())
}

impl WindowAnimation {
    /// Current zoom-blur amount (always sharp for clean Shrink & Grow animations).
    pub fn blur(self, _now: Instant) -> f32 {
        0.0
    }

    /// The gravity funnel the window is bent into on its way into (or out of) its icon, in global logical pixels: the
    /// end nearest the icon is pulled in and pinched to 1 px first while the far end is still wide, then follows it.
    /// Drawn smoothly by the warp shader (`gpu_blur::WARP_FRAGMENT`). None for ordinary animations.
    pub fn funnel(self, now: Instant) -> Option<Funnel> {
        // `t` runs from 0 (full window) to 1 (swallowed).
        let (window, icon, t) = match self.curve {
            AnimationCurve::BlackHoleIn => (self.from, self.to, self.progress(now)),
            AnimationCurve::BlackHoleOut => (self.to, self.from, 1.0 - self.progress(now)),
            AnimationCurve::Smooth => return None,
        };
        let ease = |x: f64| { let x = x.clamp(0.0, 1.0); x * x * (3.0 - 2.0 * x) };
        let lerp = |a: f64, b: f64, k: f64| a + (b - a) * k;
        let (wx, wy, ww, wh) = (window.loc.x as f64, window.loc.y as f64, window.size.w as f64, window.size.h as f64);
        let hole = (icon.loc.x as f64 + icon.size.w as f64 / 2.0, icon.loc.y as f64 + icon.size.h as f64 / 2.0);
        let below = hole.1 >= wy + wh / 2.0;
        let (near_edge, far_edge) = if below { (wy + wh, wy) } else { (wy, wy + wh) };
        let near = ease(t / 0.45);
        Some(Funnel {
            far_y: lerp(far_edge, hole.1, ease((t - 0.25) / 0.75)),
            near_y: lerp(near_edge, hole.1, near),
            far_w: lerp(ww, 1.0, ease((t - 0.12) / 0.88)),
            near_w: lerp(ww, 1.0, near),
            far_cx: lerp(wx + ww / 2.0, hole.0, ease((t - 0.3) / 0.7)),
            near_cx: lerp(wx + ww / 2.0, hole.0, near),
            below,
        })
    }

    pub fn progress(self, now: Instant) -> f64 {
        (now.saturating_duration_since(self.started).as_secs_f64() / self.duration.as_secs_f64()).clamp(0.0, 1.0)
    }

    pub fn finished(self, now: Instant) -> bool {
        self.progress(now) >= 1.0
    }

    pub fn frame(self, now: Instant) -> (smithay::utils::Rectangle<f64, Logical>, f32) {
        let raw = self.progress(now);
        let lerp = |a: f64, b: f64, k: f64| a + (b - a) * k;
        // Rectangle between `from` and `to`, travelling centre to centre. `squeeze` stretches the window along the
        // direction it travels and narrows it across (negative values do the opposite), like the shell's MorphAnimator.
        let between = |t: f64, squeeze: f64| {
            let centre = |r: smithay::utils::Rectangle<i32, Logical>| (
                r.loc.x as f64 + r.size.w as f64 * 0.5,
                r.loc.y as f64 + r.size.h as f64 * 0.5,
            );
            let (from, to) = (centre(self.from), centre(self.to));
            let mut w = lerp(self.from.size.w as f64, self.to.size.w as f64, t);
            let mut h = lerp(self.from.size.h as f64, self.to.size.h as f64, t);
            if (to.0 - from.0).abs() >= (to.1 - from.1).abs() {
                w *= 1.0 + squeeze;
                h *= 1.0 - squeeze * 0.65;
            } else {
                h *= 1.0 + squeeze;
                w *= 1.0 - squeeze * 0.65;
            }
            let (w, h) = (w.max(1.0), h.max(1.0));
            smithay::utils::Rectangle::<f64, Logical>::new(
                (lerp(from.0, to.0, t) - w * 0.5, lerp(from.1, to.1, t) - h * 0.5).into(),
                (w, h).into(),
            )
        };
        let ease_out_cubic = |x: f64| 1.0 - (1.0 - x.clamp(0.0, 1.0)).powi(3);

        match self.curve {
            // Open and restore: the window springs out of its icon, overshoots a little and settles.
            AnimationCurve::BlackHoleOut => {
                let (t, decay) = spring(raw, OPEN_DAMPING);
                let squeeze = SQUEEZE * ((raw * SPRING_SPAN / 0.75).min(1.0) * std::f64::consts::PI).sin() * decay;
                let opacity = if self.no_fade { 1.0 } else { ease_out_cubic(raw * SPRING_SPAN / 0.42) as f32 };
                (between(t, if raw >= 1.0 { 0.0 } else { squeeze }), opacity)
            }
            // Minimize and close: ease in and out into the icon with a small anticipatory squeeze.
            AnimationCurve::BlackHoleIn => {
                let t = ease_in_out_quint(raw);
                let squeeze = -SQUEEZE * 0.65 * (raw * std::f64::consts::PI).sin();
                let opacity = if self.no_fade { 1.0 } else { (1.0 - raw * raw).clamp(0.0, 1.0) as f32 };
                (between(t, squeeze), opacity)
            }
            // Maximize, restore from maximized and snapping: a firmer spring. The workspace zoom (no_fade) keeps a plain ease.
            AnimationCurve::Smooth => {
                let t = if self.no_fade {
                    let u = raw - 1.0;
                    const S: f64 = 0.45;
                    1.0 + (S + 1.0) * u * u * u + S * u * u
                } else {
                    spring(raw, RESIZE_DAMPING).0
                };
                let mix = |a: i32, b: i32| lerp(a as f64, b as f64, t);
                let rect = smithay::utils::Rectangle::new(
                    (mix(self.from.loc.x, self.to.loc.x), mix(self.from.loc.y, self.to.loc.y)).into(),
                    (mix(self.from.size.w, self.to.size.w).max(1.0), mix(self.from.size.h, self.to.size.h).max(1.0)).into(),
                );
                let opacity = if self.no_fade { 1.0 } else if self.unmap_on_finish || self.close_on_finish { (1.0 - raw).clamp(0.0, 1.0) as f32 } else { 1.0 };
                (rect, opacity)
            }
        }
    }
}

/// Window motion timings, matching the Welcomer's morph feel.
pub const GROW_DURATION: Duration = Duration::from_millis(700);
pub const SHRINK_DURATION: Duration = Duration::from_millis(440);
pub const TERMINATE_DURATION: Duration = Duration::from_millis(260);
pub const RESIZE_DURATION: Duration = Duration::from_millis(360);
const OPEN_DAMPING: f64 = 0.76;
const RESIZE_DAMPING: f64 = 0.82;
const SQUEEZE: f64 = 0.03;
/// An animation lasts this many spring response times, by which point the spring is visually at rest.
const SPRING_SPAN: f64 = 1.45;

/// Underdamped spring from 0 to 1 over `raw` in 0..=1, with the remaining decay envelope. Exactly 1 at the end.
fn spring(raw: f64, damping: f64) -> (f64, f64) {
    if raw >= 1.0 { return (1.0, 0.0); }
    let omega = std::f64::consts::TAU;
    let time = raw.max(0.0) * SPRING_SPAN;
    let root = (1.0 - damping * damping).sqrt();
    let decay = (-damping * omega * time).exp();
    let phase = omega * root * time;
    (1.0 - decay * (phase.cos() + damping / root * phase.sin()), decay)
}

fn ease_in_out_quint(t: f64) -> f64 {
    if t < 0.5 { 16.0 * t.powi(5) } else { 1.0 - (-2.0 * t + 2.0).powi(5) / 2.0 }
}

/// Where a window with no icon to come from rises from: slightly smaller and a little below its place.
pub fn rise_from(target: smithay::utils::Rectangle<i32, Logical>) -> smithay::utils::Rectangle<i32, Logical> {
    let mut rect = centered_scaled_rect(target, 0.86);
    rect.loc.y += 26;
    rect
}

#[derive(Debug, Clone)]
pub struct HeaderBar {
    pub pointer_loc: Option<Point<f64, Logical>>,
    pub width: u32,
    pub frame_id: u64,
    last_title: String,
    app_id: String,
    pub background: SolidColorBuffer,
    pub hover_highlight: SolidColorBuffer,
    pub controls: [SolidColorBuffer; 4],
    control_marks: [Vec<SolidColorBuffer>; 4],
}

// Match Musify's charcoal title surface (#0A0A0F).
const BG_COLOR: [f32; 4] = [0.0392, 0.0392, 0.0588, 1.0];
const BUTTON_COLORS: [[f32; 4]; 4] = [
    [0.23, 0.125, 0.137, 1.0],
    [0.15, 0.15, 0.18, 1.0],
    [0.15, 0.15, 0.18, 1.0],
    [0.15, 0.15, 0.18, 1.0],
];
const CONTROL_SIZE: i32 = 22;
const CONTROL_GAP: i32 = 6;
const CONTROL_MARK_COLOR: [f32; 4] = [0.94, 0.94, 0.96, 1.0];
const CONTROL_MARK_COLOR_LIGHT: [f32; 4] = [0.10, 0.11, 0.14, 1.0];
pub const OUTLINE_WIDTH: i32 = 2;

/// Light/dark is chosen per app: `~/.config/voltrix/app-themes/<app_id>.json` (`{"theme": "light"}`),
/// where app_id is the app's assembly name. The old global `app-theme.json` is still honoured.
fn is_light_app_theme(app_id: &str) -> bool {
    use std::sync::Mutex;
    use std::time::{Duration, Instant};
    static CACHE: Mutex<Option<HashMap<String, (Instant, bool)>>> = Mutex::new(None);
    let now = Instant::now();
    let Ok(mut guard) = CACHE.lock() else { return false; };
    let cache = guard.get_or_insert_with(HashMap::new);
    if let Some((at, val)) = cache.get(app_id) {
        if now.duration_since(*at) < Duration::from_millis(150) {
            return *val;
        }
    }
    let Some(config) = std::env::var_os("XDG_CONFIG_HOME")
        .filter(|v| !v.is_empty())
        .map(PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|h| PathBuf::from(h).join(".config")))
        .map(|c| c.join("voltrix"))
    else {
        return false;
    };
    let is_light = |p: PathBuf| std::fs::read_to_string(p).ok().map(|s| s.to_ascii_lowercase().contains("\"light\""));
    // app_id comes from the client; only use it as a file name when it is a plain name.
    let per_app = (!app_id.is_empty() && !app_id.contains(['/', '\\']) && !app_id.starts_with('.'))
        .then(|| is_light(config.join("app-themes").join(format!("{app_id}.json"))))
        .flatten();
    let val = per_app.or_else(|| is_light(config.join("app-theme.json"))).unwrap_or(false);
    cache.insert(app_id.to_string(), (now, val));
    val
}

fn control_mark_segments(index: usize) -> &'static [(i32, i32, i32, i32)] {
    const CLOSE: [(i32, i32, i32, i32); 12] = [
        (4, 4, 2, 1), (10, 4, 2, 1), (5, 5, 2, 1), (9, 5, 2, 1),
        (6, 6, 2, 1), (8, 6, 2, 1), (8, 7, 2, 1), (6, 7, 2, 1),
        (9, 8, 2, 1), (5, 8, 2, 1), (10, 9, 2, 1), (4, 9, 2, 1),
    ];
    const MAXIMIZE: [(i32, i32, i32, i32); 4] = [
        (4, 4, 8, 1), (4, 11, 8, 1), (4, 4, 1, 8), (11, 4, 1, 8),
    ];
    const MINIMIZE: [(i32, i32, i32, i32); 1] = [(4, 10, 8, 1)];
    const FULLSCREEN: [(i32, i32, i32, i32); 8] = [
        (3, 4, 4, 1), (3, 4, 1, 4), (9, 4, 4, 1), (12, 4, 1, 4),
        (3, 11, 4, 1), (3, 8, 1, 4), (9, 11, 4, 1), (12, 8, 1, 4),
    ];

    match index {
        0 => &CLOSE,
        1 => &MAXIMIZE,
        2 => &MINIMIZE,
        _ => &FULLSCREEN,
    }
}

pub const HEADER_BAR_HEIGHT: i32 = 40;
pub const OVERLAY_CONTROLS_WIDTH: i32 = 138;
const CONTROL_BUTTON_WIDTH: i32 = 46;
// Windows 11 caption button hover highlights: grey for Minimize/Maximize, crimson red (#C42B1C) for Close.
const HOVER_COLOR_NEUTRAL: [f32; 4] = [0.24, 0.24, 0.28, 0.55];
const HOVER_COLOR_CLOSE: [f32; 4] = [0.769, 0.169, 0.110, 1.0];

impl HeaderBar {
    fn hovered_control_index(&self) -> Option<usize> {
        let loc = self.pointer_loc?;
        let x = loc.x as i32;
        let y = loc.y as i32;
        if y < 0 || y >= HEADER_BAR_HEIGHT {
            return None;
        }
        let controls_start = self.width as i32 - OVERLAY_CONTROLS_WIDTH;
        if x < controls_start || x >= self.width as i32 {
            return None;
        }
        Some(((self.width as i32 - 1 - x) / CONTROL_BUTTON_WIDTH).clamp(0, 2) as usize)
    }

    pub fn pointer_enter(&mut self, loc: Point<f64, Logical>) {
        self.pointer_loc = Some(loc);
    }

    pub fn pointer_leave(&mut self) {
        self.pointer_loc = None;
    }

    pub fn clicked<BackendData: Backend>(
        &self,
        seat: &Seat<AnvilState<BackendData>>,
        state: &mut AnvilState<BackendData>,
        window: &WindowElement,
        serial: Serial,
    ) {
        if let Some(loc) = self.pointer_loc {
            let x = loc.x as i32;
            let frame = state.space.element_bbox(window).unwrap_or_default();
            let border = 4;
            let left = x >= 0 && x < border;
            let right = x >= frame.size.w - border && x < frame.size.w;
            let top = (loc.y as i32) >= 0 && (loc.y as i32) < border;
            let bottom = (loc.y as i32) >= frame.size.h - border && (loc.y as i32) < frame.size.h;
            let mut edges = ResizeEdge::empty();
            if left { edges |= if top { ResizeEdge::TOP_LEFT } else if bottom { ResizeEdge::BOTTOM_LEFT } else { ResizeEdge::LEFT }; }
            if right { edges |= if top { ResizeEdge::TOP_RIGHT } else if bottom { ResizeEdge::BOTTOM_RIGHT } else { ResizeEdge::RIGHT }; }
            if top && !left && !right { edges |= ResizeEdge::TOP; }
            if bottom && !left && !right { edges |= ResizeEdge::BOTTOM; }
            if !edges.is_empty() {
                let elem = window.clone();
                let seat = seat.clone();
                state.handle.insert_idle(move |data| {
                    match elem.0.underlying_surface() {
                        WindowSurface::Wayland(surface) => data.resize_request_xdg(&surface, &seat, serial, edges.into()),
                        #[cfg(feature = "xwayland")]
                        WindowSurface::X11(surface) => data.resize_request_x11(&surface, 0, edges.into()),
                    }
                });
                return;
            }
            let controls_start = self.width as i32 - OVERLAY_CONTROLS_WIDTH;
            if x >= controls_start {
                let index = ((self.width as i32 - 1 - x) / CONTROL_BUTTON_WIDTH).clamp(0, 2) as usize;
                match index {
                    0 => {
                        state.animate_close_window(window);
                    }
                    1 => window.toggle_maximized(state),
                    _ => {
                        state.minimize_window(window);
                    }
                }
                return;
            }
            let double_click = {
                let mut decoration = window.decoration_state();
                let now = Instant::now();
                let repeated = decoration.last_title_click.is_some_and(|(previous, point)| {
                    now.duration_since(previous) <= Duration::from_millis(400)
                        && (point.x - loc.x).abs() <= 5.0
                        && (point.y - loc.y).abs() <= 5.0
                });
                decoration.last_title_click = if repeated { None } else { Some((now, loc)) };
                repeated
            };
            if double_click {
                window.toggle_maximized(state);
                return;
            }
            match window.0.underlying_surface() {
                WindowSurface::Wayland(w) => {
                    let seat = seat.clone();
                    let toplevel = w.clone();
                    state
                        .handle
                        .insert_idle(move |data| data.move_request_xdg(&toplevel, &seat, serial));
                }
                #[cfg(feature = "xwayland")]
                WindowSurface::X11(w) => {
                    let window = w.clone();
                    state
                        .handle
                        .insert_idle(move |data| data.move_request_x11(&window));
                }
            };
        }
    }

    pub fn touch_down<BackendData: Backend>(
        &mut self,
        seat: &Seat<AnvilState<BackendData>>,
        state: &mut AnvilState<BackendData>,
        window: &WindowElement,
        serial: Serial,
    ) {
        if self.pointer_loc.is_some_and(|loc| loc.x < self.width as f64 - 54.0) {
                match window.0.underlying_surface() {
                    WindowSurface::Wayland(w) => {
                        let seat = seat.clone();
                        let toplevel = w.clone();
                        state
                            .handle
                            .insert_idle(move |data| data.move_request_xdg(&toplevel, &seat, serial));
                    }
                    #[cfg(feature = "xwayland")]
                    WindowSurface::X11(w) => {
                        let window = w.clone();
                        state
                            .handle
                            .insert_idle(move |data| data.move_request_x11(&window));
                    }
                };
        }
    }

    pub fn touch_up<BackendData: Backend>(
        &mut self,
        _seat: &Seat<AnvilState<BackendData>>,
        _state: &mut AnvilState<BackendData>,
        _window: &WindowElement,
    ) {
    }

    pub fn redraw(&mut self, width: u32, frame_id: u64, app_id: &str, title: &str) {
        if width == 0 {
            self.width = 0;
            return;
        }

        self.width = width;
        self.frame_id = frame_id;
        let clean = |value: &str, limit: usize| value.replace(['\n', '\r'], " ").chars().take(limit).collect::<String>();
        let app_id = clean(app_id, 160);
        let title = clean(title, 160);
        let app_id = if app_id.trim().is_empty() { "unknown" } else { app_id.trim() };
        let title = if title.trim().is_empty() { "Untitled" } else { title.trim() };
        if self.app_id != app_id {
            self.app_id = app_id.to_string();
        }
        let metadata = format!("{app_id}\n{title}");
        if self.last_title != metadata {
            if let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR").map(PathBuf::from) {
                let directory = runtime_dir.join(format!("voltrix-frame-{}", std::process::id()));
                let path = directory.join(format!("window-{frame_id}.title"));
                let temporary = path.with_extension("title.tmp");
                if std::fs::write(&temporary, &metadata).is_ok() {
                    let _ = std::fs::rename(temporary, path);
                    self.last_title = metadata;
                }
            }
        }
        self.background.update((width as i32, HEADER_BAR_HEIGHT), BG_COLOR);
        if let Some(hovered) = self.hovered_control_index() {
            let color = if hovered == 0 { HOVER_COLOR_CLOSE } else { HOVER_COLOR_NEUTRAL };
            self.hover_highlight.update((CONTROL_BUTTON_WIDTH, HEADER_BAR_HEIGHT), color);
        }
        for (buffer, color) in self.controls.iter_mut().zip(BUTTON_COLORS) {
            buffer.update((CONTROL_SIZE, CONTROL_SIZE), color);
        }
        let close_hovered = self.pointer_loc.is_some_and(|loc| {
            loc.y >= 0.0
                && loc.y < HEADER_BAR_HEIGHT as f64
                && loc.x >= (self.width as i32 - CONTROL_BUTTON_WIDTH) as f64
                && loc.x < self.width as f64
        });
        let light = is_light_app_theme(&self.app_id);
        for (index, marks) in self.control_marks.iter_mut().enumerate() {
            let mark_color = if light && !(index == 0 && close_hovered) {
                CONTROL_MARK_COLOR_LIGHT
            } else {
                CONTROL_MARK_COLOR
            };
            for (buffer, (_, _, mark_width, mark_height)) in
                marks.iter_mut().zip(control_mark_segments(index))
            {
                buffer.update((*mark_width, *mark_height), mark_color);
            }
        }
    }
}

/// How often we're willing to `stat()` a given asset file from the render path.
/// Rendering can run at 60Hz+ per window; polling the filesystem every single
/// frame is wasted I/O on the compositor's only thread.
const AVALONIA_ASSET_STAT_THROTTLE: Duration = Duration::from_millis(250);

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
struct AssetStamp {
    modified: SystemTime,
    length: u64,
}

struct CachedAvaloniaControls {
    /// The file stamp of the buffer currently in `ready`.
    modified: Option<AssetStamp>,
    /// Last decoded, ready-to-render buffer. Kept around and reused while a
    /// newer version is decoding in the background, so render_elements never
    /// has nothing to draw and never blocks waiting for a fresher one.
    ready: Option<MemoryRenderBuffer>,
    /// Set while a worker checks/decodes this file to avoid duplicate work.
    checking: bool,
    last_checked: Instant,
}

/// The render thread only holds this lock to read cached pixels; all filesystem
/// metadata checks and image decoding happen on worker threads.
type DecodeCache = Mutex<HashMap<PathBuf, CachedAvaloniaControls>>;

fn avalonia_frame_buffer(file_name: &str) -> Option<MemoryRenderBuffer> {
    static CACHE: OnceLock<Arc<DecodeCache>> = OnceLock::new();
    let runtime_dir = std::env::var_os("XDG_RUNTIME_DIR").map(PathBuf::from)?;
    let path = runtime_dir
        .join(format!("voltrix-frame-{}", std::process::id()))
        .join(file_name);
    let cache = CACHE.get_or_init(|| Arc::new(Mutex::new(HashMap::new()))).clone();
    // No file I/O happens while rendering, and workers hold this lock only to store a result,
    // so wait for it: giving up here drew the fallback buttons for a frame (a visible flicker).
    let Ok(mut guard) = cache.lock() else { return None; };
    let entry = guard.entry(path.clone()).or_insert_with(|| CachedAvaloniaControls {
        modified: None,
        ready: None,
        checking: false,
        // Force the very first access to check immediately.
        last_checked: Instant::now() - AVALONIA_ASSET_STAT_THROTTLE,
    });

    // Reuse cached pixels between checks. A worker performs the stat and any
    // required decode without blocking input dispatch or frame rendering.
    if entry.last_checked.elapsed() < AVALONIA_ASSET_STAT_THROTTLE || entry.checking {
        return entry.ready.clone();
    }
    entry.last_checked = Instant::now();
    entry.checking = true;
    let stale = entry.ready.clone();
    let known_stamp = entry.modified;
    let cache_for_thread = cache.clone();
    let path_for_thread = path.clone();
    std::thread::spawn(move || {
        let stamp = std::fs::metadata(&path_for_thread).ok().and_then(|metadata| {
            Some(AssetStamp { modified: metadata.modified().ok()?, length: metadata.len() })
        });
        let decoded = stamp.filter(|stamp| Some(*stamp) != known_stamp).and_then(|_| {
            image::open(&path_for_thread).ok().map(|image| {
                let rgba = image.into_rgba8();
                let size = (rgba.width() as i32, rgba.height() as i32);
                MemoryRenderBuffer::from_slice(
                    rgba.as_raw(),
                    Fourcc::Abgr8888,
                    size,
                    4,
                    smithay::utils::Transform::Normal,
                    None,
                )
            })
        });
        if let Ok(mut guard) = cache_for_thread.lock() {
            if let Some(entry) = guard.get_mut(&path_for_thread) {
                entry.checking = false;
                if let (Some(stamp), Some(buffer)) = (stamp, decoded) {
                    entry.modified = Some(stamp);
                    entry.ready = Some(buffer);
                }
            }
        }
    });

    stale
}

fn avalonia_controls_buffer() -> Option<MemoryRenderBuffer> {
    avalonia_frame_buffer("controls.png")
}

fn avalonia_controls_buffer_light() -> Option<MemoryRenderBuffer> {
    // Recolour the shared caption-button sprite once. Retry while it does not exist yet,
    // so an early call before the shell wrote controls.png does not pin the white fallback.
    static LIGHT_BUF: Mutex<Option<MemoryRenderBuffer>> = Mutex::new(None);
    let Ok(mut guard) = LIGHT_BUF.try_lock() else { return None; };
    if guard.is_none() {
        let runtime_dir = std::env::var_os("XDG_RUNTIME_DIR").map(PathBuf::from)?;
        let path = runtime_dir
            .join(format!("voltrix-frame-{}", std::process::id()))
            .join("controls.png");
        let bytes = std::fs::read(path).ok()?;
        let mut rgba = image::load_from_memory(&bytes).ok()?.to_rgba8();
        let size = (rgba.width() as i32, rgba.height() as i32);
        for px in rgba.pixels_mut() {
            let a = px[3] as u32;
            px[0] = ((25 * a) / 255) as u8;
            px[1] = ((28 * a) / 255) as u8;
            px[2] = ((36 * a) / 255) as u8;
        }
        *guard = Some(MemoryRenderBuffer::from_slice(
            rgba.as_raw(),
            Fourcc::Abgr8888,
            size,
            4,
            smithay::utils::Transform::Normal,
            None,
        ));
    }
    guard.clone()
}

impl HeaderBar {
    /// Render only the OS window caption buttons (no opaque titlebar background
    /// and no brand icon/title) for Windows 11-style extended-titlebar windows.
    pub fn render_overlay_controls<R, C>(
        &self,
        renderer: &mut R,
        location: Point<i32, smithay::utils::Physical>,
        scale: smithay::utils::Scale<f64>,
        alpha: f32,
    ) -> Vec<C>
    where
        R: Renderer + ImportAll + ImportMem,
        R::TextureId: Send + Clone + 'static,
        C: From<WindowBaseRenderElement<R>>,
    {
        let mut elements = Vec::with_capacity(1 + self.controls.len() + 28);
        let avalonia_controls = (if is_light_app_theme(&self.app_id) {
            avalonia_controls_buffer_light().or_else(avalonia_controls_buffer)
        } else {
            avalonia_controls_buffer()
        }).and_then(|buffer| {
            let x = (self.width as i32 - OVERLAY_CONTROLS_WIDTH).max(0);
            let control_location = location + Point::from(((x as f64 * scale.x) as i32, 0));
            MemoryRenderBufferRenderElement::from_buffer(
                renderer,
                control_location.to_f64(),
                &buffer,
                Some(alpha),
                None,
                None,
                Kind::Unspecified,
            ).ok()
        });
        if let Some(controls) = avalonia_controls {
            elements.push(WindowBaseRenderElement::Avalonia(controls).into());
            if let Some(hovered) = self.hovered_control_index() {
                let hx = (self.width as i32 - (hovered as i32 + 1) * CONTROL_BUTTON_WIDTH).max(0);
                let hover_loc = location + Point::from(((hx as f64 * scale.x) as i32, 0));
                elements.push(WindowBaseRenderElement::Decoration(SolidColorRenderElement::from_buffer(
                    &self.hover_highlight, hover_loc, scale, alpha, Kind::Unspecified,
                )).into());
            }
        } else {
            for (index, buffer) in self.controls.iter().take(3).enumerate() {
                let x = self.width as i32 - 8 - CONTROL_SIZE - index as i32 * (CONTROL_SIZE + CONTROL_GAP);
                let y = ((HEADER_BAR_HEIGHT - CONTROL_SIZE) / 2) as f64;
                let control_location = location + Point::from(((x as f64 * scale.x) as i32, (y * scale.y) as i32));
                for (mark, (mark_x, mark_y, _, _)) in self.control_marks[index]
                    .iter()
                    .zip(control_mark_segments(index))
                {
                    let mark_location = location + Point::from((
                        ((x + *mark_x) as f64 * scale.x) as i32,
                        ((y as i32 + *mark_y) as f64 * scale.y) as i32,
                    ));
                    elements.push(WindowBaseRenderElement::Decoration(SolidColorRenderElement::from_buffer(
                        mark, mark_location, scale, alpha, Kind::Unspecified,
                    )).into());
                }
                elements.push(WindowBaseRenderElement::Decoration(SolidColorRenderElement::from_buffer(
                    buffer, control_location, scale, alpha, Kind::Unspecified,
                )).into());
            }
        }
        elements
    }
}

impl<R> AsRenderElements<R> for HeaderBar
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Send + Clone + 'static,
{
    type RenderElement = WindowBaseRenderElement<R>;

    fn render_elements<C: From<Self::RenderElement>>(
        &self,
        renderer: &mut R,
        location: Point<i32, smithay::utils::Physical>,
        scale: smithay::utils::Scale<f64>,
        alpha: f32,
    ) -> Vec<C> {
        let mut elements = Vec::with_capacity(2 + self.controls.len() + 32);
        let brand_path = format!("brand-{}.png", self.frame_id);
        let avalonia_brand = avalonia_frame_buffer(&brand_path).and_then(|buffer| {
            let brand_location = location;
            MemoryRenderBufferRenderElement::from_buffer(
                renderer,
                brand_location.to_f64(),
                &buffer,
                Some(alpha),
                None,
                None,
                Kind::Unspecified,
            ).ok()
        });
        if let Some(brand) = avalonia_brand {
            elements.push(WindowBaseRenderElement::Avalonia(brand).into());
        }
        let avalonia_controls = (if is_light_app_theme(&self.app_id) {
            avalonia_controls_buffer_light().or_else(avalonia_controls_buffer)
        } else {
            avalonia_controls_buffer()
        }).and_then(|buffer| {
            let x = (self.width as i32 - OVERLAY_CONTROLS_WIDTH).max(0);
            let control_location = location + Point::from(((x as f64 * scale.x) as i32, 0));
            MemoryRenderBufferRenderElement::from_buffer(
                renderer,
                control_location.to_f64(),
                &buffer,
                Some(alpha),
                None,
                None,
                Kind::Unspecified,
            ).ok()
        });
        if let Some(controls) = avalonia_controls {
            elements.push(WindowBaseRenderElement::Avalonia(controls).into());
            if let Some(hovered) = self.hovered_control_index() {
                let hx = (self.width as i32 - (hovered as i32 + 1) * CONTROL_BUTTON_WIDTH).max(0);
                let hover_loc = location + Point::from(((hx as f64 * scale.x) as i32, 0));
                elements.push(WindowBaseRenderElement::Decoration(SolidColorRenderElement::from_buffer(
                    &self.hover_highlight, hover_loc, scale, alpha, Kind::Unspecified,
                )).into());
            }
        } else {
            for (index, buffer) in self.controls.iter().take(3).enumerate() {
                let x = self.width as i32 - 8 - CONTROL_SIZE - index as i32 * (CONTROL_SIZE + CONTROL_GAP);
                let y = ((HEADER_BAR_HEIGHT - CONTROL_SIZE) / 2) as f64;
                let control_location = location + Point::from(((x as f64 * scale.x) as i32, (y * scale.y) as i32));
                for (mark, (mark_x, mark_y, _, _)) in self.control_marks[index]
                    .iter()
                    .zip(control_mark_segments(index))
                {
                    let mark_location = location + Point::from((
                        ((x + *mark_x) as f64 * scale.x) as i32,
                        ((y as i32 + *mark_y) as f64 * scale.y) as i32,
                    ));
                    elements.push(WindowBaseRenderElement::Decoration(SolidColorRenderElement::from_buffer(
                        mark, mark_location, scale, alpha, Kind::Unspecified,
                    )).into());
                }
                elements.push(WindowBaseRenderElement::Decoration(SolidColorRenderElement::from_buffer(
                    buffer, control_location, scale, alpha, Kind::Unspecified,
                )).into());
            }
        }
        // Smithay's OutputDamageTracker draws render elements in reverse
        // iterator order. Put the opaque bar last so it is drawn first and
        // cannot cover the buttons and their glyphs.
        elements.push(WindowBaseRenderElement::Decoration(SolidColorRenderElement::from_buffer(
            &self.background, location, scale, alpha, Kind::Unspecified,
        )).into());
        elements
    }
}

impl WindowElement {
    pub fn toggle_maximized<BackendData: Backend>(&self, state: &mut AnvilState<BackendData>) {
                        let elem = self.clone();
                        state.handle.insert_idle(move |data| {
                            let is_maximized = { elem.decoration_state().is_maximized };
                            if is_maximized {
                                match elem.0.underlying_surface() {
                                    WindowSurface::Wayland(surface) => {
                                        <AnvilState<BackendData> as smithay::wayland::shell::xdg::XdgShellHandler>::unmaximize_request(data, surface.clone());
                                    }
                                    #[cfg(feature = "xwayland")]
                                    WindowSurface::X11(surface) => {
                                        let from = data.space.element_bbox(&elem).unwrap_or_default();
                                        let restore = {
                                            let mut decoration = elem.decoration_state();
                                            decoration.is_maximized = false;
                                            decoration.maximized_output = None;
                                            decoration.restore_geometry.take()
                                        };
                                        if let Some(geometry) = restore {
                                            elem.start_animation(from, geometry, false);
                                            data.space.relocate_element(&elem, geometry.loc);
                                            let _ = surface.set_maximized(false);
                                            let mut client_geometry = geometry;
                                            if elem.decoration_state().is_ssd {
                                                client_geometry.size.h = (client_geometry.size.h - HEADER_BAR_HEIGHT).max(1);
                                            }
                                            elem.decoration_state().animation_x11_geometry = Some(client_geometry);
                                        }
                                    }
                                }
                                return;
                            }
                            match elem.0.underlying_surface() {
                                WindowSurface::Wayland(surface) => <AnvilState<BackendData> as smithay::wayland::shell::xdg::XdgShellHandler>::maximize_request(data, surface.clone()),
                                #[cfg(feature = "xwayland")]
                                WindowSurface::X11(surface) => data.maximize_request_x11(&surface),
                            }
                        });
    }

    pub fn decoration_state(&self) -> RefMut<'_, WindowState> {
        static NEXT_FRAME_ID: AtomicU64 = AtomicU64::new(1);
        self.user_data().insert_if_missing(|| {
            RefCell::new(WindowState {
                frame_id: NEXT_FRAME_ID.fetch_add(1, Ordering::Relaxed),
                is_ssd: false,
                extended_titlebar: false,
                is_active: false,
                is_hovered: false,
                output_focus_order: HashMap::new(),
                output_hovered: std::collections::HashSet::new(),
                is_maximized: false,
                pinned_top: false,
                open_size_checked: false,
                maximized_output: None,
                launch_animation_pending: false,
                launch_animation_deadline: None,
                last_title_click: None,
                last_super_click: None,
                restore_geometry: None,
                is_snapped: false,
                fullscreen_restore_geometry: None,
                animation: None,
                animation_configure_pending: false,
                animation_configure_sent_at: None,
                animation_x11_geometry: None,
                minimized_target: None,
                icon_target: None,
                minimize_restore_geometry: None,
                header_bar: HeaderBar {
                    pointer_loc: None,
                    width: 0,
                    frame_id: 0,
                    last_title: String::new(),
                    app_id: String::new(),
                    background: SolidColorBuffer::default(),
                    hover_highlight: SolidColorBuffer::default(),
                    controls: std::array::from_fn(|_| SolidColorBuffer::default()),
                    control_marks: std::array::from_fn(|index| {
                        control_mark_segments(index)
                            .iter()
                            .map(|_| SolidColorBuffer::default())
                            .collect()
                    }),
                },
                outline: AppWindowBorder::default(),
            })
        });

        let mut state = self.user_data()
            .get::<RefCell<WindowState>>()
            .unwrap()
            .borrow_mut();
        // Treat shell/auth roles exactly like the Desktop root throughout the
        // entire geometry, input, and rendering pipeline. Keeping this guard
        // here prevents any late xdg-decoration/configure event from reviving
        // the app titlebar or its edge/close hit targets on these surfaces.
        if self.role() != super::WindowRole::Application {
            state.is_ssd = false;
            state.extended_titlebar = false;
        }
        state
    }

    pub fn set_ssd(&self, ssd: bool) {
        // A late xdg-decoration update must not restore app chrome on an
        // authentication or shell surface after title-based role promotion.
        // The title check also covers the first configure, before the
        // compositor has promoted the toplevel to its dedicated shell role.
        self.decoration_state().is_ssd = ssd
            && self.role() == super::WindowRole::Application
            && !self.is_authentication_surface();
    }

    pub fn set_extended_titlebar(&self, enabled: bool) {
        self.decoration_state().extended_titlebar = enabled
            && self.role() == super::WindowRole::Application
            && !self.is_authentication_surface();
    }

    pub fn start_animation(
        &self,
        from: smithay::utils::Rectangle<i32, Logical>,
        to: smithay::utils::Rectangle<i32, Logical>,
        unmap_on_finish: bool,
    ) {
        let mut state = self.decoration_state();
        let now = Instant::now();
        let from = state.animation.map(|animation| {
            let (rect, _) = animation.frame(now);
            rect.to_i32_round()
        }).unwrap_or(from);
        state.animation_configure_pending = false;
        state.animation_configure_sent_at = None;
        state.animation_x11_geometry = None;
        state.animation = Some(WindowAnimation {
            from,
            to,
            started: now,
            duration: RESIZE_DURATION,
            unmap_on_finish,
            close_on_finish: false,
            blur_from: 0.0,
            blur_to: 0.0,
            no_fade: false,
            curve: AnimationCurve::Smooth,
        });
    }

    /// Morph into the icon (Minimize, Close and Terminate/End Task).
    pub fn start_black_hole_in(
        &self,
        from: smithay::utils::Rectangle<i32, Logical>,
        to: smithay::utils::Rectangle<i32, Logical>,
        duration: Duration,
        _blur_to: f32,
        unmap_on_finish: bool,
        close_on_finish: bool,
    ) {
        let now = Instant::now();
        let mut state = self.decoration_state();
        let from = state.animation.map(|animation| {
            let (rect, _) = animation.frame(now);
            smithay::utils::Rectangle::new(
                (rect.loc.x.round() as i32, rect.loc.y.round() as i32).into(),
                (rect.size.w.round().max(1.0) as i32, rect.size.h.round().max(1.0) as i32).into(),
            )
        }).unwrap_or(from);
        state.launch_animation_deadline = None;
        state.animation_configure_pending = false;
        state.animation_configure_sent_at = None;
        state.animation_x11_geometry = None;
        state.animation = Some(WindowAnimation {
            from,
            to,
            started: now,
            duration,
            unmap_on_finish,
            close_on_finish,
            blur_from: 0.0,
            blur_to: 0.0,
            no_fade: false,
            curve: AnimationCurve::BlackHoleIn,
        });
    }

    /// Morph out of the icon (Launch and Restore/Unminimize). Reverses smoothly from wherever a running animation is.
    pub fn start_black_hole_out(
        &self,
        from: smithay::utils::Rectangle<i32, Logical>,
        to: smithay::utils::Rectangle<i32, Logical>,
        duration: Duration,
        _blur_from: f32,
    ) {
        let now = Instant::now();
        let mut state = self.decoration_state();
        let from = state.animation.map(|animation| animation.frame(now).0.to_i32_round())
            .unwrap_or(if from == to { rise_from(to) } else { from });
        state.animation_configure_pending = false;
        state.animation_configure_sent_at = None;
        state.animation_x11_geometry = None;
        state.animation = Some(WindowAnimation {
            from,
            to,
            started: now,
            duration,
            unmap_on_finish: false,
            close_on_finish: false,
            blur_from: 0.0,
            blur_to: 0.0,
            no_fade: false,
            curve: AnimationCurve::BlackHoleOut,
        });
    }

    /// A zoom with radial blur and no fade (workspace switching): the window is scaled from `from` to `to` while the blur goes from
    /// `blur_from` to `blur_to`. The client is not resized; the renderer only scales what it already drew.
    pub fn start_zoom_animation(
        &self,
        from: smithay::utils::Rectangle<i32, Logical>,
        to: smithay::utils::Rectangle<i32, Logical>,
        blur_from: f32,
        blur_to: f32,
        duration: Duration,
    ) {
        let mut state = self.decoration_state();
        state.animation_configure_pending = false;
        state.animation_configure_sent_at = None;
        state.animation_x11_geometry = None;
        state.animation = Some(WindowAnimation {
            from, to, started: Instant::now(), duration, unmap_on_finish: false, close_on_finish: false, blur_from, blur_to, no_fade: true,
            curve: AnimationCurve::Smooth,
        });
    }

    pub fn start_close_animation(
        &self,
        from: smithay::utils::Rectangle<i32, Logical>,
        target: smithay::utils::Rectangle<i32, Logical>,
    ) {
        self.start_black_hole_in(from, target, SHRINK_DURATION, 0.0, false, true);
    }

    pub fn start_launch_animation(
        &self,
        target: smithay::utils::Rectangle<i32, Logical>,
        output_origin: Point<i32, Logical>,
    ) {
        // 1. Check tab tear-off morph origin, then exact clicked Dock/MiniDock/FavDock icon rect, then compositor click.
        let mut morph_from = None;
        let mut exact_icon = None;
        if let Some(runtime) = std::env::var_os("XDG_RUNTIME_DIR") {
            let rt = std::path::PathBuf::from(runtime);
            let path = rt.join("voltrix-morph-spawn");
            if let Ok(meta) = std::fs::metadata(&path) {
                let fresh = meta
                    .modified()
                    .ok()
                    .and_then(|m| std::time::SystemTime::now().duration_since(m).ok())
                    .map(|age| age < Duration::from_millis(2500))
                    .unwrap_or(false);
                if fresh {
                    if let Ok(text) = std::fs::read_to_string(&path) {
                        let _ = std::fs::remove_file(&path);
                        let mut parts = text.split_whitespace();
                        if let (Some(xs), Some(ys)) = (parts.next(), parts.next()) {
                            if let (Ok(cx), Ok(cy)) = (xs.parse::<i32>(), ys.parse::<i32>()) {
                                morph_from = Some(smithay::utils::Rectangle::new(
                                    (output_origin.x + (cx - 36).max(0), output_origin.y + (cy + 12).max(0)).into(),
                                    (240, 42).into(),
                                ));
                            }
                        }
                    }
                } else {
                    let _ = std::fs::remove_file(&path);
                }
            }

            if morph_from.is_none() {
                let launch_path = rt.join("voltrix-launch-origin");
                if let Ok(meta) = std::fs::metadata(&launch_path) {
                    let fresh = meta
                        .modified()
                        .ok()
                        .and_then(|m| std::time::SystemTime::now().duration_since(m).ok())
                        .map(|age| age < Duration::from_millis(4500))
                        .unwrap_or(false);
                    if fresh {
                        if let Ok(text) = std::fs::read_to_string(&launch_path) {
                            let _ = std::fs::remove_file(&launch_path);
                            let nums: Vec<i32> = text
                                .split_whitespace()
                                .filter_map(|s| s.parse::<i32>().ok())
                                .collect();
                            if nums.len() >= 4 {
                                exact_icon = Some(smithay::utils::Rectangle::new(
                                    (output_origin.x + nums[0], output_origin.y + nums[1]).into(),
                                    (nums[2].max(24), nums[3].max(24)).into(),
                                ));
                            }
                        }
                    } else {
                        let _ = std::fs::remove_file(&launch_path);
                    }
                }
            }
        }

        let clicked_icon = exact_icon.or_else(take_launch_click);
        if clicked_icon.is_some() { self.decoration_state().icon_target = clicked_icon; }
        let from = morph_from.or(clicked_icon).unwrap_or_else(|| rise_from(target));
        self.start_black_hole_out(from, target, GROW_DURATION, 0.0);
        self.decoration_state().launch_animation_deadline = None;
    }
}

/// Looks up the exact screen rectangle of an app's Dock / MiniDock / FavDock icon
/// published by VoltDsk in `$XDG_RUNTIME_DIR/voltrix-icon-rects.tsv`.
pub fn icon_origin_for_app(
    app_id: &str,
    title: &str,
    fallback_output: smithay::utils::Rectangle<i32, Logical>,
) -> Option<smithay::utils::Rectangle<i32, Logical>> {
    let runtime = std::env::var_os("XDG_RUNTIME_DIR")?;
    let path = std::path::PathBuf::from(runtime).join("voltrix-icon-rects.tsv");
    let text = std::fs::read_to_string(&path).ok()?;
    let id_low = app_id.to_ascii_lowercase();
    let title_low = title.to_ascii_lowercase();
    let mut best = None;
    for line in text.lines() {
        let parts: Vec<&str> = line.split('\t').collect();
        if parts.len() != 5 { continue; }
        let key = parts[0].to_ascii_lowercase();
        if key.is_empty() { continue; }
        let matched = (!id_low.is_empty() && (id_low == key || id_low.contains(&key) || key.contains(&id_low)))
            || (!title_low.is_empty() && (title_low == key || title_low.contains(&key)));
        if !matched { continue; }
        if let (Ok(x), Ok(y), Ok(w), Ok(h)) = (
            parts[1].parse::<i32>(),
            parts[2].parse::<i32>(),
            parts[3].parse::<i32>(),
            parts[4].parse::<i32>(),
        ) {
            best = Some(smithay::utils::Rectangle::new(
                (fallback_output.loc.x + x, fallback_output.loc.y + y).into(),
                (w.max(24), h.max(24)).into(),
            ));
            if id_low == key { break; }
        }
    }
    best
}

static LAUNCH_CLICK: std::sync::Mutex<Option<(smithay::utils::Rectangle<i32, Logical>, Instant)>> = std::sync::Mutex::new(None);

/// Whether a point is where the shell keeps app icons: the bottom strip (Dock, MiniDock, FavDock) or the left rail (tray).
pub fn in_icon_zone(point: (i32, i32), output: smithay::utils::Rectangle<i32, Logical>) -> bool {
    output.contains(smithay::utils::Point::from(point))
        && (point.1 >= output.loc.y + output.size.h - 120 || point.0 < output.loc.x + 72)
}

pub fn icon_rect(point: (i32, i32)) -> smithay::utils::Rectangle<i32, Logical> {
    smithay::utils::Rectangle::new((point.0 - 24, point.1 - 24).into(), (48, 48).into())
}

pub fn record_launch_click(icon: smithay::utils::Rectangle<i32, Logical>) {
    if let Ok(mut click) = LAUNCH_CLICK.lock() { *click = Some((icon, Instant::now())); }
}

/// The icon clicked in the last 8 s, used once: the window that opens next grows out of it.
fn take_launch_click() -> Option<smithay::utils::Rectangle<i32, Logical>> {
    LAUNCH_CLICK.lock().ok()?.take()
        .filter(|(_, at)| at.elapsed() < Duration::from_secs(8))
        .map(|(icon, _)| icon)
}

#[cfg(test)]
mod morph_tests {
    use super::*;

    #[test]
    fn a_closing_window_morphs_all_the_way_into_its_icon() {
        let started = Instant::now();
        let window = smithay::utils::Rectangle::new((100, 50).into(), (1200, 700).into());
        let animation = WindowAnimation {
            from: window, to: icon_rect((800, 870)), started, duration: Duration::from_millis(400), unmap_on_finish: true,
            close_on_finish: false, blur_from: 0.0, blur_to: 0.2, no_fade: false, curve: AnimationCurve::BlackHoleIn,
        };
        let (first, solid) = animation.frame(started);
        assert!((first.size.w - 1200.0).abs() < 1.0 && (first.size.h - 700.0).abs() < 1.0 && solid == 1.0);
        let (middle, _) = animation.frame(started + Duration::from_millis(100));
        assert!(middle.size.w > 48.0 && middle.size.w < 1200.0 && middle.size.h > 48.0 && middle.size.h < 700.0);
        let (last, gone) = animation.frame(started + Duration::from_millis(400));
        assert!((last.size.w - 48.0).abs() < 1.0 && (last.size.h - 48.0).abs() < 1.0 && (last.loc.x - 776.0).abs() < 1.0 && gone < 0.001);
        assert_eq!(animation.blur(started + Duration::from_millis(300)), 0.0);
    }
}

#[cfg(test)]
mod spring_tests {
    use super::*;

    #[test]
    fn an_opening_window_grows_out_of_its_icon_overshoots_and_settles() {
        let started = Instant::now();
        let window = smithay::utils::Rectangle::new((100, 50).into(), (1200, 700).into());
        let animation = WindowAnimation {
            from: icon_rect((800, 870)), to: window, started, duration: GROW_DURATION, unmap_on_finish: false,
            close_on_finish: false, blur_from: 0.0, blur_to: 0.0, no_fade: false, curve: AnimationCurve::BlackHoleOut,
        };
        let (first, hidden) = animation.frame(started);
        assert!((first.size.w - 48.0).abs() < 1.0 && (first.size.h - 48.0).abs() < 1.0 && hidden < 0.001);
        let widest = (1..700).map(|ms| animation.frame(started + Duration::from_millis(ms)).0.size.w).fold(0.0, f64::max);
        assert!(widest > 1200.0 && widest < 1260.0, "small overshoot: {widest}");
        let (last, solid) = animation.frame(started + GROW_DURATION);
        assert!((last.size.w - 1200.0).abs() < 0.001 && (last.loc.y - 50.0).abs() < 0.001 && solid == 1.0);
    }
}

#[cfg(test)]
mod funnel_tests {
    use super::*;

    #[test]
    fn the_near_end_pinches_to_one_pixel_while_the_far_end_is_still_shrinking() {
        let started = Instant::now();
        let window = smithay::utils::Rectangle::new((100, 50).into(), (1200, 700).into());
        let animation = WindowAnimation {
            from: window, to: icon_rect((300, 870)), started, duration: Duration::from_millis(1000), unmap_on_finish: true,
            close_on_finish: false, blur_from: 0.0, blur_to: 0.0, no_fade: false, curve: AnimationCurve::BlackHoleIn,
        };
        let at = |ms: u64| animation.funnel(started + Duration::from_millis(ms)).unwrap();
        let start = at(0);
        assert!((start.far_w - 1200.0).abs() < 0.5 && (start.near_w - 1200.0).abs() < 0.5 && start.below);
        assert!((start.bounds().size.h - 700.0).abs() < 0.5);
        let mid = at(450);
        assert!(mid.near_w < 1.5 && (mid.near_y - 870.0).abs() < 2.0 && (mid.near_cx - 300.0).abs() < 2.0);
        assert!(mid.far_w > 400.0 && mid.far_w < 1100.0, "far end still shrinking: {}", mid.far_w);
        assert!(mid.row(0.5).0 < mid.far_w * 0.4, "concave neck");
        let end = at(1000);
        assert!(end.far_w <= 1.0 && (end.far_y - 870.0).abs() < 0.5);
        // Opening plays the same shapes backwards.
        let open = WindowAnimation { from: icon_rect((300, 870)), to: window, curve: AnimationCurve::BlackHoleOut, ..animation };
        assert!((open.funnel(started + Duration::from_millis(550)).unwrap().near_w - mid.near_w).abs() < 0.5);
    }
}

#[cfg(test)]
mod icon_target_tests {
    use super::*;

    #[test]
    fn only_dock_and_tray_areas_count_as_icons() {
        let output = smithay::utils::Rectangle::new((0, 0).into(), (1600, 900).into());
        assert!(in_icon_zone((800, 870), output) && in_icon_zone((30, 400), output));
        assert!(!in_icon_zone((800, 400), output) && !in_icon_zone((800, 2000), output));
        record_launch_click(icon_rect((800, 870)));
        assert_eq!(take_launch_click(), Some(icon_rect((800, 870))));
        assert_eq!(take_launch_click(), None);
    }
}

pub fn dismiss_target(output: smithay::utils::Rectangle<i32, Logical>) -> smithay::utils::Rectangle<i32, Logical> {
    smithay::utils::Rectangle::new(
        (output.loc.x + output.size.w / 2 + 2, output.loc.y + output.size.h - 81).into(),
        (48, 48).into(),
    )
}
