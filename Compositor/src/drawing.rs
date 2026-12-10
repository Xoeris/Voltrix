#![allow(clippy::too_many_arguments)]

use smithay::{
    backend::allocator::Fourcc,
    backend::renderer::{
        Color32F, ImportAll, ImportMem, Renderer, Texture,
        element::{
            AsRenderElements, Kind,
            memory::{MemoryRenderBuffer, MemoryRenderBufferRenderElement},
            surface::WaylandSurfaceRenderElement,
        },
    },
    input::pointer::CursorImageStatus,
    render_elements,
    utils::{Logical, Physical, Point, Scale, Transform},
};
use std::time::Instant;
use std::sync::OnceLock;
#[cfg(feature = "debug")]
use smithay::{
    backend::renderer::{
        Frame,
        element::{Element, Id, RenderElement},
        utils::CommitCounter,
    },
        utils::{Buffer, Rectangle, Size, Transform, user_data::UserDataMap},
};

pub fn startup_background_id() -> smithay::backend::renderer::element::Id {
    static STARTUP_BACKGROUND_ID: OnceLock<smithay::backend::renderer::element::Id> = OnceLock::new();
    STARTUP_BACKGROUND_ID.get_or_init(smithay::backend::renderer::element::Id::new).clone()
}

pub static CLEAR_COLOR: Color32F = Color32F::new(0.067, 0.067, 0.086, 1.0);
pub static CLEAR_COLOR_FULLSCREEN: Color32F = Color32F::new(0.0, 0.0, 0.0, 0.0);

pub struct PointerElement {
    buffer: Option<MemoryRenderBuffer>,
    status: CursorImageStatus,
    /// This frame's snap preview rectangle (output-local) and opacity.
    preview: Option<(smithay::utils::Rectangle<i32, Logical>, f32)>,
    preview_morph: Option<SnapMorph>,
    preview_buffer: Option<MemoryRenderBuffer>,
    preview_buffer_size: (i32, i32),
    /// Unpadded `(width, height)` of the theme cursor image last set via `set_buffer`.
    image_size: (u32, u32),
}

impl Default for PointerElement {
    fn default() -> Self {
        Self {
            buffer: Default::default(),
            status: CursorImageStatus::default_named(),
            preview: None,
            preview_morph: None,
            preview_buffer: None,
            preview_buffer_size: (0, 0),
            image_size: (24, 24),
        }
    }
}

impl PointerElement {
    /// Physical top-left of the cursor image at its natural size; client cursors are then resized about
    /// the click point in `render_elements`.
    pub fn origin(
        &self,
        cursor_pos: Point<f64, Logical>,
        hotspot: Point<i32, Logical>,
        scale: Scale<f64>,
    ) -> Point<i32, Physical> {
        if matches!(self.status, CursorImageStatus::Surface(_)) {
            // Client hotspots are logical.
            return (cursor_pos - hotspot.to_f64()).to_physical(scale).to_i32_round();
        }
        // Named cursors: `hotspot` is already in physical pixels at the configured size (see `named_hotspot`).
        let physical = cursor_pos.to_physical(scale);
        Point::from((physical.x - hotspot.x as f64, physical.y - hotspot.y as f64)).to_i32_round()
    }

    pub fn set_status(&mut self, status: CursorImageStatus) {
        self.status = status;
    }

    pub fn set_buffer(&mut self, buffer: MemoryRenderBuffer, image_size: (u32, u32)) {
        self.image_size = (image_size.0.max(1), image_size.1.max(1));
        self.buffer = Some(buffer);
    }

    pub fn set_preview(
        &mut self,
        preview: Option<crate::state::WindowSnapPreview>,
        output_origin: Point<i32, Logical>,
    ) {
        let now = Instant::now();
        self.preview_morph = SnapMorph::retarget(self.preview_morph, preview, now);
        self.preview = self.preview_morph.map(|morph| {
            // Drawn at the destination size once, then stretched while it morphs.
            let size = (morph.to.size.w.round().max(1.0) as i32, morph.to.size.h.round().max(1.0) as i32);
            if morph.to_alpha > 0.0 && self.preview_buffer_size != size {
                self.preview_buffer = Some(snap_preview_buffer(size));
                self.preview_buffer_size = size;
            }
            let (rect, alpha) = morph.at(now);
            let mut geometry = rect.to_i32_round::<i32>();
            geometry.loc -= output_origin;
            (geometry, alpha)
        });
    }
}

