//! Terminal + permission providers (host and in-memory variants).

use std::io::IsTerminal;

use xcu_core::locations::LogicalLocation;
use xcu_core::provider::{
    EnvironmentProvider, PermissionProvider, Subsystem, SubsystemStatus, TerminalProvider,
};

use crate::env_host::HostEnv;

// ---------------------------------------------------------------------------
// Terminal providers
// ---------------------------------------------------------------------------

pub struct HostTerm;

impl TerminalProvider for HostTerm {
    fn stdout_is_tty(&self) -> bool {
        std::io::stdout().is_terminal()
    }

    fn stderr_is_tty(&self) -> bool {
        std::io::stderr().is_terminal()
    }
}

/// Fixed-answer terminal provider (tests / piped environments).
pub struct FixedTerm {
    stdout_tty: bool,
    stderr_tty: bool,
}

impl FixedTerm {
    pub fn new(stdout_tty: bool, stderr_tty: bool) -> Self {
        Self { stdout_tty, stderr_tty }
    }

    /// Real TTY detection against the host process.
    pub fn host() -> Self {
        Self::new(std::io::stdout().is_terminal(), std::io::stderr().is_terminal())
    }

    /// Non-TTY answers: exercises --plain auto-detection in tests.
    pub fn memory() -> Self {
        Self::new(false, false)
    }
}

impl TerminalProvider for FixedTerm {
    fn stdout_is_tty(&self) -> bool {
        self.stdout_tty
    }

    fn stderr_is_tty(&self) -> bool {
        self.stderr_tty
    }
}

// ---------------------------------------------------------------------------
// Permission providers
// ---------------------------------------------------------------------------

fn probe_temp_write() -> SubsystemStatus {
    let probe = std::env::temp_dir().join(format!(".xcu-probe-{}", std::process::id()));
    match std::fs::File::create(&probe) {
        Ok(_) => {
            let _ = std::fs::remove_file(&probe);
            SubsystemStatus::Ok
        }
        Err(_) => SubsystemStatus::Limited,
    }
}

pub struct HostPerm;

impl PermissionProvider for HostPerm {
    fn status(&self, subsystem: Subsystem) -> SubsystemStatus {
        match subsystem {
            Subsystem::Filesystem | Subsystem::Permissions => probe_temp_write(),
            Subsystem::Storage => match HostEnv::new().logical(LogicalLocation::Config) {
                Ok(root) => {
                    let hp = std::path::PathBuf::from(root.to_host());
                    if std::fs::create_dir_all(&hp).is_ok()
                        && probe_temp_write() == SubsystemStatus::Ok
                    {
                        SubsystemStatus::Ok
                    } else {
                        SubsystemStatus::Limited
                    }
                }
                Err(_) => SubsystemStatus::Limited,
            },
            Subsystem::Environment => {
                let ok = std::env::var("PATH").map(|p| !p.is_empty()).unwrap_or(false);
                if ok {
                    SubsystemStatus::Ok
                } else {
                    SubsystemStatus::Limited
                }
            }
            Subsystem::Terminal => SubsystemStatus::Ok,
            // Deferred to later milestones (spec §11.1); honest reporting per
            // spec §27 — never silently pretend a capability exists.
            Subsystem::Network | Subsystem::Process => SubsystemStatus::Unsupported,
        }
    }
}

/// All-green except deferred subsystems — deterministic for tests.
pub struct MemoryPerm;

impl PermissionProvider for MemoryPerm {
    fn status(&self, subsystem: Subsystem) -> SubsystemStatus {
        match subsystem {
            Subsystem::Filesystem
            | Subsystem::Terminal
            | Subsystem::Environment
            | Subsystem::Storage
            | Subsystem::Permissions => SubsystemStatus::Ok,
            Subsystem::Network | Subsystem::Process => SubsystemStatus::Unsupported,
        }
    }
}
