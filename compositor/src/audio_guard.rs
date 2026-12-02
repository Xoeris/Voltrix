//! Keeps audio usable across VT and session handoffs.
//!
//! logind removes the user's ACL on `/dev/snd/*` while another session (greeter, recovery console, text login) owns the
//! seat and restores it when this session becomes active again. PipeWire and WirePlumber keep running through that
//! window, fail to open the cards ("Permission denied") and then publish them as Off or Pro Audio, so playback stays
//! dead after access returns. The compositor holds the seat, so it sees the handoff directly: on `PauseSession` it
//! starts watching, and once access is back and has stayed good it restarts the audio stack and repairs card
//! profiles. The same recovery runs once at compositor start, which covers `vlt restart`, stop/start and boot.

use std::{
    ffi::CString,
    fs,
    os::unix::ffi::OsStrExt,
    process::{Command, Stdio},
    sync::atomic::{AtomicBool, Ordering},
    thread,
    time::{Duration, Instant},
};

use tracing::{info, warn};

static WATCHING: AtomicBool = AtomicBool::new(false);
static SESSION_ACTIVE: AtomicBool = AtomicBool::new(true);

const POLL: Duration = Duration::from_millis(250);
const STABLE_FOR: Duration = Duration::from_secs(2);

/// True when every ALSA control device exists and is readable and writable by this user.
fn sound_access_ok() -> bool {
    let Ok(entries) = fs::read_dir("/dev/snd") else { return false };
    let mut found = false;
    for entry in entries.flatten() {
        if !entry.file_name().as_bytes().starts_with(b"controlC") {
            continue;
        }
        found = true;
        let Ok(path) = CString::new(entry.path().as_os_str().as_bytes()) else { return false };
        // SAFETY: `path` is a valid NUL-terminated string that outlives the call.
        if unsafe { libc::access(path.as_ptr(), libc::R_OK | libc::W_OK) } != 0 {
            return false;
        }
    }
    found
}

/// Waits until access has been good continuously for `STABLE_FOR`. False if `timeout` runs out first.
fn wait_for_stable_access(timeout: Duration) -> bool {
    let deadline = Instant::now() + timeout;
    let mut good_since: Option<Instant> = None;
    while Instant::now() < deadline {
        if sound_access_ok() {
            let since = *good_since.get_or_insert_with(Instant::now);
            if since.elapsed() >= STABLE_FOR {
                return true;
            }
        } else {
            good_since = None;
        }
        thread::sleep(POLL);
    }
    false
}

fn user_command(program: &str) -> Command {
    // SAFETY: getuid has no preconditions.
    let uid = unsafe { libc::getuid() };
    let runtime = std::env::var("XDG_RUNTIME_DIR").unwrap_or_else(|_| format!("/run/user/{uid}"));
    let mut command = Command::new(program);
    command
        .env("XDG_RUNTIME_DIR", &runtime)
        .env("DBUS_SESSION_BUS_ADDRESS", std::env::var("DBUS_SESSION_BUS_ADDRESS").unwrap_or_else(|_| format!("unix:path={runtime}/bus")))
        .env("LC_ALL", "C")
        .stdin(Stdio::null());
    command
}

fn restart_audio_stack() {
    info!("audio: sound devices accessible again; restarting PipeWire and WirePlumber");
    let status = user_command("systemctl")
        .args(["--user", "restart", "pipewire.service", "pipewire-pulse.service", "wireplumber.service"])
        .status();
    if !matches!(status, Ok(s) if s.success()) {
        warn!("audio: could not restart the user audio services: {status:?}");
    }
}

struct Profile {
    name: String,
    sinks: u32,
    sources: u32,
    priority: i64,
}

struct Card {
    name: String,
    active: String,
    profiles: Vec<Profile>,
}