const SNAP_MORPH_SECONDS: f64 = 0.26;
type Area = smithay::utils::Rectangle<f64, Logical>;

/// The snap preview in flight between two zones, in global coordinates.
#[derive(Debug, Clone, Copy)]
struct SnapMorph {
    from: Area,
    to: Area,
    from_alpha: f32,
    to_alpha: f32,
    started: Instant,
}

impl SnapMorph {
    /// Starts a new morph whenever the zone changes, from wherever the preview
    /// is right now. Returns `None` once a dismissed preview has faded out.
    fn retarget(
        current: Option<Self>,
        preview: Option<crate::state::WindowSnapPreview>,
        now: Instant,
    ) -> Option<Self> {
        let finished = |morph: &Self| now.saturating_duration_since(morph.started).as_secs_f64() >= SNAP_MORPH_SECONDS;
        let current = current.filter(|morph| morph.to_alpha > 0.0 || !finished(morph));
        let Some(preview) = preview else {
            return current.map(|morph| {
                if morph.to_alpha == 0.0 { return morph; }
                let (from, from_alpha) = morph.at(now);
                Self { from, to: shrink(from), from_alpha, to_alpha: 0.0, started: now }
            });
        };
        let to = preview.geometry.to_f64();
        if let Some(morph) = current.filter(|morph| morph.to_alpha > 0.0 && morph.to == to) {
            return Some(morph);
        }
        let (from, from_alpha) = match current {
            Some(morph) => morph.at(now),
            None => {
                let mut from = shrink(to);
                // Maximize slides down from the top edge.
                if preview.slide_from_top { from.loc.y -= to.size.h * 0.5; }
                (from, 0.0)
            }
        };
        Some(Self { from, to, from_alpha, to_alpha: 1.0, started: now })
    }

    fn at(&self, now: Instant) -> (Area, f32) {
        let t = (now.saturating_duration_since(self.started).as_secs_f64() / SNAP_MORPH_SECONDS).clamp(0.0, 1.0);
        if t >= 1.0 { return (self.to, self.to_alpha); }
        if t <= 0.0 { return (self.from, self.from_alpha); }
        // Ease out with a slight overshoot, so the shape settles like a spring.
        let u = t - 1.0;
        let shape = 1.0 + 1.9 * u * u * u + 0.9 * u * u;
        let mix = |a: f64, b: f64| a + (b - a) * shape;
        let rect = Area::new(
            (mix(self.from.loc.x, self.to.loc.x), mix(self.from.loc.y, self.to.loc.y)).into(),
            (mix(self.from.size.w, self.to.size.w).max(1.0), mix(self.from.size.h, self.to.size.h).max(1.0)).into(),
        );
        let fade = (1.0 - u * u * u * u) as f32;
        (rect, self.from_alpha + (self.to_alpha - self.from_alpha) * fade)
    }
}

/// The rectangle at 88% size around the same center.
fn shrink(rect: Area) -> Area {
    Area::new(
        (rect.loc.x + rect.size.w * 0.06, rect.loc.y + rect.size.h * 0.06).into(),
        (rect.size.w * 0.88, rect.size.h * 0.88).into(),
    )
}

