//! Development layer: project-aware compile/run + runtime resolution.
//!
//! Architecture (XCU Dev spec):
//!   Target Resolver  ->  Project/Runtime Detection Engine  ->  Execution Plan
//!
//! Golden rule: the user never specifies an interpreter/toolchain unless
//! detection fails or an explicit override (`--with`) is given.
//!
//!   xcu compile ./MyWpfApp      -> detects .csproj -> dotnet build
//!   xcu compile ./MyAndroidApp  -> detects gradle  -> gradlew assembleDebug
//!   xcu run script.py hello     -> python script.py hello
//!   xcu runtime list            -> installed toolchain inventory

use serde_json::{json, Value};
use std::process::Command;

use super::{CmdOutcome, FS_EXIT_CODES};
use crate::parser::{require_at_least, ParsedArgs};
use crate::ui::Ctx;
use xcu_core::error::{XcuError, XcuResult};
use xcu_core::registry::{perms, platforms, ArgSpec, OptionSpec};
use xcu_core::{CommandSpec, XPath};

// ---------------------------------------------------------------------------
// Specs
// ---------------------------------------------------------------------------

static COMPILE_OPTIONS: &[OptionSpec] = &[
    OptionSpec::flag("release", Some('r'), "build in release mode (default: debug)"),
    OptionSpec::value("with", None, "RUNTIME", None, "override the detected toolchain"),
    OptionSpec::flag("dry-run", None, "print the execution plan without building"),
];

pub static COMPILE_SPEC: CommandSpec = CommandSpec {
    name: "compile",
    aliases: &[],
    description: "Detect the project type in a directory and invoke its build toolchain.",
    args: &[ArgSpec {
        name: "project",
        description: "project directory (default: current directory)",
        required: false,
        variadic: false,
    }],
    options: COMPILE_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::PROCESS,
    exit_codes: FS_EXIT_CODES,
    examples: &[
        "xcu compile ./MyWpfApp",
        "xcu compile ./MyAndroidApp --release",
        "xcu compile . --dry-run",
    ],
};

static RUN_OPTIONS: &[OptionSpec] = &[
    OptionSpec::value("with", None, "RUNTIME", None, "override the detected runtime (e.g. python3)"),
    OptionSpec::flag("release", None, "forward release profile to project runs"),
    OptionSpec::flag("dry-run", None, "print the execution plan without running"),
];

pub static RUN_SPEC: CommandSpec = CommandSpec {
    name: "run",
    aliases: &[],
    description: "Execute a script or project, resolving its runtime automatically.",
    args: &[ArgSpec {
        name: "target",
        description: "script file or project directory ('--' separates target args)",
        required: true,
        variadic: true,
    }],
    options: RUN_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::PROCESS,
    exit_codes: FS_EXIT_CODES,
    examples: &[
        "xcu run script.py hello world",
        "xcu run app.js -- --port 8080",
        "xcu run ./MyRustApp",
    ],
};

pub static DETECT_SPEC: CommandSpec = CommandSpec {
    name: "detect",
    aliases: &[],
    description: "Identify project type, language, framework and build system of a directory.",
    args: &[ArgSpec {
        name: "project",
        description: "directory to inspect (default: current directory)",
        required: false,
        variadic: false,
    }],
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu detect ./MyWpfApp", "xcu detect --json"],
};

static RUNTIME_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "subcommand",
    description: "'list' shows installed runtimes, 'detect <file>' resolves one target",
    required: false,
    variadic: true,
}];

pub static RUNTIME_SPEC: CommandSpec = CommandSpec {
    name: "runtime",
    aliases: &[],
    description: "Inspect the XCU Runtime Registry (installed toolchains and resolvers).",
    args: RUNTIME_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::ENV_READ | perms::PROCESS,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu runtime list", "xcu runtime detect script.py"],
};

// ---------------------------------------------------------------------------
// test / clean / format / watch — same detection engine, different plans
// ---------------------------------------------------------------------------

