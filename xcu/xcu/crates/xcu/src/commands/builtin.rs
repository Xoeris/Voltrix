//! XCU-specific commands: help / version / commands / info / platform /
//! config / plugin (spec §25). Plugin model per spec §23: separate
//! executables named `xcu-<name>` on the plugin path, communicating via the
//! same JSON envelope; NOT sandboxed (documented trust boundary).

use serde_json::{json, Value};

use super::{CmdOutcome, FS_EXIT_CODES, REGISTRY};
use crate::parser::ParsedArgs;
use crate::ui::Ctx;
use xcu_core::envelope::SCHEMA_VERSION;
use xcu_core::locations::LogicalLocation;
use xcu_core::meta::EntryKind;
use xcu_core::opts::CopyOpts;
use xcu_core::registry::{current_platform_name, current_platform_tier, perms, platforms, ArgSpec, OptionSpec};
use xcu_core::{CommandSpec, VERSION, XcuError, XcuResult};

// ---------------------------------------------------------------------------
// help / version / commands
// ---------------------------------------------------------------------------

static HELP_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "command",
    description: "command to show help for",
    required: false,
    variadic: false,
}];

pub static HELP_SPEC: CommandSpec = CommandSpec {
    name: "help",
    aliases: &[],
    description: "Show help for xcu or a specific command.",
    args: HELP_ARGS,
    options: &[],
    platforms: platforms::ALL,
    permissions: perms::NONE,
    exit_codes: &[(0, "success"), (2, "unknown command")],
    examples: &["xcu help", "xcu help cp"],
};

pub fn top_help() -> String {
    let mut s = String::new();
    s.push_str(&format!(
        "XCU — Xalme Command Utilities v{} (envelope schema v{}, {})\n\n",
        VERSION,
        SCHEMA_VERSION,
        current_platform_name()
    ));
    s.push_str("usage:\n  xcu [global flags] <command> [arguments] [options]\n\n");
    s.push_str("global flags:\n");
    s.push_str("  --json       emit the stable JSON envelope (schema v1)\n");
    s.push_str("  --plain      undecorated output (auto-enabled when stdout is piped)\n");
    s.push_str("  -q --quiet   suppress non-error stdout\n");
    s.push_str("  -v --verbose verbose prose\n\n");
    s.push_str("commands:\n");
    for c in REGISTRY {
        let aliases = if c.aliases.is_empty() {
            String::new()
        } else {
            format!(" ({})", c.aliases.join(", "))
        };
        s.push_str(&format!("  {:<9}{:<14}{}\n", c.name, aliases, c.description));
    }
    s.push_str("\nrun 'xcu help <command>' for arguments, options and exit codes.\n");
    s
}

pub fn help(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    match a.pos(0) {
        None => {
            let text = top_help();
            ctx.ui.out_line(&text);
            Ok(CmdOutcome::ok(Some(json!({ "topic": "index", "text": text }))))
        }
        Some(token) => match super::lookup(token) {
            Some(spec) => {
                let text = spec.help_text();
                ctx.ui.out_line(&text);
                Ok(CmdOutcome::ok(Some(json!({ "topic": token, "text": text }))))
            }
            None => Err(XcuError::invalid(format!("unknown command '{}'", token))
                .with_suggestion("run 'xcu cmds' to list available commands")),
        },
    }
}

pub(crate) static VERSION_SPEC: CommandSpec = CommandSpec {
    name: "ver",
    aliases: &[],
    description: "Print the xcu version.",
    args: &[],
    options: &[],
    platforms: platforms::ALL,
    permissions: perms::NONE,
    exit_codes: &[(0, "success")],
    examples: &["xcu ver", "xcu ver --json"],
};

pub fn version(ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let line = format!("xcu {} (schema v{})", VERSION, SCHEMA_VERSION);
    ctx.ui.out_line(&line);
    Ok(CmdOutcome::ok(Some(json!({
        "version": VERSION,
        "schema_version": SCHEMA_VERSION,
    }))))
}

// ---------------------------------------------------------------------------
// clear
// ---------------------------------------------------------------------------

pub(crate) static CLEAR_SPEC: CommandSpec = CommandSpec {
    name: "clear",
    aliases: &["cls"],
    description: "Erase and clear the entire current terminal tab content and scrollback.",
    args: &[],
    options: &[],
    platforms: platforms::ALL,
    permissions: perms::NONE,
    exit_codes: &[(0, "success")],
    examples: &["xcu clear", "xcu cls", "xcu clear --json"],
};

