//! Time domain: date / time / year / month / calendar / stopwatch / timer /
//! alarm — implemented natively (civil-from-days math), never shelling out
//! to the host's date tools.
//!
//! Stopwatch state persists in ~/.xcu/stopwatch.json so start/pause/resume
//! survive across separate process invocations:
//!     xcu stopwatch start | pause | resume | reset | status
//!     xcu stopwatch          (interactive loop)

use serde_json::{json, Value};
use std::io::{BufRead, Write};
use std::time::{SystemTime, UNIX_EPOCH};

use super::{CmdOutcome, FS_EXIT_CODES};
use crate::parser::{require_at_least, ParsedArgs};
use crate::ui::Ctx;
use xcu_core::error::{XcuError, XcuResult};
use xcu_core::registry::{perms, platforms, ArgSpec, OptionSpec};
use xcu_core::locations::LogicalLocation;
use xcu_core::{CommandSpec, XPath};

const MONTH_NAMES: [&str; 12] = [
    "January", "February", "March", "April", "May", "June",
    "July", "August", "September", "October", "November", "December",
];
const DAY_NAMES: [&str; 7] = [
    "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday",
];

// ---------------------------------------------------------------------------
// Specs
// ---------------------------------------------------------------------------

macro_rules! simple_spec {
    ($name:expr, $desc:expr) => {
        CommandSpec {
            name: $name,
            aliases: &[],
            description: $desc,
            args: &[],
            options: &[],
            platforms: platforms::DESKTOP,
            permissions: perms::ENV_READ,
            exit_codes: FS_EXIT_CODES,
            examples: &[concat!("xcu ", $name)],
        }
    };
}

pub static TIME_SPEC: CommandSpec = simple_spec!("time", "Show the current local time (HH:MM:SS).");
pub static DATE_SPEC: CommandSpec = simple_spec!("date", "Show the current date in full form.");
pub static YEAR_SPEC: CommandSpec = simple_spec!("year", "Show the current year.");
pub static MONTH_SPEC: CommandSpec = simple_spec!("month", "Show the current month name.");

static CALENDAR_ARGS: &[ArgSpec] = &[
    ArgSpec { name: "year", description: "year to render (default: current)", required: false, variadic: false },
    ArgSpec { name: "month", description: "month number 1-12 (default: current)", required: false, variadic: false },
];
pub static CALENDAR_SPEC: CommandSpec = CommandSpec {
    name: "calendar",
    aliases: &[],
    description: "Render a month calendar (Monday-first).",
    args: CALENDAR_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::ENV_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu calendar", "xcu calendar 2027", "xcu calendar 2026 12"],
};

static TIMER_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "duration",
    description: "countdown like 30s / 10m / 1h30m (default 5m)",
    required: false,
    variadic: false,
}];
static TIMER_OPTIONS: &[OptionSpec] = &[OptionSpec::flag("json", None, "")];
pub static TIMER_SPEC: CommandSpec = CommandSpec {
    name: "timer",
    aliases: &[],
    description: "Countdown timer; Ctrl-C aborts.",
    args: TIMER_ARGS,
    options: &[OptionSpec::value("label", None, "TEXT", None, "message shown while waiting")],
    platforms: platforms::DESKTOP,
    permissions: perms::ENV_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu timer 10m", "xcu timer 45s --label \"tea\""],
};

static STOPWATCH_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "control",
    description: "start | pause | resume | reset | status (default: interactive)",
    required: false,
    variadic: false,
}];
pub static STOPWATCH_SPEC: CommandSpec = CommandSpec {
    name: "stopwatch",
    aliases: &[],
    description: "Persistent stopwatch with cross-invocation state.",
    args: STOPWATCH_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::FS_WRITE | perms::ENV_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu stopwatch start", "xcu stopwatch status", "xcu stopwatch pause"],
};

