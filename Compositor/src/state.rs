#[cfg(feature = "xwayland")]
use std::os::unix::io::OwnedFd;
use std::{
    collections::{HashMap, HashSet},
    fs::{self, OpenOptions},
    io::{Read, Write},
    os::unix::{net::UnixListener, fs::{OpenOptionsExt, PermissionsExt}, io::AsRawFd},
    path::{Path, PathBuf},
    process::{Child, Command},
    sync::{Arc, atomic::AtomicBool},
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};

use tracing::{info, warn};

fn config_home_for_child() -> Option<PathBuf> {
    std::env::var_os("XDG_CONFIG_HOME")
        .map(PathBuf::from)
        .filter(|path| path.is_dir())
        .or_else(|| std::env::var_os("HOME").map(|home| PathBuf::from(home).join(".config")))
}

pub const MODE_COUNT: usize = 3;

#[derive(Clone, Debug)]
pub struct DisplayWorkspaceState {
    pub mode_current: usize,
    pub workspace_current: usize,
    pub workspace_count: usize,
    pub mode_workspace_current: [usize; MODE_COUNT],
    pub mode_workspace_count: [usize; MODE_COUNT],
}

impl DisplayWorkspaceState {
    fn new(initial_mode: usize) -> Self {
        Self {
            mode_current: initial_mode.min(MODE_COUNT - 1),
            workspace_current: 0,
            workspace_count: 4,
            mode_workspace_current: [0; MODE_COUNT],
            mode_workspace_count: [4; MODE_COUNT],
        }
    }
}

fn initial_mode_index() -> usize {
    let Some(root) = config_home_for_child() else { return 0; };
    let Ok(text) = fs::read_to_string(root.join("voltrix/current-mode.json")) else { return 0; };
    let lower = text.to_ascii_lowercase();
    if lower.contains("\"design\"") { 1 }
    else if lower.contains("\"gaming\"") || lower.contains("\"study\"") { 2 }
    else { 0 }
}

fn keyboard_settings() -> Vec<String> {
    let defaults = vec!["evdev".into(), "pc105".into(), "us".into(), "".into(), "".into()];
    let Some(root) = config_home_for_child() else { return defaults; };
    let Ok(text) = fs::read_to_string(root.join("voltrix/keymap.tsv")) else { return defaults; };
    let fields = text.trim_end_matches(['\r', '\n']).split('\t').map(str::to_owned).collect::<Vec<_>>();
    if fields.len() == 5 && !fields[2].is_empty() { fields } else { defaults }
}

fn keyboard_config(fields: &[String]) -> XkbConfig<'_> {
    XkbConfig { rules: &fields[0], model: &fields[1], layout: &fields[2], variant: &fields[3], options: Some(fields[4].clone()) }
}

pub(crate) fn client_output_scale(scale: f64) -> OutputScale {
    if scale.fract().abs() < f64::EPSILON {
        OutputScale::Integer(scale as i32)
    } else {
        // Integer-only Wayland clients use this value to size their buffers.
        // Rounding 1.5 up to 2 makes those buffers appear 25% too small when
        // the compositor maps them onto a 1.5x output. Fractional-aware
        // clients still receive the exact scale through the fractional-scale
        // protocol.
        OutputScale::Custom {
            advertised_integer: scale.floor().max(1.0) as i32,
            fractional: scale,
        }
    }
}

pub(crate) fn saved_output_scale(name: &str) -> Option<f64> {
    let path = config_home_for_child()?.join("voltrix/display-scales.tsv");
    fs::read_to_string(path).ok()?.lines().find_map(|line| {
        let (output, value) = line.split_once('\t')?;
        let scale = value.parse::<f64>().ok()?;
        (output == name && scale.is_finite() && (0.25..=4.0).contains(&scale)).then_some(scale)
    })
}

pub(crate) fn parse_rotation_transform(degrees: u16) -> Option<Transform> {
    match degrees {
        0 | 360 => Some(Transform::Normal),
        90 => Some(Transform::_90),
        180 => Some(Transform::_180),
        270 => Some(Transform::_270),
        _ => None,
    }
}

pub(crate) fn saved_output_transform(name: &str) -> Option<Transform> {
    let path = config_home_for_child()?.join("voltrix/display-rotations.tsv");
    fs::read_to_string(path).ok()?.lines().find_map(|line| {
        let (output, value) = line.split_once('\t')?;
        if output != name {
            return None;
        }
        value.trim().parse::<u16>().ok().and_then(parse_rotation_transform)
    })
}

pub(crate) struct ProjectionHidden(pub std::sync::atomic::AtomicBool);
/// In Duplicate mode, the output whose desktop this one shows.
#[derive(Default)]
pub(crate) struct ProjectionMirror(std::sync::Mutex<Option<Output>>);
/// Original scale of an output while Duplicate overrides it.
#[derive(Default)]
struct PreMirrorScale(std::sync::Mutex<Option<f64>>);
/// The output whose shell, fullscreen window and panel data `output` displays (itself unless it mirrors another).
pub(crate) fn projection_source(output: &Output) -> Output {
    output.user_data().get::<ProjectionMirror>()
        .and_then(|mirror| mirror.0.lock().unwrap().clone())
        .unwrap_or_else(|| output.clone())
}
/// Outputs the pointer and application windows may use: not switched off by First/Second, not a duplicate.
pub(crate) fn pointer_outputs(space: &Space<WindowElement>) -> Vec<Output> {
    space.outputs().filter(|output| projection_source(output) == **output
        && !output.user_data().get::<ProjectionHidden>().is_some_and(|flag| flag.0.load(std::sync::atomic::Ordering::Relaxed)))
        .cloned().collect()
}
/// Scale and top-left corner that make a mirror show all of a `source` sized desktop, centered.
fn mirror_fit(source: (i32, i32), physical: (i32, i32)) -> (f64, (i32, i32)) {
    let scale = (f64::from(physical.0) / f64::from(source.0.max(1)))
        .min(f64::from(physical.1) / f64::from(source.1.max(1)));
    // Fractional scale travels in 1/120 steps; round down so the whole source stays visible.
    let scale = ((scale * 120.0).floor() / 120.0).max(0.5);
    let spare = |physical: i32, source: i32| ((f64::from(physical) / scale).round() as i32 - source).max(0);
    (scale, (-spare(physical.0, source.0) / 2, -spare(physical.1, source.1) / 2))
}
#[cfg(test)]
mod projection_tests {
    #[test]
    fn mirror_shows_the_whole_source_centered() {
        let (scale, (x, y)) = super::mirror_fit((1707, 1067), (1920, 1080));
        assert!(1920.0 / scale >= 1707.0 && 1080.0 / scale >= 1067.0);
        assert!(x < 0 && (-3..=0).contains(&y));
        assert_eq!(super::mirror_fit((1920, 1080), (1920, 1080)), (1.0, (0, 0)));
    }
}
pub(crate) static LOCKED_RENDER: AtomicBool = AtomicBool::new(false);
static LAST_USER_ACTIVITY_SECS: std::sync::atomic::AtomicU64 = std::sync::atomic::AtomicU64::new(0);

fn current_epoch_secs() -> u64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

pub(crate) fn record_user_activity() {
    LAST_USER_ACTIVITY_SECS.store(current_epoch_secs(), std::sync::atomic::Ordering::Relaxed);
}

fn configured_screen_timeout_secs() -> Option<u64> {
    use std::sync::Mutex;
    static CACHE: Mutex<Option<(Instant, Option<u64>)>> = Mutex::new(None);
    let now = Instant::now();
    if let Ok(mut guard) = CACHE.lock() {
        if let Some((last, val)) = *guard {
            if now.duration_since(last) < Duration::from_secs(2) {
                return val;
            }
        }
        let val = std::env::var_os("HOME")
            .map(|h| std::path::PathBuf::from(h).join(".config/voltrix/screen-timeout.conf"))
            .and_then(|p| std::fs::read_to_string(p).ok())
            .and_then(|s| s.trim().parse::<u64>().ok())
            .filter(|&mins| mins > 0)
            .map(|mins| mins.saturating_mul(60));
        *guard = Some((now, val));
        return val;
    }
    None
}
pub(crate) static SESSION_SELECTOR_ACTIVE: AtomicBool = AtomicBool::new(false);

pub(crate) fn preferred_visible_output(space: &Space<WindowElement>) -> Option<Output> {
    let mut outputs = space.outputs().cloned().collect::<Vec<_>>();
    outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
    outputs.into_iter().find(|output| !output.user_data().get::<ProjectionHidden>()
        .is_some_and(|flag| flag.0.load(std::sync::atomic::Ordering::Relaxed)))
}

pub(crate) fn projection_mode() -> String {
    if std::env::var("VOLTRIX_DISPLAY_PROJECTION").ok().as_deref() == Some("duplicate") {
        return "duplicate".to_owned();
    }
    config_home_for_child()
        .and_then(|root| fs::read_to_string(root.join("voltrix/display-projection.conf")).ok())
        .map(|value| value.trim().to_owned())
        .filter(|value| matches!(value.as_str(), "extend" | "duplicate" | "first" | "second"))
        .unwrap_or_else(|| "extend".to_owned())
}

fn save_projection_mode(mode: &str) -> std::io::Result<()> {
    let root = config_home_for_child().ok_or_else(|| std::io::Error::other("No user config directory"))?.join("voltrix");
    fs::create_dir_all(&root)?;
    let temporary = root.join("display-projection.conf.tmp");
    fs::write(&temporary, format!("{mode}\n"))?;
    fs::rename(temporary, root.join("display-projection.conf"))
}

pub(crate) fn apply_projection_layout(space: &mut Space<WindowElement>, mode: &str) -> Vec<Output> {
    let mut outputs = space.outputs().cloned().collect::<Vec<_>>();
    outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
    let active_index = if mode == "second" && outputs.len() > 1 { 1 } else { 0 };
    let single = matches!(mode, "first" | "second");
    // Give previously mirrored outputs their own scale back before measuring anything.
    for output in &outputs {
        output.user_data().insert_if_missing_threadsafe(ProjectionMirror::default);
        output.user_data().insert_if_missing_threadsafe(PreMirrorScale::default);
        *output.user_data().get::<ProjectionMirror>().unwrap().0.lock().unwrap() = None;
        if let Some(scale) = output.user_data().get::<PreMirrorScale>().unwrap().0.lock().unwrap().take() {
            let scale = saved_output_scale(&output.name()).unwrap_or(scale);
            output.change_current_state(None, None, Some(client_output_scale(scale)), None);
        }
    }
    let width = |space: &Space<WindowElement>, output: &Output| space.output_geometry(output).map_or(0, |geometry| geometry.size.w);
    let mut x = 0;
    // Switched-off outputs sit just past the active one: never overlapping it, and within X11's coordinate range.
    let mut hidden_x = outputs.get(active_index).map_or(0, |output| width(space, output)) + 64;
    for (index, output) in outputs.iter().enumerate() {
        let hidden = single && index != active_index;
        output.user_data().insert_if_missing(|| ProjectionHidden(AtomicBool::new(false)));
        if let Some(flag) = output.user_data().get::<ProjectionHidden>() {
            flag.0.store(hidden, std::sync::atomic::Ordering::Relaxed);
        }
        let mut position = if mode == "extend" { (x, 0) } else if hidden { (hidden_x, 0) } else { (0, 0) };
        if mode == "duplicate" && index != 0 {
            let source = space.output_geometry(&outputs[0]);
            if let (Some(source), Some(current)) = (source, output.current_mode()) {
                let physical = output.current_transform().transform_size(current.size);
                let (scale, corner) = mirror_fit((source.size.w, source.size.h), (physical.w, physical.h));
                *output.user_data().get::<PreMirrorScale>().unwrap().0.lock().unwrap() = Some(output.current_scale().fractional_scale());
                *output.user_data().get::<ProjectionMirror>().unwrap().0.lock().unwrap() = Some(outputs[0].clone());
                output.change_current_state(None, None, Some(OutputScale::Fractional(scale)), None);
                position = corner;
            }
        }
        output.change_current_state(None, None, None, Some(position.into()));
        space.map_output(output, position);
        if mode == "extend" { x += width(space, output); }
        if hidden { hidden_x += width(space, output); }
    }
    // Map the other outputs after the active one, so "first output" fallbacks find the visible one.
    if mode != "extend" && outputs.len() > 1 {
        for (index, output) in outputs.iter().enumerate() {
            if index == active_index { continue; }
            let Some(position) = space.output_geometry(output).map(|geometry| geometry.loc) else { continue; };
            space.unmap_output(output);
            space.map_output(output, position);
        }
    }
    space.refresh();
    outputs
}

fn save_output_tsv(file_name: &str, name: &str, value: String) -> std::io::Result<()> {
    let root = config_home_for_child().ok_or_else(|| std::io::Error::other("No user config directory"))?.join("voltrix");
    fs::create_dir_all(&root)?;
    let path = root.join(file_name);
    let mut values = match fs::read_to_string(&path) {
        Ok(text) => text.lines().filter_map(|line| line.split_once('\t'))
            .map(|(key, val)| (key.to_owned(), val.to_owned())).collect::<std::collections::BTreeMap<_, _>>(),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => Default::default(),
        Err(error) => return Err(error),
    };
    values.insert(name.to_owned(), value);
    let text = values.into_iter().map(|(key, val)| format!("{key}\t{val}\n")).collect::<String>();
    let temporary = root.join(format!("{file_name}.tmp"));
    fs::write(&temporary, text)?;
    fs::rename(temporary, path)
}

fn save_output_scale(name: &str, scale: f64) -> std::io::Result<()> {
    save_output_tsv("display-scales.tsv", name, scale.to_string())
}

fn save_output_rotation(name: &str, degrees: u16) -> std::io::Result<()> {
    let normalized = if degrees == 360 { 0 } else { degrees };
    save_output_tsv("display-rotations.tsv", name, normalized.to_string())
}

use smithay::{
    backend::{
        input::TabletToolDescriptor,
        renderer::element::{
            RenderElementStates, default_primary_scanout_output_compare, utils::select_dmabuf_feedback,
        },
    },
    delegate_dispatch2,
    desktop::{
        PopupKind, PopupManager, Space,
        space::SpaceElement,
        utils::{
            OutputPresentationFeedback, surface_presentation_feedback_flags_from_states,
            surface_primary_scanout_output, update_surface_primary_scanout_output,
            with_surfaces_surface_tree,
        },
    },
    input::{
        Seat, SeatHandler, SeatState,
        dnd::{DnDGrab, DndGrabHandler, DndTarget, GrabType, Source},
        keyboard::{Keysym, LedState, XkbConfig},
        pointer::{CursorImageStatus, Focus, PointerHandle},
        tablet::TabletSeatHandler,
    },
    output::{Output, Scale as OutputScale},
    reexports::{
        calloop::{Interest, LoopHandle, Mode, PostAction, generic::Generic, timer::{TimeoutAction, Timer}},
        wayland_protocols::xdg::decoration::{
            self as xdg_decoration, zv1::server::zxdg_toplevel_decoration_v1::Mode as DecorationMode,
        },
        wayland_server::{
            Client, Display, DisplayHandle, Resource,
            backend::{ClientData, ClientId, DisconnectReason},
            protocol::wl_surface::WlSurface,
        },
    },
    utils::{Clock, IsAlive, Logical, Monotonic, Point, Rectangle, Serial, Time, Transform},
    wayland::{
        commit_timing::{CommitTimerBarrierStateUserData, CommitTimingManagerState},
        compositor::{CompositorClientState, CompositorHandler, CompositorState, get_parent, with_states},
        cursor_shape::CursorShapeManagerState,
        dmabuf::DmabufFeedback,
        fifo::{FifoBarrierCachedState, FifoManagerState},
        fixes::FixesState,
        fractional_scale::{FractionalScaleHandler, FractionalScaleManagerState, with_fractional_scale},
        image_capture_source::{
            ImageCaptureSource, ImageCaptureSourceHandler, ImageCaptureSourceState,
            OutputCaptureSourceHandler, OutputCaptureSourceState,
        },
        image_copy_capture::{
            BufferConstraints, Frame, ImageCopyCaptureHandler, ImageCopyCaptureState, Session, SessionRef,
        },
        input_method::{InputMethodHandler, InputMethodManagerState, PopupSurface},
        keyboard_shortcuts_inhibit::{
            KeyboardShortcutsInhibitHandler, KeyboardShortcutsInhibitState, KeyboardShortcutsInhibitor,
        },
        output::{OutputHandler, OutputManagerState},
        pointer_constraints::{
            ConstraintRemove, PointerConstraint, PointerConstraintsHandler, PointerConstraintsState,
            with_pointer_constraint,
        },
        pointer_gestures::PointerGesturesState,
        presentation::PresentationState,
        relative_pointer::RelativePointerManagerState,
        seat::WaylandFocus,
        security_context::{
            SecurityContext, SecurityContextHandler, SecurityContextListenerSource, SecurityContextState,
        },
        selection::{
            SelectionHandler,
            data_device::{DataDeviceHandler, DataDeviceState, WaylandDndGrabHandler, set_data_device_focus, set_data_device_selection},
            primary_selection::{PrimarySelectionHandler, PrimarySelectionState, set_primary_focus},
            wlr_data_control::{DataControlHandler, DataControlState},
        },
        shell::{
            wlr_layer::WlrLayerShellState,
            xdg::{
                ToplevelSurface, XdgShellState,
                decoration::{XdgDecorationHandler, XdgDecorationState},
            },
        },
        shm::{ShmHandler, ShmState},
        single_pixel_buffer::SinglePixelBufferState,
        socket::ListeningSocketSource,
        tablet_manager::TabletManagerState,
        text_input::{TextInputActivation, TextInputManagerState},
        viewporter::ViewporterState,
        virtual_keyboard::VirtualKeyboardManagerState,
        xdg_activation::{
            XdgActivationHandler, XdgActivationState, XdgActivationToken, XdgActivationTokenData,
        },
        xdg_foreign::{XdgForeignHandler, XdgForeignState},
    },
};

#[cfg(feature = "xwayland")]
use crate::cursor::Cursor;
use crate::{
    focus::{KeyboardFocusTarget, PointerFocusTarget},
    shell::WindowElement,
};
#[cfg(feature = "xwayland")]
use smithay::{
    utils::Size,
    wayland::selection::{SelectionSource, SelectionTarget},
    wayland::xwayland_keyboard_grab::{XWaylandKeyboardGrabHandler, XWaylandKeyboardGrabState},
    wayland::xwayland_shell,
    xwayland::{X11Wm, XWayland, XWaylandEvent},
};

/// A Desktop replacement in progress: the old shell stays mapped until the new
/// one has drawn, so `vlt resync` never shows an empty frame.
#[derive(Debug)]
struct ShellSwap {
    old_child: Option<Child>,
    old_windows: Vec<crate::shell::WindowElement>,
    started: Instant,
    ready_since: Option<Instant>,
}

#[derive(Debug, Default)]
pub struct ClientState {
    pub compositor_state: CompositorClientState,
    pub security_context: Option<SecurityContext>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
struct WatchedFileStamp {
    modified: Option<SystemTime>,
    length: Option<u64>,
}

#[derive(Debug)]
struct ShellBuildWatch {
    paths: Vec<PathBuf>,
    current: Vec<WatchedFileStamp>,
    pending: Option<(Vec<WatchedFileStamp>, Instant)>,
    last_scan: Instant,
}

impl ShellBuildWatch {
    fn new(command: &Path) -> Self {
        let directory = command.parent().unwrap_or_else(|| Path::new("."));
        let stem = command.file_stem().unwrap_or_default().to_string_lossy();
        let paths = [
            command.to_owned(),
            directory.join(format!("{stem}.dll")),
            directory.join(format!("{stem}.deps.json")),
            directory.join(format!("{stem}.runtimeconfig.json")),
        ]
        .into_iter()
        .collect::<Vec<_>>();
        let current = Self::snapshot(&paths);
        Self { paths, current, pending: None, last_scan: Instant::now() }
    }

    fn snapshot(paths: &[PathBuf]) -> Vec<WatchedFileStamp> {
        paths
            .iter()
            .map(|path| {
                fs::metadata(path)
                    .map(|metadata| WatchedFileStamp {
                        modified: metadata.modified().ok(),
                        length: Some(metadata.len()),
                    })
                    .unwrap_or(WatchedFileStamp { modified: None, length: None })
            })
            .collect()
    }

    fn changed_and_stable(&mut self) -> bool {
        if self.last_scan.elapsed() < Duration::from_millis(300) {
            return false;
        }
        self.last_scan = Instant::now();
        let snapshot = Self::snapshot(&self.paths);
        if snapshot == self.current {
            self.pending = None;
            return false;
        }

        match &self.pending {
            Some((pending, since)) if *pending == snapshot => {
                if since.elapsed() >= Duration::from_millis(900) {
                    self.current = snapshot;
                    self.pending = None;
                    true
                } else {
                    false
                }
            }
            _ => {
                self.pending = Some((snapshot, Instant::now()));
                false
            }
        }
    }

    fn accept_current_files(&mut self) {
        self.current = Self::snapshot(&self.paths);
        self.pending = None;
        self.last_scan = Instant::now();
    }
}
impl ClientData for ClientState {
    /// Notification that a client was initialized
    fn initialized(&self, _client_id: ClientId) {}
    /// Notification that a client is disconnected
    fn disconnected(&self, _client_id: ClientId, _reason: DisconnectReason) {}
}

#[derive(Debug)]
/// A workspace switch in progress: the old workspace's windows zoom out with a radial blur and are hidden at `hide_at`; then the new
/// workspace's windows are mapped and zoom in from a small, blurred size to sharp (no fade anywhere). `hidden` says the first part is done.
struct WorkspaceTransition {
    hide: Vec<(crate::shell::WindowElement, Point<i32, Logical>)>,
    show: Vec<(crate::shell::WindowElement, Point<i32, Logical>)>,
    hide_at: Instant,
    hidden: bool,
}

const LIGHTNING_SWAP_MS: u64 = 52; // swap windows right as the lightning stepped leader hits them

pub struct SwipeGestureState {
    pub fingers: u32,
    pub dx: f64,
    pub dy: f64,
    pub triggered: bool,
}

impl Default for SwipeGestureState {
    fn default() -> Self {
        Self { fingers: 0, dx: 0.0, dy: 0.0, triggered: false }
    }
}

pub struct AnvilState<BackendData: Backend + 'static> {
    pub backend_data: BackendData,
    pub socket_name: Option<String>,
    pub display_handle: DisplayHandle,
    pub running: Arc<AtomicBool>,
    pub handle: LoopHandle<'static, AnvilState<BackendData>>,

    // desktop
    pub space: Space<WindowElement>,
    pub popups: PopupManager,

    // smithay state
    pub compositor_state: CompositorState,
    pub data_device_state: DataDeviceState,
    pub layer_shell_state: WlrLayerShellState,
    pub output_manager_state: OutputManagerState,
    pub primary_selection_state: PrimarySelectionState,
    pub data_control_state: DataControlState,
    pub seat_state: SeatState<AnvilState<BackendData>>,
    pub keyboard_shortcuts_inhibit_state: KeyboardShortcutsInhibitState,
    pub shm_state: ShmState,
    pub viewporter_state: ViewporterState,
    pub xdg_activation_state: XdgActivationState,
    pub xdg_decoration_state: XdgDecorationState,
    pub xdg_shell_state: XdgShellState,
    pub presentation_state: PresentationState,
    pub fractional_scale_manager_state: FractionalScaleManagerState,
    pub xdg_foreign_state: XdgForeignState,
    #[cfg(feature = "xwayland")]
    pub xwayland_shell_state: xwayland_shell::XWaylandShellState,
    pub single_pixel_buffer_state: SinglePixelBufferState,
    pub fifo_manager_state: FifoManagerState,
    pub commit_timing_manager_state: CommitTimingManagerState,
    pub image_capture_source_state: ImageCaptureSourceState,
    pub output_capture_source_state: OutputCaptureSourceState,
    pub image_copy_capture_state: ImageCopyCaptureState,

    pub dnd_icon: Option<DndIcon>,

    // input-related fields
    pub suppressed_keys: Vec<Keysym>,
    pub volume_repeat_key: std::sync::Arc<std::sync::atomic::AtomicU32>,
    pub logo_key_down: bool,
    pub logo_key_used: bool,
    pub alt_tab_active: bool,
    /// Bumped whenever Super goes down or up, so a hold timer started for an earlier press does nothing.
    pub shift_pressed_at: Option<Instant>,
    pub cursor_status: CursorImageStatus,
    pub seat_name: String,
    pub seat: Seat<AnvilState<BackendData>>,
    pub clock: Clock<Monotonic>,
    pub pointer: PointerHandle<AnvilState<BackendData>>,
    pub cursor_position_hint: Option<(WlSurface, Point<f64, Logical>)>,
    pub swipe_gesture: SwipeGestureState,

    #[cfg(feature = "xwayland")]
    pub xwm: Option<X11Wm>,
    #[cfg(feature = "xwayland")]
    pub xdisplay: Option<u32>,

