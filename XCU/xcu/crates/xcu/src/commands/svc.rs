//! `xcu svc` + the background Runtime Service loop.
//!
//! The service is the same xcu binary running with the hidden `--service`
//! argument (dispatched in main.rs). It polls ~/.xcu/alarms.json, fires due
//! alarms into ~/.xcu/notifications.log, and exits when a stop flag appears
//! — giving XCU its optional background layer for alarms/watchers without
//! requiring an installer.

use serde_json::{json, Value};
use std::process::Command;

use super::{CmdOutcome, FS_EXIT_CODES};
use crate::parser::ParsedArgs;
use crate::ui::Ctx;
use xcu_core::error::{XcuError, XcuResult};
use xcu_core::registry::{perms, platforms, ArgSpec, OptionSpec};
use xcu_core::locations::LogicalLocation;
use xcu_core::CommandSpec;

// ---------------------------------------------------------------------------
// Specs
// ---------------------------------------------------------------------------

static SVC_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "subcommand",
    description: "start | status | stop | run-once",
    required: true,
    variadic: false,
}];

static SVC_OPTIONS: &[OptionSpec] = &[
    OptionSpec::flag("foreground", Some('f'), "run the service loop in this terminal"),
];

pub static SVC_SPEC: CommandSpec = CommandSpec {
    name: "svc",
    aliases: &["service"],
    description: "Manage the XCU Runtime Service (background alarms).",
    args: SVC_ARGS,
    options: SVC_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::FS_WRITE | perms::PROCESS,
    exit_codes: FS_EXIT_CODES,
    examples: &[
        "xcu svc start",
        "xcu svc status",
        "xcu alarm 1m   # then let the service fire it",
        "xcu svc stop",
    ],
};

// ---------------------------------------------------------------------------
// State paths
// ---------------------------------------------------------------------------

struct SvcPaths {
    dir: std::path::PathBuf,
}

impl SvcPaths {
    fn new(ctx: &Ctx) -> Self {
        let dir = ctx
            .providers
            .env
            .logical(LogicalLocation::Config)
            .map(|p| std::path::PathBuf::from(p.to_host()))
            .unwrap_or_else(|_| std::path::PathBuf::from(".xcu"));
        Self { dir }
    }
    fn pid(&self) -> std::path::PathBuf {
        self.dir.join("service.pid")
    }
    fn stop_flag(&self) -> std::path::PathBuf {
        self.dir.join("service.stop")
    }
    fn notifications(&self) -> std::path::PathBuf {
        self.dir.join("notifications.log")
    }
    fn ensure_dir(&self) {
        let _ = std::fs::create_dir_all(&self.dir);
    }
}

// ---------------------------------------------------------------------------
// Handlers
// ---------------------------------------------------------------------------

pub fn svc(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let sub = a.pos(0).unwrap_or("status").to_string();
    let paths = SvcPaths::new(ctx);

    match sub.as_str() {
        "start" => {
            paths.ensure_dir();
            if paths.pid().exists() {
                println!("Service already running (pid {}).", read_pid(&paths));
                return Ok(CmdOutcome::ok(None));
            }
            let _ = std::fs::remove_file(paths.stop_flag());

            if a.flag("foreground") {
                return service_loop(&paths);
            }

            // Detached spawn via the platform shell so the child survives us.
            let exe = std::env::current_exe()
                .map_err(|e| XcuError::io(format!("cannot locate own executable: {e}")))?;

            #[cfg(windows)]
            {
                Command::new("cmd")
                    .args(["/c", "start", "/b"])
                    .arg(&exe)
                    .arg("--service")
                    .spawn()
                    .map_err(XcuError::from)?;
                wait_for_pid(&paths)
            }

            #[cfg(not(windows))]
            {
                use std::os::unix::process::CommandExt;
                Command::new(&exe)
                    .arg("--service")
                    .stdin(std::process::Stdio::null())
                    .stdout(std::process::Stdio::null())
                    .stderr(std::process::Stdio::null())
                    .process_group(0)
                    .spawn()
                    .map_err(XcuError::from)?;
                std::thread::sleep(std::time::Duration::from_millis(300));
                wait_for_pid(&paths)
            }
        }
        "status" => {
            if paths.pid().exists() {
                println!("Running (pid {}).", read_pid(&paths));
            } else {
                println!("Not running.");
            }
            Ok(CmdOutcome::ok(Some(json!({
                "running": paths.pid().exists() }))))
        }
        "stop" => {
            if !paths.pid().exists() {
                println!("Not running.");
                return Ok(CmdOutcome::ok(None));
            }
            std::fs::write(paths.stop_flag(), b"stop").map_err(XcuError::from)?;
            println!("Stop requested - the service will exit within ~2s.");
            Ok(CmdOutcome::ok(None))
        }
        "run-once" => {
            // One scan cycle, foreground: handy for tests and cron.
            let fired = fire_due_alarms(&paths)?;
            println!("Fired {} alarm(s).", fired);
            Ok(CmdOutcome::ok(Some(json!({ "fired": fired }))))
        }
        other => Err(XcuError::invalid(format!(
            "unknown svc subcommand '{}' (start|status|stop|run-once)",
            other
        ))),
    }
}

fn read_pid(paths: &SvcPaths) -> String {
    std::fs::read_to_string(paths.pid()).unwrap_or_else(|_| "?".into()).trim().to_string()
}

