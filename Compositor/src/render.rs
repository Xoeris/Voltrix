use smithay::{
    backend::allocator::Fourcc,
    backend::renderer::{
        Color32F, ExportMem, ImportAll, ImportMem, Offscreen, Renderer,
        damage::{Error as OutputDamageTrackerError, OutputDamageTracker, RenderOutputResult},
        element::{
            AsRenderElements, RenderElement, Wrap,
            memory::MemoryRenderBufferRenderElement,
            solid::SolidColorRenderElement,
            surface::WaylandSurfaceRenderElement,
            utils::{
                ConstrainAlign, ConstrainScaleBehavior, CropRenderElement, RelocateRenderElement,
                RescaleRenderElement,
            },
        },
    },
    desktop::{layer_map_for_output, space::{
        ConstrainBehavior, ConstrainReference, Space, SpaceElement, SpaceRenderElements, constrain_space_element,
    }},
    output::Output,
    utils::{Buffer, IsAlive, Logical, Physical, Point, Rectangle, Scale, Size},
};
use smithay::backend::renderer::gles::GlesTexture;
use std::cell::{Cell, RefCell};

#[cfg(feature = "debug")]
use crate::drawing::FpsElement;
use crate::{
    drawing::{CLEAR_COLOR, CLEAR_COLOR_FULLSCREEN, PointerRenderElement},
    shell::{FullscreenSurface, WindowElement, WindowRenderElement},
};
use smithay::wayland::shell::wlr_layer::Layer as WlrLayer;


#[derive(Default)]
struct ShowDesktopState(Cell<bool>);

pub(crate) fn set_show_desktop(output: &Output, enabled: bool) {
    output.user_data().insert_if_missing(ShowDesktopState::default);
    if let Some(state) = output.user_data().get::<ShowDesktopState>() {
        state.0.set(enabled);
    }
}

fn show_desktop_enabled(output: &Output) -> bool {
    crate::state::projection_source(output).user_data().get::<ShowDesktopState>().is_some_and(|state| state.0.get())
}

smithay::backend::renderer::element::render_elements! {
    pub CustomRenderElements<R> where
        R: ImportAll + ImportMem;
    Pointer=PointerRenderElement<R>,
    Solid=SolidColorRenderElement,
    Memory=MemoryRenderBufferRenderElement<R>,
    Surface=WaylandSurfaceRenderElement<R>,
    Blur=smithay::backend::renderer::element::texture::TextureRenderElement<R::TextureId>,
    #[cfg(feature = "debug")]
    // Note: We would like to borrow this element instead, but that would introduce
    // a feature-dependent lifetime, which introduces a lot more feature bounds
    // as the whole type changes and we can't have an unused lifetime (for when "debug" is disabled)
    // in the declaration.
    Fps=FpsElement<R::TextureId>,
}

/// The desktop behind the panels, rendered small by `capture_backdrop`, waiting for the GPU blur (realtime level).
/// One-line diagnostics for the real-time blur: logged only when the message for an output changes, so a silent skip
/// (no panels published, no scene captured, ...) is visible in session.log without spamming it.
pub(crate) fn blur_note(output: &Output, message: &str) {
    thread_local! { static LAST: RefCell<std::collections::HashMap<String, String>> = RefCell::new(std::collections::HashMap::new()); }
    LAST.with(|last| {
        let mut last = last.borrow_mut();
        // One slot per output and kind of message ("drawing ..." vs "running: ..."), so two notes that alternate every
        // frame do not log every frame.
        let key = format!("{}|{}", output.name(), message.split(':').next().unwrap_or(message).split(' ').next().unwrap_or(""));
        if last.get(&key).map(String::as_str) != Some(message) {
            tracing::info!(output = %output.name(), "gpu blur: {message}");
            last.insert(key, message.to_string());
        }
    });
}

/// The whole texture as the source rectangle of a TextureRenderElement. Without it smithay uses the element's logical
/// size as the source in texture pixels, so a texture smaller than the output (the blur) repeats 4 x 4 across the screen
/// and one larger than it (the frozen screen) shows only its top-left part.
pub(crate) fn full_source<T: smithay::backend::renderer::Texture>(texture: &T) -> Rectangle<f64, Logical> {
    let size = texture.size();
    Rectangle::from_size((f64::from(size.w), f64::from(size.h)).into())
}

pub(crate) struct SceneStash { pub texture: GlesTexture, pub changed: bool }

// ───────────────────────────── display-change zoom ─────────────────────────────
// Windows 11-style animation when an external display is plugged in: every screen zooms out a little over black, holds
// while the new layout settles, and zooms back in. udev.rs draws it (`apply_display_zoom`); this is only the clock.
static DISPLAY_ZOOM_STARTED: std::sync::Mutex<Option<std::time::Instant>> = std::sync::Mutex::new(None);
static COMPOSITOR_STARTED: std::sync::LazyLock<std::time::Instant> = std::sync::LazyLock::new(std::time::Instant::now);
const ZOOM_OUT_MS: f64 = 260.0;
const ZOOM_HOLD_MS: f64 = 600.0;   // a monitor needs a moment to show its first frame
const ZOOM_IN_MS: f64 = 340.0;
const ZOOM_DEPTH: f64 = 0.90;   // smallest scale reached

/// Outputs found while the compositor starts up are connected without the animation.
pub(crate) fn display_zoom_allowed() -> bool { COMPOSITOR_STARTED.elapsed() > std::time::Duration::from_secs(8) }

pub(crate) fn start_display_zoom() {
    if let Ok(mut started) = DISPLAY_ZOOM_STARTED.lock() { *started = Some(std::time::Instant::now()); }
}

/// The current whole-screen scale while the animation runs, None when it is not running.
pub(crate) fn display_zoom_scale() -> Option<f64> {
    let mut started = DISPLAY_ZOOM_STARTED.lock().ok()?;
    let t = started.as_ref()?.elapsed().as_secs_f64() * 1000.0;
    if t >= ZOOM_OUT_MS + ZOOM_HOLD_MS + ZOOM_IN_MS { *started = None; return None; }
    let ease_out = |x: f64| 1.0 - (1.0 - x).powi(3);
    let ease_in_out = |x: f64| if x < 0.5 { 4.0 * x * x * x } else { 1.0 - (-2.0 * x + 2.0).powi(3) / 2.0 };
    Some(if t < ZOOM_OUT_MS {
        1.0 - (1.0 - ZOOM_DEPTH) * ease_out(t / ZOOM_OUT_MS)
    } else if t < ZOOM_OUT_MS + ZOOM_HOLD_MS {
        ZOOM_DEPTH
    } else {
        ZOOM_DEPTH + (1.0 - ZOOM_DEPTH) * ease_in_out((t - ZOOM_OUT_MS - ZOOM_HOLD_MS) / ZOOM_IN_MS)
    })
}

/// A still copy of the desktop (apps and wallpaper, never the shell overlay) shown instead of the live scene while an
/// advanced screenshot is being composed, so the picture you select from is exactly the picture that gets saved.
/// A window whose app was asked to close: its picture is kept each frame so it can be squeezed into its icon once the
/// app has really closed it (after any confirmation dialog), see `udev::update_window_warps`.
pub(crate) struct CloseGhost {
    pub window: crate::shell::WindowElement,
    pub texture: Option<smithay::backend::renderer::gles::GlesTexture>,
    pub context_id: Option<smithay::backend::renderer::ContextId<smithay::backend::renderer::gles::GlesTexture>>,
    pub geometry: Rectangle<i32, Logical>,
    pub target: Rectangle<i32, Logical>,
    pub requested: std::time::Instant,
    pub gone_at: Option<std::time::Instant>,
}

thread_local! {
    static WARPED: RefCell<std::collections::HashSet<u64>> = RefCell::new(std::collections::HashSet::new());
    pub(crate) static CLOSE_GHOSTS: RefCell<std::collections::HashMap<u64, CloseGhost>> = RefCell::new(std::collections::HashMap::new());
}

/// True while the compositor draws this window (frame id) from a bent copy instead of the window itself.
pub fn is_warped(frame_id: u64) -> bool { WARPED.with(|set| set.borrow().contains(&frame_id)) }
pub(crate) fn clear_warped() { WARPED.with(|set| set.borrow_mut().clear()); }
pub(crate) fn set_warped(frame_id: u64, on: bool) {
    WARPED.with(|set| { if on { set.borrow_mut().insert(frame_id); } else { set.borrow_mut().remove(&frame_id); } });
}

pub fn begin_close_ghost(window: &crate::shell::WindowElement, frame_id: u64, geometry: Rectangle<i32, Logical>, target: Rectangle<i32, Logical>) {
    CLOSE_GHOSTS.with(|ghosts| { ghosts.borrow_mut().insert(frame_id, CloseGhost {
        window: window.clone(), texture: None, context_id: None, geometry, target, requested: std::time::Instant::now(), gone_at: None,
    }); });
}

#[derive(Default)]
pub(crate) struct FrozenSlot(pub RefCell<Option<Box<dyn std::any::Any>>>);
pub(crate) struct FrozenParts<T> { pub texture: T, pub id: smithay::backend::renderer::element::Id, pub logical: Size<i32, Logical> }

/// The shell writes `capture-freeze-N` (N = display index) while the advanced screenshot menu, region selection or window
/// picker is open. A file older than two minutes is a leftover of a crashed shell and is removed, so the screen can
/// never stay frozen.
pub(crate) fn freeze_requested(output: &Output) -> bool {
    let Some(directory) = frame_assets_directory() else { return false; };
    let path = directory.join(format!("capture-freeze-{}", display_index_of(&crate::state::projection_source(output))));
    let Ok(metadata) = std::fs::metadata(&path) else { return false; };
    let stale = metadata.modified().ok().and_then(|modified| modified.elapsed().ok())
        .is_some_and(|age| age > std::time::Duration::from_secs(120));
    if stale { let _ = std::fs::remove_file(&path); return false; }
    true
}

fn frozen_element<R>(output: &Output, renderer: &R) -> Option<OutputRenderElements<R, WindowRenderElement<R>>>
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    let slot = output.user_data().get::<FrozenSlot>()?;
    let guard = slot.0.borrow();
    let parts = guard.as_ref()?.downcast_ref::<FrozenParts<R::TextureId>>()?;
    let element = smithay::backend::renderer::element::texture::TextureRenderElement::from_static_texture(
        parts.id.clone(), renderer.context_id(), (0.0, 0.0), parts.texture.clone(), 1,
        smithay::utils::Transform::Normal, Some(1.0), Some(full_source(&parts.texture)), Some(parts.logical), None,
        smithay::backend::renderer::element::Kind::Unspecified,
    );
    Some(OutputRenderElements::from(CustomRenderElements::Blur(element)))
}
#[derive(Default)]
pub(crate) struct SceneSlot(pub RefCell<Option<SceneStash>>);
/// The lens' own copy of the scene, taken WITH the shell overlay so the whole compositor is present. The panel blur keeps using `SceneSlot`,
/// which never has the overlay.
#[derive(Default)]
pub(crate) struct LensSceneSlot(pub RefCell<Option<SceneStash>>);
#[derive(Default)]
pub(crate) struct LensCapture(pub RefCell<BackdropCaptureResources>);
static LENS_SCENE_PASS: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
/// True only while the lens scene is being built: the shell overlay is included and the lens layer itself is left out.
pub(crate) fn set_lens_scene_pass(on: bool) { LENS_SCENE_PASS.store(on, std::sync::atomic::Ordering::Relaxed); }
pub(crate) fn lens_scene_pass() -> bool { LENS_SCENE_PASS.load(std::sync::atomic::Ordering::Relaxed) }
/// Panel rectangles (logical, output-local) and corner radii published by the shell for the GPU blur.
#[derive(Default)]
pub(crate) struct BlurRegions(pub RefCell<Vec<BlurRegion>>);
/// Panel shapes whose blur is drawn UNDER the app windows, with their own finished blur.
#[derive(Default)]
pub(crate) struct BlurBelowRegions(pub RefCell<Vec<BlurRegion>>);
#[derive(Default)]
pub(crate) struct BlurBelowSlot(pub RefCell<Option<Box<dyn std::any::Any>>>);
/// True when at least one maximized app window is visible and the whole wallpaper should be blurred.
#[derive(Default)]
pub(crate) struct WallpaperBlurActive(pub Cell<bool>);
/// Wallpaper-only scene capture for blurring live video wallpapers (`mpvpaper`) without app-window bleed.
#[derive(Default)]
pub(crate) struct WallpaperSceneSlot(pub RefCell<Option<SceneStash>>);
#[derive(Default)]
pub(crate) struct WallpaperCapture(pub RefCell<BackdropCaptureResources>);
/// One panel: exact logical float rect `[x, y, w, h]`, style flag (`< 0.0` = flat/no-meniscus),
/// chamfer cuts `(tl, tr, br, bl)`, per-corner radii `(tl, tr, br, bl)`, and cumulative panel opacity `(0..1)`.
pub(crate) type BlurRegion = ([f32; 4], f32, [f32; 4], [f32; 4], f32);
/// The finished blur element, type-erased because the renderer type is only known where it is built (udev).
#[derive(Default)]
pub(crate) struct BlurSlot(pub RefCell<Option<Box<dyn std::any::Any>>>);

/// The black-hole lens over the whole output (see gpu_blur.rs `GpuBlur::lens`), stored like the panel blur.
#[derive(Default)]
pub(crate) struct LensSlot(pub RefCell<Option<Box<dyn std::any::Any>>>);

