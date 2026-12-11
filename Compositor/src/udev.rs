// Allow in this module because of existing usage
#![allow(clippy::uninlined_format_args)]
use std::{
    collections::hash_map::HashMap,
    env,
    io,
    ops::Not,
    path::Path,
    sync::{Mutex, Once, atomic::Ordering},
    time::{Duration, Instant},
};

use crate::{
    drawing::*,
    render::*,
    shell::WindowElement,
    state::{AnvilState, Backend, take_presentation_feedback, update_primary_scanout_output},
};
use crate::{
    shell::WindowRenderElement,
    state::{DndIcon, SurfaceDmabufFeedback},
};
use smithay::backend::drm::compositor::PrimaryPlaneElement;
#[cfg(feature = "egl")]
use smithay::backend::renderer::ImportEgl;
#[cfg(feature = "debug")]
use smithay::backend::renderer::{ImportMem, multigpu::MultiTexture};
use smithay::{
    backend::{
        SwapBuffersError,
        allocator::{
            Fourcc, Modifier,
            dmabuf::Dmabuf,
            format::FormatSet,
            gbm::{GbmAllocator, GbmBufferFlags, GbmDevice},
        },
        drm::{
            CreateDrmNodeError, DrmAccessError, DrmDevice, DrmDeviceFd, DrmError, DrmEvent, DrmEventMetadata,
            DrmEventTime, DrmNode, DrmSurface, GbmBufferedSurface, NodeType,
            compositor::{DrmCompositor, FrameFlags},
            exporter::gbm::GbmFramebufferExporter,
            output::{DrmOutput, DrmOutputManager, DrmOutputRenderElements},
        },
        egl::{self, EGLContext, EGLDevice, EGLDisplay, context::ContextPriority},
        input::InputEvent,
        libinput::{LibinputInputBackend, LibinputSessionInterface},
        renderer::{
            DebugFlags, ImportDma, ImportMemWl,
            damage::Error as OutputDamageTrackerError,
            element::{AsRenderElements, RenderElementStates, memory::MemoryRenderBuffer},
            gles::{Capability, GlesRenderer},
            multigpu::{GpuManager, MultiRenderer, gbm::GbmGlesBackend},
        },
        session::{
            Event as SessionEvent, Session,
            libseat::{self, LibSeatSession},
        },
        udev::{UdevBackend, UdevEvent, all_gpus, primary_gpu},
    },
    desktop::{
        space::{Space, SurfaceTree},
        utils::OutputPresentationFeedback,
    },
    input::{
        keyboard::LedState,
        pointer::{CursorIcon, CursorImageAttributes, CursorImageStatus},
    },
    output::{Mode as WlMode, Output, PhysicalProperties},
    reexports::{
        calloop::{
            EventLoop, RegistrationToken,
            timer::{TimeoutAction, Timer},
        },
        drm::{
            Device as _,
            control::{Device, ModeTypeFlags, connector, crtc},
        },
        input::{DeviceCapability, Libinput},
        rustix::fs::OFlags,
        wayland_protocols::wp::{
            linux_dmabuf::zv1::server::zwp_linux_dmabuf_feedback_v1,
            presentation_time::server::wp_presentation_feedback,
        },
        wayland_server::{Display, DisplayHandle, backend::GlobalId, protocol::wl_surface},
    },
    utils::{DeviceFd, IsAlive, Logical, Monotonic, Point, Scale, Time, Transform},
    wayland::{
        compositor,
        dmabuf::{DmabufFeedbackBuilder, DmabufGlobal, DmabufHandler, DmabufState, ImportNotifier},
        drm_lease::{
            DrmLease, DrmLeaseBuilder, DrmLeaseHandler, DrmLeaseRequest, DrmLeaseState, LeaseRejected,
        },
        drm_syncobj::{DrmSyncobjHandler, DrmSyncobjState, supports_syncobj_eventfd},
        presentation::Refresh,
    },
};
use smithay_drm_extras::{
    display_info,
    drm_scanner::{DrmScanEvent, DrmScanner},
};
use tracing::{debug, error, info, trace, warn};

// we cannot simply pick the first supported format of the intersection of *all* formats, because:
// - we do not want something like Abgr4444, which looses color information, if something better is available
// - some formats might perform terribly
// - we might need some work-arounds, if one supports modifiers, but the other does not
//
// So lets just pick `ARGB2101010` (10-bit) or `ARGB8888` (8-bit) for now, they are widely supported.
const SUPPORTED_FORMATS: &[Fourcc] = &[
    Fourcc::Abgr2101010,
    Fourcc::Argb2101010,
    Fourcc::Abgr8888,
    Fourcc::Argb8888,
];
const SUPPORTED_FORMATS_8BIT_ONLY: &[Fourcc] = &[Fourcc::Abgr8888, Fourcc::Argb8888];

type UdevRenderer<'a> = MultiRenderer<
    'a,
    'a,
    GbmGlesBackend<GlesRenderer, DrmDeviceFd>,
    GbmGlesBackend<GlesRenderer, DrmDeviceFd>,
>;

#[derive(Debug, PartialEq)]
struct UdevOutputId {
    device_id: DrmNode,
    crtc: crtc::Handle,
}

pub struct UdevData {
    pub session: Option<LibSeatSession>,
    pub seat_name: String,
    dh: DisplayHandle,
    dmabuf_state: Option<(DmabufState, DmabufGlobal)>,
    syncobj_state: Option<DrmSyncobjState>,
    primary_gpu: DrmNode,
    gpus: GpuManager<GbmGlesBackend<GlesRenderer, DrmDeviceFd>>,
    backends: HashMap<DrmNode, BackendData>,
    pointer_images: Vec<(xcursor::parser::Image, MemoryRenderBuffer)>,
    pointer_element: PointerElement,
    #[cfg(feature = "debug")]
    fps_texture: Option<MultiTexture>,
    pointer_image: crate::cursor::Cursor,
    debug_flags: DebugFlags,
    keyboards: Vec<smithay::reexports::input::Device>,
    input_devices: Vec<smithay::reexports::input::Device>,
    libinput_context: Option<Libinput>,
    session_token: Option<RegistrationToken>,
    libinput_token: Option<RegistrationToken>,
    udev_token: Option<RegistrationToken>,
    standby: bool,
    xwayland_started: bool,
}

impl UdevData {
    pub fn set_debug_flags(&mut self, flags: DebugFlags) {
        if self.debug_flags != flags {
            self.debug_flags = flags;

            for backend in self.backends.values_mut() {
                for surface in backend.surfaces.values_mut() {
                    surface.drm_output.set_debug_flags(flags);
                }
            }
        }
    }

    pub fn debug_flags(&self) -> DebugFlags {
        self.debug_flags
    }

