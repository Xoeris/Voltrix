//! `xcu replace` — a clean, multi-line-capable alternative to `sed`.
//!
//! Four modes (mutually exclusive):
//!
//! 1. Simple literal replacement (all occurrences):
//!        xcu replace file.txt "hello" "goodbye"
//! 2. Multi-line exact block replacement (`\n` / `\t` escapes honored):
//!        xcu replace file.txt --match-block "old 1\nold 2" --with-block "new 1\nnew 2"
//! 3. Context/range replacement — replaces everything STRICTLY BETWEEN two
//!    marker lines while keeping the markers themselves, even when the line
//!    count changes:
//!        xcu replace file.txt --from "BEGIN CONFIG" --to "END CONFIG" --with-block "new content"
//! 4. Whole-line replacement by 1-based number:
//!        xcu replace file.txt --line 20 --with "new line text"

use serde_json::json;

use super::{CmdOutcome, FS_EXIT_CODES};
use crate::parser::ParsedArgs;
use crate::ui::Ctx;
use xcu_core::error::{XcuError, XcuResult};
use xcu_core::opts::WriteOpts;
use xcu_core::registry::{perms, platforms, OptionSpec};
use xcu_core::CommandSpec;

// ---------------------------------------------------------------------------
// Spec
// ---------------------------------------------------------------------------

static REPLACE_OPTIONS: &[OptionSpec] = &[
    OptionSpec::value("match-block", None, "TEXT", None, "exact multi-line text to find (\\n, \\t escapes honored)"),
    OptionSpec::value("with-block", None, "TEXT", None, "replacement text for block/range mode"),
    OptionSpec::value("from", None, "START", None, "range mode: start marker line"),
    OptionSpec::value("to", None, "END", None, "range mode: end marker line"),
    OptionSpec::value("with", None, "TEXT", None, "replacement text for simple/line mode"),
    OptionSpec::value("line", None, "N", None, "replace entire line N (1-based)"),
];

pub static REPLACE_SPEC: CommandSpec = CommandSpec {
    name: "replace",
    aliases: &[],
    description: "Replace text in a file: literal, multi-line block, between-markers range, or whole-line.",
    args: &[],
    options: REPLACE_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::FS_WRITE,
    exit_codes: FS_EXIT_CODES,
    examples: &[
        "xcu replace file.txt \"hello\" \"goodbye\"",
        "xcu replace file.txt --match-block \"old 1\\nold 2\" --with-block \"new 1\\nnew 2\"",
        "xcu replace cfg.txt --from \"BEGIN CONFIG\" --to \"END CONFIG\" --with-block \"new value\"",
        "xcu replace file.txt --line 20 --with \"new line\"",
    ],
};

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

/// Interpret `\n`, `\t`, `\r`, `\\` escapes so shells can pass multi-line
/// payloads as single arguments.
fn unescape(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    let mut chars = text.chars();
    while let Some(c) = chars.next() {
        if c == '\\' {
            match chars.next() {
                Some('n') => out.push('\n'),
                Some('t') => out.push('\t'),
                Some('r') => out.push('\r'),
                Some('\\') => out.push('\\'),
                Some(other) => {
                    out.push('\\');
                    out.push(other);
                }
                None => out.push('\\'),
            }
        } else {
            out.push(c);
        }
    }
    out
}

enum Mode {
    /// positional OLD NEW
    Simple { old: String, new: String },
    /// --match-block / --with-block
    Block { old: String, new: String },
    /// --from / --to / --with-block (markers kept, interior replaced)
    Range { from: String, to: String, with: String },
    /// --line N --with TEXT
    Line { n: usize, with: String },
}

impl Mode {
    fn name(&self) -> &'static str {
        match self {
            Mode::Simple { .. } => "simple",
            Mode::Block { .. } => "match-block",
            Mode::Range { .. } => "between",
            Mode::Line { .. } => "line",
        }
    }
}

