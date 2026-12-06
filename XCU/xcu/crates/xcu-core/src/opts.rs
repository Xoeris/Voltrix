//! Operation option structs passed through provider traits.

use crate::meta::EntryKind;

#[derive(Debug, Clone, Copy)]
pub struct CopyOpts {
    pub overwrite: bool,
    pub recursive: bool,
}

impl Default for CopyOpts {
    fn default() -> Self {
        Self { overwrite: false, recursive: false }
    }
}

#[derive(Debug, Clone, Copy)]
pub struct WriteOpts {
    pub append: bool,
    pub truncate: bool,
    pub create: bool,
}

impl Default for WriteOpts {
    fn default() -> Self {
        Self { append: false, truncate: true, create: true }
    }
}

#[derive(Debug, Clone, Default)]
pub struct FindQuery {
    pub name_pattern: Option<String>,
    pub kind: Option<EntryKind>,
    pub max_depth: Option<usize>,
    pub limit: Option<usize>,
}