    pub fn apply_input_device_policy(&mut self) {
        let policy = load_input_device_policy();
        let has_external_keyboard = self.input_devices.iter().any(is_external_keyboard);

        for device in self.input_devices.iter_mut() {
            let want_disabled = if is_builtin_touchpad(device) {
                matches!(policy.builtin_touchpad, InputDeviceMode::Disabled | InputDeviceMode::ForceDisabled)
            } else if is_builtin_keyboard(device) {
                match policy.builtin_keyboard {
                    InputDeviceMode::Enabled => false,
                    InputDeviceMode::Disabled => has_external_keyboard,
                    InputDeviceMode::ForceDisabled => true,
                }
            } else {
                continue;
            };

            let target = if want_disabled {
                smithay::reexports::input::SendEventsMode::DISABLED
            } else {
                smithay::reexports::input::SendEventsMode::ENABLED
            };
            if device.config_send_events_mode() != target {
                if let Err(err) = device.config_send_events_set_mode(target) {
                    warn!(device = %device.name(), ?target, ?err, "Could not update built-in input device mode");
                } else {
                    info!(device = %device.name(), ?target, "Updated built-in input device mode");
                }
            }
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum InputDeviceMode {
    Enabled,
    Disabled,
    ForceDisabled,
}

#[derive(Debug, Clone, Copy)]
struct InputDevicePolicy {
    builtin_keyboard: InputDeviceMode,
    builtin_touchpad: InputDeviceMode,
}

fn parse_input_device_mode(json: &str, key: &str) -> InputDeviceMode {
    let needle = format!("\"{key}\"");
    let Some(idx) = json.find(&needle) else { return InputDeviceMode::Enabled; };
    let rest = &json[idx + needle.len()..];
    let Some(colon) = rest.find(':') else { return InputDeviceMode::Enabled; };
    let after_colon = rest[colon + 1..].trim_start();
    let Some(stripped) = after_colon.strip_prefix('"') else { return InputDeviceMode::Enabled; };
    let Some(end) = stripped.find('"') else { return InputDeviceMode::Enabled; };
    match stripped[..end].trim().to_ascii_lowercase().as_str() {
        "disabled" | "disable" | "off" => InputDeviceMode::Disabled,
        "force_disabled" | "force-disabled" | "force_disable" | "force-disable" | "force" => InputDeviceMode::ForceDisabled,
        _ => InputDeviceMode::Enabled,
    }
}

fn load_input_device_policy() -> InputDevicePolicy {
    let base = std::env::var_os("XDG_CONFIG_HOME")
        .filter(|v| !v.is_empty())
        .map(std::path::PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|h| std::path::PathBuf::from(h).join(".config")));
    let Some(path) = base.map(|b| b.join("voltrix").join("input-devices.json")) else {
        return InputDevicePolicy {
            builtin_keyboard: InputDeviceMode::Enabled,
            builtin_touchpad: InputDeviceMode::Enabled,
        };
    };
    let Ok(text) = std::fs::read_to_string(path) else {
        return InputDevicePolicy {
            builtin_keyboard: InputDeviceMode::Enabled,
            builtin_touchpad: InputDeviceMode::Enabled,
        };
    };
    InputDevicePolicy {
        builtin_keyboard: parse_input_device_mode(&text, "builtin_keyboard"),
        builtin_touchpad: parse_input_device_mode(&text, "builtin_touchpad"),
    }
}

fn device_sysfs_bustype(device: &smithay::reexports::input::Device) -> Option<u16> {
    let sysname = device.sysname();
    let raw = std::fs::read_to_string(format!("/sys/class/input/{sysname}/device/id/bustype")).ok()?;
    u16::from_str_radix(raw.trim(), 16).ok()
}

fn device_is_usb_fixed(device: &smithay::reexports::input::Device) -> bool {
    let sysname = device.sysname();
    let Ok(mut cur) = std::fs::canonicalize(format!("/sys/class/input/{sysname}/device")) else {
        return false;
    };
    for _ in 0..8 {
        let rem = cur.join("removable");
        if let Ok(val) = std::fs::read_to_string(&rem) {
            return val.trim().eq_ignore_ascii_case("fixed");
        }
        if !cur.pop() {
            break;
        }
    }
    false
}

fn is_builtin_touchpad(device: &smithay::reexports::input::Device) -> bool {
    let name = device.name().to_ascii_lowercase();
    let bus = device_sysfs_bustype(device).unwrap_or(0);
    if device.config_tap_finger_count() > 0 {
        return matches!(bus, 0x0011 | 0x0018 | 0x0019 | 0x001c | 0x0000) || device_is_usb_fixed(device);
    }
    // Companion mouse node on an internal I2C/PS2/SPI touchpad controller (e.g. SYNA0001:00 ... Mouse).
    matches!(bus, 0x0011 | 0x0018 | 0x001c)
        && device.has_capability(DeviceCapability::Pointer)
        && (name.contains("touchpad")
            || name.contains("trackpad")
            || name.contains("synaptics")
            || name.contains("syna")
            || name.contains("elan")
            || name.contains("alps")
            || name.contains("bcm5974"))
}

fn is_builtin_keyboard(device: &smithay::reexports::input::Device) -> bool {
    if !device.has_capability(DeviceCapability::Keyboard) || is_builtin_touchpad(device) {
        return false;
    }
    let name = device.name().to_ascii_lowercase();
    let bus = device_sysfs_bustype(device).unwrap_or(0);
    // Internal PS/2 (i8042), I2C, or SPI keyboards (e.g. "AT Translated Set 2 keyboard").
    if matches!(bus, 0x0011 | 0x0018 | 0x001c) {
        return true;
    }
    if name.contains("at translated set 2") || name.contains("internal keyboard") || name.contains("apple internal") {
        return true;
    }
    // Internal USB-attached laptop keyboard MCUs (e.g. Lenovo ITE Device(8295/8176) Keyboard) marked fixed.
    if bus == 0x0003 && (name.contains("ite device") || device_is_usb_fixed(device)) {
        return true;
    }
    false
}

fn is_external_keyboard(device: &smithay::reexports::input::Device) -> bool {
    if !device.has_capability(DeviceCapability::Keyboard) || is_builtin_keyboard(device) || is_builtin_touchpad(device) {
        return false;
    }
    let name = device.name().to_ascii_lowercase();
    if name.contains("power button")
        || name.contains("sleep button")
        || name.contains("lid switch")
        || name.contains("video bus")
        || name.contains("extra buttons")
        || name.contains("wireless hotkeys")
        || name.contains("wmi hotkeys")
    {
        return false;
    }
    let bus = device_sysfs_bustype(device).unwrap_or(0);
    matches!(bus, 0x0003 | 0x0005 | 0x0006)
}

impl DmabufHandler for AnvilState<UdevData> {
    fn dmabuf_state(&mut self) -> &mut DmabufState {
        &mut self.backend_data.dmabuf_state.as_mut().unwrap().0
    }

    fn dmabuf_imported(&mut self, _global: &DmabufGlobal, dmabuf: Dmabuf, notifier: ImportNotifier) {
        let primary = self.backend_data.primary_gpu;
        if self
            .backend_data
            .gpus
            .single_renderer(&primary)
            .and_then(|mut renderer| renderer.import_dmabuf(&dmabuf, None))
            .is_ok()
        {
            if dmabuf.node().is_none() {
                dmabuf.set_node(primary);
            }
            let _ = notifier.successful::<AnvilState<UdevData>>();
            return;
        }
        // On hybrid-GPU laptops (e.g. Intel primary + NVIDIA discrete), a client rendering on the
        // discrete GPU (such as EffectCraft on RTX 4060 Vulkan) may export DMA-BUFs with discrete-GPU
        // modifiers that the integrated primary GPU cannot directly import. Try every other initialized
        // GPU render node so GpuManager can route cross-GPU transfers cleanly.
        let secondary_nodes: Vec<DrmNode> = self
            .backend_data
            .backends
            .values()
            .filter_map(|backend| backend.render_node)
            .filter(|node| *node != primary)
            .collect();
        for node in secondary_nodes {
            if self
                .backend_data
                .gpus
                .single_renderer(&node)
                .and_then(|mut renderer| renderer.import_dmabuf(&dmabuf, None))
                .is_ok()
            {
                if dmabuf.node().is_none() {
                    dmabuf.set_node(node);
                }
                let _ = notifier.successful::<AnvilState<UdevData>>();
                return;
            }
        }
        notifier.failed();
    }
}

impl Backend for UdevData {
    const HAS_RELATIVE_MOTION: bool = true;
    const HAS_GESTURES: bool = true;

    fn seat_name(&self) -> String {
        self.seat_name.clone()
    }

    fn reset_buffers(&mut self, output: &Output) {
        if let Some(id) = output.user_data().get::<UdevOutputId>() {
            if let Some(gpu) = self.backends.get_mut(&id.device_id) {
                if let Some(surface) = gpu.surfaces.get_mut(&id.crtc) {
                    surface.drm_output.reset_buffers();
                }
            }
        }
    }

    fn request_redraw(
        &mut self,
        output: &Output,
        handle: &smithay::reexports::calloop::LoopHandle<'static, AnvilState<Self>>,
    ) {
        let Some(id) = output.user_data().get::<UdevOutputId>() else { return; };
        let device_id = id.device_id;
        let crtc = id.crtc;
        self.reset_buffers(output);
        if let Some(surface) = self.backends.get_mut(&device_id).and_then(|backend| backend.surfaces.get_mut(&crtc)) {
            if let Some(token) = surface.repaint_timer.take() { handle.remove(token); }
        } else {
            return;
        }
        let token = handle.insert_source(Timer::immediate(), move |_, _, data| {
            if let Some(surface) = data.backend_data.backends.get_mut(&device_id)
                .and_then(|backend| backend.surfaces.get_mut(&crtc))
            {
                surface.repaint_timer = None;
            }
            let frame_target = data.clock.now();
            data.render(device_id, Some(crtc), frame_target);
            TimeoutAction::Drop
        }).ok();
        if let Some(token) = token {
            if let Some(surface) = self.backends.get_mut(&device_id).and_then(|backend| backend.surfaces.get_mut(&crtc)) {
                surface.repaint_timer = Some(token);
            }
        }
    }

    fn early_import(&mut self, surface: &wl_surface::WlSurface) {
        if let Err(err) = self.gpus.early_import(self.primary_gpu, surface) {
            warn!("Early buffer import failed: {}", err);
        }
    }

    fn update_led_state(&mut self, led_state: LedState) {
        for keyboard in self.keyboards.iter_mut() {
            keyboard.led_update(led_state.into());
        }
    }

    fn reload_cursor(&mut self) {
        self.pointer_image.reload();
        self.pointer_images.clear();
    }

    fn reload_input_devices(&mut self) {
        self.apply_input_device_policy();
    }

    fn is_standby(&self) -> bool {
        self.standby
    }

    fn enter_standby(state: &mut AnvilState<Self>) -> bool {
        enter_udev_standby(state)
    }

    fn activate_standby(state: &mut AnvilState<Self>) -> bool {
        activate_udev_seat(state)
    }
}

pub fn run_udev() {
    let mut event_loop = EventLoop::try_new().unwrap();
    let display = Display::new().unwrap();
    let mut display_handle = display.handle();
    let start_standby = std::env::args().any(|arg| arg == "--standby");
    let seat_name = std::env::var("XDG_SEAT").unwrap_or_else(|_| "seat0".to_string());

    /*
     * Initialize the compositor
     */
    let primary_gpu = if let Ok(var) = std::env::var("VOLTRIX_DRM_DEVICE") {
        DrmNode::from_path(var).expect("Invalid drm device path")
    } else {
        primary_gpu(&seat_name)
            .unwrap()
            .and_then(|x| DrmNode::from_path(x).ok()?.node_with_type(NodeType::Render)?.ok())
            .unwrap_or_else(|| {
                all_gpus(&seat_name)
                    .unwrap()
                    .into_iter()
                    .find_map(|x| DrmNode::from_path(x).ok())
                    .expect("No GPU!")
            })
    };
    info!(standby = start_standby, "Using {} as primary gpu.", primary_gpu);

    let mut gbm_backend = GbmGlesBackend::with_factory(|display| {
        let context = EGLContext::new_with_priority(display, ContextPriority::RealTime)?;
        let mut capabilities = unsafe { GlesRenderer::supported_capabilities(&context)? };
        if std::env::var("VOLTRIX_GLES_DISABLE_INSTANCING").is_ok() {
            capabilities.retain(|capability| *capability != Capability::Instancing);
        }
        Ok(unsafe { GlesRenderer::with_capabilities(context, capabilities)? })
    });
    // Include SCANOUT alongside RENDERING (with `backend_gbm_has_create_with_modifiers2`) so
    // Intel `i915` Linear cross-GPU shadow DMA-BUFs are 256-byte stride-aligned; without SCANOUT,
    // Intel allocates tightly packed 4-byte strides that NVIDIA `EGL_LINUX_DMA_BUF_EXT` samples
    // with a 64-byte-aligned pitch, shearing resized non-16px-aligned windows on Monitor 2.
    gbm_backend.set_allocator_flags(GbmBufferFlags::RENDERING | GbmBufferFlags::SCANOUT);
    let gpus = GpuManager::new(gbm_backend).unwrap();

    let data = UdevData {
        dh: display_handle.clone(),
        dmabuf_state: None,
        syncobj_state: None,
        session: None,
        seat_name,
        primary_gpu,
        gpus,
        backends: HashMap::new(),
        pointer_image: crate::cursor::Cursor::load(),
        pointer_images: Vec::new(),
        pointer_element: PointerElement::default(),
        #[cfg(feature = "debug")]
        fps_texture: None,
        debug_flags: DebugFlags::empty(),
        keyboards: Vec::new(),
        input_devices: Vec::new(),
        libinput_context: None,
        session_token: None,
        libinput_token: None,
        udev_token: None,
        standby: start_standby,
        xwayland_started: false,
    };
    let mut state = AnvilState::init(display, event_loop.handle(), data, true);

    #[cfg(feature = "libei")]
    crate::libei::listen_eis(&event_loop.handle());

    if !start_standby && !activate_udev_seat(&mut state) {
        error!("Could not initialize active udev seat");
        return;
    }

    /*
     * And run our loop
     */

    let watchdog = crate::stall_watchdog::StallWatchdog::start();
    while state.running.load(Ordering::SeqCst) {
        watchdog.beat();
        let result = event_loop.dispatch(Some(Duration::from_millis(16)), &mut state);
        if result.is_err() {
            state.running.store(false, Ordering::SeqCst);
        } else {
            state.publish_recovery_status(false);
            crate::shell::refresh_maximized_spacing(&mut state.space);
            state.space.refresh();
            state.popups.cleanup();
            display_handle.flush_clients().unwrap();
        }
    }
}

fn enter_udev_standby(state: &mut AnvilState<UdevData>) -> bool {
    if state.backend_data.standby {
        return true;
    }
    if let Some(token) = state.backend_data.libinput_token.take() {
        state.handle.remove(token);
    }
    if let Some(token) = state.backend_data.udev_token.take() {
        state.handle.remove(token);
    }
    if let Some(token) = state.backend_data.session_token.take() {
        state.handle.remove(token);
    }
    if let Some(libinput_context) = state.backend_data.libinput_context.take() {
        libinput_context.suspend();
    }
    for backend in state.backend_data.backends.values_mut() {
        backend.drm_output_manager.pause();
        backend.active_leases.clear();
        if let Some(lease_global) = backend.leasing_global.as_mut() {
            lease_global.suspend();
        }
    }
    state.backend_data.session = None;
    state.backend_data.standby = true;
    info!("Compositor entered standby mode");
    true
}

fn activate_udev_seat(state: &mut AnvilState<UdevData>) -> bool {
    if state.backend_data.session.is_some() && !state.backend_data.standby {
        return true;
    }

    let (session, notifier) = match LibSeatSession::new() {
        Ok(ret) => ret,
        Err(err) => {
            error!("Could not initialize a session: {}", err);
            return false;
        }
    };
    state.backend_data.seat_name = session.seat();
    state.backend_data.session = Some(session.clone());

    let udev_backend = match UdevBackend::new(&state.backend_data.seat_name) {
        Ok(ret) => ret,
        Err(err) => {
            error!(error = ?err, "Failed to initialize udev backend");
            state.backend_data.session = None;
            return false;
        }
    };

    let mut libinput_context = Libinput::new_with_udev::<LibinputSessionInterface<LibSeatSession>>(
        session.into(),
    );
    if let Err(err) = libinput_context.udev_assign_seat(&state.backend_data.seat_name) {
        error!(?err, "Failed to assign libinput seat");
        state.backend_data.session = None;
        return false;
    }
    state.backend_data.libinput_context = Some(libinput_context.clone());
    let libinput_backend = LibinputInputBackend::new(libinput_context.clone());

    let libinput_token = state
        .handle
        .insert_source(libinput_backend, move |mut event, _, data| {
            let dh = data.backend_data.dh.clone();
            if let InputEvent::DeviceAdded { device } = &mut event {
                if device.config_tap_finger_count() > 0 {
                    if let Err(error) = device.config_tap_set_enabled(true) {
                        warn!(device = %device.name(), ?error, "Could not enable touchpad tap-to-click");
                    } else {
                        info!(device = %device.name(), "Enabled touchpad tap-to-click");
                    }
                }
                if device.has_capability(DeviceCapability::Keyboard) {
                    if let Some(led_state) = data.seat.get_keyboard().map(|keyboard| keyboard.led_state()) {
                        device.led_update(led_state.into());
                    }
                    data.backend_data.keyboards.push(device.clone());
                }
                data.backend_data.input_devices.push(device.clone());
                data.backend_data.apply_input_device_policy();
            } else if let InputEvent::DeviceRemoved { ref device } = event {
                if device.has_capability(DeviceCapability::Keyboard) {
                    data.backend_data.keyboards.retain(|item| item != device);
                }
                data.backend_data.input_devices.retain(|item| item != device);
                data.backend_data.apply_input_device_policy();
            }

            data.process_input_event(&dh, event)
        })
        .unwrap();
    state.backend_data.libinput_token = Some(libinput_token);

    // Refresh-rate requests (LWT, settings) arrive through ~/.config/voltrix/display.json.
    let mut last_display_config = display_config_stamp();
    let _ = state.handle.insert_source(
        smithay::reexports::calloop::timer::Timer::from_duration(std::time::Duration::from_secs(2)),
        move |_, _, state| {
            let stamp = display_config_stamp();
            if stamp != last_display_config {
                last_display_config = stamp;
                state.apply_panel_refresh();
            }
            smithay::reexports::calloop::timer::TimeoutAction::ToDuration(std::time::Duration::from_secs(2))
        },
    );

    let mut libinput_for_session = libinput_context;
    let session_token = state
        .handle
        .insert_source(notifier, move |event, &mut (), data| match event {
            SessionEvent::PauseSession => {
                libinput_for_session.suspend();
                info!("pausing session");
                crate::audio_guard::session_paused();

                for backend in data.backend_data.backends.values_mut() {
                    backend.drm_output_manager.pause();
                    backend.active_leases.clear();
                    if let Some(lease_global) = backend.leasing_global.as_mut() {
                        lease_global.suspend();
                    }
                }
            }
            SessionEvent::ActivateSession => {
                info!("resuming session");
                crate::audio_guard::session_resumed();

                let outputs = data.space.outputs().cloned().collect::<Vec<_>>();
                for output in &outputs {
                    data.backend_data.reset_buffers(output);
                }

                if let Err(err) = libinput_for_session.resume() {
                    error!("Failed to resume libinput context: {:?}", err);
                }
                data.backend_data.apply_input_device_policy();
                for (node, backend) in data
                    .backend_data
                    .backends
                    .iter_mut()
                    .map(|(handle, backend)| (*handle, backend))
                {
                    backend
                        .drm_output_manager
                        .lock()
                        .activate(false)
                        .expect("failed to activate drm backend");
                    if let Some(lease_global) = backend.leasing_global.as_mut() {
                        lease_global.resume::<AnvilState<UdevData>>();
                    }
                    data.handle
                        .insert_idle(move |data| data.render(node, None, data.clock.now()));
                }
            }
        })
        .unwrap();
    state.backend_data.session_token = Some(session_token);

    // Rebuild audio if a session handoff left PipeWire without sound-device access.
    crate::audio_guard::startup();

    let primary_gpu = state.backend_data.primary_gpu;
    if state.backend_data.backends.is_empty() {
        let primary_node = primary_gpu
            .node_with_type(NodeType::Primary)
            .and_then(|node| node.ok());
        let primary_device = udev_backend.device_list().find(|(device_id, _)| {
            primary_node
                .map(|primary_node| *device_id == primary_node.dev_id())
                .unwrap_or(false)
                || *device_id == primary_gpu.dev_id()
        });

        if let Some((device_id, path)) = primary_device {
            let node = DrmNode::from_dev_id(device_id).expect("failed to get primary node");
            state
                .device_added(node, path)
                .expect("failed to initialize primary node");
        }

        let primary_device_id = primary_device.map(|(device_id, _)| device_id);
        for (device_id, path) in udev_backend.device_list() {
            if Some(device_id) == primary_device_id {
                continue;
            }

            if let Err(err) = DrmNode::from_dev_id(device_id)
                .map_err(DeviceAddError::DrmNode)
                .and_then(|node| state.device_added(node, path))
            {
                error!("Skipping device {device_id}: {err}");
            }
        }

        state.shm_state.update_formats(
            state
                .backend_data
                .gpus
                .single_renderer(&primary_gpu)
                .unwrap()
                .shm_formats(),
        );

        let dh = state.backend_data.dh.clone();

        #[cfg_attr(not(feature = "egl"), allow(unused_mut))]
        let mut renderer = state.backend_data.gpus.single_renderer(&primary_gpu).unwrap();

        #[cfg(feature = "debug")]
        {
            #[allow(deprecated)]
            let fps_image =
                image::io::Reader::with_format(std::io::Cursor::new(FPS_NUMBERS_PNG), image::ImageFormat::Png)
                    .decode()
                    .unwrap();
            let fps_texture = renderer
                .import_memory(
                    &fps_image.to_rgba8(),
                    Fourcc::Abgr8888,
                    (fps_image.width() as i32, fps_image.height() as i32).into(),
                    false,
                )
                .expect("Unable to upload FPS texture");

            for backend in state.backend_data.backends.values_mut() {
                for surface in backend.surfaces.values_mut() {
                    surface.fps_element = Some(FpsElement::new(fps_texture.clone()));
                }
            }
            state.backend_data.fps_texture = Some(fps_texture);
        }

        #[cfg(feature = "egl")]
        {
            info!(?primary_gpu, "Trying to initialize EGL Hardware Acceleration",);
            match renderer.bind_wl_display(&dh) {
                Ok(_) => info!("EGL hardware-acceleration enabled"),
                Err(err) => info!(?err, "Failed to initialize EGL hardware-acceleration"),
            }
        }

        let dmabuf_formats = renderer.dmabuf_formats();
        let default_feedback = DmabufFeedbackBuilder::new(primary_gpu.dev_id(), dmabuf_formats)
            .build()
            .unwrap();
        let mut dmabuf_state = DmabufState::new();
        let global = dmabuf_state
            .create_global_with_default_feedback::<AnvilState<UdevData>>(&dh, &default_feedback);
        state.backend_data.dmabuf_state = Some((dmabuf_state, global));

        let gpus = &mut state.backend_data.gpus;
        state
            .backend_data
            .backends
            .iter_mut()
            .for_each(|(node, backend_data)| {
                backend_data.surfaces.values_mut().for_each(|surface_data| {
                    surface_data.dmabuf_feedback = surface_data.dmabuf_feedback.take().or_else(|| {
                        surface_data.drm_output.with_compositor(|compositor| {
                            get_surface_dmabuf_feedback(
                                primary_gpu,
                                surface_data.render_node,
                                *node,
                                gpus,
                                compositor.surface(),
                            )
                        })
                    });
                });
            });

        if state.backend_data.syncobj_state.is_none() {
            if let Some(primary_node) = primary_gpu
                .node_with_type(NodeType::Primary)
                .and_then(|x| x.ok())
            {
                if let Some(backend) = state.backend_data.backends.get(&primary_node) {
                    let import_device = backend.drm_output_manager.device().device_fd().clone();
                    if supports_syncobj_eventfd(&import_device) {
                        let syncobj_state =
                            DrmSyncobjState::new::<AnvilState<UdevData>>(&state.display_handle, import_device);
                        state.backend_data.syncobj_state = Some(syncobj_state);
                    }
                }
            }
        }
    } else {
        let outputs = state.space.outputs().cloned().collect::<Vec<_>>();
        for output in &outputs {
            state.backend_data.reset_buffers(output);
        }
        for (node, backend) in state
            .backend_data
            .backends
            .iter_mut()
            .map(|(handle, backend)| (*handle, backend))
        {
            if let Err(err) = backend.drm_output_manager.lock().activate(false) {
                error!(?err, "failed to activate drm backend");
            }
            if let Some(lease_global) = backend.leasing_global.as_mut() {
                lease_global.resume::<AnvilState<UdevData>>();
            }
            let node = node;
            state
                .handle
                .insert_idle(move |data| data.render(node, None, data.clock.now()));
        }
    }

    let udev_token = state
        .handle
        .insert_source(udev_backend, move |event, _, data| match event {
            UdevEvent::Added { device_id, path } => {
                if let Err(err) = DrmNode::from_dev_id(device_id)
                    .map_err(DeviceAddError::DrmNode)
                    .and_then(|node| data.device_added(node, &path))
                {
                    error!("Skipping device {device_id}: {err}");
                }
            }
            UdevEvent::Changed { device_id } => {
                if let Ok(node) = DrmNode::from_dev_id(device_id) {
                    data.device_changed(node)
                }
            }
            UdevEvent::Removed { device_id } => {
                if let Ok(node) = DrmNode::from_dev_id(device_id) {
                    data.device_removed(node)
                }
            }
        })
        .unwrap();
    state.backend_data.udev_token = Some(udev_token);
    state.backend_data.standby = false;
    state.publish_recovery_status(true);

    // Start XWayland only after the seat is active and EGL/dmabuf/syncobj Wayland globals are registered;
    // spawning XWayland in --standby before DRM/dmabuf exist made XWayland fail glamor ("GBM Wayland interfaces
    // not available") and fall back permanently to software llvmpipe/DRISWRAST, breaking WebGL in X11/Electron apps.
    #[cfg(feature = "xwayland")]
    if !state.backend_data.xwayland_started {
        state.backend_data.xwayland_started = true;
        state.start_xwayland();
    }

    let outputs = state.space.outputs().cloned().collect::<Vec<_>>();
    for output in &outputs {
        state.backend_data.request_redraw(output, &state.handle);
    }
    info!("Compositor seat activated");
    true
}

impl DrmLeaseHandler for AnvilState<UdevData> {
    fn drm_lease_state(&mut self, node: DrmNode) -> &mut DrmLeaseState {
        self.backend_data
            .backends
            .get_mut(&node)
            .unwrap()
            .leasing_global
            .as_mut()
            .unwrap()
    }

    fn lease_request(
        &mut self,
        node: DrmNode,
        request: DrmLeaseRequest,
    ) -> Result<DrmLeaseBuilder, LeaseRejected> {
        let backend = self
            .backend_data
            .backends
            .get(&node)
            .ok_or(LeaseRejected::default())?;

        let drm_device = backend.drm_output_manager.device();
        let mut builder = DrmLeaseBuilder::new(drm_device);
        for conn in request.connectors {
            if let Some((_, crtc)) = backend
                .non_desktop_connectors
                .iter()
                .find(|(handle, _)| *handle == conn)
            {
                builder.add_connector(conn);
                builder.add_crtc(*crtc);
                let planes = drm_device.planes(crtc).map_err(LeaseRejected::with_cause)?;
                let (primary_plane, primary_plane_claim) = planes
                    .primary
                    .iter()
                    .find_map(|plane| {
                        drm_device
                            .claim_plane(plane.handle, *crtc)
                            .map(|claim| (plane, claim))
                    })
                    .ok_or_else(LeaseRejected::default)?;
                builder.add_plane(primary_plane.handle, primary_plane_claim);
                if let Some((cursor, claim)) = planes.cursor.iter().find_map(|plane| {
                    drm_device
                        .claim_plane(plane.handle, *crtc)
                        .map(|claim| (plane, claim))
                }) {
                    builder.add_plane(cursor.handle, claim);
                }
            } else {
                tracing::warn!(?conn, "Lease requested for desktop connector, denying request");
                return Err(LeaseRejected::default());
            }
        }

        Ok(builder)
    }

    fn new_active_lease(&mut self, node: DrmNode, lease: DrmLease) {
        let backend = self.backend_data.backends.get_mut(&node).unwrap();
        backend.active_leases.push(lease);
    }

    fn lease_destroyed(&mut self, node: DrmNode, lease: u32) {
        let backend = self.backend_data.backends.get_mut(&node).unwrap();
        backend.active_leases.retain(|l| l.id() != lease);
    }
}

impl DrmSyncobjHandler for AnvilState<UdevData> {
    fn drm_syncobj_state(&mut self) -> Option<&mut DrmSyncobjState> {
        self.backend_data.syncobj_state.as_mut()
    }
}

pub type RenderSurface = GbmBufferedSurface<GbmAllocator<DrmDeviceFd>, Option<OutputPresentationFeedback>>;

pub type GbmDrmCompositor = DrmCompositor<
    GbmAllocator<DrmDeviceFd>,
    GbmDevice<DrmDeviceFd>,
    Option<OutputPresentationFeedback>,
    DrmDeviceFd,
>;

struct SurfaceData {
    dh: DisplayHandle,
    device_id: DrmNode,
    render_node: Option<DrmNode>,
    output: Output,
    global: Option<GlobalId>,
    drm_output: DrmOutput<
        GbmAllocator<DrmDeviceFd>,
        GbmFramebufferExporter<DrmDeviceFd>,
        Option<OutputPresentationFeedback>,
        DrmDeviceFd,
    >,
    disable_direct_scanout: bool,
    #[cfg(feature = "debug")]
    fps: fps_ticker::Fps,
    #[cfg(feature = "debug")]
    fps_element: Option<FpsElement<MultiTexture>>,
    dmabuf_feedback: Option<SurfaceDmabufFeedback>,
    last_presentation_time: Option<Time<Monotonic>>,
    vblank_throttle_timer: Option<RegistrationToken>,
    repaint_timer: Option<RegistrationToken>,
    needs_render_sync: bool,
    render_driver: String,
    first_frame_logged: bool,
    debug_present: bool,
    render_calls_since_vblank: u32,
    /// The internal panel's connector modes, for refresh-rate switching; empty for other outputs.
    panel_modes: Vec<smithay::reexports::drm::control::Mode>,
}

impl Drop for SurfaceData {
    fn drop(&mut self) {
        self.output.leave_all();
        if let Some(global) = self.global.take() {
            self.dh.remove_global::<AnvilState<UdevData>>(global);
        }
    }
}

struct BackendData {
    surfaces: HashMap<crtc::Handle, SurfaceData>,
    non_desktop_connectors: Vec<(connector::Handle, crtc::Handle)>,
    leasing_global: Option<DrmLeaseState>,
    active_leases: Vec<DrmLease>,
    drm_output_manager: DrmOutputManager<
        GbmAllocator<DrmDeviceFd>,
        GbmFramebufferExporter<DrmDeviceFd>,
        Option<OutputPresentationFeedback>,
        DrmDeviceFd,
    >,
    drm_scanner: DrmScanner,
    render_node: Option<DrmNode>,
    registration_token: RegistrationToken,
}

#[derive(Debug, thiserror::Error)]
enum DeviceAddError {
    #[error("Failed to open device using libseat: {0}")]
    DeviceOpen(libseat::Error),
    #[error("Failed to initialize drm device: {0}")]
    DrmDevice(DrmError),
    #[error("Failed to initialize gbm device: {0}")]
    GbmDevice(std::io::Error),
    #[error("Failed to access drm node: {0}")]
    DrmNode(CreateDrmNodeError),
    #[error("Failed to add device to GpuManager: {0}")]
    AddNode(egl::Error),
    #[error("The device has no render node")]
    NoRenderNode,
    #[error("Primary GPU is missing")]
    PrimaryGpuMissing,
}

fn get_surface_dmabuf_feedback(
    primary_gpu: DrmNode,
    render_node: Option<DrmNode>,
    scanout_node: DrmNode,
    gpus: &mut GpuManager<GbmGlesBackend<GlesRenderer, DrmDeviceFd>>,
    surface: &DrmSurface,
) -> Option<SurfaceDmabufFeedback> {
    let primary_formats = gpus.single_renderer(&primary_gpu).ok()?.dmabuf_formats();
    let render_formats = if let Some(render_node) = render_node {
        gpus.single_renderer(&render_node).ok()?.dmabuf_formats()
    } else {
        FormatSet::default()
    };

    let all_render_formats = primary_formats
        .iter()
        .chain(render_formats.iter())
        .copied()
        .collect::<FormatSet>();

    let planes = surface.planes().clone();

    // We limit the scan-out tranche to formats we can also render from
    // so that there is always a fallback render path available in case
    // the supplied buffer can not be scanned out directly
    let planes_formats = surface
        .plane_info()
        .formats
        .iter()
        .copied()
        .chain(planes.overlay.into_iter().flat_map(|p| p.formats))
        .collect::<FormatSet>()
        .intersection(&all_render_formats)
        .copied()
        .collect::<FormatSet>();

    let builder = DmabufFeedbackBuilder::new(primary_gpu.dev_id(), primary_formats);
    let render_feedback = if let Some(render_node) = render_node {
        builder
            .clone()
            .add_preference_tranche(
                render_node.dev_id(),
                zwp_linux_dmabuf_feedback_v1::TrancheFlags::Sampling,
                render_formats.clone(),
                3u32..=6,
            )
            .build()
            .unwrap()
    } else {
        builder.clone().build().unwrap()
    };

    let scanout_feedback = builder
        .add_preference_tranche(
            surface.device_fd().dev_id().unwrap(),
            zwp_linux_dmabuf_feedback_v1::TrancheFlags::Scanout,
            planes_formats,
            4u32..=6,
        )
        .add_preference_tranche(
            scanout_node.dev_id(),
            zwp_linux_dmabuf_feedback_v1::TrancheFlags::Sampling,
            render_formats,
            4u32..=6,
        )
        .build()
        .unwrap();

    Some(SurfaceDmabufFeedback {
        render_feedback,
        scanout_feedback,
    })
}

impl AnvilState<UdevData> {
    fn device_added(&mut self, node: DrmNode, path: &Path) -> Result<(), DeviceAddError> {
        // Try to open the device
        let Some(session) = self.backend_data.session.as_mut() else {
            return Err(DeviceAddError::NoRenderNode);
        };
        let fd = session
            .open(
                path,
                OFlags::RDWR | OFlags::CLOEXEC | OFlags::NOCTTY | OFlags::NONBLOCK,
            )
            .map_err(DeviceAddError::DeviceOpen)?;

        let fd = DrmDeviceFd::new(DeviceFd::from(fd));

        let (drm, notifier) = DrmDevice::new(fd.clone(), true).map_err(DeviceAddError::DrmDevice)?;
        let gbm = GbmDevice::new(fd).map_err(DeviceAddError::GbmDevice)?;

        let registration_token = self
            .handle
            .insert_source(
                notifier,
                move |event, metadata, data: &mut AnvilState<_>| match event {
                    DrmEvent::VBlank(crtc) => {
                        profiling::scope!("vblank", &format!("{crtc:?}"));
                        data.frame_finish(node, crtc, metadata);
                    }
                    DrmEvent::Error(error) => {
                        error!("{:?}", error);
                    }
                },
            )
            .unwrap();

        let mut try_initialize_gpu = || {
            let display = unsafe { EGLDisplay::new(gbm.clone()).map_err(DeviceAddError::AddNode)? };
            let egl_device = EGLDevice::device_for_display(&display).map_err(DeviceAddError::AddNode)?;

            if egl_device.is_software() {
                return Err(DeviceAddError::NoRenderNode);
            }

            let render_node = egl_device.try_get_render_node().ok().flatten().unwrap_or(node);
            self.backend_data
                .gpus
                .as_mut()
                .add_node(render_node, gbm.clone())
                .map_err(DeviceAddError::AddNode)?;

            std::result::Result::<DrmNode, DeviceAddError>::Ok(render_node)
        };

        let render_node = try_initialize_gpu()
            .inspect_err(|err| {
                warn!(?err, "failed to initialize gpu");
            })
            .ok();

        let allocator = render_node
            .is_some()
            .then(|| GbmAllocator::new(gbm.clone(), GbmBufferFlags::RENDERING | GbmBufferFlags::SCANOUT))
            .or_else(|| {
                self.backend_data
                    .backends
                    .get(&self.backend_data.primary_gpu)
                    .or_else(|| {
                        self.backend_data
                            .backends
                            .values()
                            .find(|backend| backend.render_node == Some(self.backend_data.primary_gpu))
                    })
                    .map(|backend| backend.drm_output_manager.allocator().clone())
            })
            .ok_or(DeviceAddError::PrimaryGpuMissing)?;

        let framebuffer_exporter = GbmFramebufferExporter::new(gbm.clone(), render_node.into());

        let color_formats = if std::env::var("VOLTRIX_DISABLE_10BIT").is_ok() {
            SUPPORTED_FORMATS_8BIT_ONLY
        } else {
            SUPPORTED_FORMATS
        };
        let mut renderer = self
            .backend_data
            .gpus
            .single_renderer(&render_node.unwrap_or(self.backend_data.primary_gpu))
            .unwrap();
        // Include implicit-modifier fallback (Modifier::Invalid) so secondary/NVIDIA DRM outputs
        // where atomic modeset rejects Modifier::Linear with EINVAL can fall back cleanly.
        let render_formats = renderer
            .as_mut()
            .egl_context()
            .dmabuf_render_formats()
            .iter()
            .filter(|format| {
                render_node.is_some()
                    || format.modifier == Modifier::Linear
                    || format.modifier == Modifier::Invalid
            })
            .copied()
            .chain(color_formats.iter().map(|&code| smithay::backend::allocator::Format {
                code,
                modifier: Modifier::Invalid,
            }))
            .collect::<FormatSet>();

        let drm_output_manager = DrmOutputManager::new(
            drm,
            allocator,
            framebuffer_exporter,
            Some(gbm),
            color_formats.iter().copied(),
            render_formats,
        );

        self.backend_data.backends.insert(
            node,
            BackendData {
                registration_token,
                drm_output_manager,
                drm_scanner: DrmScanner::new(),
                non_desktop_connectors: Vec::new(),
                render_node,
                surfaces: HashMap::new(),
                leasing_global: DrmLeaseState::new::<AnvilState<UdevData>>(&self.display_handle, &node)
                    .inspect_err(|err| {
                        warn!(?err, "Failed to initialize drm lease global for: {}", node);
                    })
                    .ok(),
                active_leases: Vec::new(),
            },
        );

        self.device_changed(node);

        Ok(())
    }

    fn connector_connected(&mut self, node: DrmNode, connector: connector::Info, crtc: crtc::Handle) {
        if self.start_locked_pending {
            // Lock before any physical output can render a shell or app frame.
            self.set_locked(true);
        }
        // An external display plugged in after startup: the Windows 11-style zoom-out / zoom-in on every screen.
        if !matches!(
            connector.interface(),
            connector::Interface::EmbeddedDisplayPort | connector::Interface::LVDS | connector::Interface::DSI
        ) {
            // Queued, so it starts after this function has finished the blocking mode set of the new screen.
            self.play_display_zoom("connected");
        }
        let device = if let Some(device) = self.backend_data.backends.get_mut(&node) {
            device
        } else {
            return;
        };

        let render_node = device.render_node.unwrap_or(self.backend_data.primary_gpu);
        let mut renderer = self.backend_data.gpus.single_renderer(&render_node).unwrap();

        let output_name = format!("{}-{}", connector.interface().as_str(), connector.interface_id());
        info!(?crtc, "Trying to setup connector {}", output_name,);

        let drm_device = device.drm_output_manager.device();

        let non_desktop = drm_device
            .get_properties(connector.handle())
            .ok()
            .and_then(|props| {
                let (info, value) = props
                    .into_iter()
                    .filter_map(|(handle, value)| {
                        let info = drm_device.get_property(handle).ok()?;

                        Some((info, value))
                    })
                    .find(|(info, _)| info.name().to_str() == Ok("non-desktop"))?;

                info.value_type().convert_value(value).as_boolean()
            })
            .unwrap_or(false);

        let display_info = display_info::for_connector(drm_device, connector.handle());

        let make = display_info
            .as_ref()
            .and_then(|info| info.make())
            .unwrap_or_else(|| "Unknown".into());

        let model = display_info
            .as_ref()
            .and_then(|info| info.model())
            .unwrap_or_else(|| "Unknown".into());

        let serial_number = display_info
            .as_ref()
            .and_then(|info| info.serial())
            .unwrap_or_else(|| "Unknown".into());

        if non_desktop {
            info!("Connector {} is non-desktop, setting up for leasing", output_name);
            device.non_desktop_connectors.push((connector.handle(), crtc));
            if let Some(lease_state) = device.leasing_global.as_mut() {
                lease_state.add_connector::<AnvilState<UdevData>>(
                    connector.handle(),
                    output_name,
                    format!("{make} {model}"),
                );
            }
        } else {
            let mode_id = connector
                .modes()
                .iter()
                .position(|mode| mode.mode_type().contains(ModeTypeFlags::PREFERRED))
                .unwrap_or(0);

            let mut drm_mode = connector.modes()[mode_id];
            let internal = is_internal_panel(connector.interface());
            if internal {
                publish_panel_rates(connector.modes(), drm_mode);
                if let Some(mode) = wanted_refresh().and_then(|hz| pick_refresh_mode(connector.modes(), drm_mode, hz)) {
                    drm_mode = mode;
                }
            }
            let wl_mode = WlMode::from(drm_mode);

            let (phys_w, phys_h) = connector.size().unwrap_or((0, 0));
            let output = Output::new(
                output_name,
                PhysicalProperties {
                    size: (phys_w as i32, phys_h as i32).into(),
                    subpixel: connector.subpixel().into(),
                    make,
                    model,
                    serial_number,
                },
            );
            let global = output.create_global::<AnvilState<UdevData>>(&self.display_handle);

            let x = self
                .space
                .outputs()
                .fold(0, |acc, o| acc + self.space.output_geometry(o).unwrap().size.w);
            let position = (x, 0).into();

            output.set_preferred(wl_mode);
            let saved_scale = crate::state::saved_output_scale(&output.name())
                .map(crate::state::client_output_scale);
            let saved_transform = crate::state::saved_output_transform(&output.name());
            output.change_current_state(Some(wl_mode), saved_transform, saved_scale, Some(position));
            self.space.map_output(&output, position);
            let projection = crate::state::projection_mode();
            let changed = crate::state::apply_projection_layout(&mut self.space, &projection);
            let pointer = self.pointer.current_location();
            crate::shell::fixup_positions(&mut self.space, pointer);
            for changed_output in &changed {
                crate::shell::reconfigure_output_windows(&mut self.space, changed_output);
            }

            output.user_data().insert_if_missing(|| UdevOutputId {
                crtc,
                device_id: node,
            });

            #[cfg(feature = "debug")]
            let fps_element = self.backend_data.fps_texture.clone().map(FpsElement::new);

            let driver = match drm_device.get_driver() {
                Ok(driver) => driver,
                Err(err) => {
                    warn!("Failed to query drm driver: {}", err);
                    return;
                }
            };

            let mut planes = match drm_device.planes(&crtc) {
                Ok(planes) => planes,
                Err(err) => {
                    warn!("Failed to query crtc planes: {}", err);
                    return;
                }
            };

            let is_nvidia = driver.name().to_string_lossy().to_lowercase().contains("nvidia")
                || driver
                    .description()
                    .to_string_lossy()
                    .to_lowercase()
                    .contains("nvidia");
            let render_driver = driver.name().to_string_lossy().into_owned();
            let output_render_node = device.render_node.unwrap_or(self.backend_data.primary_gpu);
            let default_render_sync = is_nvidia || output_render_node != self.backend_data.primary_gpu;
            let needs_render_sync = match env::var("VOLTRIX_RENDER_SYNC").as_deref() {
                Ok("0") => false,
                Ok("1") => true,
                Ok(_) => {
                    warn!(output = %output.name(), "Ignoring invalid VOLTRIX_RENDER_SYNC value; use 0 or 1");
                    default_render_sync
                }
                Err(_) => default_render_sync,
            };

            // Overlay planes are unreliable with the proprietary NVIDIA DRM
            // driver, so keep them disabled there. Direct scanout remains
            // available unless explicitly disabled for diagnosis; disabling it
            // globally on hybrid-GPU systems can regress every startup frame.
            if is_nvidia {
                planes.overlay = vec![];
            }

            let drm_output = match device
                .drm_output_manager
                .lock()
                .initialize_output::<_, OutputRenderElements<UdevRenderer<'_>, WindowRenderElement<UdevRenderer<'_>>>>(
                    crtc,
                    drm_mode,
                    &[connector.handle()],
                    &output,
                    Some(planes),
                    &mut renderer,
                    &DrmOutputRenderElements::default(),
                ) {
                Ok(drm_output) => drm_output,
                Err(err) => {
                    warn!("Failed to initialize drm output: {}", err);
                    self.space.unmap_output(&output);
                    self.display_handle.remove_global::<AnvilState<UdevData>>(global);
                    return;
                }
            };

            // Direct scanout of fullscreen XWayland/Proton game buffers (e.g. Geometry Dash)
            // can blank the primary DRM plane on hybrid/GLES setups while audio & input continue.
            // Default to composited rendering unless explicitly opted in.
            let disable_direct_scanout = std::env::var("VOLTRIX_ENABLE_DIRECT_SCANOUT").is_err();

            let dmabuf_feedback = drm_output.with_compositor(|compositor| {
                compositor.set_debug_flags(self.backend_data.debug_flags);

                get_surface_dmabuf_feedback(
                    self.backend_data.primary_gpu,
                    device.render_node,
                    node,
                    &mut self.backend_data.gpus,
                    compositor.surface(),
                )
            });

            let surface = SurfaceData {
                dh: self.display_handle.clone(),
                device_id: node,
                render_node: device.render_node,
                output,
                global: Some(global),
                drm_output,
                disable_direct_scanout,
                #[cfg(feature = "debug")]
                fps: fps_ticker::Fps::default(),
                #[cfg(feature = "debug")]
                fps_element,
                dmabuf_feedback,
                last_presentation_time: None,
                vblank_throttle_timer: None,
                repaint_timer: None,
                needs_render_sync,
                render_driver,
                first_frame_logged: false,
                debug_present: env::var_os("VOLTRIX_DEBUG_PRESENT").is_some(),
                render_calls_since_vblank: 0,
                panel_modes: if internal { connector.modes().to_vec() } else { Vec::new() },
            };

            device.surfaces.insert(crtc, surface);

            // kick-off rendering
            self.handle.insert_idle(move |state| {
                state.render_surface(node, crtc, state.clock.now());
            });
        }
    }

    /// Switches the internal panel to the refresh rate in display.json, keeping its resolution.
    fn apply_panel_refresh(&mut self) {
        let Some(hz) = wanted_refresh() else { return };
        let now = self.clock.now();
        let mut switched = Vec::new();
        for (node, device) in self.backend_data.backends.iter_mut() {
            for (crtc, surface) in device.surfaces.iter_mut() {
                if surface.panel_modes.is_empty() { continue; }
                let current = surface.drm_output.with_compositor(|c| c.pending_mode());
                let Some(mode) = pick_refresh_mode(&surface.panel_modes, current, hz) else { continue };
                if mode == current { continue; }
                match surface.drm_output.with_compositor(|c| c.use_mode(mode)) {
                    Ok(()) => {
                        surface.output.change_current_state(Some(WlMode::from(mode)), None, None, None);
                        surface.output.set_preferred(WlMode::from(mode));
                        info!(hz = mode.vrefresh(), "switched internal panel refresh rate");
                        switched.push((*node, *crtc));
                    }
                    Err(err) => warn!(?err, hz, "panel refused refresh rate"),
                }
            }
        }
        for (node, crtc) in switched { self.render_surface(node, crtc, now); }
    }

    /// Starts the display-change zoom once the event loop is idle again, i.e. after the current display work.
    fn play_display_zoom(&mut self, change: &'static str) {
        if !crate::render::display_zoom_allowed() { return; }
        self.handle.insert_idle(move |state| {
            info!(change, "external display changed: playing the display-change zoom");
            crate::render::start_display_zoom();
            // Idle screens only repaint on damage, so start every screen's render loop; the changing zoom keeps it going.
            let now = state.clock.now();
            let nodes: Vec<DrmNode> = state.backend_data.backends.keys().copied().collect();
            for node in nodes { state.render(node, None, now); }
        });
    }

    fn connector_disconnected(&mut self, node: DrmNode, connector: connector::Info, crtc: crtc::Handle) {
        if !matches!(
            connector.interface(),
            connector::Interface::EmbeddedDisplayPort | connector::Interface::LVDS | connector::Interface::DSI
        ) {
            self.play_display_zoom("disconnected");
        }
        let device = if let Some(device) = self.backend_data.backends.get_mut(&node) {
            device
        } else {
            return;
        };

        if let Some(pos) = device
            .non_desktop_connectors
            .iter()
            .position(|(handle, _)| *handle == connector.handle())
        {
            let _ = device.non_desktop_connectors.remove(pos);
            if let Some(leasing_state) = device.leasing_global.as_mut() {
                leasing_state.withdraw_connector(connector.handle());
            }
        } else if let Some(surface) = device.surfaces.remove(&crtc) {
            self.space.unmap_output(&surface.output);
            self.space.refresh();
        }

        let render_node = device.render_node.unwrap_or(self.backend_data.primary_gpu);
        let mut renderer = self.backend_data.gpus.single_renderer(&render_node).unwrap();
        let _ = device.drm_output_manager.lock().try_to_restore_modifiers::<_, OutputRenderElements<
            UdevRenderer<'_>,
            WindowRenderElement<UdevRenderer<'_>>,
        >>(
            &mut renderer,
            // FIXME: For a flicker free operation we should return the actual elements for this output..
            // Instead we just use black to "simulate" a modeset :)
            &DrmOutputRenderElements::default(),
        );
    }

    fn device_changed(&mut self, node: DrmNode) {
        let device = if let Some(device) = self.backend_data.backends.get_mut(&node) {
            device
        } else {
            return;
        };

        let scan_result = match device
            .drm_scanner
            .scan_connectors(device.drm_output_manager.device())
        {
            Ok(scan_result) => scan_result,
            Err(err) => {
                tracing::warn!(?err, "Failed to scan connectors");
                return;
            }
        };

        for event in scan_result {
            match event {
                DrmScanEvent::Connected {
                    connector,
                    crtc: Some(crtc),
                } => {
                    self.connector_connected(node, connector, crtc);
                }
                DrmScanEvent::Disconnected {
                    connector,
                    crtc: Some(crtc),
                } => {
                    self.connector_disconnected(node, connector, crtc);
                }
                // The connector's mode list changed while it stayed connected (e.g. EDID
                // arrived after the initial probe returned empty/fallback modes). Compositors
                // should re-evaluate the output's mode selection and recreate the surface here.
                DrmScanEvent::Changed { .. } => {}
                _ => {}
            }
        }

        // fixup window coordinates
        crate::shell::fixup_positions(&mut self.space, self.pointer.current_location());
    }

    fn device_removed(&mut self, node: DrmNode) {
        let device = if let Some(device) = self.backend_data.backends.get_mut(&node) {
            device
        } else {
            return;
        };

        let crtcs: Vec<_> = device
            .drm_scanner
            .crtcs()
            .map(|(info, crtc)| (info.clone(), crtc))
            .collect();

        for (connector, crtc) in crtcs {
            self.connector_disconnected(node, connector, crtc);
        }

        debug!("Surfaces dropped");

        // drop the backends on this side
        if let Some(mut backend_data) = self.backend_data.backends.remove(&node) {
            if let Some(mut leasing_global) = backend_data.leasing_global.take() {
                leasing_global.disable_global::<AnvilState<UdevData>>();
            }

            if let Some(render_node) = backend_data.render_node {
                self.backend_data.gpus.as_mut().remove_node(&render_node);
            }

            self.handle.remove(backend_data.registration_token);

            debug!("Dropping device");
        }

        crate::shell::fixup_positions(&mut self.space, self.pointer.current_location());
    }

    fn frame_finish(&mut self, dev_id: DrmNode, crtc: crtc::Handle, metadata: &mut Option<DrmEventMetadata>) {
        profiling::scope!("frame_finish", &format!("{crtc:?}"));

        let device_backend = match self.backend_data.backends.get_mut(&dev_id) {
            Some(backend) => backend,
            None => {
                error!("Trying to finish frame on non-existent backend {}", dev_id);
                return;
            }
        };

        let surface = match device_backend.surfaces.get_mut(&crtc) {
            Some(surface) => surface,
            None => {
                error!("Trying to finish frame on non-existent crtc {:?}", crtc);
                return;
            }
        };

        surface.render_calls_since_vblank = 0;
        if let Some(timer_token) = surface.repaint_timer.take() {
            self.handle.remove(timer_token);
        }

        if let Some(timer_token) = surface.vblank_throttle_timer.take() {
            self.handle.remove(timer_token);
        }

        let output = if let Some(output) = self.space.outputs().find(|o| {
            o.user_data().get::<UdevOutputId>()
                == Some(&UdevOutputId {
                    device_id: surface.device_id,
                    crtc,
                })
        }) {
            output.clone()
        } else {
            // somehow we got called with an invalid output
            return;
        };

        let Some(frame_duration) = output
            .current_mode()
            .map(|mode| Duration::from_secs_f64(1_000f64 / mode.refresh as f64))
        else {
            return;
        };

        let tp = metadata.as_ref().and_then(|metadata| match metadata.time {
            smithay::backend::drm::DrmEventTime::Monotonic(tp) => tp.is_zero().not().then_some(tp),
            smithay::backend::drm::DrmEventTime::Realtime(_) => None,
        });

        let seq = metadata.as_ref().map(|metadata| metadata.sequence).unwrap_or(0);

        let (clock, flags) = if let Some(tp) = tp {
            (
                tp.into(),
                wp_presentation_feedback::Kind::Vsync
                    | wp_presentation_feedback::Kind::HwClock
                    | wp_presentation_feedback::Kind::HwCompletion,
            )
        } else {
            (self.clock.now(), wp_presentation_feedback::Kind::Vsync)
        };

        let vblank_remaining_time = surface.last_presentation_time.map(|last_presentation_time| {
            frame_duration.saturating_sub(Time::elapsed(&last_presentation_time, clock))
        });

        if let Some(vblank_remaining_time) = vblank_remaining_time {
            if vblank_remaining_time > frame_duration / 2 {
                static WARN_ONCE: Once = Once::new();
                WARN_ONCE.call_once(|| {
                    warn!("display running faster than expected, throttling vblanks and disabling HwClock")
                });
                let throttled_time = tp
                    .map(|tp| tp.saturating_add(vblank_remaining_time))
                    .unwrap_or(Duration::ZERO);
                let throttled_metadata = DrmEventMetadata {
                    sequence: seq,
                    time: DrmEventTime::Monotonic(throttled_time),
                };
                let timer_token = self
                    .handle
                    .insert_source(Timer::from_duration(vblank_remaining_time), move |_, _, data| {
                        if let Some(surface) = data.backend_data.backends
                            .get_mut(&dev_id)
                            .and_then(|backend| backend.surfaces.get_mut(&crtc))
                        {
                            surface.vblank_throttle_timer = None;
                        }
                        data.frame_finish(dev_id, crtc, &mut Some(throttled_metadata));
                        TimeoutAction::Drop
                    })
                    .expect("failed to register vblank throttle timer");
                surface.vblank_throttle_timer = Some(timer_token);
                return;
            }
        }
        surface.last_presentation_time = Some(clock);

        let submit_result = surface
            .drm_output
            .frame_submitted()
            .map_err(Into::<SwapBuffersError>::into);

        let schedule_render = match submit_result {
            Ok(user_data) => {
                if let Some(mut feedback) = user_data.flatten() {
                    feedback.presented(clock, Refresh::fixed(frame_duration), seq as u64, flags);
                }

                true
            }
            Err(err) => {
                warn!("Error during rendering: {:?}", err);
                match err {
                    SwapBuffersError::AlreadySwapped => true,
                    // If the device has been deactivated do not reschedule, this will be done
                    // by session resume
                    SwapBuffersError::TemporaryFailure(err)
                        if matches!(err.downcast_ref::<DrmError>(), Some(&DrmError::DeviceInactive)) =>
                    {
                        false
                    }
                    SwapBuffersError::TemporaryFailure(err) => matches!(
                        err.downcast_ref::<DrmError>(),
                        Some(DrmError::Access(DrmAccessError {
                            source,
                            ..
                        })) if source.kind() == io::ErrorKind::PermissionDenied
                    ),
                    SwapBuffersError::ContextLost(err) => panic!("Rendering loop lost: {err}"),
                }
            }
        };

        if schedule_render {
            let next_frame_target = clock + frame_duration;

            // What are we trying to solve by introducing a delay here:
            //
            // Basically it is all about latency of client provided buffers.
            // A client driven by frame callbacks will wait for a frame callback
            // to repaint and submit a new buffer. As we send frame callbacks
            // as part of the repaint in the compositor the latency would always
            // be approx. 2 frames. By introducing a delay before we repaint in
            // the compositor we can reduce the latency to approx. 1 frame + the
            // remaining duration from the repaint to the next VBlank.
            //
            // With the delay it is also possible to further reduce latency if
            // the client is driven by presentation feedback. As the presentation
            // feedback is directly sent after a VBlank the client can submit a
            // new buffer during the repaint delay that can hit the very next
            // VBlank, thus reducing the potential latency to below one frame.
            //
            // Choosing a good delay is a topic on its own so we just implement
            // a simple strategy here. We just split the duration between two
            // VBlanks into two steps, one for the client repaint and one for the
            // compositor repaint. Theoretically the repaint in the compositor should
            // be faster so we give the client a bit more time to repaint. On a typical
            // modern system the repaint in the compositor should not take more than 2ms
            // so this should be safe for refresh rates up to at least 120 Hz. For 120 Hz
            // this results in approx. 3.33ms time for repainting in the compositor.
            // A too big delay could result in missing the next VBlank in the compositor.
            //
            // A more complete solution could work on a sliding window analyzing past repaints
            // and do some prediction for the next repaint.
            let repaint_delay = Duration::from_secs_f64(frame_duration.as_secs_f64() * 0.6f64);

            let timer = if surface.render_node.is_none() {
                // Only skip repaint delay when the output has no local GPU render node.
                trace!("scheduling repaint timer immediately on {:?}", crtc);
                Timer::immediate()
            } else {
                trace!(
                    "scheduling repaint timer with delay {:?} on {:?}",
                    repaint_delay, crtc
                );
                Timer::from_duration(repaint_delay)
            };

            if let Some(timer_token) = surface.repaint_timer.take() {
                self.handle.remove(timer_token);
            }
            let timer_token = self.handle
                .insert_source(timer, move |_, _, data| {
                    if let Some(surface) = data.backend_data.backends
                        .get_mut(&dev_id)
                        .and_then(|backend| backend.surfaces.get_mut(&crtc))
                    {
                        surface.repaint_timer = None;
                    }
                    data.render(dev_id, Some(crtc), next_frame_target);
                    TimeoutAction::Drop
                })
                .expect("failed to schedule frame timer");
            surface.repaint_timer = Some(timer_token);
        }
    }

    // If crtc is `Some()`, render it, else render all crtcs
    fn render(&mut self, node: DrmNode, crtc: Option<crtc::Handle>, frame_target: Time<Monotonic>) {
        let device_backend = match self.backend_data.backends.get_mut(&node) {
            Some(backend) => backend,
            None => {
                error!("Trying to render on non-existent backend {}", node);
                return;
            }
        };

        if let Some(crtc) = crtc {
            self.render_surface(node, crtc, frame_target);
        } else {
            let crtcs: Vec<_> = device_backend.surfaces.keys().copied().collect();
            for crtc in crtcs {
                self.render_surface(node, crtc, frame_target);
            }
        };
    }

    fn render_surface(&mut self, node: DrmNode, crtc: crtc::Handle, frame_target: Time<Monotonic>) {
        profiling::scope!("render_surface", &format!("{crtc:?}"));

        let output = if let Some(output) = self.space.outputs().find(|o| {
            o.user_data().get::<UdevOutputId>()
                == Some(&UdevOutputId {
                    device_id: node,
                    crtc,
                })
        }) {
            output.clone()
        } else {
            // somehow we got called with an invalid output
            return;
        };

        self.pre_repaint(&output, frame_target);

        let device = if let Some(device) = self.backend_data.backends.get_mut(&node) {
            device
        } else {
            return;
        };

        let surface = if let Some(surface) = device.surfaces.get_mut(&crtc) {
            surface
        } else {
            return;
        };

        if !surface.first_frame_logged {
            info!(
                output = %output.name(),
                driver = %surface.render_driver,
                render_node = ?surface.render_node,
                primary_gpu = %self.backend_data.primary_gpu,
                swapchain_format = ?surface.drm_output.format(),
                needs_render_sync = surface.needs_render_sync,
                "First frame on DRM output"
            );
            surface.first_frame_logged = true;
        }
        if surface.debug_present {
            surface.render_calls_since_vblank = surface.render_calls_since_vblank.saturating_add(1);
            if surface.render_calls_since_vblank > 1 {
                warn!(
                    output = %output.name(),
                    crtc = ?crtc,
                    calls = surface.render_calls_since_vblank,
                    "Multiple render_surface calls between output vblanks"
                );
            }
        }
        let needs_render_sync = surface.needs_render_sync;
        let debug_present = surface.debug_present;

        let start = Instant::now();

        // TODO get scale from the rendersurface when supporting HiDPI
        if let CursorImageStatus::Surface(surface) = &self.cursor_status {
            if !surface.alive() {
                self.cursor_status = CursorImageStatus::default_named();
            }
        }
        let configured_cursor_size = crate::drawing::cached_cursor_logical_size() as u32;
        if self.backend_data.pointer_image.size() != configured_cursor_size {
            self.backend_data.pointer_image.reload();
            self.backend_data.pointer_images.clear();
        }
        // Small client cursors (Avalonia loads the 24 px artwork) are redrawn from the theme at the
        // configured size, so they look identical to the compositor's own cursor.
        let mut effective_cursor = match &self.cursor_status {
            CursorImageStatus::Surface(surface) => crate::drawing::match_client_cursor(surface, &mut self.backend_data.pointer_image)
                .map(CursorImageStatus::Named)
                .unwrap_or_else(|| self.cursor_status.clone()),
            other => other.clone(),
        };
        let cursor_icon = match &effective_cursor {
            CursorImageStatus::Named(icon) => *icon,
            _ => CursorIcon::Default,
        };
        let frame = self.backend_data.pointer_image.get_image_for(
            cursor_icon,
            1, /*scale*/
            self.clock.now().into(),
        );
        let frame_size = (frame.width, frame.height);
        let named_cursor_hotspot =
            crate::drawing::named_hotspot(frame.xhot, frame.yhot, frame.width, frame.height);

        let primary_gpu = self.backend_data.primary_gpu;
        let render_node = surface.render_node.unwrap_or(primary_gpu);
        // Render directly on the output's own GPU whenever it has a render node (e.g. NVIDIA card0
        // for HDMI-A-1 alongside Intel card1 for eDP-1). MultiRenderer::single_renderer still imports
        // client DMA-BUFs from other GPUs via `other_renderers`, while eliminating cross-GPU full-frame
        // copies, target.cached_buffer thrashing between capture_backdrop and scanout, GLsync context
        // mismatches (GL_INVALID_VALUE), and synchronous glReadPixels blur stalls.
        let mut renderer = self.backend_data.gpus.single_renderer(&render_node).unwrap();
        let cross_gpu = false;

        let pointer_images = &mut self.backend_data.pointer_images;
        let pointer_image = pointer_images
            .iter()
            .find_map(|(image, texture)| {
                if image == &frame {
                    Some(texture.clone())
                } else {
                    None
                }
            })
            .unwrap_or_else(|| {
                let buffer = crate::drawing::padded_cursor_buffer(&frame.pixels_rgba, frame.width, frame.height);
                pointer_images.push((frame, buffer.clone()));
                buffer
            });

        let result = render_surface(
            surface,
            &mut renderer,
            &self.space,
            &output,
            self.pointer.current_location(),
            &pointer_image,
            named_cursor_hotspot,
            frame_size,
            &mut self.backend_data.pointer_element,
            &self.dnd_icon,
            &mut effective_cursor,
            self.show_window_preview,
            self.snap_preview,
            true,
            needs_render_sync,
            debug_present,
            cross_gpu,
        );
        let mut repaint_completion = None;
        let reschedule = match result {
            Ok((has_rendered, states)) => {
                let dmabuf_feedback = surface.dmabuf_feedback.clone();
                repaint_completion = Some((dmabuf_feedback, states));
                !has_rendered
            }
            Err(err) => {
                let device_inactive = matches!(
                    err,
                    SwapBuffersError::TemporaryFailure(ref source)
                        if matches!(source.downcast_ref::<DrmError>(), Some(DrmError::DeviceInactive))
                );
                if !device_inactive {
                    warn!("Error during rendering: {:#?}", err);
                }
                match err {
                    SwapBuffersError::AlreadySwapped => false,
                    SwapBuffersError::TemporaryFailure(err) => match err.downcast_ref::<DrmError>() {
                        // SessionEvent::ActivateSession schedules a fresh render after
                        // the DRM device becomes active. Retrying here spins at the
                        // display refresh rate while the session is inactive.
                        Some(DrmError::DeviceInactive) => false,
                        Some(DrmError::Access(DrmAccessError { source, .. })) => {
                            source.kind() == io::ErrorKind::PermissionDenied
                        }
                        _ => false,
                    },
                    SwapBuffersError::ContextLost(err) => match err.downcast_ref::<DrmError>() {
                        Some(DrmError::TestFailed(_)) => {
                            // reset the complete state, disabling all connectors and planes in case we hit a test failed
                            // most likely we hit this after a tty switch when a foreign master changed CRTC <-> connector bindings
                            // and we run in a mismatch
                            device
                                .drm_output_manager
                                .device_mut()
                                .reset_state()
                                .expect("failed to reset drm device");
                            true
                        }
                        _ => panic!("Rendering loop lost: {err}"),
                    },
                }
            }
        };

        if reschedule {
            let native_refresh = match output.current_mode() {
                Some(mode) => mode.refresh,
                None => return,
            };
            let output_refresh = configured_display_fps_mhz()
                .map(|cap| native_refresh.min(cap).max(24_000))
                .unwrap_or(native_refresh);

            // If reschedule is true we either hit a temporary failure or more likely rendering
            // did not cause any damage on the output. In this case we just re-schedule a repaint
            // after approx. one frame to re-test for damage.
            let next_frame_target = frame_target + Duration::from_secs_f64(1_000.0 / output_refresh as f64);
            let reschedule_timeout =
                Duration::from(next_frame_target).saturating_sub(self.clock.now().into());
            trace!(
                "reschedule repaint timer with delay {:?} on {:?}",
                reschedule_timeout, crtc,
            );
            let timer = Timer::from_duration(reschedule_timeout);
            if let Some(timer_token) = surface.repaint_timer.take() {
                self.handle.remove(timer_token);
            }
            let timer_token = self.handle
                .insert_source(timer, move |_, _, data| {
                    if let Some(surface) = data.backend_data.backends
                        .get_mut(&node)
                        .and_then(|backend| backend.surfaces.get_mut(&crtc))
                    {
                        surface.repaint_timer = None;
                    }
                    data.render(node, Some(crtc), next_frame_target);
                    TimeoutAction::Drop
                })
                .expect("failed to schedule frame timer");
            surface.repaint_timer = Some(timer_token);
        } else {
            let elapsed = start.elapsed();
            tracing::trace!(?elapsed, "rendered surface");
            if surface.repaint_timer.is_none()
                && matches!(effective_cursor, CursorImageStatus::Named(_))
                && self.space.output_geometry(&output).is_some_and(|geo| geo.to_f64().contains(self.pointer.current_location()))
            {
                if let Some(delay_ms) = self.backend_data.pointer_image.active_frame_delay_ms(cursor_icon, 1) {
                    let wait = Duration::from_millis(u64::from(delay_ms).clamp(33, 500));
                    let next_frame_target = frame_target + wait;
                    let timer = Timer::from_duration(wait);
                    let timer_token = self.handle
                        .insert_source(timer, move |_, _, data| {
                            if let Some(surface) = data.backend_data.backends
                                .get_mut(&node)
                                .and_then(|backend| backend.surfaces.get_mut(&crtc))
                            {
                                surface.repaint_timer = None;
                            }
                            data.render(node, Some(crtc), next_frame_target);
                            TimeoutAction::Drop
                        })
                        .expect("failed to schedule animated cursor timer");
                    surface.repaint_timer = Some(timer_token);
                }
            }
        }

        if let Some((dmabuf_feedback, states)) = repaint_completion {
            self.post_repaint(&output, frame_target, dmabuf_feedback, &states);
        }

        profiling::finish_frame!();
    }
}


#[allow(clippy::too_many_arguments)]
#[profiling::function]
fn render_surface<'a>(
    surface: &'a mut SurfaceData,
    renderer: &mut UdevRenderer<'a>,
    space: &Space<WindowElement>,
    output: &Output,
    pointer_location: Point<f64, Logical>,
    pointer_image: &MemoryRenderBuffer,
    named_cursor_hotspot: Point<i32, Logical>,
    named_image_size: (u32, u32),
    pointer_element: &mut PointerElement,
    dnd_icon: &Option<DndIcon>,
    cursor_status: &mut CursorImageStatus,
    show_window_preview: bool,
    snap_preview: Option<crate::state::WindowSnapPreview>,
    show_startup_splash: bool,
    needs_render_sync: bool,
    debug_present: bool,
    cross_gpu: bool,
) -> Result<(bool, RenderElementStates), SwapBuffersError> {
    let output_geometry = space.output_geometry(output).unwrap();
    let scale = Scale::from(output.current_scale().fractional_scale());
    pointer_element.set_preview(snap_preview, output_geometry.loc);

    let mut custom_elements: Vec<CustomRenderElements<_>> = Vec::new();

    let desktop_background_ready = space.elements()
        .any(|window| window.role() == crate::shell::WindowRole::Background);
    let authentication_active = crate::state::LOCKED_RENDER.load(std::sync::atomic::Ordering::Relaxed)
        || crate::state::SESSION_SELECTOR_ACTIVE.load(std::sync::atomic::Ordering::Relaxed);
    if show_startup_splash && !desktop_background_ready && !authentication_active {
        let physical_size = output_geometry.size.to_f64().to_physical(scale).to_i32_round();
        custom_elements.push(CustomRenderElements::Solid(
            smithay::backend::renderer::element::solid::SolidColorRenderElement::new(
                startup_background_id(),
                smithay::utils::Rectangle::new(Point::from((0, 0)), physical_size),
                smithay::backend::renderer::utils::CommitCounter::default(),
                smithay::backend::renderer::Color32F::new(0.0, 0.0, 0.0, 1.0),
                smithay::backend::renderer::element::Kind::Unspecified,
            ),
        ));
    }

    if output_geometry.to_f64().contains(pointer_location) {
        let cursor_hotspot = if let CursorImageStatus::Surface(surface) = cursor_status {
            compositor::with_states(surface, |states| {
                states
                    .data_map
                    .get::<Mutex<CursorImageAttributes>>()
                    .unwrap()
                    .lock()
                    .unwrap()
                    .hotspot
            })
        } else {
            named_cursor_hotspot
        };
        let cursor_pos = pointer_location - output_geometry.loc.to_f64();

        // set cursor
        pointer_element.set_buffer(pointer_image.clone(), named_image_size);

        // draw the cursor as relevant
        {
            // reset the cursor if the surface is no longer alive
            let mut reset = false;
            if let CursorImageStatus::Surface(ref surface) = *cursor_status {
                reset = !surface.alive();
            }
            if reset {
                *cursor_status = CursorImageStatus::default_named();
            }

            pointer_element.set_status(cursor_status.clone());
        }

        custom_elements.extend(
            pointer_element.render_elements(
                renderer,
                pointer_element.origin(cursor_pos, cursor_hotspot, scale),
                scale,
                1.0,
            ),
        );

        // draw the dnd icon if applicable
        {
            if let Some(icon) = dnd_icon.as_ref() {
                let dnd_icon_pos = (cursor_pos + icon.offset.to_f64())
                    .to_physical(scale)
                    .to_i32_round();
                if icon.surface.alive() {
                    custom_elements.extend(AsRenderElements::<UdevRenderer<'a>>::render_elements(
                        &SurfaceTree::from_surface(&icon.surface),
                        renderer,
                        dnd_icon_pos,
                        scale,
                        1.0,
                    ));
                }
            }
        }
    }