/// Draws the stored lens texture above the desktop and below the shell overlay, like the panel blur.
pub(crate) fn auth_screen_active() -> bool {
    crate::state::LOCKED_RENDER.load(std::sync::atomic::Ordering::Relaxed)
        || crate::state::SESSION_SELECTOR_ACTIVE.load(std::sync::atomic::Ordering::Relaxed)
}

/// The blur under the app windows: the same finished-texture element as `blur_elements`, taken from the second slot.
fn blur_below_elements<R>(output: &Output, renderer: &R) -> Vec<OutputRenderElements<R, WindowRenderElement<R>>>
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    let Some(slot) = output.user_data().get::<BlurBelowSlot>() else { return Vec::new(); };
    let guard = slot.0.borrow();
    let Some(parts) = guard.as_ref().and_then(|boxed| boxed.downcast_ref::<BlurParts<R::TextureId>>()) else { return Vec::new(); };
    let element = smithay::backend::renderer::element::texture::TextureRenderElement::from_static_texture(
        parts.id.clone(), renderer.context_id(), (0.0, 0.0), parts.texture.clone(), 1,
        smithay::utils::Transform::Normal, Some(1.0), Some(full_source(&parts.texture)), Some(parts.logical), None,
        smithay::backend::renderer::element::Kind::Unspecified,
    );
    vec![OutputRenderElements::from(CustomRenderElements::Blur(element))]
}

fn lens_layer_elements<R>(output: &Output, renderer: &R) -> Vec<OutputRenderElements<R, WindowRenderElement<R>>>
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    if lens_scene_pass() { return Vec::new(); }
    let Some(slot) = output.user_data().get::<LensSlot>() else { return Vec::new(); };
    let guard = slot.0.borrow();
    let Some(parts) = guard.as_ref().and_then(|boxed| boxed.downcast_ref::<BlurParts<R::TextureId>>()) else { return Vec::new(); };
    let element = smithay::backend::renderer::element::texture::TextureRenderElement::from_static_texture(
        parts.id.clone(), renderer.context_id(), (0.0, 0.0), parts.texture.clone(), 1,
        smithay::utils::Transform::Normal, Some(1.0), Some(full_source(&parts.texture)), Some(parts.logical), None,
        smithay::backend::renderer::element::Kind::Unspecified,
    );
    vec![OutputRenderElements::from(CustomRenderElements::Blur(element))]
}
/// Set when the GL driver refused the blur shaders; the output then stays on the CPU path.
#[derive(Default)]
pub(crate) struct GpuBlurFailed(pub Cell<bool>);

/// What the udev side stores for the blur: the finished texture plus how large it is drawn (logical output size).
pub(crate) struct BlurParts<T> { pub texture: T, pub id: smithay::backend::renderer::element::Id, pub logical: Size<i32, Logical>, pub commit: u64 }

fn blur_elements<R>(output: &Output, renderer: &R) -> Vec<OutputRenderElements<R, WindowRenderElement<R>>>
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    let Some(slot) = output.user_data().get::<BlurSlot>() else { return Vec::new(); };
    let guard = slot.0.borrow();
    let Some(parts) = guard.as_ref().and_then(|boxed| boxed.downcast_ref::<BlurParts<R::TextureId>>()) else {
        // The stored blur has another texture type than this renderer: nothing can be drawn (this used to be silent).
        if guard.is_some() { blur_note(output, "NOT drawn: the blur texture type does not match the renderer"); }
        return Vec::new();
    };
    blur_note(output, &format!("drawing the blur under the shell overlay (logical {}x{})", parts.logical.w, parts.logical.h));
    let element = smithay::backend::renderer::element::texture::TextureRenderElement::from_static_texture(
        parts.id.clone(), renderer.context_id(), (0.0, 0.0), parts.texture.clone(), 1,
        smithay::utils::Transform::Normal, Some(1.0), Some(full_source(&parts.texture)), Some(parts.logical), None,
        smithay::backend::renderer::element::Kind::Unspecified,
    );
    let _ = parts.commit;
    vec![OutputRenderElements::from(CustomRenderElements::Blur(element))]
}

#[derive(Default)]
pub(crate) struct BackdropCaptureResources {
    last_capture: Option<std::time::Instant>,
    size: Option<Size<i32, Buffer>>,
    scale: Option<f64>,
    initialized: bool,
    export_pending: bool,
    target: Option<GlesTexture>,
    tracker: Option<OutputDamageTracker>,
    /// Smoothed cost of one capture in milliseconds, and the extra delay added when captures get expensive.
    cost_ms: f32,
    extra_interval_ms: u64,
}

/// Blur quality, chosen with `vlt set blur high|balanced|wallpaper|off` (file `~/.config/voltrix/blur.json`).
/// High and Balanced capture the desktop behind the shell panels at a small size; Wallpaper and Off capture nothing
/// (the shell then uses a blurred wallpaper, or solid panels).
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub(crate) enum BlurLevel { Realtime, High, Balanced, Wallpaper, Off }

impl BlurLevel {
    fn capture_width(self) -> i32 {
        match self {
            Self::Realtime => if crate::gpu_blur::crystal_style() { 1440 } else { 480 },
            Self::High => 384,
            _ => 256,
        }
    }
    fn base_interval_ms(self) -> u64 { match self { Self::Realtime => 0, Self::High => 50, _ => 100 } }
}

pub(crate) fn blur_level() -> BlurLevel {
    use std::sync::{Mutex, OnceLock};
    static CACHE: OnceLock<Mutex<(std::time::Instant, BlurLevel)>> = OnceLock::new();
    let cache = CACHE.get_or_init(|| Mutex::new((std::time::Instant::now() - std::time::Duration::from_secs(10), BlurLevel::Balanced)));
    let Ok(mut guard) = cache.lock() else { return BlurLevel::Balanced; };
    if guard.0.elapsed() >= std::time::Duration::from_secs(1) {
        let root = std::env::var_os("XDG_CONFIG_HOME").map(std::path::PathBuf::from)
            .or_else(|| std::env::var_os("HOME").map(|home| std::path::PathBuf::from(home).join(".config")));
        let text = root.and_then(|root| std::fs::read_to_string(root.join("voltrix").join("blur.json")).ok()).unwrap_or_default();
        guard.1 = if text.contains("\"realtime\"") { BlurLevel::Realtime }
            else if text.contains("\"high\"") { BlurLevel::High }
            else if text.contains("\"wallpaper\"") { BlurLevel::Wallpaper }
            else if text.contains("\"off\"") { BlurLevel::Off }
            else { BlurLevel::Balanced };
        guard.0 = std::time::Instant::now();
    }
    guard.1
}

/// Blur by three box-blur passes (a close match for a Gaussian) using running sums: the cost depends only on the
/// image size, never on the blur radius.
fn fast_blur(image: &mut image::RgbaImage, sigma: f32) {
    let (width, height) = (image.width() as usize, image.height() as usize);
    if width == 0 || height == 0 || sigma < 0.5 { return; }
    let radius = (((12.0 * sigma * sigma / 3.0 + 1.0).sqrt() - 1.0) / 2.0).round().max(1.0) as usize;
    let stride = width * 4;
    let mut scratch = vec![0u8; image.as_raw().len()];
    let data: &mut [u8] = image.as_mut();
    for _ in 0..3 {
        box_pass(data, &mut scratch, height, width, 4, stride, radius);       // horizontal: data -> scratch
        box_pass(&scratch, data, width, height, stride, 4, radius);           // vertical: scratch -> data
    }
}

/// One 1-D box pass over `lines` lines of `len` pixels; `step` is the distance between pixels of a line and
/// `line_step` between lines (both in bytes). Edges clamp.
fn box_pass(src: &[u8], dst: &mut [u8], lines: usize, len: usize, step: usize, line_step: usize, radius: usize) {
    let window = (radius * 2 + 1) as u32;
    for line in 0..lines {
        let base = line * line_step;
        let at = |index: isize| -> usize { base + (index.clamp(0, len as isize - 1) as usize) * step };
        let mut sums = [0u32; 4];
        for offset in -(radius as isize)..=(radius as isize) {
            let i = at(offset);
            for c in 0..4 { sums[c] += u32::from(src[i + c]); }
        }
        for x in 0..len {
            let out = base + x * step;
            for c in 0..4 { dst[out + c] = (sums[c] / window) as u8; }
            let (leave, enter) = (at(x as isize - radius as isize), at(x as isize + radius as isize + 1));
            for c in 0..4 { sums[c] = sums[c] + u32::from(src[enter + c]) - u32::from(src[leave + c]); }
        }
    }
}

impl<R: Renderer> std::fmt::Debug for CustomRenderElements<R> {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Pointer(arg0) => f.debug_tuple("Pointer").field(arg0).finish(),
            Self::Surface(arg0) => f.debug_tuple("Surface").field(arg0).finish(),
            Self::Solid(arg0) => f.debug_tuple("Solid").field(arg0).finish(),
            Self::Memory(arg0) => f.debug_tuple("Memory").field(arg0).finish(),
            Self::Blur(arg0) => f.debug_tuple("Blur").field(arg0).finish(),
            #[cfg(feature = "debug")]
            Self::Fps(arg0) => f.debug_tuple("Fps").field(arg0).finish(),
            Self::_GenericCatcher(arg0) => f.debug_tuple("_GenericCatcher").field(arg0).finish(),
        }
    }
}

smithay::backend::renderer::element::render_elements! {
    pub OutputRenderElements<R, E> where R: ImportAll + ImportMem;
    Space=SpaceRenderElements<R, E>,
    Window=Wrap<E>,
    Custom=CustomRenderElements<R>,
    Preview=CropRenderElement<RelocateRenderElement<RescaleRenderElement<WindowRenderElement<R>>>>,
    ClippedPreview=CropRenderElement<CropRenderElement<RelocateRenderElement<RescaleRenderElement<WindowRenderElement<R>>>>>,
}

pub(crate) fn capture_backdrop<R>(
    output: &Output,
    renderer: &mut R,
    elements: &[OutputRenderElements<R, WindowRenderElement<R>>],
    clear_color: Color32F,
    for_lens: bool,
) where
    R: Renderer + ImportAll + ImportMem + ExportMem + Offscreen<GlesTexture>,
    R::TextureId: Clone + Send + 'static,
{
    // The frame-assets directory is created by AnvilState and passed only to
    // its shell child. The compositor derives the same path from its PID.
    let Some(runtime) = std::env::var_os("XDG_RUNTIME_DIR") else { return; };
    let path = std::path::PathBuf::from(runtime)
        .join(format!("voltrix-frame-{}", std::process::id()))
        .join("backdrop.rgba");
    // Wallpaper / Off: the shell draws a blurred wallpaper or solid panels; the desktop is never captured.
    let level = blur_level();
    if for_lens && level != BlurLevel::Realtime && !crate::mode_transition::any_mode_transition_active() { return; }
    if matches!(level, BlurLevel::Wallpaper | BlurLevel::Off) {
        if path.exists() { let _ = std::fs::remove_file(&path); }
        return;
    }
    let Some(mode) = output.current_mode() else { return; };
    // Capture in the logical desktop's orientation, independently of the
    // scanout transform (including Winit's synthetic Flipped180).
    let size = output.current_transform().transform_size(mode.size);
    let buffer_size = if for_lens { lens_capture_size(size) } else { backdrop_capture_size(size) };
    let (capture_width, capture_height) = (buffer_size.w, buffer_size.h);
    let capture_scale = output.current_scale().fractional_scale()
        * capture_width as f64 / size.w.max(1) as f64;
    let physical_size = Size::<i32, Physical>::from((capture_width, capture_height));
    output.user_data().insert_if_missing(|| RefCell::new(BackdropCaptureResources::default()));
    output.user_data().insert_if_missing(LensCapture::default);
    let resources_cell: &RefCell<BackdropCaptureResources> = if for_lens {
        let Some(cell) = output.user_data().get::<LensCapture>() else { return; };
        &cell.0
    } else {
        let Some(cell) = output.user_data().get::<RefCell<BackdropCaptureResources>>() else { return; };
        cell
    };
    let Ok(mut resources) = resources_cell.try_borrow_mut() else { return; };
    // GPU readback and CPU blur must not run at the monitor's refresh rate.
    // Keep this budget independent of app rendering and input processing.
    let now = std::time::Instant::now();
    if !for_lens && resources.size == Some(buffer_size) && resources.scale == Some(capture_scale)
        && resources.last_capture.is_some_and(|last| now.duration_since(last) < std::time::Duration::from_millis(level.base_interval_ms() + resources.extra_interval_ms))
    {
        return;
    }
    resources.last_capture = Some(now);
    let started = now;
    if resources.size != Some(buffer_size) || resources.scale != Some(capture_scale) {
        let Ok(target) = renderer.create_buffer(Fourcc::Argb8888, buffer_size) else { return; };
        resources.target = Some(target);
        resources.tracker = Some(OutputDamageTracker::new(
            physical_size,
            capture_scale,
            smithay::utils::Transform::Normal,
        ));
        resources.size = Some(buffer_size);
        resources.scale = Some(capture_scale);
        resources.initialized = false;
        resources.export_pending = true;
    }
    {
        let BackdropCaptureResources { target, tracker, initialized, export_pending, .. } = &mut *resources;
        let Some(target) = target.as_mut() else { return; };
        let Some(tracker) = tracker.as_mut() else { return; };
        let scene_handle = target.clone();
        let Ok(mut framebuffer) = renderer.bind(target) else { return; };
        let age = if *initialized { 1 } else { 0 };
        let Ok(rendered) = tracker.render_output(renderer, &mut framebuffer, age, elements, clear_color) else { return; };
        *export_pending |= rendered.damage.is_some();
        *initialized = true;
        drop(rendered);
        if level == BlurLevel::Realtime {
            // GPU path: keep the texture for the shader blur (see gpu_blur.rs); nothing is read back or written.
            drop(framebuffer);
            if for_lens {
                output.user_data().insert_if_missing(LensSceneSlot::default);
                if let Some(slot) = output.user_data().get::<LensSceneSlot>() {
                    *slot.0.borrow_mut() = Some(SceneStash { texture: scene_handle, changed: *export_pending });
                }
                *export_pending = false;
            } else {
                output.user_data().insert_if_missing(SceneSlot::default);
                if let Some(slot) = output.user_data().get::<SceneSlot>() {
                    *slot.0.borrow_mut() = Some(SceneStash { texture: scene_handle, changed: *export_pending });
                }
                *export_pending = false;
                if path.exists() { let _ = std::fs::remove_file(&path); }
            }
        } else if *export_pending || !path.is_file() {
            let region = Rectangle::<i32, Buffer>::from_size(buffer_size);
            let Ok(mapping) = renderer.copy_framebuffer(&framebuffer, region, Fourcc::Argb8888) else { return; };
            let Ok(pixels) = renderer.map_texture(&mapping) else { return; };
            // Smithay's Normal projection puts logical top in the first
            // readback row. This normalized capture needs no extra row flip.
            let Some(image) = image::RgbaImage::from_raw(capture_width as u32, capture_height as u32, pixels.to_vec()) else { return; };
            let mut blurred = image;
            fast_blur(&mut blurred, 2.7 * capture_width as f32 / 256.0);
            if write_backdrop(&path, &blurred) { *export_pending = false; }
        }
    }
    // Adapt like the system compositors do under load: when captures get expensive, capture less often; when the
    // cost drops again, go back to the normal rate.
    if for_lens { return; }
    let cost = started.elapsed().as_secs_f32() * 1000.0;
    resources.cost_ms = if resources.cost_ms == 0.0 { cost } else { resources.cost_ms * 0.8 + cost * 0.2 };
    if resources.cost_ms > 8.0 { resources.extra_interval_ms = (resources.extra_interval_ms * 2 + 40).min(400); }
    else if resources.cost_ms < 3.0 { resources.extra_interval_ms /= 2; }
}