    #[cfg(feature = "debug")]
    pub renderdoc: Option<renderdoc::RenderDoc<renderdoc::V141>>,

    pub show_window_preview: bool,
    pub show_desktop_toggled: bool,
    pub show_desktop_right_button_held: bool,
    pub last_wallpaper_click: Option<(Instant, Point<f64, Logical>)>,
    pub wallpaper_minimize_active: bool,
    pub wallpaper_minimized_frames: HashSet<u64>,
    pub snap_preview: Option<WindowSnapPreview>,
    pub minimized_windows: Vec<(crate::shell::WindowElement, Point<i32, Logical>, Size<i32, Logical>)>,
    /// Workspaces: per-display state when multiple monitors are attached (display 0 mirrored in legacy fields).
    pub workspace_current: usize,
    pub workspace_count: usize,
    pub window_workspace: std::collections::HashMap<u64, usize>,
    pub window_display: std::collections::HashMap<u64, usize>,
    pub workspace_stash: Vec<(crate::shell::WindowElement, Point<i32, Logical>)>,
    workspace_transition: Option<WorkspaceTransition>,
    workspace_state_written: String,
    workspace_state_written_per_display: Vec<String>,
    workspace_lightning_seq: u64,
    /// Mode-System (0 = Programming, 1 = Design, 2 = Gaming): independent per-display when multiple monitors are detected.
    pub mode_current: usize,
    pub mode_workspace_current: [usize; MODE_COUNT],
    pub mode_workspace_count: [usize; MODE_COUNT],
    pub display_states: Vec<DisplayWorkspaceState>,
    pub window_mode: std::collections::HashMap<u64, usize>,
    mode_fullscreen: [Vec<(Output, crate::shell::WindowElement)>; MODE_COUNT],
    mode_state_written: String,
    mode_state_written_per_display: Vec<String>,
    pub shell_process: Option<Child>,
    preserved_desktop: Option<(Child, Vec<(crate::shell::WindowElement, Point<i32, Logical>)>)>,
    desktop_ready_since: Option<Instant>,
    shell_swap: Option<ShellSwap>,
    skip_retire_once: bool,
    wallpaper_animation_started: bool,
    pub lock_process: Option<Child>,
    pub lock_window: Option<crate::shell::WindowElement>,
    lock_retry_at: Instant,
    pub(crate) start_locked_pending: bool,
    pub locked: bool,
    pub vault_locked: bool,
    pub paused: bool,
    pub lock_previous_fullscreen: Vec<(Output, Option<crate::shell::WindowElement>, bool)>,
    lock_socket_path: Option<PathBuf>,
    vaulter_token_path: Option<PathBuf>,
    recovery_status_path: Option<PathBuf>,
    recovery_status_last_write: Instant,
    recovery_status_last_state: String,
    shell_command: Option<PathBuf>,
    pub(crate) session_manager_mode: bool,
    session_selector_command: Option<PathBuf>,
    desktop_shell_command: Option<PathBuf>,
    welcomer_command: Option<PathBuf>,
    session_selector_active: bool,
    welcomer_active: bool,
    lock_command: Option<PathBuf>,
    vaulter_command: Option<PathBuf>,
    pub(crate) frame_asset_dir: Option<PathBuf>,
    last_dock_state: String,
    last_dock_state_publish: Instant,
    last_overlay_regions: String,
    overlay_regions_by_output: HashMap<String, Vec<Rectangle<i32, Logical>>>,
    shell_build_watch: Option<ShellBuildWatch>,
    lock_build_watch: Option<ShellBuildWatch>,
}

#[derive(Debug)]
pub struct DndIcon {
    pub surface: WlSurface,
    pub offset: Point<i32, Logical>,
}

#[derive(Debug, Clone, Copy)]
pub struct WindowSnapPreview {
    pub geometry: Rectangle<i32, Logical>,
    pub slide_from_top: bool,
}

impl<BackendData: Backend> DataDeviceHandler for AnvilState<BackendData> {
    fn data_device_state(&mut self) -> &mut DataDeviceState {
        &mut self.data_device_state
    }
}

impl<BackendData: Backend> WaylandDndGrabHandler for AnvilState<BackendData> {
    fn dnd_requested<S: Source>(
        &mut self,
        source: S,
        icon: Option<WlSurface>,
        seat: Seat<Self>,
        serial: Serial,
        type_: GrabType,
    ) {
        self.dnd_icon = icon.map(|surface| DndIcon {
            surface,
            offset: (0, 0).into(),
        });

        match type_ {
            GrabType::Pointer => {
                let pointer = seat.get_pointer().unwrap();
                let start_data = pointer.grab_start_data().unwrap();
                pointer.set_grab(
                    self,
                    DnDGrab::new_pointer(&self.display_handle, start_data, source, seat),
                    serial,
                    Focus::Keep,
                );
            }
            GrabType::Touch => {
                let touch = seat.get_touch().unwrap();
                let start_data = touch.grab_start_data().unwrap();
                touch.set_grab(
                    self,
                    DnDGrab::new_touch(&self.display_handle, start_data, source, seat),
                    serial,
                );
            }
        }
    }
}

impl<BackendData: Backend> DndGrabHandler for AnvilState<BackendData> {
    fn dropped(
        &mut self,
        _target: Option<DndTarget<'_, Self>>,
        _validated: bool,
        _seat: Seat<Self>,
        _location: Point<f64, Logical>,
    ) {
        self.dnd_icon = None;
    }
}

impl<BackendData: Backend> OutputHandler for AnvilState<BackendData> {}

impl<BackendData: Backend> SelectionHandler for AnvilState<BackendData> {
    type SelectionUserData = Option<Arc<Vec<u8>>>;

    #[cfg(feature = "xwayland")]
    fn new_selection(&mut self, ty: SelectionTarget, source: Option<SelectionSource>, _seat: Seat<Self>) {
        if let Some(xwm) = self.xwm.as_mut() {
            if let Err(err) = xwm.new_selection(ty, source.map(|source| source.mime_types())) {
                warn!(?err, ?ty, "Failed to set Xwayland selection");
            }
        }
    }

    #[cfg(feature = "xwayland")]
    fn send_selection(
        &mut self,
        ty: SelectionTarget,
        mime_type: String,
        fd: OwnedFd,
        _seat: Seat<Self>,
        user_data: &Self::SelectionUserData,
    ) {
        if let Some(bytes) = user_data {
            let bytes = Arc::clone(bytes);
            std::thread::spawn(move || {
                if let Err(error) = fs::File::from(fd).write_all(bytes.as_slice()) {
                    warn!(%error, "Failed to provide screenshot image to clipboard client");
                }
            });
            return;
        }
        if let Some(xwm) = self.xwm.as_mut() {
            if let Err(err) = xwm.send_selection(ty, mime_type, fd) {
                warn!(?err, "Failed to send primary (X11 -> Wayland)");
            }
        }
    }
}

impl<BackendData: Backend> PrimarySelectionHandler for AnvilState<BackendData> {
    fn primary_selection_state(&mut self) -> &mut PrimarySelectionState {
        &mut self.primary_selection_state
    }
}

impl<BackendData: Backend> DataControlHandler for AnvilState<BackendData> {
    fn data_control_state(&mut self) -> &mut DataControlState {
        &mut self.data_control_state
    }
}

impl<BackendData: Backend> ShmHandler for AnvilState<BackendData> {
    fn shm_state(&self) -> &ShmState {
        &self.shm_state
    }
}

impl<BackendData: Backend> SeatHandler for AnvilState<BackendData> {
    type KeyboardFocus = KeyboardFocusTarget;
    type PointerFocus = PointerFocusTarget;
    type TouchFocus = PointerFocusTarget;

    fn seat_state(&mut self) -> &mut SeatState<AnvilState<BackendData>> {
        &mut self.seat_state
    }

    fn focus_changed(&mut self, seat: &Seat<Self>, target: Option<&KeyboardFocusTarget>) {
        let dh = &self.display_handle;

        let wl_surface = target.and_then(WaylandFocus::wl_surface);

        let focus = wl_surface.and_then(|s| dh.get_client(s.id()).ok());
        set_data_device_focus(dh, seat, focus.clone());
        set_primary_focus(dh, seat, focus);
    }
    fn cursor_image(&mut self, _seat: &Seat<Self>, image: CursorImageStatus) {
        self.cursor_status = image;
        // Note: Do NOT call self.pointer.current_location() here — cursor_image() is invoked
        // re-entrantly from PointerHandle::motion() while PointerInternal's Mutex is already held,
        // which would self-deadlock the compositor.
        let outputs: Vec<_> = self.space.outputs().cloned().collect();
        for output in outputs {
            self.backend_data.request_redraw(&output, &self.handle);
        }
    }

    fn led_state_changed(&mut self, _seat: &Seat<Self>, led_state: LedState) {
        self.backend_data.update_led_state(led_state)
    }
}

impl<BackendData: Backend> TabletSeatHandler for AnvilState<BackendData> {
    type ToolFocus = PointerFocusTarget;

    fn tablet_tool_image(&mut self, _tool: &TabletToolDescriptor, image: CursorImageStatus) {
        // TODO: tablet tools should have their own cursors
        self.cursor_status = image;
    }
}

impl<BackendData: Backend> InputMethodHandler for AnvilState<BackendData> {
    fn new_popup(&mut self, surface: PopupSurface) {
        if let Err(err) = self.popups.track_popup(PopupKind::from(surface)) {
            warn!("Failed to track popup: {}", err);
        }
    }

    fn popup_repositioned(&mut self, _: PopupSurface) {}

    fn dismiss_popup(&mut self, surface: PopupSurface) {
        if let Some(parent) = surface.get_parent().map(|parent| parent.surface.clone()) {
            let _ = PopupManager::dismiss_popup(&parent, &PopupKind::from(surface));
        }
    }

    fn parent_geometry(&self, parent: &WlSurface) -> Rectangle<i32, smithay::utils::Logical> {
        self.space
            .elements()
            .find_map(|window| (window.wl_surface().as_deref() == Some(parent)).then(|| window.geometry()))
            .unwrap_or_default()
    }
}

impl<BackendData: Backend> KeyboardShortcutsInhibitHandler for AnvilState<BackendData> {
    fn keyboard_shortcuts_inhibit_state(&mut self) -> &mut KeyboardShortcutsInhibitState {
        &mut self.keyboard_shortcuts_inhibit_state
    }

    fn new_inhibitor(&mut self, inhibitor: KeyboardShortcutsInhibitor) {
        // Just grant the wish for everyone
        inhibitor.activate();
    }
}

impl<BackendData: Backend> PointerConstraintsHandler for AnvilState<BackendData> {
    fn new_constraint(&mut self, surface: &WlSurface, pointer: &PointerHandle<Self>) {
        // XXX region
        let Some(current_focus) = pointer.current_focus() else {
            return;
        };
        if current_focus.wl_surface().as_deref() == Some(surface) {
            with_pointer_constraint(surface, pointer, |constraint| {
                constraint.unwrap().activate();
            });
        }
    }

    fn remove_constraint(
        &mut self,
        _surface: &WlSurface,
        pointer: &PointerHandle<Self>,
        constraint_remove: ConstraintRemove,
    ) {
        // Clear cursor_position_hint to prevent a oneshot PointerLocked constraint
        // from causing this function to be called again during PointerLeave and
        // unexpectedly changing the cursor position.
        let Some((hint_surface, hint_location)) = self.cursor_position_hint.take() else {
            return;
        };

        match constraint_remove {
            ConstraintRemove::Destroyed(pointer_constraint) => match pointer_constraint {
                PointerConstraint::Confined(_confined_pointer) => {}
                PointerConstraint::Locked(locked_pointer) => {
                    let origin = self
                        .space
                        .elements()
                        .find_map(|window| {
                            if window.wl_surface().as_deref() == Some(&hint_surface) {
                                let loc = self.space.element_location(window).unwrap_or_default();
                                let geo = window.geometry();
                                Some((loc - geo.loc).to_f64())
                            } else {
                                None
                            }
                        })
                        .unwrap_or_else(|| pointer.current_location() - hint_location);

                    let surface_location = origin + hint_location;
                    let _ = locked_pointer.region();
                    pointer.set_location(surface_location);
                    pointer.frame(self);
                }
            },
            ConstraintRemove::PointerLeave(_region) => {}
        }
    }

    fn cursor_position_hint(
        &mut self,
        surface: &WlSurface,
        pointer: &PointerHandle<Self>,
        location: Point<f64, Logical>,
    ) {
        if with_pointer_constraint(surface, pointer, |constraint| {
            constraint.is_some_and(|c| c.is_active())
        }) {
            self.cursor_position_hint = Some((surface.clone(), location));
        }
    }
}

impl<BackendData: Backend> TextInputActivation for AnvilState<BackendData> {}

impl<BackendData: Backend> XdgActivationHandler for AnvilState<BackendData> {
    fn activation_state(&mut self) -> &mut XdgActivationState {
        &mut self.xdg_activation_state
    }

    fn token_created(&mut self, _token: XdgActivationToken, data: XdgActivationTokenData) -> bool {
        if let Some((serial, seat)) = data.serial {
            let keyboard = self.seat.get_keyboard().unwrap();
            Seat::from_resource(&seat) == Some(self.seat.clone())
                && keyboard
                    .last_enter()
                    .map(|last_enter| serial.is_no_older_than(&last_enter))
                    .unwrap_or(false)
        } else {
            // Allow tray/DBus single-instance activations (e.g. Telegram, Chromium) that have no input serial.
            true
        }
    }

    fn request_activation(
        &mut self,
        _token: XdgActivationToken,
        token_data: XdgActivationTokenData,
        surface: WlSurface,
    ) {
        if token_data.timestamp.elapsed().as_secs() < 10 {
            // Just grant the wish
            let w = self
                .space
                .elements()
                .find(|window| window.wl_surface().map(|s| *s == surface).unwrap_or(false))
                .cloned();
            if let Some(window) = w {
                if self.is_shell_overlay_window(&window) { return; }
                if let Some(toplevel) = window.0.toplevel() {
                    toplevel.send_configure();
                }
                self.space.raise_element(&window, true);
                self.raise_shell_overlay();
                self.seat.get_keyboard().unwrap().set_focus(
                    self, Some(window.into()), smithay::utils::SERIAL_COUNTER.next_serial(),
                );
            } else if let Some(pos) = self.minimized_windows.iter().position(|(window, _, _)| {
                window.wl_surface().map(|s| *s == surface).unwrap_or(false)
            }) {
                let (window, location, _) = self.minimized_windows.remove(pos);
                self.clear_wallpaper_minimized_frame(window.decoration_state().frame_id);
                self.space.map_element(window.clone(), location, true);
                if let Some(toplevel) = window.0.toplevel() {
                    toplevel.send_configure();
                }
                self.space.raise_element(&window, true);
                self.raise_shell_overlay();
                self.seat.get_keyboard().unwrap().set_focus(
                    self, Some(window.into()), smithay::utils::SERIAL_COUNTER.next_serial(),
                );
            }
        }
    }
}

impl<BackendData: Backend> XdgDecorationHandler for AnvilState<BackendData> {
    fn new_decoration(&mut self, toplevel: ToplevelSurface) {
        use xdg_decoration::zv1::server::zxdg_toplevel_decoration_v1::Mode;
        let is_authentication_surface = self.space.elements()
            .find(|window| window.wl_surface().as_deref() == Some(toplevel.wl_surface()))
            .is_some_and(|window| window.is_lockscreen() || window.is_session_selector()
                || window.window_title().starts_with("Voltrix Session")
                || window.window_title().starts_with("Voltrix Lock Screen")
                || window.window_title().starts_with("Voltrix Welcomer"));
        // Authentication UIs explicitly opt out of client chrome. Negotiate
        // ClientSide for them so the compositor does not ask Avalonia to draw
        // a server title bar while its auth role is still being classified.
        toplevel.with_pending_state(|state| {
            state.decoration_mode = Some(if is_authentication_surface { Mode::ClientSide } else { Mode::ServerSide });
        });
    }
    fn request_mode(&mut self, toplevel: ToplevelSurface, mode: DecorationMode) {
        use xdg_decoration::zv1::server::zxdg_toplevel_decoration_v1::Mode;
        let (is_voltrix_surface, is_authentication_surface) = self.space.elements()
            .find(|window| window.wl_surface().as_deref() == Some(toplevel.wl_surface()))
            .map(|window| {
                let auth = window.is_lockscreen() || window.is_session_selector()
                    || window.window_title().starts_with("Voltrix Session")
                    || window.window_title().starts_with("Voltrix Lock Screen")
                    || window.window_title().starts_with("Voltrix Welcomer");
                (window.role() != crate::shell::WindowRole::Application || auth, auth)
            })
            .unwrap_or((false, false));

        toplevel.with_pending_state(|state| {
            state.decoration_mode = Some(if is_authentication_surface { Mode::ClientSide } else if is_voltrix_surface { Mode::ServerSide } else { match mode {
                DecorationMode::ServerSide => Mode::ServerSide,
                DecorationMode::ClientSide => Mode::ClientSide,
                _ => Mode::ServerSide,
            }});
        });

        if toplevel.is_initial_configure_sent() {
            toplevel.send_pending_configure();
        }
    }
    fn unset_mode(&mut self, toplevel: ToplevelSurface) {
        use xdg_decoration::zv1::server::zxdg_toplevel_decoration_v1::Mode;
        let (is_voltrix_surface, is_authentication_surface) = self.space.elements()
            .find(|window| window.wl_surface().as_deref() == Some(toplevel.wl_surface()))
            .map(|window| {
                let auth = window.is_lockscreen() || window.is_session_selector()
                    || window.window_title().starts_with("Voltrix Session")
                    || window.window_title().starts_with("Voltrix Lock Screen")
                    || window.window_title().starts_with("Voltrix Welcomer");
                (window.role() != crate::shell::WindowRole::Application || auth, auth)
            })
            .unwrap_or((false, false));
        toplevel.with_pending_state(|state| {
            state.decoration_mode = Some(if is_authentication_surface { Mode::ClientSide } else { Mode::ServerSide });
        });

        if is_voltrix_surface && toplevel.is_initial_configure_sent() {
            toplevel.send_pending_configure();
        }
    }
}

impl<BackendData: Backend> FractionalScaleHandler for AnvilState<BackendData> {
    fn new_fractional_scale(
        &mut self,
        surface: smithay::reexports::wayland_server::protocol::wl_surface::WlSurface,
    ) {
        // Here we can set the initial fractional scale
        //
        // First we look if the surface already has a primary scan-out output, if not
        // we test if the surface is a subsurface and try to use the primary scan-out output
        // of the root surface. If the root also has no primary scan-out output we just try
        // to use the first output of the toplevel.
        // If the surface is the root we also try to use the first output of the toplevel.
        //
        // If all the above tests do not lead to a output we just use the first output
        // of the space (which in case of anvil will also be the output a toplevel will
        // initially be placed on)
        #[allow(clippy::redundant_clone)]
        let mut root = surface.clone();
        while let Some(parent) = get_parent(&root) {
            root = parent;
        }

        with_states(&surface, |states| {
            let primary_scanout_output = surface_primary_scanout_output(&surface, states)
                .or_else(|| {
                    if root != surface {
                        with_states(&root, |states| {
                            surface_primary_scanout_output(&root, states).or_else(|| {
                                self.window_for_surface(&root).and_then(|window| {
                                    self.space.outputs_for_element(&window).first().cloned()
                                })
                            })
                        })
                    } else {
                        self.window_for_surface(&root)
                            .and_then(|window| self.space.outputs_for_element(&window).first().cloned())
                    }
                })
                .or_else(|| self.space.outputs().next().cloned());
            if let Some(output) = primary_scanout_output {
                with_fractional_scale(states, |fractional_scale| {
                    fractional_scale.set_preferred_scale(output.current_scale().fractional_scale());
                });
            }
        });
    }
}

impl<BackendData: Backend + 'static> SecurityContextHandler for AnvilState<BackendData> {
    fn context_created(&mut self, source: SecurityContextListenerSource, security_context: SecurityContext) {
        self.handle
            .insert_source(source, move |client_stream, _, data| {
                let client_state = ClientState {
                    security_context: Some(security_context.clone()),
                    ..ClientState::default()
                };
                if let Err(err) = data
                    .display_handle
                    .insert_client(client_stream, Arc::new(client_state))
                {
                    warn!("Error adding wayland client: {}", err);
                };
            })
            .expect("Failed to init wayland socket source");
    }
}

#[cfg(feature = "xwayland")]
impl<BackendData: Backend + 'static> XWaylandKeyboardGrabHandler for AnvilState<BackendData> {
    fn keyboard_focus_for_xsurface(&self, surface: &WlSurface) -> Option<KeyboardFocusTarget> {
        let elem = self
            .space
            .elements()
            .find(|elem| elem.wl_surface().as_deref() == Some(surface))?;
        Some(KeyboardFocusTarget::Window(elem.0.clone()))
    }
}

impl<BackendData: Backend> XdgForeignHandler for AnvilState<BackendData> {
    fn xdg_foreign_state(&mut self) -> &mut XdgForeignState {
        &mut self.xdg_foreign_state
    }
}

impl<BackendData: Backend> ImageCaptureSourceHandler for AnvilState<BackendData> {
    fn source_destroyed(&mut self, _source: ImageCaptureSource) {
        // Anvil doesn't track sources
    }
}

impl<BackendData: Backend> OutputCaptureSourceHandler for AnvilState<BackendData> {
    fn output_capture_source_state(&mut self) -> &mut OutputCaptureSourceState {
        &mut self.output_capture_source_state
    }

    fn output_source_created(&mut self, source: ImageCaptureSource, output: &Output) {
        source.user_data().insert_if_missing(|| output.downgrade());
    }
}

impl<BackendData: Backend> ImageCopyCaptureHandler for AnvilState<BackendData> {
    fn image_copy_capture_state(&mut self) -> &mut ImageCopyCaptureState {
        &mut self.image_copy_capture_state
    }

    fn capture_constraints(&mut self, source: &ImageCaptureSource) -> Option<BufferConstraints> {
        use smithay::output::WeakOutput;
        let weak_output = source.user_data().get::<WeakOutput>()?;
        let output = weak_output.upgrade()?;
        let mode = output.current_mode()?;

        Some(BufferConstraints {
            size: mode
                .size
                .to_logical(1)
                .to_buffer(1, smithay::utils::Transform::Normal),
            shm: vec![
                smithay::reexports::wayland_server::protocol::wl_shm::Format::Argb8888,
                smithay::reexports::wayland_server::protocol::wl_shm::Format::Xrgb8888,
            ],
            #[cfg(any(feature = "udev", feature = "winit", feature = "x11"))]
            dma: None,
        })
    }

    fn new_session(&mut self, _session: Session) {
        // Anvil doesn't track sessions; they clean up on drop
    }

    fn frame(&mut self, _session: &SessionRef, frame: Frame) {
        // Anvil doesn't implement actual capture
        frame.fail(smithay::wayland::image_copy_capture::CaptureFailureReason::Unknown);
    }
}