    #[cfg(feature = "debug")]
    if let Some(element) = surface.fps_element.as_mut() {
        element.update_fps(surface.fps.avg().round() as u32);
        surface.fps.tick();
        custom_elements.push(CustomRenderElements::Fps(element.clone()));
    }

    // Determine which output currently holds the cursor and publish `cursor-output` so VoltDsk/Locker/Vaulter/Manager
    // follow the cursor across monitors (Dynamic Island playback popups).
    {
        let mut outputs: Vec<Output> = space.outputs().cloned().collect();
        outputs.sort_by_key(|o| (!o.name().starts_with("eDP"), o.name()));
        let visible = crate::state::pointer_outputs(space);
        let cursor_out = space.output_under(pointer_location)
            .find(|o| visible.contains(o))
            .cloned()
            .or_else(|| visible.first().cloned())
            .or_else(|| outputs.first().cloned())
            .map(|o| crate::state::projection_source(&o));
        let cursor_idx = cursor_out.as_ref().and_then(|t| outputs.iter().position(|o| o == t)).unwrap_or(0);
        if crate::state::LAST_CURSOR_OUTPUT.load(std::sync::atomic::Ordering::Relaxed) != cursor_idx {
            if let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") {
                let dir = std::path::PathBuf::from(runtime_dir).join(format!("voltrix-frame-{}", std::process::id()));
                let tmp = dir.join("cursor-output.tmp");
                let dst = dir.join("cursor-output");
                if std::fs::write(&tmp, format!("{cursor_idx}\n")).is_ok() && std::fs::rename(&tmp, &dst).is_ok() {
                    crate::state::LAST_CURSOR_OUTPUT.store(cursor_idx, std::sync::atomic::Ordering::Relaxed);
                }
            }
        }
    }

    update_frozen_scene(output, renderer, space, cross_gpu);
    if crate::render::should_capture_backdrop(output, space) {
        let capture_scale = backdrop_scale_factor(output);
        let (underlay, underlay_color) =
            output_elements(output, space, Vec::new(), renderer, false, false, capture_scale);
        capture_backdrop(output, renderer, &underlay, underlay_color, false);
        update_gpu_blur(output, renderer, space, cross_gpu);
    }
    update_wallpaper_blur(output, renderer, space, cross_gpu);

    // Mode-System's growing blackhole warps the full desktop including the shell overlay.
    let output_disp_idx = {
        let mut ordered: Vec<Output> = space.outputs().cloned().collect();
        ordered.sort_by_key(|o| (!o.name().starts_with("eDP"), o.name()));
        ordered.iter().position(|o| *o == crate::state::projection_source(output)).unwrap_or(0)
    };
    let mode_bh_active = crate::mode_transition::mode_transition_state(output_disp_idx).is_some();
    let wave_active = crate::mode_transition::wave_state(output_disp_idx).is_some()
        && crate::render::blur_level() == crate::render::BlurLevel::Realtime;
    if !crate::render::auth_screen_active() && (mode_bh_active || wave_active) {
        let capture_scale = crate::render::lens_scale_factor(output);
        crate::render::set_lens_scene_pass(true);
        let (scene, scene_color) = output_elements(output, space, Vec::new(), renderer, false, true, capture_scale);
        crate::render::set_lens_scene_pass(false);
        capture_backdrop(output, renderer, &scene, scene_color, true);
    }
    update_gpu_lens(output, renderer, space, cross_gpu);
    let warps = update_window_warps(output, renderer, space, cross_gpu);
    let (mut elements, mut clear_color) = output_elements(
        output,
        space,
        custom_elements,
        renderer,
        show_window_preview,
        true,
        1.0,
    );
    if !warps.is_empty() { elements.splice(0..0, warps); }
    capture_requested_screenshot_from_elements(output, renderer, &elements, clear_color);
    // Screen recording captures this same list; the timer indicator is added only afterwards so it is shown on the
    // monitor but never recorded.
    crate::render::recorder_frame_from_elements(output, renderer, &elements, clear_color);
    // After the screenshot/recording capture, so those always get the normal frame.
    apply_display_zoom(output, renderer, &mut elements, &mut clear_color, output_geometry.size, cross_gpu);
    let indicator = crate::render::recording_indicator::<UdevRenderer<'_>>(output);
    if !indicator.is_empty() { elements.splice(0..0, indicator); }

    let frame_mode = if surface.disable_direct_scanout {
        FrameFlags::empty()
    } else {
        FrameFlags::DEFAULT
    };
    let (rendered, states) = surface
        .drm_output
        .render_frame(renderer, &elements, clear_color, frame_mode)
        .map(|render_frame_result| {
            let primary_element_kind = match &render_frame_result.primary_element {
                PrimaryPlaneElement::Swapchain(_) => "swapchain",
                PrimaryPlaneElement::Element(_) => "direct-scanout",
            };
            if debug_present {
                info!(output = %output.name(), primary_element = primary_element_kind, needs_render_sync,
                    "DRM present path");
            }
            if needs_render_sync {
                if let PrimaryPlaneElement::Swapchain(element) = &render_frame_result.primary_element {
                    if let Err(error) = element.sync.wait() {
                        warn!(output = %output.name(), ?error, "Waiting for the DRM swapchain render fence failed");
                    }
                }
            }
            (!render_frame_result.is_empty, render_frame_result.states)
        })
        .map_err(|err| match err {
            smithay::backend::drm::compositor::RenderFrameError::PrepareFrame(err) => {
                SwapBuffersError::from(err)
            }
            smithay::backend::drm::compositor::RenderFrameError::RenderFrame(
                OutputDamageTrackerError::Rendering(err),
            ) => SwapBuffersError::from(err),
            _ => unreachable!(),
        })?;

    update_primary_scanout_output(space, output, dnd_icon, cursor_status, &states);

    if rendered {
        let output_presentation_feedback = take_presentation_feedback(output, space, &states);
        surface
            .drm_output
            .queue_frame(Some(output_presentation_feedback))
            .map_err(Into::<SwapBuffersError>::into)?;
    }

    Ok((rendered, states))
}