static ALARM_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "spec",
    description: "HH:MM | duration like 30m | list | cancel <id> | wait",
    required: true,
    variadic: true,
}];
pub static ALARM_SPEC: CommandSpec = CommandSpec {
    name: "alarm",
    aliases: &[],
    description: "Manage alarms persisted in ~/.xcu/alarms.json (`wait` blocks until due).",
    args: ALARM_ARGS,
    options: &[OptionSpec::value("label", None, "TEXT", None, "alarm label")],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::FS_WRITE | perms::ENV_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu alarm 07:00 --label wake", "xcu alarm 30m", "xcu alarm list", "xcu alarm wait"],
};

// ---------------------------------------------------------------------------
// Civil calendar math (Howard Hinnant's algorithms)
// ---------------------------------------------------------------------------

fn days_from_civil(y: i64, m: u32, d: u32) -> i64 {
    let y = if m <= 2 { y - 1 } else { y };
    let era = if y >= 0 { y } else { y - 399 } / 400;
    let yoe = y - era * 400;
    let mp = ((m + 9) % 12) as i64;
    let doy = (153 * mp + 2) / 5 + d as i64 - 1;
    let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    era * 146097 + doe - 719468
}

fn civil_from_days(z: i64) -> (i64, u32, u32) {
    let z = z + 719468;
    let era = if z >= 0 { z } else { z - 146096 } / 146097;
    let doe = z - era * 146097;
    let yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
    let y = yoe + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = (doy - (153 * mp + 2) / 5 + 1) as u32;
    let m = if mp < 10 { mp + 3 } else { mp - 9 } as u32;
    (if m <= 2 { y + 1 } else { y }, m, d)
}

struct DateTime {
    year: i64,
    month: u32,
    day: u32,
    hour: u32,
    min: u32,
    sec: u32,
}

/// Local time via libc-free trick: UTC epoch + TZ offset from the OS.
/// On Windows we read the registry-independent offset through `tzlocal`
/// fallback of system commands is NOT used — instead use the C runtime's
/// localtime via std? Not available; so compute using TZ env when set,
/// otherwise treat as UTC-offset from platform helper `wtime`.
fn now_local() -> DateTime {
    let secs = SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_secs() as i64;
    let ((y, m, d), rem) = split_epoch(secs);
    let mut dt = DateTime {
        year: y,
        month: m,
        day: d,
        hour: (rem / 3600) as u32 % 24,
        min: (rem / 60) as u32 % 60,
        sec: (rem % 60) as u32,
    };
    // Timezone resolution (dependency-free): XCU_TZ_OFFSET env holds minutes
    // east of UTC; unset means UTC. A full tz database belongs to the future
    // Runtime Service.
    apply_tz(&mut dt, secs);
    dt
}

fn split_epoch(secs: i64) -> ((i64, u32, u32), i64) {
    let days = secs.div_euclid(86400);
    let rem = secs.rem_euclid(86400);
    (civil_from_days(days), rem)
}

/// Apply a timezone offset in minutes east of UTC. Resolution order:
/// XCU_TZ_OFFSET env (minutes), else 0 (UTC). Keeps this module dependency-
/// free; a full tz database is future work for the Runtime Service.
fn apply_tz(dt: &mut DateTime, utc_secs: i64) {
    let off_min: i64 = std::env::var("XCU_TZ_OFFSET")
        .ok()
        .and_then(|v| v.parse().ok())
        .unwrap_or(0);
    if off_min == 0 {
        return;
    }
    let shifted = utc_secs + off_min * 60;
    let (ymd, rem) = split_epoch(shifted);
    dt.year = ymd.0;
    dt.month = ymd.1;
    dt.day = ymd.2;
    dt.hour = (rem / 3600) as u32 % 24;
    dt.min = (rem / 60) as u32 % 60;
    dt.sec = (rem % 60) as u32;
}

fn weekday_index(y: i64, m: u32, d: u32) -> usize {
    // Monday = 0 .. Sunday = 6 (days_from_civil epoch: 1970-01-01 = Thu=3)
    let z = days_from_civil(y, m, d);
    ((z.rem_euclid(7) as usize) + 3) % 7
}