static ACTION_OPTIONS: &[OptionSpec] = &[
    OptionSpec::flag("release", Some('r'), "release profile where supported"),
    OptionSpec::value("with", None, "RUNTIME", None, "override the detected toolchain"),
    OptionSpec::flag("dry-run", None, "print the execution plan without running"),
];

macro_rules! action_spec {
    ($name:expr, $desc:expr, $ex:expr) => {
        CommandSpec {
            name: $name,
            aliases: &[],
            description: $desc,
            args: &[ArgSpec {
                name: "project",
                description: "project directory (default: current directory)",
                required: false,
                variadic: false,
            }],
            options: ACTION_OPTIONS,
            platforms: platforms::DESKTOP,
            permissions: perms::FS_READ | perms::FS_WRITE | perms::PROCESS,
            exit_codes: FS_EXIT_CODES,
            examples: $ex,
        }
    };
}

pub static TEST_SPEC: CommandSpec = action_spec!(
    "test",
    "Run the detected project's test suite.",
    &["xcu test ./MyRustApp", "xcu test . --dry-run"]
);
pub static CLEAN_SPEC: CommandSpec = action_spec!(
    "clean",
    "Remove the detected project's build artifacts via its toolchain.",
    &["xcu clean ./MyRustApp", "xcu clean . --dry-run"]
);
pub static FORMAT_SPEC: CommandSpec = action_spec!(
    "format",
    "Format source files with the project's canonical formatter.",
    &["xcu format ./MyRustApp", "xcu format ./MyCsApp"]
);

static WATCH_OPTIONS: &[OptionSpec] = &[
    OptionSpec::value("interval", Some('i'), "SECS", None, "poll interval (default 1.0)"),
    OptionSpec::value("command", None, "CMD", None, "custom command to run on change (shell)"),
    OptionSpec::flag("once", None, "scan once, report changes, and exit"),
];
pub static WATCH_SPEC: CommandSpec = CommandSpec {
    name: "watch",
    aliases: &[],
    description: "Watch a project for file changes and re-run its tests/build (Ctrl-C stops).",
    args: &[ArgSpec {
        name: "project",
        description: "project directory (default: current directory)",
        required: false,
        variadic: false,
    }],
    options: WATCH_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::PROCESS,
    exit_codes: FS_EXIT_CODES,
    examples: &[
        "xcu watch ./MyRustApp",
        "xcu watch . --command \"cargo test\"",
        "xcu watch . --interval 2",
    ],
};

// ---------------------------------------------------------------------------
// Project Detection Engine
// ---------------------------------------------------------------------------

/// One known project shape: marker files (root-relative), metadata shown to
/// the user, and the build/run execution plans.
struct ProjectKind {
    id: &'static str,
    kind: &'static str,
    language: &'static str,
    framework: &'static str,
    build_system: &'static str,
    /// Marker file names; entries ending in '*' match by extension prefix.
    markers: &'static [&'static str],
}

macro_rules! pk {
    ($id:expr, $kind:expr, $lang:expr, $fw:expr, $sys:expr, [$($m:expr),*]) => {
        ProjectKind { id: $id, kind: $kind, language: $lang, framework: $fw,
                      build_system: $sys, markers: &[$($m),*] }
    };
}