delegate_dispatch2!(@<BackendData: Backend + 'static> AnvilState<BackendData>);

impl<BackendData: Backend + 'static> AnvilState<BackendData> {
    pub fn init(
        display: Display<AnvilState<BackendData>>,
        handle: LoopHandle<'static, AnvilState<BackendData>>,
        backend_data: BackendData,
        listen_on_socket: bool,
    ) -> AnvilState<BackendData> {
        let dh = display.handle();

        let clock = Clock::new();

        // init wayland clients
        let socket_name = if listen_on_socket {
            let source = ListeningSocketSource::new_auto().unwrap();
            let socket_name = source.socket_name().to_string_lossy().into_owned();
            handle
                .insert_source(source, |client_stream, _, data| {
                    if let Err(err) = data
                        .display_handle
                        .insert_client(client_stream, Arc::new(ClientState::default()))
                    {
                        warn!("Error adding wayland client: {}", err);
                    };
                })
                .expect("Failed to init wayland socket source");
            info!(name = socket_name, "Listening on wayland socket");
            Some(socket_name)
        } else {
            None
        };
        handle
            .insert_source(
                Generic::new(display, Interest::READ, Mode::Level),
                |_, display, data| {
                    profiling::scope!("dispatch_clients");
                    // Safety: we don't drop the display
                    unsafe {
                        display.get_mut().dispatch_clients(data).unwrap();
                    }
                    Ok(PostAction::Continue)
                },
            )
            .expect("Failed to init wayland server source");

        // init globals
        let compositor_state = CompositorState::new::<Self>(&dh);
        let data_device_state = DataDeviceState::new::<Self>(&dh);
        let layer_shell_state = WlrLayerShellState::new::<Self>(&dh);
        let output_manager_state = OutputManagerState::new_with_xdg_output::<Self>(&dh);
        let primary_selection_state = PrimarySelectionState::new::<Self>(&dh);
        let data_control_state =
            DataControlState::new::<Self, _>(&dh, Some(&primary_selection_state), |_| true);
        let mut seat_state = SeatState::new();
        let shm_state = ShmState::new::<Self>(&dh, vec![]);
        let viewporter_state = ViewporterState::new::<Self>(&dh);
        let xdg_activation_state = XdgActivationState::new::<Self>(&dh);
        let xdg_decoration_state = XdgDecorationState::new::<Self>(&dh);
        let xdg_shell_state = XdgShellState::new::<Self>(&dh);
        let presentation_state = PresentationState::new::<Self>(&dh, clock.id() as u32);
        let fractional_scale_manager_state = FractionalScaleManagerState::new::<Self>(&dh);
        let xdg_foreign_state = XdgForeignState::new::<Self>(&dh);
        let single_pixel_buffer_state = SinglePixelBufferState::new::<Self>(&dh);
        let fifo_manager_state = FifoManagerState::new::<Self>(&dh);
        let commit_timing_manager_state = CommitTimingManagerState::new::<Self>(&dh);
        TextInputManagerState::new::<Self>(&dh);
        InputMethodManagerState::new::<Self, _>(&dh, |_client| true);
        VirtualKeyboardManagerState::new::<Self, _>(&dh, |_client| true);
        // Expose global only if backend supports relative motion events
        if BackendData::HAS_RELATIVE_MOTION {
            RelativePointerManagerState::new::<Self>(&dh);
        }
        PointerConstraintsState::new::<Self>(&dh);
        if BackendData::HAS_GESTURES {
            PointerGesturesState::new::<Self>(&dh);
        }
        TabletManagerState::new::<Self>(&dh);
        CursorShapeManagerState::new::<Self>(&dh);
        SecurityContextState::new::<Self, _>(&dh, |client| {
            client
                .get_data::<ClientState>()
                .is_none_or(|client_state| client_state.security_context.is_none())
        });
        FixesState::new::<Self>(&dh);

        // Image capture protocols (screencopy)
        let image_capture_source_state = ImageCaptureSourceState::new();
        let output_capture_source_state = OutputCaptureSourceState::new::<Self>(&dh);
        let image_copy_capture_state = ImageCopyCaptureState::new_with_filter::<Self, _>(&dh, |_client| true);

        // init input
        let seat_name = backend_data.seat_name();
        let mut seat = seat_state.new_wl_seat(&dh, seat_name.clone());

        let pointer = seat.add_pointer();
        seat.add_keyboard(keyboard_config(&keyboard_settings()), 200, 25)
            .or_else(|error| {
                warn!(?error, "Saved keymap is invalid; using the default keyboard layout");
                seat.add_keyboard(XkbConfig::default(), 200, 25)
            })
            .expect("Failed to initialize the keyboard");

        let keyboard_shortcuts_inhibit_state = KeyboardShortcutsInhibitState::new::<Self>(&dh);
        let authenticated_handoff = !BackendData::IS_NESTED && std::env::var("VOLTRIX_SESSION_AUTHENTICATED").as_deref() == Ok("1");
        let shell_command = std::env::var_os(if authenticated_handoff { "VOLTRIX_DESKTOP_SHELL" } else { "VOLTRIX_SHELL" }).map(PathBuf::from);
        // Session Manager is the native direct-login path. A nested preview
        // inherits its parent environment, but must never enter the selector's
        // fail-closed black-screen mode.
        let session_manager_mode = (!BackendData::IS_NESTED
            || std::env::var("VOLTRIX_MANAGED_PREVIEW").as_deref() == Ok("1"))
            && std::env::var("VOLTRIX_SESSION_MANAGER").as_deref() == Ok("1");
        let session_selector_command = std::env::var_os("VOLTRIX_SESSION_SELECTOR").map(PathBuf::from);
        let desktop_shell_command = std::env::var_os("VOLTRIX_DESKTOP_SHELL").map(PathBuf::from);
        let welcomer_command = std::env::var_os("VOLTRIX_WELCOMER").map(PathBuf::from).or_else(|| {
            let installed = PathBuf::from("/usr/lib/voltrix/VoltWlc");
            if installed.exists() { return Some(installed); }
            let shell = desktop_shell_command.as_ref().or(shell_command.as_ref())?;
            let sibling = shell.with_file_name("VoltWlc");
            if sibling.exists() { return Some(sibling); }
            let source_root = shell.ancestors().nth(5)?;
            let development = source_root.join("Welcomer/bin/Release/net8.0/VoltWlc");
            development.exists().then_some(development)
        });
        let session_selector_active = session_manager_mode && !authenticated_handoff && (!BackendData::IS_NESTED
            || std::env::var("VOLTRIX_PREVIEW_SELECTOR").as_deref() == Ok("1"));
        let welcomer_active = !session_selector_active && should_run_welcomer(welcomer_command.as_ref());
        let shell_command = if welcomer_active { welcomer_command.clone() } else { shell_command };
        SESSION_SELECTOR_ACTIVE.store(session_selector_active, std::sync::atomic::Ordering::Relaxed);
        let recovery_status_path = std::env::var_os("XDG_RUNTIME_DIR")
            .map(PathBuf::from)
            .map(|runtime| runtime.join("voltrix-session-state"));
        let lock_command = std::env::var_os("VOLTRIX_LOCKSCREEN").map(PathBuf::from).or_else(|| {
            let shell = shell_command.as_ref()?;
            let installed = shell.with_file_name("VoltLck");
            if installed.exists() { return Some(installed); }
            let source_root = shell.ancestors().nth(5)?;
            let development = source_root.join("Locker/bin/Release/net8.0/VoltLck");
            development.exists().then_some(development)
        });
        let vaulter_command = std::env::var_os("VOLTRIX_VAULTER").map(PathBuf::from).or_else(|| {
            let installed = PathBuf::from("/usr/lib/voltrix/Vaulter");
            if installed.exists() { return Some(installed); }
            let shell = shell_command.as_ref()?;
            let sibling = shell.with_file_name("Vaulter");
            if sibling.exists() { return Some(sibling); }
            let source_root = shell.ancestors().nth(5)?;
            let development = source_root.join("vaulter/bin/Release/net8.0/Vaulter");
            development.exists().then_some(development)
        });
        let lock_socket_path = shell_command.as_ref().and_then(|_| {
            let path = std::env::var_os("VOLTRIX_COMPOSITOR_CONTROL_SOCK")
                .map(PathBuf::from)
                .or_else(|| {
                    let runtime = std::env::var_os("XDG_RUNTIME_DIR")?;
                    Some(PathBuf::from(runtime).join(format!("voltrix-lock-{}.sock", std::process::id())))
                })?;
            let _ = fs::remove_file(&path);
            let listener = UnixListener::bind(&path).ok()?;
            let _ = fs::set_permissions(&path, fs::Permissions::from_mode(0o600));
            listener.set_nonblocking(true).ok()?;
            let source = Generic::new(listener, Interest::READ, Mode::Level);
            handle.insert_source(source, |_, listener, data| {
                while let Ok((mut stream, _)) = listener.accept() {
                    let mut credentials: libc::ucred = unsafe { std::mem::zeroed() };
                    let mut size = std::mem::size_of::<libc::ucred>() as libc::socklen_t;
                    let ok = unsafe { libc::getsockopt(stream.as_raw_fd(), libc::SOL_SOCKET, libc::SO_PEERCRED,
                        &mut credentials as *mut _ as *mut libc::c_void, &mut size) } == 0;
                    if !ok { continue; }
                    let _ = stream.set_read_timeout(Some(Duration::from_millis(100)));
                    let mut command = [0u8; 128];
                    if let Ok(n) = stream.read(&mut command) {
                        let command_text = std::str::from_utf8(&command[..n]).ok();
                        if credentials.uid == unsafe { libc::geteuid() } {
                            if let Some(cmd) = command_text.map(str::trim) {
                                if let Some(rest) = cmd.strip_prefix("serpher-") {
                                    data.handle_serpher_command(rest);
                                    continue;
                                }
                            }
                            if command_text == Some("outputs") {
                                let mut listed = data.space.outputs().collect::<Vec<_>>();
                                listed.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
                                let outputs = listed.into_iter().map(|output| {
                                    format!("{}\t{}\n", output.name(), output.current_scale().fractional_scale())
                                }).collect::<String>();
                                let _ = stream.write_all(format!("{}\n{}", projection_mode(), outputs).as_bytes());
                                continue;
                            }
                            if let Some(mode) = command_text.and_then(|text| text.strip_prefix("project:")) {
                                let outputs = data.space.outputs().count();
                                if matches!(mode, "extend" | "duplicate" | "first" | "second")
                                    && (outputs > 1 || mode == "extend")
                                    && save_projection_mode(mode).is_ok()
                                {
                                    let changed = apply_projection_layout(&mut data.space, mode);
                                    let pointer = data.pointer.current_location();
                                    crate::shell::fixup_positions(&mut data.space, pointer);
                                    for output in &changed {
                                        data.backend_data.reset_buffers(output);
                                        crate::shell::reconfigure_output_windows(&mut data.space, output);
                                    }
                                    let _ = stream.write_all(b"1");
                                } else { let _ = stream.write_all(b"0"); }
                                continue;
                            }
                        }
                        let output_command = command_text.and_then(|text| {
                            ["rotate", "scale", "select"].into_iter().find_map(|kind| {
                                text.strip_prefix(&format!("{kind}:" )).map(|arguments| (kind, arguments))
                            })
                        });
                        if let Some((kind, arguments)) = output_command {
                            if credentials.uid == unsafe { libc::geteuid() } {
                                let mut fields = arguments.splitn(2, ':');
                                let value = fields.next().unwrap_or("");
                                let selector = fields.next().unwrap_or("1");
                                let outputs = data.space.outputs().cloned().collect::<Vec<_>>();
                                let output = selector.parse::<usize>().ok()
                                    .filter(|index| *index > 0)
                                    .and_then(|index| outputs.get(index - 1).cloned())
                                    .or_else(|| outputs.iter().find(|output| output.name() == selector).cloned());
                                let reply = match (kind, output) {
                                    ("select", Some(_)) => b"1".as_slice(),
                                    ("rotate", Some(output)) => {
                                        if let Some((degrees, transform)) = value.parse::<u16>().ok()
                                            .and_then(|degrees| parse_rotation_transform(degrees).map(|t| (degrees, t)))
                                        {
                                            if let Err(error) = save_output_rotation(&output.name(), degrees) {
                                                warn!(%error, "Could not save output rotation");
                                                let _ = stream.write_all(b"0");
                                                continue;
                                            }
                                            output.change_current_state(None, Some(transform), None, None);
                                            data.backend_data.reset_buffers(&output);
                                            crate::shell::reconfigure_output_windows(&mut data.space, &output);
                                            b"1".as_slice()
                                        } else { b"0".as_slice() }
                                    }
                                    ("scale", Some(output)) => {
                                        let scale = value.parse::<f64>().ok().filter(|value| value.is_finite() && (0.25..=4.0).contains(value));
                                        if let Some(scale) = scale {
                                            if let Err(error) = save_output_scale(&output.name(), scale) {
                                                warn!(%error, "Could not save output scale");
                                                let _ = stream.write_all(b"0");
                                                continue;
                                            }
                                            // The exact scale controls logical geometry;
                                            // legacy clients use the ceiling for buffer
                                            // density, not an additional layout multiplier.
                                            output.change_current_state(None, None, Some(client_output_scale(scale)), None);
                                            data.backend_data.reset_buffers(&output);
                                            crate::shell::reconfigure_output_windows(&mut data.space, &output);
                                            b"1".as_slice()
                                        } else { b"0".as_slice() }
                                    }
                                    _ => b"0".as_slice(),
                                };
                                let _ = stream.write_all(reply);
                            }
                            continue;
                        }
                        match &command[..n] {
                            b"lock" if credentials.uid == unsafe { libc::geteuid() } => {
                                data.set_locked(true);
                                let _ = stream.write_all(if data.locked { b"1" } else { b"0" });
                            }
                            b"vault-lock" if credentials.uid == unsafe { libc::geteuid() } => {
                                data.set_vault_locked(true);
                                let _ = stream.write_all(if data.locked && data.vault_locked { b"1" } else { b"0" });
                            }
                            b"sync" | b"resync" if credentials.uid == unsafe { libc::geteuid() } => {
                                // UI layouts and styles are compiled into their processes.
                                // Reload those processes as well as compositor geometry.
                                if &command[..n] == b"resync" {
                                    if data.locked { data.restart_lock_process(); }
                                    else if data.session_selector_active {
                                        if let Some(socket_name) = data.socket_name.clone() { data.start_shell_process(&socket_name); }
                                    } else { data.begin_shell_swap(); }
                                }
                                let outputs = data.space.outputs().cloned().collect::<Vec<_>>();
                                for output in outputs {
                                    data.backend_data.request_redraw(&output, &data.handle);
                                    crate::shell::reconfigure_output_windows(&mut data.space, &output);
                                }
                                let _ = stream.write_all(b"1");
                            }
                            b"developer-enable" if credentials.uid == unsafe { libc::geteuid() } => {
                                let _ = stream.write_all(if crate::set_developer_logging(true) { b"1" } else { b"0" });
                            }
                            b"developer-disable" if credentials.uid == unsafe { libc::geteuid() } => {
                                let _ = stream.write_all(if crate::set_developer_logging(false) { b"1" } else { b"0" });
                            }
                            b"reload-keymap" if credentials.uid == unsafe { libc::geteuid() } => {
                                let fields = keyboard_settings();
                                let success = data.seat.get_keyboard().is_some_and(|keyboard|
                                    keyboard.set_xkb_config(data, keyboard_config(&fields)).is_ok());
                                let _ = stream.write_all(if success { b"1" } else { b"0" });
                            }
                            b"reload-cursor" if credentials.uid == unsafe { libc::geteuid() } => {
                                data.backend_data.reload_cursor();
                                #[cfg(feature = "xwayland")]
                                if let Some(wm) = data.xwm.as_mut() {
                                    let cursor = Cursor::load();
                                    let image = cursor.get_image(1, Duration::ZERO);
                                    let _ = wm.set_cursor(
                                        &image.pixels_rgba,
                                        Size::from((image.width as u16, image.height as u16)),
                                        Point::from((image.xhot as u16, image.yhot as u16)),
                                    );
                                }
                                let outputs: Vec<_> = data.space.outputs().cloned().collect();
                                for output in outputs {
                                    data.backend_data.request_redraw(&output, &data.handle);
                                }
                                let _ = stream.write_all(b"1");
                            }
                            b"reload-input" if credentials.uid == unsafe { libc::geteuid() } => {
                                data.backend_data.reload_input_devices();
                                let _ = stream.write_all(b"1");
                            }
                            b"logout" if credentials.uid == unsafe { libc::geteuid() } => {
                                let _ = stream.write_all(b"1");
                                if data.session_manager_mode {
                                    if data.locked { data.set_locked(false); }
                                    data.show_session_selector();
                                } else {
                                    data.running.store(false, std::sync::atomic::Ordering::SeqCst);
                                }
                            }
                            b"restart-ui" if credentials.uid == unsafe { libc::geteuid() } && data.session_manager_mode => {
                                let _ = stream.write_all(b"1");
                                data.soft_restart();
                            }
                            b"stop-all" if credentials.uid == unsafe { libc::geteuid() } => {
                                let _ = stream.write_all(b"1");
                                crate::RESTART_REQUESTED.store(true, std::sync::atomic::Ordering::SeqCst);
                                data.running.store(false, std::sync::atomic::Ordering::SeqCst);
                            }
                            b"ping" if credentials.uid == unsafe { libc::geteuid() } => {
                                let _ = stream.write_all(if data.backend_data.is_standby() { b"S" } else { b"A" });
                            }
                            b"enter-standby" if credentials.uid == unsafe { libc::geteuid() } => {
                                let ok = Backend::enter_standby(data);
                                let _ = stream.write_all(if ok { b"1" } else { b"0" });
                            }
                            b"activate" | b"resume-standby" if credentials.uid == unsafe { libc::geteuid() } => {
                                let ok = Backend::activate_standby(data);
                                if ok && !data.locked {
                                    let needs_shell = match data.shell_process.as_mut() {
                                        None => true,
                                        Some(child) => matches!(child.try_wait(), Ok(Some(_))),
                                    };
                                    if needs_shell {
                                        if let Some(socket_name) = data.socket_name.clone() {
                                            data.start_shell_process(&socket_name);
                                        }
                                    }
                                }
                                let _ = stream.write_all(if ok { b"1" } else { b"0" });
                            }
                            b"retire" if credentials.uid == unsafe { libc::geteuid() } => {
                                let _ = stream.write_all(b"1");
                                data.running.store(false, std::sync::atomic::Ordering::SeqCst);
                            }
                            b"pause" if credentials.uid == unsafe { libc::geteuid() } => {
                                data.paused = !data.paused;
                                if let Some(directory) = &data.frame_asset_dir {
                                    let _ = fs::write(directory.join("hardware-control"), if data.paused { &b"pause-on"[..] } else { &b"pause-off"[..] });
                                }
                                let _ = stream.write_all(if data.paused { b"P" } else { b"R" });
                            }
                            b"resume" if credentials.uid == unsafe { libc::geteuid() } => {
                                data.paused = false;
                                let _ = stream.write_all(b"R");
                            }
                            b"restart-shell" if credentials.uid == unsafe { libc::geteuid() } => {
                                // Keep the compositor and Wayland socket alive so application
                                // clients remain attached. Restart only the desktop shell.
                                if let Some(socket_name) = data.socket_name.clone() {
                                    data.start_shell_process(&socket_name);
                                    let _ = stream.write_all(b"1");
                                } else {
                                    let _ = stream.write_all(b"0");
                                }
                            }
                            b"start-desktop" if credentials.uid == unsafe { libc::geteuid() } => {
                                let success = data.complete_session_authentication(credentials.pid as i32);
                                if success {
                                    data.play_audio_event("unlock");
                                }
                                let _ = stream.write_all(if success { b"1" } else { b"0" });
                            }
                            b"complete-welcomer" if credentials.uid == unsafe { libc::geteuid() } => {
                                let success = data.complete_welcomer();
                                let _ = stream.write_all(if success { b"1" } else { b"0" });
                            }
                            b"unlock" if data.lock_process.as_ref().is_some_and(|lock| lock.id() == credentials.pid as u32) => {
                                let _ = stream.write_all(b"1");
                                if data.locked {
                                    data.play_audio_event("unlock");
                                }
                                data.set_locked(false);
                            }
                            _ => (),
                        }
                    }
                }
                Ok(PostAction::Continue)
            }).ok()?;
            Some(path)
        });

        #[cfg(feature = "xwayland")]
        let xwayland_shell_state = xwayland_shell::XWaylandShellState::new::<Self>(&dh.clone());

        #[cfg(feature = "xwayland")]
        XWaylandKeyboardGrabState::new::<Self>(&dh.clone());

        let mut state = AnvilState {
            backend_data,
            display_handle: dh,
            socket_name,
            running: Arc::new(AtomicBool::new(true)),
            handle,
            space: Space::default(),
            popups: PopupManager::default(),
            compositor_state,
            data_device_state,
            layer_shell_state,
            output_manager_state,
            primary_selection_state,
            data_control_state,
            seat_state,
            keyboard_shortcuts_inhibit_state,
            shm_state,
            viewporter_state,
            xdg_activation_state,
            xdg_decoration_state,
            xdg_shell_state,
            presentation_state,
            fractional_scale_manager_state,
            xdg_foreign_state,
            single_pixel_buffer_state,
            fifo_manager_state,
            commit_timing_manager_state,
            image_capture_source_state,
            output_capture_source_state,
            image_copy_capture_state,
            dnd_icon: None,
            suppressed_keys: Vec::new(),
            volume_repeat_key: Default::default(),
            logo_key_down: false,
            logo_key_used: false,
            alt_tab_active: false,
            shift_pressed_at: None,
            cursor_status: CursorImageStatus::default_named(),
            seat_name,
            seat,
            pointer,
            cursor_position_hint: None,
            swipe_gesture: SwipeGestureState::default(),
            clock,

            #[cfg(feature = "xwayland")]
            xwayland_shell_state,
            #[cfg(feature = "xwayland")]
            xwm: None,
            #[cfg(feature = "xwayland")]
            xdisplay: None,
            #[cfg(feature = "debug")]
            renderdoc: renderdoc::RenderDoc::new().ok(),
            show_window_preview: false,
            show_desktop_toggled: false,
            show_desktop_right_button_held: false,
            last_wallpaper_click: None,
            wallpaper_minimize_active: false,
            wallpaper_minimized_frames: HashSet::new(),
            snap_preview: None,
            minimized_windows: Vec::new(),
            workspace_current: 0,
            workspace_count: 4,
            window_workspace: std::collections::HashMap::new(),
            window_display: std::collections::HashMap::new(),
            workspace_stash: Vec::new(),
            workspace_transition: None,
            workspace_state_written: String::new(),
            workspace_state_written_per_display: Vec::new(),
            workspace_lightning_seq: 0,
            mode_current: initial_mode_index(),
            mode_workspace_current: [0; MODE_COUNT],
            mode_workspace_count: [4; MODE_COUNT],
            display_states: vec![DisplayWorkspaceState::new(initial_mode_index())],
            window_mode: std::collections::HashMap::new(),
            mode_fullscreen: [Vec::new(), Vec::new(), Vec::new()],
            mode_state_written: String::new(),
            mode_state_written_per_display: Vec::new(),
            shell_process: None,
            preserved_desktop: None,
            desktop_ready_since: None,
            shell_swap: None,
            skip_retire_once: false,
            wallpaper_animation_started: false,
            lock_process: None,
            lock_window: None,
            lock_retry_at: Instant::now(),
            start_locked_pending: std::env::var("VOLTRIX_START_LOCKED").as_deref() == Ok("1"),
            locked: false,
            vault_locked: false,
            paused: false,
            lock_previous_fullscreen: Vec::new(),
            lock_socket_path,
            vaulter_token_path: None,
            recovery_status_path,
            recovery_status_last_write: Instant::now() - Duration::from_secs(2),
            recovery_status_last_state: String::new(),
            session_manager_mode,
            session_selector_command,
            desktop_shell_command,
            welcomer_command,
            session_selector_active,
            welcomer_active,
            shell_build_watch: shell_command.as_deref().map(ShellBuildWatch::new),
            lock_build_watch: lock_command.as_deref().map(ShellBuildWatch::new),
            shell_command,
            lock_command,
            vaulter_command,
            frame_asset_dir: None,
            last_dock_state: String::new(),
            last_dock_state_publish: Instant::now(),
            last_overlay_regions: String::new(),
            overlay_regions_by_output: HashMap::new(),
        };

        state.publish_recovery_status(true);

        // Defer starting the Avalonia shell until the event loop is dispatching.
        // When XWayland is enabled, start it after XWayland reports its display
        // number so the shell and applications it launches inherit DISPLAY.
        #[cfg(not(feature = "xwayland"))]
        if let Some(socket_name) = state.socket_name.as_deref() {
            let socket_name = socket_name.to_owned();
            if state.shell_command.is_some() {
                state.handle.insert_idle(move |state| state.start_shell_process(&socket_name));
            }
        }

        state
    }

    #[cfg(feature = "xwayland")]
    pub fn start_xwayland(&mut self) {
        use std::process::Stdio;

        use smithay::wayland::compositor::CompositorHandler;

        let log_path = std::env::var_os("XDG_RUNTIME_DIR")
            .map(PathBuf::from)
            .unwrap_or_else(std::env::temp_dir)
            .join(format!("voltrix-xwayland-{}.log", std::process::id()));
        let (stdout, stderr) = match OpenOptions::new()
            .create(true)
            .append(true)
            .mode(0o600)
            .open(&log_path)
        {
            Ok(log) => {
                let _ = fs::set_permissions(&log_path, fs::Permissions::from_mode(0o600));
                match log.try_clone() {
                    Ok(stdout) => (Stdio::from(stdout), Stdio::from(log)),
                    Err(err) => {
                        warn!(path = %log_path.display(), error = %err, "Could not duplicate XWayland log handle; capturing stderr only");
                        (Stdio::null(), Stdio::from(log))
                    }
                }
            }
            Err(err) => {
                warn!(path = %log_path.display(), error = %err, "Could not create XWayland diagnostic log");
                (Stdio::null(), Stdio::null())
            }
        };

        let (xwayland, client) = XWayland::spawn(
            &self.display_handle,
            None,
            std::iter::empty::<(String, String)>(),
            std::iter::empty::<String>(),
            true,
            stdout,
            stderr,
            |_| (),
        )
        .expect("failed to start XWayland");

        let display_handle = self.display_handle.clone();
        let ret = self
            .handle
            .insert_source(xwayland, move |event, _, data| match event {
                XWaylandEvent::Ready {
                    x11_socket,
                    display_number,
                } => {
                    let xwayland_scale = std::env::var("VOLTRIX_XWAYLAND_SCALE")
                        .ok()
                        .and_then(|s| s.parse::<f64>().ok())
                        .unwrap_or(1.);
                    data.client_compositor_state(&client)
                        .set_client_scale(xwayland_scale);
                    let mut wm =
                        X11Wm::start_wm(data.handle.clone(), &display_handle, x11_socket, client.clone())
                            .expect("Failed to attach X11 Window Manager");

                    let cursor = Cursor::load();
                    let image = cursor.get_image(1, Duration::ZERO);
                    wm.set_cursor(
                        &image.pixels_rgba,
                        Size::from((image.width as u16, image.height as u16)),
                        Point::from((image.xhot as u16, image.yhot as u16)),
                    )
                    .expect("Failed to set xwayland default cursor");
                    data.xwm = Some(wm);
                    data.xdisplay = Some(display_number);
                    if let Some(socket_name) = data.socket_name.clone() {
                        data.start_shell_process(&socket_name);
                    }
                }
                XWaylandEvent::Error => {
                    let diagnostic = fs::read_to_string(&log_path).unwrap_or_default();
                    let diagnostic = diagnostic
                        .lines()
                        .rev()
                        .take(20)
                        .collect::<Vec<_>>()
                        .into_iter()
                        .rev()
                        .collect::<Vec<_>>()
                        .join("\n");
                    warn!(log = %log_path.display(), output = %diagnostic, "XWayland exited before becoming ready");
                    // Keep the Wayland desktop usable even if XWayland could
                    // not start. X11-only applications will remain unavailable.
                    if data.shell_process.is_none() {
                        if let Some(socket_name) = data.socket_name.clone() {
                            data.start_shell_process(&socket_name);
                        }
                    }
                }
            });
        if let Err(e) = ret {
            tracing::error!("Failed to insert the XWaylandSource into the event loop: {}", e);
        }
    }
}