// ---------------------------------------------------------------------------
// Handlers
// ---------------------------------------------------------------------------

pub fn time_cmd(_ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let t = now_local();
    println!("{:02}:{:02}:{:02}", t.hour, t.min, t.sec);
    Ok(CmdOutcome::ok(Some(json!({
        "h": t.hour, "m": t.min, "s": t.sec }))))
}

pub fn date_cmd(_ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let t = now_local();
    let wd = DAY_NAMES[weekday_index(t.year, t.month, t.day)];
    println!("{}, {} {}, {}", wd, MONTH_NAMES[(t.month - 1) as usize], t.day, t.year);
    Ok(CmdOutcome::ok(Some(json!({ "date": format!("{}-{:02}-{:02}", t.year, t.month, t.day) }))))
}

pub fn year_cmd(_ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let t = now_local();
    println!("{}", t.year);
    Ok(CmdOutcome::ok(Some(json!({ "year": t.year }))))
}

pub fn month_cmd(_ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let t = now_local();
    println!("{}", MONTH_NAMES[(t.month - 1) as usize]);
    Ok(CmdOutcome::ok(Some(json!({ "month": t.month }))))
}

pub fn calendar(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let t = now_local();
    let year: i64 = match a.pos(0) {
        Some(v) => v.parse().map_err(|_| XcuError::invalid("year must be a number"))?,
        None => t.year,
    };
    let month: u32 = match a.pos(1) {
        Some(v) => v.parse::<u32>().ok().filter(|m| (1..=12).contains(m))
            .ok_or_else(|| XcuError::invalid("month must be 1-12"))?,
        None => if a.pos_count() == 0 { t.month } else {
            return Err(XcuError::invalid("month must be 1-12"));
        },
    };

    let title = format!("{} {}", MONTH_NAMES[(month - 1) as usize], year);
    println!("{:^27}", title);
    println!("Mon Tue Wed Thu Fri Sat Sun");

    let first_wd = weekday_index(year, month, day_of_first(year, month));
    let days_in_month = month_len(year, month);

    let mut line = String::new();
    for _ in 0..first_wd {
        line.push_str("    ");
    }
    for d in 1..=days_in_month {
        line.push_str(&format!("{:>3} ", d));
        if (first_wd + d as usize) % 7 == 0 {
            println!("{}", line.trim_end());
            line.clear();
        }
    }
    if !line.is_empty() {
        println!("{}", line.trim_end());
    }

    Ok(CmdOutcome::ok(Some(json!({
        "year": year, "month": month, "days": days_in_month }))))
}

fn is_leap(y: i64) -> bool {
    (y % 4 == 0 && y % 100 != 0) || y % 400 == 0
}
fn month_len(y: i64, m: u32) -> u32 {
    match m {
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        4 | 6 | 9 | 11 => 30,
        2 => if is_leap(y) { 29 } else { 28 },
        _ => 0,
    }
}
fn day_of_first(_y: i64, _m: u32) -> u32 {
    1
}

// ---------------------------------------------------------------------------
// Stopwatch
// ---------------------------------------------------------------------------

#[derive(Default)]
struct SwState {
    running: bool,
    accumulated_ms: u128,   // elapsed before last pause
    started_at_ms: u128,    // wall clock when running began
}

fn config_dir(ctx: &Ctx) -> std::path::PathBuf {
    let host = ctx
        .providers
        .env
        .logical(LogicalLocation::Config)
        .map(|p| p.to_host())
        .unwrap_or_else(|_| ".xcu".to_string());
    std::path::PathBuf::from(host)
}

fn sw_path(ctx: &Ctx) -> std::path::PathBuf {
    let mut p = config_dir(ctx);
    p.push("stopwatch.json");
    p
}