/// Erase and clear the entire current terminal tab: reset pen attributes,
/// origin mode and scroll margins, clear scrollback (CSI 3 J), clear the
/// visible screen (CSI 2 J), and move the cursor to home (CSI H).
pub fn clear(ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    const CLEAR_SEQUENCE: &[u8] = b"\x1b[0m\x1b[?6l\x1b[r\x1b[3J\x1b[2J\x1b[H";
    if ctx.ui.human_visible() {
        ctx.ui.out_bytes(CLEAR_SEQUENCE);
    }
    Ok(CmdOutcome::ok(Some(json!({
        "cleared": true,
        "screen": true,
        "scrollback": true,
    }))))
}

pub(crate) static COMMANDS_SPEC: CommandSpec = CommandSpec {
    name: "cmds",
    aliases: &[],
    description: "List every registered command with its aliases.",
    args: &[],
    options: &[],
    platforms: platforms::ALL,
    permissions: perms::NONE,
    exit_codes: &[(0, "success")],
    examples: &["xcu commands", "xcu commands --json"],
};

pub fn commands(ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let mut items = Vec::new();
    for c in REGISTRY {
        ctx.ui.out_line(&format!("{:<9}{:<14}{}", c.name, c.aliases.join(","), c.description));
        items.push(json!({
            "name": c.name,
            "aliases": c.aliases,
            "description": c.description,
        }));
    }
    Ok(CmdOutcome::ok(Some(json!({ "count": items.len(), "items": items }))))
}

// ---------------------------------------------------------------------------
// info / platform
// ---------------------------------------------------------------------------

pub(crate) static INFO_SPEC: CommandSpec = CommandSpec {
    name: "about",
    aliases: &[],
    description: "Show runtime information about this xcu build.",
    args: &[],
    options: &[],
    platforms: platforms::ALL,
    permissions: perms::ENV_READ,
    exit_codes: &[(0, "success")],
    examples: &["xcu about --json"],
};

pub fn info(ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let data = json!({
        "xcu_version": VERSION,
        "schema_version": SCHEMA_VERSION,
        "os": std::env::consts::OS,
        "arch": std::env::consts::ARCH,
        "family": std::env::consts::FAMILY,
        "platform": current_platform_name(),
        "tier": current_platform_tier(),
        "providers": ["host"],
    });
    if let Some(obj) = data.as_object() {
        for (k, v) in obj {
            ctx.ui.out_line(&format!("{:<16} {}", k, v));
        }
    }
    Ok(CmdOutcome::ok(Some(data)))
}

pub(crate) static PLATFORM_SPEC: CommandSpec = CommandSpec {
    name: "plat",
    aliases: &[],
    description: "Show the current platform and XCU support tier.",
    args: &[],
    options: &[],
    platforms: platforms::ALL,
    permissions: perms::NONE,
    exit_codes: &[(0, "success")],
    examples: &["xcu plat", "xcu plat --json"],
};

pub fn platform(ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let name = current_platform_name();
    let tier = current_platform_tier();
    let lines = [
        format!("platform: {}", name),
        format!("tier:     {} (spec 4.1)", tier),
        String::from("tier1:    windows-x86_64, linux-x86_64, macos-arm64"),
        String::from("tier2:    linux-arm64, android-arm64*, windows-arm64"),
        String::from("tier3:    bsd variants, x86-32, embedded"),
        String::from("* android excluded from the v0.1 utilities scope by project decision"),
    ];
    for l in lines.iter() {
        ctx.ui.out_line(l);
    }
    Ok(CmdOutcome::ok(Some(
        json!({ "platform": name, "tier": tier }),
    )))
}

// ---------------------------------------------------------------------------
// config
// ---------------------------------------------------------------------------

static CONFIG_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "subcommand",
    description: "'path' shows configuration locations",
    required: false,
    variadic: false,
}];

pub static CONFIG_SPEC: CommandSpec = CommandSpec {
    name: "cfg",
    aliases: &[],
    description: "Show or manage xcu configuration.",
    args: CONFIG_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::ENV_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu cfg path", "xcu cfg path --json"],
};