static PROJECT_KINDS: &[ProjectKind] = &[
    pk!("unity", "Unity Project", "C#", "Unity", "Unity Hub/Editor",
        ["ProjectSettings/ProjectVersion.txt"]),
    pk!("dotnet", "C# / .NET Project", "C#", "WPF / WinForms / Console", "MSBuild (.NET SDK)",
        ["*.csproj", "*.fsproj", "*.sln"]),
    pk!("gradle-android", "Android Project", "Kotlin / Java", "Android SDK", "Gradle Wrapper",
        ["settings.gradle", "settings.gradle.kts", "build.gradle", "build.gradle.kts"]),
    pk!("maven", "Java Project", "Java", "JVM", "Maven", ["pom.xml"]),
    pk!("cmake", "C/C++ Project", "C / C++", "Native", "CMake", ["CMakeLists.txt"]),
    pk!("meson", "C/C++ Project", "C / C++", "Native", "Meson", ["meson.build"]),
    pk!("rust", "Rust Project", "Rust", "Native", "Cargo", ["Cargo.toml"]),
    pk!("go", "Go Project", "Go", "Native", "Go Toolchain", ["go.mod"]),
    pk!("node", "Node.js Project", "JavaScript / TypeScript", "Node.js", "npm",
        ["package.json"]),
    pk!("python", "Python Project", "Python", "-", "pip / setuptools",
        ["pyproject.toml", "requirements.txt", "setup.py"]),
    pk!("make", "Make-based Project", "-", "-", "Make", ["Makefile", "makefile"]),
];

fn dir_entries(root: &XPath) -> Vec<String> {
    let mut out = Vec::new();
    if let Ok(rd) = std::fs::read_dir(root.to_host()) {
        for e in rd.flatten() {
            out.push(e.file_name().to_string_lossy().to_string());
        }
    }
    out
}

fn marker_matches(entry: &str, marker: &str) -> bool {
    // "*.csproj" style markers match by suffix; everything else is an
    // exact (case-insensitive) file name.
    if let Some(ext) = marker.strip_prefix("*.") {
        return entry.to_ascii_lowercase().ends_with(&ext.to_ascii_lowercase());
    }
    entry.eq_ignore_ascii_case(marker)
}

pub struct Detection {
    pub kind: &'static ProjectKind,
    pub matched_marker: String,
    pub has_gradlew: bool,
}

fn detect_project(root: &XPath) -> Option<Detection> {
    let entries = dir_entries(root);
    // Gradle wrapper presence refines the Android/Gradle story.
    let has_gradlew = entries.iter().any(|e| {
        e.eq_ignore_ascii_case("gradlew.bat") || e == "gradlew"
    });
    // Prefer deeper/specific matches first (Unity before generic C#, wrapper
    // gradle before bare Make, etc.) — PROJECT_KINDS is ordered accordingly.
    for kind in PROJECT_KINDS {
        for marker in kind.markers {
            if let Some(m) = entries.iter().find(|e| marker_matches(e, marker)) {
                // Gradle without a wrapper still counts, but note it.
                if kind.id.starts_with("gradle") && !has_gradlew && !marker.starts_with("build.gradle") {
                    continue;
                }
                return Some(Detection {
                    kind,
                    matched_marker: m.clone(),
                    has_gradlew,
                });
            }
        }
    }
    None
}

fn gradlew_name(has_gradlew: bool) -> String {
    let native = if cfg!(windows) { "gradlew.bat" } else { "./gradlew" };
    if has_gradlew {
        native.to_string()
    } else {
        "gradle".to_string()
    }
}

/// Build execution plan for a detected project.
fn build_plan(d: &Detection, release: bool) -> Vec<String> {
    match d.kind.id {
        "dotnet" => {
            let mut c = vec!["dotnet".into(), "build".into()];
            c.push("-c".into());
            c.push(if release { "Release" } else { "Debug" }.into());
            c
        }
        "gradle-android" => vec![
            gradlew_name(d.has_gradlew),
            if release { "assembleRelease" } else { "assembleDebug" }.into(),
        ],
        "maven" => vec![
            "mvn".into(),
            if release { "-Prelease" } else { "package" }.into(),
        ],
        "cmake" => vec![
            "cmake".into(),
            "--build".into(),
            ".".into(),
            if release { "--config Release" } else { "--config Debug" }.into(),
        ],
        "rust" => vec![
            "cargo".into(),
            "build".into(),
            if release { "--release" } else { "--debug" }.into(),
        ],
        "go" => vec!["go".into(), "build".into(), "./...".into()],
        "node" => vec!["npm".into(), "run".into(), "build".into()],
        _ => Vec::new(), // python/unity/make/meson: no universal build step
    }
}

