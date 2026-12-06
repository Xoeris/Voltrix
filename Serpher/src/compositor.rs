use std::io::Write;
use std::os::unix::net::UnixStream;
use std::path::PathBuf;
use std::time::Duration;

/// Discovers the active Voltrix compositor control socket.
pub fn find_compositor_socket() -> Option<PathBuf> {
    if let Ok(sock) = std::env::var("VOLTRIX_COMPOSITOR_CONTROL_SOCK") {
        let p = PathBuf::from(sock);
        if p.exists() {
            return Some(p);
        }
    }
    let runtime = std::env::var("XDG_RUNTIME_DIR").unwrap_or_else(|_| "/run/user/1000".into());
    let mut best: Option<(std::time::SystemTime, PathBuf)> = None;
    if let Ok(entries) = std::fs::read_dir(&runtime) {
        for entry in entries.flatten() {
            let name = entry.file_name().to_string_lossy().to_string();
            if name.starts_with("voltrix-compositor-") && name.ends_with(".sock") {
                let mtime = entry
                    .metadata()
                    .and_then(|m| m.modified())
                    .unwrap_or(std::time::SystemTime::UNIX_EPOCH);
                if best.as_ref().is_none_or(|(t, _)| mtime > *t) {
                    best = Some((mtime, entry.path()));
                }
            }
        }
    }
    best.map(|(_, p)| p)
}

/// Sends a single fire-and-forget control command line to voltrix-compositor.
pub fn send_command(cmd: &str) {
    let Some(sock) = find_compositor_socket() else {
        return;
    };
    if let Ok(mut stream) = UnixStream::connect(&sock) {
        let _ = stream.set_write_timeout(Some(Duration::from_millis(50)));
        let _ = writeln!(stream, "{cmd}");
    }
}

/// Returns the shared frame path written by voltrix-compositor when serpher capture is active.
pub fn serpher_frame_path() -> PathBuf {
    let runtime = std::env::var("XDG_RUNTIME_DIR").unwrap_or_else(|_| "/run/user/1000".into());
    PathBuf::from(runtime).join("voltrix-serpher-frame.rgba")
}

/// Reads the latest RGBA frame from the compositor's shared frame file if present.
/// Format: 8-byte header (u32 LE width, u32 LE height) followed by width*height*4 RGBA bytes.
pub fn read_latest_frame() -> Option<(u32, u32, Vec<u8>)> {
    let path = serpher_frame_path();
    let bytes = std::fs::read(&path).ok()?;
    if bytes.len() < 8 {
        return None;
    }
    let w = u32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]);
    let h = u32::from_le_bytes([bytes[4], bytes[5], bytes[6], bytes[7]]);
    let need = (w as usize).checked_mul(h as usize)?.checked_mul(4)?;
    if w == 0 || h == 0 || bytes.len() < 8 + need {
        return None;
    }
    Some((w, h, bytes[8..8 + need].to_vec()))
}