impl<BackendData: Backend + 'static> AnvilState<BackendData> {
    /// Retire the currently active shell state before launching its replacement.
    /// The selector and Desktop share a compositor socket, but must never be
    /// left mapped together as stacked shell windows.
    fn retire_shell_process(&mut self) {
        if let Some(mut previous) = self.shell_process.take() {
            let _ = previous.kill();
            // Don't block the compositor event loop waiting for the shell to exit.
            // Reap it on a background thread so Lockscreen/Session transitions
            // (Super+L / Super+M) don't freeze if the shell lingers.
            std::thread::spawn(move || { let _ = previous.wait(); });
        }

        let shell_windows = self.space.elements()
            .filter(|window| window.is_shell_surface())
            .cloned()
            .collect::<Vec<_>>();
        for window in shell_windows { self.space.unmap_elem(&window); }
        for output in self.space.outputs() {
            if let Some(fullscreen) = output.user_data().get::<crate::shell::FullscreenSurface>() {
                if fullscreen.is_shell()
                    || fullscreen.get().is_some_and(|window| window.is_session_selector())
                {
                    fullscreen.clear();
                }
            }
        }
    }

    fn start_shell_process(&mut self, socket_name: &str) {
        if self.backend_data.is_standby() {
            return;
        }
        self.finish_shell_swap();
        if std::mem::take(&mut self.skip_retire_once) { /* old shell stays until the swap completes */ }
        else { self.retire_shell_process(); }
        if !self.session_selector_active {
            if let Some(directory) = &self.frame_asset_dir { let _ = fs::remove_file(directory.join("desktop-ready")); }
            self.desktop_ready_since = None;
        }

        let Some(command) = self.shell_command.clone() else {
            return;
        };
        let mut shell = Command::new(&command);
        shell
            .env("WAYLAND_DISPLAY", socket_name)
            .env("XDG_SESSION_TYPE", "wayland")
            .env("XDG_CURRENT_DESKTOP", "Voltrix")
            .env("XDG_SESSION_DESKTOP", "Voltrix")
            .env("DESKTOP_SESSION", "voltrix")
            .env("VOLTRIX_SESSION", "1")
            .env_remove("DISPLAY");
        if let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") {
            shell.env("XDG_RUNTIME_DIR", runtime_dir);
        }
        shell.env_remove("DBUS_STARTER_ADDRESS").env_remove("DBUS_STARTER_BUS_TYPE");
        if let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") {
            let frame_asset_dir = PathBuf::from(runtime_dir)
                .join(format!("voltrix-frame-{}", std::process::id()));
            if fs::create_dir_all(&frame_asset_dir).is_ok() {
                let _ = fs::set_permissions(
                    &frame_asset_dir,
                    fs::Permissions::from_mode(0o700),
                );
                shell.env("VOLTRIX_FRAME_ASSET_DIR", &frame_asset_dir);
                self.frame_asset_dir = Some(frame_asset_dir);
            }
        }
        if let Some(config_home) = config_home_for_child() {
            shell.env("XDG_CONFIG_HOME", config_home);
        }
        let (cursor_theme, cursor_size) = crate::cursor::configured_cursor_env();
        if let Some(theme) = cursor_theme {
            shell.env("XCURSOR_THEME", theme);
        }
        if let Some(size) = cursor_size {
            shell.env("XCURSOR_SIZE", size.to_string());
        }
        if let Some(path) = &self.lock_socket_path {
            shell.env("VOLTRIX_LOCK_SOCKET", path);
        }
        #[cfg(feature = "xwayland")]
        if let Some(display_number) = self.xdisplay {
            shell.env("DISPLAY", format!(":{display_number}"));
            // Voltrix's native apps are launched without DISPLAY (so they stay on Wayland); this lets them restore it for their children.
            shell.env("VOLTRIX_XDISPLAY", format!(":{display_number}"));
        }
        match shell.spawn() {
            Ok(child) => {
                self.shell_process = Some(child);
                info!(shell = %command.display(), "Started Voltrix Avalonia shell");
            }
            Err(err) => warn!(shell = %command.display(), error = %err, "Could not start Voltrix shell"),
        }

        // Live wallpaper players are Wayland clients and die with the session.
        // Restore the configured video after the session socket is available.
        // Init.sh previews run inside another desktop and must not replace its
        // wallpaper player.
        if !self.wallpaper_animation_started && !BackendData::IS_NESTED {
            let helper = Path::new("/usr/local/bin/vlt.hardware");
            if helper.is_file() {
                let mut wallpaper = Command::new(helper);
                wallpaper
                    .arg("wallpaper")
                    .env("WAYLAND_DISPLAY", socket_name)
                    .env("XDG_SESSION_TYPE", "wayland");
                if let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") {
                    wallpaper.env("XDG_RUNTIME_DIR", runtime_dir);
                }
                if let Some(config_home) = config_home_for_child() {
                    wallpaper.env("XDG_CONFIG_HOME", config_home);
                }
                match wallpaper.spawn() {
                    Ok(mut child) => {
                        self.wallpaper_animation_started = true;
                        std::thread::spawn(move || { let _ = child.wait(); });
                    }
                    Err(err) => warn!(error = %err, "Could not restore configured live wallpaper"),
                }
            }
        }
    }

    pub fn set_vault_locked(&mut self, locked: bool) {
        if locked {
            if self.locked { return; }
            if self.vaulter_command.is_none() {
                warn!("Vaulter executable is unavailable");
                return;
            }
            self.vault_locked = true;
            self.set_locked(true);
            if !self.locked {
                self.vault_locked = false;
            }
        } else {
            self.set_locked(false);
        }
    }

    pub fn play_audio_event(&self, event: &str) {
        let installed = Path::new("/usr/local/bin/vlt.audio");
        let helper = if installed.is_file() {
            installed.to_path_buf()
        } else {
            Path::new(env!("CARGO_MANIFEST_DIR")).join("../Manager/vlt.audio")
        };
        if !helper.is_file() { return; }
        let mut command = Command::new(helper);
        command.arg("play").arg(event);
        if let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") {
            command.env("XDG_RUNTIME_DIR", runtime_dir);
        }
        if let Some(config_home) = config_home_for_child() {
            command.env("XDG_CONFIG_HOME", config_home);
        }
        if let Some(bus) = std::env::var_os("DBUS_SESSION_BUS_ADDRESS") {
            command.env("DBUS_SESSION_BUS_ADDRESS", bus);
        }
        if let Ok(mut child) = command.spawn() {
            std::thread::spawn(move || { let _ = child.wait(); });
        }
    }

    pub fn set_locked(&mut self, locked: bool) {
        if self.locked == locked { return; }
        self.finish_shell_swap();
        if locked {
            let startup_lock = self.start_locked_pending;
            let active_command = if self.vault_locked { &self.vaulter_command } else { &self.lock_command };
            if active_command.is_none() && !startup_lock {
                warn!("Lock screen executable is unavailable");
                self.vault_locked = false;
                return;
            }
            if !startup_lock {
                self.play_audio_event("lock");
            }
            self.control_desktop_wallpaper(true);
            self.lock_previous_fullscreen.clear();
            for output in self.space.outputs() {
                output.user_data().insert_if_missing(crate::shell::FullscreenSurface::default);
                let fullscreen = output.user_data().get::<crate::shell::FullscreenSurface>().unwrap();
                self.lock_previous_fullscreen.push((output.clone(), fullscreen.get(), fullscreen.is_shell()));
                self.backend_data.reset_buffers(output);
            }
            // Preserve the live Desktop while authentication exclusively owns
            // rendering and input. Reuse it after unlock instead of restarting.
            if !self.session_selector_active {
                if let Some(child) = self.shell_process.take() {
                    let windows = self.space.elements().filter(|window| window.is_shell_surface())
                        .filter_map(|window| self.space.element_location(window).map(|location| (window.clone(), location)))
                        .collect::<Vec<_>>();
                    for (window, _) in &windows { self.space.unmap_elem(window); }
                    self.preserved_desktop = Some((child, windows));
                }
            }
            self.retire_shell_process();
            self.locked = true;
            self.start_locked_pending = false;
            LOCKED_RENDER.store(true, std::sync::atomic::Ordering::Relaxed);
            self.lock_window = None;
            self.logo_key_down = false;
            self.logo_key_used = false;
            self.alt_tab_active = false;
            self.suppressed_keys.clear();
            self.seat.get_keyboard().unwrap().set_focus(self, None, smithay::utils::SERIAL_COUNTER.next_serial());
            self.start_lock_process();
            self.publish_recovery_status(true);
        } else {
            let outgoing_lock_surfaces = self.space.elements().filter(|window| window.is_lockscreen())
                .filter_map(|window| self.space.element_location(window).map(|location| (window.clone(), location)))
                .collect::<Vec<_>>();
            self.locked = false;
            self.vault_locked = false;
            record_user_activity();
            if let Some(token_path) = self.vaulter_token_path.take() {
                let _ = fs::remove_file(token_path);
            }
            LOCKED_RENDER.store(false, std::sync::atomic::Ordering::Relaxed);
            self.lock_window = None;
            // Authenticated client stays mapped until its desktop-ready fade
            // completes and it closes its own surface.
            if let Some(mut child) = self.lock_process.take() {
                std::thread::spawn(move || { let _ = child.wait(); });
            }
            for (output, previous, was_shell) in self.lock_previous_fullscreen.drain(..) {
                if let Some(fullscreen) = output.user_data().get::<crate::shell::FullscreenSurface>() {
                    match previous {
                        // The old shell process was retired on lock. Its
                        // replacement will register its own fullscreen shell
                        // surface after unlock, so never restore stale shell
                        // surfaces from the pre-lock process.
                        Some(window) if window.alive() && !was_shell => fullscreen.set(window),
                        _ => { fullscreen.clear(); },
                    }
                    self.backend_data.reset_buffers(&output);
                }
            }
            if let Some((child, windows)) = self.preserved_desktop.take() {
                self.shell_process = Some(child);
                for (window, location) in windows { self.space.map_element(window, location, true); }
                self.raise_shell_overlay();
            }
            if self.shell_process.is_none() {
                if let Some(socket_name) = self.socket_name.clone() {
                    self.start_shell_process(&socket_name);
                }
            }
            for (window, location) in outgoing_lock_surfaces { self.space.map_element(window, location, true); }
            self.update_keyboard_focus(self.pointer.current_location(), smithay::utils::SERIAL_COUNTER.next_serial(), true);
            self.publish_recovery_status(true);
        }
    }

    /// Publish a heartbeat for the out-of-compositor recovery gesture. The
    /// watcher uses it to allow recovery for a frozen compositor while
    /// ignoring Super taps in a healthy Desktop.
    pub fn publish_recovery_status(&mut self, force: bool) {
        if self.backend_data.is_standby() { return; }
        let Some(path) = self.recovery_status_path.as_ref() else { return; };
        let state = if self.locked && self.vault_locked {
            "vaultscreen"
        } else if self.locked {
            "lockscreen"
        } else if self.session_manager_mode && self.session_selector_active {
            "session"
        } else if self.session_manager_mode {
            "desktop"
        } else {
            "preview"
        };
        if !force
            && self.recovery_status_last_state == state
            && self.recovery_status_last_write.elapsed() < Duration::from_secs(1)
        {
            return;
        }
        let timestamp = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap_or_default()
            .as_secs();
        let temporary = path.with_extension(format!("tmp-{}", std::process::id()));
        if fs::write(&temporary, format!("{state} {timestamp} {}\n", std::process::id()))
            .and_then(|()| fs::rename(&temporary, path))
            .is_ok()
        {
            self.recovery_status_last_state = state.to_owned();
            self.recovery_status_last_write = Instant::now();
        } else {
            let _ = fs::remove_file(temporary);
        }
    }

    fn control_desktop_wallpaper(&self, pause: bool) {
        let helper = Path::new("/usr/local/bin/vlt.hardware");
        let Some(socket_name) = self.socket_name.as_deref() else { return; };
        if !helper.is_file() { return; }
        let mut command = Command::new(helper);
        command.arg("wallpaper-animation-control").arg("desktop").arg(if pause { "pause" } else { "resume" })
            .env("WAYLAND_DISPLAY", socket_name)
            .env("XDG_SESSION_TYPE", "wayland");
        if let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") {
            command.env("XDG_RUNTIME_DIR", runtime_dir);
        }
        if let Some(config_home) = config_home_for_child() {
            command.env("XDG_CONFIG_HOME", config_home);
        }
        match command.spawn() {
            Ok(mut child) => { std::thread::spawn(move || { let _ = child.wait(); }); }
            Err(err) => warn!(error = %err, "Could not update live wallpaper playback for lock state"),
        }
    }

    fn start_lock_process(&mut self) {
        // Cold starts can enter Lockscreen before the first desktop shell.
        // Give both clients the same readiness directory from the outset.
        if self.frame_asset_dir.is_none() {
            if let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") {
                let directory = PathBuf::from(runtime_dir).join(format!("voltrix-frame-{}", std::process::id()));
                if fs::create_dir_all(&directory).is_ok() {
                    let _ = fs::set_permissions(&directory, fs::Permissions::from_mode(0o700));
                    self.frame_asset_dir = Some(directory);
                }
            }
        }
        self.lock_retry_at = Instant::now() + Duration::from_secs(5);
        if let Some(mut previous) = self.lock_process.take() {
            match previous.try_wait() {
                Ok(Some(_)) => {}
                Ok(None) => {
                    // Never wait for a child on the compositor event loop. If a lock client
                    // is still alive, keep it and let its surface continue protecting input.
                    self.lock_process = Some(previous);
                    return;
                }
                Err(error) => warn!(%error, "Could not check previous lock screen process"),
            }
        }
        let target_command = if self.vault_locked { &self.vaulter_command } else { &self.lock_command };
        let (Some(command), Some(socket_name)) = (target_command, &self.socket_name) else {
            warn!("Lock screen executable or Wayland socket is unavailable; keeping the session locked and retrying");
            return;
        };
        let mut process = Command::new(command);
        process.env("WAYLAND_DISPLAY", socket_name)
            .env("XDG_SESSION_TYPE", "wayland")
            .env("XDG_CURRENT_DESKTOP", "Voltrix")
            .env("VOLTRIX_SESSION", "1")
            .env_remove("DISPLAY");
        if let Some(config_home) = config_home_for_child() {
            process.env("XDG_CONFIG_HOME", config_home);
        }
        let (cursor_theme, cursor_size) = crate::cursor::configured_cursor_env();
        if let Some(theme) = cursor_theme {
            process.env("XCURSOR_THEME", theme);
        }
        if let Some(size) = cursor_size {
            process.env("XCURSOR_SIZE", size.to_string());
        }
        if let Some(directory) = &self.frame_asset_dir { process.env("VOLTRIX_FRAME_ASSET_DIR", directory); }
        if let Some(path) = &self.lock_socket_path { process.env("VOLTRIX_LOCK_SOCKET", path); }
        if self.vault_locked {
            if let Some((token, token_path)) = issue_vaulter_launch_token() {
                if let Some(old) = self.vaulter_token_path.replace(token_path.clone()) {
                    let _ = fs::remove_file(old);
                }
                process.env("VOLTRIX_VAULTER_LAUNCH_TOKEN", token);
                process.env("VOLTRIX_VAULTER_TOKEN_FILE", token_path);
            }
        }
        match process.spawn() {
            Ok(child) => {
                self.lock_process = Some(child);
                info!(lockscreen = %command.display(), vault = self.vault_locked, "Started Voltrix authentication screen");
            }
            Err(err) => {
                warn!(lockscreen = %command.display(), error = %err, "Could not start lock screen; keeping the session locked");
            }
        }
    }

    pub fn check_shell_build(&mut self) {
        self.reconfigure_shell_surfaces();
        if self.session_manager_mode && !self.locked {
            let exited = match self.shell_process.as_mut() {
                Some(child) => child.try_wait().ok().flatten().is_some(),
                None => true,
            };
            if exited {
                warn!(selector = self.session_selector_active, "Session shell exited; restoring the active Voltrix session surface");
                if let Some(socket_name) = self.socket_name.clone() { self.start_shell_process(&socket_name); }
            }
        }
        if let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") {
            let runtime_dir = Path::new(&runtime_dir);
            if runtime_dir.join("voltrix-update-in-progress").exists() {
                return;
            }
            let completed_marker = runtime_dir.join("voltrix-update-complete");
            if completed_marker.exists() {
                if let Some(watch) = self.shell_build_watch.as_mut() { watch.accept_current_files(); }
                if let Some(watch) = self.lock_build_watch.as_mut() { watch.accept_current_files(); }
                let _ = fs::remove_file(completed_marker);
                return;
            }
        }
        let shell_changed = self
            .shell_build_watch
            .as_mut()
            .is_some_and(ShellBuildWatch::changed_and_stable);
        let lock_changed = self
            .lock_build_watch
            .as_mut()
            .is_some_and(ShellBuildWatch::changed_and_stable);
        if shell_changed && !self.locked {
            info!("Detected a rebuilt Voltrix desktop; restarting the shell");
            if let Some(socket_name) = self.socket_name.clone() {
                self.start_shell_process(&socket_name);
            }
        }
        if lock_changed && self.locked {
            info!("Detected a rebuilt Voltrix lockscreen; restarting it");
            self.restart_lock_process();
        }
    }

    /// Relaunch the UI clients and return to Session without restarting the
    /// compositor, so the display, cursor and wallpaper players stay up.
    pub fn soft_restart(&mut self) {
        if let Some((mut child, windows)) = self.preserved_desktop.take() {
            let _ = child.kill();
            std::thread::spawn(move || { let _ = child.wait(); });
            for (window, _) in &windows { self.space.unmap_elem(window); }
        }
        if self.locked { self.set_locked(false); }
        self.retire_shell_process();
        self.session_selector_active = false;
        self.show_session_selector();
    }

    pub fn show_session_selector(&mut self) {
        self.finish_shell_swap();
        if !self.session_manager_mode || self.locked || self.session_selector_active { return; }
        let (Some(command), Some(socket_name)) = (self.session_selector_command.clone(), self.socket_name.clone()) else { return; };
        if let Some(child) = self.shell_process.take() {
            let windows = self.space.elements().filter(|window| window.is_shell_surface())
                .filter_map(|window| self.space.element_location(window).map(|location| (window.clone(), location)))
                .collect::<Vec<_>>();
            for (window, _) in &windows { self.space.unmap_elem(window); }
            self.preserved_desktop = Some((child, windows));
        }
        self.session_selector_active = true;
        SESSION_SELECTOR_ACTIVE.store(true, std::sync::atomic::Ordering::Relaxed);
        self.publish_recovery_status(true);
        self.shell_command = Some(command);
        if let Some(keyboard) = self.seat.get_keyboard() {
            keyboard.set_focus(self, None, smithay::utils::SERIAL_COUNTER.next_serial());
        }
        self.start_shell_process(&socket_name);
        for output in self.space.outputs() { self.backend_data.reset_buffers(output); }
    }

    pub fn complete_session_authentication(&mut self, pid: i32) -> bool {
        // Say exactly why a sign-in is refused: the selector only shows "could not start the desktop session".
        if !self.session_manager_mode {
            tracing::warn!("start-desktop refused: not running as the session manager");
            return false;
        }
        if !self.session_selector_active {
            tracing::warn!(pid, "start-desktop refused: the session selector is no longer active (desktop already started?)");
            return false;
        }
        if !self.shell_process.as_ref().is_some_and(|shell| shell.id() == pid as u32) {
            tracing::warn!(pid, expected = ?self.shell_process.as_ref().map(|shell| shell.id()), "start-desktop refused: the caller is not the running session selector process");
            return false;
        }
        let (Some(command), Some(socket_name)) = (self.desktop_shell_command.clone(), self.socket_name.clone()) else {
            tracing::warn!("start-desktop refused: no desktop shell command configured");
            return false;
        };
        let run_welcomer = self.preserved_desktop.is_none() && should_run_welcomer(self.welcomer_command.as_ref());
        self.welcomer_active = run_welcomer;
        self.shell_command = Some(if run_welcomer {
            self.welcomer_command.clone().unwrap_or(command)
        } else {
            command
        });
        self.session_selector_active = false;
        SESSION_SELECTOR_ACTIVE.store(false, std::sync::atomic::Ordering::Relaxed);
        self.publish_recovery_status(true);
        let outgoing = self.shell_process.take();
        let auth_surfaces = self.space.elements().filter(|window| window.is_session_selector())
            .filter_map(|window| self.space.element_location(window).map(|location| (window.clone(), location)))
            .collect::<Vec<_>>();
        if let Some((child, windows)) = self.preserved_desktop.take() {
            self.retire_shell_process();
            self.shell_process = Some(child);
            for (window, location) in windows { self.space.map_element(window, location, true); }
            self.raise_shell_overlay();
        } else {
            self.start_shell_process(&socket_name);
        }
        for (window, location) in auth_surfaces { self.space.map_element(window, location, true); }
        if let Some(mut child) = outgoing { std::thread::spawn(move || { let _ = child.wait(); }); }
        for output in self.space.outputs() { self.backend_data.reset_buffers(output); }
        true
    }

    pub fn complete_welcomer(&mut self) -> bool {
        if !self.welcomer_active {
            return false;
        }
        let (Some(command), Some(socket_name)) = (self.desktop_shell_command.clone(), self.socket_name.clone()) else {
            return false;
        };
        self.welcomer_active = false;
        self.shell_command = Some(command);
        let outgoing = self.shell_process.take();
        self.start_shell_process(&socket_name);
        if let Some(mut child) = outgoing {
            std::thread::spawn(move || { let _ = child.wait(); });
        }
        for output in self.space.outputs() {
            self.backend_data.reset_buffers(output);
        }
        true
    }

    fn restart_lock_process(&mut self) {
        let windows = self.space.elements().filter(|window| window.is_lockscreen()).cloned().collect::<Vec<_>>();
        for window in windows { self.space.unmap_elem(&window); }
        self.lock_window = None;
        if self.locked {
            for output in self.space.outputs() {
                output.user_data().insert_if_missing(crate::shell::FullscreenSurface::default);
                output.user_data().get::<crate::shell::FullscreenSurface>().unwrap().clear();
                self.backend_data.reset_buffers(output);
            }
        }
        if let Some(mut child) = self.lock_process.take() {
            let _ = child.kill();
            std::thread::spawn(move || { let _ = child.wait(); });
        }
        self.seat.get_keyboard().unwrap().set_focus(self, None, smithay::utils::SERIAL_COUNTER.next_serial());
        self.start_lock_process();
    }

    pub(crate) fn clear_wallpaper_minimized_frame(&mut self, frame_id: u64) {
        self.wallpaper_minimized_frames.remove(&frame_id);
        if self.wallpaper_minimized_frames.is_empty() {
            self.wallpaper_minimize_active = false;
        }
    }

    /// Desktop readiness is decided here, from committed surfaces, rather than by
    /// the Desktop asking for its first animation frame: that happens before the
    /// compositor has even configured its overlay and background windows.
    fn update_desktop_ready(&mut self) {
        let Some(marker) = self.frame_asset_dir.as_ref().map(|dir| dir.join("desktop-ready")) else { return; };
        if self.session_selector_active || self.locked { return; }
        if self.welcomer_active {
            // Diagnostics for "blank after unlocking into the Welcomer": which surfaces exist and what is registered fullscreen.
            static LAST_DIAG: std::sync::Mutex<Option<Instant>> = std::sync::Mutex::new(None);
            let mut last = LAST_DIAG.lock().unwrap();
            if last.is_none_or(|at| at.elapsed() >= Duration::from_secs(2)) {
                *last = Some(Instant::now());
                for window in self.space.elements() {
                    tracing::info!(
                        title = %window.window_title(), role = ?window.role(), alive = window.alive(),
                        bbox = ?window.bbox(), location = ?self.space.element_location(window),
                        "welcomer diagnostics: window"
                    );
                }
                for output in self.space.outputs() {
                    let registered = output.user_data().get::<crate::shell::FullscreenSurface>()
                        .and_then(|fs| fs.get().map(|w| (w.window_title(), fs.is_shell())));
                    tracing::info!(output = %output.name(), ?registered, ready = self.desktop_ready_since.is_some(), "welcomer diagnostics: fullscreen");
                }
            }
        }
        let outputs = self.space.outputs().count();
        let committed = |role: crate::shell::WindowRole| self.space.elements()
            .filter(|window| window.alive() && window.role() == role && window.bbox().size.w > 0 && window.bbox().size.h > 0)
            .count();
        // The first-run Welcomer is the whole screen and has no Overlay or Background surfaces; without this the
        // session selector would sit opaque over it until its 10 second wait for the marker runs out.
        let welcomer_committed = self.welcomer_active && self.space.elements()
            .any(|window| window.alive() && window.is_welcomer() && window.bbox().size.w > 0 && window.bbox().size.h > 0);
        let ready = outputs > 0 && (welcomer_committed
            || (committed(crate::shell::WindowRole::Overlay) >= outputs
                && committed(crate::shell::WindowRole::Background) >= outputs));
        if !ready { self.desktop_ready_since = None; return; }
        let since = *self.desktop_ready_since.get_or_insert_with(Instant::now);
        // Give Avalonia time to draw the first frames of both surfaces.
        if since.elapsed() >= Duration::from_millis(600) && !marker.exists() {
            let _ = fs::write(marker, b"1");
        }
    }

    /// Start a new Desktop next to the running one (resync).
    pub fn begin_shell_swap(&mut self) {
        let Some(socket_name) = self.socket_name.clone() else { return; };
        self.finish_shell_swap();
        if self.shell_process.is_none() { self.start_shell_process(&socket_name); return; }
        let old_windows = self.space.elements().filter(|window| window.is_shell_surface()).cloned().collect::<Vec<_>>();
        let old_child = self.shell_process.take();
        self.skip_retire_once = true;
        self.start_shell_process(&socket_name);
        self.shell_swap = Some(ShellSwap { old_child, old_windows, started: Instant::now(), ready_since: None });
    }

    /// Drop the old Desktop immediately (also used before lock / session changes).
    fn finish_shell_swap(&mut self) {
        let Some(swap) = self.shell_swap.take() else { return; };
        for window in &swap.old_windows { self.space.unmap_elem(window); }
        if let Some(mut child) = swap.old_child {
            let _ = child.kill();
            std::thread::spawn(move || { let _ = child.wait(); });
        }
    }

    fn update_shell_swap(&mut self) {
        let Some(swap) = self.shell_swap.as_ref() else { return; };
        let outputs = self.space.outputs().count();
        let committed = |role: crate::shell::WindowRole| self.space.elements()
            .filter(|window| window.alive() && window.role() == role && !swap.old_windows.contains(window)
                && window.bbox().size.w > 0 && window.bbox().size.h > 0)
            .count();
        let ready = outputs > 0
            && committed(crate::shell::WindowRole::Overlay) >= outputs
            && committed(crate::shell::WindowRole::Background) >= outputs;
        let started = swap.started;
        let ready_since = if ready { Some(swap.ready_since.unwrap_or_else(Instant::now)) } else { None };
        if let Some(swap) = self.shell_swap.as_mut() { swap.ready_since = ready_since; }
        let settled = ready_since.is_some_and(|since| since.elapsed() >= Duration::from_millis(700));
        if settled || started.elapsed() >= Duration::from_secs(10) { self.finish_shell_swap(); }
    }

    fn ordered_outputs_with_geo(&self) -> Vec<(Output, Rectangle<i32, Logical>)> {
        let mut ordered: Vec<(Output, Rectangle<i32, Logical>)> = self
            .space
            .outputs()
            .filter_map(|o| self.space.output_geometry(o).map(|g| (o.clone(), g)))
            .collect();
        // Match `Compositor/src/shell/xdg.rs` shell surface ordering so DisplayIndex 0..N
        // always maps to the exact same monitor regardless of left/right arrangement.
        ordered.sort_by_key(|(o, _)| (!o.name().starts_with("eDP"), o.name()));
        ordered
    }

    fn ensure_display_states(&mut self, output_count: usize) {
        let count = output_count.max(1);
        let default_mode = self.display_states.first().map(|s| s.mode_current).unwrap_or(self.mode_current);
        while self.display_states.len() < count {
            self.display_states.push(DisplayWorkspaceState::new(default_mode));
        }
        while self.workspace_state_written_per_display.len() < count {
            self.workspace_state_written_per_display.push(String::new());
        }
        while self.mode_state_written_per_display.len() < count {
            self.mode_state_written_per_display.push(String::new());
        }
    }

    fn sync_legacy_display0_fields(&mut self) {
        if let Some(d0) = self.display_states.first() {
            self.mode_current = d0.mode_current;
            self.workspace_current = d0.workspace_current;
            self.workspace_count = d0.workspace_count;
            self.mode_workspace_current = d0.mode_workspace_current;
            self.mode_workspace_count = d0.mode_workspace_count;
        }
    }

    fn display_index_for_point(ordered: &[(Output, Rectangle<i32, Logical>)], pt: Point<f64, Logical>) -> usize {
        if ordered.len() <= 1 {
            return 0;
        }
        ordered
            .iter()
            .enumerate()
            .find(|(_, (_, g))| {
                pt.x >= g.loc.x as f64
                    && pt.x < (g.loc.x + g.size.w) as f64
                    && pt.y >= g.loc.y as f64
                    && pt.y < (g.loc.y + g.size.h) as f64
            })
            .map(|(i, _)| i)
            .unwrap_or(0)
    }

    fn display_index_for_window(
        ordered: &[(Output, Rectangle<i32, Logical>)],
        window: &crate::shell::WindowElement,
        location: Point<i32, Logical>,
    ) -> usize {
        if ordered.len() <= 1 {
            return 0;
        }
        let size = window.geometry().size;
        let center = Point::from((
            location.x as f64 + size.w.max(1) as f64 * 0.5,
            location.y as f64 + size.h.max(1) as f64 * 0.5,
        ));
        Self::display_index_for_point(ordered, center)
    }

    fn active_display_index(&self) -> usize {
        let ordered = self.ordered_outputs_with_geo();
        if ordered.len() <= 1 {
            return 0;
        }
        Self::display_index_for_point(&ordered, self.pointer.current_location())
    }

    /// Workspaces & Mode-System. When multiple monitors are attached, each monitor owns an independent
    /// Mode-System and independent Workspaces (`workspace-state-<d>`, `mode-state-<d>`, `workspace-request-<d>`, `mode-request-<d>`).
    fn process_workspaces(&mut self) {
        self.tick_workspace_transition();
        let Some(dir) = self.frame_asset_dir.clone() else { return; };
        self.workspace_stash.retain(|(window, _)| window.alive());

        let ordered = self.ordered_outputs_with_geo();
        let display_count = ordered.len().max(1);
        self.ensure_display_states(display_count);

        // Assign display, workspace, and mode to any newly mapped application windows (and update display when dragged across monitors).
        let mapped: Vec<(u64, usize)> = self
            .space
            .elements()
            .filter(|window| window.role() == crate::shell::WindowRole::Application)
            .map(|window| {
                let id = window.decoration_state().frame_id;
                let loc = self.space.element_location(window).unwrap_or_default();
                let disp = Self::display_index_for_window(&ordered, window, loc);
                (id, disp)
            })
            .collect();
        for (id, disp) in mapped {
            let d = disp.min(display_count - 1);
            self.window_display.insert(id, d);
            let ds = &self.display_states[d];
            self.window_workspace.entry(id).or_insert(ds.workspace_current);
            self.window_mode.entry(id).or_insert(ds.mode_current);
        }

        // 1. Handle per-display mode requests (`mode-request-<d>`) + legacy `mode-request`.
        for d in 0..display_count {
            let req_path = dir.join(format!("mode-request-{d}"));
            if let Ok(request) = fs::read_to_string(&req_path) {
                let _ = fs::remove_file(&req_path);
                let mut parts = request.split_whitespace();
                let command = parts.next().unwrap_or("");
                let number = parts.next().and_then(|n| n.parse::<usize>().ok());
                if command == "switch" {
                    if let Some(target) = number {
                        self.switch_mode_on_display(d, target);
                    }
                }
            }
        }
        let legacy_mode_req = dir.join("mode-request");
        if let Ok(request) = fs::read_to_string(&legacy_mode_req) {
            let _ = fs::remove_file(&legacy_mode_req);
            let mut parts = request.split_whitespace();
            let command = parts.next().unwrap_or("");
            let number = parts.next().and_then(|n| n.parse::<usize>().ok());
            if command == "switch" {
                if let Some(target) = number {
                    let active_d = self.active_display_index().min(display_count - 1);
                    self.switch_mode_on_display(active_d, target);
                }
            }
        }

        // 2. Handle per-display workspace requests (`workspace-request-<d>`) + legacy `workspace-request`.
        let mut handle_ws_req = |state: &mut Self, d: usize, request: &str| {
            let mut parts = request.split_whitespace();
            let command = parts.next().unwrap_or("");
            let number = parts.next().and_then(|n| n.parse::<usize>().ok());
            match (command, number) {
                ("switch", Some(n)) => state.workspace_switch_on_display(d, n),
                ("move", Some(n)) => state.workspace_move_focused_on_display(d, n),
                ("add", _) if state.display_states[d].workspace_count < 9 => {
                    let mode = state.display_states[d].mode_current;
                    state.display_states[d].workspace_count += 1;
                    state.display_states[d].mode_workspace_count[mode] = state.display_states[d].workspace_count;
                    state.sync_legacy_display0_fields();
                }
                ("remove", _) if state.display_states[d].workspace_count > 1 => {
                    let last = state.display_states[d].workspace_count - 1;
                    let active_mode = state.display_states[d].mode_current;
                    let multi = display_count > 1;
                    for (frame_id, ws) in state.window_workspace.iter_mut() {
                        let win_disp = state.window_display.get(frame_id).copied().unwrap_or(0);
                        if multi && win_disp != d { continue; }
                        if state.window_mode.get(frame_id).copied().unwrap_or(active_mode) == active_mode && *ws >= last {
                            *ws = last - 1;
                        }
                    }
                    state.display_states[d].workspace_count -= 1;
                    if state.display_states[d].workspace_current >= state.display_states[d].workspace_count {
                        state.display_states[d].workspace_current = state.display_states[d].workspace_count - 1;
                    }
                    state.display_states[d].mode_workspace_count[active_mode] = state.display_states[d].workspace_count;
                    state.display_states[d].mode_workspace_current[active_mode] = state.display_states[d].workspace_current;
                    state.sync_legacy_display0_fields();
                    state.reconcile_workspaces_on_display(d);
                }
                _ => {}
            }
        };
        for d in 0..display_count {
            let req_path = dir.join(format!("workspace-request-{d}"));
            if let Ok(request) = fs::read_to_string(&req_path) {
                let _ = fs::remove_file(&req_path);
                handle_ws_req(self, d, &request);
            }
        }
        let legacy_ws_req = dir.join("workspace-request");
        if let Ok(request) = fs::read_to_string(&legacy_ws_req) {
            let _ = fs::remove_file(&legacy_ws_req);
            let active_d = self.active_display_index().min(display_count - 1);
            handle_ws_req(self, active_d, &request);
        }

        // 3. Publish per-display workspace-state-<d> and mode-state-<d> (plus legacy workspace-state / mode-state for display 0).
        let live: Vec<crate::shell::WindowElement> = self
            .space
            .elements()
            .filter(|w| w.role() == crate::shell::WindowRole::Application)
            .cloned()
            .chain(self.workspace_stash.iter().map(|(w, _)| w.clone()))
            .chain(self.workspace_transition.iter().flat_map(|t| t.show.iter().map(|(w, _)| w.clone())))
            .collect();

        for d in 0..display_count {
            let ws_count = self.display_states[d].workspace_count;
            let ws_current = self.display_states[d].workspace_current;
            let active_mode = self.display_states[d].mode_current;
            let mut occupied = vec![0usize; ws_count];
            for window in &live {
                let frame_id = window.decoration_state().frame_id;
                if display_count > 1 && self.window_display.get(&frame_id).copied().unwrap_or(0) != d {
                    continue;
                }
                if self.window_mode.get(&frame_id).copied().unwrap_or(active_mode) != active_mode {
                    continue;
                }
                if let Some(ws) = self.window_workspace.get(&frame_id) {
                    if *ws < occupied.len() { occupied[*ws] += 1; }
                }
            }
            let state = format!(
                "{}\t{}\t{}",
                ws_current,
                ws_count,
                occupied.iter().map(|n| n.to_string()).collect::<Vec<_>>().join(",")
            );
            if state != self.workspace_state_written_per_display[d] {
                let path = dir.join(format!("workspace-state-{d}"));
                let tmp = dir.join(format!("workspace-state-{d}.tmp"));
                if fs::write(&tmp, &state).is_ok() && fs::rename(&tmp, &path).is_ok() {
                    self.workspace_state_written_per_display[d] = state.clone();
                }
            }
            if d == 0 && state != self.workspace_state_written {
                let path = dir.join("workspace-state");
                let tmp = dir.join("workspace-state.tmp");
                if fs::write(&tmp, &state).is_ok() && fs::rename(&tmp, &path).is_ok() {
                    self.workspace_state_written = state;
                }
            }
            let mode_state = active_mode.to_string();
            if mode_state != self.mode_state_written_per_display[d] {
                let path = dir.join(format!("mode-state-{d}"));
                let tmp = dir.join(format!("mode-state-{d}.tmp"));
                if fs::write(&tmp, &mode_state).is_ok() && fs::rename(&tmp, &path).is_ok() {
                    self.mode_state_written_per_display[d] = mode_state.clone();
                }
            }
            if d == 0 && mode_state != self.mode_state_written {
                let path = dir.join("mode-state");
                let tmp = dir.join("mode-state.tmp");
                if fs::write(&tmp, &mode_state).is_ok() && fs::rename(&tmp, &path).is_ok() {
                    self.mode_state_written = mode_state;
                }
            }
        }
    }

    pub fn switch_mode(&mut self, target: usize) {
        let d = self.active_display_index();
        self.switch_mode_on_display(d, target);
    }

    /// Atomically swaps mapped windows, workspaces, and fullscreen state on `disp_idx` to another Mode
    /// (independent per monitor when multiple monitors are connected).
    pub fn switch_mode_on_display(&mut self, disp_idx: usize, target: usize) {
        let ordered = self.ordered_outputs_with_geo();
        let display_count = ordered.len().max(1);
        let d = disp_idx.min(display_count - 1);
        self.ensure_display_states(display_count);
        if target >= MODE_COUNT || target == self.display_states[d].mode_current { return; }

        self.finish_workspace_transition();
        let old_mode = self.display_states[d].mode_current;
        let old_ws = self.display_states[d].workspace_current;
        self.display_states[d].mode_workspace_current[old_mode] = old_ws;
        self.display_states[d].mode_workspace_count[old_mode] = self.display_states[d].workspace_count;
        let multi = display_count > 1;
        let target_output = ordered.get(d).map(|(o, _)| o.clone());

        // Save and detach any fullscreen application window belonging to this display's outgoing mode.
        if !multi {
            self.mode_fullscreen[old_mode].clear();
        } else if let Some(ref out) = target_output {
            self.mode_fullscreen[old_mode].retain(|(o, _)| o != out);
        }
        let fs_outputs: Vec<Output> = if multi {
            target_output.clone().into_iter().collect()
        } else {
            ordered.iter().map(|(o, _)| o.clone()).collect()
        };
        for output in &fs_outputs {
            if let Some(fullscreen) = output.user_data().get::<crate::shell::FullscreenSurface>() {
                if !fullscreen.is_shell() {
                    if let Some(window) = fullscreen.get() {
                        if window.alive() && window.role() == crate::shell::WindowRole::Application {
                            self.mode_fullscreen[old_mode].push((output.clone(), window));
                            fullscreen.clear();
                            self.backend_data.reset_buffers(output);
                        }
                    }
                }
            }
        }

        // Immediately stash mapped application windows from this display's outgoing mode.
        let outgoing: Vec<_> = self
            .space
            .elements()
            .filter(|w| w.role() == crate::shell::WindowRole::Application)
            .filter(|w| {
                if !multi { return true; }
                let loc = self.space.element_location(w).unwrap_or_default();
                Self::display_index_for_window(&ordered, w, loc) == d
            })
            .cloned()
            .collect();
        for window in outgoing {
            let frame_id = window.decoration_state().frame_id;
            self.window_display.insert(frame_id, d);
            self.window_mode.entry(frame_id).or_insert(old_mode);
            self.window_workspace.entry(frame_id).or_insert(old_ws);
            let location = self.space.element_location(&window).unwrap_or_default();
            window.decoration_state().animation = None;
            self.space.unmap_elem(&window);
            self.workspace_stash.push((window, location));
        }

        // Switch active mode on display `d` and restore its workspace indices.
        self.display_states[d].mode_current = target;
        self.display_states[d].workspace_current = self.display_states[d].mode_workspace_current[target];
        self.display_states[d].workspace_count = self.display_states[d].mode_workspace_count[target].clamp(1, 9);
        let target_ws = self.display_states[d].workspace_current;
        self.sync_legacy_display0_fields();

        // Unstash and map every application window belonging to (display d, target mode, target workspace).
        let stash = std::mem::take(&mut self.workspace_stash);
        let (show, keep): (Vec<_>, Vec<_>) = stash.into_iter().partition(|(w, _)| {
            let id = w.decoration_state().frame_id;
            let disp_ok = !multi || self.window_display.get(&id).copied().unwrap_or(0) == d;
            disp_ok
                && self.window_mode.get(&id).copied() == Some(target)
                && self.window_workspace.get(&id).copied().unwrap_or(0) == target_ws
        });
        self.workspace_stash = keep;
        self.map_workspace_windows(show, false);

        // Restore any saved fullscreen app window for the incoming mode on this display.
        let saved_fs = std::mem::take(&mut self.mode_fullscreen[target]);
        let (restore_fs, keep_fs): (Vec<_>, Vec<_>) = saved_fs
            .into_iter()
            .partition(|(o, _)| !multi || target_output.as_ref().is_some_and(|t| t == o));
        self.mode_fullscreen[target] = keep_fs;
        for (output, window) in restore_fs {
            if !window.alive() { continue; }
            if let Some(fullscreen) = output.user_data().get::<crate::shell::FullscreenSurface>() {
                fullscreen.set(window);
                self.backend_data.reset_buffers(&output);
            }
        }

        crate::shell::refresh_maximized_spacing(&mut self.space);
        self.workspace_state_written.clear();
        if let Some(slot) = self.workspace_state_written_per_display.get_mut(d) { slot.clear(); }
        if let Some(slot) = self.mode_state_written_per_display.get_mut(d) { slot.clear(); }
        self.last_dock_state.clear();
        for output in fs_outputs {
            self.backend_data.request_redraw(&output, &self.handle);
        }
    }

    /// What this build can do, for the shell to check before it relies on it.
    fn publish_capabilities(&self) {
        if let Some(capabilities) = self.frame_asset_dir.as_ref().map(|dir| dir.join("capabilities")) {
            if !capabilities.exists() { let _ = fs::write(capabilities, "mode-blackhole\nmode-slicer\nmode-pixelscan\n"); }
        }
    }

    pub fn workspace_switch(&mut self, target: usize) {
        let d = self.active_display_index();
        self.workspace_switch_on_display(d, target);
    }

    pub fn workspace_switch_on_display(&mut self, disp_idx: usize, target: usize) {
        let ordered = self.ordered_outputs_with_geo();
        let display_count = ordered.len().max(1);
        let d = disp_idx.min(display_count - 1);
        self.ensure_display_states(display_count);
        if target >= self.display_states[d].workspace_count || target == self.display_states[d].workspace_current {
            return;
        }
        let mode = self.display_states[d].mode_current;
        self.display_states[d].workspace_current = target;
        self.display_states[d].mode_workspace_current[mode] = target;
        self.sync_legacy_display0_fields();
        self.reconcile_workspaces_on_display(d);
    }

    pub fn workspace_step(&mut self, delta: i32) {
        let d = self.active_display_index();
        let ordered = self.ordered_outputs_with_geo();
        let display_count = ordered.len().max(1);
        let d = d.min(display_count - 1);
        self.ensure_display_states(display_count);
        let count = self.display_states[d].workspace_count as i32;
        let target = (self.display_states[d].workspace_current as i32 + delta).rem_euclid(count) as usize;
        self.workspace_switch_on_display(d, target);
    }

    /// Sends the focused application window to another workspace on its display.
    pub fn workspace_move_focused(&mut self, target: usize) {
        let d = self.active_display_index();
        self.workspace_move_focused_on_display(d, target);
    }

    pub fn workspace_move_focused_on_display(&mut self, disp_idx: usize, target: usize) {
        let ordered = self.ordered_outputs_with_geo();
        let display_count = ordered.len().max(1);
        let d = disp_idx.min(display_count - 1);
        self.ensure_display_states(display_count);
        if target >= self.display_states[d].workspace_count || target == self.display_states[d].workspace_current {
            return;
        }
        let Some(id) = self.space.elements()
            .find(|w| w.role() == crate::shell::WindowRole::Application && w.decoration_state().is_active)
            .map(|w| w.decoration_state().frame_id) else { return; };
        let win_disp = self.window_display.get(&id).copied().unwrap_or(d).min(display_count - 1);
        self.window_workspace.insert(id, target);
        self.reconcile_workspaces_on_display(win_disp);
    }

    /// Makes the shown workspace on `disp_idx` match `display_states[disp_idx].workspace_current`.
    fn reconcile_workspaces_on_display(&mut self, disp_idx: usize) {
        self.finish_workspace_transition();
        let ordered_outputs = self.ordered_outputs_with_geo();
        let display_count = ordered_outputs.len().max(1);
        let d = disp_idx.min(display_count - 1);
        self.ensure_display_states(display_count);
        let multi = display_count > 1;
        let current = self.display_states[d].workspace_current;
        let active_mode = self.display_states[d].mode_current;
        let hide: Vec<_> = self.space.elements()
            .filter(|w| w.role() == crate::shell::WindowRole::Application)
            .filter(|w| {
                if multi {
                    let loc = self.space.element_location(w).unwrap_or_default();
                    if Self::display_index_for_window(&ordered_outputs, w, loc) != d {
                        return false;
                    }
                }
                let id = w.decoration_state().frame_id;
                self.window_mode.get(&id).copied().unwrap_or(active_mode) != active_mode
                    || self.window_workspace.get(&id).copied().unwrap_or(current) != current
            })
            .cloned().collect();
        let stash = std::mem::take(&mut self.workspace_stash);
        let (show, keep): (Vec<_>, Vec<_>) = stash.into_iter().partition(|(w, _)| {
            let id = w.decoration_state().frame_id;
            let disp_ok = !multi || self.window_display.get(&id).copied().unwrap_or(0) == d;
            disp_ok
                && self.window_mode.get(&id).copied().unwrap_or(active_mode) == active_mode
                && self.window_workspace.get(&id).copied() == Some(current)
        });
        self.workspace_stash = keep;

        let mut lightning_targets: Vec<(usize, i32, i32, i32, i32)> = Vec::new();
        let mut push_target = |bbox: Rectangle<i32, Logical>| {
            if bbox.size.w <= 0 || bbox.size.h <= 0 || ordered_outputs.is_empty() { return; }
            let cx = bbox.loc.x as f64 + bbox.size.w as f64 * 0.5;
            let cy = bbox.loc.y as f64 + bbox.size.h as f64 * 0.5;
            let (disp_idx, geo) = ordered_outputs.iter().enumerate()
                .find(|(_, (_, g))| {
                    cx >= g.loc.x as f64 && cx < (g.loc.x + g.size.w) as f64
                        && cy >= g.loc.y as f64 && cy < (g.loc.y + g.size.h) as f64
                })
                .map(|(i, (_, g))| (i, *g))
                .unwrap_or((0, ordered_outputs[0].1));
            if multi && disp_idx != d { return; }
            lightning_targets.push((disp_idx, bbox.loc.x - geo.loc.x, bbox.loc.y - geo.loc.y, bbox.size.w, bbox.size.h));
        };

        let mut leaving = Vec::new();
        for window in hide {
            let location = self.space.element_location(&window).unwrap_or_default();
            leaving.push((window, location));
        }
        // Only strike when switching to a Next Workspace that has active application windows.
        for (window, location) in &show {
            if !window.alive() { continue; }
            let size = window.geometry().size;
            let bbox = Rectangle::new(*location, size);
            push_target(bbox);
        }

        let has_windows = !lightning_targets.is_empty();
        if has_windows {
            if let Some(dir) = self.frame_asset_dir.as_ref() {
                self.workspace_lightning_seq = self.workspace_lightning_seq.wrapping_add(1);
                let mut payload = format!("{}\t{}\n", self.workspace_lightning_seq, current);
                for (disp_idx, x, y, w, h) in &lightning_targets {
                    payload.push_str(&format!("{disp_idx}\t{x}\t{y}\t{w}\t{h}\n"));
                }
                let path = dir.join(format!("workspace-lightning-{d}"));
                let tmp = dir.join(format!("workspace-lightning-{d}.tmp"));
                if fs::write(&tmp, &payload).is_ok() {
                    let _ = fs::rename(&tmp, &path);
                }
                if !multi {
                    let legacy_path = dir.join("workspace-lightning");
                    let legacy_tmp = dir.join("workspace-lightning.tmp");
                    if fs::write(&legacy_tmp, &payload).is_ok() {
                        let _ = fs::rename(&legacy_tmp, &legacy_path);
                    }
                }
            }
            if multi {
                if let Some((output, _)) = ordered_outputs.get(d) {
                    self.backend_data.request_redraw(output, &self.handle);
                }
            } else {
                for (output, _) in &ordered_outputs {
                    self.backend_data.request_redraw(output, &self.handle);
                }
            }
        }

        let delay = if has_windows { Duration::from_millis(LIGHTNING_SWAP_MS) } else { Duration::ZERO };
        self.workspace_transition = Some(WorkspaceTransition { hide: leaving, show, hide_at: Instant::now() + delay, hidden: false });
        self.tick_workspace_transition();
        self.raise_shell_overlay();
    }

    /// Runs the parts of a workspace switch whose time has come (called on every frame).
    fn tick_workspace_transition(&mut self) {
        let Some(mut transition) = self.workspace_transition.take() else { return; };
        let now = Instant::now();
        if !transition.hidden && now >= transition.hide_at {
            for (window, location) in std::mem::take(&mut transition.hide) {
                window.decoration_state().animation = None;
                self.space.unmap_elem(&window);
                self.workspace_stash.push((window, location));
            }
            transition.hidden = true;
        }
        if transition.hidden {
            self.map_workspace_windows(std::mem::take(&mut transition.show), false);
            return;                                    // the switch is complete: leave the transition cleared
        }
        self.workspace_transition = Some(transition);
    }

    /// Completes a switch that is still running (hides the old windows, shows the new ones without animation).
    fn finish_workspace_transition(&mut self) {
        let Some(transition) = self.workspace_transition.take() else { return; };
        if !transition.hidden {
            for (window, location) in transition.hide {
                window.decoration_state().animation = None;
                self.space.unmap_elem(&window);
                self.workspace_stash.push((window, location));
            }
        }
        self.map_workspace_windows(transition.show, false);
    }

    fn map_workspace_windows(&mut self, windows: Vec<(crate::shell::WindowElement, Point<i32, Logical>)>, _animate: bool) {
        for (window, location) in windows {
            if !window.alive() { continue; }               // closed while the switch was running
            window.decoration_state().animation = None;
            self.space.map_element(window.clone(), location, false);
        }
        self.raise_shell_overlay();
        let top = self.space.elements().filter(|w| w.role() == crate::shell::WindowRole::Application).last().cloned();
        self.seat.get_keyboard().unwrap().set_focus(self, top.map(Into::into), smithay::utils::SERIAL_COUNTER.next_serial());
    }

    pub fn toggle_window_fullscreen(&mut self, window: &crate::shell::WindowElement) {
        let fullscreen = window.decoration_state().fullscreen_restore_geometry.is_some();
        match window.0.underlying_surface() {
            smithay::desktop::WindowSurface::Wayland(surface) => {
                if fullscreen {
                    <Self as smithay::wayland::shell::xdg::XdgShellHandler>::unfullscreen_request(self, surface.clone());
                } else {
                    <Self as smithay::wayland::shell::xdg::XdgShellHandler>::fullscreen_request(self, surface.clone(), None);
                }
            }
            #[cfg(feature = "xwayland")]
            smithay::desktop::WindowSurface::X11(surface) => self.set_fullscreen_x11(&surface, !surface.is_fullscreen()),
        }
    }

    /// Writes a per-display `window-menu-request-<display_index>` file so VoltDsk opens the
    /// App Window Titlebar Context Menu right at the pointer location.
    pub fn open_window_titlebar_menu(
        &mut self,
        window: &crate::shell::WindowElement,
        global_loc: Point<f64, Logical>,
    ) {
        if window.role() != crate::shell::WindowRole::Application || self.locked {
            return;
        }
        let Some(directory) = self.frame_asset_dir.clone() else { return; };
        let mut outputs: Vec<Output> = self.space.outputs().cloned().collect();
        // Same order as VoltDsk's DisplayIndex; the space's own order changes with the projection mode.
        outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
        let (display_index, output_loc) = outputs
            .iter()
            .enumerate()
            .find_map(|(idx, output)| {
                let geo = self.space.output_geometry(output)?;
                geo.contains(global_loc.to_i32_round()).then_some((idx, geo.loc))
            })
            .or_else(|| {
                outputs.first().and_then(|output| {
                    self.space.output_geometry(output).map(|geo| (0, geo.loc))
                })
            })
            .unwrap_or((0, Point::default()));
        let local_x = (global_loc.x - output_loc.x as f64).round() as i32;
        let local_y = (global_loc.y - output_loc.y as f64).round() as i32;

        let (frame_id, is_maximized, is_fullscreen, is_pinned) = {
            let dec = window.decoration_state();
            let fs_wayland = dec.fullscreen_restore_geometry.is_some();
            #[cfg(feature = "xwayland")]
            let fs_x11 = matches!(window.0.underlying_surface(), smithay::desktop::WindowSurface::X11(s) if s.is_fullscreen());
            #[cfg(not(feature = "xwayland"))]
            let fs_x11 = false;
            (dec.frame_id, dec.is_maximized, fs_wayland || fs_x11, dec.pinned_top)
        };
        let mode_for_display = self
            .display_states
            .get(display_index)
            .map(|s| s.mode_current)
            .unwrap_or(self.mode_current);
        let (app_id, title) = window.window_app_metadata();
        let clean = |s: &str| s.replace(['\t', '\r', '\n'], " ");
        let payload = format!(
            "{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\n",
            frame_id,
            local_x,
            local_y,
            if is_maximized { 1 } else { 0 },
            if is_fullscreen { 1 } else { 0 },
            mode_for_display,
            clean(&app_id),
            clean(&title),
            if is_pinned { 1 } else { 0 },
        );
        let path = directory.join(format!("window-menu-request-{display_index}"));
        let tmp = directory.join(format!("window-menu-request-{display_index}.tmp"));
        if fs::write(&tmp, payload).is_ok() {
            let _ = fs::rename(tmp, path);
        }
        // Shift keyboard focus to the shell overlay on this display so pressing Escape dismisses the menu immediately.
        let target_output = outputs.get(display_index).cloned();
        let shell = target_output.as_ref().and_then(|output| {
            self.space
                .elements()
                .find(|w| w.is_shell_overlay() && w.shell_output().as_ref() == Some(output))
                .cloned()
        });
        if let (Some(shell), Some(keyboard)) = (shell, self.seat.get_keyboard()) {
            keyboard.set_focus(self, Some(shell.into()), smithay::utils::SERIAL_COUNTER.next_serial());
        }
        // Focus the shell overlay on this display so pressing Escape dismisses the context menu.
        if let Some(target_output) = outputs.get(display_index) {
            let shell = self.space.elements()
                .find(|w| w.is_shell_overlay() && w.shell_output().as_ref() == Some(target_output))
                .cloned();
            if let (Some(shell), Some(keyboard)) = (shell, self.seat.get_keyboard()) {
                keyboard.set_focus(self, Some(shell.into()), smithay::utils::SERIAL_COUNTER.next_serial());
            }
        }
    }

    /// Moves a specific application window (`frame_id`) to another Mode-System (0..MODE_COUNT).
    pub fn move_window_to_mode(&mut self, frame_id: u64, target_mode: usize) {
        let disp = self.window_display.get(&frame_id).copied().unwrap_or(0);
        let cur_mode = self
            .display_states
            .get(disp)
            .map(|s| s.mode_current)
            .unwrap_or(self.mode_current);
        if target_mode >= MODE_COUNT || target_mode == cur_mode {
            return;
        }
        let target_ws = self
            .display_states
            .get(disp)
            .map(|s| s.mode_workspace_current[target_mode])
            .unwrap_or(self.mode_workspace_current[target_mode]);
        let mut moved = false;

        // 1. Check if fullscreen on any output.
        let outputs: Vec<Output> = self.space.outputs().cloned().collect();
        for output in &outputs {
            if let Some(fullscreen) = output.user_data().get::<crate::shell::FullscreenSurface>() {
                if !fullscreen.is_shell() {
                    if let Some(window) = fullscreen.get() {
                        if window.decoration_state().frame_id == frame_id {
                            fullscreen.clear();
                            self.backend_data.reset_buffers(output);
                            self.mode_fullscreen[target_mode].push((output.clone(), window));
                            self.window_mode.insert(frame_id, target_mode);
                            self.window_workspace.insert(frame_id, target_ws);
                            moved = true;
                        }
                    }
                }
            }
        }

        // 2. Check if mapped in `self.space`.
        let mapped_window = self
            .space
            .elements()
            .find(|w| w.role() == crate::shell::WindowRole::Application && w.decoration_state().frame_id == frame_id)
            .cloned();
        if let Some(window) = mapped_window {
            let location = self.space.element_location(&window).unwrap_or_default();
            window.decoration_state().animation = None;
            self.space.unmap_elem(&window);
            self.workspace_stash.push((window, location));
            self.window_mode.insert(frame_id, target_mode);
            self.window_workspace.insert(frame_id, target_ws);
            moved = true;
        }

        // 3. Check if minimized in `self.minimized_windows`.
        if let Some(pos) = self
            .minimized_windows
            .iter()
            .position(|(w, _, _)| w.decoration_state().frame_id == frame_id)
        {
            let (window, location, _) = self.minimized_windows.remove(pos);
            self.clear_wallpaper_minimized_frame(frame_id);
            self.workspace_stash.push((window, location));
            self.window_mode.insert(frame_id, target_mode);
            self.window_workspace.insert(frame_id, target_ws);
            moved = true;
        }

        if moved {
            let next_top = self
                .space
                .elements()
                .filter(|w| w.role() == crate::shell::WindowRole::Application)
                .last()
                .cloned();
            if let Some(keyboard) = self.seat.get_keyboard() {
                keyboard.set_focus(self, next_top.map(Into::into), smithay::utils::SERIAL_COUNTER.next_serial());
            }
            crate::shell::refresh_maximized_spacing(&mut self.space);
            self.workspace_state_written.clear();
            self.last_dock_state.clear();
            for output in outputs {
                self.backend_data.request_redraw(&output, &self.handle);
            }
        }
    }

    fn process_dock_action(&mut self) {
        // Discard a dead minimized client before resolving a restore/toggle
        // request, so a stale frame id cannot remap a closed surface.
        self.minimized_windows.retain(|(window, _, _)| window.alive());
        let Some(path) = self.frame_asset_dir.as_ref().map(|dir| dir.join("dock-action")) else { return; };
        let Ok(action) = fs::read_to_string(&path) else { return; };
        let _ = fs::remove_file(&path);
        for line in action.lines() {
            let line = line.trim();
            if line.is_empty() { continue; }
            self.apply_dock_action_line(line);
        }
    }

    fn apply_dock_action_line(&mut self, line: &str) {
        if line == "window-menu" {
            let location = self.pointer.current_location();
            let target = self
                .window_under(location)
                .filter(|(window, _)| {
                    window.role() == crate::shell::WindowRole::Application
                        && !window.is_shell_surface()
                        && !window.is_popup()
                })
                .map(|(window, _)| window.clone());
            if let Some(window) = target {
                self.open_window_titlebar_menu(&window, location);
            }
            return;
        }
        let mut fields = line.split('\t');
        let (Some(command), Some(frame_id)) = (fields.next(), fields.next()) else { return; };
        let Ok(frame_id) = frame_id.parse::<u64>() else { return; };
        let extra = fields.next();

        let command = if command == "toggle" {
            if self.minimized_windows.iter().any(|(window, _, _)| window.decoration_state().frame_id == frame_id) {
                "restore"
            } else if let Some(window) = self.space.elements().find(|window| window.decoration_state().frame_id == frame_id) {
                // A pinned window always sits last, so compare only within the target's own layer.
                let pinned = window.decoration_state().pinned_top;
                let is_topmost_app = self.space.elements()
                    .filter(|candidate| candidate.role() == crate::shell::WindowRole::Application
                        && candidate.decoration_state().pinned_top == pinned)
                    .last()
                    .is_some_and(|top| top.decoration_state().frame_id == frame_id);
                let mut state = window.decoration_state();
                if state.animation.is_some_and(|animation| animation.unmap_on_finish) {
                    state.animation = None;
                    "activate"
                } else if state.is_active && is_topmost_app { "minimize" } else { "activate" }
            } else { return; }
        } else { command };
        // An icon click: remember where, for this window's next shrink and grow.
        if matches!(command, "restore" | "activate" | "minimize") {
            if let Some(icon) = self.pointed_icon() {
                let window = self.space.elements().chain(self.minimized_windows.iter().map(|(window, _, _)| window))
                    .find(|window| window.decoration_state().frame_id == frame_id);
                if let Some(window) = window {
                    let mut decoration = window.decoration_state();
                    decoration.icon_target = Some(icon);
                    if decoration.minimized_target.is_some() { decoration.minimized_target = Some(icon); }
                }
            }
        }
        if command == "restore" {
            let Some(index) = self.minimized_windows.iter().position(|(window, _, _)| {
                window.decoration_state().frame_id == frame_id
            }) else { return; };
            let (window, location, size) = self.minimized_windows.remove(index);
            self.clear_wallpaper_minimized_frame(frame_id);
            let target = Rectangle::new(location, size);
            let from = window.decoration_state().minimized_target.take().unwrap_or(target);
            self.space.map_element(window.clone(), location, true);
            window.start_black_hole_out(from, target, crate::shell::ssd::GROW_DURATION, 0.0);
            self.space.raise_element(&window, true);
            self.raise_shell_overlay();
            self.seat.get_keyboard().unwrap().set_focus(
                self, Some(window.into()), smithay::utils::SERIAL_COUNTER.next_serial(),
            );
        } else if command == "activate" {
            let target = {
                self.space.elements().find(|window| {
                    window.decoration_state().frame_id == frame_id
                }).cloned()
            };
            if let Some(window) = target {
                self.space.raise_element(&window, true);
                self.raise_shell_overlay();
                self.seat.get_keyboard().unwrap().set_focus(
                    self,
                    Some(window.into()),
                    smithay::utils::SERIAL_COUNTER.next_serial(),
                );
            }
        } else if command == "minimize" {
            let target_window = self.space.elements().find(|window| {
                window.decoration_state().frame_id == frame_id && window.role() == crate::shell::WindowRole::Application
            }).cloned();
            if let Some(window) = target_window {
                self.minimize_window(&window);
            }
        } else if command == "maximize" {
            let target_window = self.space.elements().find(|window| {
                window.decoration_state().frame_id == frame_id && window.role() == crate::shell::WindowRole::Application
            }).cloned();
            if let Some(window) = target_window {
                window.toggle_maximized(self);
            }
        } else if command == "fullscreen" {
            let target_window = self.space.elements().find(|window| {
                window.decoration_state().frame_id == frame_id && window.role() == crate::shell::WindowRole::Application
            }).cloned().or_else(|| {
                self.space.outputs().find_map(|output| {
                    output.user_data().get::<crate::shell::FullscreenSurface>()
                        .filter(|fs| !fs.is_shell())
                        .and_then(|fs| fs.get())
                        .filter(|w| w.decoration_state().frame_id == frame_id)
                })
            });
            if let Some(window) = target_window {
                self.toggle_window_fullscreen(&window);
            }
        } else if command == "pin-top" {
            let target_window = self.space.elements().find(|window| {
                window.decoration_state().frame_id == frame_id && window.role() == crate::shell::WindowRole::Application
            }).cloned();
            if let Some(window) = target_window {
                let now_pinned = {
                    let mut dec = window.decoration_state();
                    dec.pinned_top = !dec.pinned_top;
                    dec.pinned_top
                };
                // Raising also re-sorts the stack by z_index, needed for both pin and unpin.
                self.space.raise_element(&window, now_pinned);
                self.raise_shell_overlay();
            }
        } else if command == "move-mode" {
            if let Some(target_mode) = extra.and_then(|s| s.parse::<usize>().ok()) {
                self.move_window_to_mode(frame_id, target_mode);
            }
        } else if command == "close" {
            let target_window = self.space.elements().find(|window| {
                window.decoration_state().frame_id == frame_id
            }).cloned();
            if let Some(window) = target_window {
                self.animate_close_window(&window);
            }
        } else if command == "terminate" {
            let target_window = self.space.elements().find(|window| {
                window.decoration_state().frame_id == frame_id
            }).cloned();
            if let Some(window) = target_window {
                self.animate_terminate_window(&window);
            }
        }
    }

    /// Plays the Black-Hole implosion animation before sending graceful close (`xdg_toplevel::close` / X11 `WM_DELETE_WINDOW`).
    pub fn animate_close_window(&mut self, window: &crate::shell::WindowElement) {
        if window.role() != crate::shell::WindowRole::Application {
            self.request_close_window(window);
            return;
        }
        let already_closing = {
            window.decoration_state().animation.is_some_and(|a| a.close_on_finish)
        };
        if already_closing { return; }
        // Ask the app first so a confirmation dialog shows at once; the window is squeezed into its icon only once it
        // has really gone (render::CloseGhost, udev::update_window_warps). Cancelling the dialog plays nothing.
        if let Some(geometry) = self.space.element_bbox(window) {
            let target = self.icon_target_for(window, geometry);
            crate::render::begin_close_ghost(window, window.decoration_state().frame_id, geometry, target);
        }
        self.request_close_window(window);
    }

    /// The icon a window shrinks into: where its icon was last clicked, its recorded Dock/MiniDock/FavDock rect, or the Dock center.
    pub fn icon_target_for(&self, window: &crate::shell::WindowElement, geometry: Rectangle<i32, Logical>) -> Rectangle<i32, Logical> {
        if let Some(icon) = window.decoration_state().icon_target { return icon; }
        let output = self.space.outputs_for_element(window).first().cloned()
            .or_else(|| self.space.outputs().next().cloned())
            .and_then(|output| self.space.output_geometry(&output))
            .unwrap_or(geometry);
        let (app_id, title) = window.window_app_metadata();
        if let Some(icon) = crate::shell::ssd::icon_origin_for_app(&app_id, &title, output) {
            return icon;
        }
        crate::shell::ssd::dismiss_target(output)
    }

    /// The pointer as an icon position, when it is over the shell's icon areas rather than an application window.
    pub fn pointed_icon(&self) -> Option<Rectangle<i32, Logical>> {
        let location = self.pointer.current_location();
        let point = (location.x.round() as i32, location.y.round() as i32);
        let over_app = self.window_under(location).is_some_and(|(window, _)| !window.is_shell_surface());
        let output = self.space.outputs().find_map(|output| self.space.output_geometry(output)
            .filter(|geometry| geometry.contains(smithay::utils::Point::from(point))))?;
        (!over_app && crate::shell::ssd::in_icon_zone(point, output)).then(|| crate::shell::ssd::icon_rect(point))
    }

    /// Plays a snappy iOS-style morph-into-icon animation when an app is force-terminated / End Tasked.
    pub fn animate_terminate_window(&mut self, window: &crate::shell::WindowElement) {
        if let Some(geometry) = self.space.element_bbox(window) {
            let target = self.icon_target_for(window, geometry);
            window.start_black_hole_in(geometry, target, crate::shell::ssd::TERMINATE_DURATION, 0.0, false, false);
        }
    }

    /// Sends a graceful close request (`xdg_toplevel::close` / X11 `WM_DELETE_WINDOW`) without prematurely
    /// unmapping or shrinking the window, so applications with an exit confirmation or save-changes dialog
    /// remain visible and interactive while prompting the user.
    pub fn request_close_window(&mut self, window: &crate::shell::WindowElement) {
        {
            let mut decoration = window.decoration_state();
            decoration.animation = None;
            decoration.launch_animation_deadline = None;
            decoration.animation_configure_sent_at = None;
        }
        if window.role() == crate::shell::WindowRole::Application && !self.locked {
            self.space.raise_element(window, true);
            self.raise_shell_overlay();
            if let Some(keyboard) = self.seat.get_keyboard() {
                keyboard.set_focus(
                    self,
                    Some(window.clone().into()),
                    smithay::utils::SERIAL_COUNTER.next_serial(),
                );
            }
        }
        match window.0.underlying_surface() {
            smithay::desktop::WindowSurface::Wayland(surface) => surface.send_close(),
            #[cfg(feature = "xwayland")]
            smithay::desktop::WindowSurface::X11(surface) => { let _ = surface.close(); }
        }
    }

    pub fn minimize_window(&mut self, window: &crate::shell::WindowElement) {
        if window.role() != crate::shell::WindowRole::Application { return; }
        let (frame_id, already_minimizing) = {
            let state = window.decoration_state();
            (state.frame_id, state.animation.is_some_and(|animation| animation.unmap_on_finish))
        };
        if already_minimizing { return; }
        let Some(geometry) = self.space.element_bbox(window) else { return; };
        let output = self.space.outputs_for_element(window).first().cloned()
            .or_else(|| self.space.outputs().next().cloned());
        let Some(output) = output else { return; };
        if let Some(fullscreen) = output.user_data().get::<crate::shell::FullscreenSurface>() {
            if fullscreen.get().as_ref() == Some(window) {
                fullscreen.clear();
            }
        }
        window.set_activate(false);
        if let Some(toplevel) = window.0.toplevel() {
            toplevel.send_pending_configure();
        }
        if let Some(keyboard) = self.seat.get_keyboard() {
            if matches!(keyboard.current_focus(), Some(KeyboardFocusTarget::Window(ref focused)) if focused == &window.0) {
                let next = self.space.elements_for_output(&output).rev()
                    .find(|candidate| *candidate != window && candidate.role() == crate::shell::WindowRole::Application)
                    .cloned()
                    .map(Into::into);
                keyboard.set_focus(self, next, smithay::utils::SERIAL_COUNTER.next_serial());
            }
        }
        let target = self.icon_target_for(window, geometry);
        self.clear_wallpaper_minimized_frame(frame_id);
        {
            let mut decoration = window.decoration_state();
            decoration.minimize_restore_geometry = Some(geometry);
            decoration.minimized_target = Some(target);
        }
        window.start_black_hole_in(geometry, target, crate::shell::ssd::SHRINK_DURATION, 0.0, true, false);
    }

    /// Latches `blur-regions-{idx}.tsv` into output user data; called on shell surface Wayland commit so
    /// Frame N's GPU blur matches Frame N's Avalonia layout/outline with zero phase lag.
    pub(crate) fn sync_blur_regions_from_disk(&self) {
        let Some(directory) = self.frame_asset_dir.as_ref() else { return; };
        let mut ordered_outputs = self.space.outputs().cloned().collect::<Vec<_>>();
        ordered_outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
        let parse_regions = |text: &str, shift_x: f32, shift_y: f32| -> Vec<crate::render::BlurRegion> {
            let mut regions = Vec::new();
            for line in text.lines() {
                let values = line.split_whitespace().filter_map(|value| value.parse::<f32>().ok()).collect::<Vec<_>>();
                if values.len() >= 4 && values[2] >= 1.0 && values[3] >= 1.0 {
                    let cut = |idx: usize| values.get(idx).copied().unwrap_or(0.0).max(0.0);
                    let r_flag = values.get(4).copied().unwrap_or(0.0);
                    let r_def = r_flag.max(0.0);
                    let radii = if values.len() >= 13 {
                        [cut(9), cut(10), cut(11), cut(12)]
                    } else {
                        [r_def, r_def, r_def, r_def]
                    };
                    let alpha = values.get(13).copied().unwrap_or(1.0).clamp(0.0, 1.0);
                    regions.push((
                        [values[0] + shift_x, values[1] + shift_y, values[2], values[3]],
                        r_flag,
                        [cut(5), cut(6), cut(7), cut(8)],
                        radii,
                        alpha,
                    ));
                }
            }
            regions
        };
        for (index, output) in ordered_outputs.iter().enumerate() {
            let source = projection_source(output);
            let mirror_shift = match (self.space.output_geometry(&source), self.space.output_geometry(output)) {
                (Some(from), Some(to)) => from.loc - to.loc,
                _ => Default::default(),
            };
            let idx = ordered_outputs.iter().position(|other| *other == source).unwrap_or(index);
            let blur_text = fs::read_to_string(directory.join(format!("blur-regions-{idx}.tsv"))).unwrap_or_default();
            let blur_regions = parse_regions(&blur_text, mirror_shift.x as f32, mirror_shift.y as f32);
            output.user_data().insert_if_missing(crate::render::BlurRegions::default);
            if let Some(target) = output.user_data().get::<crate::render::BlurRegions>() {
                if *target.0.borrow() != blur_regions { *target.0.borrow_mut() = blur_regions; }
            }
            let below_text = fs::read_to_string(directory.join(format!("blur-below-regions-{idx}.tsv"))).unwrap_or_default();
            let below_regions = parse_regions(&below_text, mirror_shift.x as f32, mirror_shift.y as f32);
            output.user_data().insert_if_missing(crate::render::BlurBelowRegions::default);
            if let Some(target) = output.user_data().get::<crate::render::BlurBelowRegions>() {
                if *target.0.borrow() != below_regions { *target.0.borrow_mut() = below_regions; }
            }
        }
    }

    fn publish_dock_state(&mut self) {
        // A window that was minimized and then closed by its program (a splash screen, a window hidden to the tray) must not stay
        // in the list: it has no name or application id any more, so the Dock showed it as a blank "Application" that could not be
        // restored and vanished when clicked.
        self.minimized_windows.retain(|(window, _, _)| window.alive());
        let Some(directory) = self.frame_asset_dir.clone() else { return; };
        let fullscreen_active = !self.locked && self.space.outputs().any(|output| {
            output.user_data().get::<crate::shell::FullscreenSurface>()
                .filter(|fullscreen| !fullscreen.is_shell())
                .and_then(|fullscreen| fullscreen.get())
                .is_some_and(|window| !window.is_shell_surface())
        });
        let fullscreen_marker = directory.join("fullscreen-active");
        if fullscreen_active != fullscreen_marker.exists() {
            if fullscreen_active { let _ = fs::write(&fullscreen_marker, b"1"); }
            else { let _ = fs::remove_file(&fullscreen_marker); }
        }
        let mut ordered_outputs = self.space.outputs().cloned().collect::<Vec<_>>();
        ordered_outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
        crate::render::set_output_order(ordered_outputs.iter().map(|output| output.name()).collect());
        self.sync_cursor_output();
        // Blur the entire wallpaper whenever even 1 maximized application window is visible.
        let any_maximized = !self.locked && !fullscreen_active
            && !self.show_desktop_toggled && !self.show_desktop_right_button_held && !self.wallpaper_minimize_active
            && self.space.elements().any(|window| {
                if window.is_shell_surface() || window.is_lockscreen() || window.is_session_selector() {
                    return false;
                }
                let state = window.decoration_state();
                state.is_maximized
                    && !state.animation.is_some_and(|animation| animation.unmap_on_finish)
            });
        for (index, output) in ordered_outputs.iter().enumerate() {
            output.user_data().insert_if_missing(crate::render::WallpaperBlurActive::default);
            if let Some(flag) = output.user_data().get::<crate::render::WallpaperBlurActive>() {
                flag.0.set(any_maximized);
            }
            let path = directory.join(format!("maximize-blur-{index}"));
            let value = if any_maximized { "1" } else { "" };
            if fs::read_to_string(&path).ok().as_deref() != Some(value) {
                let temporary = path.with_extension("tmp");
                if fs::write(&temporary, value).is_ok() { let _ = fs::rename(temporary, path); }
            }
        }
        let mut overlay_contents = String::new();
        for (index, output) in ordered_outputs.iter().enumerate() {
            // Application windows on this output (topmost first, output-local logical pixels) for the Window capture mode.
            if let Some(output_geometry) = self.space.output_geometry(output) {
                let mut lines = String::new();
                for window in self.space.elements().collect::<Vec<_>>().into_iter().rev() {
                    if !window.alive() || window.is_shell_surface() || window.is_lockscreen() || window.is_session_selector() { continue; }
                    let Some(bounds) = self.space.element_geometry(window) else { continue; };
                    let Some(visible) = bounds.intersection(output_geometry) else { continue; };
                    if visible.size.w < 40 || visible.size.h < 40 { continue; }
                    lines.push_str(&format!("{} {} {} {}\n", visible.loc.x - output_geometry.loc.x, visible.loc.y - output_geometry.loc.y, visible.size.w, visible.size.h));
                }
                let path = directory.join(format!("windows-{index}.tsv"));
                if fs::read_to_string(&path).ok().as_deref() != Some(lines.as_str()) { let _ = fs::write(path, lines); }
            }
            if let Some(geometry) = self.space.output_geometry(output) {
                let point = self.pointer.current_location();
                let value = format!("{} {}", point.x - f64::from(geometry.loc.x), point.y - f64::from(geometry.loc.y));
                let path = directory.join(format!("overlay-pointer-{index}"));
                if fs::read_to_string(&path).ok().as_deref() != Some(value.as_str()) { let _ = fs::write(path, value); }
            }
            // Panel shapes are normally latched on VoltDsk's Wayland commit (`sync_blur_regions_from_disk`);
            // only bootstrap here if this output has not received any regions yet.
            let needs_bootstrap = output.user_data().get::<crate::render::BlurRegions>().is_none_or(|r| r.0.borrow().is_empty());
            if needs_bootstrap {
                self.sync_blur_regions_from_disk();
            }
            let path = directory.join(format!("overlay-regions-{index}.tsv"));
            let contents = fs::read_to_string(path).unwrap_or_default();
            for line in contents.lines() { overlay_contents.push_str(&format!("{}\t{}\n", output.name(), line)); }
        }
        if overlay_contents != self.last_overlay_regions {
            self.overlay_regions_by_output.clear();
            for line in overlay_contents.lines() {
                let Some((name, values)) = line.split_once('\t') else { continue; };
                let mut values = values.split_whitespace().filter_map(|value| value.parse::<i32>().ok());
                let (Some(x), Some(y), Some(w), Some(h)) = (values.next(), values.next(), values.next(), values.next()) else { continue; };
                if w > 0 && h > 0 {
                    self.overlay_regions_by_output.entry(name.to_owned()).or_default()
                        .push(Rectangle::new(Point::from((x, y)), Size::from((w, h))));
                }
            }
            self.last_overlay_regions = overlay_contents;
        }
        // Region files can arrive before an output's fullscreen/input state is
        // created. Apply the latest regions every publish so newly initialized
        // secondary outputs become interactive even when the files did not
        // change since the prior frame.
        let outputs = self.space.outputs().cloned().collect::<Vec<_>>();
        for output in outputs {
            output.user_data().insert_if_missing(crate::shell::FullscreenSurface::default);
            if let Some(fullscreen) = output.user_data().get::<crate::shell::FullscreenSurface>() {
                fullscreen.set_overlay_regions(self.overlay_regions_by_output.get(&output.name()).map(Vec::as_slice).unwrap_or_default());
            }
        }
        self.publish_screenshot_clipboard(&directory);
        if self.last_dock_state_publish.elapsed() < Duration::from_millis(200) { return; }
        let mut ordered_outputs = self.space.outputs().cloned().collect::<Vec<_>>();
        ordered_outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
        let mut contents_by_output = vec![String::new(); ordered_outputs.len()];
        // "frame_id pid" per window (Wayland client credentials or X11 _NET_WM_PID), for the Dock's End task action.
        let mut window_pids = String::new();
        let active_order_by_output = ordered_outputs.iter().map(|output| {
            self.space.elements_for_output(output)
                .filter(|window| window.role() == crate::shell::WindowRole::Application)
                .map(|window| window.output_focus_order(&output.name()))
                .max()
                .unwrap_or(0)
        }).collect::<Vec<_>>();
        if ordered_outputs.is_empty() { return; }
        let is_dock_app_window = |window: &crate::shell::WindowElement| -> bool {
            if window.role() != crate::shell::WindowRole::Application
                || !window.alive()
                || self.is_shell_window(window)
                || self.is_shell_overlay_window(window)
            {
                return false;
            }
            #[cfg(feature = "xwayland")]
            if let Some(xsurface) = window.0.x11_surface() {
                if xsurface.is_override_redirect()
                    || xsurface.input_model() == smithay::xwayland::xwm::WmInputModel::None
                {
                    return false;
                }
                // Toolkit popups that are mapped as ordinary transient windows (Avalonia/CEF <select> lists carry the
                // placeholder title "Window") are never applications of their own.
                {
                    let title = xsurface.title();
                    let title = title.trim();
                    if xsurface.is_transient_for().is_some() && (title.is_empty() || title == "Window") {
                        return false;
                    }
                }
                let class_empty = xsurface.class().trim().is_empty();
                let title_empty = xsurface.title().trim().is_empty();
                if class_empty && title_empty {
                    return false;
                }
                // Only ignore unclassed X11 surfaces owned by Aurevia (CEF/Chromium helper/popup areas),
                // never a real titled/classed Aurevia window.
                if class_empty {
                    if let Some(pid) = xsurface.pid() {
                        if let Ok(exe) = std::fs::read_link(format!("/proc/{pid}/exe")) {
                            if exe.file_name().and_then(|n| n.to_str()).is_some_and(|n| n.eq_ignore_ascii_case("Aurevia")) {
                                return false;
                            }
                        }
                    }
                }
            }
            // A fullscreen window (Telegram's media viewer, a video player's fullscreen surface) or a transient child
            // belongs to an application that already has a window in the Dock; do not count it as a second app.
            if window.is_fullscreen_window() || window.is_transient_window() {
                let (app_id, _) = window.window_app_metadata();
                let has_sibling = self.space.elements().any(|other| {
                    other != window
                        && other.alive()
                        && other.role() == crate::shell::WindowRole::Application
                        && !other.is_fullscreen_window()
                        && !other.is_transient_window()
                        && other.window_app_metadata().0 == app_id
                });
                if has_sibling {
                    return false;
                }
            }
            true
        };
        let mut seen_frames = std::collections::HashSet::new();
        for window in self.space.elements() {
            if !is_dock_app_window(window) { continue; }
            let bounds = self.space.element_bbox(window).or_else(|| self.space.element_geometry(window));
            let Some(bounds) = bounds.filter(|g| g.size.w >= 2 && g.size.h >= 2) else { continue; };
            let center = Point::from((bounds.loc.x + bounds.size.w / 2, bounds.loc.y + bounds.size.h / 2));
            let index = ordered_outputs.iter().enumerate()
                .find(|(_, output)| self.space.output_geometry(output).is_some_and(|geometry| geometry.contains(center)))
                .or_else(|| ordered_outputs.iter().enumerate()
                    .find(|(_, output)| self.space.output_geometry(output).is_some_and(|geometry| geometry.overlaps(bounds))))
                .map(|(index, _)| index)
                .unwrap_or(0);
            // Release the decoration borrow before output_focus_order reads
            // the same state below. Keeping this guard alive panics on publish.
            let (frame_id, dock_state) = {
                let state = window.decoration_state();
                (state.frame_id, if state.animation.is_some_and(|animation| animation.unmap_on_finish) { 2 } else { 0 })
            };
            seen_frames.insert(frame_id);
            let (app_id, title) = window.window_app_metadata();
            let app_id = app_id.replace(['\t', '\r', '\n'], " ");
            let title = title.replace(['\t', '\r', '\n'], " ");
            let active_on_output = active_order_by_output[index] > 0
                && window.output_focus_order(&ordered_outputs[index].name()) == active_order_by_output[index];
            if let Some(pid) = self.window_owner_pid(window) {
                window_pids.push_str(&format!("{frame_id} {pid}\n"));
            }
            contents_by_output[index].push_str(&format!("{frame_id}\t{app_id}\t{dock_state}\t{}\t{title}\n", u8::from(active_on_output)));
        }
        // Include any live non-shell fullscreen window not already emitted from space.elements().
        for (index, output) in ordered_outputs.iter().enumerate() {
            let fs_window = output.user_data().get::<crate::shell::FullscreenSurface>()
                .filter(|fs| !fs.is_shell())
                .and_then(|fs| fs.get());
            if let Some(window) = fs_window {
                if is_dock_app_window(&window) {
                    let frame_id = window.decoration_state().frame_id;
                    if seen_frames.insert(frame_id) {
                        let (app_id, title) = window.window_app_metadata();
                        let app_id = app_id.replace(['\t', '\r', '\n'], " ");
                        let title = title.replace(['\t', '\r', '\n'], " ");
                        if let Some(pid) = self.window_owner_pid(&window) {
                            window_pids.push_str(&format!("{frame_id} {pid}\n"));
                        }
                        contents_by_output[index].push_str(&format!("{frame_id}\t{app_id}\t0\t1\t{title}\n"));
                    }
                }
            }
        }
        for (window, location, size) in &self.minimized_windows {
            if !is_dock_app_window(window) { continue; }
            let frame_id = window.decoration_state().frame_id;
            if self.window_mode.get(&frame_id).copied().unwrap_or(self.mode_current) != self.mode_current { continue; }
            if !seen_frames.insert(frame_id) { continue; }
            let bounds = Rectangle::new(*location, *size);
            let center = Point::from((location.x + size.w / 2, location.y + size.h / 2));
            let index = ordered_outputs.iter().enumerate()
                .find(|(_, output)| self.space.output_geometry(output).is_some_and(|geometry| geometry.contains(center)))
                .or_else(|| ordered_outputs.iter().enumerate()
                    .find(|(_, output)| self.space.output_geometry(output).is_some_and(|geometry| geometry.overlaps(bounds))))
                .map(|(index, _)| index)
                .unwrap_or(0);
            let (app_id, title) = window.window_app_metadata();
            let app_id = app_id.replace(['\t', '\r', '\n'], " ");
            let title = title.replace(['\t', '\r', '\n'], " ");
            if let Some(pid) = self.window_owner_pid(window) {
                window_pids.push_str(&format!("{frame_id} {pid}\n"));
            }
            contents_by_output[index].push_str(&format!("{frame_id}\t{app_id}\t1\t0\t{title}\n"));
        }
        self.last_dock_state_publish = Instant::now();
        let contents = contents_by_output.first().cloned().unwrap_or_default();
        if contents != self.last_dock_state {
            let path = directory.join("dock-state.tsv");
            let temporary = directory.join("dock-state.tsv.tmp");
            if fs::write(&temporary, &contents).is_ok() && fs::rename(&temporary, &path).is_ok() {
                self.last_dock_state = contents;
            }
        }
        let pids_path = directory.join("window-pids.tsv");
        if fs::read_to_string(&pids_path).ok().as_deref() != Some(window_pids.as_str()) {
            let temporary = directory.join("window-pids.tsv.tmp");
            if fs::write(&temporary, &window_pids).is_ok() { let _ = fs::rename(temporary, pids_path); }
        }
        // "frame_id pid app_id" for every application window in every Mode-System and Workspace (shown, stashed,
        // minimized or saved fullscreen), for the Dock's "End all app tasks". pid is 0 when unknown.
        let mut every_window = String::new();
        let mut listed = std::collections::HashSet::new();
        let everywhere = self.space.elements()
            .chain(self.workspace_stash.iter().map(|(window, _)| window))
            .chain(self.workspace_transition.iter().flat_map(|transition| transition.show.iter().map(|(window, _)| window)))
            .chain(self.minimized_windows.iter().map(|(window, _, _)| window))
            .chain(self.mode_fullscreen.iter().flatten().map(|(_, window)| window));
        for window in everywhere {
            if window.role() != crate::shell::WindowRole::Application || !window.alive()
                || self.is_shell_window(window) || self.is_shell_overlay_window(window) { continue; }
            let frame_id = window.decoration_state().frame_id;
            if !listed.insert(frame_id) { continue; }
            let app_id = window.window_app_metadata().0.replace(['\t', '\r', '\n'], " ");
            let pid = self.window_owner_pid(window).unwrap_or(0);
            every_window.push_str(&format!("{frame_id}\t{pid}\t{app_id}\n"));
        }
        let all_path = directory.join("all-windows.tsv");
        if fs::read_to_string(&all_path).ok().as_deref() != Some(every_window.as_str()) {
            let temporary = directory.join("all-windows.tsv.tmp");
            if fs::write(&temporary, &every_window).is_ok() { let _ = fs::rename(temporary, all_path); }
        }
        for (index, contents) in contents_by_output.into_iter().enumerate() {
            let path = directory.join(format!("dock-state-{index}.tsv"));
            if fs::read_to_string(&path).ok().as_deref() == Some(contents.as_str()) { continue; }
            let temporary = directory.join(format!("dock-state-{index}.tsv.tmp"));
            if fs::write(&temporary, &contents).is_ok() { let _ = fs::rename(temporary, path); }
        }
    }

    /// Resolve the owning application PID for a window.
    ///
    /// For Wayland windows this reads `SO_PEERCRED` on the Wayland client socket.
    /// For X11/XWayland windows this reads `_NET_WM_PID` (`X11Surface::pid()`) rather than
    /// `wl_surface().client().get_credentials()`, because the XWayland socketpair was created by
    /// `voltrix-compositor` itself and `SO_PEERCRED` returns the compositor's own PID.
    fn window_owner_pid(&self, window: &crate::shell::WindowElement) -> Option<u32> {
        resolve_window_owner_pid(
            &self.display_handle,
            window,
            self.shell_process.as_ref().map(|p| p.id()),
            self.lock_process.as_ref().map(|p| p.id()),
        )
    }

    fn publish_screenshot_clipboard(&mut self, directory: &Path) {
        let request = directory.join("clipboard-screenshot-request");
        if !request.is_file() { return; }
        let destination = match fs::read_to_string(&request) {
            Ok(path) if !path.trim().is_empty() => PathBuf::from(path.trim()),
            _ => return,
        };
        let bytes = match fs::read(&destination) {
            Ok(bytes) if bytes.starts_with(b"\x89PNG\r\n\x1a\n") => bytes,
            _ => return,
        };

        let _ = fs::remove_file(request);
        let mime_types = vec!["image/png".to_string()];
        set_data_device_selection(
            &self.display_handle,
            &self.seat,
            mime_types.clone(),
            Some(Arc::new(bytes)),
        );
        #[cfg(feature = "xwayland")]
        if let Some(xwm) = self.xwm.as_mut() {
            if let Err(error) = xwm.new_selection(SelectionTarget::Clipboard, Some(mime_types)) {
                warn!(?error, "Failed to publish screenshot clipboard to Xwayland");
            }
        }
    }

    pub(crate) fn is_shell_window(&self, window: &crate::shell::WindowElement) -> bool {
        matches!(window.role(), crate::shell::WindowRole::Background | crate::shell::WindowRole::ShellPending)
    }

    pub(crate) fn is_shell_overlay_window(&self, window: &crate::shell::WindowElement) -> bool {
        window.is_shell_overlay()
    }

    pub(crate) fn raise_shell_overlay(&mut self) {
        let overlays: Vec<_> = self
            .space
            .elements()
            .filter(|window| self.is_shell_overlay_window(window))
            .cloned()
            .collect();
        for overlay in overlays {
            self.space.raise_element(&overlay, false);
        }
    }

    pub fn pre_repaint(&mut self, output: &Output, frame_target: impl Into<Time<Monotonic>>) {
        if self.locked && self.lock_window.as_ref().is_none_or(|window| !window.alive()) {
            output.user_data().insert_if_missing(crate::shell::FullscreenSurface::default);
            if let Some(fullscreen) = output.user_data().get::<crate::shell::FullscreenSurface>() { fullscreen.clear(); }
        }
        let lock_client_missing = self.lock_window.as_ref().is_none_or(|window| !window.alive());
        let lock_process_exited = self.lock_process.as_mut().is_none_or(|child| child.try_wait().ok().flatten().is_some());
        if self.locked && lock_client_missing && Instant::now() >= self.lock_retry_at {
            if lock_process_exited {
                warn!("Lock screen exited before presenting a window; keeping the session locked and restarting it");
            }
            self.lock_window = None;
            if let Some(fullscreen) = output.user_data().get::<crate::shell::FullscreenSurface>() { fullscreen.clear(); }
            if let Some(mut child) = self.lock_process.take() {
                let _ = child.kill();
                std::thread::spawn(move || { let _ = child.wait(); });
            }
            self.start_lock_process();
        }
        if !self.locked {
            if let Some(timeout_secs) = configured_screen_timeout_secs() {
                let last = LAST_USER_ACTIVITY_SECS.load(std::sync::atomic::Ordering::Relaxed);
                let now_secs = current_epoch_secs();
                if last == 0 {
                    LAST_USER_ACTIVITY_SECS.store(now_secs, std::sync::atomic::Ordering::Relaxed);
                } else if now_secs.saturating_sub(last) >= timeout_secs {
                    self.set_locked(true);
                }
            }
        }
        let frame_target = frame_target.into();

        // Finish compositor-driven window transitions on the frame clock.
        // Minimized windows stay mapped until the shrink/fade animation ends.
        let now = Instant::now();
        let finished_animations = self.space.elements().filter_map(|window| {
            if window.decoration_state().launch_animation_deadline.is_some_and(|deadline| now < deadline) {
                return None;
            }
            window.decoration_state().animation
                .filter(|animation| animation.finished(now))
                .map(|animation| (window.clone(), animation))
        }).collect::<Vec<_>>();
        for (window, animation) in finished_animations {
            // A closed or terminated window stays shrunk (invisible) until its app unmaps it; clearing the animation at
            // once made it pop back at full size. If it is still here later (exit dialog, refused to die), it grows back.
            let terminating = animation.curve == crate::shell::ssd::AnimationCurve::BlackHoleIn
                && !animation.close_on_finish && !animation.unmap_on_finish;
            if animation.close_on_finish || terminating {
                let held = now.saturating_duration_since(animation.started).saturating_sub(animation.duration);
                if animation.close_on_finish && window.decoration_state().animation_configure_sent_at.is_none() {
                    self.request_close_window(&window);
                    let mut decoration = window.decoration_state();
                    decoration.animation = Some(animation);
                    decoration.animation_configure_sent_at = Some(now);
                } else if held >= Duration::from_millis(if terminating { 2500 } else { 450 }) {
                    window.decoration_state().animation_configure_sent_at = None;
                    if let Some(geometry) = self.space.element_bbox(&window) {
                        let from = self.icon_target_for(&window, geometry);
                        window.start_black_hole_out(from, geometry, crate::shell::ssd::GROW_DURATION, 0.0);
                    } else {
                        window.decoration_state().animation = None;
                    }
                }
                continue;
            }
            let (configure_pending, x11_geometry, configured_at) = {
                let mut decoration = window.decoration_state();
                (
                    std::mem::take(&mut decoration.animation_configure_pending),
                    decoration.animation_x11_geometry.take(),
                    decoration.animation_configure_sent_at,
                )
            };
            if configure_pending || x11_geometry.is_some() {
                match window.0.underlying_surface() {
                    smithay::desktop::WindowSurface::Wayland(surface) => { surface.send_configure(); }
                    #[cfg(feature = "xwayland")]
                    smithay::desktop::WindowSurface::X11(surface) => {
                        if let Some(geometry) = x11_geometry {
                            if let Err(err) = surface.configure(geometry) {
                                warn!(?err, "Could not resize window after animation");
                            }
                        }
                    }
                }
                window.decoration_state().animation_configure_sent_at = Some(now);
                continue;
            }
            // Hold the final transform while the client draws its new size.
            // Removing it before that buffer arrives would flash the old size.
            if let Some(configured_at) = configured_at {
                if window.geometry().size != animation.to.size
                    && now.saturating_duration_since(configured_at) < Duration::from_millis(250)
                {
                    continue;
                }
            }
            {
                let mut decoration = window.decoration_state();
                decoration.animation = None;
                decoration.launch_animation_deadline = None;
                decoration.animation_configure_sent_at = None;
            }
            if animation.unmap_on_finish {
                let restore = window.decoration_state().minimize_restore_geometry
                    .take()
                    .unwrap_or(animation.from);
                self.space.unmap_elem(&window);
                self.minimized_windows.push((window, restore.loc, restore.size));
            }
        }

        if let Some(directory) = self.frame_asset_dir.clone().filter(|_| self.last_dock_state_publish.elapsed() >= Duration::from_millis(200)) {
            if let Ok(entries) = fs::read_dir(&directory) {
                for entry in entries.flatten() {
                    let name = entry.file_name().to_string_lossy().into_owned();
                    let restore = name.starts_with("tray-restore-");
                    let hide = name.starts_with("tray-hide-");
                    if !restore && !hide { continue; }
                    let Some(pid) = name.rsplit('-').next().and_then(|value| value.parse::<u32>().ok()) else { continue; };
                    let display_handle = &self.display_handle;
                    let shell_pid = self.shell_process.as_ref().map(|p| p.id());
                    let lock_pid = self.lock_process.as_ref().map(|p| p.id());
                    let matches = |window: &crate::shell::WindowElement| {
                        resolve_window_owner_pid(display_handle, window, shell_pid, lock_pid) == Some(pid)
                    };
                    if restore {
                        let windows = self.minimized_windows.iter().filter(|(window, _, _)| matches(window)).cloned().collect::<Vec<_>>();
                        self.minimized_windows.retain(|(window, _, _)| !matches(window));
                        let mapped = self.space.elements().filter(|window| !window.is_shell_surface() && matches(window)).cloned().collect::<Vec<_>>();
                        for (window, location, _) in windows {
                            self.clear_wallpaper_minimized_frame(window.decoration_state().frame_id);
                            self.space.map_element(window.clone(), location, true);
                            if let Some(toplevel) = window.0.toplevel() {
                                toplevel.send_configure();
                            }
                            self.space.raise_element(&window, true);
                        }
                        for window in mapped {
                            if let Some(toplevel) = window.0.toplevel() {
                                toplevel.send_configure();
                            }
                            self.space.raise_element(&window, true);
                        }
                        self.raise_shell_overlay();
                        let _ = fs::remove_file(entry.path());
                    } else {
                        let windows = self.space.elements().filter(|window| !window.is_shell_surface() && matches(window)).cloned().collect::<Vec<_>>();
                        if !windows.is_empty() {
                            for window in windows {
                                if let Some(geometry) = self.space.element_bbox(&window) {
                                    self.space.unmap_elem(&window);
                                    self.minimized_windows.push((window, geometry.loc, geometry.size));
                                }
                            }
                            let _ = fs::remove_file(entry.path());
                        }
                    }
                }
            }
        }
        self.process_dock_action();
        self.process_workspaces();
        self.publish_capabilities();
        self.update_desktop_ready();
        self.update_shell_swap();
        self.publish_dock_state();

        #[allow(clippy::mutable_key_type)]
        let mut clients: HashMap<ClientId, Client> = HashMap::new();
        self.space.elements().for_each(|window| {
            window.with_surfaces(|surface, states| {
                if let Some(mut commit_timer_state) = states
                    .data_map
                    .get::<CommitTimerBarrierStateUserData>()
                    .map(|commit_timer| commit_timer.lock().unwrap())
                {
                    commit_timer_state.signal_until(frame_target);
                    let client = surface.client().unwrap();
                    clients.insert(client.id(), client);
                }
            });
        });

        let map = smithay::desktop::layer_map_for_output(output);
        for layer_surface in map.layers() {
            layer_surface.with_surfaces(|surface, states| {
                if let Some(mut commit_timer_state) = states
                    .data_map
                    .get::<CommitTimerBarrierStateUserData>()
                    .map(|commit_timer| commit_timer.lock().unwrap())
                {
                    commit_timer_state.signal_until(frame_target);
                    let client = surface.client().unwrap();
                    clients.insert(client.id(), client);
                }
            });
        }
        // Drop the lock to the layer map before calling blocker_cleared, which might end up
        // calling the commit handler which in turn again could access the layer map.
        std::mem::drop(map);

        if let CursorImageStatus::Surface(ref surface) = self.cursor_status {
            with_surfaces_surface_tree(surface, |surface, states| {
                if let Some(mut commit_timer_state) = states
                    .data_map
                    .get::<CommitTimerBarrierStateUserData>()
                    .map(|commit_timer| commit_timer.lock().unwrap())
                {
                    commit_timer_state.signal_until(frame_target);
                    let client = surface.client().unwrap();
                    clients.insert(client.id(), client);
                }
            });
        }

        if let Some(surface) = self.dnd_icon.as_ref().map(|icon| &icon.surface) {
            with_surfaces_surface_tree(surface, |surface, states| {
                if let Some(mut commit_timer_state) = states
                    .data_map
                    .get::<CommitTimerBarrierStateUserData>()
                    .map(|commit_timer| commit_timer.lock().unwrap())
                {
                    commit_timer_state.signal_until(frame_target);
                    let client = surface.client().unwrap();
                    clients.insert(client.id(), client);
                }
            });
        }

        let dh = self.display_handle.clone();
        for client in clients.into_values() {
            self.client_compositor_state(&client).blocker_cleared(self, &dh);
        }
    }

    pub fn post_repaint(
        &mut self,
        output: &Output,
        time: impl Into<Duration>,
        dmabuf_feedback: Option<SurfaceDmabufFeedback>,
        render_element_states: &RenderElementStates,
    ) {
        let time = time.into();
        let throttle = Some(Duration::from_secs(1));

        #[allow(clippy::mutable_key_type)]
        let mut clients: HashMap<ClientId, Client> = HashMap::new();

        self.space.elements().for_each(|window| {
            window.with_surfaces(|surface, states| {
                let primary_scanout_output = surface_primary_scanout_output(surface, states);

                if let Some(output) = primary_scanout_output.as_ref() {
                    let scale_output = projection_source(output);
                    with_fractional_scale(states, |fraction_scale| {
                        fraction_scale.set_preferred_scale(scale_output.current_scale().fractional_scale());
                    });
                }

                if primary_scanout_output
                    .as_ref()
                    .map(|o| o == output)
                    .unwrap_or(true)
                {
                    let fifo_barrier = states
                        .cached_state
                        .get::<FifoBarrierCachedState>()
                        .current()
                        .barrier
                        .take();

                    if let Some(fifo_barrier) = fifo_barrier {
                        fifo_barrier.signal();
                        let client = surface.client().unwrap();
                        clients.insert(client.id(), client);
                    }
                }
            });

            let on_hidden_shell = window.is_shell_surface()
                && window.shell_output().as_ref().is_some_and(|shell_out| {
                    shell_out.user_data().get::<ProjectionHidden>()
                        .is_some_and(|flag| flag.0.load(std::sync::atomic::Ordering::Relaxed))
                });
            let output_hidden = output.user_data().get::<ProjectionHidden>()
                .is_some_and(|flag| flag.0.load(std::sync::atomic::Ordering::Relaxed));
            if self.space.outputs_for_element(window).contains(output) || (!output_hidden && on_hidden_shell) {
                // Rounded/animated decorations wrap client render elements with
                // distinct IDs. Until primary-output tracking resolves those
                // wrappers, a mapped client's frame callbacks must follow its
                // mapped output rather than the one-second occlusion throttle.
                if !self.paused || window.is_shell_overlay() {
                    window.send_frame(output, time, throttle, |surface, states| {
                        if !output_hidden && on_hidden_shell {
                            Some(output.clone())
                        } else {
                            surface_primary_scanout_output(surface, states)
                                .or_else(|| Some(output.clone()))
                        }
                    });
                }
                if let Some(dmabuf_feedback) = dmabuf_feedback.as_ref() {
                    window.send_dmabuf_feedback(output, surface_primary_scanout_output, |surface, _| {
                        select_dmabuf_feedback(
                            surface,
                            render_element_states,
                            &dmabuf_feedback.render_feedback,
                            &dmabuf_feedback.scanout_feedback,
                        )
                    });
                }
            }
        });
        let map = smithay::desktop::layer_map_for_output(output);
        for layer_surface in map.layers() {
            layer_surface.with_surfaces(|surface, states| {
                let primary_scanout_output = surface_primary_scanout_output(surface, states);

                if let Some(output) = primary_scanout_output.as_ref() {
                    let scale_output = projection_source(output);
                    with_fractional_scale(states, |fraction_scale| {
                        fraction_scale.set_preferred_scale(scale_output.current_scale().fractional_scale());
                    });
                }

                if primary_scanout_output
                    .as_ref()
                    .map(|o| o == output)
                    .unwrap_or(true)
                {
                    let fifo_barrier = states
                        .cached_state
                        .get::<FifoBarrierCachedState>()
                        .current()
                        .barrier
                        .take();

                    if let Some(fifo_barrier) = fifo_barrier {
                        fifo_barrier.signal();
                        let client = surface.client().unwrap();
                        clients.insert(client.id(), client);
                    }
                }
            });

            layer_surface.send_frame(output, time, throttle, surface_primary_scanout_output);
            if let Some(dmabuf_feedback) = dmabuf_feedback.as_ref() {
                layer_surface.send_dmabuf_feedback(output, surface_primary_scanout_output, |surface, _| {
                    select_dmabuf_feedback(
                        surface,
                        render_element_states,
                        &dmabuf_feedback.render_feedback,
                        &dmabuf_feedback.scanout_feedback,
                    )
                });
            }
        }
        // Drop the lock to the layer map before calling blocker_cleared, which might end up
        // calling the commit handler which in turn again could access the layer map.
        std::mem::drop(map);

        if let CursorImageStatus::Surface(ref surface) = self.cursor_status {
            with_surfaces_surface_tree(surface, |surface, states| {
                let primary_scanout_output = surface_primary_scanout_output(surface, states);

                if let Some(output) = primary_scanout_output.as_ref() {
                    let scale_output = projection_source(output);
                    with_fractional_scale(states, |fraction_scale| {
                        fraction_scale.set_preferred_scale(scale_output.current_scale().fractional_scale());
                    });
                }

                if primary_scanout_output
                    .as_ref()
                    .map(|o| o == output)
                    .unwrap_or(true)
                {
                    let fifo_barrier = states
                        .cached_state
                        .get::<FifoBarrierCachedState>()
                        .current()
                        .barrier
                        .take();

                    if let Some(fifo_barrier) = fifo_barrier {
                        fifo_barrier.signal();
                        let client = surface.client().unwrap();
                        clients.insert(client.id(), client);
                    }
                }
            });
        }

        if let Some(surface) = self.dnd_icon.as_ref().map(|icon| &icon.surface) {
            with_surfaces_surface_tree(surface, |surface, states| {
                let primary_scanout_output = surface_primary_scanout_output(surface, states);

                if let Some(output) = primary_scanout_output.as_ref() {
                    let scale_output = projection_source(output);
                    with_fractional_scale(states, |fraction_scale| {
                        fraction_scale.set_preferred_scale(scale_output.current_scale().fractional_scale());
                    });
                }

                if primary_scanout_output
                    .as_ref()
                    .map(|o| o == output)
                    .unwrap_or(true)
                {
                    let fifo_barrier = states
                        .cached_state
                        .get::<FifoBarrierCachedState>()
                        .current()
                        .barrier
                        .take();

                    if let Some(fifo_barrier) = fifo_barrier {
                        fifo_barrier.signal();
                        let client = surface.client().unwrap();
                        clients.insert(client.id(), client);
                    }
                }
            });
        }

        let dh = self.display_handle.clone();
        for client in clients.into_values() {
            self.client_compositor_state(&client).blocker_cleared(self, &dh);
        }
    }
}

