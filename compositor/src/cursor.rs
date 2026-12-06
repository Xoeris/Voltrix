use std::{
    collections::HashMap,
    fs,
    io::Read,
    path::PathBuf,
    sync::atomic::{AtomicU64, Ordering},
    time::Duration,
};

use smithay::input::pointer::CursorIcon;
use tracing::warn;
use xcursor::{
    CursorTheme,
    parser::{Image, parse_xcursor},
};

static FALLBACK_CURSOR_DATA: &[u8] = include_bytes!("../resources/cursor.rgba");
static CURSOR_GENERATION: AtomicU64 = AtomicU64::new(1);

pub fn cursor_generation() -> u64 {
    CURSOR_GENERATION.load(Ordering::Relaxed)
}

pub struct Cursor {
    theme: CursorTheme,
    icons: HashMap<CursorIcon, Vec<Image>>,
    size: u32,
}

pub fn configured_cursor_env() -> (Option<String>, Option<u32>) {
    read_voltrix_cursor_state()
}

fn read_voltrix_cursor_state() -> (Option<String>, Option<u32>) {
    let config_root = std::env::var_os("XDG_CONFIG_HOME")
        .map(PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|home| PathBuf::from(home).join(".config")));
    let Some(path) = config_root.map(|root| root.join("voltrix/cursor-state.json")) else {
        return (None, None);
    };
    let Ok(text) = fs::read_to_string(path) else {
        return (None, None);
    };
    let theme = extract_json_string(&text, "theme_name").filter(|s| !s.is_empty());
    let size = extract_json_u32(&text, "size").filter(|&s| s >= 8 && s <= 256);
    (theme, size)
}

fn extract_json_string(text: &str, key: &str) -> Option<String> {
    let needle = format!("\"{key}\"");
    let after_key = text.split_once(&needle)?.1;
    let after_colon = after_key.split_once(':')?.1.trim_start();
    let rest = after_colon.strip_prefix('"')?;
    let end = rest.find('"')?;
    Some(rest[..end].to_owned())
}

fn extract_json_u32(text: &str, key: &str) -> Option<u32> {
    let needle = format!("\"{key}\"");
    let after_key = text.split_once(&needle)?.1;
    let after_colon = after_key.split_once(':')?.1.trim_start();
    let digits: String = after_colon.chars().take_while(|c| c.is_ascii_digit()).collect();
    digits.parse().ok()
}

impl Cursor {
    pub fn load() -> Cursor {
        let (saved_theme, saved_size) = read_voltrix_cursor_state();
        let name = saved_theme
            .or_else(|| std::env::var("XCURSOR_THEME").ok().filter(|s| !s.is_empty()))
            .unwrap_or_else(|| "default".into());
        let size = saved_size
            .or_else(|| std::env::var("XCURSOR_SIZE").ok().and_then(|s| s.parse().ok()))
            .unwrap_or(24);

        let theme = CursorTheme::load(&name);
        let icons = load_icon(&theme, CursorIcon::Default)
            .map_err(|err| warn!("Unable to load xcursor: {}, using fallback cursor", err))
            .unwrap_or_else(|_| {
                vec![Image {
                    size: 32,
                    width: 64,
                    height: 64,
                    xhot: 1,
                    yhot: 1,
                    delay: 1,
                    pixels_rgba: Vec::from(FALLBACK_CURSOR_DATA),
                    pixels_argb: vec![], //unused
                }]
            });

        CURSOR_GENERATION.fetch_add(1, Ordering::Relaxed);
        Cursor {
            theme,
            icons: HashMap::from([(CursorIcon::Default, icons)]),
            size,
        }
    }

    pub fn size(&self) -> u32 {
        self.size
    }

    pub fn reload(&mut self) {
        *self = Cursor::load();
    }

    pub fn get_image(&self, scale: u32, time: Duration) -> Image {
        let size = self.size * scale;
        frame(
            time.as_millis() as u32,
            size,
            self.icons
                .get(&CursorIcon::Default)
                .expect("default cursor was loaded"),
        )
    }

