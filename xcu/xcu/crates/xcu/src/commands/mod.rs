//! Command registry + dispatch (spec §6). Registry metadata is compile-time
//! data consumed by parsing, `--help`, `xcu cmds` and doc generation.

pub mod builtin;
pub mod doctor;
pub mod ai;
pub mod data;
pub mod dev;
pub mod net;
pub mod replace;
pub mod docs_gen;
pub mod fs_read;
pub mod fs_write;
pub mod svc;
pub mod sys_cmds;
pub mod time;
pub mod update;
pub mod xalme;

use serde_json::Value;

use crate::parser::ParsedArgs;
use crate::ui::Ctx;
use xcu_core::{CommandSpec, XcuError, XcuResult};

/// What a command hands back: JSON payload (envelope `data`) plus the exit
/// code it wants (usually 0; `doctor` may return 1 on NOT_READY).
pub struct CmdOutcome {
    pub data: Option<Value>,
    pub exit_code: i32,
}

impl CmdOutcome {
    pub fn ok(data: Option<Value>) -> Self {
        Self { data, exit_code: 0 }
    }
}

/// Shared exit-code table for filesystem commands (spec §18).
pub static FS_EXIT_CODES: &[(i32, &str)] = &[
    (0, "success"),
    (2, "invalid arguments"),
    (3, "path not found"),
    (4, "permission denied"),
    (5, "already exists"),
    (6, "i/o error"),
    (9, "operation not supported here"),
];

/// The complete v0.1 registry (MVP subset per spec §11.1).
pub static REGISTRY: &[CommandSpec] = &[
    fs_read::LS_SPEC,
    fs_write::CP_SPEC,
    fs_write::MV_SPEC,
    fs_write::RM_SPEC,
    fs_write::MKDIR_SPEC,
    fs_write::TOUCH_SPEC,
    fs_read::CAT_SPEC,
    fs_read::PWD_SPEC,
    fs_read::FIND_SPEC,
    sys_cmds::ENV_SPEC,
    sys_cmds::WHICH_SPEC,
    builtin::HELP_SPEC,
    builtin::VERSION_SPEC,
    builtin::CLEAR_SPEC,
    builtin::COMMANDS_SPEC,
    builtin::INFO_SPEC,
    builtin::PLATFORM_SPEC,
    builtin::CONFIG_SPEC,
    builtin::PLUGIN_SPEC,
    doctor::DOCTOR_SPEC,
    dev::COMPILE_SPEC,
    dev::RUN_SPEC,
    dev::DETECT_SPEC,
    dev::RUNTIME_SPEC,
    ai::EXPLAIN_SPEC,
    ai::FIX_SPEC,
    update::UPDATE_SPEC,
    update::SELF_SPEC,
    time::TIME_SPEC,
    time::DATE_SPEC,
    time::YEAR_SPEC,
    time::MONTH_SPEC,
    time::CALENDAR_SPEC,
    time::TIMER_SPEC,
    time::STOPWATCH_SPEC,
    time::ALARM_SPEC,
    data::CALC_SPEC,
    data::UUID_SPEC,
    data::HASH_SPEC,
    data::BASE64_SPEC,
    data::JSON_SPEC,
    data::RANDOM_SPEC,
    data::SIZE_SPEC,
    data::UNIT_SPEC,
    net::GET_SPEC,
    net::DNS_SPEC,
    net::IP_SPEC,
    dev::TEST_SPEC,
    dev::CLEAN_SPEC,
    dev::FORMAT_SPEC,
    dev::WATCH_SPEC,
    svc::SVC_SPEC,
    replace::REPLACE_SPEC,
    xalme::XALME_SPEC,
    docs_gen::GEN_DOCS_SPEC,
];

pub fn lookup(token: &str) -> Option<&'static CommandSpec> {
    REGISTRY.iter().find(|c| c.matches(token))
}

/// Route a canonical command name to its handler. Aliases resolve through
/// `lookup` before dispatch, so handlers only see canonical names.
pub fn execute(ctx: &mut Ctx, spec: &CommandSpec, args: &ParsedArgs) -> XcuResult<CmdOutcome> {
    match spec.name {
        "ls" => fs_read::ls(ctx, args),
        "cp" => fs_write::cp(ctx, args),
        "mv" => fs_write::mv(ctx, args),
        "del" => fs_write::rm(ctx, args),
        "mk" => fs_write::mkdir(ctx, args),
        "new" => fs_write::touch(ctx, args),
        "read" => fs_read::cat(ctx, args),
        "here" => fs_read::pwd(ctx, args),
        "find" => fs_read::find(ctx, args),
        "env" => sys_cmds::env_cmd(ctx, args),
        "where" => sys_cmds::which(ctx, args),
        "help" => builtin::help(ctx, args),
        "ver" => builtin::version(ctx, args),
        "clear" => builtin::clear(ctx, args),
        "cmds" => builtin::commands(ctx, args),
        "about" => builtin::info(ctx, args),
        "plat" => builtin::platform(ctx, args),
        "cfg" => builtin::config(ctx, args),
        "plug" => builtin::plugin(ctx, args),
        "diag" => doctor::doctor(ctx, args),
        "replace" => replace::replace(ctx, args),
        "compile" => dev::compile(ctx, args),
        "run" => dev::run(ctx, args),
        "detect" => dev::detect(ctx, args),
        "runtime" => dev::runtime_cmd(ctx, args),
        "explain" => ai::explain(ctx, args),
        "fix" => ai::fix(ctx, args),
        "update" => update::update(ctx, args),
        "self" => update::self_cmd(ctx, args),
        "time" => time::time_cmd(ctx, args),
        "date" => time::date_cmd(ctx, args),
        "year" => time::year_cmd(ctx, args),
        "month" => time::month_cmd(ctx, args),
        "calendar" => time::calendar(ctx, args),
        "timer" => time::timer(ctx, args),
        "stopwatch" => time::stopwatch(ctx, args),
        "alarm" => time::alarm(ctx, args),
        "calc" => data::calc(ctx, args),
        "uuid" => data::uuid(ctx, args),
        "hash" => data::hash(ctx, args),
        "base64" => data::base64(ctx, args),
        "json" => data::json_cmd(ctx, args),
        "random" => data::random(ctx, args),
        "size" => data::size(ctx, args),
        "unit" => data::unit(ctx, args),
        "get" | "fetch" => net::get(ctx, args),
        "dns" => net::dns(ctx, args),
        "ip" => net::ip(ctx, args),
        "test" => dev::test(ctx, args),
        "clean" => dev::clean(ctx, args),
        "format" => dev::format_cmd(ctx, args),
        "watch" => dev::watch(ctx, args),
        "svc" | "service" => svc::svc(ctx, args),
        "xalme" => xalme::xalme_cmd(ctx, args),
        "docs" => docs_gen::gen_docs(ctx, args),
        other => Err(XcuError::invalid(format!("unhandled command '{}'", other))),
    }
}