pub fn update_primary_scanout_output(
    space: &Space<WindowElement>,
    output: &Output,
    dnd_icon: &Option<DndIcon>,
    cursor_status: &CursorImageStatus,
    render_element_states: &RenderElementStates,
) {
    // In Duplicate mode, mirror outputs use a synthetic fit scale; never let them
    // steal primary scanout output from the source desktop output.
    if projection_source(output) != *output {
        return;
    }
    space.elements().for_each(|window| {
        window.with_surfaces(|surface, states| {
            update_surface_primary_scanout_output(
                surface,
                output,
                states,
                None,
                render_element_states,
                default_primary_scanout_output_compare,
            );
        });
    });
    let map = smithay::desktop::layer_map_for_output(output);
    for layer_surface in map.layers() {
        layer_surface.with_surfaces(|surface, states| {
            update_surface_primary_scanout_output(
                surface,
                output,
                states,
                None,
                render_element_states,
                default_primary_scanout_output_compare,
            );
        });
    }

    if let CursorImageStatus::Surface(surface) = cursor_status {
        with_surfaces_surface_tree(surface, |surface, states| {
            update_surface_primary_scanout_output(
                surface,
                output,
                states,
                None,
                render_element_states,
                default_primary_scanout_output_compare,
            );
        });
    }

    if let Some(surface) = dnd_icon.as_ref().map(|icon| &icon.surface) {
        with_surfaces_surface_tree(surface, |surface, states| {
            update_surface_primary_scanout_output(
                surface,
                output,
                states,
                None,
                render_element_states,
                default_primary_scanout_output_compare,
            );
        });
    }
}

