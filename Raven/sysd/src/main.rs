use std::collections::BTreeMap;
use std::env;
use std::fs::{self, OpenOptions};
use std::io::{BufRead, BufReader, Write};
use std::os::unix::fs::PermissionsExt;
use std::os::unix::net::{UnixListener, UnixStream};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{SystemTime, UNIX_EPOCH};

#[derive(Clone, Debug, PartialEq, Eq)]
struct PackageRecord {
    package: String,
    label: String,
    apk_path: String,
    launcher_activity: String,
    installed_at: u64,
}

#[derive(Clone, Debug, PartialEq, Eq)]
struct TaskRecord {
    task_id: u64,
    package: String,
    activity: String,
    state: String,
}

struct SysdState {
    data_dir: PathBuf,
    packages: BTreeMap<String, PackageRecord>,
    tasks: Vec<TaskRecord>,
    next_task_id: u64,
}

impl SysdState {
    fn load(data_dir: PathBuf) -> std::io::Result<Self> {
        fs::create_dir_all(&data_dir)?;
        let mut state = Self {
            data_dir,
            packages: BTreeMap::new(),
            tasks: Vec::new(),
            next_task_id: 1,
        };
        let db_path = state.db_path();
        if db_path.exists() {
            let content = fs::read_to_string(&db_path)?;
            for line in content.lines() {
                if line.trim().is_empty() || line.starts_with('#') {
                    continue;
                }
                let parts: Vec<&str> = line.split('\t').collect();
                if parts.len() >= 5 {
                    let rec = PackageRecord {
                        package: parts[0].to_string(),
                        label: parts[1].to_string(),
                        apk_path: parts[2].to_string(),
                        launcher_activity: parts[3].to_string(),
                        installed_at: parts[4].parse().unwrap_or(0),
                    };
                    state.packages.insert(rec.package.clone(), rec);
                }
            }
        }
        Ok(state)
    }

    fn db_path(&self) -> PathBuf {
        self.data_dir.join("packages.tsv")
    }

    fn save(&self) -> std::io::Result<()> {
        let tmp = self.data_dir.join("packages.tsv.tmp");
        let mut f = OpenOptions::new()
            .create(true)
            .write(true)
            .truncate(true)
            .open(&tmp)?;
        writeln!(f, "# package\tlabel\tapk_path\tlauncher_activity\tinstalled_at")?;
        for rec in self.packages.values() {
            writeln!(
                f,
                "{}\t{}\t{}\t{}\t{}",
                sanitize(&rec.package),
                sanitize(&rec.label),
                sanitize(&rec.apk_path),
                sanitize(&rec.launcher_activity),
                rec.installed_at
            )?;
        }
        f.sync_all()?;
        fs::rename(tmp, self.db_path())
    }

    fn ensure_app_dirs(&self, package: &str) -> std::io::Result<PathBuf> {
        let app_root = self.data_dir.join("apps").join(package);
        for sub in ["files", "cache", "shared_prefs", "databases"] {
            fs::create_dir_all(app_root.join(sub))?;
        }
        Ok(app_root)
    }
}

fn sanitize(s: &str) -> String {
    s.replace(['\t', '\r', '\n'], " ")
}

fn now_epoch() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