/// The display-change zoom (see `render::display_zoom_scale`): the finished frame is rendered into an offscreen texture
/// and drawn scaled and centred over black. A new element id every frame makes each step a full redraw, which also
/// keeps the render loop running until the animation ends.
fn apply_display_zoom<'a>(
    output: &Output,
    renderer: &mut UdevRenderer<'a>,
    elements: &mut Vec<OutputRenderElements<UdevRenderer<'a>, WindowRenderElement<UdevRenderer<'a>>>>,
    clear_color: &mut smithay::backend::renderer::Color32F,
    logical: smithay::utils::Size<i32, Logical>,
    cross_gpu: bool,
) {
    use smithay::backend::renderer::{element::{texture::TextureRenderElement, Id, Kind}, gles::GlesTexture, Bind, Offscreen, Renderer};
    let Some(zoom) = crate::render::display_zoom_scale() else { return; };
    // Same restriction as the freeze and the GPU blur: a texture made on the render GPU and scanned out by another GPU
    // raised GL sync errors, so those outputs simply switch without the animation.
    if cross_gpu { return; }
    let Some(mode) = output.current_mode() else { return; };
    let size = output.current_transform().transform_size(mode.size);
    let buffer_size = smithay::utils::Size::<i32, smithay::utils::Buffer>::from((size.w, size.h));
    let Ok(mut texture) = Offscreen::<GlesTexture>::create_buffer(renderer, Fourcc::Abgr8888, buffer_size) else { return; };
    {
        let Ok(mut framebuffer) = renderer.bind(&mut texture) else { return; };
        let mut tracker = smithay::backend::renderer::damage::OutputDamageTracker::new(
            smithay::utils::Size::<i32, smithay::utils::Physical>::from((size.w, size.h)),
            output.current_scale().fractional_scale(),
            smithay::utils::Transform::Normal,
        );
        if tracker.render_output(renderer, &mut framebuffer, 0, &elements[..], *clear_color).is_err() { return; }
    }
    let render_id = AsRef::<GlesRenderer>::as_ref(renderer).context_id();
    let Some(multi) = smithay::backend::renderer::multigpu::MultiTexture::from_native_texture::<GbmGlesBackend<GlesRenderer, DrmDeviceFd>>(&render_id, texture) else { return; };
    let scaled = smithay::utils::Size::<i32, Logical>::from((
        (f64::from(logical.w) * zoom).round() as i32,
        (f64::from(logical.h) * zoom).round() as i32,
    ));
    let location = smithay::utils::Point::<f64, smithay::utils::Physical>::from((
        (1.0 - zoom) * f64::from(size.w) / 2.0,
        (1.0 - zoom) * f64::from(size.h) / 2.0,
    ));
    let source = crate::render::full_source(&multi);
    let element = TextureRenderElement::from_static_texture(
        Id::new(), renderer.context_id(), location, multi, 1, smithay::utils::Transform::Normal,
        Some(1.0), Some(source), Some(scaled), None, Kind::Unspecified,
    );
    *elements = vec![OutputRenderElements::from(CustomRenderElements::Blur(element))];
    *clear_color = smithay::backend::renderer::Color32F::new(0.0, 0.0, 0.0, 1.0);
}

