//! Environment commands: env / which (spec §10, §13–15).

use serde_json::{json, Map, Value};

use super::{CmdOutcome, FS_EXIT_CODES};
use crate::parser::{require_at_least, ParsedArgs};
use crate::ui::Ctx;
use xcu_core::locations::LogicalLocation;
use xcu_core::registry::{perms, platforms, ArgSpec};
use xcu_core::{CommandSpec, XcuError, XcuResult};

// ---------------------------------------------------------------------------
// env
// ---------------------------------------------------------------------------

static ENV_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "subcommand",
    description: "get <name> | set <name> <value> | unset <name> | path — omit to list all",
    required: false,
    variadic: false,
}];

pub static ENV_SPEC: CommandSpec = CommandSpec {
    name: "env",
    aliases: &[],
    description: "Inspect or modify environment variables and logical locations.",
    args: ENV_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::ENV_READ | perms::ENV_WRITE,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu env", "xcu env get PATH", "xcu env set XCU_LOG debug", "xcu env path"],
};

pub fn env_cmd(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    match a.pos(0) {
        None => list_vars(ctx),
        Some("get") => env_get(ctx, a),
        Some("set") => env_set(ctx, a),
        Some("unset") => env_unset(ctx, a),
        Some("path") | Some("locations") => locations(ctx),
        Some(other) => Err(XcuError::invalid(format!(
            "unknown 'env' subcommand '{}'; expected get|set|unset|path",
            other
        ))),
    }
}

fn list_vars(ctx: &mut Ctx) -> XcuResult<CmdOutcome> {
    let mut vars = ctx.providers.env.vars();
    vars.sort();
    let mut map = Map::new();
    for (k, v) in vars {
        ctx.ui.out_line(&format!("{}={}", k, v));
        map.insert(k.clone(), Value::String(v));
    }
    Ok(CmdOutcome::ok(Some(Value::Object(map))))
}

fn env_get(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let key = a.pos(1).ok_or_else(|| XcuError::invalid("'env get' requires a variable name"))?;
    match ctx.providers.env.get(key) {
        Some(v) => {
            ctx.ui.out_line(&v);
            Ok(CmdOutcome::ok(Some(json!({ "key": key, "value": v }))))
        }
        None => Err(XcuError::not_found(key).with_details("environment variable is not set")),
    }
}

fn env_set(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let key = a.pos(1).ok_or_else(|| {
        XcuError::invalid("'env set' requires <name> <value>")
            .with_suggestion("example: xcu env set XCU_LOG debug")
    })?;
    let value = a
        .pos(2)
        .ok_or_else(|| XcuError::invalid("'env set' requires <name> <value>"))?;
    if !is_valid_var_name(key) {
        return Err(XcuError::invalid(format!(
            "'{}' is not a valid variable name (letters, digits, _)",
            key
        )));
    }
    // Process-local by design; persistence belongs to the platform shell.
    ctx.providers.env.set(key, value);
    Ok(CmdOutcome::ok(Some(json!({ "key": key, "value": value }))))
}

fn env_unset(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let key = a.pos(1).ok_or_else(|| XcuError::invalid("'env unset' requires a variable name"))?;
    ctx.providers.env.unset(key);
    Ok(CmdOutcome::ok(Some(json!({ "unset": key }))))
}

fn locations(ctx: &mut Ctx) -> XcuResult<CmdOutcome> {
    let mut map = Map::new();
    for loc in LogicalLocation::ALL {
        let rendered = match ctx.providers.env.logical(loc) {
            Ok(p) => p.as_posix(),
            Err(e) => format!("<unavailable: {}>", e.code),
        };
        ctx.ui.out_line(&format!("{:<18} {}", loc.as_str(), rendered));
        map.insert(loc.as_str().to_string(), Value::String(rendered));
    }
    Ok(CmdOutcome::ok(Some(Value::Object(map))))
}

fn is_valid_var_name(s: &str) -> bool {
    !s.is_empty() && s.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'_')
}

// ---------------------------------------------------------------------------
// which
// ---------------------------------------------------------------------------

static WHICH_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "program",
    description: "program name(s) to locate on PATH",
    required: true,
    variadic: true,
}];

pub static WHICH_SPEC: CommandSpec = CommandSpec {
    name: "where",
    aliases: &[],
    description: "Locate executables on PATH.",
    args: WHICH_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::ENV_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu where cargo", "xcu where xalme xalme-xe"],
};

pub fn which(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&WHICH_SPEC, a, 1)?;
    let mut found = Map::new();
    for name in &a.positionals {
        match ctx.providers.env.which(name) {
            Some(p) => {
                let s = p.as_posix();
                ctx.ui.out_line(&s);
                found.insert(name.clone(), Value::String(s));
            }
            None => {
                return Err(XcuError::not_found(name).with_details(format!(
                    "'{}' was not found on PATH",
                    name
                )))
            }
        }
    }
    Ok(CmdOutcome::ok(Some(Value::Object(found))))
}