/// True when a layer-shell background surface (such as `mpvpaper` live video wallpaper) is active on this output.
pub(crate) fn has_layer_wallpaper(output: &Output) -> bool {
    let map = layer_map_for_output(output);
    map.layers().any(|layer| matches!(layer.layer(), WlrLayer::Background | WlrLayer::Bottom))
}

fn wallpaper_capture_size(size: Size<i32, Physical>) -> Size<i32, Buffer> {
    capture_size_for(size, 480)
}

pub(crate) fn wallpaper_scale_factor(output: &Output) -> f64 {
    output.current_mode()
        .map(|mode| {
            let size = output.current_transform().transform_size(mode.size);
            wallpaper_capture_size(size).w as f64 / size.w.max(1) as f64
        })
        .unwrap_or(1.0)
}

/// Render elements containing ONLY the wallpaper layers (live video `WlrLayer::Background | WlrLayer::Bottom`
/// and `WindowRole::Background`), with zero app windows or shell overlay.
pub(crate) fn wallpaper_only_elements<R>(
    output: &Output,
    space: &Space<WindowElement>,
    renderer: &mut R,
    render_scale_factor: f64,
) -> (Vec<OutputRenderElements<R, WindowRenderElement<R>>>, Color32F)
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    let mut elements = layer_surface_elements(renderer, output, render_scale_factor, |layer| {
        matches!(layer, WlrLayer::Background | WlrLayer::Bottom)
    });
    if let Some(output_geo) = space.output_geometry(output) {
        let scale = Scale::from(output.current_scale().fractional_scale() * render_scale_factor);
        let mut found_background = false;
        for window in space.elements_for_output(output).rev() {
            if window.role() != crate::shell::WindowRole::Background { continue; }
            if window.shell_output() != Some(crate::state::projection_source(output)) { continue; }
            found_background = true;
            let location = space.element_location(window).unwrap_or(output_geo.loc)
                - window.geometry().loc - output_geo.loc;
            elements.extend(
                window.render_elements_with_output_origin::<R, WindowRenderElement<R>>(
                    renderer,
                    location.to_physical_precise_round(scale),
                    scale,
                    1.0,
                    output_geo.loc,
                    None,
                ).into_iter().map(|element| OutputRenderElements::Space(
                    SpaceRenderElements::Element(Wrap::from(element))
                )),
            );
        }
        if !found_background {
            elements.extend(shell_background_fallback(renderer, space, output, render_scale_factor));
        }
    }
    (elements, CLEAR_COLOR)
}

/// Captures only the wallpaper into an offscreen GPU texture for whole-wallpaper blur under maximized windows.
pub(crate) fn capture_wallpaper_scene<R>(
    output: &Output,
    renderer: &mut R,
    elements: &[OutputRenderElements<R, WindowRenderElement<R>>],
    clear_color: Color32F,
) where
    R: Renderer + ImportAll + ImportMem + Offscreen<GlesTexture>,
    R::TextureId: Clone + Send + 'static,
{
    let Some(mode) = output.current_mode() else { return; };
    let size = output.current_transform().transform_size(mode.size);
    let buffer_size = wallpaper_capture_size(size);
    let (capture_width, capture_height) = (buffer_size.w, buffer_size.h);
    let capture_scale = output.current_scale().fractional_scale()
        * capture_width as f64 / size.w.max(1) as f64;
    let physical_size = Size::<i32, Physical>::from((capture_width, capture_height));
    output.user_data().insert_if_missing(WallpaperCapture::default);
    let Some(cell) = output.user_data().get::<WallpaperCapture>() else { return; };
    let Ok(mut resources) = cell.0.try_borrow_mut() else { return; };
    let now = std::time::Instant::now();
    if resources.size == Some(buffer_size)
        && resources.scale == Some(capture_scale)
        && resources.last_capture.is_some_and(|last| now.duration_since(last) < std::time::Duration::from_millis(33))
    {
        return;
    }
    resources.last_capture = Some(now);
    if resources.size != Some(buffer_size) || resources.scale != Some(capture_scale) {
        let Ok(target) = renderer.create_buffer(Fourcc::Argb8888, buffer_size) else { return; };
        resources.target = Some(target);
        resources.tracker = Some(OutputDamageTracker::new(
            physical_size,
            capture_scale,
            smithay::utils::Transform::Normal,
        ));
        resources.size = Some(buffer_size);
        resources.scale = Some(capture_scale);
        resources.initialized = false;
        resources.export_pending = true;
    }
    let BackdropCaptureResources { target, tracker, initialized, export_pending, .. } = &mut *resources;
    let Some(target) = target.as_mut() else { return; };
    let Some(tracker) = tracker.as_mut() else { return; };
    let scene_handle = target.clone();
    let Ok(mut framebuffer) = renderer.bind(target) else { return; };
    let age = if *initialized { 1 } else { 0 };
    let Ok(rendered) = tracker.render_output(renderer, &mut framebuffer, age, elements, clear_color) else { return; };
    *export_pending |= rendered.damage.is_some();
    *initialized = true;
    drop(rendered);
    drop(framebuffer);
    output.user_data().insert_if_missing(WallpaperSceneSlot::default);
    if let Some(slot) = output.user_data().get::<WallpaperSceneSlot>() {
        *slot.0.borrow_mut() = Some(SceneStash { texture: scene_handle, changed: *export_pending });
    }
    *export_pending = false;
}

fn write_backdrop(path: &std::path::Path, image: &image::RgbaImage) -> bool {
    let width = image.width() as i32;
    let height = image.height() as i32;
    let temporary = path.with_extension("rgba.tmp");
    let Ok(mut file) = std::fs::File::create(&temporary) else { return false; };
    use std::io::Write;
    if file.write_all(&width.to_le_bytes()).is_err()
        || file.write_all(&height.to_le_bytes()).is_err()
        || file.write_all(image.as_raw()).is_err()
    {
        return false;
    }
    drop(file);
    std::fs::rename(temporary, path).is_ok()
}

pub(crate) fn capture_requested_screenshot<R>(
    output: &Output,
    renderer: &mut R,
    framebuffer: &R::Framebuffer<'_>,
) where
    R: Renderer + ExportMem,
{
    let Some(runtime) = std::env::var_os("XDG_RUNTIME_DIR") else { return; };
    let directory = std::path::PathBuf::from(runtime)
        .join(format!("voltrix-frame-{}", std::process::id()));
    let request = directory.join("screenshot-request");
    if !request.is_file() { return; }
    let request_text = match std::fs::read_to_string(&request) {
        Ok(text) if !text.trim().is_empty() => text,
        _ => { let _ = std::fs::remove_file(request); return; }
    };
    // Per-monitor capture: line 3 names the display (0 = laptop panel). Other outputs leave the request alone.
    if let Some(wanted) = request_text.lines().nth(2).and_then(|line| line.trim().parse::<usize>().ok()) {
        if wanted != display_index_of(output) { return; }
    }
    let _ = std::fs::remove_file(request);
    let mut lines = request_text.lines();
    let destination = std::path::PathBuf::from(lines.next().unwrap_or_default().trim());
    if destination.as_os_str().is_empty() { return; }
    let crop = lines.next().and_then(|line| {
        let values: Vec<f64> = line.split_whitespace().filter_map(|v| v.parse().ok()).collect();
        (values.len() == 6
            && values.iter().all(|value| value.is_finite())
            && values[4] > 0.0
            && values[5] > 0.0)
            .then(|| (values[0], values[1], values[2], values[3], values[4], values[5]))
    });
    let Some(mode) = output.current_mode() else { return; };
    let size = mode.size;
    let region = Rectangle::<i32, Buffer>::from_size(Size::<i32, Buffer>::from((size.w, size.h)));
    let Ok(mapping) = renderer.copy_framebuffer(framebuffer, region, Fourcc::Argb8888) else { return; };
    let Ok(pixels) = renderer.map_texture(&mapping) else { return; };
    let Some(mut image) = image::RgbaImage::from_raw(size.w as u32, size.h as u32, pixels.to_vec()) else { return; };
    // Smithay's mapped framebuffer rows are already top-down (the backdrop
    // readback uses the same API). Flipping them unconditionally inverted both
    // full-screen and region screenshots on normal outputs.
    //
    // The framebuffer can still contain the output's scanout transform,
    // including Winit's synthetic Flipped180. Undo that transform exactly
    // once so image coordinates match the desktop's logical top-left origin
    // before applying the region-selection crop.
    image = orient_screenshot(image, output.current_transform().invert());
    for pixel in image.pixels_mut() { pixel.0.swap(0, 2); }
    if let Some((left, top, width, height, canvas_width, canvas_height)) = crop {
        let image_width = image.width() as f64;
        let image_height = image.height() as f64;
        let x = (left / canvas_width * image_width).floor().clamp(0.0, image_width) as u32;
        let y = (top / canvas_height * image_height).floor().clamp(0.0, image_height) as u32;
        let right = ((left + width) / canvas_width * image_width)
            .ceil().clamp(x as f64, image_width) as u32;
        let bottom = ((top + height) / canvas_height * image_height)
            .ceil().clamp(y as f64, image_height) as u32;
        let width = right - x;
        let height = bottom - y;
        if width == 0 || height == 0 { return; }
        image = image::imageops::crop_imm(&image, x, y, width, height).to_image();
    }
    if let Some(parent) = destination.parent() { let _ = std::fs::create_dir_all(parent); }
    let temporary = destination.with_extension("png.tmp");
    if image.save_with_format(&temporary, image::ImageFormat::Png).is_ok() {
        if std::fs::rename(temporary, &destination).is_ok() {
            let clipboard_request = directory.join("clipboard-screenshot-request");
            let clipboard_temporary = directory.join("clipboard-screenshot-request.tmp");
            if std::fs::write(&clipboard_temporary, destination.to_string_lossy().as_bytes()).is_ok() {
                let _ = std::fs::rename(clipboard_temporary, clipboard_request);
            }
        }
    }
}

fn orient_screenshot(
    image: image::RgbaImage,
    transform: smithay::utils::Transform,
) -> image::RgbaImage {
    use smithay::utils::Transform;

    match transform {
        Transform::Normal => image,
        Transform::_90 => image::imageops::rotate90(&image),
        Transform::_180 => image::imageops::rotate180(&image),
        Transform::_270 => image::imageops::rotate270(&image),
        Transform::Flipped => image::imageops::flip_horizontal(&image),
        // Smithay's flipped rotations are horizontal reflection followed by
        // rotation. These equivalent image operations keep all eight output
        // transforms consistent, including swapped dimensions for 90° turns.
        Transform::Flipped90 => {
            let reflected = image::imageops::flip_vertical(&image);
            image::imageops::rotate90(&reflected)
        }
        Transform::Flipped180 => image::imageops::flip_vertical(&image),
        Transform::Flipped270 => {
            let reflected = image::imageops::flip_horizontal(&image);
            image::imageops::rotate90(&reflected)
        }
    }
}

#[cfg(test)]
mod screenshot_orientation_tests {
    use super::*;
    use smithay::utils::Transform;

    fn sample_image() -> image::RgbaImage {
        // Four distinct corners, in top-down logical pixel order.
        image::RgbaImage::from_fn(2, 2, |x, y| match (x, y) {
            (0, 0) => image::Rgba([255, 0, 0, 255]),
            (1, 0) => image::Rgba([0, 255, 0, 255]),
            (0, 1) => image::Rgba([0, 0, 255, 255]),
            _ => image::Rgba([255, 255, 0, 255]),
        })
    }

