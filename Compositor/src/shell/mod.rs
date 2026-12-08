use std::cell::{Cell, RefCell};

#[cfg(feature = "xwayland")]
use smithay::xwayland::XWaylandClientData;

#[cfg(feature = "udev")]
use smithay::wayland::drm_syncobj::DrmSyncobjCachedState;

use smithay::{
    backend::renderer::utils::on_commit_buffer_handler,
    desktop::{
        LayerSurface, PopupKind, PopupManager, Space, WindowSurfaceType, layer_map_for_output,
        space::SpaceElement,
    },
    input::pointer::{CursorImageStatus, CursorImageSurfaceData},
    output::Output,
    reexports::{
        calloop::Interest,
        wayland_server::{
            Client, Resource,
            protocol::{wl_buffer::WlBuffer, wl_output, wl_surface::WlSurface},
        },
    },
    utils::{IsAlive, Logical, Point, Rectangle, Size},
    wayland::{
        buffer::BufferHandler,
        compositor::{
            BufferAssignment, CompositorClientState, CompositorHandler, CompositorState, SurfaceAttributes,
            TraversalAction, add_blocker, add_pre_commit_hook, get_parent, is_sync_subsurface, with_states,
            with_surface_tree_upward,
        },
        dmabuf::get_dmabuf,
        shell::{
            wlr_layer::{
                Layer, LayerSurface as WlrLayerSurface, LayerSurfaceData, WlrLayerShellHandler,
                WlrLayerShellState,
            },
            xdg::XdgToplevelSurfaceData,
        },
    },
};

use crate::{
    ClientState,
    state::{AnvilState, Backend},
};

mod element;
mod app_window_border;
pub(crate) mod grabs;
pub(crate) mod ssd;
#[cfg(feature = "xwayland")]
mod x11;
mod xdg;

pub use self::element::*;
pub use self::grabs::*;

fn fullscreen_output(
    wl_surface: &WlSurface,
    wl_output: Option<&wl_output::WlOutput>,
    space: &mut Space<WindowElement>,
) -> Option<(Output, Rectangle<i32, Logical>)> {
    // Resolve the output once and keep its geometry paired with it. Using the
    // geometry from a window's output and then independently choosing the
    // first output to hold the fullscreen surface misroutes input whenever
    // that window belongs to a secondary display.
    let output = wl_output
        .and_then(Output::from_resource)
        .or_else(|| {
            let window = space.elements().find(|window| {
                window.wl_surface().is_some_and(|surface| &*surface == wl_surface)
            })?;
            output_for_window(space, window)
        })
        .or_else(|| space.outputs().next().cloned())?;
    let geometry = space.output_geometry(&output)?;
    Some((output, geometry))
}

/// Display suffixes are assigned before the Avalonia window is shown.
pub(crate) fn shell_display_index(title: &str) -> usize {
    title.rsplit_once('[').and_then(|(_, suffix)| suffix.strip_suffix(']'))
        .and_then(|value| value.parse().ok()).unwrap_or(0)
}

/// Usable maximize bounds leave room for Voltrix's sidebar and a visual gutter.
pub(crate) fn maximized_geometry(mut geometry: Rectangle<i32, Logical>) -> Rectangle<i32, Logical> {
    const DEFAULT_EDGE_GAP: i32 = 10;
    const SIDEBAR_WIDTH: i32 = 60;
    let config_dir = std::env::var_os("XDG_CONFIG_HOME").map(std::path::PathBuf::from)
        .unwrap_or_else(|| std::path::PathBuf::from(std::env::var_os("HOME").unwrap_or_default()).join(".config"));
    let edge_gap = std::fs::read_to_string(config_dir.join("voltrix/display.json")).ok()
        .and_then(|text| text.split_once("\"window_maximized\"")?.1.split_once(':')?.1.trim_start().split(|c: char| !c.is_ascii_digit()).next()?.parse::<i32>().ok())
        .filter(|value| (0..=1000).contains(value)).unwrap_or(DEFAULT_EDGE_GAP);
    // Space the desktop theme occupies (Launcher/MainWindow.DesktopTheme.cs): left, top, bottom.
    let theme = std::fs::read_to_string(config_dir.join("voltrix/desktop-theme.json")).unwrap_or_default();
    let (left, top, bottom) = if theme.contains("\"windows11\"") {
        (0, 0, 52)
    } else if theme.contains("\"macos\"") {
        (0, 34, 84)
    } else {
        (SIDEBAR_WIDTH, 0, 0)
    };
    geometry.loc.x += left + edge_gap;
    geometry.loc.y += top + edge_gap;
    geometry.size.w = (geometry.size.w - left - edge_gap * 2).max(1);
    geometry.size.h = (geometry.size.h - top - bottom - edge_gap * 2).max(1);
    geometry
}