fn sw_load(ctx: &Ctx) -> SwState {
    let raw = std::fs::read_to_string(sw_path(ctx)).unwrap_or_default();
    let v: Value = serde_json::from_str(&raw).unwrap_or(Value::Null);
    SwState {
        running: v["running"].as_bool().unwrap_or(false),
        accumulated_ms: v["accumulated_ms"].as_u64().unwrap_or(0) as u128,
        started_at_ms: v["started_at_ms"].as_u64().unwrap_or(0) as u128,
    }
}

fn sw_save(ctx: &Ctx, s: &SwState) {
    let p = sw_path(ctx);
    if let Some(dir) = p.parent() {
        let _ = std::fs::create_dir_all(dir);
    }
    let body = json!({
        "running": s.running,
        "accumulated_ms": s.accumulated_ms as u64,
        "started_at_ms": s.started_at_ms as u64,
    });
    let _ = std::fs::write(p, serde_json::to_string(&body).unwrap());
}

fn now_ms() -> u128 {
    SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_millis()
}

fn fmt_hms(ms: u128) -> String {
    let total_s = ms / 1000;
    format!("{:02}:{:02}:{:02}.{:03}",
            total_s / 3600, (total_s / 60) % 60, total_s % 60, ms % 1000)
}

fn sw_elapsed(s: &SwState) -> u128 {
    if s.running {
        s.accumulated_ms + (now_ms().saturating_sub(s.started_at_ms))
    } else {
        s.accumulated_ms
    }
}

pub fn stopwatch(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let mut st = sw_load(ctx);
    let ctrl = a.pos(0).unwrap_or("interactive").to_string();

    match ctrl.as_str() {
        "start" => {
            st = SwState { running: true, accumulated_ms: 0, started_at_ms: now_ms() };
            sw_save(ctx, &st);
            println!("Stopwatch started.");
        }
        "pause" => {
            if st.running {
                st.accumulated_ms += now_ms().saturating_sub(st.started_at_ms);
                st.running = false;
                sw_save(ctx, &st);
            }
            println!("Paused at {}", fmt_hms(sw_elapsed(&st)));
        }
        "resume" => {
            if !st.running {
                st.started_at_ms = now_ms();
                st.running = true;
                sw_save(ctx, &st);
                println!("Resumed.");
            } else {
                println!("Already running.");
            }
        }
        "reset" => {
            st = SwState::default();
            sw_save(ctx, &st);
            println!("Reset to 00:00:00.000");
        }
        "status" => println!("{}", fmt_hms(sw_elapsed(&st))),
        _ => interactive_stopwatch(ctx)?,
    }
    Ok(CmdOutcome::ok(Some(json!({
        "elapsed": fmt_hms(sw_elapsed(&st)), "running": st.running }))))
}

fn interactive_stopwatch(ctx: &Ctx) -> XcuResult<()> {
    println!("Interactive stopwatch: Enter toggles pause/resume, 'r'+Enter resets, Ctrl-C quits.");
    loop {
        let st = sw_load(ctx);
        print!("\r{}", fmt_hms(sw_elapsed(&st)));
        std::io::stdout().flush().ok();
        std::thread::sleep(std::time::Duration::from_millis(50));

        // Non-blocking-ish input check: poll stdin only every ~500ms using
        // a short timeout thread is overkill here; instead read available
        // bytes on Windows console is not exposed in std. Keep it simple:
        // watch for piped stdin lines; TTY users use subcommands instead.
        use std::io::IsTerminal;
        if !std::io::stdin().is_terminal() {
            let mut buf = Vec::new();
            if std::io::stdin().lock().read_until(b'\n', &mut buf).unwrap_or(0) > 0 {
                let cmd = String::from_utf8_lossy(&buf).trim().to_string();
                handle_interactive(ctx, &cmd)?;
            }
        }
    }
}

fn handle_interactive(ctx: &Ctx, cmd: &str) -> XcuResult<()> {
    let mut st = sw_load(ctx);
    match cmd {
        "" | "pause" => {
            if st.running {
                st.accumulated_ms += now_ms().saturating_sub(st.started_at_ms);
                st.running = false;
            } else {
                st.started_at_ms = now_ms();
                st.running = true;
            }
        }
        "r" | "reset" => st = SwState::default(),
        _ => {}
    }
    sw_save(ctx, &st);
    Ok(())
}

