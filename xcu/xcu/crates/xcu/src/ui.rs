//! Output-mode handling (spec §16–17): terminal independence with explicit
//! flag precedence — `--json` implies plain and disables verbose prose,
//! `--quiet` suppresses non-error stdout but never stderr or the JSON
//! envelope, and non-TTY stdout auto-degrades to plain unless `--json`.

use xcu_core::provider::ProviderSet;
use xcu_core::xpath::{self, XPath};
use xcu_core::XcuResult;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Mode {
    /// Decorated human output (only on a TTY).
    Human,
    /// Machine-safe undecorated text.
    Plain,
    /// Stable JSON envelope (schema v1).
    Json,
}

#[derive(Debug, Clone, Copy)]
pub struct Ui {
    pub mode: Mode,
    pub quiet: bool,
    pub verbose: bool,
}

impl Ui {
    pub fn human_visible(&self) -> bool {
        self.mode != Mode::Json && !self.quiet
    }

    pub fn out_line(&self, s: &str) {
        if self.human_visible() {
            println!("{}", s);
        }
    }

    pub fn out_bytes(&self, b: &[u8]) {
        if self.human_visible() {
            use std::io::Write;
            let mut out = std::io::stdout();
            let _ = out.write_all(b);
            let _ = out.flush();
        }
    }

    pub fn verbose_line(&self, s: &str) {
        if self.mode == Mode::Human && self.verbose && !self.quiet {
            println!("{}", s);
        }
    }
}

/// Per-invocation context handed to every command handler.
pub struct Ctx {
    pub providers: ProviderSet,
    pub ui: Ui,
    pub warnings: Vec<String>,
}

impl Ctx {
    pub fn warn(&mut self, msg: impl Into<String>) {
        self.warnings.push(msg.into());
    }

    /// Resolve a user-supplied path argument: expands `%VAR%`, `$VAR`,
    /// `${VAR}` and leading `~`, then parses into an `XPath`.
    pub fn resolve_path(&self, raw: &str) -> XcuResult<XPath> {
        let expanded = xpath::expand_path(raw, &|k| self.providers.env.get(k))?;
        XPath::parse(&expanded)
    }
}
