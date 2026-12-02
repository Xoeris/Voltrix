//! xcu — Xalme Command Utilities (binary + library entry points).
//!
//! Architecture (spec §3): `command layer -> provider traits -> platform
//! backend`. This module owns argv handling and output policy; everything
//! below lives in `commands`, `parser` and `ui`.

pub mod commands;
pub mod parser;
pub mod ui;

use ui::{Ctx, Mode, Ui};
use xcu_core::locations::LogicalLocation;
use xcu_core::{Envelope, XcuError, VERSION};
use xcu_providers::host_provider_set;

/// Result of dispatching one argv slice, decoupled from I/O so tests can
/// drive the whole pipeline without spawning processes.
pub struct DispatchResult {
    pub exit_code: i32,
    pub success: bool,
    pub command: String,
    pub data: Option<serde_json::Value>,
    pub warnings: Vec<String>,
    pub error: Option<XcuError>,
    /// True when the invocation ran in JSON-envelope mode.
    pub envelope_used: bool,
}

fn failure(
    ctx: &mut Ctx,
    cmd: &str,
    err: XcuError,
    json_mode: bool,
) -> DispatchResult {
    let exit_code = err.code.exit_code();
    DispatchResult {
        exit_code,
        success: false,
        command: cmd.to_string(),
        data: None,
        warnings: std::mem::take(&mut ctx.warnings),
        error: Some(err),
        envelope_used: json_mode,
    }
}

/// Plugin fallback (spec §23): unknown token `T` resolves to an executable
/// named `xcu-T` on the plugin path, spawned with STRUCTURED args only —
/// never through a shell (spec §20). Plugins own their own output/envelope.
fn try_plugin(ctx: &mut Ctx, token: &str, args: &[String]) -> Option<i32> {
    let dir = ctx
        .providers
        .env
        .logical(LogicalLocation::Config)
        .ok()?
        .join_str("plugins")
        .ok()?;

    let mut candidates = vec![format!("xcu-{}", token)];
    if cfg!(windows) {
        candidates.push(format!("xcu-{}.exe", token));
        candidates.push(format!("xcu-{}.bat", token));
        candidates.push(format!("xcu-{}.cmd", token));
    }

    for cand in candidates {
        let path = match dir.join_str(&cand) {
            Ok(p) => p,
            Err(_) => continue,
        };
        if !ctx.providers.fs.exists(&path) {
            continue;
        }
        let exe = std::path::PathBuf::from(path.to_host());
        match std::process::Command::new(exe).args(args).status() {
            Ok(status) => return Some(status.code().unwrap_or(1)),
            Err(e) => {
                ctx.warn(format!("failed to launch plugin '{}': {}", cand, e));
                return Some(xcu_core::exit::GENERAL_ERROR);
            }
        }
    }
    None
}

/// Flag precedence per spec §16.1: explicit `--json` wins; `--plain` or a
/// non-TTY stdout degrade to plain; verbose prose only exists in Human mode.
pub fn resolve_mode(g: &parser::Globals, stdout_tty: bool) -> Mode {
    if g.json {
        Mode::Json
    } else if g.plain {
        Mode::Plain
    } else if stdout_tty {
        Mode::Human
    } else {
        Mode::Plain
    }
}

/// Full pipeline over an argv slice using real host providers.
pub fn dispatch_argv(argv: &[String]) -> DispatchResult {
    let g = parser::extract_globals(argv);
    let providers = host_provider_set();
    let stdout_tty = providers.term.stdout_is_tty();

    let mode = resolve_mode(&g, stdout_tty);
    let json_mode = mode == Mode::Json;
    let ui = Ui { mode, quiet: g.quiet, verbose: g.verbose && mode == Mode::Human };
    let mut ctx = Ctx { providers, ui, warnings: Vec::new() };

    let rest = if g.remaining.is_empty() {
        vec![String::from("help")]
    } else {
        g.remaining.clone()
    };
    let token = rest[0].clone();
    let args = &rest[1..];

    let spec = match commands::lookup(&token) {
        Some(s) => s,
        None => {
            if let Some(code) = try_plugin(&mut ctx, &token, args) {
                return DispatchResult {
                    exit_code: code,
                    success: code == 0,
                    command: format!("plugin:{}", token),
                    data: None,
                    warnings: std::mem::take(&mut ctx.warnings),
                    error: None,
                    envelope_used: false,
                };
            }
            return failure(
                &mut ctx,
                &token,
                XcuError::invalid(format!("unknown command '{}'", token))
                    .with_suggestion("run 'xcu cmds' to list available commands"),
                json_mode,
            );
        }
    };

    // Tier gating (spec §4.1): unsupported here means XCU_NOT_SUPPORTED,
    // never silent degradation.
    if !spec.supports_current_platform() {
        return failure(
            &mut ctx,
            spec.name,
            XcuError::not_supported(format!(
                "command '{}' is not supported on {}",
                spec.name,
                xcu_core::registry::current_platform_name()
            )),
            json_mode,
        );
    }

    let parsed = match parser::parse(spec, args) {
        Ok(p) => p,
        Err(e) => return failure(&mut ctx, spec.name, e, json_mode),
    };

    match commands::execute(&mut ctx, spec, &parsed) {
        Ok(outcome) => DispatchResult {
            exit_code: outcome.exit_code,
            success: true,
            command: spec.name.to_string(),
            data: outcome.data,
            warnings: std::mem::take(&mut ctx.warnings),
            error: None,
            envelope_used: json_mode,
        },
        Err(e) => failure(&mut ctx, spec.name, e, json_mode),
    }
}