/// Centered normal-window fallback used when a window starts maximized or
/// maximized-sized so unmaximizing always restores to a true windowed size.
pub(crate) fn default_restore_geometry(work_area: Rectangle<i32, Logical>) -> Rectangle<i32, Logical> {
    let w = 1120.min((work_area.size.w * 4 / 5).max(640)).min(work_area.size.w).max(1);
    let h = 720.min((work_area.size.h * 4 / 5).max(480)).min(work_area.size.h).max(1);
    let x = work_area.loc.x + ((work_area.size.w - w) / 2).max(0);
    let y = work_area.loc.y + ((work_area.size.h - h) / 2).max(0);
    Rectangle::new(Point::from((x, y)), Size::from((w, h)))
}

/// True when a window belongs to a game (Steam/Proton, Wine `.exe`, or native game/emulator).
/// Games use maximized-window behavior instead of exclusive fullscreen so they stay inside
/// the desktop work area and keep normal window management.
pub(crate) fn is_game_window(window: &WindowElement) -> bool {
    let (app_id, title) = window.window_app_metadata();
    let id = app_id.to_ascii_lowercase();
    let title_l = title.to_ascii_lowercase();
    if id.starts_with("steam_app_")
        || id == "steam_proton"
        || id == "gamescope"
        || id.ends_with(".exe")
    {
        return true;
    }
    const GAME_TOKENS: &[&str] = &[
        "minecraft", "retroarch", "rpcs3", "yuzu", "ryujinx", "dolphin-emu",
        "pcsx2", "ppsspp", "citra", "cemu", "mame", "scummvm", "osu!",
        "factorio", "terraria", "stardew", "celeste", "hollow_knight",
        "geometry dash",
    ];
    GAME_TOKENS.iter().any(|tok| id.contains(tok) || title_l.contains(tok))
}

/// True when a window's dimensions already span the usable work area.
pub(crate) fn is_maximized_like_size(size: Size<i32, Logical>, work_area: Rectangle<i32, Logical>) -> bool {
    size.w >= (work_area.size.w - 32).max(1) && size.h >= (work_area.size.h - 48).max(1)
}

/// Apply spacing edits to windows that were maximized before the edit.
pub(crate) fn refresh_maximized_spacing(space: &mut Space<WindowElement>) {
    thread_local! {
        static LAST: std::cell::RefCell<(std::time::Instant, Option<Rectangle<i32, Logical>>)> =
            std::cell::RefCell::new((std::time::Instant::now() - std::time::Duration::from_secs(2), None));
    }
    let changed = LAST.with(|last| {
        let mut last = last.borrow_mut();
        if last.0.elapsed() < std::time::Duration::from_secs(1) { return false; }
        last.0 = std::time::Instant::now();
        let current = maximized_geometry(Rectangle::from_size((4000, 4000).into()));
        let changed = last.1.is_some_and(|previous| previous != current);
        last.1 = Some(current);
        changed
    });
    if changed {
        for output in space.outputs().cloned().collect::<Vec<_>>() {
            reconfigure_output_windows(space, &output);
        }
    }
}