// ---------------------------------------------------------------------------
// Timer
// ---------------------------------------------------------------------------

fn parse_duration(text: &str) -> Option<std::time::Duration> {
    let mut total = 0u64;
    let mut num = String::new();
    let mut found = false;
    for ch in text.trim().to_ascii_lowercase().chars() {
        if ch.is_ascii_digit() {
            num.push(ch);
            continue;
        }
        let n: u64 = if num.is_empty() { return None } else { num.parse().ok()? };
        num.clear();
        match ch {
            'h' => { total += n * 3600; found = true; }
            'm' => { total += n * 60; found = true; }
            's' => { total += n; found = true; }
            _ => return None,
        }
    }
    // Trailing digits without a unit are treated as seconds ("90" -> 90s).
    if !num.is_empty() {
        total += num.parse::<u64>().ok()?;
        found = true;
    }
    if !found { return None; }
    Some(std::time::Duration::from_secs(total))
}

pub fn timer(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&TIMER_SPEC, a, 0)?;
    let spec = a.pos(0).unwrap_or("5m");
    let dur = parse_duration(spec)
        .ok_or_else(|| XcuError::invalid(format!("cannot parse duration '{}' (try 90s / 10m / 1h30m)", spec)))?;
    let label = a.value("label").unwrap_or("");
    let total = dur.as_secs();

    println!("Timer {}{} - Ctrl-C to cancel.", spec,
             if label.is_empty() { String::new() } else { format!(" ({label})") });
    let mut left = total;
    while left > 0 {
        print!("\r{:02}:{:02} ", left / 60, left % 60);
        std::io::stdout().flush().ok();
        std::thread::sleep(std::time::Duration::from_secs(1));
        left -= 1;
    }
    println!("\r00:00 DONE{}", if label.is_empty() { String::new() } else { format!(" - {label}") });
    // Terminal bell works on both Windows consoles and Unix terminals.
    println!("\x07");
    Ok(CmdOutcome::ok(None))
}

// ---------------------------------------------------------------------------
// Alarm
// ---------------------------------------------------------------------------

fn alarms_path(ctx: &Ctx) -> std::path::PathBuf {
    let mut p = config_dir(ctx);
    p.push("alarms.json");
    p
}

fn alarms_load(ctx: &Ctx) -> Value {
    serde_json::from_str(
        &std::fs::read_to_string(alarms_path(ctx)).unwrap_or_default(),
    )
    .unwrap_or_else(|_| json!([]))
}

fn alarms_save(ctx: &Ctx, v: &Value) {
    let p = alarms_path(ctx);
    if let Some(dir) = p.parent() {
        let _ = std::fs::create_dir_all(dir);
    }
    let _ = std::fs::write(p, serde_json::to_string_pretty(v).unwrap());
}

fn seconds_until(hh: u32, mm: u32) -> i64 {
    let now = now_local();
    let today = days_from_civil(now.year, now.month, now.day);
    let target_today = today * 86400 + (hh as i64) * 3600 + (mm as i64) * 60;
    let now_secs = today * 86400 + (now.hour as i64) * 3600 + (now.min as i64) * 60 + now.sec as i64;
    if target_today > now_secs { target_today - now_secs } else { target_today + 86400 - now_secs }
}

