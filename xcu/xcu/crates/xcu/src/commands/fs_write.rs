//! Mutating filesystem commands: cp / mv / d(rm) / mkdir / touch (spec §7).
//!
//! Deliberate XCU semantics (spec §0, §27): deleting a directory ALWAYS
//! requires `--recursive`, on every platform.

use serde_json::{json, Value};

use super::{CmdOutcome, FS_EXIT_CODES};
use crate::parser::{require_at_least, ParsedArgs};
use crate::ui::Ctx;
use xcu_core::opts::CopyOpts;
use xcu_core::registry::{perms, platforms, ArgSpec, OptionSpec};
use xcu_core::{CommandSpec, XcuResult};

// ---------------------------------------------------------------------------
// cp
// ---------------------------------------------------------------------------

static CP_ARGS: &[ArgSpec] = &[
    ArgSpec { name: "source", description: "file(s) or directory to copy", required: true, variadic: true },
    ArgSpec { name: "destination", description: "destination file or directory", required: true, variadic: false },
];

static CP_OPTIONS: &[OptionSpec] = &[
    OptionSpec::flag("recursive", Some('r'), "copy directories recursively"),
    OptionSpec::flag("force", Some('f'), "overwrite existing destinations"),
];

pub static CP_SPEC: CommandSpec = CommandSpec {
    name: "cp",
    aliases: &[],
    description: "Copy files or directories with XCU-defined semantics.",
    args: CP_ARGS,
    options: CP_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::FS_WRITE,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu cp file.txt backup.txt", "xcu cp -r src/ dst/", "xcu cp -f a.txt b.txt"],
};

pub fn cp(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&CP_SPEC, a, 2)?;
    let dst_raw = a.positionals.last().cloned().unwrap_or_default();
    let dst = ctx.resolve_path(&dst_raw)?;
    let opts = CopyOpts { overwrite: a.flag("force"), recursive: a.flag("recursive") };

    let mut sources = Vec::new();
    for raw in &a.positionals[..a.positionals.len() - 1] {
        let src = ctx.resolve_path(raw)?;
        ctx.providers.fs.copy(&src, &dst, opts)?;
        ctx.ui.verbose_line(&format!("copied {} -> {}", src.as_posix(), dst.as_posix()));
        sources.push(src.as_posix());
    }
    Ok(CmdOutcome::ok(Some(json!({
        "operations": sources.len(),
        "sources": sources,
        "destination": dst.as_posix(),
    }))))
}

// ---------------------------------------------------------------------------
// mv
// ---------------------------------------------------------------------------

static MV_ARGS: &[ArgSpec] = &[
    ArgSpec { name: "source", description: "file(s) or directory to move/rename", required: true, variadic: true },
    ArgSpec { name: "destination", description: "destination path or directory", required: true, variadic: false },
];

pub static MV_SPEC: CommandSpec = CommandSpec {
    name: "mv",
    aliases: &[],
    description: "Move or rename entries; overwrites files by policy.",
    args: MV_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::FS_WRITE,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu mv old.txt new.txt", "xcu mv notes.txt ~/Documents/"],
};

pub fn mv(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&MV_SPEC, a, 2)?;
    let dst_raw = a.positionals.last().cloned().unwrap_or_default();
    let dst = ctx.resolve_path(&dst_raw)?;

    let mut sources = Vec::new();
    for raw in &a.positionals[..a.positionals.len() - 1] {
        let src = ctx.resolve_path(raw)?;
        ctx.providers.fs.r#move(&src, &dst)?;
        ctx.ui.verbose_line(&format!("moved {} -> {}", src.as_posix(), dst.as_posix()));
        sources.push(src.as_posix());
    }
    Ok(CmdOutcome::ok(Some(json!({
        "operations": sources.len(),
        "sources": sources,
        "destination": dst.as_posix(),
    }))))
}

// ---------------------------------------------------------------------------
// del
// ---------------------------------------------------------------------------

static RM_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "path",
    description: "path(s) to delete",
    required: true,
    variadic: true,
}];

static RM_OPTIONS: &[OptionSpec] =
    &[OptionSpec::flag("recursive", Some('r'), "required for directories")];

pub static RM_SPEC: CommandSpec = CommandSpec {
    name: "del",
    aliases: &[],
    description: "Delete files, or directories with --recursive.",
    args: RM_ARGS,
    options: RM_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_WRITE,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu del file.txt", "xcu del -r build/", "xcu del --json tmp.txt"],
};

pub fn rm(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&RM_SPEC, a, 1)?;
    let recursive = a.flag("recursive");

    let mut deleted = Vec::new();
    for raw in &a.positionals {
        let p = ctx.resolve_path(raw)?;
        ctx.providers.fs.delete(&p, recursive)?;
        ctx.ui.verbose_line(&format!("deleted {}", p.as_posix()));
        deleted.push(p.as_posix());
    }
    Ok(CmdOutcome::ok(Some(json!({ "deleted": deleted }))))
}

// ---------------------------------------------------------------------------
// mkdir
// ---------------------------------------------------------------------------

static MKDIR_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "directory",
    description: "directory(ies) to create",
    required: true,
    variadic: true,
}];

static MKDIR_OPTIONS: &[OptionSpec] =
    &[OptionSpec::flag("parents", Some('p'), "create missing parent directories")];

pub static MKDIR_SPEC: CommandSpec = CommandSpec {
    name: "mk",
    aliases: &[],
    description: "Create directories.",
    args: MKDIR_ARGS,
    options: MKDIR_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_WRITE,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu mk project", "xcu mk -p project/src/util"],
};

pub fn mkdir(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&MKDIR_SPEC, a, 1)?;
    let parents = a.flag("parents");

    let mut created = Vec::new();
    for raw in &a.positionals {
        let p = ctx.resolve_path(raw)?;
        ctx.providers.fs.mkdir(&p, parents)?;
        created.push(p.as_posix());
        if !parents {
            ctx.ui.verbose_line(&format!("created {}", p.as_posix()));
        }
    }
    Ok(CmdOutcome::ok(Some(json!({ "created": created }))))
}

// ---------------------------------------------------------------------------
// touch
// ---------------------------------------------------------------------------

static TOUCH_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "file",
    description: "file(s) to create or update timestamps for",
    required: true,
    variadic: true,
}];

pub static TOUCH_SPEC: CommandSpec = CommandSpec {
    name: "new",
    aliases: &[],
    description: "Create empty files or refresh modification times.",
    args: TOUCH_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::FS_WRITE,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu new main.rs", "xcu new a.txt b.txt --json"],
};

pub fn touch(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&TOUCH_SPEC, a, 1)?;
    let mut touched = Vec::new();
    for raw in &a.positionals {
        let p = ctx.resolve_path(raw)?;
        ctx.providers.fs.touch(&p)?;
        touched.push(p.as_posix());
    }
    Ok(CmdOutcome::ok(Some(json!({ "touched": touched }))))
}