/// Prefer the output containing the window's center. A partly tiled window
/// can overlap more than one output, so relying on `outputs_for_element`
/// ordering can maximize it onto a neighboring display unexpectedly.
pub(crate) fn output_for_window(space: &Space<WindowElement>, window: &WindowElement) -> Option<Output> {
    let (is_maximized, maximized_output) = {
        let state = window.decoration_state();
        (state.is_maximized, state.maximized_output.clone())
    };
    if is_maximized {
        if let Some(output) = maximized_output.as_deref()
            .and_then(|name| space.outputs().find(|output| output.name() == name).cloned())
        {
            return Some(output);
        }
    }
    if let Some(output) = fullscreen_output_for_window(space, window) {
        return Some(output);
    }
    let bbox = space.element_bbox(window)?;
    let center = Point::from((bbox.loc.x + bbox.size.w / 2, bbox.loc.y + bbox.size.h / 2));
    space.outputs()
        .find(|output| space.output_geometry(output).is_some_and(|geometry| geometry.contains(center)))
        .cloned()
        .or_else(|| space.outputs_for_element(window).first().cloned())
        .or_else(|| space.outputs().next().cloned())
}

#[derive(Default)]
pub struct FullscreenSurface {
    window: RefCell<Option<WindowElement>>,
    shell_window: RefCell<Option<WindowElement>>,
    shell_background: Cell<bool>,
    overlay_regions: RefCell<Vec<Rectangle<i32, Logical>>>,
}

/// Return the single display that owns a regular fullscreen application.
/// Shell backgrounds may intentionally be registered on every output.
pub(crate) fn fullscreen_output_for_window(
    space: &Space<WindowElement>,
    window: &WindowElement,
) -> Option<Output> {
    space.outputs().find(|output| {
        output.user_data().get::<FullscreenSurface>().is_some_and(|fullscreen| {
            !fullscreen.is_shell() && fullscreen.get().as_ref() == Some(window)
        })
    }).cloned()
}

impl FullscreenSurface {
    pub fn set(&self, window: WindowElement) {
        *self.window.borrow_mut() = Some(window);
        self.shell_background.set(false);
    }

    pub fn set_shell(&self, window: WindowElement) {
        *self.shell_window.borrow_mut() = Some(window.clone());
        let mut current = self.window.borrow_mut();
        if current.as_ref().is_none_or(|current| !current.alive()) || self.shell_background.get() {
            *current = Some(window);
            self.shell_background.set(true);
        }
    }

    pub fn shell_window(&self) -> Option<WindowElement> {
        self.shell_window.borrow().as_ref().filter(|window| window.alive()).cloned()
    }

    pub fn set_overlay_regions(&self, regions: &[Rectangle<i32, Logical>]) {
        let mut current = self.overlay_regions.borrow_mut();
        if current.as_slice() != regions {
            current.clear();
            current.extend_from_slice(regions);
        }
    }

    pub fn input_overlay_regions(&self) -> Vec<Rectangle<i32, Logical>> {
        let gap = maximized_geometry(Rectangle::from_size((4000, 4000).into())).loc.y;
        self.overlay_regions().into_iter().filter(|region|
            region.size.w > gap || region.size.h <= gap
        ).filter(|region| region.size.h > gap || (region.size.h <= 4 && region.size.w <= 313)).collect()
    }

    pub fn overlay_regions(&self) -> Vec<Rectangle<i32, Logical>> {
        self.overlay_regions.borrow().clone()
    }

    pub fn is_shell(&self) -> bool {
        self.shell_background.get()
    }

    pub fn is_shell_window(&self, window: &WindowElement) -> bool {
        self.is_shell() && self.get().as_ref() == Some(window)
    }

    pub fn get(&self) -> Option<WindowElement> {
        let mut window = self.window.borrow_mut();
        if window.as_ref().map(|w| !w.alive()).unwrap_or(false) {
            *window = None;
        }
        window.clone()
    }

    pub fn clear(&self) -> Option<WindowElement> {
        self.shell_background.set(false);
        self.window.borrow_mut().take()
    }
}

