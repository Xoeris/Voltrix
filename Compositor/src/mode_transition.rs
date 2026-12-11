//! State files VoltDsk publishes while it animates a Mode-System switch.

use std::{path::PathBuf, time::Duration};

/// Compositor-wide growing blackhole transition driven by VoltDsk when switching Mode-System
/// (Programming / Work / Study). `radius` is normalized to the screen half-diagonal (0..1.35);
/// `phase` is 0.0 while swallowing the outgoing mode and 1.0 while expanding open into the new mode.
pub struct ModeTransitionState {
    pub phase: f32,
    pub radius: f32,
    pub twist: f32,
    pub r: f32,
    pub g: f32,
    pub b: f32,
    pub ring_alpha: f32,
    pub time: f32,
    /// Optional ninth field: absent or 0 is Black Hole, 1 is Slicer, 2 is Pixel Scan.
    pub style: TransitionStyle,
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum TransitionStyle { BlackHole, Slicer, PixelScan }

pub fn mode_transition_state(display_index: usize) -> Option<ModeTransitionState> {
    let runtime_dir = std::env::var_os("XDG_RUNTIME_DIR")?;
    let base = PathBuf::from(runtime_dir).join(format!("voltrix-frame-{}", std::process::id()));
    let per_display = base.join(format!("mode-transition-{display_index}"));
    let path = if per_display.exists() {
        per_display
    } else if display_index == 0 {
        base.join("mode-transition")
    } else {
        return None;
    };
    let fresh = std::fs::metadata(&path)
        .and_then(|meta| meta.modified())
        .map(|modified| modified.elapsed().unwrap_or_default() < Duration::from_millis(400))
        .unwrap_or(false);
    if !fresh { return None; }
    let text = std::fs::read_to_string(path).ok()?;
    let mut numbers = text.split_whitespace().filter_map(|part| part.parse::<f32>().ok());
    let phase = numbers.next()?.clamp(-1.0, 1.0);
    let radius = numbers.next()?.clamp(0.0, 2.0);
    let twist = numbers.next()?.clamp(-8.0, 8.0);
    let r = numbers.next()?.clamp(0.0, 1.0);
    let g = numbers.next()?.clamp(0.0, 1.0);
    let b = numbers.next()?.clamp(0.0, 1.0);
    let ring_alpha = numbers.next()?.clamp(0.0, 1.0);
    let time = numbers.next().unwrap_or(0.0);
    let style = match numbers.next().map_or(0, |style| style.round() as i32) {
        1 => TransitionStyle::Slicer,
        2 => TransitionStyle::PixelScan,
        _ => TransitionStyle::BlackHole,
    };
    Some(ModeTransitionState { phase, radius, twist, r, g, b, ring_alpha, time, style })
}

pub fn any_mode_transition_active() -> bool {
    let Some(runtime_dir) = std::env::var_os("XDG_RUNTIME_DIR") else { return false; };
    let base = PathBuf::from(runtime_dir).join(format!("voltrix-frame-{}", std::process::id()));
    let Ok(entries) = std::fs::read_dir(base) else { return false; };
    for entry in entries.flatten() {
        let name = entry.file_name();
        let name = name.to_string_lossy();
        if name == "mode-transition" || (name.starts_with("mode-transition-") && !name.ends_with(".tmp")) {
            let fresh = entry.metadata()
                .and_then(|meta| meta.modified())
                .map(|modified| modified.elapsed().unwrap_or_default() < Duration::from_millis(400))
                .unwrap_or(false);
            if fresh { return true; }
        }
    }
    false
}

/// Zenith on/off wave: `front` is the radius as a fraction of the output diagonal, `x`/`y` the source normalized to the output,
/// `alpha` the fade envelope (negative pushes outward, positive pulls inward).
pub struct WaveState { pub front: f32, pub x: f32, pub y: f32, pub alpha: f32 }

pub fn wave_state(display_index: usize) -> Option<WaveState> {
    let runtime_dir = std::env::var_os("XDG_RUNTIME_DIR")?;
    let path = PathBuf::from(runtime_dir)
        .join(format!("voltrix-frame-{}", std::process::id()))
        .join(format!("zenith-wave-{display_index}"));
    // A stale file means VoltDsk stopped mid-wave.
    if std::fs::metadata(&path).ok()?.modified().ok()?.elapsed().unwrap_or_default() >= Duration::from_millis(250) {
        return None;
    }
    parse_wave(&std::fs::read_to_string(path).ok()?)
}

fn parse_wave(text: &str) -> Option<WaveState> {
    let mut numbers = text.split_whitespace().filter_map(|part| part.parse::<f32>().ok().filter(|v| v.is_finite()));
    Some(WaveState {
        front: numbers.next()?.clamp(0.0, 1.0),
        x: numbers.next()?.clamp(0.0, 1.0),
        y: numbers.next()?.clamp(0.0, 1.0),
        alpha: numbers.next()?.clamp(-1.0, 1.0),
    })
}

#[cfg(test)]
mod tests {
    #[test]
    fn wave_parses_clamps_and_rejects_short_input() {
        let wave = super::parse_wave("0.5 2 0.25 -3").unwrap();
        assert_eq!((wave.front, wave.x, wave.y, wave.alpha), (0.5, 1.0, 0.25, -1.0));
        assert!(super::parse_wave("0.5 0.5 NaN").is_none());
    }
}