    pub fn get_image_for(&mut self, icon: CursorIcon, scale: u32, time: Duration) -> Image {
        if !self.icons.contains_key(&icon) {
            let icons = load_icon(&self.theme, icon).unwrap_or_else(|_| {
                self.icons
                    .get(&CursorIcon::Default)
                    .expect("default cursor was loaded")
                    .clone()
            });
            self.icons.insert(icon, icons);
        }
        let size = self.size * scale;
        frame(
            time.as_millis() as u32,
            size,
            self.icons.get(&icon).expect("cursor icon was loaded"),
        )
    }

    /// Theme icon whose artwork is pixel-identical to a client's cursor buffer (premultiplied ARGB, as the
    /// client loaded it from the same theme). Lets small client cursors be redrawn from the sharp configured size.
    pub fn match_icon(&mut self, width: u32, height: u32, argb: &[u8]) -> Option<CursorIcon> {
        use CursorIcon::*;
        for icon in [
            Default, Pointer, Text, Wait, Progress, Help, Crosshair, Move, NotAllowed, Grab, Grabbing, EwResize,
            NsResize, NeswResize, NwseResize, ColResize, RowResize, AllScroll, ContextMenu, Cell, Alias, Copy,
            NoDrop, ZoomIn, ZoomOut, VerticalText, NResize, SResize, EResize, WResize, NeResize, NwResize,
            SeResize, SwResize,
        ] {
            self.get_image_for(icon, 1, Duration::ZERO);
            let hit = self.icons.get(&icon).is_some_and(|images| {
                images
                    .iter()
                    .any(|i| {
                    // xcursor's pixels_argb is a,b,g,r per pixel; shm Argb8888 is b,g,r,a in memory (one byte rotation).
                    i.width == width
                        && i.height == height
                        && i.pixels_argb.len() == argb.len()
                        && i.pixels_argb.chunks_exact(4).zip(argb.chunks_exact(4)).all(|(c, p)| c[1] == p[0] && c[2] == p[1] && c[3] == p[2] && c[0] == p[3])
                })
            });
            if hit {
                return Some(icon);
            }
        }
        None
    }

    pub fn active_frame_delay_ms(&self, icon: CursorIcon, scale: u32) -> Option<u32> {
        let images = self.icons.get(&icon).or_else(|| self.icons.get(&CursorIcon::Default))?;
        let size = self.size * scale;
        let mut count = 0usize;
        let mut min_delay = u32::MAX;
        for image in nearest_images(size, images) {
            count += 1;
            if image.delay > 0 {
                min_delay = min_delay.min(image.delay);
            }
        }
        if count > 1 && min_delay < u32::MAX {
            Some(min_delay)
        } else {
            None
        }
    }
}

fn nearest_images(size: u32, images: &[Image]) -> impl Iterator<Item = &Image> {
    // Follow the nominal size of the cursor to choose the nearest
    let nearest_image = images
        .iter()
        .min_by_key(|image| (size as i32 - image.size as i32).abs())
        .unwrap();

    images
        .iter()
        .filter(move |image| image.width == nearest_image.width && image.height == nearest_image.height)
}

fn frame(mut millis: u32, size: u32, images: &[Image]) -> Image {
    let total = nearest_images(size, images).fold(0, |acc, image| acc + image.delay);
    if total == 0 {
        return nearest_images(size, images).next().unwrap().clone();
    }
    millis %= total;

    for img in nearest_images(size, images) {
        if millis < img.delay {
            return img.clone();
        }
        millis -= img.delay;
    }

    unreachable!()
}

#[derive(thiserror::Error, Debug)]
enum Error {
    #[error("Theme has no cursor for {0}")]
    NoCursor(String),
    #[error("Error opening xcursor file: {0}")]
    File(#[from] std::io::Error),
    #[error("Failed to parse XCursor file")]
    Parse,
}

fn load_icon(theme: &CursorTheme, icon: CursorIcon) -> Result<Vec<Image>, Error> {
    let icon_path = theme
        .load_icon(icon.name())
        .or_else(|| icon.alt_names().iter().find_map(|name| theme.load_icon(name)))
        .ok_or_else(|| Error::NoCursor(icon.name().into()))?;
    let mut cursor_file = std::fs::File::open(icon_path)?;
    let mut cursor_data = Vec::new();
    cursor_file.read_to_end(&mut cursor_data)?;
    parse_xcursor(&cursor_data).ok_or(Error::Parse)
}