/// Reconfigure output surfaces and keep normal windows inside the new viewport.
/// Output scale changes alter logical output dimensions without changing the
/// physical mode, so clients need a fresh configure to render into the new
/// viewport instead of retaining their old, now oversized buffers.
pub fn reconfigure_output_windows(space: &mut Space<WindowElement>, output: &Output) {
    let Some(geometry) = space.output_geometry(output) else { return; };
    let fullscreen = output.user_data().get::<FullscreenSurface>().and_then(FullscreenSurface::get);
    for window in space.elements().cloned().collect::<Vec<_>>() {
        if fullscreen_output_for_window(space, &window).is_some_and(|owner| owner != *output) {
            continue;
        }
        if window.is_shell_surface() && window.shell_output().as_ref() == Some(output) {
            space.relocate_element(&window, geometry.loc);
            if let Some(toplevel) = window.0.toplevel() {
                toplevel.with_pending_state(|state| {
                    state.size = Some(geometry.size);
                    state.bounds = Some(geometry.size);
                });
                if toplevel.is_initial_configure_sent() { toplevel.send_configure(); }
            }
            continue;
        }
        if fullscreen.as_ref() == Some(&window) {
            space.relocate_element(&window, geometry.loc);
            if let Some(toplevel) = window.0.toplevel() {
                toplevel.with_pending_state(|state| {
                    state.size = Some(geometry.size);
                    state.bounds = Some(geometry.size);
                });
                if toplevel.is_initial_configure_sent() { toplevel.send_configure(); }
            }
            continue;
        }
        let (is_maximized, maximized_output) = {
            let state = window.decoration_state();
            (state.is_maximized, state.maximized_output.clone())
        };
        if is_maximized && maximized_output.as_deref().is_some_and(|name| name != output.name()) {
            continue;
        }
        if !space.outputs_for_element(&window).contains(output) { continue; }
        if window.is_popup() { continue; }
        #[cfg(feature = "xwayland")]
        if window.0.x11_surface().is_some_and(|surface| surface.is_override_redirect()) { continue; }
        let work_area = maximized_geometry(geometry);
        let target = if window.decoration_state().is_maximized {
            work_area
        } else {
            let Some(mut bounds) = space.element_bbox(&window) else { continue; };
            bounds.size.w = bounds.size.w.min(work_area.size.w).max(1);
            bounds.size.h = bounds.size.h.min(work_area.size.h).max(1);
            bounds.loc.x = bounds.loc.x.clamp(work_area.loc.x, work_area.loc.x + work_area.size.w - bounds.size.w);
            bounds.loc.y = bounds.loc.y.clamp(work_area.loc.y, work_area.loc.y + work_area.size.h - bounds.size.h);
            bounds
        };
        space.relocate_element(&window, target.loc);
        if let Some(toplevel) = window.0.toplevel() {
            let mut client_size = target.size;
            if window.decoration_state().is_ssd {
                client_size.h = (client_size.h - ssd::HEADER_BAR_HEIGHT).max(1);
            }
            toplevel.with_pending_state(|state| {
                state.size = Some(client_size);
                state.bounds = Some(target.size);
            });
            if toplevel.is_initial_configure_sent() { toplevel.send_configure(); }
        }
        #[cfg(feature = "xwayland")]
        if let Some(surface) = window.0.x11_surface() {
            let mut client_geometry = target;
            if window.decoration_state().is_ssd {
                client_geometry.size.h = (client_geometry.size.h - ssd::HEADER_BAR_HEIGHT).max(1);
            }
            let _ = surface.configure(client_geometry);
        }
    }
}

impl<BackendData: Backend> BufferHandler for AnvilState<BackendData> {
    fn buffer_destroyed(&mut self, _buffer: &WlBuffer) {}
}