/// Run execution plan for a detected project.
fn project_run_plan(d: &Detection, release: bool) -> Vec<String> {
    match d.kind.id {
        "dotnet" => vec!["dotnet".into(), "run".into()],
        "rust" => {
            let mut v = vec!["cargo".to_string(), "run".to_string()];
            if release {
                v.push("--release".into());
            }
            v
        }
        "gradle-android" => vec![gradlew_name(d.has_gradlew), "installDebug".into()],
        "maven" => vec!["mvn".into(), "exec:java".into()],
        "node" => vec!["npm".into(), "start".into()],
        "go" => vec!["go".into(), "run".into(), ".".into()],
        "python" => vec!["python".into(), ".".into()],
        "make" => vec!["make".into(), "run".into()],
        _ => Vec::new(),
    }
}

/// Test / clean / format plans per project kind. Empty = no canonical action.
fn test_plan(d: &Detection) -> Vec<String> {
    match d.kind.id {
        "dotnet" => vec!["dotnet".into(), "test".into()],
        "rust" => vec!["cargo".into(), "test".into()],
        "gradle-android" => vec![gradlew_name(d.has_gradlew), "test".into()],
        "maven" => vec!["mvn".into(), "test".into()],
        "go" => vec!["go".into(), "test".into(), "./...".into()],
        "node" => vec!["npm".into(), "test".into()],
        "python" => vec!["python".into(), "-m".into(), "pytest".into()],
        _ => Vec::new(),
    }
}

fn clean_plan(d: &Detection) -> Vec<String> {
    match d.kind.id {
        "dotnet" => vec!["dotnet".into(), "clean".into()],
        "rust" => vec!["cargo".into(), "clean".into()],
        "gradle-android" => vec![gradlew_name(d.has_gradlew), "clean".into()],
        "maven" => vec!["mvn".into(), "clean".into()],
        "go" => vec!["go".into(), "clean".into(), "./...".into()],
        "make" => vec!["make".into(), "clean".into()],
        // npm has no universal clean; python projects have no build dir by
        // convention here — report "none".
        _ => Vec::new(),
    }
}

fn format_plan(d: &Detection) -> Vec<String> {
    match d.kind.id {
        "dotnet" => vec!["dotnet".into(), "format".into()],
        "rust" => vec!["cargo".into(), "fmt".into()],
        "go" => vec!["gofmt".into(), "-w".into(), ".".into()],
        "node" => vec!["npx".into(), "prettier".into(), "--write".into(), ".".into()],
        "python" => vec!["black".into(), ".".into()],
        "cmake" | "meson" => vec!["clang-format".into(), "-i".into(), "-r".into(), ".".into()],
        _ => Vec::new(),
    }
}

/// Shared handler for test/clean/format.
fn run_action(
    ctx: &mut Ctx,
    a: &ParsedArgs,
    _spec: &CommandSpec,
    action: &str,
    plan_of: fn(&Detection) -> Vec<String>,
) -> XcuResult<CmdOutcome> {
    let root = resolve_project_arg(ctx, a)?;
    let dry_run = a.flag("dry-run");

    let det = detect_project(&root).ok_or_else(|| {
        XcuError::not_found(format!(
            "{}: no recognized project markers",
            root.as_posix()
        ))
    })?;
    let k = det.kind;

    let plan = match a.value("with") {
        Some(custom) => custom.split_whitespace().map(String::from).collect(),
        None => plan_of(&det),
    };

    println!("Project:      {}", root.file_name().unwrap_or_default());
    println!("Type:         {}", k.kind);
    println!("Action:       {}", action);

    if plan.is_empty() {
        println!("No canonical {} step for {} - nothing to do.",
                 action, k.build_system);
        return Ok(CmdOutcome::ok(Some(json!({
            "project": root.as_posix(), "action": action, "plan": [], "skipped": true }))));
    }

    print_plan(&plan);
    if dry_run {
        return Ok(CmdOutcome::ok(Some(json!({
            "project": root.as_posix(), "action": action,
            "plan": plan, "dry_run": true }))));
    }

    let code = spawn(&plan, &root)?;
    Ok(CmdOutcome {
        data: Some(json!({ "action": action, "exit_code": code })),
        exit_code: code,
    })
}