    #[test]
    fn normal_output_does_not_flip_full_screenshot() {
        let image = sample_image();
        let upright = orient_screenshot(image.clone(), Transform::Normal.invert());
        assert_eq!(upright, image);
    }

    #[test]
    fn inverted_output_is_restored_before_region_crop() {
        let logical = sample_image();
        let framebuffer = image::imageops::flip_vertical(&logical);
        let upright = orient_screenshot(framebuffer, Transform::Flipped180.invert());
        assert_eq!(upright, logical);
        let region = image::imageops::crop_imm(&upright, 0, 0, 1, 1).to_image();
        assert_eq!(*region.get_pixel(0, 0), image::Rgba([255, 0, 0, 255]));
    }
}

pub(crate) fn capture_requested_screenshot_from_elements<R>(
    output: &Output,
    renderer: &mut R,
    elements: &[OutputRenderElements<R, WindowRenderElement<R>>],
    clear_color: Color32F,
) where
    R: Renderer + ImportAll + ImportMem + ExportMem + Offscreen<GlesTexture>,
    R::TextureId: Clone + Send + 'static,
{
    let Some(runtime) = std::env::var_os("XDG_RUNTIME_DIR") else { return; };
    let request = std::path::PathBuf::from(runtime)
        .join(format!("voltrix-frame-{}", std::process::id()))
        .join("screenshot-request");
    if !request.is_file() { return; }
    let Some(mode) = output.current_mode() else { return; };
    let Ok(mut target) = renderer.create_buffer(Fourcc::Argb8888, Size::<i32, Buffer>::from((mode.size.w, mode.size.h))) else { return; };
    let Ok(mut framebuffer) = renderer.bind(&mut target) else { return; };
    let mut tracker = OutputDamageTracker::from_output(output);
    let Ok(rendered) = tracker.render_output(renderer, &mut framebuffer, 0, elements, clear_color) else { return; };
    drop(rendered);
    capture_requested_screenshot(output, renderer, &framebuffer);
}

// ───────────────────────────── screen recording ─────────────────────────────
//
// The compositor records its own frames: each output frame is rendered once more into an offscreen buffer WITHOUT the
// recording indicator, read back, and piped as raw RGBA to an `ffmpeg` process (the compositor has no wlr-screencopy, so
// wf-recorder cannot be used). Start/stop arrive as small request files in the frame-assets directory:
//   record-request  line 1: destination .mp4, line 2: optional crop "x y w h canvas_w canvas_h", line 3: display index,
//                   line 4 (optional): audio, one of none / system / mic / both (default: recording.json, else system)
//   record-stop     any content
// The indicator (red dot + mm:ss, top right) is added to the on-screen element list after this capture, so it never
// appears in the video.

pub(crate) static RECORDING_ACTIVE: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);

struct Recorder {
    child: std::process::Child,
    tx: Option<std::sync::mpsc::SyncSender<std::sync::Arc<Vec<u8>>>>,
    writer: Option<std::thread::JoinHandle<()>>,
    stderr_reader: Option<std::thread::JoinHandle<String>>,
    started: std::time::Instant,
    frames_sent: u64,
    last_frame: Option<std::sync::Arc<Vec<u8>>>,
    width: u32,
    height: u32,
    crop: Option<(f64, f64, f64, f64, f64, f64)>,
    display: usize,
    path: std::path::PathBuf,
    target: Option<GlesTexture>,
    target_size: Option<Size<i32, Buffer>>,
    tracker: Option<OutputDamageTracker>,
}

thread_local! {
    static RECORDER: RefCell<Option<Recorder>> = const { RefCell::new(None) };
    static OUTPUT_ORDER: RefCell<Vec<String>> = const { RefCell::new(Vec::new()) };
}

/// The shell display order (laptop panel first), published by the state so a display index can be matched to an output.
pub(crate) fn set_output_order(names: Vec<String>) {
    OUTPUT_ORDER.with(|order| *order.borrow_mut() = names);
}

fn display_index_of(output: &Output) -> usize {
    OUTPUT_ORDER.with(|order| order.borrow().iter().position(|name| *name == output.name()))
        .unwrap_or_else(|| usize::from(!output.name().starts_with("eDP")))
}

const RECORD_FPS: u64 = 30;

fn frame_assets_directory() -> Option<std::path::PathBuf> {
    let runtime = std::env::var_os("XDG_RUNTIME_DIR")?;
    Some(std::path::PathBuf::from(runtime).join(format!("voltrix-frame-{}", std::process::id())))
}

fn finish_recording(recorder: &mut Recorder) {
    // Pad to the real elapsed time so a still screen does not shorten the video.
    let due = (recorder.started.elapsed().as_secs_f64() * RECORD_FPS as f64) as u64;
    if let (Some(tx), Some(frame)) = (recorder.tx.as_ref(), recorder.last_frame.clone()) {
        let missing = due.saturating_sub(recorder.frames_sent).min(RECORD_FPS * 600);
        for _ in 0..missing { if tx.send(frame.clone()).is_err() { break; } }
    }
    recorder.tx = None;                       // closes the pipe: the writer thread ends and ffmpeg finalizes the file
    if let Some(writer) = recorder.writer.take() { let _ = writer.join(); }
    let status = recorder.child.wait();
    let stderr_output = recorder.stderr_reader.take().and_then(|handle| handle.join().ok()).unwrap_or_default();
    RECORDING_ACTIVE.store(false, std::sync::atomic::Ordering::SeqCst);
    let saved_ok = status.as_ref().map(|s| s.success()).unwrap_or(false)
        && recorder.path.metadata().map(|meta| meta.len() > 0).unwrap_or(false);
    if saved_ok {
        if let Some(directory) = frame_assets_directory() {
            let _ = std::fs::write(directory.join("hardware-control"), format!("screenrecord-saved:{}", recorder.path.display()));
        }
        tracing::info!(path = %recorder.path.display(), frames = recorder.frames_sent, "Screen recording saved");
    } else {
        tracing::error!(
            path = %recorder.path.display(),
            ?status,
            stderr = %stderr_output.trim(),
            "Screen recording failed to save"
        );
    }
}

/// What a recording records besides the picture: nothing, the sound the computer plays (the monitor of the default output),
/// the microphone, or both mixed.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum RecordingAudio { None, System, Mic, Both }

impl RecordingAudio {
    fn parse(text: &str) -> Option<Self> {
        match text.trim().to_ascii_lowercase().as_str() {
            "none" | "off" | "mute" => Some(Self::None),
            "system" | "desktop" | "speakers" => Some(Self::System),
            "mic" | "microphone" => Some(Self::Mic),
            "both" | "all" => Some(Self::Both),
            _ => None,
        }
    }

    /// The PipeWire/PulseAudio sources to record, by their special names (they follow the default output and input).
    fn sources(self) -> &'static [&'static str] {
        match self {
            Self::None => &[],
            Self::System => &["@DEFAULT_MONITOR@"],
            Self::Mic => &["@DEFAULT_SOURCE@"],
            Self::Both => &["@DEFAULT_MONITOR@", "@DEFAULT_SOURCE@"],
        }
    }
}

/// The audio mode from `~/.config/voltrix/recording.json` (`vlt set recording audio ...`); system sound by default.
fn recording_audio_setting() -> RecordingAudio {
    let root = std::env::var_os("XDG_CONFIG_HOME").map(std::path::PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|home| std::path::PathBuf::from(home).join(".config")));
    let text = root.and_then(|root| std::fs::read_to_string(root.join("voltrix").join("recording.json")).ok()).unwrap_or_default();
    ["none", "system", "mic", "both"].into_iter()
        .find(|mode| text.contains(&format!("\"{mode}\"")))
        .and_then(RecordingAudio::parse)
        .unwrap_or(RecordingAudio::System)
}

/// True when a PipeWire/PulseAudio server answers, so recording its sound can work. Without one, the recording is made silent
/// instead of failing to start.
fn audio_server_available() -> bool {
    std::process::Command::new("pactl").arg("get-default-sink")
        .stdin(std::process::Stdio::null()).stdout(std::process::Stdio::null()).stderr(std::process::Stdio::null())
        .status().map(|status| status.success()).unwrap_or(false)
}

/// The ffmpeg arguments after the video input: the audio inputs, how they are mixed, and the encoders.
fn recording_output_args(audio: RecordingAudio) -> Vec<String> {
    let mut args: Vec<String> = Vec::new();
    let sources = audio.sources();
    for source in sources {
        // Not -use_wallclock_as_timestamps: with it a short sound (a beep, a spoken line) lands in the wrong place in the file or at its
        // very end, and only a steady sound survives. The sound server's own timestamps keep it in step with the picture.
        // Do not pass -thread_queue_size on inputs: FFmpeg 9.1+ treats it as an output/muxer-only option and aborts with exit 234.
        args.extend(["-f", "pulse", "-i", source].map(String::from));
    }
    match sources.len() {
        0 => args.push("-an".into()),
        1 => args.extend(["-filter_complex", "[1:a]aresample=async=1:first_pts=0[a]", "-map", "0:v", "-map", "[a]", "-c:a", "aac", "-b:a", "160k"].map(String::from)),
        _ => args.extend(["-filter_complex", "[1:a][2:a]amix=inputs=2:duration=longest:normalize=0,aresample=async=1:first_pts=0[a]",
                          "-map", "0:v", "-map", "[a]", "-c:a", "aac", "-b:a", "160k"].map(String::from)),
    }
    args.extend(["-c:v", "libx264", "-preset", "ultrafast", "-crf", "23", "-pix_fmt", "yuv420p", "-movflags", "+faststart"].map(String::from));
    if !sources.is_empty() {
        args.push("-shortest".into()); // the sound never ends by itself: the picture's end ends the file
    }
    args
}

fn start_recording(output: &Output, request: &str, size: Size<i32, Physical>) -> Option<Recorder> {
    let mut lines = request.lines();
    let path = std::path::PathBuf::from(lines.next()?.trim());
    if path.as_os_str().is_empty() { return None; }
    let crop = lines.next().and_then(|line| {
        let values: Vec<f64> = line.split_whitespace().filter_map(|v| v.parse().ok()).collect();
        (values.len() == 6 && values.iter().all(|v| v.is_finite()) && values[4] > 0.0 && values[5] > 0.0 && values[2] > 1.0 && values[3] > 1.0)
            .then(|| (values[0], values[1], values[2], values[3], values[4], values[5]))
    });
    let target_display = lines.next().and_then(|line| line.trim().parse::<usize>().ok()).unwrap_or(0);
    let mut audio = lines.next().and_then(RecordingAudio::parse).unwrap_or_else(recording_audio_setting);
    if audio != RecordingAudio::None && !audio_server_available() {
        tracing::warn!("No audio server answered; recording without sound");
        audio = RecordingAudio::None;
    }
    let _ = output;
    // Output size after the optional crop, rounded down to even numbers (yuv420p needs them).
    let (mut width, mut height) = (size.w.max(2) as u32, size.h.max(2) as u32);
    if let Some((_, _, w, h, cw, ch)) = crop {
        width = ((w / cw * f64::from(size.w)).round() as u32).max(2);
        height = ((h / ch * f64::from(size.h)).round() as u32).max(2);
    }
    let (width, height) = (width & !1, height & !1);
    if let Some(parent) = path.parent() {
        if let Err(err) = std::fs::create_dir_all(parent) {
            tracing::error!(path = %parent.display(), %err, "Could not create screen recording directory");
        }
    }
    let mut child = std::process::Command::new("ffmpeg")
        .args(["-hide_banner", "-loglevel", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgba", "-s", &format!("{width}x{height}"),
               "-framerate", &RECORD_FPS.to_string(), "-i", "-"])
        .args(recording_output_args(audio))
        .arg(&path)
        .stdin(std::process::Stdio::piped()).stdout(std::process::Stdio::null()).stderr(std::process::Stdio::piped())
        .spawn().ok()?;
    let mut stdin = child.stdin.take()?;
    let stderr = child.stderr.take();
    let stderr_reader = stderr.map(|mut pipe| std::thread::spawn(move || {
        use std::io::Read;
        let mut buf = String::new();
        let _ = pipe.read_to_string(&mut buf);
        buf
    }));
    let (tx, rx) = std::sync::mpsc::sync_channel::<std::sync::Arc<Vec<u8>>>(8);
    let writer = std::thread::spawn(move || {
        use std::io::Write;
        while let Ok(frame) = rx.recv() { if stdin.write_all(&frame).is_err() { break; } }
    });
    RECORDING_ACTIVE.store(true, std::sync::atomic::Ordering::SeqCst);
    tracing::info!(path = %path.display(), width, height, target_display, ?audio, "Screen recording started");
    Some(Recorder {
        child, tx: Some(tx), writer: Some(writer), stderr_reader, started: std::time::Instant::now(), frames_sent: 0, last_frame: None,
        width, height, crop, display: target_display, path, target: None, target_size: None, tracker: None,
    })
}