impl<BackendData: Backend> CompositorHandler for AnvilState<BackendData> {
    fn compositor_state(&mut self) -> &mut CompositorState {
        &mut self.compositor_state
    }
    fn client_compositor_state<'a>(&self, client: &'a Client) -> &'a CompositorClientState {
        #[cfg(feature = "xwayland")]
        if let Some(state) = client.get_data::<XWaylandClientData>() {
            return &state.compositor_state;
        }
        if let Some(state) = client.get_data::<ClientState>() {
            return &state.compositor_state;
        }
        panic!("Unknown client data type")
    }

    fn new_surface(&mut self, surface: &WlSurface) {
        add_pre_commit_hook::<Self, _>(surface, move |state, _dh, surface| {
            #[cfg(feature = "udev")]
            let mut acquire_point = None;
            let maybe_dmabuf = with_states(surface, |surface_data| {
                #[cfg(feature = "udev")]
                acquire_point.clone_from(
                    &surface_data
                        .cached_state
                        .get::<DrmSyncobjCachedState>()
                        .pending()
                        .acquire_point,
                );
                surface_data
                    .cached_state
                    .get::<SurfaceAttributes>()
                    .pending()
                    .buffer
                    .as_ref()
                    .and_then(|assignment| match assignment {
                        BufferAssignment::NewBuffer(buffer) => get_dmabuf(buffer).cloned().ok(),
                        _ => None,
                    })
            });
            if let Some(dmabuf) = maybe_dmabuf {
                #[cfg(feature = "udev")]
                if let Some(acquire_point) = acquire_point {
                    if let Ok((blocker, source)) = acquire_point.generate_blocker() {
                        let client = surface.client().unwrap();
                        let res = state.handle.insert_source(source, move |_, _, data| {
                            let dh = data.display_handle.clone();
                            data.client_compositor_state(&client).blocker_cleared(data, &dh);
                            Ok(())
                        });
                        if res.is_ok() {
                            add_blocker(surface, blocker);
                            return;
                        }
                    }
                }
                if let Ok((blocker, source)) = dmabuf.generate_blocker(Interest::READ) {
                    if let Some(client) = surface.client() {
                        let res = state.handle.insert_source(source, move |_, _, data| {
                            let dh = data.display_handle.clone();
                            data.client_compositor_state(&client).blocker_cleared(data, &dh);
                            Ok(())
                        });
                        if res.is_ok() {
                            add_blocker(surface, blocker);
                        }
                    }
                }
            }
        });
    }

    fn commit(&mut self, surface: &WlSurface) {
        on_commit_buffer_handler::<Self>(surface);
        self.backend_data.early_import(surface);

        if !is_sync_subsurface(surface) {
            let mut root = surface.clone();
            while let Some(parent) = get_parent(&root) {
                root = parent;
            }
            if let Some(window) = self.window_for_surface(&root) {
                window.0.on_commit();
                if window.is_shell_surface() {
                    self.sync_blur_regions_from_disk();
                }

                if &root == surface {
                    let (buffer_offset, detached_null_buffer) = with_states(surface, |states| {
                        let mut attrs = states.cached_state.get::<SurfaceAttributes>();
                        let current = attrs.current();
                        let detached = matches!(current.buffer, Some(BufferAssignment::Removed));
                        (current.buffer_delta.take(), detached)
                    });

                    if detached_null_buffer {
                        // Client explicitly detached its buffer (e.g. close-to-tray hide).
                        // Reset initial_configure_sent so the client's next bufferless commit on show() receives configure.
                        with_states(surface, |states| {
                            if let Some(data) = states.data_map.get::<XdgToplevelSurfaceData>() {
                                data.lock().unwrap().initial_configure_sent = false;
                            }
                        });
                    }

                    if let Some(buffer_offset) = buffer_offset {
                        if let Some(current_loc) = self.space.element_location(&window) {
                            self.space.map_element(window, current_loc + buffer_offset, false);
                        }
                    }
                }
            }
        }
        self.popups.commit(surface);

        if matches!(&self.cursor_status, CursorImageStatus::Surface(cursor_surface) if cursor_surface == surface)
        {
            with_states(surface, |states| {
                let cursor_image_attributes = states.data_map.get::<CursorImageSurfaceData>();

                if let Some(mut cursor_image_attributes) =
                    cursor_image_attributes.map(|attrs| attrs.lock().unwrap())
                {
                    let buffer_delta = states
                        .cached_state
                        .get::<SurfaceAttributes>()
                        .current()
                        .buffer_delta
                        .take();
                    if let Some(buffer_delta) = buffer_delta {
                        tracing::trace!(hotspot = ?cursor_image_attributes.hotspot, ?buffer_delta, "decrementing cursor hotspot");
                        cursor_image_attributes.hotspot -= buffer_delta;
                    }
                }
            });
            let pointer_loc = self.pointer.current_location();
            let outputs: Vec<_> = self.space.outputs().cloned().collect();
            for output in outputs {
                if self.space.output_geometry(&output).is_some_and(|geo| geo.to_f64().contains(pointer_loc)) {
                    self.backend_data.request_redraw(&output, &self.handle);
                }
            }
        }

        if matches!(&self.dnd_icon, Some(icon) if &icon.surface == surface) {
            let dnd_icon = self.dnd_icon.as_mut().unwrap();
            with_states(&dnd_icon.surface, |states| {
                let buffer_delta = states
                    .cached_state
                    .get::<SurfaceAttributes>()
                    .current()
                    .buffer_delta
                    .take()
                    .unwrap_or_default();
                tracing::trace!(offset = ?dnd_icon.offset, ?buffer_delta, "moving dnd offset");
                dnd_icon.offset += buffer_delta;
            });
        }

        ensure_initial_configure(surface, &self.space, &mut self.popups)
    }
}