pub fn test(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    run_action(ctx, a, &TEST_SPEC, "test", test_plan)
}
pub fn clean(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    run_action(ctx, a, &CLEAN_SPEC, "clean", clean_plan)
}
pub fn format_cmd(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    run_action(ctx, a, &FORMAT_SPEC, "format", format_plan)
}

// ---------------------------------------------------------------------------
// watch
// ---------------------------------------------------------------------------

fn snapshot_mtimes(root: &std::path::Path) -> std::collections::BTreeMap<String, u64> {
    let mut map = std::collections::BTreeMap::new();
    let mut stack = vec![root.to_path_buf()];
    while let Some(dir) = stack.pop() {
        // Skip heavy/irrelevant dirs.
        let name_ok = dir
            .file_name()
            .map(|n| !matches!(n.to_string_lossy().as_ref(),
                "target" | "build" | ".git" | "node_modules" | ".gradle" | "dist"))
            .unwrap_or(true);
        if !name_ok {
            continue;
        }
        if let Ok(rd) = std::fs::read_dir(&dir) {
            for e in rd.flatten() {
                let p = e.path();
                if p.is_dir() {
                    stack.push(p);
                } else if let Ok(md) = e.metadata() {
                    if let Ok(m) = md.modified() {
                        let ms = m.duration_since(std::time::UNIX_EPOCH)
                                  .map(|d| d.as_millis() as u64).unwrap_or(0);
                        map.insert(p.to_string_lossy().to_string(), ms);
                    }
                }
            }
        }
    }
    map
}

pub fn watch(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let root = resolve_project_arg(ctx, a)?;
    let interval = a.value("interval")
        .and_then(|v| v.parse::<f64>().ok())
        .filter(|v| *v >= 0.1)
        .unwrap_or(1.0);
    let once = a.flag("once");
    let release = a.flag("release");

    let det = detect_project(&root).ok_or_else(|| {
        XcuError::not_found(format!("{}: no recognized project markers", root.as_posix()))
    })?;

    let rebuild: Vec<String> = match a.value("command") {
        Some(cmd) => {
            let shell = if cfg!(windows) { "cmd" } else { "sh" };
            let flag = if cfg!(windows) { "/c" } else { "-c" };
            vec![shell.to_string(), flag.to_string(), cmd.to_string()]
        }
        None => {
            let tests = test_plan(&det);
            if tests.is_empty() {
                build_plan(&det, release)
            } else {
                tests
            }
        }
    };

    println!("Watching {} ({}) every {:.1}s",
             root.as_posix(), det.kind.kind, interval);
    println!("On change: {}", rebuild.join(" "));
    println!("Ctrl-C to stop.\n");

    let host_root = std::path::PathBuf::from(root.to_host());
    let mut prev = snapshot_mtimes(&host_root);
    loop {
        std::thread::sleep(std::time::Duration::from_millis((interval * 1000.0) as u64));
        let cur = snapshot_mtimes(&host_root);

        let changed: Vec<&String> = cur
            .iter()
            .filter(|(p, m)| prev.get(*p).map(|old| old != *m).unwrap_or(true))
            .map(|(p, _)| p)
            .collect();
        let removed = prev.len() > cur.len();

        if changed.is_empty() && !removed {
            if once {
                println!("No changes.");
                return Ok(CmdOutcome::ok(None));
            }
            continue;
        }

        println!("\n[{}] {} file(s) changed:", chrono_now_hms(), changed.len());
        for p in changed.iter().take(5) {
            println!("  {}", p);
        }

        if once {
            return Ok(CmdOutcome::ok(Some(json!({
                "changed": changed.len(), "files": changed.iter()
                    .take(20).cloned().collect::<Vec<_>>() }))));
        }

        let code = spawn(&rebuild, &root)?;
        println!("[watch] command exited with {}\n", code);
        prev = cur;
    }
}