#[derive(Debug, Clone)]
pub struct SurfaceDmabufFeedback {
    pub render_feedback: DmabufFeedback,
    pub scanout_feedback: DmabufFeedback,
}

#[profiling::function]
pub fn take_presentation_feedback(
    output: &Output,
    space: &Space<WindowElement>,
    render_element_states: &RenderElementStates,
) -> OutputPresentationFeedback {
    let mut output_presentation_feedback = OutputPresentationFeedback::new(output);

    space.elements().for_each(|window| {
        if space.outputs_for_element(window).contains(output) {
            window.take_presentation_feedback(
                &mut output_presentation_feedback,
                surface_primary_scanout_output,
                |surface, _| {
                    surface_presentation_feedback_flags_from_states(surface, None, render_element_states)
                },
            );
        }
    });
    let map = smithay::desktop::layer_map_for_output(output);
    for layer_surface in map.layers() {
        layer_surface.take_presentation_feedback(
            &mut output_presentation_feedback,
            surface_primary_scanout_output,
            |surface, _| {
                surface_presentation_feedback_flags_from_states(surface, None, render_element_states)
            },
        );
    }

    output_presentation_feedback
}

impl<BackendData: Backend + 'static> Drop for AnvilState<BackendData> {
    fn drop(&mut self) {
        if let Some(mut child) = self.lock_process.take() {
            let _ = child.kill();
            let _ = child.wait();
        }
        if let Some(mut child) = self.shell_process.take() {
            let _ = child.kill();
            let _ = child.wait();
        }
        if let Some(path) = self.lock_socket_path.take() {
            let _ = fs::remove_file(path);
        }
        if let Some(path) = self.vaulter_token_path.take() {
            let _ = fs::remove_file(path);
        }
    }
}

