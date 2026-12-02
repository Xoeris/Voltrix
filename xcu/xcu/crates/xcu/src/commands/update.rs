//! `xcu update` / `xcu self` — Bootstrap + Update system.
//!
//! Update Provider architecture (distribution channels are providers, not
//! dependencies): installation metadata in ~/.xcu/update.json remembers
//! where this binary came from, which channel it follows, and how to fetch
//! the next release. Transfers use the platform `curl` so the core crate
//! stays dependency-free; replacement is atomic-with-rollback (rename the
//! running exe aside, move the new one in, restore on failure).

use serde_json::{json, Value};
use std::process::Command;

use super::{CmdOutcome, FS_EXIT_CODES};
use crate::parser::ParsedArgs;
use crate::ui::Ctx;
use xcu_core::error::{XcuError, XcuResult};
use xcu_core::registry::{perms, platforms, ArgSpec, OptionSpec};
use xcu_core::locations::LogicalLocation;
use xcu_core::{CommandSpec, VERSION};
use std::sync::OnceLock;

// ---------------------------------------------------------------------------
// Specs
// ---------------------------------------------------------------------------

static UPDATE_OPTIONS: &[OptionSpec] = &[
    OptionSpec::flag("check", None, "only compare versions; do not download"),
    OptionSpec::flag("force", None, "reinstall even if versions match"),
    OptionSpec::value("channel", Some('c'), "NAME", None, "update channel: stable | beta | nightly"),
    OptionSpec::flag("all", None, "also refresh managed plugins/providers"),
];

pub static UPDATE_SPEC: CommandSpec = CommandSpec {
    name: "update",
    aliases: &[],
    description: "Check for and install XCU self-updates through the configured provider.",
    args: &[],
    options: UPDATE_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::FS_WRITE | perms::NETWORK,
    exit_codes: FS_EXIT_CODES,
    examples: &[
        "xcu update --check",
        "xcu update",
        "xcu update --channel beta",
        "xcu update --force",
    ],
};

static SELF_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "subcommand",
    description: "version | path | source | uninstall",
    required: false,
    variadic: true,
}];

pub static SELF_SPEC: CommandSpec = CommandSpec {
    name: "self",
    aliases: &[],
    description: "Inspect or manage this XCU installation itself.",
    args: SELF_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu self version", "xcu self path", "xcu self source"],
};

// ---------------------------------------------------------------------------
// Installation metadata (~/.xcu/update.json)
// ---------------------------------------------------------------------------

static META_FILE: OnceLock<std::path::PathBuf> = OnceLock::new();

fn meta_path(ctx: &Ctx) -> std::path::PathBuf {
    META_FILE.get_or_init(|| {
        let cfg = ctx
            .providers
            .env
            .logical(LogicalLocation::Config)
            .map(|p| p.to_host())
            .unwrap_or_else(|_| ".xcu".to_string());
        std::path::PathBuf::from(cfg).join("update.json")
    }).clone()
}

fn default_meta() -> Value {
    json!({
        "source": "local-build",
        "package": "xcu",
        "channel": "stable",
        "installed_version": VERSION,
        "platform": xcu_core::registry::current_platform_name(),
    })
}

fn load_meta(ctx: &Ctx) -> Value {
    let p = meta_path(ctx);
    std::fs::read_to_string(&p)
        .ok()
        .and_then(|s| serde_json::from_str(&s).ok())
        .unwrap_or_else(default_meta)
}

fn save_meta(ctx: &Ctx, meta: &Value) -> XcuResult<()> {
    let p = meta_path(ctx);
    if let Some(parent) = p.parent() {
        std::fs::create_dir_all(parent).map_err(XcuError::from)?;
    }
    std::fs::write(&p, serde_json::to_string_pretty(meta).unwrap())
        .map_err(XcuError::from)?;
    Ok(())
}

fn current_exe() -> XcuResult<std::path::PathBuf> {
    std::env::current_exe().map_err(|e| XcuError::io(format!("cannot locate own executable: {e}")))
}

// ---------------------------------------------------------------------------
// Update Providers
// ---------------------------------------------------------------------------

struct Release {
    version: String,
    asset_url: String,
}

trait UpdateProvider {
    fn id(&self) -> &'static str;
    /// Latest release for a channel. Returns Ok(None) when the provider is
    /// known but has no reachable release data yet.
    fn latest(&self, package: &str, channel: &str) -> XcuResult<Option<Release>>;
}

/// GitHub Releases provider. Uses curl for HTTPS (keeps the workspace
/// dependency-free); parses only what we need from the JSON body.
struct GithubProvider;

