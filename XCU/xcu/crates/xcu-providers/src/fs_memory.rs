//! In-memory filesystem provider (spec §29.1): tests command logic without a
//! real disk. Tree-mutating operations live in `fs_mem_tree.rs`; semantics
//! mirror `HostFs` exactly so compatibility tests run identical scripts
//! against both providers and assert equal outcomes.

use std::collections::BTreeMap;
use std::sync::{Mutex, MutexGuard};

use xcu_core::error::{XcuError, XcuResult};
use xcu_core::meta::{EntryKind, EntryMeta};
use xcu_core::opts::{CopyOpts, FindQuery, WriteOpts};
use xcu_core::provider::FilesystemProvider;
use xcu_core::glob::glob_match;
use xcu_core::XPath;

#[derive(Debug, Clone)]
pub(crate) enum MemNode {
    Dir,
    File(Vec<u8>),
}

impl MemNode {
    pub(crate) fn kind(&self) -> EntryKind {
        match self {
            MemNode::Dir => EntryKind::Dir,
            MemNode::File(_) => EntryKind::File,
        }
    }
}

pub struct MemoryFs {
    pub(crate) nodes: Mutex<BTreeMap<String, MemNode>>,
}

impl MemoryFs {
    pub fn new() -> Self {
        let mut nodes = BTreeMap::new();
        nodes.insert("/".to_string(), MemNode::Dir);
        Self { nodes: Mutex::new(nodes) }
    }

    pub(crate) fn lock(&self) -> MutexGuard<'_, BTreeMap<String, MemNode>> {
        self.nodes.lock().unwrap_or_else(|e| e.into_inner())
    }

    /// Canonical internal key for a path.
    pub(crate) fn key(x: &XPath) -> String {
        let s = x.as_posix();
        if x.is_absolute() {
            s
        } else {
            format!("/{}", s)
        }
    }

    pub(crate) fn parent_key(k: &str) -> Option<String> {
        match k.rfind('/') {
            Some(0) => Some("/".to_string()),
            Some(idx) => Some(k[..idx].to_string()),
            None => None,
        }
    }

    pub(crate) fn name_of(k: &str) -> String {
        if k == "/" {
            return "/".to_string();
        }
        k.rsplit('/').next().unwrap_or("/").to_string()
    }

    pub(crate) fn prefix_of(key: &str) -> String {
        if key.ends_with('/') || key == "/" {
            key.to_string()
        } else {
            format!("{}/", key)
        }
    }

    /// If `full` is a *direct* child of `prefix`, return its name.
    pub(crate) fn direct_child(full: &str, prefix: &str) -> Option<String> {
        let rest = full.strip_prefix(prefix)?;
        if rest.is_empty() || rest.contains('/') {
            return None;
        }
        Some(rest.to_string())
    }

    pub(crate) fn meta_for(key: &str, node: &MemNode) -> EntryMeta {
        let name = Self::name_of(key);
        let hidden = name.starts_with('.');
        match node {
            MemNode::Dir => EntryMeta {
                name,
                path: key.to_string(),
                kind: EntryKind::Dir,
                size_bytes: 0,
                modified_unix: None,
                readonly: false,
                hidden,
            },
            MemNode::File(data) => EntryMeta {
                name,
                path: key.to_string(),
                kind: EntryKind::File,
                size_bytes: data.len() as u64,
                modified_unix: None,
                readonly: false,
                hidden,
            },
        }
    }
}

impl Default for MemoryFs {
    fn default() -> Self {
        Self::new()
    }
}

impl FilesystemProvider for MemoryFs {
    fn copy(&self, src: &XPath, dst: &XPath, opts: CopyOpts) -> XcuResult<()> {
        self.tree_copy(src, dst, opts)
    }