/// Called once per rendered frame of every output, before the on-screen-only indicator is added.
pub(crate) fn recorder_frame_from_elements<R>(
    output: &Output,
    renderer: &mut R,
    elements: &[OutputRenderElements<R, WindowRenderElement<R>>],
    clear_color: Color32F,
) where
    R: Renderer + ImportAll + ImportMem + ExportMem + Offscreen<GlesTexture>,
    R::TextureId: Clone + Send + 'static,
{
    let Some(directory) = frame_assets_directory() else { return; };
    let Some(mode) = output.current_mode() else { return; };
    RECORDER.with(|cell| {
        let mut slot = cell.borrow_mut();
        // Stop request.
        let stop = directory.join("record-stop");
        if slot.is_some() && stop.is_file() {
            let _ = std::fs::remove_file(&stop);
            if let Some(mut recorder) = slot.take() { finish_recording(&mut recorder); }
            return;
        }
        // Start request: taken by the output whose display index matches.
        if slot.is_none() {
            let request = directory.join("record-request");
            if !request.is_file() { return; }
            let Ok(text) = std::fs::read_to_string(&request) else { return; };
            let wanted = text.lines().nth(2).and_then(|line| line.trim().parse::<usize>().ok()).unwrap_or(0);
            if wanted != display_index_of(output) { return; }
            let _ = std::fs::remove_file(&request);
            *slot = start_recording(output, &text, mode.size);
            if slot.is_none() { return; }
        }
        let Some(recorder) = slot.as_mut() else { return; };
        if recorder.display != display_index_of(output) { return; }
        let elapsed = recorder.started.elapsed().as_secs_f64();
        let due = (elapsed * RECORD_FPS as f64) as u64;
        if due < recorder.frames_sent + 1 && recorder.last_frame.is_some() { return; }   // not yet time for the next frame

        let size = Size::<i32, Buffer>::from((mode.size.w, mode.size.h));
        if recorder.target_size != Some(size) || recorder.target.is_none() {
            let Ok(target) = renderer.create_buffer(Fourcc::Argb8888, size) else { return; };
            recorder.target = Some(target);
            recorder.target_size = Some(size);
            recorder.tracker = Some(OutputDamageTracker::from_output(output));
        }
        let (Some(target), Some(tracker)) = (recorder.target.as_mut(), recorder.tracker.as_mut()) else { return; };
        let Ok(mut framebuffer) = renderer.bind(target) else { return; };
        // Full redraw each captured frame (age 0): the target is not the scanout buffer.
        let Ok(rendered) = tracker.render_output(renderer, &mut framebuffer, 0, elements, clear_color) else { return; };
        drop(rendered);
        let region = Rectangle::<i32, Buffer>::from_size(size);
        let Ok(mapping) = renderer.copy_framebuffer(&framebuffer, region, Fourcc::Argb8888) else { return; };
        let Ok(pixels) = renderer.map_texture(&mapping) else { return; };
        let Some(mut image) = image::RgbaImage::from_raw(mode.size.w as u32, mode.size.h as u32, pixels.to_vec()) else { return; };
        image = orient_screenshot(image, output.current_transform().invert());
        for pixel in image.pixels_mut() { pixel.0.swap(0, 2); }
        if let Some((left, top, w, h, cw, ch)) = recorder.crop {
            let (iw, ih) = (f64::from(image.width()), f64::from(image.height()));
            let x = (left / cw * iw).floor().clamp(0.0, iw) as u32;
            let y = (top / ch * ih).floor().clamp(0.0, ih) as u32;
            let cropped_w = recorder.width.min(image.width().saturating_sub(x));
            let cropped_h = recorder.height.min(image.height().saturating_sub(y));
            let _ = (w, h);
            if cropped_w == 0 || cropped_h == 0 { return; }
            image = image::imageops::crop_imm(&image, x, y, cropped_w, cropped_h).to_image();
        }
        // Every frame must have exactly the size ffmpeg was told.
        if image.width() != recorder.width || image.height() != recorder.height {
            image = image::imageops::resize(&image, recorder.width, recorder.height, image::imageops::FilterType::Nearest);
        }
        let frame = std::sync::Arc::new(image.into_raw());
        let repeat = due.saturating_sub(recorder.frames_sent).clamp(1, 10);
        if let Some(tx) = recorder.tx.as_ref() {
            for _ in 0..repeat {
                if tx.try_send(frame.clone()).is_ok() { recorder.frames_sent += 1; }
            }
        }
        recorder.last_frame = Some(frame);
    });
}

/// Seconds recorded so far on this output, if it is the recorded one.
fn recording_seconds(output: &Output) -> Option<u64> {
    RECORDER.with(|cell| cell.borrow().as_ref()
        .filter(|recorder| recorder.display == display_index_of(output))
        .map(|recorder| recorder.started.elapsed().as_secs()))
}

/// 7-segment glyph rectangles (x, y, w, h in a 10x18 cell) for digits 0-9.
fn digit_segments(digit: u32) -> Vec<(i32, i32, i32, i32)> {
    // a=top b=top-right c=bottom-right d=bottom e=bottom-left f=top-left g=middle
    let (a, b, c, d, e, f, g) = match digit {
        0 => (1, 1, 1, 1, 1, 1, 0), 1 => (0, 1, 1, 0, 0, 0, 0), 2 => (1, 1, 0, 1, 1, 0, 1), 3 => (1, 1, 1, 1, 0, 0, 1),
        4 => (0, 1, 1, 0, 0, 1, 1), 5 => (1, 0, 1, 1, 0, 1, 1), 6 => (1, 0, 1, 1, 1, 1, 1), 7 => (1, 1, 1, 0, 0, 0, 0),
        8 => (1, 1, 1, 1, 1, 1, 1), _ => (1, 1, 1, 1, 0, 1, 1),
    };
    let mut rects = Vec::new();
    if a == 1 { rects.push((1, 0, 8, 2)); }
    if b == 1 { rects.push((8, 1, 2, 8)); }
    if c == 1 { rects.push((8, 9, 2, 8)); }
    if d == 1 { rects.push((1, 16, 8, 2)); }
    if e == 1 { rects.push((0, 9, 2, 8)); }
    if f == 1 { rects.push((0, 1, 2, 8)); }
    if g == 1 { rects.push((1, 8, 8, 2)); }
    rects
}

/// Red dot + mm:ss in the top-right corner, built from solid rectangles (no font needed). Added after the recording
/// capture, so it is visible on the monitor but never part of the video.
pub(crate) fn recording_indicator<R>(output: &Output) -> Vec<OutputRenderElements<R, WindowRenderElement<R>>>
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    use smithay::backend::renderer::element::{solid::SolidColorBuffer, Kind};
    let Some(seconds) = recording_seconds(output) else { return Vec::new(); };
    let Some(mode) = output.current_mode() else { return Vec::new(); };
    let scale = output.current_scale().fractional_scale();
    let logical_width = (f64::from(mode.size.w) / scale).round() as i32;
    let (minutes, secs) = ((seconds / 60) % 100, seconds % 60);
    let digits = [minutes as u32 / 10, minutes as u32 % 10, secs as u32 / 10, secs as u32 % 10];
    // Layout in logical pixels.
    let (panel_w, panel_h, margin) = (112, 34, 16);
    let origin = (logical_width - panel_w - margin, margin);
    let mut parts: Vec<(i32, i32, i32, i32, [f32; 4])> = Vec::new();
    parts.push((origin.0, origin.1, panel_w, panel_h, [0.04, 0.04, 0.05, 0.78]));                    // backing pill
    let blink = seconds % 2 == 0;
    parts.push((origin.0 + 12, origin.1 + 12, 10, 10, if blink { [1.0, 0.18, 0.18, 1.0] } else { [0.55, 0.1, 0.1, 1.0] }));   // dot
    let mut x = origin.0 + 32;
    for (index, digit) in digits.iter().enumerate() {
        if index == 2 {   // colon
            parts.push((x + 1, origin.1 + 10, 3, 3, [1.0, 1.0, 1.0, 1.0]));
            parts.push((x + 1, origin.1 + 21, 3, 3, [1.0, 1.0, 1.0, 1.0]));
            x += 8;
        }
        for (sx, sy, sw, sh) in digit_segments(*digit) {
            parts.push((x + sx, origin.1 + 8 + sy, sw, sh, [1.0, 1.0, 1.0, 1.0]));
        }
        x += 14;
    }
    let mut elements = Vec::new();
    // Earlier elements draw on top, so push the foreground parts first and the backing last.
    for (px, py, pw, ph, color) in parts.into_iter().rev() {
        let buffer = SolidColorBuffer::new((pw, ph), color);
        let location = Point::<i32, Physical>::from(((f64::from(px) * scale).round() as i32, (f64::from(py) * scale).round() as i32));
        let element = SolidColorRenderElement::from_buffer(&buffer, location, Scale::from(scale), 1.0, Kind::Unspecified);
        elements.push(OutputRenderElements::from(CustomRenderElements::Solid(element)));
    }
    elements.reverse();
    elements
}

fn capture_size_for(size: Size<i32, Physical>, wanted: i32) -> Size<i32, Buffer> {
    let width = size.w.min(wanted).max(1);
    let height = (size.h as f64 * width as f64 / size.w.max(1) as f64).round().max(1.0) as i32;
    (width, height).into()
}

fn backdrop_capture_size(size: Size<i32, Physical>) -> Size<i32, Buffer> {
    capture_size_for(size, blur_level().capture_width())
}

/// The transition's own, sharper scene.
fn lens_capture_size(size: Size<i32, Physical>) -> Size<i32, Buffer> {
    capture_size_for(size, blur_level().capture_width().max(1600))
}

pub(crate) fn lens_scale_factor(output: &Output) -> f64 {
    output.current_mode()
        .map(|mode| {
            let size = output.current_transform().transform_size(mode.size);
            lens_capture_size(size).w as f64 / size.w.max(1) as f64
        })
        .unwrap_or(1.0)
}

pub(crate) fn backdrop_scale_factor(output: &Output) -> f64 {
    output.current_mode()
        .map(|mode| {
            let size = output.current_transform().transform_size(mode.size);
            backdrop_capture_size(size).w as f64 / size.w.max(1) as f64
        })
        .unwrap_or(1.0)
}

pub(crate) fn should_capture_backdrop(output: &Output, space: &Space<WindowElement>) -> bool {
    // Real-time blur: every output that has panels to blur is captured on its own.
    if blur_level() == BlurLevel::Realtime {
        let has_regions = output.user_data().get::<BlurRegions>().is_some_and(|regions| !regions.0.borrow().is_empty())
            || output.user_data().get::<BlurBelowRegions>().is_some_and(|regions| !regions.0.borrow().is_empty());
        let animating = space.elements_for_output(output).any(|window| window.decoration_state().animation.is_some());
        if !has_regions { blur_note(output, "waiting: the shell has published no panels for this output"); }
        else if animating { blur_note(output, "paused: a window animation is running"); }
        return has_regions && !animating;
    }
    if space.elements_for_output(output).any(|window| window.decoration_state().animation.is_some()) { return false; }
    // There is one shell backdrop consumer. Other monitors must not replace
    // its frame with a scene from a different output.
    let host = space.elements().find(|window| window.is_shell_overlay())
        .and_then(|window| crate::shell::output_for_window(space, window))
        .or_else(|| space.outputs().next().cloned());
    host.as_ref() == Some(output)
}

impl<R: Renderer + ImportAll + ImportMem, E: RenderElement<R> + std::fmt::Debug> std::fmt::Debug
    for OutputRenderElements<R, E>
{
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Space(arg0) => f.debug_tuple("Space").field(arg0).finish(),
            Self::Window(arg0) => f.debug_tuple("Window").field(arg0).finish(),
            Self::Custom(arg0) => f.debug_tuple("Custom").field(arg0).finish(),
            Self::Preview(arg0) => f.debug_tuple("Preview").field(arg0).finish(),
            Self::ClippedPreview(arg0) => f.debug_tuple("ClippedPreview").field(arg0).finish(),
            Self::_GenericCatcher(arg0) => f.debug_tuple("_GenericCatcher").field(arg0).finish(),
        }
    }
}

pub fn space_preview_elements<'a, R, C>(
    renderer: &'a mut R,
    space: &'a Space<WindowElement>,
    output: &'a Output,
) -> impl Iterator<Item = C> + 'a
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
    C: From<CropRenderElement<RelocateRenderElement<RescaleRenderElement<WindowRenderElement<R>>>>> + 'a,
{
    let constrain_behavior = ConstrainBehavior {
        reference: ConstrainReference::BoundingBox,
        behavior: ConstrainScaleBehavior::Fit,
        align: ConstrainAlign::CENTER,
    };

    let preview_padding = 10;

    let elements_on_space = space.elements_for_output(output).count();
    let output_scale = output.current_scale().fractional_scale();
    let output_transform = output.current_transform();
    let output_size = output
        .current_mode()
        .map(|mode| {
            output_transform
                .transform_size(mode.size)
                .to_f64()
                .to_logical(output_scale)
        })
        .unwrap_or_default();

    let max_elements_per_row = 4;
    let elements_per_row = usize::min(elements_on_space, max_elements_per_row);
    let rows = f64::ceil(elements_on_space as f64 / elements_per_row as f64);

    let preview_size = Size::from((
        f64::round(output_size.w / elements_per_row as f64) as i32 - preview_padding * 2,
        f64::round(output_size.h / rows) as i32 - preview_padding * 2,
    ));

    space
        .elements_for_output(output)
        .enumerate()
        .flat_map(move |(element_index, window)| {
            let column = element_index % elements_per_row;
            let row = element_index / elements_per_row;
            let preview_location = Point::from((
                preview_padding + (preview_padding + preview_size.w) * column as i32,
                preview_padding + (preview_padding + preview_size.h) * row as i32,
            ));
            let constrain = Rectangle::new(preview_location, preview_size);
            constrain_space_element(
                renderer,
                window,
                preview_location,
                1.0,
                output_scale,
                constrain,
                constrain_behavior,
            )
        })
}