/// The window's own picture (no animation transform), the size of its frame, and that frame on the desktop.
fn capture_window(renderer: &mut UdevRenderer<'_>, space: &Space<WindowElement>, window: &WindowElement, scale: f64)
    -> Option<(smithay::backend::renderer::gles::GlesTexture, smithay::utils::Rectangle<i32, Logical>)>
{
    use smithay::backend::renderer::{element::AsRenderElements, gles::GlesTexture, Bind, Color32F, Offscreen};
    let bbox = space.element_bbox(window)?;
    let location = space.element_location(window)? - smithay::desktop::space::SpaceElement::geometry(window).loc;
    let size = bbox.size.to_physical_precise_round(scale);
    if size.w <= 0 || size.h <= 0 { return None; }
    let saved = window.decoration_state().animation.take();
    let elements: Vec<WindowRenderElement<UdevRenderer<'_>>> =
        AsRenderElements::render_elements(window, renderer, (location - bbox.loc).to_physical_precise_round(scale), smithay::utils::Scale::from(scale), 1.0);
    window.decoration_state().animation = saved;
    let mut texture = Offscreen::<GlesTexture>::create_buffer(renderer, Fourcc::Abgr8888, (size.w, size.h).into()).ok()?;
    {
        let mut framebuffer = renderer.bind(&mut texture).ok()?;
        let mut tracker = smithay::backend::renderer::damage::OutputDamageTracker::new(size, scale, smithay::utils::Transform::Normal);
        tracker.render_output(renderer, &mut framebuffer, 0, &elements, Color32F::new(0.0, 0.0, 0.0, 0.0)).ok()?;
    }
    Some((texture, bbox))
}

/// Bends `texture` into `funnel` and returns it as an element placed on `output_geo`.
fn warp_element<'a>(
    renderer: &mut UdevRenderer<'a>,
    texture: &smithay::backend::renderer::gles::GlesTexture,
    funnel: crate::shell::ssd::Funnel,
    alpha: f32,
    output_geo: smithay::utils::Rectangle<i32, Logical>,
    scale: f64,
) -> Option<OutputRenderElements<UdevRenderer<'a>, WindowRenderElement<UdevRenderer<'a>>>> {
    use smithay::backend::renderer::{element::{texture::TextureRenderElement, Id, Kind}, gles::{GlesTexProgram, GlesTexture, Uniform}, multigpu::MultiTexture, ContextId, Renderer};
    thread_local! {
        static PROGRAMS: std::cell::RefCell<std::collections::HashMap<ContextId<GlesTexture>, Option<GlesTexProgram>>> =
            std::cell::RefCell::new(std::collections::HashMap::new());
    }
    let bounds = funnel.bounds();
    let (x0, y0) = (bounds.loc.x.floor() as i32 - 1, bounds.loc.y.floor() as i32 - 1);
    let (x1, y1) = ((bounds.loc.x + bounds.size.w).ceil() as i32 + 1, (bounds.loc.y + bounds.size.h).ceil() as i32 + 1);
    let size = smithay::utils::Size::<i32, smithay::utils::Buffer>::from((
        ((x1 - x0) as f64 * scale).ceil() as i32, ((y1 - y0) as f64 * scale).ceil() as i32));
    let px = |v: f64, origin: i32| ((v - origin as f64) * scale) as f32;
    let gles: &mut GlesRenderer = AsMut::as_mut(renderer);
    let ctx_id = gles.context_id();
    let program = PROGRAMS.with(|cell| {
        cell.borrow_mut()
            .entry(ctx_id.clone())
            .or_insert_with(|| crate::gpu_blur::compile_warp(gles))
            .clone()
    })?;
    let uniforms = [
        Uniform::new("box", (px(x0 as f64, output_geo.loc.x), px(y0 as f64, output_geo.loc.y), size.w as f32, size.h as f32)),
        Uniform::new("ends", (px(funnel.far_y, output_geo.loc.y), px(funnel.near_y, output_geo.loc.y), if funnel.below { 1.0f32 } else { 0.0 }, 0.0f32)),
        Uniform::new("xs", (px(funnel.far_cx, output_geo.loc.x), px(funnel.near_cx, output_geo.loc.x), (funnel.far_w * scale) as f32, (funnel.near_w * scale) as f32)),
    ];
    let warped = crate::gpu_blur::warp_pass(gles, &program, texture, size, alpha, &uniforms)?;
    let multi = MultiTexture::from_native_texture::<GbmGlesBackend<GlesRenderer, DrmDeviceFd>>(&ctx_id, warped)?;
    let source = crate::render::full_source(&multi);
    let location = smithay::utils::Point::<f64, smithay::utils::Physical>::from((
        (x0 - output_geo.loc.x) as f64 * scale, (y0 - output_geo.loc.y) as f64 * scale));
    let element = TextureRenderElement::from_static_texture(
        Id::new(), renderer.context_id(), location, multi, 1, smithay::utils::Transform::Normal,
        Some(1.0), Some(source), Some((x1 - x0, y1 - y0).into()), None, Kind::Unspecified,
    );
    Some(OutputRenderElements::from(CustomRenderElements::Blur(element)))
}