fn is_safe_app_pid(pid: u32, shell_pid: Option<u32>, lock_pid: Option<u32>) -> bool {
    if pid <= 1 || pid == std::process::id() {
        return false;
    }
    if shell_pid == Some(pid) || lock_pid == Some(pid) {
        return false;
    }
    if let Ok(exe) = fs::read_link(format!("/proc/{pid}/exe")) {
        if let Some(name) = exe.file_name().and_then(|n| n.to_str()) {
            let clean = name.trim_end_matches(" (deleted)");
            if matches!(
                clean,
                "voltrix-compositor"
                    | "Xwayland"
                    | "VoltDsk"
                    | "voltrix-supervisor"
                    | "Voltrix.LockScreen"
                    | "Voltrix.Session"
            ) {
                return false;
            }
        }
    }
    true
}

fn resolve_window_owner_pid(
    display_handle: &DisplayHandle,
    window: &crate::shell::WindowElement,
    shell_pid: Option<u32>,
    lock_pid: Option<u32>,
) -> Option<u32> {
    let raw_pid = match window.0.underlying_surface() {
        smithay::desktop::WindowSurface::Wayland(surface) => {
            let creds = surface
                .wl_surface()
                .client()?
                .get_credentials(display_handle)
                .ok()?;
            u32::try_from(creds.pid).ok()?
        }
        #[cfg(feature = "xwayland")]
        smithay::desktop::WindowSurface::X11(surface) => surface.pid()?,
    };
    is_safe_app_pid(raw_pid, shell_pid, lock_pid).then_some(raw_pid)
}

