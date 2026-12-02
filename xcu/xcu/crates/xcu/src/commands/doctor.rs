//! `xcu diag` (spec §21, §25–26): per-subsystem status with an overall
//! READY / DEGRADED / NOT_READY verdict. Thresholds per spec §26.1:
//! any LIMITED/SANDBOXED core subsystem -> DEGRADED; Filesystem or Terminal
//! UNSUPPORTED -> NOT_READY.

use serde_json::{json, Value};

use super::{CmdOutcome, xalme};
use crate::parser::ParsedArgs;
use crate::ui::Ctx;
use xcu_core::envelope::SCHEMA_VERSION;
use xcu_core::provider::{Subsystem, SubsystemStatus};
use xcu_core::registry::{perms, platforms, CommandSpec};
use xcu_core::{VERSION, XcuResult};

pub static DOCTOR_SPEC: CommandSpec = CommandSpec {
    name: "diag",
    aliases: &[],
    description: "Report subsystem health and an overall readiness verdict.",
    args: &[],
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::ENV_READ,
    exit_codes: &[(0, "READY or DEGRADED"), (1, "NOT_READY verdict")],
    examples: &["xcu diag", "xcu diag --json | jq .data.verdict"],
};

fn note_for(ctx: &Ctx, sub: Subsystem, status: SubsystemStatus) -> String {
    match sub {
        Subsystem::Filesystem => format!(
            "temp-dir write probe {}",
            if status == SubsystemStatus::Ok { "passed" } else { "failed" }
        ),
        Subsystem::Terminal => {
            format!("stdout tty: {}", ctx.providers.term.stdout_is_tty())
        }
        Subsystem::Environment => {
            let entries = ctx
                .providers
                .env
                .get("PATH")
                .map(|p| p.split(if cfg!(windows) { ';' } else { ':' }).count())
                .unwrap_or(0);
            format!("PATH entries: {}", entries)
        }
        Subsystem::Storage => String::from("config root create/write probe"),
        Subsystem::Permissions => String::from("mirrors filesystem probe"),
        Subsystem::Network => String::from("network commands planned for v0.3"),
        Subsystem::Process => String::from("process commands planned for v0.4"),
    }
}

pub fn doctor(ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let mut rows: Vec<Value> = Vec::new();
    let mut degraded = false;
    let mut not_ready = false;

    for sub in Subsystem::ALL {
        let status = ctx.providers.perm.status(sub);
        let is_core = matches!(sub, Subsystem::Filesystem | Subsystem::Terminal);
        match status {
            SubsystemStatus::Limited | SubsystemStatus::Sandboxed => degraded = true,
            SubsystemStatus::Unsupported if is_core => not_ready = true,
            _ => {}
        }
        rows.push(json!({
            "subsystem": sub.as_str(),
            "status": status.as_str(),
            "note": note_for(ctx, sub, status),
        }));
    }

    let verdict = if not_ready { "NOT_READY" } else if degraded { "DEGRADED" } else { "READY" };

    let xalme_report = xalme::detect(ctx);

    let data = json!({
        "verdict": verdict,
        "rows": rows,
        "runtime": {
            "xcu_version": VERSION,
            "schema_version": SCHEMA_VERSION,
            "os": std::env::consts::OS,
            "arch": std::env::consts::ARCH,
            "platform": xcu_core::registry::current_platform_name(),
            "tier": xcu_core::registry::current_platform_tier(),
            "providers": "host",
        },
        "xalme_integration": {
            "cli": { "found": xalme_report.cli.found },
            "engine": { "found": xalme_report.engine.found },
            "models": { "found": xalme_report.models.found, "roots": xalme_report.models.paths },
            "note": "optional — never required by core commands",
        },
    });

    ctx.ui.out_line("XCU doctor");
    ctx.ui.out_line(&format!(
        "  version  : {} (schema v{})",
        VERSION, SCHEMA_VERSION
    ));
    ctx.ui.out_line(&format!(
        "  runtime  : {} / {} ({})",
        std::env::consts::OS,
        std::env::consts::ARCH,
        xcu_core::registry::current_platform_name()
    ));
    ctx.ui.out_line("");
    ctx.ui.out_line("  subsystem     status       note");
    for r in &rows {
        let s = r.as_object().unwrap();
        ctx.ui.out_line(&format!(
            "  {:<13} {:<12} {}",
            s["subsystem"].as_str().unwrap_or("?"),
            s["status"].as_str().unwrap_or("?"),
            s["note"].as_str().unwrap_or(""),
        ));
    }
    ctx.ui.out_line("");
    ctx.ui.out_line(&format!(
        "  xalme     : cli={} engine={} models={}",
        if xalme_report.cli.found { "found" } else { "-" },
        if xalme_report.engine.found { "found" } else { "-" },
        if xalme_report.models.found { "found" } else { "-" },
    ));
    ctx.ui.out_line(&format!("  verdict   : {}", verdict));

    Ok(CmdOutcome {
        exit_code: if not_ready { 1 } else { 0 },
        data: Some(data),
    })
}