/// Captures closing windows and renders their morph into the icon without funnel/blackhole warping.
/// Live opening/minimizing/restoring windows render directly via `WindowAnimationTransform`.
fn update_window_warps<'a>(output: &Output, renderer: &mut UdevRenderer<'a>, space: &Space<WindowElement>, cross_gpu: bool)
    -> Vec<OutputRenderElements<UdevRenderer<'a>, WindowRenderElement<UdevRenderer<'a>>>>
{
    use crate::shell::ssd::{AnimationCurve, WindowAnimation, SHRINK_DURATION};
    use smithay::backend::renderer::{element::{texture::TextureRenderElement, Id, Kind}, multigpu::MultiTexture, Renderer};
    crate::render::clear_warped();
    let mut out = Vec::new();
    let Some(output_geo) = space.output_geometry(output).filter(|_| !cross_gpu) else { return out; };
    let scale = output.current_scale().fractional_scale();
    let now = Instant::now();
    let cur_ctx = {
        let gles: &mut GlesRenderer = AsMut::as_mut(renderer);
        gles.context_id()
    };
    let on_output = |r: smithay::utils::Rectangle<i32, Logical>| output_geo.overlaps(r);
    let windows: Vec<WindowElement> = space.elements()
        .filter(|w| w.role() == crate::shell::WindowRole::Application && space.element_bbox(w).is_some_and(on_output))
        .cloned().collect();
    for window in &windows {
        let frame_id = window.decoration_state().frame_id;
        let closing = crate::render::CLOSE_GHOSTS.with(|g| g.borrow().contains_key(&frame_id));
        if !closing { continue; }
        let Some((texture, bbox)) = capture_window(renderer, space, window, scale) else { continue; };
        crate::render::CLOSE_GHOSTS.with(|g| if let Some(ghost) = g.borrow_mut().get_mut(&frame_id) {
            ghost.texture = Some(texture);
            ghost.context_id = Some(cur_ctx.clone());
            ghost.geometry = bbox;
        });
    }
    // Closing windows: morph the captured picture into the app's icon once the window actually closes.
    let alive: std::collections::HashSet<u64> = space.elements().map(|w| w.decoration_state().frame_id).collect();
    let mut finished = Vec::new();
    crate::render::CLOSE_GHOSTS.with(|ghosts| {
        for (frame_id, ghost) in ghosts.borrow_mut().iter_mut() {
            if ghost.gone_at.is_none() && ghost.window.alive() {
                if !alive.contains(frame_id) || now.duration_since(ghost.requested) > Duration::from_secs(30) { finished.push(*frame_id); }
                continue;
            }
            if !on_output(ghost.geometry) { continue; }
            let Some(texture) = ghost.texture.as_ref() else { finished.push(*frame_id); continue; };
            if ghost.context_id.as_ref() != Some(&cur_ctx) { continue; }
            let started = *ghost.gone_at.get_or_insert(now);
            let animation = WindowAnimation {
                from: ghost.geometry,
                to: ghost.target,
                started,
                duration: SHRINK_DURATION,
                unmap_on_finish: false,
                close_on_finish: false,
                blur_from: 0.0,
                blur_to: 0.0,
                no_fade: false,
                curve: AnimationCurve::BlackHoleIn,
            };
            if animation.finished(now) { finished.push(*frame_id); continue; }
            let (rect, alpha) = animation.frame(now);
            if let Some(multi) = MultiTexture::from_native_texture::<GbmGlesBackend<GlesRenderer, DrmDeviceFd>>(&cur_ctx, texture.clone()) {
                let source = crate::render::full_source(&multi);
                let location = smithay::utils::Point::<f64, smithay::utils::Physical>::from((
                    (rect.loc.x - output_geo.loc.x as f64) * scale,
                    (rect.loc.y - output_geo.loc.y as f64) * scale,
                ));
                let size = smithay::utils::Size::<i32, Logical>::from((
                    rect.size.w.round().max(1.0) as i32,
                    rect.size.h.round().max(1.0) as i32,
                ));
                let element = TextureRenderElement::from_static_texture(
                    Id::new(), renderer.context_id(), location, multi, 1, smithay::utils::Transform::Normal,
                    Some(alpha), Some(source), Some(size), None, Kind::Unspecified,
                );
                out.push(OutputRenderElements::from(CustomRenderElements::Blur(element)));
            }
        }
        let mut ghosts = ghosts.borrow_mut();
        for frame_id in finished { ghosts.remove(&frame_id); }
    });
    out
}

