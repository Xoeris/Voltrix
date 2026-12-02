//! AI-assisted development commands: `xcu explain` / `xcu fix`.
//!
//! Separation of concerns (Xalme stack principle):
//!   XCU provides the development interface,
//!   Xalme Engine provides model execution,
//!   Xalme Models provide intelligence.
//!
//! This module never touches a model directly — it shells out to the
//! Xalme CLI's task bridge (cli/engine_task.py) and renders the result.

use serde_json::json;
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

static EXPLAIN_OPTIONS: &[OptionSpec] = &[
    OptionSpec::value("line", None, "N", None, "target line (1-based)"),
    OptionSpec::value("error", None, "TEXT", None, "captured compiler/runtime error text"),
];

static FIX_OPTIONS: &[OptionSpec] = &[
    OptionSpec::value("line", None, "N", None, "target line (1-based)"),
    OptionSpec::value("error", None, "TEXT", None, "captured compiler/runtime error text"),
    OptionSpec::flag("apply", None, "write the proposed patch to the file"),
    OptionSpec::flag("cause", None, "also print the diagnosis alongside the patch"),
    OptionSpec::flag("yes", Some('y'), "skip the confirmation prompt with --apply"),
];

pub static EXPLAIN_SPEC: CommandSpec = CommandSpec {
    name: "explain",
    aliases: &[],
    description: "Explain what code does / why it fails, via the Xalme engine.",
    args: &[ArgSpec {
        name: "file",
        description: "source file to analyze",
        required: true,
        variadic: false,
    }],
    options: EXPLAIN_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::PROCESS,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu explain script.py --line 20", "xcu explain main.rs --error \"E0308 ...\""],
};

pub static FIX_SPEC: CommandSpec = CommandSpec {
    name: "fix",
    aliases: &[],
    description: "Diagnose and patch problems via the Xalme engine (preview by default).",
    args: &[ArgSpec {
        name: "file",
        description: "source file to analyze",
        required: true,
        variadic: false,
    }],
    options: FIX_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::FS_WRITE | perms::PROCESS,
    exit_codes: FS_EXIT_CODES,
    examples: &[
        "xcu fix script.py --line 20",
        "xcu fix script.py --line 20 --apply",
        "xcu fix main.cs --error \"error CS1061: 'Foo' does not contain 'Bar'\"",
    ],
};

// ---------------------------------------------------------------------------
// Engine bridge discovery
// ---------------------------------------------------------------------------

/// Locate cli/engine_task.py relative to this executable. Layouts covered:
///   <root>/utilities/target/release/xcu.exe -> <root>/cli/engine_task.py
///   <root>/target/release/xcu               -> <root>/cli/engine_task.py
fn find_bridge() -> Option<std::path::PathBuf> {
    let exe = std::env::current_exe().ok()?;
    let mut dir = exe.parent()?;
    for _ in 0..4 {
        let cand = dir.join("cli").join("engine_task.py");
        if cand.is_file() {
            return Some(cand);
        }
        dir = dir.parent()?;
    }
    None
}

struct EngineOutput {
    text: String,
}

fn call_engine(task: &str, file: &XPath, line: Option<usize>, error: &str) -> XcuResult<EngineOutput> {
    let bridge = find_bridge().ok_or_else(|| {
        XcuError::not_found(
            "cli/engine_task.py not found - install the Xalme CLI package next to XCU",
        )
    })?;

    let python = if cfg!(windows) { "python" } else { "python3" };
    let mut cmd = Command::new(python);
    cmd.arg(&bridge)
        .arg(task)
        .arg("--file")
        .arg(file.to_host());
    if let Some(n) = line {
        cmd.arg("--line").arg(n.to_string());
    }
    if !error.is_empty() {
        cmd.arg("--error").arg(error);
    }

    let out = cmd.output().map_err(|e| {
        XcuError::not_found(format!("could not launch Python ({}) for the engine bridge: {}", python, e))
    })?;

    if !out.status.success() || out.stdout.is_empty() {
        let err = String::from_utf8_lossy(&out.stderr);
        return Err(XcuError::invalid(format!(
            "engine bridge failed: {}",
            err.lines().next_back().unwrap_or("unknown error")
        )));
    }
    Ok(EngineOutput {
        text: String::from_utf8_lossy(&out.stdout).to_string(),
    })
}

// ---------------------------------------------------------------------------
// Handlers
// ---------------------------------------------------------------------------