pub fn config(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    match a.pos(0).unwrap_or("path") {
        "path" => {
            let root = ctx.providers.env.logical(LogicalLocation::Config)?;
            let settings = root.join_str("settings.json")?;
            let exists = ctx.providers.fs.exists(&settings);
            let root_s = root.as_posix();
            let settings_s = settings.as_posix();
            ctx.ui.out_line(&format!("config root:   {}", root_s));
            ctx.ui.out_line(&format!(
                "settings file: {}{}",
                settings_s,
                if exists { "" } else { " (absent)" }
            ));
            Ok(CmdOutcome::ok(Some(json!({
                "root": root_s,
                "settings_file": settings_s,
                "exists": exists,
            }))))
        }
        other => Err(XcuError::invalid(format!(
            "unknown 'config' subcommand '{}'; expected 'path'",
            other
        ))),
    }
}

// ---------------------------------------------------------------------------
// plugin (spec §23): executables named xcu-<name> on the plugin path;
// invoked with structured args, communicating via the JSON envelope.
// Plugins are NOT sandboxed — installing one is like installing any binary.
// ---------------------------------------------------------------------------

static PLUGIN_ARGS: &[ArgSpec] = &[
    ArgSpec { name: "subcommand", description: "list | install <file> | remove <name>", required: false, variadic: false },
    ArgSpec { name: "operand", description: "plugin executable (install) or plugin name (remove)", required: false, variadic: false },
];

static PLUGIN_OPTIONS: &[OptionSpec] =
    &[OptionSpec::flag("force", Some('f'), "overwrite an installed plugin of the same name")];

pub static PLUGIN_SPEC: CommandSpec = CommandSpec {
    name: "plug",
    aliases: &[],
    description: "Manage plugin executables that add subcommands (not sandboxed).",
    args: PLUGIN_ARGS,
    options: PLUGIN_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::FS_WRITE | perms::PROCESS,
    exit_codes: FS_EXIT_CODES,
    examples: &[
        "xcu plug list",
        "xcu plug install ./xcu-hello.exe",
        "xcu plug remove xcu-hello",
    ],
};

fn plugins_dir(ctx: &Ctx) -> XcuResult<xcu_core::XPath> {
    ctx.providers
        .env
        .logical(LogicalLocation::Config)?
        .join_str("plugins")
}

pub fn plugin(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let dir = plugins_dir(ctx)?;
    match a.pos(0).unwrap_or("list") {
        "list" => {
            let entries = ctx.providers.fs.list(&dir).unwrap_or_default();
            let mut names = Vec::new();
            for e in entries {
                if e.kind == EntryKind::File && e.name.starts_with("xcu-") {
                    ctx.ui.out_line(&e.name);
                    names.push(e.name);
                }
            }
            Ok(CmdOutcome::ok(Some(json!({
                "dir": dir.as_posix(),
                "plugins": names,
            }))))
        }
        "install" => {
            let src_raw = a
                .pos(1)
                .ok_or_else(|| XcuError::invalid("'plugin install' requires a source executable"))?;
            let src = ctx.resolve_path(src_raw)?;
            let fname = src.file_name().ok_or_else(|| {
                XcuError::invalid("plugin source must be a file named 'xcu-<name>'")
            })?;
            if fname == "xcu-" || !fname.starts_with("xcu-") {
                return Err(XcuError::invalid(format!(
                    "plugin '{}' must be named 'xcu-<name>' so it can be invoked as 'xcu <name>'",
                    fname
                )));
            }
            ctx.providers.fs.mkdir(&dir, true)?;
            let dst = dir.join_str(&fname)?;
            ctx.providers.fs.copy(
                &src,
                &dst,
                CopyOpts { overwrite: a.flag("force"), recursive: false },
            )?;
            let dst_s = dst.as_posix();
            ctx.ui.verbose_line(&format!("installed {}", dst_s));
            Ok(CmdOutcome::ok(Some(json!({ "installed": fname, "path": dst_s }))))
        }
        "remove" => {
            let fname =
                a.pos(1).ok_or_else(|| XcuError::invalid("'plugin remove' requires a plugin name"))?;
            if !fname.starts_with("xcu-") {
                return Err(XcuError::invalid("plugin names start with 'xcu-'"));
            }
            let target = dir.join_str(fname)?;
            if !ctx.providers.fs.exists(&target) {
                return Err(xcu_core::XcuError::not_found(target.as_posix()));
            }
            ctx.providers.fs.delete(&target, false)?;
            Ok(CmdOutcome::ok(Some(json!({ "removed": target.as_posix() }))))
        }
        other => Err(XcuError::invalid(format!(
            "unknown 'plugin' subcommand '{}'; expected list|install|remove",
            other
        ))),
    }
}