fn issue_vaulter_launch_token() -> Option<(String, PathBuf)> {
    let runtime = std::env::var_os("XDG_RUNTIME_DIR").map(PathBuf::from)?;
    let mut bytes = [0u8; 32];
    let mut urandom = fs::File::open("/dev/urandom").ok()?;
    urandom.read_exact(&mut bytes).ok()?;
    let token: String = bytes.iter().map(|b| format!("{b:02x}")).collect();
    let path = runtime.join(format!("voltrix-vaulter-{}.token", std::process::id()));
    let mut file = fs::OpenOptions::new()
        .create(true)
        .truncate(true)
        .write(true)
        .mode(0o600)
        .open(&path)
        .ok()?;
    file.write_all(token.as_bytes()).ok()?;
    Some((token, path))
}

pub(crate) static LAST_CURSOR_OUTPUT: std::sync::atomic::AtomicUsize = std::sync::atomic::AtomicUsize::new(usize::MAX);

impl<BackendData: Backend> AnvilState<BackendData> {
    /// Publish the display index currently containing the pointer (`cursor-output`) immediately on monitor crossings.
    pub fn sync_cursor_output(&mut self) {
        let mut ordered_outputs = self.space.outputs().cloned().collect::<Vec<_>>();
        if ordered_outputs.is_empty() { return; }
        ordered_outputs.sort_by_key(|output| (!output.name().starts_with("eDP"), output.name()));
        let pointer = self.pointer.current_location();
        let visible = pointer_outputs(&self.space);
        let cursor_out = self.space.output_under(pointer)
            .find(|o| visible.contains(o))
            .cloned()
            .or_else(|| visible.first().cloned())
            .or_else(|| ordered_outputs.first().cloned())
            .map(|o| projection_source(&o));
        let cursor_idx = cursor_out.as_ref()
            .and_then(|target| ordered_outputs.iter().position(|o| o == target))
            .unwrap_or(0);
        if LAST_CURSOR_OUTPUT.load(std::sync::atomic::Ordering::Relaxed) != cursor_idx {
            if let Some(directory) = &self.frame_asset_dir {
                let tmp = directory.join("cursor-output.tmp");
                let dst = directory.join("cursor-output");
                if fs::write(&tmp, format!("{cursor_idx}\n")).is_ok() && fs::rename(&tmp, &dst).is_ok() {
                    LAST_CURSOR_OUTPUT.store(cursor_idx, std::sync::atomic::Ordering::Relaxed);
                }
            }
        }
    }
}

pub trait Backend {
    const IS_NESTED: bool = false;
    const HAS_RELATIVE_MOTION: bool = false;
    const HAS_GESTURES: bool = false;
    fn seat_name(&self) -> String;
    fn reset_buffers(&mut self, output: &Output);
    fn request_redraw(&mut self, output: &Output, _handle: &LoopHandle<'static, AnvilState<Self>>)
    where
        Self: Sized + 'static,
    {
        self.reset_buffers(output);
    }
    fn early_import(&mut self, surface: &WlSurface);
    fn update_led_state(&mut self, led_state: LedState);
    fn reload_cursor(&mut self) {}
    fn reload_input_devices(&mut self) {}
    fn is_standby(&self) -> bool { false }
    fn enter_standby(_state: &mut AnvilState<Self>) -> bool
    where
        Self: Sized + 'static,
    {
        false
    }
    fn activate_standby(_state: &mut AnvilState<Self>) -> bool
    where
        Self: Sized + 'static,
    {
        false
    }
}


/// `rect` scaled by `factor` about `centre` (positions spread out from the centre as well as sizes growing): a camera zoom of the whole workspace.
pub static SERPHER_CAPTURE_ACTIVE: std::sync::atomic::AtomicBool =
    std::sync::atomic::AtomicBool::new(false);

impl<BackendData: Backend> AnvilState<BackendData> {
    pub fn handle_serpher_command(&mut self, cmd: &str) {
        use smithay::backend::input::{Axis, AxisSource, ButtonState, KeyState};
        use smithay::input::keyboard::{FilterResult, Keycode};
        use smithay::input::pointer::{AxisFrame, ButtonEvent, MotionEvent};
        use smithay::utils::SERIAL_COUNTER;

        let time = smithay::backend::input::InputTime::from_millis(self.clock.now().as_millis() as u32);
        if cmd == "capture-start" {
            SERPHER_CAPTURE_ACTIVE.store(true, std::sync::atomic::Ordering::Relaxed);
            return;
        }
        if cmd == "capture-stop" {
            SERPHER_CAPTURE_ACTIVE.store(false, std::sync::atomic::Ordering::Relaxed);
            return;
        }
        if let Some(args) = cmd.strip_prefix("pointer-abs ") {
            let mut it = args.split_whitespace();
            if let (Some(Ok(x)), Some(Ok(y))) = (
                it.next().map(str::parse::<f64>),
                it.next().map(str::parse::<f64>),
            ) {
                let location = (x, y).into();
                let under = self.surface_under(location);
                let pointer = self.seat.get_pointer().unwrap();
                pointer.motion(
                    self,
                    under,
                    &MotionEvent {
                        location,
                        serial: SERIAL_COUNTER.next_serial(),
                        time,
                    },
                );
                pointer.frame(self);
            }
            return;
        }
        if let Some(args) = cmd.strip_prefix("pointer-rel ") {
            let mut it = args.split_whitespace();
            if let (Some(Ok(dx)), Some(Ok(dy))) = (
                it.next().map(str::parse::<f64>),
                it.next().map(str::parse::<f64>),
            ) {
                let pointer = self.seat.get_pointer().unwrap();
                let cur = pointer.current_location();
                let location = (cur.x + dx, cur.y + dy).into();
                let under = self.surface_under(location);
                pointer.motion(
                    self,
                    under,
                    &MotionEvent {
                        location,
                        serial: SERIAL_COUNTER.next_serial(),
                        time,
                    },
                );
                pointer.frame(self);
            }
            return;
        }
        if let Some(args) = cmd.strip_prefix("pointer-btn ") {
            let mut it = args.split_whitespace();
            if let (Some(Ok(button)), Some(Ok(state))) = (
                it.next().map(str::parse::<u32>),
                it.next().map(str::parse::<u32>),
            ) {
                let pointer = self.seat.get_pointer().unwrap();
                pointer.button(
                    self,
                    &ButtonEvent {
                        button,
                        state: if state != 0 { ButtonState::Pressed } else { ButtonState::Released },
                        serial: SERIAL_COUNTER.next_serial(),
                        time,
                    },
                );
                pointer.frame(self);
            }
            return;
        }
        if let Some(args) = cmd.strip_prefix("pointer-axis ") {
            let mut it = args.split_whitespace();
            if let (Some(Ok(dx)), Some(Ok(dy))) = (
                it.next().map(str::parse::<f64>),
                it.next().map(str::parse::<f64>),
            ) {
                let pointer = self.seat.get_pointer().unwrap();
                let mut frame = AxisFrame::new(time).source(AxisSource::Wheel);
                if dx.abs() > 0.001 {
                    frame = frame.value(Axis::Horizontal, dx);
                }
                if dy.abs() > 0.001 {
                    frame = frame.value(Axis::Vertical, dy);
                }
                pointer.axis(self, frame);
                pointer.frame(self);
            }
            return;
        }
        if let Some(args) = cmd.strip_prefix("key ") {
            let mut it = args.split_whitespace();
            if let (Some(Ok(code)), Some(Ok(state))) = (
                it.next().map(str::parse::<u32>),
                it.next().map(str::parse::<u32>),
            ) {
                if let Some(keyboard) = self.seat.get_keyboard() {
                    let key_state = if state != 0 { KeyState::Pressed } else { KeyState::Released };
                    keyboard.input::<(), _>(
                        self,
                        Keycode::new(code.saturating_add(8)),
                        key_state,
                        SERIAL_COUNTER.next_serial(),
                        time,
                        |_, _, _| FilterResult::Forward,
                    );
                }
            }
        }
    }
}

fn should_run_welcomer(welcomer_command: Option<&PathBuf>) -> bool {
    let Some(cmd) = welcomer_command else { return false; };
    if !cmd.exists() { return false; }
    if std::env::var("VOLTRIX_SKIP_WELCOMER").as_deref() == Ok("1") { return false; }
    if std::env::var("VOLTRIX_FORCE_WELCOMER").as_deref() == Ok("1") { return true; }
    let config_root = std::env::var_os("XDG_CONFIG_HOME")
        .map(PathBuf::from)
        .filter(|p| !p.as_os_str().is_empty())
        .or_else(|| std::env::var_os("HOME").map(|h| PathBuf::from(h).join(".config")));
    let Some(config_root) = config_root else { return false; };
    let voltrix = config_root.join("voltrix");
    if voltrix.join("welcomer-completed.json").exists() { return false; }
    // An existing install that predates the marker already has a configured desktop: it is not a first run, so go
    // straight to the desktop instead of showing the Welcomer on every sign-in.
    let configured = ["desktop-preferences.json", "theme.json", "dock-pins.json", "accent.json"]
        .iter().any(|name| voltrix.join(name).exists());
    !configured
}

fn zoom_rect(rect: Rectangle<i32, Logical>, centre: Point<f64, Logical>, factor: f64) -> Rectangle<i32, Logical> {
    let x = centre.x + (rect.loc.x as f64 - centre.x) * factor;
    let y = centre.y + (rect.loc.y as f64 - centre.y) * factor;
    Rectangle::new((x.round() as i32, y.round() as i32).into(), (((rect.size.w as f64 * factor).round() as i32).max(1), ((rect.size.h as f64 * factor).round() as i32).max(1)).into())
}

#[cfg(test)]
mod window_pid_tests {
    use super::is_safe_app_pid;

    #[test]
    fn rejects_compositor_shell_lock_and_init_pids() {
        let self_pid = std::process::id();
        assert!(!is_safe_app_pid(0, None, None));
        assert!(!is_safe_app_pid(1, None, None));
        assert!(!is_safe_app_pid(self_pid, None, None));
        assert!(!is_safe_app_pid(4242, Some(4242), None));
        assert!(!is_safe_app_pid(4343, None, Some(4343)));
        // An unrelated non-system PID is accepted.
        assert!(is_safe_app_pid(999_999, Some(4242), Some(4343)));
    }
}