pub fn explain(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&EXPLAIN_SPEC, a, 1)?;
    let file = ctx.resolve_path(a.pos(0).expect("file"))?;
    if !ctx.providers.fs.exists(&file) {
        return Err(XcuError::not_found(file.as_posix()));
    }
    let line = a.value("line").and_then(|v| v.parse::<usize>().ok());
    let error = a.value("error").unwrap_or("").to_string();

    println!("Explaining {}{} via Xalme engine...", file.as_posix(),
             line.map(|n| format!(":{n}")).unwrap_or_default());

    let out = call_engine("explain", &file, line, &error)?;
    println!("{}", out.text);
    Ok(CmdOutcome::ok(Some(json!({
        "file": file.as_posix(), "line": line, "task": "explain"
    }))))
}

pub fn fix(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&FIX_SPEC, a, 1)?;
    let apply = a.flag("apply");
    let show_cause = a.flag("cause");
    let assume_yes = a.flag("yes");

    // Accept either `xcu fix file.py --line 20` or the workflow form
    // `xcu fix file.py 20` produced when piping compile/run failures.
    let file_arg = a.positionals.iter().find(|p| {
        p.parse::<usize>().is_err()
    }).cloned().unwrap_or_default();
    let line_from_pos = a.positionals.iter().find_map(|p| p.parse::<usize>().ok());

    if file_arg.is_empty() {
        return Err(XcuError::invalid("missing <file> argument"));
    }
    let file = ctx.resolve_path(&file_arg)?;
    if !ctx.providers.fs.exists(&file) {
        return Err(XcuError::not_found(file.as_posix()));
    }
    let line = a.value("line")
        .and_then(|v| v.parse::<usize>().ok())
        .or(line_from_pos);
    let error = a.value("error").unwrap_or("").to_string();

    println!("Analyzing {}{} via Xalme engine...", file.as_posix(),
             line.map(|n| format!(":{n}")).unwrap_or_default());
    let out = call_engine("fix", &file, line, &error)?;

    // Split CAUSE/PATCH sections per the bridge reply contract.
    let mut cause = "";
    let mut patch = "";
    for section in ["CAUSE:", "PATCH:"] {
        if let Some(i) = out.text.find(section) {
            match section {
                "CAUSE:" => cause = &out.text[i + 6..],
                _ => {
                    cause = cause.trim();
                    patch = &out.text[i + 6..];
                    cause = cause.strip_suffix("PATCH:").unwrap_or(cause).trim_end();
                }
            }
        }
    }

    println!("{}", "-".repeat(60));
    if show_cause && !cause.is_empty() {
        println!("Cause:\n{}\n", cause.trim());
    }
    println!("{}", patch.trim());
    println!("{}", "-".repeat(60));

    if !apply {
        println!("\nPreview only. Re-run with --apply to write this change.");
        return Ok(CmdOutcome::ok(Some(json!({
            "file": file.as_posix(), "applied": false }))));
    }

    // Extract the first fenced block from the patch as the replacement.
    let replacement = extract_code_block(patch).ok_or_else(|| {
        XcuError::invalid("model did not return a fenced ``` code block to apply")
    })?;

    if !assume_yes {
        print!("Apply this fix to {}? [y/N] ", file.as_posix());
        use std::io::Write;
        std::io::stdout().flush().ok();
        let mut ans = String::new();
        std::io::stdin().read_line(&mut ans).ok();
        if !matches!(ans.trim().to_ascii_lowercase().as_str(), "y" | "yes") {
            println!("Cancelled - nothing written.");
            return Ok(CmdOutcome::ok(Some(json!({ "file": file.as_posix(),
                                                    "applied": false }))));
        }
    }

    let bytes = ctx.providers.fs.read(&file)?;
    let original = String::from_utf8_lossy(&bytes).to_string();

    let new_text = if let Some(n) = line {
        let nl = if original.contains("\r\n") { "\r\n" } else { "\n" };
        let mut lines: Vec<String> = original.split(nl).map(String::from).collect();
        if n == 0 || n > lines.len() {
            return Err(XcuError::invalid(format!(
                "--line {n} is out of range (file has {} lines)", lines.len())));
        }
        lines[n - 1] = replacement.trim_end().to_string();
        lines.join(nl)
    } else {
        replacement.clone()
    };

    ctx.providers.fs.write(&file, new_text.as_bytes(), Default::default())?;
    println!("Applied.");
    Ok(CmdOutcome::ok(Some(json!({
        "file": file.as_posix(), "applied": true }))))
}

fn extract_code_block(text: &str) -> Option<String> {
    let start = text.find("```")? + 3;
    let rest = &text[start..];
    let rest = rest.split_once('\n')?.1; // skip language tag line
    let end = rest.find("```")?;
    Some(rest[..end].trim_end().to_string())
}