fn snap_preview_buffer(size: (i32, i32)) -> MemoryRenderBuffer {
    let (width, height) = size;
    let margin = 6.0_f32.min((width.min(height) as f32) * 0.15);
    let inner_w = (width as f32 - margin * 2.0).max(2.0);
    let inner_h = (height as f32 - margin * 2.0).max(2.0);
    let half_w = inner_w * 0.5;
    let half_h = inner_h * 0.5;
    let cx = width as f32 * 0.5;
    let cy = height as f32 * 0.5;
    let radius = 12.0_f32.min(half_w * 0.5).min(half_h * 0.5);
    let border_w = 2.0_f32;
    let highlight_w = 1.0_f32;

    let mut rgba = vec![0_u8; width as usize * height as usize * 4];
    for y in 0..height {
        let py = y as f32 + 0.5 - cy;
        for x in 0..width {
            let px = x as f32 + 0.5 - cx;
            // Signed distance to the inset rounded rectangle (negative inside, positive outside).
            let qx = px.abs() - (half_w - radius);
            let qy = py.abs() - (half_h - radius);
            let dist = (qx.max(0.0).hypot(qy.max(0.0)) + qx.max(qy).min(0.0)) - radius;

            let outer_cov = (0.5 - dist).clamp(0.0, 1.0);
            if outer_cov <= 0.0 {
                continue;
            }

            // Layer 1: translucent Voltrix yellow-amber glass fill (#FFC94A @ 16% alpha).
            let fill_a = 0.16_f32;
            let (mut r, mut g, mut b, mut a) = (255.0 * fill_a, 201.0 * fill_a, 74.0 * fill_a, fill_a);

            // Layer 2: subtle 1px inner highlight rim (#FFE699 @ 32% alpha) just inside the border.
            let inner_edge = dist + border_w;
            let hl_cov = ((0.5 - inner_edge).clamp(0.0, 1.0)) * ((inner_edge + highlight_w + 0.5).clamp(0.0, 1.0));
            if hl_cov > 0.0 {
                let ha = 0.32_f32 * hl_cov;
                let inv = 1.0 - ha;
                r = 255.0 * ha + r * inv;
                g = 230.0 * ha + g * inv;
                b = 153.0 * ha + b * inv;
                a = ha + a * inv;
            }

            // Layer 3: crisp 2px Voltrix yellow border (#FFC94A @ 92% alpha).
            let border_cov = ((dist + border_w + 0.5).clamp(0.0, 1.0)) * outer_cov;
            if border_cov > 0.0 {
                let ba = 0.92_f32 * border_cov;
                let inv = 1.0 - ba;
                r = 255.0 * ba + r * inv;
                g = 201.0 * ba + g * inv;
                b = 74.0 * ba + b * inv;
                a = ba + a * inv;
            }

            // Apply outer anti-aliased edge coverage to premultiplied channels.
            let index = (y as usize * width as usize + x as usize) * 4;
            rgba[index] = (r * outer_cov).round().clamp(0.0, 255.0) as u8;
            rgba[index + 1] = (g * outer_cov).round().clamp(0.0, 255.0) as u8;
            rgba[index + 2] = (b * outer_cov).round().clamp(0.0, 255.0) as u8;
            rgba[index + 3] = ((a * outer_cov) * 255.0).round().clamp(0.0, 255.0) as u8;
        }
    }
    MemoryRenderBuffer::from_slice(
        &rgba,
        Fourcc::Abgr8888,
        size,
        1,
        Transform::Normal,
        None,
    )
}

render_elements! {
    pub PointerRenderElement<R> where R: ImportAll + ImportMem;
    Surface=WaylandSurfaceRenderElement<R>,
    Memory=MemoryRenderBufferRenderElement<R>,
    RescaledMemory=smithay::backend::renderer::element::utils::RescaleRenderElement<MemoryRenderBufferRenderElement<R>>,
    Rescaled=smithay::backend::renderer::element::utils::RescaleRenderElement<WaylandSurfaceRenderElement<R>>,
}

impl<R: Renderer> std::fmt::Debug for PointerRenderElement<R> {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Surface(arg0) => f.debug_tuple("Surface").field(arg0).finish(),
            Self::Memory(arg0) => f.debug_tuple("Memory").field(arg0).finish(),
            Self::RescaledMemory(arg0) => f.debug_tuple("RescaledMemory").field(arg0).finish(),
            Self::Rescaled(arg0) => f.debug_tuple("Rescaled").field(arg0).finish(),
            Self::_GenericCatcher(arg0) => f.debug_tuple("_GenericCatcher").field(arg0).finish(),
        }
    }
}