fn chrono_now_hms() -> String {
    let secs = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs();
    format!("{:02}:{:02}:{:02}", (secs / 3600) % 24, (secs / 60) % 60, secs % 60)
}

// ---------------------------------------------------------------------------
// Runtime Resolver
// ---------------------------------------------------------------------------

/// extension -> (display name, launcher program)
static EXT_RUNTIMES: &[(&str, &str, &str)] = &[
    ("py", "Python", "python"),
    ("pyw", "Python", "python"),
    ("js", "Node.js", "node"),
    ("mjs", "Node.js", "node"),
    ("cjs", "Node.js", "node"),
    ("ts", "TypeScript", "tsx"),
    ("rs", "Rust (single file)", "rustc"),
    ("go", "Go (single file)", "go"),
    ("java", "Java (single file)", "java"),
    ("rb", "Ruby", "ruby"),
    ("php", "PHP", "php"),
    ("lua", "Lua", "lua"),
    ("pl", "Perl", "perl"),
    ("sh", "POSIX Shell", "sh"),
    ("bash", "Bash", "bash"),
    ("ps1", "PowerShell", "powershell"),
    ("bat", "Windows Batch", "cmd"),
    ("cmd", "Windows Batch", "cmd"),
];

/// Well-known runtimes probed by `xcu runtime list`.
static KNOWN_RUNTIMES: &[&str] = &[
    "python", "node", "deno", "bun", "dotnet", "java", "javac", "cargo",
    "rustc", "go", "ruby", "php", "lua", "perl", "gcc", "g++", "git", "dotnet",
];

fn find_on_path(program: &str) -> Option<std::path::PathBuf> {
    let exe = if cfg!(windows) && !program.contains('.') {
        format!("{}.exe", program)
    } else {
        program.to_string()
    };
    let path_var = std::env::var("PATH").ok()?;
    for dir in std::env::split_paths(&path_var) {
        let cand = dir.join(&exe);
        if cand.is_file() {
            return Some(cand);
        }
        if !cfg!(windows) {
            let c2 = dir.join(program);
            if c2.is_file() {
                return Some(c2);
            }
        }
    }
    None
}

fn probe_version(program: &str) -> Option<String> {
    let out = Command::new(program).arg("--version").output().ok()?;
    let text = String::from_utf8_lossy(&out.stdout);
    let line = text.lines().next().unwrap_or("").trim().to_string();
    (!line.is_empty()).then_some(line)
}

fn resolve_runtime_for_file(file: &str) -> Option<(&'static str, &'static str)> {
    let ext = file.rsplit('.').next()?.to_ascii_lowercase();
    EXT_RUNTIMES
        .iter()
        .find(|(e, _, _)| *e == ext)
        .map(|(_, n, p)| (*n, *p))
}

fn spawn(plan: &[String], cwd: &XPath) -> XcuResult<i32> {
    if plan.is_empty() {
        return Err(XcuError::not_supported(
            "no automatic build/run strategy for this project kind",
        ));
    }
    let status = Command::new(&plan[0])
        .args(&plan[1..])
        .current_dir(cwd.to_host())
        .status()
        .map_err(|e| {
            XcuError::not_found(format!(
                "toolchain '{}' not found on PATH ({}) - install it or override with --with",
                plan[0], e
            ))
        })?;
    Ok(status.code().unwrap_or(1))
}

fn print_plan(plan: &[String]) {
    println!("Executing:");
    println!("    {}", plan.join(" "));
}

// ---------------------------------------------------------------------------
// Handlers
// ---------------------------------------------------------------------------