impl<BackendData: Backend> WlrLayerShellHandler for AnvilState<BackendData> {
    fn shell_state(&mut self) -> &mut WlrLayerShellState {
        &mut self.layer_shell_state
    }

    fn new_layer_surface(
        &mut self,
        surface: WlrLayerSurface,
        wl_output: Option<wl_output::WlOutput>,
        _layer: Layer,
        namespace: String,
    ) {
        let output = wl_output
            .as_ref()
            .and_then(Output::from_resource)
            .unwrap_or_else(|| self.space.outputs().next().unwrap().clone());
        let mut map = layer_map_for_output(&output);
        // Identify wallpaper by the client's executable, since mpvpaper's
        // layer namespace varies between versions and player options.
        let wallpaper = surface.wl_surface().client()
            .and_then(|client| client.get_credentials(&self.display_handle).ok())
            .and_then(|credentials| std::fs::read_link(format!("/proc/{}/exe", credentials.pid)).ok())
            .and_then(|path| path.file_name().map(|name| name.to_string_lossy().into_owned()))
            .is_some_and(|name| name == "mpvpaper");
        let namespace = if wallpaper { "mpvpaper".to_owned() } else { namespace };
        map.map_layer(&LayerSurface::new(surface, namespace)).unwrap();
    }

    fn layer_destroyed(&mut self, surface: WlrLayerSurface) {
        if let Some((mut map, layer)) = self.space.outputs().find_map(|o| {
            let map = layer_map_for_output(o);
            let layer = map
                .layers()
                .find(|&layer| layer.layer_surface() == &surface)
                .cloned();
            layer.map(|layer| (map, layer))
        }) {
            map.unmap_layer(&layer);
        }
    }
}

impl<BackendData: Backend> AnvilState<BackendData> {
    pub fn window_for_surface(&self, surface: &WlSurface) -> Option<WindowElement> {
        self.space
            .elements()
            .find(|window| window.wl_surface().map(|s| &*s == surface).unwrap_or(false))
            .cloned()
    }
}

#[derive(Default)]
pub struct SurfaceData {
    pub geometry: Option<Rectangle<i32, Logical>>,
    pub resize_state: ResizeState,
}