impl<T: Texture + Clone + Send + 'static, R> AsRenderElements<R> for PointerElement
where
    R: Renderer<TextureId = T> + ImportAll + ImportMem,
{
    type RenderElement = PointerRenderElement<R>;
    fn render_elements<E>(
        &self,
        renderer: &mut R,
        location: Point<i32, Physical>,
        scale: Scale<f64>,
        alpha: f32,
    ) -> Vec<E>
    where
        E: From<PointerRenderElement<R>>,
    {
        let mut elements: Vec<PointerRenderElement<R>> = match &self.status {
            CursorImageStatus::Hidden => vec![],
            // Always render `Default` for a named shape.
            CursorImageStatus::Named(_) => {
                if let Some(buffer) = self.buffer.as_ref() {
                    // Scale the full padded buffer (`src` = full buffer, never cropped) so the inner theme
                    // image measures exactly `phys_sz` physical pixels across at every output scale.
                    let (img_w, img_h) = (self.image_size.0.max(1), self.image_size.1.max(1));
                    let (nw, nh) = (img_w + 2 * CURSOR_PAD, img_h + 2 * CURSOR_PAD);
                    let phys_sz = cached_cursor_logical_size() as f64;
                    let k = phys_sz / img_w.max(img_h) as f64;
                    let target_phys_w = (nw as f64 * k).round().max(12.0);
                    let target_phys_h = (nh as f64 * k).round().max(12.0);

                    let mem_element = MemoryRenderBufferRenderElement::from_buffer(
                        renderer,
                        location.to_f64(),
                        buffer,
                        None,
                        None,
                        None,
                        Kind::Cursor,
                    )
                    .expect("Lost system pointer buffer");

                    let natural_geo =
                        smithay::backend::renderer::element::Element::geometry(&mem_element, scale);
                    let factor_x = target_phys_w / natural_geo.size.w.max(1) as f64;
                    let factor_y = target_phys_h / natural_geo.size.h.max(1) as f64;
                    if (factor_x - 1.0).abs() < 1e-3 && (factor_y - 1.0).abs() < 1e-3 {
                        vec![PointerRenderElement::Memory(mem_element)]
                    } else {
                        vec![PointerRenderElement::RescaledMemory(
                            smithay::backend::renderer::element::utils::RescaleRenderElement::from_element(
                                mem_element,
                                location,
                                Scale::from((factor_x, factor_y)),
                            ),
                        )]
                    }
                } else {
                    vec![]
                }
            }
            CursorImageStatus::Surface(surface) => {
                let elements: Vec<PointerRenderElement<R>> =
                    smithay::backend::renderer::element::surface::render_elements_from_surface_tree(
                        renderer,
                        surface,
                        location,
                        scale,
                        alpha,
                        Kind::Cursor,
                    );
                // Apps pick their own cursor image size (Avalonia: 24 px), so the cursor changed size from
                // window to window. Smithay sizes a surface element with the draw-time output scale, so resize it
                // about the click point to the configured physical size, like the compositor's own cursor.
                let factor = client_cursor_factor(surface, scale.x);
                if (factor - 1.0).abs() < 1e-3 {
                    elements
                } else {
                    let hotspot = smithay::wayland::compositor::with_states(surface, |states| {
                        states
                            .data_map
                            .get::<std::sync::Mutex<smithay::input::pointer::CursorImageAttributes>>()
                            .map(|attrs| attrs.lock().unwrap().hotspot)
                            .unwrap_or_default()
                    });
                    let anchor = location + hotspot.to_f64().to_physical(scale).to_i32_round();
                    elements
                        .into_iter()
                        .filter_map(|element| match element {
                            PointerRenderElement::Surface(surface_element) => Some(PointerRenderElement::Rescaled(
                                smithay::backend::renderer::element::utils::RescaleRenderElement::from_element(
                                    surface_element,
                                    anchor,
                                    factor,
                                ),
                            )),
                            other => Some(other),
                        })
                        .collect()
                }
            }
        };
        if let Some((geometry, alpha)) = self.preview {
            if let Some(buffer) = self.preview_buffer.as_ref() {
                if let Ok(preview) = MemoryRenderBufferRenderElement::from_buffer(
                    renderer,
                    geometry.loc.to_f64().to_physical(scale),
                    buffer,
                    Some(alpha),
                    None,
                    Some(geometry.size),
                    Kind::Unspecified,
                ) {
                    elements.push(PointerRenderElement::Memory(preview));
                }
            }
        }
        elements.into_iter().map(E::from).collect()
    }
}

