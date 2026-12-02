//! `xcu docs` (spec §30): documentation generated from the same
//! `CommandSpec` registry that powers `--help` — never hand-duplicated.

use serde_json::json;

use super::{CmdOutcome, REGISTRY};
use crate::parser::ParsedArgs;
use crate::ui::Ctx;
use xcu_core::opts::WriteOpts;
use xcu_core::registry::{perms, platforms, ArgSpec, OptionSpec};
use xcu_core::{CommandSpec, XcuResult};

static GEN_DOCS_ARGS: &[ArgSpec] = &[];
static GEN_DOCS_OPTIONS: &[OptionSpec] = &[OptionSpec::value(
    "out",
    None,
    "DIR",
    Some("./docs/xcu"),
    "output directory for generated markdown",
)];

pub static GEN_DOCS_SPEC: CommandSpec = CommandSpec {
    name: "docs",
    aliases: &[],
    description: "Generate the markdown command reference from the registry.",
    args: GEN_DOCS_ARGS,
    options: GEN_DOCS_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::FS_READ | perms::FS_WRITE,
    exit_codes: &[(0, "success"), (6, "i/o error")],
    examples: &["xcu docs", "xcu docs --out ./site/commands"],
};

fn write_doc(ctx: &mut Ctx, out_dir: &xcu_core::XPath, name: &str, body: &str) -> XcuResult<String> {
    let file = out_dir.join_str(name)?;
    ctx.providers.fs.write(&file, body.as_bytes(), WriteOpts::default())?;
    Ok(file.as_posix())
}

pub fn gen_docs(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let out_raw = a.value("out").unwrap_or("./docs/xcu");
    let out = ctx.resolve_path(out_raw)?;
    ctx.providers.fs.mkdir(&out, true)?;

    let mut written: Vec<String> = Vec::new();

    let mut index = String::from(
        "# XCU command reference\n\nGenerated from the command registry by `xcu docs`. Do not edit.\n\n| command | aliases | description |\n|---|---|---|\n",
    );
    for c in REGISTRY {
        index.push_str(&format!(
            "| [`{name}`]({name}.md) | {aliases} | {desc} |\n",
            name = c.name,
            aliases = c.aliases.join(", "),
            desc = c.description,
        ));
    }
    written.push(write_doc(ctx, &out, "index.md", &index)?);

    for c in REGISTRY {
        let page = format!(
            "# xcu {name}\n\n```text\n{help}\n```\n",
            name = c.name,
            help = c.help_text(),
        );
        written.push(write_doc(ctx, &out, &format!("{}.md", c.name), &page)?);
    }

    ctx.ui.verbose_line(&format!("wrote {} doc files to {}", written.len(), out.as_posix()));
    Ok(CmdOutcome::ok(Some(
        json!({ "written": written.len(), "files": written, "out": out.as_posix() }),
    )))
}