/// Process entry point used by `main`.
pub fn run_cli(argv: Vec<String>) -> i32 {
    let result = dispatch_argv(&argv);

    if result.envelope_used {
        // §16.1: --quiet never suppresses the JSON envelope.
        let envelope = if result.success {
            Envelope::success(&result.command, result.data, result.warnings, VERSION)
        } else if let Some(e) = &result.error {
            Envelope::failure(&result.command, e, result.warnings, VERSION)
        } else {
            Envelope::success(&result.command, None, result.warnings, VERSION)
        };
        println!("{}", envelope.to_json_pretty());
    } else {
        for w in &result.warnings {
            eprintln!("warning: {}", w);
        }
        if let Some(e) = &result.error {
            eprintln!("xcu: {}", e);
        }
    }
    result.exit_code
}

// -----------------------------------------------------------------------------
// Interactive shell (`xcu>` prompt)
// -----------------------------------------------------------------------------

/// Split one input line into argv-style tokens, honoring double quotes.
/// Backslash escapes are NOT interpreted (paths are literal), matching how
/// users paste Windows paths.
fn tokenize(line: &str) -> Vec<String> {
    let mut tokens = Vec::new();
    let mut cur = String::new();
    let mut in_quotes = false;
    let mut has_token = false;

    for ch in line.chars() {
        match ch {
            '"' => {
                in_quotes = !in_quotes;
                has_token = true;
            }
            c if c.is_whitespace() && !in_quotes => {
                if has_token {
                    tokens.push(std::mem::take(&mut cur));
                    has_token = false;
                }
            }
            c => {
                cur.push(c);
                has_token = true;
            }
        }
    }
    if has_token {
        tokens.push(cur);
    }
    tokens
}

/// Interactive REPL: shows an `xcu>` prompt and executes each line through
/// the same pipeline as one-shot invocations. Type `exit` (or press
/// Ctrl-D / Ctrl-Z+Enter) to leave.
pub fn run_shell() -> i32 {
    println!(
        "XCU {} - Xalme Command Utilities interactive shell",
        VERSION
    );
    println!("Type 'help' for commands, 'exit' to quit.");

    use std::io::Write;
    let stdin = std::io::stdin();
    let mut last_code: i32 = 0;

    loop {
        // Prompt reflects the previous command's exit status, like $?.
        if last_code == 0 {
            print!("xcu> ");
        } else {
            print!("xcu[{}]> ", last_code);
        }
        if std::io::stdout().flush().is_err() {
            return last_code;
        }

        let mut line = String::new();
        match stdin.read_line(&mut line) {
            Ok(0) => break, // EOF (Ctrl-D / Ctrl-Z)
            Ok(_) => {}
            Err(_) => break,
        }

        let tokens = tokenize(&line);
        match tokens.first().map(|s| s.as_str()) {
            None => continue, // blank line
            Some("exit") | Some("quit") | Some("bye") => break,
            // Shell-only builtin: directory changes are impossible in
            // one-shot invocations (each spawn gets a fresh process/cwd),
            // but the persistent shell CAN change directory for all
            // subsequent commands. Named `goto` (XCU style); typing the
            // classic `cd` gets a redirect hint.
            Some("cd") => {
                eprintln!("xcu: 'cd' is not an XCU command - use 'goto' instead");
                last_code = xcu_core::exit::INVALID_ARGUMENT;
                continue;
            }
            Some("goto") => {
                last_code = match tokens.get(1) {
                    Some(target) => match std::env::set_current_dir(target) {
                        Ok(()) => 0,
                        Err(e) => {
                            eprintln!("xcu: cd: {}: {}", target, e);
                            xcu_core::exit::NOT_FOUND
                        }
                    },
                    None => match std::env::var("HOME")
                        .or_else(|_| std::env::var("USERPROFILE"))
                    {
                        Ok(home) => match std::env::set_current_dir(home) {
                            Ok(()) => 0,
                            Err(e) => {
                                eprintln!("xcu: cd: {}", e);
                                xcu_core::exit::NOT_FOUND
                            }
                        },
                        Err(_) => {
                            eprintln!("xcu: cd: cannot determine home directory");
                            xcu_core::exit::GENERAL_ERROR
                        }
                    },
                };
                continue;
            }
            _ => {}
        }

        last_code = run_cli(tokens);
    }

    println!("Bye.");
    last_code
}