#[cfg(feature = "debug")]
pub static FPS_NUMBERS_PNG: &[u8] = include_bytes!("../resources/numbers.png");

#[cfg(feature = "debug")]
#[derive(Debug, Clone)]
pub struct FpsElement<T: Texture> {
    id: Id,
    value: u32,
    texture: T,
    commit_counter: CommitCounter,
}

#[cfg(feature = "debug")]
impl<T: Texture> FpsElement<T> {
    pub fn new(texture: T) -> Self {
        FpsElement {
            id: Id::new(),
            texture,
            value: 0,
            commit_counter: CommitCounter::default(),
        }
    }

    pub fn update_fps(&mut self, fps: u32) {
        if self.value != fps {
            self.value = fps;
            self.commit_counter.increment();
        }
    }
}

#[cfg(feature = "debug")]
impl<T> Element for FpsElement<T>
where
    T: Texture + 'static,
{
    fn id(&self) -> &Id {
        &self.id
    }

    fn location(&self, _scale: Scale<f64>) -> Point<i32, Physical> {
        (0, 0).into()
    }

    fn src(&self) -> Rectangle<f64, Buffer> {
        let digits = if self.value < 10 {
            1
        } else if self.value < 100 {
            2
        } else {
            3
        };
        Rectangle::from_size((24 * digits, 35).into()).to_f64()
    }

    fn geometry(&self, scale: Scale<f64>) -> Rectangle<i32, Physical> {
        let digits = if self.value < 10 {
            1
        } else if self.value < 100 {
            2
        } else {
            3
        };
        Rectangle::from_size((24 * digits, 35).into()).to_physical_precise_round(scale)
    }

    fn current_commit(&self) -> CommitCounter {
        self.commit_counter
    }
}

#[cfg(feature = "debug")]
impl<R> RenderElement<R> for FpsElement<R::TextureId>
where
    R: Renderer + ImportAll,
    R::TextureId: 'static,
{
    fn draw(
        &self,
        frame: &mut R::Frame<'_, '_>,
        _src: Rectangle<f64, Buffer>,
        dst: Rectangle<i32, Physical>,
        damage: &[Rectangle<i32, Physical>],
        _opaque_regions: &[Rectangle<i32, Physical>],
        _cache: Option<&UserDataMap>,
    ) -> Result<(), R::Error> {
        // FIXME: respect the src for cropping
        let scale = dst.size.to_f64() / self.src().size;
        let value_str = std::cmp::min(self.value, 999).to_string();
        let mut offset: Point<f64, Physical> = Point::from((0.0, 0.0));
        for digit in value_str.chars().map(|d| d.to_digit(10).unwrap()) {
            let digit_location = dst.loc.to_f64() + offset;
            let digit_size = Size::<i32, Logical>::from((22, 35)).to_f64().to_physical(scale);
            let dst = Rectangle::new(
                digit_location.to_i32_round(),
                ((digit_size.to_point() + digit_location).to_i32_round() - digit_location.to_i32_round())
                    .to_size(),
            );
            let damage = damage
                .iter()
                .cloned()
                .flat_map(|x| x.intersection(dst))
                .map(|mut x| {
                    x.loc -= dst.loc;
                    x
                })
                .collect::<Vec<_>>();
            let texture_src: Rectangle<i32, Buffer> = match digit {
                9 => Rectangle::from_size((22, 35).into()),
                6 => Rectangle::new((22, 0).into(), (22, 35).into()),
                3 => Rectangle::new((44, 0).into(), (22, 35).into()),
                1 => Rectangle::new((66, 0).into(), (22, 35).into()),
                8 => Rectangle::new((0, 35).into(), (22, 35).into()),
                0 => Rectangle::new((22, 35).into(), (22, 35).into()),
                2 => Rectangle::new((44, 35).into(), (22, 35).into()),
                7 => Rectangle::new((0, 70).into(), (22, 35).into()),
                4 => Rectangle::new((22, 70).into(), (22, 35).into()),
                5 => Rectangle::new((44, 70).into(), (22, 35).into()),
                _ => unreachable!(),
            };

            frame.render_texture_from_to(
                &self.texture,
                texture_src.to_f64(),
                dst,
                &damage,
                &[],
                Transform::Normal,
                1.0,
            )?;
            offset += Point::from((24.0, 0.0)).to_physical(scale);
        }

        Ok(())
    }
}