    fn r#move(&self, src: &XPath, dst: &XPath) -> XcuResult<()> {
        self.tree_move(src, dst)
    }

    fn delete(&self, path: &XPath, recursive: bool) -> XcuResult<()> {
        self.tree_delete(path, recursive)
    }

    fn mkdir(&self, path: &XPath, parents: bool) -> XcuResult<()> {
        let mut nodes = self.lock();
        let key = Self::key(path);
        if nodes.contains_key(&key) {
            return if parents {
                Ok(())
            } else {
                Err(XcuError::already_exists(path.as_posix()))
            };
        }
        if !parents {
            let parent_ok = Self::parent_key(&key)
                .and_then(|pk| nodes.get(&pk).cloned())
                .map(|n| matches!(n, MemNode::Dir))
                .unwrap_or(false);
            if !parent_ok {
                return Err(XcuError::not_found(Self::parent_key(&key).unwrap_or_default()));
            }
            nodes.insert(key, MemNode::Dir);
            return Ok(());
        }
        let mut current = String::new();
        for part in key.split('/').filter(|p| !p.is_empty()) {
            current.push('/');
            current.push_str(part);
            match nodes.get(&current) {
                Some(MemNode::File(_)) => {
                    return Err(XcuError::new(
                        xcu_core::error::XcuErrorCode::IoError,
                        format!("'{}' is not a directory", current),
                    ));
                }
                Some(MemNode::Dir) => {}
                None => {
                    nodes.insert(current.clone(), MemNode::Dir);
                }
            }
        }
        Ok(())
    }

    fn touch(&self, path: &XPath) -> XcuResult<()> {
        let mut nodes = self.lock();
        let key = Self::key(path);
        match nodes.get(&key) {
            Some(MemNode::File(_)) => Ok(()),
            Some(MemNode::Dir) => Err(XcuError::new(
                xcu_core::error::XcuErrorCode::IoError,
                format!("'{}' is a directory", path.as_posix()),
            )
            .with_path(path.as_posix())),
            None => {
                let parent_ok = Self::parent_key(&key)
                    .and_then(|pk| nodes.get(&pk).cloned())
                    .map(|n| matches!(n, MemNode::Dir))
                    .unwrap_or(false);
                if !parent_ok {
                    return Err(XcuError::not_found(Self::parent_key(&key).unwrap_or_default()));
                }
                nodes.insert(key, MemNode::File(Vec::new()));
                Ok(())
            }
        }
    }

    fn list(&self, path: &XPath) -> XcuResult<Vec<EntryMeta>> {
        let nodes = self.lock();
        let key = Self::key(path);
        match nodes.get(&key) {
            None => Err(XcuError::not_found(path.as_posix())),
            Some(MemNode::File(_)) => Err(XcuError::invalid(format!(
                "'{}' is not a directory",
                path.as_posix()
            ))
            .with_path(path.as_posix())),
            Some(MemNode::Dir) => {
                let prefix = Self::prefix_of(&key);
                let mut metas = Vec::new();
                for (k, v) in nodes.range(prefix.clone()..) {
                    if !k.starts_with(&prefix) {
                        break;
                    }
                    if Self::direct_child(k, &prefix).is_some() {
                        metas.push(Self::meta_for(k, v));
                    }
                }
                Ok(metas)
            }
        }
    }

    fn read(&self, path: &XPath) -> XcuResult<Vec<u8>> {
        let nodes = self.lock();
        let key = Self::key(path);
        match nodes.get(&key) {
            None => Err(XcuError::not_found(path.as_posix())),
            Some(MemNode::File(data)) => Ok(data.clone()),
            Some(MemNode::Dir) => Err(XcuError::new(
                xcu_core::error::XcuErrorCode::IoError,
                format!("'{}' is a directory", path.as_posix()),
            )
            .with_path(path.as_posix())),
        }
    }

    fn write(&self, path: &XPath, data: &[u8], opts: WriteOpts) -> XcuResult<()> {
        let mut nodes = self.lock();
        let key = Self::key(path);
        let parent_ok = Self::parent_key(&key)
            .and_then(|pk| nodes.get(&pk).cloned())
            .map(|n| matches!(n, MemNode::Dir))
            .unwrap_or(false);
        if !parent_ok {
            return Err(XcuError::not_found(Self::parent_key(&key).unwrap_or_default())
                .with_details("destination parent directory does not exist"));
        }

        let existing_kind = nodes.get(&key).map(MemNode::kind);
        match existing_kind {
            Some(EntryKind::Dir) => Err(XcuError::new(
                xcu_core::error::XcuErrorCode::IoError,
                format!("'{}' is a directory", path.as_posix()),
            )
            .with_path(path.as_posix())),
            Some(EntryKind::File) | Some(EntryKind::Symlink) | Some(EntryKind::Other) => {
                let mut merged = match nodes.get(&key) {
                    Some(MemNode::File(d)) if opts.append || !opts.truncate => d.clone(),
                    _ => Vec::new(),
                };
                merged.extend_from_slice(data);
                nodes.insert(key, MemNode::File(merged));
                Ok(())
            }
            None => {
                if !opts.create {
                    return Err(XcuError::not_found(path.as_posix()));
                }
                nodes.insert(key, MemNode::File(data.to_vec()));
                Ok(())
            }
        }
    }

    fn stat(&self, path: &XPath) -> XcuResult<EntryMeta> {
        let nodes = self.lock();
        let key = Self::key(path);
        match nodes.get(&key) {
            None => Err(XcuError::not_found(path.as_posix())),
            Some(node) => Ok(Self::meta_for(&key, node)),
        }
    }

    fn find(&self, root: &XPath, query: &FindQuery) -> XcuResult<Vec<XPath>> {
        let nodes = self.lock();
        let root_key = Self::key(root);
        if !nodes.contains_key(&root_key) {
            return Err(XcuError::not_found(root.as_posix()));
        }
        let prefix = Self::prefix_of(&root_key);
        let max_depth = query.max_depth.unwrap_or(usize::MAX);
        let limit = query.limit.unwrap_or(usize::MAX);

        let mut results: Vec<XPath> = Vec::new();
        for (k, v) in nodes.range(prefix.clone()..) {
            if !k.starts_with(&prefix) || results.len() >= limit {
                break;
            }
            let rest = &k[prefix.len()..];
            let depth = rest.split('/').filter(|p| !p.is_empty()).count();
            let name = match Self::name_of(k).as_str() {
                "/" => continue,
                n => n.to_string(),
            };
            let matches_kind = query.kind.map(|q| q == v.kind()).unwrap_or(true);
            let matches_name = query
                .name_pattern
                .as_deref()
                .map(|p| glob_match(p, &name))
                .unwrap_or(true);
            if depth <= max_depth && matches_kind && matches_name {
                results.push(XPath::parse(k)?);
            }
        }
        results.sort_by(|a, b| a.as_posix().cmp(&b.as_posix()));
        Ok(results)
    }
}
