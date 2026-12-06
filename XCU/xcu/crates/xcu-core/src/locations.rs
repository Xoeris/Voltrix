//! Standardized logical locations (spec §13–15): HOME / CONFIG / DATA /
//! CACHE / TEMP / BIN / CURRENT_DIRECTORY, resolved by the active
//! `EnvironmentProvider` so commands never hardcode platform paths.

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum LogicalLocation {
    Home,
    Config,
    Data,
    Cache,
    Temp,
    Bin,
    CurrentDirectory,
}

impl LogicalLocation {
    pub const ALL: [LogicalLocation; 7] = [
        Self::Home,
        Self::Config,
        Self::Data,
        Self::Cache,
        Self::Temp,
        Self::Bin,
        Self::CurrentDirectory,
    ];

    pub const fn as_str(self) -> &'static str {
        match self {
            Self::Home => "HOME",
            Self::Config => "CONFIG",
            Self::Data => "DATA",
            Self::Cache => "CACHE",
            Self::Temp => "TEMP",
            Self::Bin => "BIN",
            Self::CurrentDirectory => "CURRENT_DIRECTORY",
        }
    }

    pub fn parse(s: &str) -> Option<Self> {
        let u = s.trim().to_ascii_uppercase();
        Some(match u.as_str() {
            "HOME" => Self::Home,
            "CONFIG" => Self::Config,
            "DATA" => Self::Data,
            "CACHE" => Self::Cache,
            "TEMP" | "TMP" => Self::Temp,
            "BIN" => Self::Bin,
            "CURRENT_DIRECTORY" | "CWD" => Self::CurrentDirectory,
            _ => return None,
        })
    }
}