/// Render live application-window thumbnails above the Dock icon currently
/// under the pointer. The shell writes frame IDs and the icon's anchor point
/// to a small request file; the compositor renders those windows directly.
fn task_preview_elements<R>(
    renderer: &mut R,
    space: &Space<WindowElement>,
    output: &Output,
    request_name: &str,
) -> Vec<CropRenderElement<CropRenderElement<RelocateRenderElement<RescaleRenderElement<WindowRenderElement<R>>>>>>
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") else { return Vec::new(); };
    let directory = std::path::PathBuf::from(runtime_dir)
        .join(format!("voltrix-frame-{}", std::process::id()));
    let mut requests = Vec::new();
    let Ok(contents) = std::fs::read_to_string(directory.join(request_name)) else { return Vec::new(); };
    for line in contents.lines() {
        let mut fields = line.split('\t');
        let Some(frame_id) = fields.next().and_then(|value| value.parse::<u64>().ok()) else { continue; };
        let Some(x) = fields.next().and_then(|value| value.parse::<i32>().ok()) else { continue; };
        let Some(y) = fields.next().and_then(|value| value.parse::<i32>().ok()) else { continue; };
        let Some(width) = fields.next().and_then(|value| value.parse::<i32>().ok()) else { continue; };
        let Some(height) = fields.next().and_then(|value| value.parse::<i32>().ok()) else { continue; };
        let target = Rectangle::new(Point::from((x, y)), (width, height).into());
        let clip = match (
            fields.next().and_then(|value| value.parse::<i32>().ok()),
            fields.next().and_then(|value| value.parse::<i32>().ok()),
            fields.next().and_then(|value| value.parse::<i32>().ok()),
            fields.next().and_then(|value| value.parse::<i32>().ok()),
        ) {
            (Some(clip_x), Some(clip_y), Some(clip_width), Some(clip_height))
                if clip_width > 0 && clip_height > 0 => Rectangle::new(
                    Point::from((clip_x, clip_y)),
                    (clip_width, clip_height).into(),
                ),
            _ => target,
        };
        if width > 0 && height > 0 { requests.push((frame_id, target, clip)); }
    }
    if requests.is_empty() { return Vec::new(); }
    let scale = output.current_scale().fractional_scale();
    let behavior = ConstrainBehavior {
        reference: ConstrainReference::BoundingBox,
        behavior: ConstrainScaleBehavior::Fit,
        align: ConstrainAlign::CENTER,
    };
    let mut previews = Vec::new();
    for (frame_id, target, clip) in requests {
        let Some(window) = space.elements().find(|window| window.decoration_state().frame_id == frame_id) else { continue; };
        let location = target.loc;
        previews.extend(constrain_space_element(renderer, window, location, 1.0, scale, target, behavior)
        .filter_map(|element| CropRenderElement::from_element(
            element,
            scale,
            clip.to_physical_precise_round(scale),
        )));
    }
    previews
}

struct RecentMorphState {
    active: bool,
    started: std::time::Instant,
    start_progress: f64,
    last_targets: std::collections::HashMap<u64, (Rectangle<i32, Logical>, Rectangle<i32, Logical>)>,
}

impl Default for RecentMorphState {
    fn default() -> Self {
        Self {
            active: false,
            started: std::time::Instant::now(),
            start_progress: 0.0,
            last_targets: std::collections::HashMap::new(),
        }
    }
}

struct RecentMorphSlot(std::cell::RefCell<RecentMorphState>);

fn lerp_i32(a: i32, b: i32, t: f64) -> i32 {
    (a as f64 + (b - a) as f64 * t).round() as i32
}

fn lerp_rect(a: Rectangle<i32, Logical>, b: Rectangle<i32, Logical>, t: f64) -> Rectangle<i32, Logical> {
    Rectangle::new(
        Point::from((lerp_i32(a.loc.x, b.loc.x, t), lerp_i32(a.loc.y, b.loc.y, t))),
        (lerp_i32(a.size.w, b.size.w, t).max(1), lerp_i32(a.size.h, b.size.h, t).max(1)).into(),
    )
}

fn morph_progress(state: &RecentMorphState) -> f64 {
    const MORPH_DURATION_SECS: f64 = 0.22;
    let t = (state.started.elapsed().as_secs_f64() / MORPH_DURATION_SECS).clamp(0.0, 1.0);
    let eased = 1.0 - (1.0 - t).powi(3);
    if state.active {
        state.start_progress + (1.0 - state.start_progress) * eased
    } else {
        state.start_progress * (1.0 - eased)
    }
}

pub fn recent_task_preview_elements<R>(renderer: &mut R, space: &Space<WindowElement>, output: &Output)
    -> Vec<CropRenderElement<CropRenderElement<RelocateRenderElement<RescaleRenderElement<WindowRenderElement<R>>>>>>
where R: Renderer + ImportAll + ImportMem, R::TextureId: Clone + Send + 'static {
    recent_task_preview_elements_with_morph(renderer, space, output).0
}

fn recent_task_preview_elements_with_morph<R>(renderer: &mut R, space: &Space<WindowElement>, output: &Output)
    -> (
        Vec<CropRenderElement<CropRenderElement<RelocateRenderElement<RescaleRenderElement<WindowRenderElement<R>>>>>>,
        std::collections::HashSet<u64>,
    )
where R: Renderer + ImportAll + ImportMem, R::TextureId: Clone + Send + 'static {
    let mut requests = Vec::new();
    if let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") {
        let directory = std::path::PathBuf::from(runtime_dir)
            .join(format!("voltrix-frame-{}", std::process::id()));
        if let Ok(contents) = std::fs::read_to_string(directory.join("recent-task-preview-request")) {
            for line in contents.lines() {
                let mut fields = line.split('\t');
                let Some(frame_id) = fields.next().and_then(|value| value.parse::<u64>().ok()) else { continue; };
                let Some(x) = fields.next().and_then(|value| value.parse::<i32>().ok()) else { continue; };
                let Some(y) = fields.next().and_then(|value| value.parse::<i32>().ok()) else { continue; };
                let Some(width) = fields.next().and_then(|value| value.parse::<i32>().ok()) else { continue; };
                let Some(height) = fields.next().and_then(|value| value.parse::<i32>().ok()) else { continue; };
                let target = Rectangle::new(Point::from((x, y)), (width, height).into());
                let clip = match (
                    fields.next().and_then(|value| value.parse::<i32>().ok()),
                    fields.next().and_then(|value| value.parse::<i32>().ok()),
                    fields.next().and_then(|value| value.parse::<i32>().ok()),
                    fields.next().and_then(|value| value.parse::<i32>().ok()),
                ) {
                    (Some(clip_x), Some(clip_y), Some(clip_width), Some(clip_height))
                        if clip_width > 0 && clip_height > 0 => Rectangle::new(
                            Point::from((clip_x, clip_y)),
                            (clip_width, clip_height).into(),
                        ),
                    _ => target,
                };
                if width > 0 && height > 0 { requests.push((frame_id, target, clip)); }
            }
        }
    }

    output.user_data().insert_if_missing(|| RecentMorphSlot(std::cell::RefCell::new(RecentMorphState::default())));
    let (progress, items) = {
        let Some(slot) = output.user_data().get::<RecentMorphSlot>() else {
            return (Vec::new(), std::collections::HashSet::new());
        };
        let mut state = slot.0.borrow_mut();
        let has_requests = !requests.is_empty();
        if has_requests != state.active {
            state.start_progress = morph_progress(&state);
            state.started = std::time::Instant::now();
            state.active = has_requests;
        }
        if has_requests {
            for &(frame_id, target, clip) in &requests {
                state.last_targets.insert(frame_id, (target, clip));
            }
        }
        let progress = morph_progress(&state);
        if !state.active && progress <= 0.001 {
            state.last_targets.clear();
            return (Vec::new(), std::collections::HashSet::new());
        }
        let items = if has_requests {
            requests
        } else {
            state.last_targets.iter().map(|(&id, &(t, c))| (id, t, c)).collect()
        };
        (progress, items)
    };

    let output_geo = space.output_geometry(output).unwrap_or_default();
    let full_output = Rectangle::new(Point::from((0, 0)), output_geo.size);
    let scale = output.current_scale().fractional_scale();
    let behavior = ConstrainBehavior {
        reference: ConstrainReference::BoundingBox,
        behavior: ConstrainScaleBehavior::Fit,
        align: ConstrainAlign::CENTER,
    };
    let mut previews = Vec::new();
    let mut morphed_frames = std::collections::HashSet::new();
    for (frame_id, dst_target, dst_clip) in items {
        let Some(window) = space.elements().find(|window| window.decoration_state().frame_id == frame_id) else { continue; };
        let src_rect = space.element_geometry(window)
            .filter(|geo| geo.size.w > 0 && geo.size.h > 0)
            .map(|geo| Rectangle::new(geo.loc - output_geo.loc, geo.size))
            .unwrap_or(dst_target);
        let cur_target = lerp_rect(src_rect, dst_target, progress);
        let cur_clip = lerp_rect(full_output, dst_clip, progress);
        morphed_frames.insert(frame_id);
        previews.extend(constrain_space_element(renderer, window, cur_target.loc, 1.0, scale, cur_target, behavior)
            .filter_map(|element| CropRenderElement::from_element(
                element,
                scale,
                cur_clip.to_physical_precise_round(scale),
            )));
    }
    (previews, morphed_frames)
}