fn resolve_mode(a: &ParsedArgs) -> XcuResult<Mode> {
    let has = |k: &str| a.value(k).is_some();
    let get = |k: &str| a.value(k).map(unescape);

    let count_set = [has("match-block"), has("from") || has("to"), has("line")]
        .iter()
        .filter(|b| **b)
        .count();

    if count_set > 1 {
        return Err(XcuError::invalid(
            "--match-block, --from/--to and --line are mutually exclusive",
        ));
    }

    if let Some(old) = get("match-block") {
        let new = get("with-block").ok_or_else(|| {
            XcuError::invalid("--match-block requires --with-block")
        })?;
        return Ok(Mode::Block { old, new });
    }

    if has("from") || has("to") {
        let from = get("from").ok_or_else(|| XcuError::invalid("--to requires --from"))?;
        let to = get("to").ok_or_else(|| XcuError::invalid("--from requires --to"))?;
        let with = get("with-block").unwrap_or_default();
        return Ok(Mode::Range { from, to, with });
    }

    if let Some(n) = get("line") {
        let n: usize = n.trim().parse().map_err(|_| {
            XcuError::invalid(format!("--line expects a positive integer, got '{}'", n))
        })?;
        if n == 0 {
            return Err(XcuError::invalid("--line is 1-based; use 1 for the first line"));
        }
        let with = get("with").unwrap_or_default();
        return Ok(Mode::Line { n, with });
    }

    // Simple mode: exactly two extra positionals after the file path.
    if a.pos_count() != 3 {
        return Err(XcuError::invalid(
            "usage: xcu replace <file> <old> <new>   (or use --match-block/--from--to/--line modes)",
        )
        .with_suggestion("run 'xcu help replace' for all modes"));
    }
    Ok(Mode::Simple {
        old: unescape(a.pos(1).expect("pos 1")),
        new: unescape(a.pos(2).expect("pos 2")),
    })
}

// ---------------------------------------------------------------------------
// Handler
// ---------------------------------------------------------------------------

pub fn replace(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    if a.pos_count() < 1 {
        return Err(XcuError::invalid("missing <file> argument")
            .with_suggestion("run 'xcu help replace'"));
    }
    let mode = resolve_mode(a)?;

    let path = ctx.resolve_path(a.pos(0).expect("pos 0"))?;
    let bytes = ctx.providers.fs.read(&path)?;
    let text = String::from_utf8(bytes)
        .map_err(|e| XcuError::invalid(format!("{} is not valid UTF-8: {}", path.as_posix(), e)))?;

    let newline = if text.contains("\r\n") { "\r\n" } else { "\n" };
    let mode_name = mode.name();

    let (new_text, replacements): (String, usize) = match mode {
        Mode::Simple { old, new } => {
            let n = text.matches(&old).count();
            if n == 0 {
                return Err(XcuError::not_found(format!(
                    "'{}' not found in {}",
                    old,
                    path.as_posix()
                )));
            }
            (text.replace(&old, &new), n)
        }
        Mode::Block { old, new } => {
            let n = text.matches(&old).count();
            if n == 0 {
                return Err(XcuError::not_found(format!(
                    "block not found in {} (check \\n escapes and exact whitespace)",
                    path.as_posix()
                )));
            }
            (text.replace(&old, &new), n)
        }
        Mode::Range { from, to, with } => {
            let lines: Vec<&str> = text.split(newline).collect();
            let start = lines
                .iter()
                .position(|l| l.trim() == from)
                .ok_or_else(|| XcuError::not_found(format!("start marker '{}' not found in {}", from, path.as_posix())))?;
            let end_rel = lines[start + 1..]
                .iter()
                .position(|l| l.trim() == to)
                .ok_or_else(|| XcuError::not_found(format!("end marker '{}' not found after line {}", to, start + 1)))?;
            let end = start + 1 + end_rel; // exclusive bound is end+1 below

            let mut out: Vec<&str> = Vec::with_capacity(lines.len());
            out.extend_from_slice(&lines[..=start]);
            if !with.is_empty() {
                out.extend(with.split('\n'));
            }
            out.extend_from_slice(&lines[end..]);

            let inner = end.saturating_sub(start + 1);
            (out.join(newline), inner.max(1))
        }
        Mode::Line { n, with } => {
            let mut lines: Vec<&str> = text.split(newline).collect();
            if n > lines.len() {
                return Err(XcuError::invalid(format!(
                    "--line {} exceeds file length ({} lines)",
                    n,
                    lines.len()
                )));
            }
            lines[n - 1] = ""; // placeholder; replaced via splice below
            // Rebuild without borrowing conflicts:
            let mut out: Vec<String> = lines.iter().map(|s| s.to_string()).collect();
            out[n - 1] = with;
            (out.join(newline), 1)
        }
    };

    ctx.providers.fs.write(&path, new_text.as_bytes(), WriteOpts::default())?;

    ctx.ui.verbose_line(&format!("replaced {} occurrence(s)", replacements));
    Ok(CmdOutcome::ok(Some(json!({
        "file": path.as_posix(),
        "mode": mode_name,
        "replacements": replacements,
    }))))
}