/// Parses `pactl list cards` (C locale) without a JSON dependency.
fn read_cards() -> Vec<Card> {
    let Ok(output) = user_command("pactl").args(["list", "cards"]).stderr(Stdio::null()).output() else { return Vec::new() };
    let text = String::from_utf8_lossy(&output.stdout);
    let mut cards: Vec<Card> = Vec::new();
    let mut in_profiles = false;
    for line in text.lines() {
        if line.starts_with("Card #") {
            cards.push(Card { name: String::new(), active: String::new(), profiles: Vec::new() });
            in_profiles = false;
            continue;
        }
        let Some(card) = cards.last_mut() else { continue };
        if let Some(rest) = line.strip_prefix("\tName: ") {
            card.name = rest.trim().to_owned();
        } else if let Some(rest) = line.strip_prefix("\tActive Profile: ") {
            card.active = rest.trim().to_owned();
            in_profiles = false;
        } else if line == "\tProfiles:" {
            in_profiles = true;
        } else if in_profiles && line.starts_with("\t\t") {
            // "\t\toutput:hdmi-stereo: Digital Stereo (HDMI) Output (sinks: 1, sources: 0, priority: 5900, available: yes)"
            let body = line.trim();
            let (Some((name, _)), Some(open)) = (body.split_once(": "), body.rfind('(')) else { continue };
            let meta = body[open + 1..].trim_end_matches(')');
            let field = |key: &str| meta.split(", ").find_map(|part| part.strip_prefix(key)).map(str::trim);
            if field("available: ") != Some("yes") {
                continue;
            }
            card.profiles.push(Profile {
                name: name.to_owned(),
                sinks: field("sinks: ").and_then(|v| v.parse().ok()).unwrap_or(0),
                sources: field("sources: ").and_then(|v| v.parse().ok()).unwrap_or(0),
                priority: field("priority: ").and_then(|v| v.parse().ok()).unwrap_or(0),
            });
        } else if !line.starts_with("\t\t") {
            in_profiles = false;
        }
    }
    cards
}

/// Moves ALSA cards stuck in `off` or `pro-audio` onto a real stereo profile. True when any card was changed.
fn repair_profiles() -> bool {
    let mut changed = false;
    for card in read_cards() {
        if !card.name.starts_with("alsa_card.") || !matches!(card.active.as_str(), "off" | "pro-audio") {
            continue;
        }
        let best = card
            .profiles
            .iter()
            .filter(|p| p.sinks > 0 && !matches!(p.name.as_str(), "off" | "pro-audio"))
            .max_by_key(|p| (p.sources > 0, p.name.contains("analog"), p.name.contains("stereo"), p.priority));
        let Some(best) = best else { continue };
        info!("audio: {} is on '{}'; switching to '{}'", card.name, card.active, best.name);
        let ok = user_command("pactl")
            .args(["set-card-profile", &card.name, &best.name])
            .stderr(Stdio::null())
            .status()
            .is_ok_and(|s| s.success());
        changed |= ok;
    }
    changed
}

/// Retries because cards can show up a moment after WirePlumber starts.
fn repair_profiles_with_retries() {
    for _ in 0..10 {
        if repair_profiles() {
            return;
        }
        thread::sleep(Duration::from_millis(500));
    }
}

fn recover_after_regain() {
    if wait_for_stable_access(Duration::from_secs(60)) {
        restart_audio_stack();
        thread::sleep(Duration::from_millis(2500));
        repair_profiles_with_retries();
    }
}

fn spawn_watch(lost_already: bool) {
    if WATCHING.compare_exchange(false, true, Ordering::SeqCst, Ordering::SeqCst).is_err() {
        return;
    }
    let spawned = thread::Builder::new().name("audio-guard".into()).spawn(move || {
        let mut lost = lost_already || !sound_access_ok();
        let mut grace = 0;
        let started = Instant::now();
        while started.elapsed() < Duration::from_secs(180) {
            thread::sleep(POLL);
            if !sound_access_ok() {
                lost = true;
                grace = 0;
            } else if lost {
                recover_after_regain();
                break;
            } else if SESSION_ACTIVE.load(Ordering::SeqCst) {
                // Back in our session and access never dropped: a short check covers a very brief flap, then stop.
                grace += 1;
                if grace >= 12 {
                    break;
                }
            }
        }
        WATCHING.store(false, Ordering::SeqCst);
    });
    if spawned.is_err() {
        WATCHING.store(false, Ordering::SeqCst);
    }
}

/// libseat `PauseSession`: another session is taking the seat, sound access may be revoked.
pub fn session_paused() {
    SESSION_ACTIVE.store(false, Ordering::SeqCst);
    spawn_watch(false);
}

/// libseat `ActivateSession`: this session owns the seat again.
pub fn session_resumed() {
    SESSION_ACTIVE.store(true, Ordering::SeqCst);
    spawn_watch(false);
}

/// Compositor start: if sound access is missing, wait for it and rebuild the stack; otherwise just repair profiles.
pub fn startup() {
    if !sound_access_ok() {
        spawn_watch(true);
        return;
    }
    let _ = thread::Builder::new().name("audio-guard-start".into()).spawn(|| {
        thread::sleep(Duration::from_secs(3));
        repair_profiles_with_retries();
    });
}
