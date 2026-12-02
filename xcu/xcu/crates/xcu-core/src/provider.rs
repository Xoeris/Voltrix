//! Trait-based platform abstraction (spec §12). Commands depend only on these
//! traits; a single factory in `xcu-providers` selects the right provider set
//! at startup — no `if windows / else if linux` in command code.

use crate::error::XcuResult;
use crate::locations::LogicalLocation;
use crate::meta::EntryMeta;
use crate::opts::{CopyOpts, FindQuery, WriteOpts};
use crate::xpath::XPath;

/// Portable filesystem API (spec §3.2, §13).
pub trait FilesystemProvider {
    fn copy(&self, src: &XPath, dst: &XPath, opts: CopyOpts) -> XcuResult<()>;
    fn r#move(&self, src: &XPath, dst: &XPath) -> XcuResult<()>;
    /// Deleting a directory without `recursive` is always an error (spec §0:
    /// XCU semantics are deliberate and identical everywhere).
    fn delete(&self, path: &XPath, recursive: bool) -> XcuResult<()>;
    fn mkdir(&self, path: &XPath, parents: bool) -> XcuResult<()>;
    fn touch(&self, path: &XPath) -> XcuResult<()>;
    fn list(&self, path: &XPath) -> XcuResult<Vec<EntryMeta>>;
    fn read(&self, path: &XPath) -> XcuResult<Vec<u8>>;
    fn write(&self, path: &XPath, data: &[u8], opts: WriteOpts) -> XcuResult<()>;
    fn stat(&self, path: &XPath) -> XcuResult<EntryMeta>;
    fn find(&self, root: &XPath, query: &FindQuery) -> XcuResult<Vec<XPath>>;

    fn exists(&self, path: &XPath) -> bool {
        self.stat(path).is_ok()
    }
}

/// Environment variables + standardized logical locations (spec §14–15).
pub trait EnvironmentProvider {
    fn get(&self, key: &str) -> Option<String>;
    fn set(&self, key: &str, value: &str);
    fn unset(&self, key: &str);
    fn vars(&self) -> Vec<(String, String)>;
    fn logical(&self, location: LogicalLocation) -> XcuResult<XPath>;
    /// Locate an executable on PATH; returns its absolute XPath.
    fn which(&self, program: &str) -> Option<XPath>;
}

/// Terminal independence (spec §16): never assume TTY/ANSI/interactivity.
pub trait TerminalProvider {
    fn stdout_is_tty(&self) -> bool;
    fn stderr_is_tty(&self) -> bool;
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SubsystemStatus {
    Ok,
    Limited,
    Sandboxed,
    Unsupported,
}

impl SubsystemStatus {
    pub const fn as_str(self) -> &'static str {
        match self {
            Self::Ok => "OK",
            Self::Limited => "LIMITED",
            Self::Sandboxed => "SANDBOXED",
            Self::Unsupported => "UNSUPPORTED",
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Subsystem {
    Filesystem,
    Terminal,
    Environment,
    Storage,
    Permissions,
    Network,
    Process,
}

impl Subsystem {
    pub const ALL: [Subsystem; 7] = [
        Self::Filesystem,
        Self::Terminal,
        Self::Environment,
        Self::Storage,
        Self::Permissions,
        Self::Network,
        Self::Process,
    ];

    pub const fn as_str(self) -> &'static str {
        match self {
            Self::Filesystem => "filesystem",
            Self::Terminal => "terminal",
            Self::Environment => "environment",
            Self::Storage => "storage",
            Self::Permissions => "permissions",
            Self::Network => "network",
            Self::Process => "process",
        }
    }
}

/// Runtime capability detection (spec §21).
pub trait PermissionProvider {
    fn status(&self, subsystem: Subsystem) -> SubsystemStatus;
}

/// The single place where concrete providers meet the rest of the system
/// (spec §12: one factory function selects the provider set at startup).
pub struct ProviderSet {
    pub fs: Box<dyn FilesystemProvider>,
    pub env: Box<dyn EnvironmentProvider>,
    pub term: Box<dyn TerminalProvider>,
    pub perm: Box<dyn PermissionProvider>,
}

impl ProviderSet {
    pub fn new(
        fs: Box<dyn FilesystemProvider>,
        env: Box<dyn EnvironmentProvider>,
        term: Box<dyn TerminalProvider>,
        perm: Box<dyn PermissionProvider>,
    ) -> Self {
        Self { fs, env, term, perm }
    }
}