fn resolve_project_arg(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<XPath> {
    // Positionals hold only user tokens (command name already stripped):
    // first one is the project dir, defaulting to the current directory.
    let raw = a.pos(0).unwrap_or(".");
    let p = ctx.resolve_path(raw)?;
    if !ctx.providers.fs.exists(&p) {
        return Err(XcuError::not_found(p.as_posix()));
    }
    Ok(p)
}

pub fn compile(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let root = resolve_project_arg(ctx, a)?;
    let release = a.flag("release");
    let dry_run = a.flag("dry-run");

    let det = detect_project(&root).ok_or_else(|| {
        XcuError::not_found(format!(
            "{}: no recognized project markers (csproj/gradle/cargo/package.json/...)",
            root.as_posix()
        ))
    })?;
    let k = det.kind;

    let plan = match a.value("with") {
        Some(custom) => custom.split_whitespace().map(String::from).collect(),
        None => build_plan(&det, release),
    };

    println!("Project:      {}", root.file_name().unwrap_or_default());
    println!("Type:         {}", k.kind);
    println!("Language:     {}", k.language);
    println!("Framework:    {}", k.framework);
    println!("Build System: {} (marker: {})", k.build_system, det.matched_marker);

    if plan.is_empty() {
        println!("Build:        none defined for this project kind - nothing to do.");
        return Ok(CmdOutcome::ok(Some(json!({
            "project": root.as_posix(), "type": k.kind,
            "build_system": k.build_system, "action": "none",
        }))));
    }

    print_plan(&plan);
    if dry_run {
        return Ok(CmdOutcome::ok(Some(json!({
            "project": root.as_posix(), "type": k.kind,
            "plan": plan, "dry_run": true,
        }))));
    }

    let code = spawn(&plan, &root)?;
    Ok(CmdOutcome {
        data: Some(json!({ "project": root.as_posix(), "type": k.kind,
                           "plan": plan, "exit_code": code })),
        exit_code: code,
    })
}

pub fn run(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&RUN_SPEC, a, 1)?;
    let target_raw = a.pos(0).expect("target").to_string();
    let target = ctx.resolve_path(&target_raw)?;
    let dry_run = a.flag("dry-run");
    let release = a.flag("release");
    let override_with = a.value("with");

    // Everything after the target (excluding XCU options consumed above)
    // belongs to the program. Tokens separated by `--` land in positionals;
    // plain words pass through naturally.
    let target_args: Vec<String> =
        a.positionals.iter().skip(1).cloned().collect();

    // ---- Directory target -> project route ----
    if ctx.providers.fs.list(&target).is_ok()
        && std::path::Path::new(&target.to_host()).is_dir()
    {
        let det = detect_project(&target).ok_or_else(|| {
            XcuError::not_found(format!(
                "{}: directory without recognizable project markers",
                target.as_posix()
            ))
        })?;
        let plan = match override_with {
            Some(custom) => custom.split_whitespace().map(String::from).collect(),
            None => {
                let mut p = project_run_plan(&det, release);
                p.extend(target_args);
                p
            }
        };
        println!("Target:       {} (directory)", target.as_posix());
        println!("Type:         {}", det.kind.kind);
        print_plan(&plan);
        if dry_run {
            return Ok(CmdOutcome::ok(Some(json!({ "target": target.as_posix(),
                "kind": det.kind.id, "plan": plan, "dry_run": true }))));
        }
        let code = spawn(&plan, &target)?;
        return Ok(CmdOutcome { data: Some(json!({ "exit_code": code })),
                                exit_code: code });
    }

    // ---- File target -> runtime resolver ----
    let fname = target.file_name().unwrap_or_default();
    let (rt_name, rt_prog) = match override_with {
        Some(w) => (
            w.to_string(),
            w.split_whitespace().next().unwrap_or(w).to_string(),
        ),
        None => resolve_runtime_for_file(&fname)
            .map(|(n, p)| (n.to_string(), p.to_string()))
            .ok_or_else(|| {
                XcuError::not_supported(format!(
                    "no runtime mapping for '{}' - override with --with <runtime>",
                    fname
                ))
            })?,
    };

    let available = find_on_path(&rt_prog).is_some() || rt_prog.contains('\\');
    let mut plan = match rt_prog.as_str() {
        "cmd" => vec!["cmd".into(), "/c".into()],
        "powershell" => vec!["powershell".into(), "-File".into()],
        "go" => vec!["go".into(), "run".into()],
        "tsx" => vec!["npx".into(), "tsx".into()],
        _ => vec![rt_prog.to_string()],
    };
    plan.push(target.as_posix());
    plan.extend(target_args);

    println!("Target:       {}", target.as_posix());
    println!("Runtime:      {}{} ({})", rt_name,
             if available { "" } else { " [NOT FOUND]" }, rt_prog);
    print_plan(&plan);

    if !available {
        return Err(XcuError::not_found(format!(
            "runtime '{}' is not installed or not on PATH",
            rt_prog
        )));
    }
    if dry_run {
        return Ok(CmdOutcome::ok(Some(json!({ "target": target.as_posix(),
            "runtime": rt_name, "plan": plan, "dry_run": true }))));
    }
    let code = spawn(&plan, &ctx.providers.env.logical(xcu_core::locations::LogicalLocation::CurrentDirectory)?)?;
    Ok(CmdOutcome { data: Some(json!({ "exit_code": code })), exit_code: code })
}