impl GithubProvider {
    fn repo(package: &str) -> String {
        // Convention: <org>/<name>. Overridable via XCU_RELEASE_REPO.
        std::env::var("XCU_RELEASE_REPO").unwrap_or(format!("xoeris/{package}"))
    }

    fn fetch_json(url: &str) -> XcuResult<String> {
        let out = Command::new("curl")
            .args(["-sSLf", "--max-time", "30", url])
            .output()
            .map_err(|e| XcuError::not_found(format!("curl unavailable: {e}")))?;
        if !out.status.success() {
            return Err(XcuError::network(format!(
                "HTTP fetch failed ({})",
                out.status.code().unwrap_or(-1)
            )));
        }
        Ok(String::from_utf8_lossy(&out.stdout).to_string())
    }
}

impl UpdateProvider for GithubProvider {
    fn id(&self) -> &'static str {
        "github"
    }
    fn latest(&self, package: &str, _channel: &str) -> XcuResult<Option<Release>> {
        let url = format!(
            "https://api.github.com/repos/{}/releases/latest",
            Self::repo(package)
        );
        let body = Self::fetch_json(&url)?;
        let v: Value = serde_json::from_str(&body)
            .map_err(|e| XcuError::invalid(format!("bad release payload: {e}")))?;

        let tag = v["tag_name"].as_str().unwrap_or("").trim_start_matches('v');
        if tag.is_empty() {
            return Err(XcuError::not_found("release has no tag_name"));
        }
        // Pick the browser_download_url matching our platform triple.
        let plat = if cfg!(windows) { "windows" } else if cfg!(target_os = "macos") { "macos" } else { "linux" };
        let arch = if cfg!(target_arch = "aarch64") { "arm64" } else { "x86_64" };
        let mut asset_url = String::new();
        if let Some(assets) = v["assets"].as_array() {
            for a in assets {
                let name = a["name"].as_str().unwrap_or("");
                let url2 = a["browser_download_url"].as_str().unwrap_or("");
                if name.contains(plat) && name.contains(arch) && !url2.is_empty() {
                    asset_url = url2.to_string();
                    break;
                }
            }
            if asset_url.is_empty() {
                if let Some(a) = assets.first() {
                    asset_url = a["browser_download_url"].as_str().unwrap_or("").to_string();
                }
            }
        }
        if asset_url.is_empty() {
            return Err(XcuError::not_found("release contains no downloadable assets"));
        }
        Ok(Some(Release { version: tag.to_string(), asset_url }))
    }
}

struct LocalBuildProvider;
impl UpdateProvider for LocalBuildProvider {
    fn id(&self) -> &'static str {
        "local-build"
    }
    fn latest(&self, _: &str, _: &str) -> XcuResult<Option<Release>> {
        Err(XcuError::not_supported(
            "this copy was built locally (cargo build) - rebuild with cargo instead of updating",
        ))
    }
}

fn provider_for(source: &str) -> Box<dyn UpdateProvider> {
    match source {
        s if s.contains("github") => Box::new(GithubProvider),
        _ => Box::new(LocalBuildProvider),
    }
}

// ---------------------------------------------------------------------------
// Handlers
// ---------------------------------------------------------------------------