fn handle_command(
    line: &str,
    state: &Arc<Mutex<SysdState>>,
    running: &Arc<AtomicBool>,
) -> Vec<String> {
    let parts: Vec<&str> = line.trim().split('\t').collect();
    if parts.is_empty() || parts[0].is_empty() {
        return vec!["ERR EMPTY_COMMAND".to_string()];
    }

    match parts[0] {
        "PING" => vec!["OK PONG raven-sysd 0.1.0".to_string()],

        "INSTALL" => {
            if parts.len() < 4 {
                return vec!["ERR USAGE INSTALL\\t<package>\\t<apk_path>\\t<label>\\t[launcher]".to_string()];
            }
            let pkg = parts[1].to_string();
            let apk_path = parts[2].to_string();
            let label = parts[3].to_string();
            let launcher = parts.get(4).copied().unwrap_or("").to_string();

            let mut st = state.lock().unwrap();
            if let Err(e) = st.ensure_app_dirs(&pkg) {
                return vec![format!("ERR IO {e}")];
            }
            st.packages.insert(
                pkg.clone(),
                PackageRecord {
                    package: pkg.clone(),
                    label,
                    apk_path,
                    launcher_activity: launcher,
                    installed_at: now_epoch(),
                },
            );
            if let Err(e) = st.save() {
                return vec![format!("ERR SAVE {e}")];
            }
            vec![format!("OK INSTALLED {pkg}")]
        }

        "UNINSTALL" => {
            if parts.len() < 2 {
                return vec!["ERR USAGE UNINSTALL\\t<package>".to_string()];
            }
            let pkg = parts[1];
            let mut st = state.lock().unwrap();
            if st.packages.remove(pkg).is_none() {
                return vec![format!("ERR NOT_FOUND {pkg}")];
            }
            st.tasks.retain(|t| t.package != pkg);
            if let Err(e) = st.save() {
                return vec![format!("ERR SAVE {e}")];
            }
            vec![format!("OK UNINSTALLED {pkg}")]
        }

        "LIST" => {
            let st = state.lock().unwrap();
            let mut out = Vec::with_capacity(st.packages.len() + 2);
            out.push(format!("OK {}", st.packages.len()));
            for rec in st.packages.values() {
                out.push(format!(
                    "{}\t{}\t{}\t{}",
                    rec.package, rec.label, rec.apk_path, rec.launcher_activity
                ));
            }
            out.push("END".to_string());
            out
        }

        "INFO" => {
            if parts.len() < 2 {
                return vec!["ERR USAGE INFO\\t<package>".to_string()];
            }
            let st = state.lock().unwrap();
            match st.packages.get(parts[1]) {
                Some(rec) => vec![format!(
                    "OK {}\t{}\t{}\t{}",
                    rec.package, rec.label, rec.apk_path, rec.launcher_activity
                )],
                None => vec![format!("ERR NOT_FOUND {}", parts[1])],
            }
        }

        "LAUNCH" => {
            if parts.len() < 2 {
                return vec!["ERR USAGE LAUNCH\\t<package>\\t[activity]".to_string()];
            }
            let pkg = parts[1];
            let mut st = state.lock().unwrap();
            let Some(rec) = st.packages.get(pkg).cloned() else {
                return vec![format!("ERR NOT_FOUND {pkg}")];
            };
            let activity = parts
                .get(2)
                .filter(|s| !s.is_empty())
                .map(|s| s.to_string())
                .unwrap_or_else(|| rec.launcher_activity.clone());
            let task_id = st.next_task_id;
            st.next_task_id += 1;
            st.tasks.push(TaskRecord {
                task_id,
                package: pkg.to_string(),
                activity: activity.clone(),
                state: "RUNNING".to_string(),
            });
            vec![format!("OK TASK\t{task_id}\t{pkg}\t{activity}\t{}", rec.apk_path)]
        }

        "TASKS" => {
            let st = state.lock().unwrap();
            let mut out = Vec::with_capacity(st.tasks.len() + 2);
            out.push(format!("OK {}", st.tasks.len()));
            for t in &st.tasks {
                out.push(format!("{}\t{}\t{}\t{}", t.task_id, t.package, t.activity, t.state));
            }
            out.push("END".to_string());
            out
        }

        "STOP" => {
            if parts.len() < 2 {
                return vec!["ERR USAGE STOP\\t<package>".to_string()];
            }
            let pkg = parts[1];
            let mut st = state.lock().unwrap();
            let before = st.tasks.len();
            st.tasks.retain(|t| t.package != pkg);
            let removed = before - st.tasks.len();
            vec![format!("OK STOPPED {pkg} ({removed})")]
        }

        "SHUTDOWN" => {
            running.store(false, Ordering::SeqCst);
            vec!["OK BYE".to_string()]
        }

        other => vec![format!("ERR UNKNOWN_COMMAND {other}")],
    }
}

fn handle_client(stream: UnixStream, state: Arc<Mutex<SysdState>>, running: Arc<AtomicBool>) {
    let Ok(writer_stream) = stream.try_clone() else {
        return;
    };
    let mut reader = BufReader::new(stream);
    let mut writer = writer_stream;
    let mut line = String::new();
    while reader.read_line(&mut line).unwrap_or(0) > 0 {
        let responses = handle_command(&line, &state, &running);
        for resp in responses {
            if writeln!(writer, "{resp}").is_err() {
                return;
            }
        }
        let _ = writer.flush();
        line.clear();
        if !running.load(Ordering::SeqCst) {
            break;
        }
    }
}

fn run_server(socket_path: &Path, data_dir: PathBuf, running: Arc<AtomicBool>) -> std::io::Result<()> {
    if let Some(parent) = socket_path.parent() {
        fs::create_dir_all(parent)?;
    }
    if socket_path.exists() {
        let _ = fs::remove_file(socket_path);
    }

    let listener = UnixListener::bind(socket_path)?;
    fs::set_permissions(socket_path, fs::Permissions::from_mode(0o600))?;

    let state = Arc::new(Mutex::new(SysdState::load(data_dir)?));
    eprintln!("raven-sysd listening on {}", socket_path.display());

    for incoming in listener.incoming() {
        match incoming {
            Ok(stream) => {
                let st = Arc::clone(&state);
                let run = Arc::clone(&running);
                handle_client(stream, st, run);
                if !running.load(Ordering::SeqCst) {
                    break;
                }
            }
            Err(e) => {
                eprintln!("raven-sysd accept error: {e}");
                if !running.load(Ordering::SeqCst) {
                    break;
                }
            }
        }
    }

    let _ = fs::remove_file(socket_path);
    Ok(())
}