pub fn detect(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let root = resolve_project_arg(ctx, a)?;
    let det = detect_project(&root).ok_or_else(|| {
        XcuError::not_found(format!(
            "{}: no recognized project markers",
            root.as_posix()
        ))
    })?;
    let k = det.kind;

    println!("Project:      {}", root.file_name().unwrap_or_default());
    println!("Type:         {}", k.kind);
    println!("Language:     {}", k.language);
    println!("Framework:    {}", k.framework);
    println!("Build System: {}", k.build_system);
    println!("Marker:       {}", det.matched_marker);

    Ok(CmdOutcome::ok(Some(json!({
        "path": root.as_posix(),
        "id": k.id, "type": k.kind, "language": k.language,
        "framework": k.framework, "build_system": k.build_system,
        "marker": det.matched_marker,
        "gradle_wrapper": det.has_gradlew,
    }))))
}

pub fn runtime_cmd(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let sub = a.pos(0).unwrap_or("list").to_string();

    if sub == "detect" {
        let file = a.pos(1).ok_or_else(|| {
            XcuError::invalid("usage: xcu runtime detect <file>")
        })?;
        let (name, prog) = resolve_runtime_for_file(file).ok_or_else(|| {
            XcuError::not_supported(format!("no runtime mapping for '{}'", file))
        })?;
        let avail = find_on_path(prog).is_some();
        println!("Target:   {}", file);
        println!("Runtime:  {}", name);
        println!("Program:  {}", prog);
        println!("Status:   {}", if avail { "Available" } else { "Not installed" });
        return Ok(CmdOutcome::ok(Some(json!({
            "target": file, "runtime": name, "program": prog, "available": avail }))));
    }

    // default: list
    let mut rows: Vec<Value> = Vec::new();
    println!("{:<12} {:<10} {}", "RUNTIME", "STATUS", "VERSION");
    for prog in KNOWN_RUNTIMES {
        let (status, version) = match find_on_path(prog) {
            Some(p) => {
                let v = probe_version(prog).unwrap_or_else(|| "present".into());
                ("Available".to_string(), v)
            }
            None => ("-".into(), "-".into()),
        };
        println!("{:<12} {:<10} {}", prog, status, version);
        rows.push(json!({ "program": prog, "status": status, "version": version }));
    }
    Ok(CmdOutcome::ok(Some(json!({ "runtimes": rows }))))
}