pub fn alarm(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&ALARM_SPEC, a, 1)?;
    let sub = a.pos(0).expect("spec").to_string();

    match sub.as_str() {
        "list" => {
            let list = alarms_load(ctx);
            if list.as_array().map(|v| v.is_empty()).unwrap_or(true) {
                println!("No alarms set.");
                return Ok(CmdOutcome::ok(Some(list)));
            }
            println!("{:<4} {:<6} {:<10} LABEL", "ID", "DUE-IN", "SPEC");
            for item in list.as_array().unwrap() {
                let remaining = alarm_remaining(item);
                println!("{:<4} {:<6} {:<10} {}",
                         item["id"].as_str().unwrap_or("?"),
                         if remaining <= 0 { "due!".into() } else { format_duration(remaining) },
                         item["spec"].as_str().unwrap_or(""),
                         item["label"].as_str().unwrap_or(""));
            }
            Ok(CmdOutcome::ok(Some(list)))
        }
        "cancel" => {
            let id = a.pos(1).ok_or_else(|| XcuError::invalid("usage: xcu alarm cancel <id>"))?;
            let mut list = alarms_load(ctx).as_array().cloned().unwrap_or_default();
            let before = list.len();
            list.retain(|it| it["id"].as_str() != Some(id));
            if list.len() == before {
                return Err(XcuError::not_found(format!("alarm id '{}'", id)));
            }
            alarms_save(ctx, &json!(list));
            println!("Cancelled alarm {}.", id);
            Ok(CmdOutcome::ok(Some(json!(list))))
        }
        "wait" => {
            let list = alarms_load(ctx);
            let soonest = list.as_array().and_then(|arr| {
                arr.iter().map(alarm_remaining).min()
            }).ok_or_else(|| XcuError::not_found("no alarms set"))?;
            if soonest == i64::MAX || soonest < 0 && !list.as_array().unwrap().iter().any(|it| alarm_remaining(it) == soonest) {
                return Err(XcuError::invalid("no valid alarm timing data"));
            }
            let wait = soonest.max(0) as u64;
            println!("Waiting {} for next alarm...", format_duration(wait as i64));
            std::thread::sleep(std::time::Duration::from_secs(wait));
            println!("\x07ALARM!");
            Ok(CmdOutcome::ok(None))
        }
        spec => {
            let label = a.value("label").unwrap_or("").to_string();
            let now_secs = SystemTime::now().duration_since(UNIX_EPOCH)
                .unwrap_or_default().as_secs() as i64;
            let (id, due_at) = if let Some((hh, mm)) = spec.split_once(':').and_then(|(h, m)| {
                Some((h.trim().parse::<u32>().ok()?, m.trim().parse::<u32>().ok()?))
            }) {
                if hh > 23 || mm > 59 {
                    return Err(XcuError::invalid("time must be HH:MM (24h)"));
                }
                let rel = seconds_until(hh, mm);
                (format!("{:02}{:02}", hh, mm), now_secs + rel)
            } else {
                let d = parse_duration(spec)
                    .ok_or_else(|| XcuError::invalid("alarm must be HH:MM or a duration (30m, 2h15m)"))?;
                // Duration-style IDs get a unique suffix so identical specs
                // don't collide on cancel.
                (format!("t{}#{}", spec, now_secs % 100000), now_secs + d.as_secs() as i64)
            };

            let mut list = alarms_load(ctx).as_array().cloned().unwrap_or_default();
            list.push(json!({ "id": id, "spec": spec, "label": label, "due_at": due_at }));
            alarms_save(ctx, &json!(list));
            println!("Alarm {} set - fires in {}.", id,
                     format_duration((due_at - now_secs).max(0)));
            Ok(CmdOutcome::ok(Some(json!(list))))
        }
    }
}

/// Remaining seconds for one stored alarm (absolute due_at epoch).
pub fn alarm_remaining(it: &Value) -> i64 {
    let now = SystemTime::now().duration_since(UNIX_EPOCH)
        .unwrap_or_default().as_secs() as i64;
    it["due_at"].as_i64().unwrap_or(i64::MAX) - now
}

fn format_duration(secs: i64) -> String {
    let h = secs / 3600;
    let m = (secs % 3600) / 60;
    let s = secs % 60;
    if h > 0 { format!("{}h{:02}m", h, m) }
    else if m > 0 { format!("{}m{:02}s", m, s) }
    else { format!("{}s", s) }
}
