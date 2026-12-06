//! Host environment provider: real env vars + logical locations + PATH scan.

use std::path::PathBuf;

use xcu_core::error::{XcuError, XcuResult};
use xcu_core::locations::LogicalLocation;
use xcu_core::provider::EnvironmentProvider;
use xcu_core::xpath::XPath;

pub struct HostEnv;

impl HostEnv {
    pub fn new() -> Self {
        HostEnv
    }

    fn home(&self) -> XcuResult<XPath> {
        let home = std::env::var("HOME")
            .or_else(|_| std::env::var("USERPROFILE"))
            .map_err(|_| {
                XcuError::new(
                    xcu_core::error::XcuErrorCode::NotFound,
                    "cannot resolve home directory (HOME/USERPROFILE unset)",
                )
            })?;
        XPath::parse(&home)
    }
}

impl Default for HostEnv {
    fn default() -> Self {
        Self::new()
    }
}

impl EnvironmentProvider for HostEnv {
    fn get(&self, key: &str) -> Option<String> {
        std::env::var(key).ok()
    }

    fn set(&self, key: &str, value: &str) {
        std::env::set_var(key, value);
    }

    fn unset(&self, key: &str) {
        std::env::remove_var(key);
    }

    fn vars(&self) -> Vec<(String, String)> {
        std::env::vars().collect()
    }

    fn logical(&self, location: LogicalLocation) -> XcuResult<XPath> {
        match location {
            LogicalLocation::Home => self.home(),
            LogicalLocation::Config => match std::env::var("XCU_CONFIG") {
                Ok(v) if !v.is_empty() => XPath::parse(&v),
                _ => self.home()?.join_str(".xcu"),
            },
            LogicalLocation::Data => match std::env::var("XCU_DATA") {
                Ok(v) if !v.is_empty() => XPath::parse(&v),
                _ => self.home()?.join_str(".xcu/data"),
            },
            LogicalLocation::Cache => match std::env::var("XCU_CACHE") {
                Ok(v) if !v.is_empty() => XPath::parse(&v),
                _ => self.home()?.join_str(".xcu/cache"),
            },
            LogicalLocation::Temp => {
                let t = std::env::var("TEMP")
                    .or_else(|_| std::env::var("TMP"))
                    .unwrap_or_else(|_| "/tmp".to_string());
                XPath::parse(&t)
            }
            LogicalLocation::Bin => {
                let exe = std::env::current_exe()
                    .map_err(|e| XcuError::from(e).with_details("current_exe unavailable"))?;
                let dir: PathBuf = exe.parent().map(PathBuf::from).unwrap_or_default();
                XPath::parse(&dir.to_string_lossy())
            }
            LogicalLocation::CurrentDirectory => XPath::current_directory(),
        }
    }

    fn which(&self, program: &str) -> Option<XPath> {
        // Direct path reference: verify and return.
        if program.contains('/') || program.contains('\\') {
            let p = PathBuf::from(program);
            return if std::fs::metadata(&p).map(|m| m.is_file()).unwrap_or(false) {
                XPath::parse(&p.to_string_lossy()).ok()
            } else {
                None
            };
        }
        if program.is_empty() {
            return None;
        }

        let path_value = std::env::var("PATH").unwrap_or_default();
        let sep = if cfg!(windows) { ';' } else { ':' };
        let exts: &[&str] = if cfg!(windows) {
            &["", ".exe", ".cmd", ".bat"]
        } else {
            &[""]
        };

        for dir in path_value.split(sep).filter(|d| !d.is_empty()) {
            for ext in exts {
                let candidate =
                    PathBuf::from(dir).join(format!("{}{}", program, ext));
                if std::fs::metadata(&candidate)
                    .map(|m| m.is_file())
                    .unwrap_or(false)
                {
                    return XPath::parse(&candidate.to_string_lossy()).ok();
                }
            }
        }
        None
    }
}