fn wait_for_pid(paths: &SvcPaths) -> XcuResult<CmdOutcome> {
    for _ in 0..20 {
        if paths.pid().exists() {
            println!("Service started (pid {}).", read_pid(paths));
            return Ok(CmdOutcome::ok(None));
        }
        std::thread::sleep(std::time::Duration::from_millis(150));
    }
    Err(XcuError::new(
        xcu_core::error::XcuErrorCode::GeneralError,
        "service did not report startup",
    ))
}

// ---------------------------------------------------------------------------
// Service loop (runs as `xcu --service`)
// ---------------------------------------------------------------------------

pub fn service_loop(paths: &SvcPaths) -> XcuResult<CmdOutcome> {
    paths.ensure_dir();
    let pid = std::process::id();
    std::fs::write(paths.pid(), pid.to_string()).map_err(XcuError::from)?;

    // Detached on Windows via `start` has no stdout; keep quiet here.
    loop {
        if paths.stop_flag().exists() {
            break;
        }
        let _ = fire_due_alarms(paths);
        std::thread::sleep(std::time::Duration::from_secs(2));
    }

    let _ = std::fs::remove_file(paths.pid());
    let _ = std::fs::remove_file(paths.stop_flag());
    Ok(CmdOutcome::ok(None))
}

/// Scan alarms.json; append due ones to notifications.log and remove them.
pub fn fire_due_alarms(paths: &SvcPaths) -> XcuResult<usize> {
    let alarms_file = paths.dir.join("alarms.json");
    let raw = match std::fs::read_to_string(&alarms_file) {
        Ok(r) => r,
        Err(_) => return Ok(0),
    };
    let mut list: Vec<Value> = match serde_json::from_str(&raw) {
        Ok(Value::Array(v)) => v,
        _ => return Ok(0),
    };
    if list.is_empty() {
        return Ok(0);
    }

    let now_secs = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs() as i64;

    let mut fired: Vec<Value> = Vec::new();
    list.retain(|it| match it["due_at"].as_i64() {
        // Malformed entries are dropped rather than looping forever.
        None => false,
        // Due: collect for notification and remove.
        Some(t) if t <= now_secs => {
            fired.push(it.clone());
            false
        }
        // Future: keep waiting.
        Some(_) => true,
    });

    if !fired.is_empty() {
        use std::io::Write;
        let mut log = std::fs::OpenOptions::new()
            .create(true)
            .append(true)
            .open(paths.notifications())
            .map_err(XcuError::from)?;
        for it in &fired {
            let _ = writeln!(
                log,
                "[{}] ALARM {} {}",
                chrono_stamp(),
                it["id"].as_str().unwrap_or("?"),
                it["label"].as_str().unwrap_or("")
            );
        }
        std::fs::write(&alarms_file, serde_json::to_string_pretty(&json!(list)).unwrap())
            .map_err(XcuError::from)?;
    }
    Ok(fired.len())
}

/// Recompute remaining seconds for one stored alarm spec ("HH:MM" or "45m").
fn alarm_due_in_secs(spec: &str) -> Option<i64> {
    if let Some((h, m)) = spec.split_once(':').and_then(|(a, b)| {
        Some((a.trim().parse::<u32>().ok()?, b.trim().parse::<u32>().ok()?))
    }) {
        if h > 23 || m > 59 {
            return None;
        }
        // Reuse time.rs civil math through its public handler helpers is not
        // possible (private); duplicate the tiny piece needed.
        let secs = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap_or_default()
            .as_secs() as i64;
        let days = secs.div_euclid(86400);
        let rem = secs.rem_euclid(86400);
        let now_local_secs = days * 86400 + rem; // UTC-based; TZ offset applied below
        let off: i64 = std::env::var("XCU_TZ_OFFSET").ok().and_then(|v| v.parse().ok()).unwrap_or(0);
        let now = now_local_secs + off * 60;
        let today_midnight = now - now.rem_euclid(86400);
        let target = today_midnight + (h as i64) * 3600 + (m as i64) * 60;
        Some(if target > now { target - now } else { target + 86400 - now })
    } else {
        // Duration-style: store original seconds by re-parsing.
        let mut total = 0i64;
        let mut num = String::new();
        for c in spec.chars() {
            if c.is_ascii_digit() {
                num.push(c);
                continue;
            }
            let n: i64 = num.parse().ok()?;
            num.clear();
            total += match c {
                'h' => n * 3600,
                'm' => n * 60,
                's' => n,
                _ => return None,
            };
        }
        if !num.is_empty() {
            total += num.parse::<i64>().ok()?;
        }
        Some(total)
    }
}

fn chrono_stamp() -> String {
    let secs = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs();
    format!("{:02}:{:02}:{:02}", (secs / 3600) % 24, (secs / 60) % 60, secs % 60)
}

// ---------------------------------------------------------------------------
// Public entry used by main.rs for the hidden `--service` mode
// ---------------------------------------------------------------------------

pub struct SvcPathsPublic {
    pub(crate) dir: std::path::PathBuf,
}

impl SvcPathsPublic {
    pub fn from_default() -> Self {
        let dir = std::env::var("XCU_CONFIG")
            .map(std::path::PathBuf::from)
            .unwrap_or_else(|_| {
                let home = std::env::var("HOME")
                    .or_else(|_| std::env::var("USERPROFILE"))
                    .unwrap_or_else(|_| ".".into());
                std::path::PathBuf::from(home).join(".xcu")
            });
        Self { dir }
    }
}

/// Runs the blocking service loop; returns the process exit code.
pub fn run_service_public(paths: &SvcPathsPublic) -> i32 {
    let internal = SvcPaths { dir: paths.dir.clone() };
    match service_loop(&internal) {
        Ok(_) => 0,
        Err(_) => 1,
    }
}