/// Advanced screenshot freeze: while the shell asks for it (`capture-freeze-N`), render the desktop once into a still
/// texture and keep drawing that instead of the live scene; drop it as soon as the request goes away.
fn update_frozen_scene(output: &Output, renderer: &mut UdevRenderer<'_>, space: &Space<WindowElement>, cross_gpu: bool) {
    use crate::render::{freeze_requested, FrozenParts, FrozenSlot};
    use smithay::backend::renderer::{element::Id, gles::GlesTexture, multigpu::MultiTexture, Bind, Offscreen, Renderer};

    output.user_data().insert_if_missing(FrozenSlot::default);
    let Some(slot) = output.user_data().get::<FrozenSlot>() else { return; };
    if !freeze_requested(output) {
        if slot.0.borrow().is_some() { *slot.0.borrow_mut() = None; }
        return;
    }
    if slot.0.borrow().is_some() { return; }
    // Same restriction as the GPU blur: a texture made on the render GPU and scanned out by another GPU raised GL sync
    // errors on every frame, so those outputs are only dimmed, not frozen.
    if cross_gpu { return; }
    let Some(mode) = output.current_mode() else { return; };
    let Some(logical) = space.output_geometry(output).map(|geometry| geometry.size) else { return; };
    let size = output.current_transform().transform_size(mode.size);
    let buffer_size = smithay::utils::Size::<i32, smithay::utils::Buffer>::from((size.w, size.h));
    let (elements, clear_color) = output_elements(output, space, Vec::new(), renderer, false, false, 1.0);
    let Ok(mut texture) = Offscreen::<GlesTexture>::create_buffer(renderer, Fourcc::Abgr8888, buffer_size) else {
        warn!(output = %output.name(), "could not create the freeze texture; the screen stays live");
        return;
    };
    {
        let Ok(mut framebuffer) = renderer.bind(&mut texture) else { return; };
        let mut tracker = smithay::backend::renderer::damage::OutputDamageTracker::new(
            smithay::utils::Size::<i32, smithay::utils::Physical>::from((size.w, size.h)),
            output.current_scale().fractional_scale(),
            smithay::utils::Transform::Normal,
        );
        if tracker.render_output(renderer, &mut framebuffer, 0, &elements, clear_color).is_err() {
            warn!(output = %output.name(), "could not render the frozen screen; it stays live");
            return;
        }
    }
    let render_id = AsRef::<GlesRenderer>::as_ref(renderer).context_id();
    let Some(multi) = MultiTexture::from_native_texture::<GbmGlesBackend<GlesRenderer, DrmDeviceFd>>(&render_id, texture) else {
        warn!(output = %output.name(), "the frozen screen texture could not be wrapped for the multi-GPU renderer");
        return;
    };
    info!(output = %output.name(), "screen frozen for the advanced screenshot ({}x{})", size.w, size.h);
    *slot.0.borrow_mut() = Some(Box::new(FrozenParts { texture: multi, id: Id::new(), logical }));
}

/// Real-time blur: blur the stashed scene on the GPU and publish the finished texture as the output's blur element.
/// Any GL failure switches this output back to the CPU path for the rest of the session.
/// The Mode-System growing blackhole, or else the Zenith wave, over the whole screen.
fn update_gpu_lens(output: &Output, renderer: &mut UdevRenderer<'_>, space: &Space<WindowElement>, cross_gpu: bool) {
    use crate::render::{BlurParts, LensSlot, SceneSlot};
    use smithay::backend::renderer::multigpu::MultiTexture;
    use smithay::backend::renderer::{element::Id, Renderer};
    use std::cell::RefCell;

    #[derive(Default)]
    struct GpuLensCell { blur: RefCell<Option<crate::gpu_blur::GpuBlur>>, warmed: std::cell::Cell<bool> }

    output.user_data().insert_if_missing(LensSlot::default);
    output.user_data().insert_if_missing(GpuLensCell::default);
    let (Some(slot), Some(cell)) = (output.user_data().get::<LensSlot>(), output.user_data().get::<GpuLensCell>()) else { return; };

    // Compile the blackhole shaders on the first frame after (re)start, not at the first switch, where it was a visible delay.
    if !cross_gpu && !cell.warmed.replace(true) && cell.blur.borrow().is_none() {
        let started = std::time::Instant::now();
        let gles: &mut GlesRenderer = AsMut::as_mut(renderer);
        if let Some(blur) = crate::gpu_blur::GpuBlur::new(gles) { *cell.blur.borrow_mut() = Some(blur); }
        crate::render::blur_note(output, &format!("lens: shaders compiled up front in {} ms", started.elapsed().as_millis()));
    }

    let output_disp_idx = {
        let mut ordered: Vec<Output> = space.outputs().cloned().collect();
        ordered.sort_by_key(|o| (!o.name().starts_with("eDP"), o.name()));
        ordered.iter().position(|o| *o == crate::state::projection_source(output)).unwrap_or(0)
    };
    let transition = (!crate::render::auth_screen_active())
        .then(|| crate::mode_transition::mode_transition_state(output_disp_idx))
        .flatten();
    let wave = (transition.is_none() && !crate::render::auth_screen_active()
        && crate::render::blur_level() == crate::render::BlurLevel::Realtime)
        .then(|| crate::mode_transition::wave_state(output_disp_idx))
        .flatten();
    if transition.is_none() {
        if let Some(blur) = cell.blur.borrow_mut().as_mut() { blur.clear_mode_old_scene(); }
        if wave.is_none() {
            *slot.0.borrow_mut() = None;
            return;
        }
    }
    if cross_gpu { *slot.0.borrow_mut() = None; return; }
    let Some(logical) = space.output_geometry(output).map(|geometry| geometry.size) else { return; };
    let Some(mode) = output.current_mode() else { return; };
    let physical = output.current_transform().transform_size(mode.size);
    let result_size: smithay::utils::Size<i32, smithay::utils::Buffer> = (physical.w, physical.h).into();
    let own_scene = output.user_data().get::<crate::render::LensSceneSlot>()
        .and_then(|s| s.0.borrow().as_ref().map(|stash| stash.texture.clone()));
    let fallback_scene = output.user_data().get::<SceneSlot>()
        .and_then(|s| s.0.borrow().as_ref().map(|stash| stash.texture.clone()));
    let Some(texture) = own_scene.or(fallback_scene) else { *slot.0.borrow_mut() = None; return; };


    let gles: &mut GlesRenderer = AsMut::as_mut(renderer);
    let render_id = gles.context_id();
    if cell.blur.borrow().is_none() {
        match crate::gpu_blur::GpuBlur::new(gles) {
            Some(blur) => *cell.blur.borrow_mut() = Some(blur),
            None => { *slot.0.borrow_mut() = None; return; }
        }
    }
    let mut blur_guard = cell.blur.borrow_mut();
    let Some(blur) = blur_guard.as_mut() else { return; };
    let result = if let Some(t) = transition.as_ref().filter(|t| t.style != crate::mode_transition::TransitionStyle::BlackHole) {
        blur.mode_overlay(gles, &texture, result_size, t.phase, t.time, t.style, (t.r, t.g, t.b))
    } else if let Some(mode_bh) = transition {
        let center = (physical.w as f32 * 0.5, physical.h as f32 * 0.5);
        let half_diag = ((physical.w as f32).hypot(physical.h as f32)) * 0.5;
        blur.mode_blackhole(
            gles, &texture, result_size, center, mode_bh.radius * half_diag,
            mode_bh.phase, mode_bh.twist,
            (mode_bh.r, mode_bh.g, mode_bh.b, mode_bh.ring_alpha),
            mode_bh.time,
        )
    } else if let Some(wave) = wave {
        let center = (wave.x * physical.w as f32, wave.y * physical.h as f32);
        blur.wave(gles, &texture, result_size, wave.front, center, wave.alpha)
    } else {
        None
    };
    drop(blur_guard);
    let Some(multi) = result.and_then(|result| MultiTexture::from_native_texture::<GbmGlesBackend<GlesRenderer, DrmDeviceFd>>(&render_id, result)) else {
        *slot.0.borrow_mut() = None;
        return;
    };
    *slot.0.borrow_mut() = Some(Box::new(BlurParts { texture: multi, id: Id::new(), logical, commit: 0 }));
}