fn ensure_initial_configure(surface: &WlSurface, space: &Space<WindowElement>, popups: &mut PopupManager) {
    with_surface_tree_upward(
        surface,
        (),
        |_, _, _| TraversalAction::DoChildren(()),
        |_, states, _| {
            states
                .data_map
                .insert_if_missing(|| RefCell::new(SurfaceData::default()));
        },
        |_, _, _| true,
    );

    if let Some(window) = space
        .elements()
        .find(|window| window.wl_surface().map(|s| &*s == surface).unwrap_or(false))
        .cloned()
    {
        // send the initial configure if relevant
        #[cfg_attr(not(feature = "xwayland"), allow(irrefutable_let_patterns))]
        if let Some(toplevel) = window.0.toplevel() {
            let (initial_configure_sent, detached_now) = with_states(surface, |states| {
                let sent = states
                    .data_map
                    .get::<XdgToplevelSurfaceData>()
                    .unwrap()
                    .lock()
                    .unwrap()
                    .initial_configure_sent;
                let detached = matches!(
                    states.cached_state.get::<SurfaceAttributes>().current().buffer,
                    Some(BufferAssignment::Removed)
                );
                (sent, detached)
            });
            if !initial_configure_sent && !detached_now {
                toplevel.send_configure();
            }
        }

        with_states(surface, |states| {
            let mut data = states
                .data_map
                .get::<RefCell<SurfaceData>>()
                .unwrap()
                .borrow_mut();

            // Finish resizing.
            if let ResizeState::WaitingForCommit(_) = data.resize_state {
                data.resize_state = ResizeState::NotResizing;
            }
        });

        return;
    }

    if let Some(popup) = popups.find_popup(surface) {
        let popup = match popup {
            PopupKind::Xdg(ref popup) => popup,
            // Doesn't require configure
            PopupKind::InputMethod(ref _input_popup) => {
                return;
            }
        };

        if !popup.is_initial_configure_sent() {
            // NOTE: This should never fail as the initial configure is always
            // allowed.
            popup.send_configure().expect("initial configure failed");
        }

        return;
    };

    if let Some(output) = space.outputs().find(|o| {
        let map = layer_map_for_output(o);
        map.layer_for_surface(surface, WindowSurfaceType::TOPLEVEL)
            .is_some()
    }) {
        let initial_configure_sent = with_states(surface, |states| {
            states
                .data_map
                .get::<LayerSurfaceData>()
                .unwrap()
                .lock()
                .unwrap()
                .initial_configure_sent
        });

        let mut map = layer_map_for_output(output);

        // arrange the layers before sending the initial configure
        // to respect any size the client may have sent
        map.arrange();
        // send the initial configure if relevant
        if !initial_configure_sent {
            let layer = map
                .layer_for_surface(surface, WindowSurfaceType::TOPLEVEL)
                .unwrap();

            layer.layer_surface().send_configure();
        }
    };
}