/// Resize factor that makes a square client cursor come out at the configured physical size. Other shapes
/// (custom game cursors) stay untouched (1.0).
fn client_cursor_factor(
    surface: &smithay::reexports::wayland_server::protocol::wl_surface::WlSurface,
    output_scale: f64,
) -> f64 {
    let logical = smithay::wayland::compositor::with_states(surface, |states| {
        states
            .data_map
            .get::<smithay::backend::renderer::utils::RendererSurfaceStateUserData>()
            .and_then(|data| data.lock().ok().and_then(|data| data.surface_size()))
    });
    match logical {
        Some(size) if size.w == size.h && (8..=128).contains(&size.w) && output_scale > 0.0 => {
            cached_cursor_logical_size() as f64 / (size.w as f64 * output_scale)
        }
        _ => 1.0,
    }
}

/// Hotspot of a theme image that is drawn at the configured size, in physical pixels.
pub(crate) fn named_hotspot(xhot: u32, yhot: u32, image_width: u32, image_height: u32) -> Point<i32, Logical> {
    let base = image_width.max(image_height).max(1) as f64;
    let k = cached_cursor_logical_size() as f64 / base;
    let pad = CURSOR_PAD;
    Point::from((((xhot + pad) as f64 * k).round() as i32, ((yhot + pad) as f64 * k).round() as i32))
}

/// Transparent margin (source pixels) around theme cursor images, so art that touches the image edge is
/// not cut flat when scaled.
pub(crate) const CURSOR_PAD: u32 = 4;

/// Theme image `pixels_rgba` with `CURSOR_PAD` transparent pixels on every side.
pub(crate) fn padded_cursor_buffer(pixels: &[u8], w: u32, h: u32) -> MemoryRenderBuffer {
    let pad = CURSOR_PAD as usize;
    let (w, h) = (w as usize, h as usize);
    let (nw, nh) = (w + 2 * pad, h + 2 * pad);
    let mut out = vec![0u8; nw * nh * 4];
    for y in 0..h {
        let src = y * w * 4;
        let dst = ((y + pad) * nw + pad) * 4;
        out[dst..dst + w * 4].copy_from_slice(&pixels[src..src + w * 4]);
    }
    MemoryRenderBuffer::from_slice(
        &out,
        smithay::backend::allocator::Fourcc::Argb8888,
        (nw as i32, nh as i32),
        1,
        smithay::utils::Transform::Normal,
        None,
    )
}

pub(crate) fn cached_cursor_logical_size() -> i32 {
    use std::sync::Mutex;
    static CACHE: Mutex<Option<(Instant, u64, i32)>> = Mutex::new(None);
    let now = Instant::now();
    let generation = crate::cursor::cursor_generation();
    if let Ok(mut guard) = CACHE.lock() {
        if let Some((last, cached_gen, sz)) = *guard {
            if cached_gen == generation && now.duration_since(last) < std::time::Duration::from_millis(500) {
                return sz;
            }
        }
        let sz = crate::cursor::configured_cursor_env().1.unwrap_or(24).clamp(12, 96) as i32;
        *guard = Some((now, generation, sz));
        return sz;
    }
    24
}

