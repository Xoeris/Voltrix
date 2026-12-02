//! Filesystem entry metadata shared between providers and output formatting.

use serde::Serialize;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "lowercase")]
pub enum EntryKind {
    File,
    Dir,
    Symlink,
    Other,
}

impl EntryKind {
    pub const fn as_str(self) -> &'static str {
        match self {
            Self::File => "file",
            Self::Dir => "dir",
            Self::Symlink => "symlink",
            Self::Other => "other",
        }
    }

    pub const fn marker(self) -> char {
        match self {
            Self::File => '-',
            Self::Dir => 'd',
            Self::Symlink => 'l',
            Self::Other => '?',
        }
    }
}

/// Metadata for one filesystem entry. `path` is the canonical XCU (POSIX-style)
/// rendering; `name` is the final component.
#[derive(Debug, Clone, Serialize)]
pub struct EntryMeta {
    pub name: String,
    pub path: String,
    pub kind: EntryKind,
    pub size_bytes: u64,
    pub modified_unix: Option<i64>,
    pub readonly: bool,
    pub hidden: bool,
}