#[profiling::function]
pub fn output_elements<R>(
    output: &Output,
    space: &Space<WindowElement>,
    custom_elements: impl IntoIterator<Item = CustomRenderElements<R>>,
    renderer: &mut R,
    show_window_preview: bool,
    include_overlay: bool,
    render_scale_factor: f64,
) -> (Vec<OutputRenderElements<R, WindowRenderElement<R>>>, Color32F)
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    let authentication_surface_active = crate::state::LOCKED_RENDER.load(std::sync::atomic::Ordering::Relaxed)
        || crate::state::SESSION_SELECTOR_ACTIVE.load(std::sync::atomic::Ordering::Relaxed);
    if output.user_data().get::<crate::state::ProjectionHidden>()
        .is_some_and(|flag| flag.0.load(std::sync::atomic::Ordering::Relaxed))
    {
        return (Vec::new(), [0.0, 0.0, 0.0, 1.0].into());
    }
    // Advanced screenshot: show the still copy of the desktop instead of the live apps. The shell overlay (dim, menu,
    // selection rectangle) is still drawn on top, so it behaves like a frozen screen.
    if !authentication_surface_active {
        if let Some(frozen) = frozen_element::<R>(output, renderer) {
            let mut elements = custom_elements.into_iter().map(OutputRenderElements::from).collect::<Vec<_>>();
            if include_overlay && render_scale_factor == 1.0 {
                elements.extend(shell_overlay_elements(output, space, renderer));
                // Same order as the live scene: the panels' GPU blur goes right under the shell overlay. Without it every
                // glass panel lost its blur while the advanced screenshot menu, region selection or window picker was open.
                elements.extend(blur_elements::<R>(output, renderer));
            }
            elements.push(frozen);
            return (elements, CLEAR_COLOR);
        }
    }
    if show_desktop_enabled(output) && !authentication_surface_active {
        let output_geo = space.output_geometry(output).expect("output without geometry");
        let scale = Scale::from(output.current_scale().fractional_scale() * render_scale_factor);
        // Wallpaper layer surfaces must be above the shell's static fallback.
        // mpvpaper can use bottom/top/overlay as well as background.
        let mut elements = layer_surface_elements(renderer, output, render_scale_factor, |layer| {
            layer == WlrLayer::Background
        });
        for window in space.elements_for_output(output)
            .filter(|window| window.role() == crate::shell::WindowRole::Background)
        {
            let location = space.element_location(window).unwrap_or(output_geo.loc)
                - window.geometry().loc - output_geo.loc;
            elements.extend(
                AsRenderElements::<R>::render_elements::<WindowRenderElement<R>>(
                    window, renderer, location.to_physical_precise_round(scale), scale, 1.0,
                ).into_iter().map(|element| OutputRenderElements::Space(
                    SpaceRenderElements::Element(Wrap::from(element))
                )),
            );
        }
        if !space.elements_for_output(output).any(|window| window.role() == crate::shell::WindowRole::Background) {
            elements.extend(shell_background_fallback(renderer, space, output, render_scale_factor));
        }
        return (elements, CLEAR_COLOR);
    }

    // In the native session the Session Selector and Lockscreen are separate
    // Wayland clients, not children of the Desktop shell surface. Render the
    // active authentication client as the complete output scene before looking
    // at desktop fullscreen ownership or normal Space stacking. Otherwise a
    // stale Desktop fullscreen entry/stack can cover the auth UI even while
    // its client remains mapped and receives keyboard input.
    if authentication_surface_active {
        let wanted_role = if crate::state::LOCKED_RENDER.load(std::sync::atomic::Ordering::Relaxed) {
            crate::shell::WindowRole::Lockscreen
        } else {
            crate::shell::WindowRole::SessionSelector
        };
        // Primary lookup: match by both role and the output the shell placed it on.
        // Fallback: some paths (e.g. child-PID clients) register via FullscreenSurface
        // before place_shell_on() sets shell_output(), so also accept a window with the
        // correct role that is registered as the FullscreenSurface for this output.
        let fullscreen_match = crate::state::projection_source(output).user_data().get::<FullscreenSurface>()
            .and_then(|fs| fs.get())
            .filter(|w| w.alive() && w.role() == wanted_role);
        let auth_window = space.elements()
            .find(|window| {
                window.alive()
                    && window.role() == wanted_role
                    && window.shell_output() == Some(crate::state::projection_source(output))
            })
            .cloned()
            .or(fullscreen_match);
        let Some(window) = auth_window else {
            tracing::trace!(output = %output.name(), ?wanted_role, "Active authentication surface is not mapped yet; keeping output black");
            return (Vec::new(), [0.0, 0.0, 0.0, 1.0].into());
        };
        let output_scale = output.current_scale().fractional_scale();
        let render_scale = Scale::from(output_scale * render_scale_factor);
        let output_origin = space.output_geometry(output).map(|geometry| geometry.loc).unwrap_or_default();
        let focus_order = window.output_focus_order(&crate::state::projection_source(output).name());
        // Match the normal Space path: render the root surface at the
        // output-local position that compensates for xdg window geometry
        // offsets (client-side shadows/margins can make geometry.loc nonzero).
        let surface_origin = Point::from((0, 0))
            - window.geometry().loc.to_physical_precise_round(render_scale);
        let mut elements = custom_elements.into_iter().map(OutputRenderElements::from).collect::<Vec<_>>();
        let auth_elements = window.render_elements_with_output_origin::<R, WindowRenderElement<R>>(
            renderer,
            surface_origin,
            render_scale,
            1.0,
            output_origin,
            Some((&crate::state::projection_source(output).name(), focus_order)),
        );
        elements.extend(auth_elements.into_iter().map(|element| OutputRenderElements::Space(
            SpaceRenderElements::Element(Wrap::from(element))
        )));
        return (elements, CLEAR_COLOR_FULLSCREEN);
    }

    let mut registered_fullscreen = crate::state::projection_source(output).user_data().get::<FullscreenSurface>()
        .and_then(|fullscreen| fullscreen.get().map(|window| (window, fullscreen.is_shell())));
    // A direct-login session starts locked. If its lock client is missing or
    // has crashed, render black until it returns; never reveal the desktop.
    if crate::state::LOCKED_RENDER.load(std::sync::atomic::Ordering::Relaxed) {
        // A lock surface can map before its fullscreen registration reaches
        // this output (notably during the Super+L handoff). Render the mapped
        // lock surface directly instead of leaving the output black. Keep the
        // fail-closed black frame only when no live lock surface exists.
        let has_registered_lock = registered_fullscreen
            .as_ref()
            .is_some_and(|(window, _)| window.alive() && window.is_lockscreen());
        if !has_registered_lock {
            registered_fullscreen = space.elements_for_output(output)
                .find(|window| window.alive() && window.is_lockscreen())
                .cloned()
                .map(|window| (window, false));
        }
        if registered_fullscreen
            .as_ref()
            .is_none_or(|(window, _)| !window.alive() || !window.is_lockscreen())
        {
            return (Vec::new(), [0.0, 0.0, 0.0, 1.0].into());
        }
    } else if crate::state::SESSION_SELECTOR_ACTIVE.load(std::sync::atomic::Ordering::Relaxed)
        && !registered_fullscreen.as_ref().is_some_and(|(window, _)| {
            window.alive() && window.is_session_selector()
        })
    {
        // Session Selector uses the same dedicated fullscreen auth-surface
        // path as Lockscreen; render the mapped surface if registration lags.
        registered_fullscreen = space.elements_for_output(output)
            .find(|window| window.alive() && window.is_session_selector())
            .cloned()
            .map(|window| (window, false));
        if registered_fullscreen
            .as_ref()
            .is_none_or(|(window, _)| !window.alive() || !window.is_session_selector())
        {
            return (Vec::new(), [0.0, 0.0, 0.0, 1.0].into());
        }
    }
    if let Some((window, is_shell)) = registered_fullscreen
        // WindowElement already applies the same geometry animation used by
        // minimize. Fitting it to fullscreen again cancels that motion.
        .filter(|(window, is_shell)| {
            if *is_shell {
                return crate::state::SESSION_SELECTOR_ACTIVE.load(std::sync::atomic::Ordering::Relaxed);
            }
            let state = window.decoration_state();
            state.animation.is_none() && !state.launch_animation_pending
        })
    {
        let output_scale = output.current_scale().fractional_scale();
        let render_scale = Scale::from(output_scale * render_scale_factor);
        let output_transform = output.current_transform();
        let output_size = output
            .current_mode()
            .map(|mode| {
                output_transform
                    .transform_size(mode.size)
                    .to_f64()
                    .to_logical(output_scale)
            })
            .unwrap_or_default();
        let target = Rectangle::new(Point::from((0, 0)), output_size.to_i32_round());
        let behavior = ConstrainBehavior {
            reference: ConstrainReference::BoundingBox,
            behavior: ConstrainScaleBehavior::Fit,
            align: ConstrainAlign::CENTER,
        };
        let fullscreen_elements = constrain_space_element(
            renderer,
            &window,
            (0, 0),
            1.0,
            render_scale,
            target,
            behavior,
        );

        // Smithay consumes front-to-back render elements. Fullscreen apps
        // bypass Space rendering, so include the actual Avalonia overlay
        // surface explicitly before the fullscreen app (and after the cursor).
        let mut elements = custom_elements.into_iter().map(OutputRenderElements::from)
            .collect::<Vec<_>>();
        // Authenticated outgoing surfaces stay above even fullscreen apps
        // while their client performs the final full-surface fade.
        for auth in space.elements_for_output(output).filter(|w| w.is_lockscreen() || w.is_session_selector()) {
            let origin = space.output_geometry(output).map(|g| g.loc).unwrap_or_default();
            let location = Point::from((0, 0)) - auth.geometry().loc;
            elements.extend(auth.render_elements_with_output_origin::<R, WindowRenderElement<R>>(
                renderer, location.to_physical_precise_round(render_scale), render_scale, 1.0, origin, None,
            ).into_iter().map(|element| OutputRenderElements::Space(SpaceRenderElements::Element(Wrap::from(element)))));
        }
        if include_overlay {
            elements.extend(recent_task_preview_elements(renderer, space, output).into_iter().map(OutputRenderElements::ClippedPreview));
        }
        elements.extend(layer_surface_elements(renderer, output, render_scale_factor, |layer| {
            matches!(layer, WlrLayer::Overlay | WlrLayer::Top)
        }));
        if include_overlay && (render_scale_factor == 1.0 || lens_scene_pass()) && !is_shell && !window.is_lockscreen() && !window.is_shell_surface() {
            // VFX overlay (Mode-System lightning) renders on top of the blackhole lens and is excluded from lens_scene_pass.
            elements.extend(vfx_overlay_elements(output, space, renderer));
            elements.extend(lens_layer_elements::<R>(output, renderer));
            elements.extend(shell_overlay_elements(output, space, renderer));
            elements.extend(blur_elements::<R>(output, renderer));
        }
        if !is_shell && !window.is_lockscreen() && !window.is_shell_surface() {
            let output_geo = space.output_geometry(output).unwrap_or_default();
            for popup in space.elements_for_output(output).rev().filter(|w| w.is_popup()) {
                let location = space.element_location(popup).unwrap_or(output_geo.loc)
                    - popup.geometry().loc - output_geo.loc;
                elements.extend(
                    popup.render_elements_with_output_origin::<R, WindowRenderElement<R>>(
                        renderer,
                        location.to_physical_precise_round(render_scale),
                        render_scale,
                        1.0,
                        output_geo.loc,
                        None,
                    ).into_iter().map(|element| OutputRenderElements::Space(
                        SpaceRenderElements::Element(Wrap::from(element))
                    )),
                );
            }
        }
        elements.extend(fullscreen_elements.into_iter().map(OutputRenderElements::Preview));
        elements.extend(layer_surface_elements(renderer, output, render_scale_factor, |layer| {
            matches!(layer, WlrLayer::Background | WlrLayer::Bottom)
        }));
        (elements, CLEAR_COLOR_FULLSCREEN)
    } else {
        let mut output_render_elements = custom_elements
            .into_iter()
            .map(OutputRenderElements::from)
            .collect::<Vec<_>>();

        // Authenticated outgoing surfaces stay above even fullscreen apps
        // while their client performs the final full-surface fade.
        for auth in space.elements_for_output(output).filter(|w| w.is_lockscreen() || w.is_session_selector()) {
            let render_scale = Scale::from(output.current_scale().fractional_scale() * render_scale_factor);
            let origin = space.output_geometry(output).map(|g| g.loc).unwrap_or_default();
            let location = Point::from((0, 0)) - auth.geometry().loc;
            output_render_elements.extend(auth.render_elements_with_output_origin::<R, WindowRenderElement<R>>(
                renderer, location.to_physical_precise_round(render_scale), render_scale, 1.0, origin, None,
            ).into_iter().map(|element| OutputRenderElements::Space(SpaceRenderElements::Element(Wrap::from(element)))));
        }
        let morphed_frames = if include_overlay && render_scale_factor == 1.0 {
            let (previews, morphed) = recent_task_preview_elements_with_morph(renderer, space, output);
            output_render_elements.extend(previews.into_iter().map(OutputRenderElements::ClippedPreview));
            morphed
        } else {
            std::collections::HashSet::new()
        };

        if show_window_preview && space.elements_for_output(output).count() > 0 {
            output_render_elements.extend(space_preview_elements(renderer, space, output));
        }

        let output_geo = space.output_geometry(output).expect("output without geometry");
        // Each monitor retains its own active and stacking order. Smithay's
        // shared Space order remains useful as the stable tie-breaker, while
        // focus changes on another output cannot reorder this output's apps.
        let output_focus_order = space.elements_for_output(output)
            .filter(|window| window.role() == crate::shell::WindowRole::Application)
            .map(|window| window.output_focus_order(&crate::state::projection_source(output).name()))
            .max()
            .unwrap_or(0);
        output_render_elements.extend(layer_surface_elements(renderer, output, render_scale_factor, |layer| {
            matches!(layer, WlrLayer::Overlay | WlrLayer::Top)
        }));
        if include_overlay && (render_scale_factor == 1.0 || lens_scene_pass()) {
            // VFX overlay (Mode-System lightning) sits above the blackhole lens and is never captured into LensSceneSlot.
            output_render_elements.extend(vfx_overlay_elements(output, space, renderer));
            output_render_elements.extend(lens_layer_elements::<R>(output, renderer));
            // Add Voltrix's separate shell window explicitly above app windows.
            // Screenshot readback uses this same element list, so Dock,
            // Island, Sidebar, and other shell UI are part of the captured
            // composed frame as well.
            output_render_elements.extend(shell_overlay_elements(output, space, renderer));
            output_render_elements.extend(blur_elements::<R>(output, renderer));
        }
        let scale = Scale::from(output.current_scale().fractional_scale() * render_scale_factor);
        let mut lower_layers_inserted = false;
        let mut output_windows = space.elements_for_output(output)
            .filter(|window| {
                if window.is_shell_overlay() || window.is_vfx_overlay() || window.is_lockscreen() || window.is_session_selector() { return false; }
                if crate::shell::fullscreen_output_for_window(space, window)
                    .is_some_and(|owner| owner != *output)
                {
                    return false;
                }
                let (is_maximized, maximized_output) = {
                    let state = window.decoration_state();
                    (state.is_maximized, state.maximized_output.clone())
                };
                if !is_maximized { return true; }
                let owner = maximized_output.as_deref()
                    .and_then(|name| space.outputs().find(|candidate| candidate.name() == name).cloned())
                    .or_else(|| crate::shell::output_for_window(space, window));
                owner.as_ref() == Some(output)
            })
            .collect::<Vec<_>>();
        output_windows.sort_by_key(|window| (window.z_index(), window.output_focus_order(&crate::state::projection_source(output).name())));
        for window in output_windows.into_iter().rev() {
            if !lower_layers_inserted
                && matches!(window.role(), crate::shell::WindowRole::Background | crate::shell::WindowRole::ShellPending)
            {
                // The maximize-gap blur sits right above the wallpaper and below every app window.
                if include_overlay && render_scale_factor == 1.0 { output_render_elements.extend(blur_below_elements::<R>(output, renderer)); }
                output_render_elements.extend(layer_surface_elements(renderer, output, render_scale_factor, |layer| {
                    matches!(layer, WlrLayer::Background | WlrLayer::Bottom)
                }));
                lower_layers_inserted = true;
            }
            if morphed_frames.contains(&window.decoration_state().frame_id) {
                continue;
            }
            let (is_maximized, animation_active) = {
                let state = window.decoration_state();
                (state.is_maximized, state.animation.is_some())
            };
            // Some clients briefly report an empty geometry while handling
            // the maximize configure. Smithay's Fit transform divides by the
            // source bounds, so only constrain valid, non-empty windows.
            let bounds = window.bbox();
            let constrain_maximized = is_maximized
                && !animation_active
                && !window.decoration_state().launch_animation_pending
                && bounds.size.w > 0
                && bounds.size.h > 0;
            if constrain_maximized {
                if crate::shell::is_game_window(window) {
                    let work_area = crate::shell::maximized_geometry(output_geo);
                    if bounds.size.w > work_area.size.w || bounds.size.h > work_area.size.h {
                        let target_loc = work_area.loc - output_geo.loc;
                        let constrain = Rectangle::new(target_loc, work_area.size);
                        let behavior = ConstrainBehavior {
                            reference: ConstrainReference::BoundingBox,
                            behavior: ConstrainScaleBehavior::Fit,
                            align: ConstrainAlign::CENTER,
                        };
                        output_render_elements.extend(
                            constrain_space_element(
                                renderer,
                                window,
                                target_loc,
                                1.0,
                                scale.x,
                                constrain,
                                behavior,
                            ).into_iter().map(OutputRenderElements::Preview),
                        );
                        continue;
                    }
                }
                // Maximize already configures the client to this output's
                // work-area size. Fitting the client buffer into that area a
                // second time can scale/crop it differently on displays with
                // different DPI. Render it at its committed desktop geometry
                // and let the output damage tracker clip to this monitor.
                let location = space.element_location(window).unwrap_or(output_geo.loc)
                    - window.geometry().loc - output_geo.loc;
                output_render_elements.extend(
                    window.render_elements_with_output_origin::<R, WindowRenderElement<R>>(
                        renderer,
                        location.to_physical_precise_round(scale),
                        scale,
                        1.0,
                        output_geo.loc,
                        Some((&crate::state::projection_source(output).name(), output_focus_order)),
                    ).into_iter().map(|element| OutputRenderElements::Space(
                        SpaceRenderElements::Element(Wrap::from(element))
                    )),
                );
                continue;
            }
            let location = space.element_location(window).unwrap_or(output_geo.loc)
                - window.geometry().loc - output_geo.loc;
            output_render_elements.extend(
                window.render_elements_with_output_origin::<R, WindowRenderElement<R>>(
                    renderer,
                    location.to_physical_precise_round(scale),
                    scale,
                    1.0,
                    output_geo.loc,
                    Some((&crate::state::projection_source(output).name(), output_focus_order)),
                ).into_iter().map(|element| OutputRenderElements::Space(
                    SpaceRenderElements::Element(Wrap::from(element))
                )),
            );
        }
        if !lower_layers_inserted {
            if include_overlay && render_scale_factor == 1.0 { output_render_elements.extend(blur_below_elements::<R>(output, renderer)); }
            output_render_elements.extend(layer_surface_elements(renderer, output, render_scale_factor, |layer| {
                matches!(layer, WlrLayer::Background | WlrLayer::Bottom)
            }));
        }
        if !space.elements_for_output(output).any(|window| window.role() == crate::shell::WindowRole::Background) {
            output_render_elements.extend(shell_background_fallback(renderer, space, output, render_scale_factor));
        }

        (output_render_elements, CLEAR_COLOR)
    }
}