fn default_socket_path() -> PathBuf {
    if let Ok(rt) = env::var("XDG_RUNTIME_DIR") {
        return PathBuf::from(rt).join("voltrix").join("raven-sysd.sock");
    }
    PathBuf::from("/tmp").join("raven-sysd.sock")
}

fn default_data_dir() -> PathBuf {
    let home = env::var("HOME").unwrap_or_else(|_| "/tmp".to_string());
    PathBuf::from(home).join(".local/share/voltrix/raven")
}

fn main() {
    let mut socket_path = default_socket_path();
    let mut data_dir = default_data_dir();
    let args: Vec<String> = env::args().collect();
    let mut i = 1;
    while i < args.len() {
        match args[i].as_str() {
            "--socket" if i + 1 < args.len() => {
                socket_path = PathBuf::from(&args[i + 1]);
                i += 2;
            }
            "--data-dir" if i + 1 < args.len() => {
                data_dir = PathBuf::from(&args[i + 1]);
                i += 2;
            }
            "-h" | "--help" => {
                println!("Usage: raven-sysd [--socket <path>] [--data-dir <dir>]");
                return;
            }
            other => {
                eprintln!("Unknown argument: {other}");
                std::process::exit(2);
            }
        }
    }

    let running = Arc::new(AtomicBool::new(true));
    if let Err(e) = run_server(&socket_path, data_dir, running) {
        eprintln!("raven-sysd fatal error: {e}");
        std::process::exit(1);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    fn send_cmd(sock: &Path, cmd: &str, multi: bool) -> Vec<String> {
        let mut stream = UnixStream::connect(sock).expect("connect to raven-sysd");
        writeln!(stream, "{cmd}").unwrap();
        stream.flush().unwrap();
        let mut reader = BufReader::new(stream);
        let mut lines = Vec::new();
        loop {
            let mut l = String::new();
            if reader.read_line(&mut l).unwrap() == 0 {
                break;
            }
            let trimmed = l.trim_end().to_string();
            let done = !multi || trimmed == "END";
            lines.push(trimmed);
            if done {
                break;
            }
        }
        lines
    }

    #[test]
    fn sysd_ipc_install_launch_list_and_shutdown() {
        let tmp = env::temp_dir().join(format!("raven-sysd-test-{}", std::process::id()));
        let _ = fs::remove_dir_all(&tmp);
        fs::create_dir_all(&tmp).unwrap();
        let sock = tmp.join("sysd.sock");
        let data = tmp.join("data");

        let running = Arc::new(AtomicBool::new(true));
        let sock_srv = sock.clone();
        let data_srv = data.clone();
        let run_srv = Arc::clone(&running);
        let handle = thread::spawn(move || {
            run_server(&sock_srv, data_srv, run_srv).unwrap();
        });

        for _ in 0..50 {
            if sock.exists() {
                break;
            }
            thread::sleep(Duration::from_millis(10));
        }
        assert!(sock.exists(), "socket should be bound");

        let ping = send_cmd(&sock, "PING", false);
        assert!(ping[0].starts_with("OK PONG"));

        let inst = send_cmd(
            &sock,
            "INSTALL\tcom.xoeris.raven.helloui\t/tmp/hello-ui.apk\tHello UI\tcom.xoeris.raven.helloui.MainActivity",
            false,
        );
        assert_eq!(inst[0], "OK INSTALLED com.xoeris.raven.helloui");

        let list = send_cmd(&sock, "LIST", true);
        assert_eq!(list[0], "OK 1");
        assert!(list[1].contains("com.xoeris.raven.helloui"));

        let launch = send_cmd(&sock, "LAUNCH\tcom.xoeris.raven.helloui", false);
        assert!(launch[0].starts_with("OK TASK\t1\tcom.xoeris.raven.helloui"));

        let tasks = send_cmd(&sock, "TASKS", true);
        assert_eq!(tasks[0], "OK 1");

        let stop = send_cmd(&sock, "STOP\tcom.xoeris.raven.helloui", false);
        assert_eq!(stop[0], "OK STOPPED com.xoeris.raven.helloui (1)");

        let bye = send_cmd(&sock, "SHUTDOWN", false);
        assert_eq!(bye[0], "OK BYE");

        handle.join().unwrap();
        let _ = fs::remove_dir_all(&tmp);
    }
}