fn update_gpu_blur(output: &Output, renderer: &mut UdevRenderer<'_>, space: &Space<WindowElement>, cross_gpu: bool) {
    update_gpu_blur_layer::<false>(output, renderer, space, cross_gpu);   // the panels above the windows
}

/// Blurs the entire live video wallpaper (`WlrLayer::Background`, e.g. `mpvpaper`) whenever even 1 maximized app
/// window is visible. Static image wallpapers are pre-blurred directly inside `Voltrix Desktop Background`.
fn update_wallpaper_blur(output: &Output, renderer: &mut UdevRenderer<'_>, space: &Space<WindowElement>, cross_gpu: bool) {
    use crate::render::{
        auth_screen_active, capture_wallpaper_scene, has_layer_wallpaper, wallpaper_only_elements,
        wallpaper_scale_factor, BlurBelowSlot, BlurParts, GpuBlurFailed, WallpaperBlurActive, WallpaperSceneSlot,
    };
    use smithay::backend::renderer::multigpu::MultiTexture;
    use smithay::backend::renderer::{element::Id, Renderer};
    use std::cell::RefCell;

    #[derive(Default)]
    struct WallpaperBlurCell {
        blur: RefCell<Option<crate::gpu_blur::GpuBlur>>,
    }

    output.user_data().insert_if_missing(BlurBelowSlot::default);
    output.user_data().insert_if_missing(GpuBlurFailed::default);
    output.user_data().insert_if_missing(WallpaperBlurCell::default);
    let (Some(below_slot), Some(failed), Some(cell)) = (
        output.user_data().get::<BlurBelowSlot>(),
        output.user_data().get::<GpuBlurFailed>(),
        output.user_data().get::<WallpaperBlurCell>(),
    ) else {
        return;
    };

    let active = output.user_data().get::<WallpaperBlurActive>().is_some_and(|flag| flag.0.get());
    if !active || auth_screen_active() || !has_layer_wallpaper(output) || failed.0.get() {
        *below_slot.0.borrow_mut() = None;
        return;
    }

    let Some(logical) = space.output_geometry(output).map(|geometry| geometry.size) else {
        *below_slot.0.borrow_mut() = None;
        return;
    };

    let capture_scale = wallpaper_scale_factor(output);
    let (wallpaper_elements, clear_color) = wallpaper_only_elements(output, space, renderer, capture_scale);
    capture_wallpaper_scene(output, renderer, &wallpaper_elements, clear_color);

    let Some(scene_slot) = output.user_data().get::<WallpaperSceneSlot>() else { return; };
    let (texture, scene_changed) = match scene_slot.0.borrow().as_ref() {
        Some(stash) => (stash.texture.clone(), stash.changed),
        None => return,
    };
    if !scene_changed && below_slot.0.borrow().is_some() {
        return;
    }

    let gles: &mut GlesRenderer = AsMut::as_mut(renderer);
    if cell.blur.borrow().is_none() {
        match crate::gpu_blur::GpuBlur::new(gles) {
            Some(blur) => *cell.blur.borrow_mut() = Some(blur),
            None => {
                warn!(output = %output.name(), "Wallpaper GPU blur shaders failed to compile");
                failed.0.set(true);
                *below_slot.0.borrow_mut() = None;
                return;
            }
        }
    }
    let mut blur_guard = cell.blur.borrow_mut();
    let Some(blur) = blur_guard.as_mut() else { return; };
    let Some(result) = blur.run_wallpaper(gles, &texture, scene_changed) else {
        *below_slot.0.borrow_mut() = None;
        return;
    };
    if let Some(stash) = scene_slot.0.borrow_mut().as_mut() {
        stash.changed = false;
    }
    let multi = if cross_gpu {
        let Some((sz, bytes)) = crate::gpu_blur::read_back(gles, &result) else {
            *below_slot.0.borrow_mut() = None;
            return;
        };
        use smithay::backend::renderer::ImportMem;
        let Ok(tex) = renderer.import_memory(&bytes, Fourcc::Abgr8888, sz, false) else {
            *below_slot.0.borrow_mut() = None;
            return;
        };
        tex
    } else {
        let render_id = AsRef::<GlesRenderer>::as_ref(renderer).context_id();
        let Some(multi) = MultiTexture::from_native_texture::<GbmGlesBackend<GlesRenderer, DrmDeviceFd>>(&render_id, result) else {
            *below_slot.0.borrow_mut() = None;
            return;
        };
        multi
    };
    let _ = renderer.context_id();
    *below_slot.0.borrow_mut() = Some(Box::new(BlurParts {
        texture: multi,
        id: Id::new(),
        logical,
        commit: 0,
    }));
}

fn update_gpu_blur_layer<const BELOW: bool>(output: &Output, renderer: &mut UdevRenderer<'_>, space: &Space<WindowElement>, cross_gpu: bool) {
    use crate::render::{blur_level, blur_note, BlurBelowRegions, BlurBelowSlot, BlurLevel, BlurParts, BlurRegions, BlurSlot, GpuBlurFailed, SceneSlot};
    use smithay::backend::renderer::multigpu::MultiTexture;
    use smithay::backend::renderer::{element::Id, Renderer};
    use std::cell::RefCell;

    struct GpuBlurCell<const B: bool> { blur: RefCell<Option<crate::gpu_blur::GpuBlur>>, last_regions: RefCell<Vec<crate::render::BlurRegion>>, last_probe: std::cell::Cell<Option<std::time::Instant>>, probes: std::cell::Cell<u32> }
    // Not derived: a const-generic Default derive would need the const to be inferred; both layers start empty.
    impl<const B: bool> Default for GpuBlurCell<B> { fn default() -> Self { Self { blur: RefCell::new(None), last_regions: RefCell::new(Vec::new()), last_probe: std::cell::Cell::new(None), probes: std::cell::Cell::new(0) } } }

    output.user_data().insert_if_missing(BlurSlot::default);
    output.user_data().insert_if_missing(BlurBelowSlot::default);
    output.user_data().insert_if_missing(GpuBlurFailed::default);
    output.user_data().insert_if_missing(GpuBlurCell::<BELOW>::default);
    let (Some(above_slot), Some(below_slot), Some(failed), Some(cell)) = (
        output.user_data().get::<BlurSlot>(), output.user_data().get::<BlurBelowSlot>(), output.user_data().get::<GpuBlurFailed>(), output.user_data().get::<GpuBlurCell<BELOW>>(),
    ) else { return; };
    let slot = if BELOW { &below_slot.0 } else { &above_slot.0 };
    if blur_level() != BlurLevel::Realtime { *slot.borrow_mut() = None; return; }
    if failed.0.get() { *slot.borrow_mut() = None; blur_note(output, "disabled for this session after a GL failure"); return; }
    let regions = if BELOW { output.user_data().get::<BlurBelowRegions>().map(|r| r.0.borrow().clone()).unwrap_or_default() }
                  else { output.user_data().get::<BlurRegions>().map(|r| r.0.borrow().clone()).unwrap_or_default() };
    if regions.is_empty() { *slot.borrow_mut() = None; if !BELOW { blur_note(output, "no panels to blur"); } return; }
    let Some(logical) = space.output_geometry(output).map(|geometry| geometry.size) else { return; };
    // Compose the panel shapes at the monitor's real resolution so their edges are exact (see gpu_blur.rs).
    let Some(mode) = output.current_mode() else { return; };
    let physical = output.current_transform().transform_size(mode.size);
    let result_size: smithay::utils::Size<i32, smithay::utils::Buffer> = (physical.w, physical.h).into();
    let Some(scene_slot) = output.user_data().get::<SceneSlot>() else { return; };
    let (texture, scene_changed) = match scene_slot.0.borrow().as_ref() {
        Some(stash) => (stash.texture.clone(), stash.changed),
        None => { blur_note(output, "no captured scene yet"); return; }
    };
    let regions_changed = *cell.last_regions.borrow() != regions;
    if !scene_changed && !regions_changed && slot.borrow().is_some() { return; }

    let gles: &mut GlesRenderer = AsMut::as_mut(renderer);
    if cell.blur.borrow().is_none() {
        match crate::gpu_blur::GpuBlur::new(gles) {
            Some(blur) => *cell.blur.borrow_mut() = Some(blur),
            None => { warn!(output = %output.name(), "GPU blur shaders failed to compile; using the CPU blur"); failed.0.set(true); return; }
        }
    }
    let mut blur_guard = cell.blur.borrow_mut();
    let Some(blur) = blur_guard.as_mut() else { return; };
    if !blur.run(gles, &texture, scene_changed || regions_changed, &regions, logical, result_size) {
        warn!(output = %output.name(), "GPU blur pass failed; using the CPU blur");
        failed.0.set(true);
        *slot.borrow_mut() = None;
        return;
    }
    if let Some(stash) = scene_slot.0.borrow_mut().as_mut() { stash.changed = false; }
    let region_count = regions.len();
    // Evidence for session.log (opt-in via VOLTRIX_BLUR_PROBE=1 to avoid synchronous glReadPixels stalls).
    if std::env::var_os("VOLTRIX_BLUR_PROBE").is_some() && regions_changed && cell.probes.get() < 40 && cell.last_probe.get().is_none_or(|at| at.elapsed() >= std::time::Duration::from_secs(1)) {
        cell.last_probe.set(Some(std::time::Instant::now()));
        cell.probes.set(cell.probes.get() + 1);
        match blur.probe(gles, &texture, &regions, logical) {
            Some(report) => info!(output = %output.name(), "gpu blur probe: {report}"),
            None => warn!(output = %output.name(), "gpu blur probe: could not read the textures back"),
        }
    }
    *cell.last_regions.borrow_mut() = regions;
    let Some(result) = blur.result.clone() else { return; };
    let multi = if cross_gpu {
        let Some((sz, bytes)) = crate::gpu_blur::read_back(gles, &result) else {
            *slot.borrow_mut() = None;
            return;
        };
        use smithay::backend::renderer::ImportMem;
        let Ok(tex) = renderer.import_memory(&bytes, Fourcc::Abgr8888, sz, false) else {
            warn!(output = %output.name(), "Cross-GPU blur texture could not be imported via memory");
            *slot.borrow_mut() = None;
            return;
        };
        tex
    } else {
        let render_id = AsRef::<GlesRenderer>::as_ref(renderer).context_id();
        // from_native_texture returns an Option: storing that Option itself made the stored type BlurParts<Option<MultiTexture>>,
        // which never matches the renderer's MultiTexture in blur_elements, so the finished blur was silently never drawn.
        let Some(multi) = MultiTexture::from_native_texture::<GbmGlesBackend<GlesRenderer, DrmDeviceFd>>(&render_id, result) else {
            warn!(output = %output.name(), "GPU blur texture could not be wrapped for the multi-GPU renderer");
            *slot.borrow_mut() = None;
            return;
        };
        multi
    };
    let _ = renderer.context_id();
    // A new element id every time the content changes makes the damage tracker redraw the blurred area.
    *slot.borrow_mut() = Some(Box::new(BlurParts { texture: multi, id: Id::new(), logical, commit: 0 }));
    blur_note(output, &format!("running{}: {region_count} panel(s), output {}x{}", if BELOW { " (under the windows)" } else { "" }, logical.w, logical.h));
}

fn configured_display_fps_mhz() -> Option<i32> {
    use std::sync::Mutex;
    static CACHE: Mutex<Option<(std::time::Instant, Option<i32>)>> = Mutex::new(None);
    let now = std::time::Instant::now();
    if let Ok(mut guard) = CACHE.lock() {
        if let Some((last, val)) = *guard {
            if now.duration_since(last) < Duration::from_millis(500) {
                return val;
            }
        }
        let val = std::env::var_os("HOME")
            .map(|h| std::path::PathBuf::from(h).join(".config/voltrix/display-fps.conf"))
            .and_then(|p| std::fs::read_to_string(p).ok())
            .and_then(|s| s.trim().parse::<i32>().ok())
            .filter(|&fps| (24..=360).contains(&fps))
            .map(|fps| fps * 1000);
        *guard = Some((now, val));
        return val;
    }
    None
}


fn is_internal_panel(interface: connector::Interface) -> bool {
    matches!(interface, connector::Interface::EmbeddedDisplayPort | connector::Interface::LVDS | connector::Interface::DSI)
}

fn display_config_path() -> Option<std::path::PathBuf> {
    std::env::var_os("XDG_CONFIG_HOME")
        .map(std::path::PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|h| std::path::PathBuf::from(h).join(".config")))
        .map(|b| b.join("voltrix").join("display.json"))
}

fn display_config_stamp() -> Option<std::time::SystemTime> {
    std::fs::metadata(display_config_path()?).and_then(|m| m.modified()).ok()
}

/// `refresh_hz` from ~/.config/voltrix/display.json, e.g. {"refresh_hz": 60}.
fn wanted_refresh() -> Option<u32> {
    let text = std::fs::read_to_string(display_config_path()?).ok()?;
    parse_refresh_hz(&text)
}

fn parse_refresh_hz(json: &str) -> Option<u32> {
    let rest = &json[json.find("\"refresh_hz\"")? + 12..];
    let rest = rest[rest.find(':')? + 1..].trim_start();
    let digits: String = rest.chars().take_while(|c| c.is_ascii_digit()).collect();
    digits.parse().ok().filter(|hz| (24..=500).contains(hz))
}

/// The mode with `base`'s resolution whose refresh rate is closest to `hz`.
fn pick_refresh_mode(
    modes: &[smithay::reexports::drm::control::Mode],
    base: smithay::reexports::drm::control::Mode,
    hz: u32,
) -> Option<smithay::reexports::drm::control::Mode> {
    modes
        .iter()
        .filter(|m| m.size() == base.size())
        .min_by_key(|m| (m.vrefresh() as i64 - hz as i64).abs())
        .copied()
}

/// Writes the panel's real refresh rates at its current resolution to $XDG_RUNTIME_DIR/voltrix/panel-rates
/// (e.g. "60 165"), so tools like LWT list what the panel supports rather than what Xwayland reports.
fn publish_panel_rates(modes: &[smithay::reexports::drm::control::Mode], base: smithay::reexports::drm::control::Mode) {
    let Some(dir) = std::env::var_os("XDG_RUNTIME_DIR").map(|d| std::path::PathBuf::from(d).join("voltrix")) else { return };
    let mut rates: Vec<u32> = modes.iter().filter(|m| m.size() == base.size()).map(|m| m.vrefresh()).collect();
    rates.sort_unstable();
    rates.dedup();
    let text = rates.iter().map(u32::to_string).collect::<Vec<_>>().join(" ");
    let _ = std::fs::create_dir_all(&dir).and_then(|_| std::fs::write(dir.join("panel-rates"), text + "\n"));
}

#[cfg(test)]
mod refresh_tests {
    use super::parse_refresh_hz;

    #[test]
    fn parses_refresh_hz() {
        assert_eq!(parse_refresh_hz(r#"{"refresh_hz": 60}"#), Some(60));
        assert_eq!(parse_refresh_hz(r#"{ "other": 1, "refresh_hz":165 }"#), Some(165));
        assert_eq!(parse_refresh_hz(r#"{"refresh_hz": "x"}"#), None);
        assert_eq!(parse_refresh_hz(r#"{"refresh_hz": 5}"#), None);
        assert_eq!(parse_refresh_hz("{}"), None);
    }
}
