//! Optional Xalme ecosystem integration (spec §24): additive only — every
//! core command works with zero Xalme components installed. This module only
//! *detects* the `xalme` CLI, the `xalme-xe` engine and Xalme model assets;
//! it never requires them.

use serde::Serialize;
use serde_json::{json, Value};

use super::CmdOutcome;
use crate::parser::ParsedArgs;
use crate::ui::Ctx;
use xcu_core::locations::LogicalLocation;
use xcu_core::meta::EntryKind;
use xcu_core::registry::{perms, platforms, ArgSpec, CommandSpec};
use xcu_core::{XcuError, XcuResult, XPath};

pub static XALME_SPEC: CommandSpec = CommandSpec {
    name: "xalme",
    aliases: &[],
    description: "Report detected Xalme CLI / engine / model components (optional).",
    args: &[ArgSpec {
        name: "component",
        description: "restrict report to status | cli | engine | models (default: all)",
        required: false,
        variadic: false,
    }],
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::ENV_READ,
    exit_codes: &[(0, "success"), (2, "invalid component filter")],
    examples: &["xcu xalme", "xcu xalme status", "xcu xalme models --json"],
};

#[derive(Debug, Clone, Serialize)]
pub struct ComponentStatus {
    pub component: String,
    pub found: bool,
    pub detail: String,
    pub paths: Vec<String>,
}

#[derive(Debug, Clone, Serialize)]
pub struct XalmeReport {
    pub cli: ComponentStatus,
    pub engine: ComponentStatus,
    pub models: ComponentStatus,
}

fn which_paths(ctx: &Ctx, program: &str) -> Vec<String> {
    ctx.providers
        .env
        .which(program)
        .map(|p| vec![p.as_posix()])
        .unwrap_or_default()
}

fn is_model_root(ctx: &Ctx, dir: &XPath) -> bool {
    let entries = match ctx.providers.fs.list(dir) {
        Ok(e) => e,
        Err(_) => return false,
    };
    let has_forge = entries
        .iter()
        .any(|e| e.kind == EntryKind::Dir && e.name == "xalme1.1_forge");
    let has_assets = entries
        .iter()
        .any(|e| e.name.ends_with(".xesc") || e.name.ends_with(".xem"));
    has_forge || has_assets
}

/// Model search order: `$XALME_MODELS_DIR`, `~/.xalme/models`, then
/// `models/` folders near the current directory and the executable.
fn detect_models(ctx: &Ctx) -> ComponentStatus {
    let mut roots: Vec<String> = Vec::new();

    let mut consider = |candidate: Option<XPath>| {
        if let Some(dir) = candidate {
            if !dir.is_absolute() {
                return;
            }
            let key = dir.as_posix();
            if !roots.contains(&key) && is_model_root(ctx, &dir) {
                roots.push(key);
            }
        }
    };

    if let Some(v) = ctx.providers.env.get("XALME_MODELS_DIR") {
        consider(XPath::parse(&v).ok());
    }
    if let Ok(home) = ctx.providers.env.logical(LogicalLocation::Home) {
        consider(home.join_str(".xalme/models").ok());
    }
    for start in [
        ctx.providers.env.logical(LogicalLocation::CurrentDirectory).ok(),
        ctx.providers.env.logical(LogicalLocation::Bin).ok(),
    ] {
        let mut cursor = start;
        for _ in 0..5 {
            match cursor {
                Some(base) => {
                    consider(base.join_str("models").ok());
                    cursor = base.parent();
                }
                None => break,
            }
        }
    }

    // Cap output so unusual environments stay readable.
    roots.truncate(8);
    ComponentStatus {
        component: String::from("models"),
        found: !roots.is_empty(),
        detail: if roots.is_empty() {
            String::from(
                "no model roots found (checked $XALME_MODELS_DIR, ~/.xalme/models, nearby models/ dirs)",
            )
        } else {
            format!("{} model root(s) found", roots.len())
        },
        paths: roots,
    }
}

fn detect_cli(ctx: &Ctx) -> ComponentStatus {
    let paths = which_paths(ctx, "xalme");
    let on_path = !paths.is_empty();

    let configured = ctx
        .providers
        .env
        .logical(LogicalLocation::Home)
        .and_then(|home| home.join_str(".xalme/config.json"))
        .map(|marker| ctx.providers.fs.exists(&marker))
        .unwrap_or(false);

    let detail = match (on_path, configured) {
        (true, true) => String::from("xalme CLI on PATH; configured (~/.xalme/config.json present)"),
        (true, false) => String::from("xalme CLI on PATH"),
        (false, true) => {
            String::from("configured (~/.xalme/config.json present) but executable not on PATH")
        }
        (false, false) => String::from("not found (install with: pip install xalme-cli)"),
    };

    ComponentStatus { component: String::from("cli"), found: on_path || configured, detail, paths }
}

fn detect_engine(ctx: &Ctx) -> ComponentStatus {
    let paths = which_paths(ctx, "xalme-xe");
    ComponentStatus {
        component: String::from("engine"),
        found: !paths.is_empty(),
        detail: if paths.is_empty() {
            String::from("not found (install with: pip install xalme-xe)")
        } else {
            String::from("xalme-xe engine on PATH")
        },
        paths,
    }
}

pub fn detect(ctx: &Ctx) -> XalmeReport {
    XalmeReport {
        cli: detect_cli(ctx),
        engine: detect_engine(ctx),
        models: detect_models(ctx),
    }
}

fn render(ctx: &Ctx, r: &XalmeReport) {
    ctx.ui.out_line("Xalme integration (optional — never required)");
    for c in [&r.cli, &r.engine, &r.models] {
        ctx.ui.out_line(&format!(
            "  {:<7} {:<7} {}",
            c.component,
            if c.found { "FOUND" } else { "MISSING" },
            c.detail
        ));
        for p in &c.paths {
            ctx.ui.out_line(&format!("    - {}", p));
        }
    }
    let score =
        [r.cli.found, r.engine.found, r.models.found].iter().filter(|f| **f).count();
    let verdict = match score {
        3 => "READY",
        0 => "ABSENT",
        _ => "PARTIAL",
    };
    ctx.ui.out_line(&format!("  verdict: {} (informational)", verdict));
}

pub fn xalme_cmd(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    if let Some(f) = a.pos(0) {
        if f != "status" && f != "cli" && f != "engine" && f != "models" {
            return Err(XcuError::invalid(format!(
                "unknown 'xalme' subcommand '{}'; expected status|cli|engine|models",
                f
            )));
        }
    }

    let report = detect(ctx);
    render(ctx, &report);

    let data = json!({
        "cli": serde_json::to_value(&report.cli).unwrap_or(Value::Null),
        "engine": serde_json::to_value(&report.engine).unwrap_or(Value::Null),
        "models": serde_json::to_value(&report.models).unwrap_or(Value::Null),
    });
    Ok(CmdOutcome::ok(Some(data)))
}