/// Theme icon a client cursor surface is a copy of, cached until the client commits or the theme reloads.
pub fn match_client_cursor(
    surface: &smithay::reexports::wayland_server::protocol::wl_surface::WlSurface,
    theme: &mut crate::cursor::Cursor,
) -> Option<smithay::input::pointer::CursorIcon> {
    use smithay::reexports::wayland_server::Resource;
    use std::sync::Mutex;
    static CACHE: Mutex<Option<(
        smithay::reexports::wayland_server::backend::ObjectId,
        smithay::backend::renderer::utils::CommitCounter,
        u64,
        Option<smithay::input::pointer::CursorIcon>,
    )>> = Mutex::new(None);

    let (buffer, commit) = smithay::wayland::compositor::with_states(surface, |states| {
        let data = states.data_map.get::<smithay::backend::renderer::utils::RendererSurfaceStateUserData>()?;
        let data = data.lock().ok()?;
        Some((data.buffer()?.clone(), data.current_commit()))
    })?;
    let generation = crate::cursor::cursor_generation();
    // Clients animate and swap cursors by re-committing (often into the same buffer), so key on the commit.
    let key = (surface.id(), commit, generation);
    if let Some((s, b, g, icon)) = CACHE.lock().unwrap().as_ref() {
        if *s == key.0 && *b == key.1 && *g == key.2 {
            return *icon;
        }
    }
    let icon = smithay::wayland::shm::with_buffer_contents(&buffer, |ptr, len, data| {
        if data.offset < 0 || data.width <= 0 || data.height <= 0 || data.stride < data.width * 4 {
            return None;
        }
        if !matches!(
            data.format,
            smithay::reexports::wayland_server::protocol::wl_shm::Format::Argb8888
                | smithay::reexports::wayland_server::protocol::wl_shm::Format::Xrgb8888
        ) {
            return None;
        }
        let (offset, w, h, stride) = (
            data.offset as usize,
            data.width as usize,
            data.height as usize,
            data.stride as usize,
        );
        if !(8..=256).contains(&w) || !(8..=256).contains(&h) {
            return None;
        }
        let end = offset.checked_add(stride.checked_mul(h)?)?;
        if end > len {
            return None;
        }
        // `ptr` points to the start of the `wl_shm_pool`; individual cursor images sit at `data.offset`.
        let mut argb = Vec::with_capacity(w * h * 4);
        for row in 0..h {
            let row_start = offset + row * stride;
            argb.extend_from_slice(unsafe { std::slice::from_raw_parts(ptr.add(row_start), w * 4) });
        }
        theme.match_icon(w as u32, h as u32, &argb)
    })
    .ok()
    .flatten();
    *CACHE.lock().unwrap() = Some((key.0, key.1, key.2, icon));
    icon
}

#[cfg(test)]
mod snap_morph_tests {
    use super::*;
    use crate::state::WindowSnapPreview;
    use std::time::Duration;

    fn zone(x: i32, w: i32, h: i32) -> Option<WindowSnapPreview> {
        Some(WindowSnapPreview {
            geometry: smithay::utils::Rectangle::new((x, 0).into(), (w, h).into()),
            slide_from_top: false,
        })
    }

    #[test]
    fn morphs_from_one_zone_to_the_next_and_fades_out() {
        let start = Instant::now();
        let ms = |n| start + Duration::from_millis(n);
        let shown = SnapMorph::retarget(None, zone(0, 900, 1000), start).unwrap();
        assert_eq!(shown.at(start).1, 0.0);
        assert_eq!(shown.at(ms(500)), (shown.to, 1.0));

        // Same zone again keeps the running animation.
        let same = SnapMorph::retarget(Some(shown), zone(0, 900, 1000), ms(500)).unwrap();
        assert_eq!(same.started, start);

        // A new zone starts exactly where the preview currently is.
        let moved = SnapMorph::retarget(Some(same), zone(912, 900, 500), ms(500)).unwrap();
        assert_eq!(moved.at(ms(500)), (shown.to, 1.0));
        let halfway = moved.at(ms(560)).0;
        assert!(halfway.loc.x > 0.0 && halfway.loc.x < 912.0);
        assert!(halfway.size.h < 1000.0);
        assert_eq!(moved.at(ms(1000)).0, moved.to);

        let leaving = SnapMorph::retarget(Some(moved), None, ms(1000)).unwrap();
        assert_eq!(leaving.at(ms(1500)).1, 0.0);
        assert!(SnapMorph::retarget(Some(leaving), None, ms(1500)).is_none());
    }
}