fn shell_background_fallback<R>(
    renderer: &mut R, space: &Space<WindowElement>, output: &Output, render_scale_factor: f64,
) -> Vec<OutputRenderElements<R, WindowRenderElement<R>>>
where R: Renderer + ImportAll + ImportMem, R::TextureId: Clone + Send + 'static {
    let Some(background) = space.elements().find(|window| window.role() == crate::shell::WindowRole::Background) else { return Vec::new(); };
    let Some(geometry) = space.output_geometry(output) else { return Vec::new(); };
    let target = Rectangle::new(Point::from((0, 0)), geometry.size);
    let behavior = ConstrainBehavior {
        reference: ConstrainReference::BoundingBox,
        behavior: ConstrainScaleBehavior::Zoom,
        align: ConstrainAlign::CENTER,
    };
    let scale = Scale::from(output.current_scale().fractional_scale() * render_scale_factor);
    constrain_space_element(renderer, background, (0, 0), 1.0, scale, target, behavior)
        .map(OutputRenderElements::Preview).collect()
}

fn vfx_overlay_elements<R>(
    output: &Output,
    space: &Space<WindowElement>,
    renderer: &mut R,
) -> Vec<OutputRenderElements<R, WindowRenderElement<R>>>
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    if lens_scene_pass() { return Vec::new(); }
    let Some(output_geometry) = space.output_geometry(output) else { return Vec::new(); };
    let scale = Scale::from(output.current_scale().fractional_scale());
    space.elements_for_output(output).rev()
        .filter(|window| window.is_vfx_overlay())
        .filter(|window| window.shell_output() == Some(crate::state::projection_source(output)))
        .filter_map(|overlay| {
            let location = space.element_location(overlay)?;
            let location = (location - overlay.geometry().loc - output_geometry.loc)
                .to_physical_precise_round(scale);
            let overlay_elements: Vec<WindowRenderElement<R>> =
                AsRenderElements::<R>::render_elements::<WindowRenderElement<R>>(
                    overlay, renderer, location, scale, 1.0,
                );
            Some(overlay_elements.into_iter()
                .map(|element| OutputRenderElements::Window(Wrap::from(element)))
                .collect::<Vec<_>>())
        })
        .flatten()
        .collect()
}

fn shell_overlay_elements<R>(
    output: &Output,
    space: &Space<WindowElement>,
    renderer: &mut R,
) -> Vec<OutputRenderElements<R, WindowRenderElement<R>>>
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    let Some(output_geometry) = space.output_geometry(output) else { return Vec::new(); };
    let scale = Scale::from(output.current_scale().fractional_scale());
    space.elements_for_output(output).rev()
        .filter(|window| window.is_shell_overlay())
        .filter(|window| window.shell_output() == Some(crate::state::projection_source(output)))
        .filter_map(|overlay| {
            let location = space.element_location(overlay)?;
            let location = (location - overlay.geometry().loc - output_geometry.loc)
                .to_physical_precise_round(scale);
            let overlay_elements: Vec<WindowRenderElement<R>> =
                AsRenderElements::<R>::render_elements::<WindowRenderElement<R>>(
                    overlay, renderer, location, scale, 1.0,
                );
            Some(overlay_elements.into_iter()
                .map(|element| OutputRenderElements::Window(Wrap::from(element)))
                .collect::<Vec<_>>())
        })
        .flatten()
        .collect()
}

fn layer_surface_elements<R>(
    renderer: &mut R,
    output: &Output,
    render_scale_factor: f64,
    include_layer: impl Fn(WlrLayer) -> bool,
) -> Vec<OutputRenderElements<R, WindowRenderElement<R>>>
where
    R: Renderer + ImportAll + ImportMem,
    R::TextureId: Clone + Send + 'static,
{
    let layer_map = layer_map_for_output(output);
    let scale = Scale::from(output.current_scale().fractional_scale() * render_scale_factor);
    layer_map.layers().rev()
        .filter(|surface| include_layer(surface.layer()) ||
            (show_desktop_enabled(output) && surface.namespace() == "mpvpaper"))
        .filter_map(|surface| layer_map.layer_geometry(surface).map(|geometry| (surface, geometry.loc)))
        .flat_map(|(surface, location)| {
            AsRenderElements::<R>::render_elements::<WaylandSurfaceRenderElement<R>>(
                surface,
                renderer,
                location.to_physical_precise_round(scale),
                scale,
                1.0,
            )
        })
        .map(|element| OutputRenderElements::Space(SpaceRenderElements::Surface(element)))
        .collect()
}

#[allow(clippy::too_many_arguments)]
pub fn render_output<'a, 'd, R>(
    output: &'a Output,
    space: &'a Space<WindowElement>,
    custom_elements: impl IntoIterator<Item = CustomRenderElements<R>>,
    renderer: &'a mut R,
    framebuffer: &'a mut R::Framebuffer<'_>,
    damage_tracker: &'d mut OutputDamageTracker,
    age: usize,
    show_window_preview: bool,
) -> Result<RenderOutputResult<'d>, OutputDamageTrackerError<R::Error>>
where
    R: Renderer + ImportAll + ImportMem + ExportMem + Offscreen<GlesTexture>,
    R::TextureId: Clone + Send + 'static,
{
    let custom_elements = custom_elements.into_iter().collect::<Vec<_>>();
    let render_scale_factor = backdrop_scale_factor(output);
    if should_capture_backdrop(output, space) {
        let (underlay, underlay_color) = output_elements(output, space, Vec::new(), renderer, false, false, render_scale_factor);
        capture_backdrop(output, renderer, &underlay, underlay_color, false);
    }
    let (elements, clear_color) = output_elements(output, space, custom_elements, renderer, show_window_preview, true, 1.0);
    let rendered = damage_tracker.render_output(renderer, framebuffer, age, &elements, clear_color)?;
    capture_requested_screenshot(output, renderer, framebuffer);
    Ok(rendered)
}

#[cfg(test)]
mod backdrop_tests {
    use super::*;
    #[test]
    fn fast_blur_keeps_flat_colour_and_spreads_a_dot() {
        let mut flat = image::RgbaImage::from_pixel(32, 20, image::Rgba([90, 120, 200, 255]));
        fast_blur(&mut flat, 3.0);
        assert!(flat.pixels().all(|p| p.0 == [90, 120, 200, 255]));
        let mut dot = image::RgbaImage::from_pixel(33, 33, image::Rgba([0, 0, 0, 255]));
        dot.put_pixel(16, 16, image::Rgba([255, 255, 255, 255]));
        fast_blur(&mut dot, 2.0);
        let centre = dot.get_pixel(16, 16).0[0];
        let near = dot.get_pixel(18, 16).0[0];
        assert!(centre < 255 && near > 0 && centre >= near, "centre {centre} near {near}");
    }

    #[test]
    fn recording_audio_modes_parse_and_pick_sources() {
        assert_eq!(RecordingAudio::parse("System"), Some(RecordingAudio::System));
        assert_eq!(RecordingAudio::parse(" mic\n"), Some(RecordingAudio::Mic));
        assert_eq!(RecordingAudio::parse("both"), Some(RecordingAudio::Both));
        assert_eq!(RecordingAudio::parse("off"), Some(RecordingAudio::None));
        assert_eq!(RecordingAudio::parse("loud"), None);
        assert_eq!(RecordingAudio::None.sources().len(), 0);
        assert_eq!(RecordingAudio::System.sources(), ["@DEFAULT_MONITOR@"]);
        assert_eq!(RecordingAudio::Both.sources(), ["@DEFAULT_MONITOR@", "@DEFAULT_SOURCE@"]);
    }

    #[test]
    fn recording_arguments_match_the_audio_mode() {
        let silent = recording_output_args(RecordingAudio::None);
        assert!(silent.contains(&"-an".to_string()) && !silent.contains(&"pulse".to_string()) && !silent.contains(&"-shortest".to_string()));
        let system = recording_output_args(RecordingAudio::System);
        assert_eq!(system.iter().filter(|a| *a == "pulse").count(), 1);
        assert!(system.contains(&"[1:a]aresample=async=1:first_pts=0[a]".to_string()) && system.contains(&"-shortest".to_string()));
        // Wall-clock timestamps misplace short sounds (measured with beeps at known times), so they must stay out.
        assert!(!system.iter().any(|a| a.contains("wallclock")));
        // FFmpeg 9.1+ treats -thread_queue_size as a muxer-only option and aborts with exit 234 when placed before pulse inputs.
        assert!(!system.contains(&"-thread_queue_size".to_string()));
        let both = recording_output_args(RecordingAudio::Both);
        assert_eq!(both.iter().filter(|a| *a == "pulse").count(), 2);
        assert!(!both.contains(&"-thread_queue_size".to_string()));
        assert!(both.iter().any(|a| a.starts_with("[1:a][2:a]amix=inputs=2")));
        // The video encoder options come last-but-one, after the mix; the output path is added by the caller.
        assert!(both.contains(&"libx264".to_string()) && both.contains(&"aac".to_string()));
    }

    use smithay::utils::Transform;

    #[test]
    fn backdrop_dimensions_follow_logical_output_orientation() {
        let landscape = Size::<i32, Physical>::from((2560, 1600));
        assert_eq!(backdrop_capture_size(landscape), (768, 480).into());
        assert_eq!(backdrop_capture_size(Transform::_90.transform_size(landscape)), (768, 1229).into());
        assert_eq!(backdrop_capture_size((192, 108).into()), (192, 108).into());
    }

    #[test]
    #[ignore = "requires an EGL device or Mesa software rendering"]
    fn normalized_backdrop_readback_is_top_down() {
        use smithay::backend::{
            egl::{EGLContext, EGLDevice, EGLDisplay},
            renderer::{Bind, element::{Kind, solid::SolidColorBuffer}, gles::GlesRenderer},
        };
        let mut devices = EGLDevice::enumerate().expect("EGL enumeration failed").collect::<Vec<_>>();
        devices.sort_by_key(|device| !device.is_software());
        let mut renderer = devices.into_iter().find_map(|device| {
            let display = unsafe { EGLDisplay::new(device) }.ok()?;
            let context = EGLContext::new(&display).ok()?;
            unsafe { GlesRenderer::new(context) }.ok()
        }).expect("no usable EGL device");
        let size = Size::<i32, Buffer>::from((4, 4));
        let mut target: GlesTexture = renderer.create_buffer(Fourcc::Argb8888, size).unwrap();
        let mut framebuffer = renderer.bind(&mut target).unwrap();
        let top = SolidColorBuffer::new((4, 2), [1.0, 0.0, 0.0, 1.0]);
        let bottom = SolidColorBuffer::new((4, 2), [0.0, 1.0, 0.0, 1.0]);
        let elements = [
            SolidColorRenderElement::from_buffer(&top, (0, 0), 1.0, 1.0, Kind::Unspecified),
            SolidColorRenderElement::from_buffer(&bottom, (0, 2), 1.0, 1.0, Kind::Unspecified),
        ];
        let mut tracker = OutputDamageTracker::new((4, 4), 1.0, Transform::Normal);
        drop(tracker.render_output(&mut renderer, &mut framebuffer, 0, &elements, [0.0, 0.0, 0.0, 1.0]).unwrap());
        let mapping = renderer.copy_framebuffer(&framebuffer, Rectangle::from_size(size), Fourcc::Argb8888).unwrap();
        let pixels = renderer.map_texture(&mapping).unwrap();
        assert_eq!(&pixels[0..4], &[0, 0, 255, 255], "logical top must be the first BGRA row");
        assert_eq!(&pixels[48..52], &[0, 255, 0, 255], "logical bottom must be the last BGRA row");
    }
}