fn place_new_window(
    space: &mut Space<WindowElement>,
    pointer_location: Point<f64, Logical>,
    window: &WindowElement,
    activate: bool,
) {
    // Center new windows on the output containing the pointer so newly launched
    // Avalonia shell surfaces remain fully visible in nested and DRM sessions.

    let visible = crate::state::pointer_outputs(space);
    let output = space
        .output_under(pointer_location)
        .find(|output| visible.contains(output))
        .or_else(|| visible.first())
        .cloned();
    let output_geometry = output
        .and_then(|o| {
            let geo = space.output_geometry(&o)?;
            let map = layer_map_for_output(&o);
            let zone = map.non_exclusive_zone();
            Some(Rectangle::new(geo.loc + zone.loc, zone.size))
        })
        .unwrap_or_else(|| Rectangle::from_size((800, 800).into()));

    let mut window_size = window.geometry().size;
    if window_size.w <= 1 || window_size.h <= 1 {
        window_size = Size::from((960.min(output_geometry.size.w), 640.min(output_geometry.size.h)));
    }

    // Give new applications a windowed initial configure. Bounds alone let
    // some clients choose the entire output even though the mapped location
    // was calculated for a 960x640 window. The desktop shell overrides this
    // size with its fullscreen configure in new_toplevel.
    #[allow(irrefutable_let_patterns)]
    if let Some(toplevel) = window.0.toplevel() {
        toplevel.with_pending_state(|state| {
            state.bounds = Some(output_geometry.size);
            state.size = Some(window_size);
        });
    }
    let mut x = output_geometry.loc.x + ((output_geometry.size.w - window_size.w) / 2).max(0);
    let mut y = output_geometry.loc.y + ((output_geometry.size.h - window_size.h) / 2).max(0);

    // If a Voltrix app just tore a tab off at the cursor, place the new window right at the release point
    // (clamped inside the output) instead of centering it; start_launch_animation consumes the file on first commit.
    if let Some(runtime) = std::env::var_os("XDG_RUNTIME_DIR") {
        let path = std::path::PathBuf::from(runtime).join("voltrix-morph-spawn");
        if let Ok(meta) = std::fs::metadata(&path) {
            let fresh = meta
                .modified()
                .ok()
                .and_then(|m| std::time::SystemTime::now().duration_since(m).ok())
                .map(|age| age < std::time::Duration::from_millis(2500))
                .unwrap_or(false);
            if fresh {
                if let Ok(text) = std::fs::read_to_string(&path) {
                    let mut parts = text.split_whitespace();
                    if let (Some(xs), Some(ys)) = (parts.next(), parts.next()) {
                        if let (Ok(cx), Ok(cy)) = (xs.parse::<i32>(), ys.parse::<i32>()) {
                            let min_x = output_geometry.loc.x + 60;
                            let max_x = (output_geometry.loc.x + output_geometry.size.w - window_size.w).max(min_x);
                            let min_y = output_geometry.loc.y;
                            let max_y = (output_geometry.loc.y + output_geometry.size.h - window_size.h).max(min_y);
                            x = (cx - 120).clamp(min_x, max_x);
                            y = (cy - 20).clamp(min_y, max_y);
                        }
                    }
                }
            }
        }
    }

    space.map_element(window.clone(), (x, y), activate);
}

pub fn fixup_positions(space: &mut Space<WindowElement>, pointer_location: Point<f64, Logical>) {
    // fixup outputs
    crate::state::apply_projection_layout(space, &crate::state::projection_mode());
    for output in space.outputs().cloned().collect::<Vec<_>>() {
        layer_map_for_output(&output).arrange();
    }

    // fixup windows
    let mut orphaned_windows = Vec::new();
    let outputs = crate::state::pointer_outputs(space)
        .iter()
        .flat_map(|o| {
            let geo = space.output_geometry(o)?;
            let map = layer_map_for_output(o);
            let zone = map.non_exclusive_zone();
            Some(Rectangle::new(geo.loc + zone.loc, zone.size))
        })
        .collect::<Vec<_>>();
    let mut shells = Vec::new();
    for window in space.elements() {
        if window.is_popup() { continue; }
        // Shell and lock windows belong to their own output and follow it.
        if window.is_shell_surface() || window.is_lockscreen() || window.is_session_selector() {
            if let Some(geometry) = window.shell_output().and_then(|output| space.output_geometry(&output)) {
                shells.push((window.clone(), geometry.loc));
            }
            continue;
        }
        let window_location = match space.element_location(window) {
            Some(loc) => loc,
            None => continue,
        };
        let geo_loc = window.bbox().loc + window_location;

        if !outputs.iter().any(|o_geo| o_geo.contains(geo_loc)) {
            orphaned_windows.push(window.clone());
        }
    }
    for (window, location) in shells { space.relocate_element(&window, location); }
    for window in orphaned_windows.into_iter() {
        place_new_window(space, pointer_location, &window, false);
        let output = space.element_location(&window)
            .and_then(|location| space.output_under(location.to_f64()).next().cloned());
        if let Some(output) = output {
            let mut decoration = window.decoration_state();
            if decoration.is_maximized { decoration.maximized_output = Some(output.name()); }
        }
    }
}
