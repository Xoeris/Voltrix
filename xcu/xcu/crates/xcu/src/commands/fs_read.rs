//! Read-oriented filesystem commands: ls / cat / pwd / find (spec §7 MVP).

use serde_json::{json, Value};

use super::{CmdOutcome, FS_EXIT_CODES};
use crate::parser::{require_at_least, ParsedArgs};
use crate::ui::Ctx;
use xcu_core::locations::LogicalLocation;
use xcu_core::meta::{EntryKind, EntryMeta};
use xcu_core::opts::FindQuery;
use xcu_core::provider::FilesystemProvider;
use xcu_core::registry::{perms, platforms, ArgSpec, OptionSpec};
use xcu_core::{CommandSpec, XcuError, XcuResult, XPath};

fn meta_json(m: &EntryMeta) -> Value {
    serde_json::to_value(m).unwrap_or(Value::Null)
}

// ---------------------------------------------------------------------------
// ls
// ---------------------------------------------------------------------------

static LS_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "path",
    description: "directory or file to list (default: current directory)",
    required: false,
    variadic: false,
}];

static LS_OPTIONS: &[OptionSpec] = &[
    OptionSpec::flag("all", Some('a'), "include hidden entries"),
    OptionSpec::flag("recursive", Some('R'), "list subdirectories recursively"),
];

pub static LS_SPEC: CommandSpec = CommandSpec {
    name: "ls",
    aliases: &[],
    description: "List directory contents in a stable, platform-independent format.",
    args: LS_ARGS,
    options: LS_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::ENV_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu ls", "xcu ls ~/Documents", "xcu ls --json ."],
};

fn collect_recursive(
    fs: &dyn FilesystemProvider,
    dir: &XPath,
    include_hidden: bool,
    out: &mut Vec<EntryMeta>,
    depth: usize,
) {
    if depth > 16 || out.len() > 20_000 {
        return;
    }
    let metas = match fs.list(dir) {
        Ok(m) => m,
        Err(_) => return,
    };
    for m in metas {
        if m.hidden && !include_hidden {
            continue;
        }
        let child = m.path.clone();
        let is_dir = m.kind == EntryKind::Dir;
        out.push(m);
        if is_dir {
            if let Ok(p) = XPath::parse(&child) {
                collect_recursive(fs, &p, include_hidden, out, depth + 1);
            }
        }
    }
}

pub fn ls(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let raw = a.pos(0).unwrap_or(".");
    let xp = ctx.resolve_path(raw)?;
    let mut metas = ctx.providers.fs.list(&xp)?;
    if !a.flag("all") {
        metas.retain(|m| !m.hidden);
    }
    if a.flag("recursive") {
        let mut all = std::mem::take(&mut metas);
        collect_recursive(ctx.providers.fs.as_ref(), &xp, a.flag("all"), &mut all, 0);
        all.sort_by(|x, y| x.path.cmp(&y.path));
        metas = all;
    }

    for m in &metas {
        let label = if a.flag("recursive") { m.path.as_str() } else { m.name.as_str() };
        ctx.ui.out_line(&format!(
            "{}{} {:>10}  {}",
            m.kind.marker(),
            if m.readonly { 'r' } else { ' ' },
            m.size_bytes,
            label
        ));
    }

    let items: Vec<Value> = metas.iter().map(meta_json).collect();
    Ok(CmdOutcome::ok(Some(json!({ "count": items.len(), "items": items }))))
}

// ---------------------------------------------------------------------------
// cat
// ---------------------------------------------------------------------------

static CAT_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "file",
    description: "file(s) to concatenate ('-' reads standard input)",
    required: true,
    variadic: true,
}];

pub static CAT_SPEC: CommandSpec = CommandSpec {
    name: "read",
    aliases: &[],
    description: "Print file contents to standard output.",
    args: CAT_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu read notes.txt", "xcu find . --type f | xcu grep -"],
};