pub fn update(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let check_only = a.flag("check");
    let force = a.flag("force");
    let also_plugins = a.flag("all");
    let meta_src = load_meta(ctx);
    let mut meta = meta_src.clone();
    if let Some(ch) = a.value("channel") {
        meta["channel"] = json!(ch);
        save_meta(ctx, &meta)?;
    } else if meta["channel"].is_null() {
        meta["channel"] = json!("stable");
    }

    let source = meta["source"].as_str().unwrap_or("local-build").to_string();
    let package = meta["package"].as_str().unwrap_or("xcu").to_string();
    let channel = meta["channel"].as_str().unwrap_or("stable").to_string();
    let current = meta["installed_version"]
        .as_str()
        .unwrap_or(VERSION)
        .to_string();

    println!("Current version: {}", current);
    println!("Source:          {} ({})", source, meta_path(ctx).display());
    println!("Channel:         {}", channel);

    if source == "local-build" && !check_only && !force {
        // fall through to provider error below so behavior stays explicit
    }

    let provider = provider_for(&source);
    let rel = match provider.latest(&package, &channel) {
        Ok(Some(r)) => Some(r),
        Ok(None) => None,
        Err(e) if e.to_string().contains("built locally") => {
            println!("\nStatus: up-to-date by definition (local build).");
            println!("Rebuild with `cargo build --release` in utilities/ to change versions.");
            if also_plugins {
                println!("\nPlugins/providers managed by XCU: none installed.");
            }
            return Ok(CmdOutcome::ok(Some(json!({
                "current": current, "status": "local-build" }))));
        }
        Err(e) => return Err(e),
    };

    let (latest, rel) = match rel {
        Some(r) => (r.version.clone(), Some(r)),
        None => (String::new(), None),
    };
    let up_to_date = !force && !latest.is_empty() && latest == current;

    if check_only {
        println!("Latest version:  {}", latest);
        println!(
            "Status:          {}",
            if up_to_date { "Up to date" } else { "Update available" }
        );
        return Ok(CmdOutcome::ok(Some(json!({
            "current": current, "latest": latest,
            "status": if up_to_date { "up-to-date" } else { "update-available" } }))));
    }

    if up_to_date {
        println!("\nAlready on the latest {} release.", channel);
        if also_plugins {
            println!("Plugins/providers managed by XCU: none installed.");
        }
        return Ok(CmdOutcome::ok(Some(json!({ "current": current,
                                                 "status": "up-to-date" }))));
    }

    let rel = match rel {
        Some(r) => r,
        None => return Err(XcuError::not_found("no release available to install")),
    };
    println!("\nDownloading {} {} ...", package, rel.version);
    let exe = current_exe()?;
    let tmp_dir = std::env::temp_dir().join(format!("xcu-update-{}", std::process::id()));
    std::fs::create_dir_all(&tmp_dir).map_err(XcuError::from)?;
    let tmp_bin = tmp_dir.join(exe.file_name().unwrap_or_default());

    let dl = Command::new("curl")
        .args(["-L", "-f", "--max-time", "600", "-o"])
        .arg(&tmp_bin)
        .arg(&rel.asset_url)
        .output()
        .map_err(|e| XcuError::not_found(format!("curl unavailable: {e}")))?;
    if !dl.status.success() || !tmp_bin.is_file() {
        let _ = std::fs::remove_dir_all(&tmp_dir);
        return Err(XcuError::network("asset download failed"));
    }

    // Atomic-with-rollback replacement: rename running exe aside (allowed
    // while executing on both Windows and Unix), move new into place,
    // restore the backup if anything goes wrong.
    let backup = exe.with_extension("old.bin");
    let _ = std::fs::remove_file(&backup);
    std::fs::rename(&exe, &backup).map_err(XcuError::from)?;
    match std::fs::rename(&tmp_bin, &exe) {
        Ok(()) => {}
        Err(e) => {
            let _ = std::fs::rename(&backup, &exe); // restore
            let _ = std::fs::remove_dir_all(&tmp_dir);
            return Err(XcuError::io(format!("replacement failed: {e}")));
        }
    }
    let _ = std::fs::remove_dir_all(&tmp_dir);

    meta["installed_version"] = json!(rel.version);
    save_meta(ctx, &meta)?;
    println!("Updated: {} -> {}", current, rel.version);
    println!("Previous binary kept as {} (delete anytime).", backup.display());
    println!("Restart any open `xcu>` shells to run the new build.");

    Ok(CmdOutcome::ok(Some(json!({
        "previous": current, "updated": rel.version }))))
}

pub fn self_cmd(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let sub = a.pos(0).unwrap_or("version").to_string();
    match sub.as_str() {
        "version" => {
            println!("xcu {} (schema v1)", VERSION);
            Ok(CmdOutcome::ok(None))
        }
        "path" => {
            let exe = current_exe()?;
            println!("{}", exe.display());
            Ok(CmdOutcome::ok(Some(json!({ "path": exe.display().to_string() }))))
        }
        "uninstall" => {
            println!("Self-uninstall removes the binary plus ~/.xcu state:");
            println!("  1. delete {}", current_exe()?.display());
            println!("  2. delete your CONFIG directory (see `xcu cfg path`)");
            println!("Run these steps manually - XCU will not delete itself while running.");
            Ok(CmdOutcome::ok(None))
        }
        other => {
            let _ = other;
            let src = load_meta(_ctx);
            println!("Installed Version: {}", src["installed_version"].as_str().unwrap_or(VERSION));
            println!("Installation Source: {}", src["source"].as_str().unwrap_or("local-build"));
            println!("Package:   {}", src["package"].as_str().unwrap_or("xcu"));
            println!("Channel:   {}", src["channel"].as_str().unwrap_or("stable"));
            println!("Platform:  {}", xcu_core::registry::current_platform_name());
            Ok(CmdOutcome::ok(Some(src)))
        }
    }
}