pub fn cat(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&CAT_SPEC, a, 1)?;
    let mut items = Vec::new();
    let mut total = 0usize;
    for raw in &a.positionals {
        let (label, bytes) = if raw == "-" {
            use std::io::Read;
            let mut buf = Vec::new();
            std::io::stdin().read_to_end(&mut buf).map_err(XcuError::from)?;
            ("<stdin>".to_string(), buf)
        } else {
            let p = ctx.resolve_path(raw)?;
            let b = ctx.providers.fs.read(&p)?;
            (p.as_posix(), b)
        };
        total += bytes.len();
        ctx.ui.out_bytes(&bytes);
        items.push(json!({
            "path": label,
            "bytes": bytes.len(),
            "text": String::from_utf8_lossy(&bytes),
        }));
    }
    Ok(CmdOutcome::ok(Some(json!({ "count": items.len(), "bytes": total, "items": items }))))
}

// ---------------------------------------------------------------------------
// pwd
// ---------------------------------------------------------------------------

pub static PWD_SPEC: CommandSpec = CommandSpec {
    name: "here",
    aliases: &[],
    description: "Print the current working directory (canonical XCU form).",
    args: &[],
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::ENV_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu here", "xcu here --json"],
};

pub fn pwd(ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let cwd = ctx.providers.env.logical(LogicalLocation::CurrentDirectory)?;
    let s = cwd.as_posix();
    ctx.ui.out_line(&s);
    Ok(CmdOutcome::ok(Some(json!({ "cwd": s }))))
}

// ---------------------------------------------------------------------------
// find
// ---------------------------------------------------------------------------

static FIND_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "root",
    description: "directory to search (default: current directory)",
    required: false,
    variadic: false,
}];

static FIND_OPTIONS: &[OptionSpec] = &[
    OptionSpec::value("name", None, "PATTERN", None, "match entry names against a glob (* and ?)"),
    OptionSpec::value("type", None, "KIND", None, "filter by kind: file | dir | symlink"),
    OptionSpec::value("max-depth", None, "N", None, "limit recursion depth"),
    OptionSpec::value("limit", None, "N", None, "stop after N results"),
];

pub static FIND_SPEC: CommandSpec = CommandSpec {
    name: "find",
    aliases: &[],
    description: "Find entries under a root, deterministically ordered.",
    args: FIND_ARGS,
    options: FIND_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::ENV_READ,
    exit_codes: FS_EXIT_CODES,
    examples: &[
        "xcu find src --name *.cpp",
        "xcu find . --type dir --max-depth 2 --json",
    ],
};

fn parse_usize(option: &str, raw: &str) -> XcuResult<usize> {
    raw.parse::<usize>().map_err(|_| {
        XcuError::invalid(format!(
            "option '--{}' expects a non-negative integer, got '{}'",
            option, raw
        ))
    })
}

pub fn find(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let raw = a.pos(0).unwrap_or(".");
    let root = ctx.resolve_path(raw)?;

    let mut query = FindQuery::default();
    if let Some(p) = a.value("name") {
        if p.is_empty() {
            return Err(XcuError::invalid("--name pattern must not be empty"));
        }
        query.name_pattern = Some(p.to_string());
    }
    if let Some(t) = a.value("type") {
        query.kind = Some(match t.to_ascii_lowercase().as_str() {
            "f" | "file" => EntryKind::File,
            "d" | "dir" | "directory" => EntryKind::Dir,
            "l" | "symlink" | "link" => EntryKind::Symlink,
            other => {
                return Err(XcuError::invalid(format!(
                    "invalid --type '{}': expected file|dir|symlink",
                    other
                )))
            }
        });
    }
    if let Some(d) = a.value("max-depth") {
        query.max_depth = Some(parse_usize("max-depth", d)?);
    }
    if let Some(l) = a.value("limit") {
        query.limit = Some(parse_usize("limit", l)?);
    }

    let found = ctx.providers.fs.find(&root, &query)?;
    for p in &found {
        ctx.ui.out_line(&p.as_posix());
    }
    let paths: Vec<String> = found.iter().map(|p| p.as_posix()).collect();
    Ok(CmdOutcome::ok(Some(
        json!({ "root": root.as_posix(), "count": paths.len(), "paths": paths }),
    )))
}
