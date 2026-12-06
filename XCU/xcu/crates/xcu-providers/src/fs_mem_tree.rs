//! Tree-level operations for the in-memory provider: copy / move / delete.
//! Kept separate from `fs_memory.rs` so each file stays reviewable; conflict
//! policies intentionally match `HostFs` line-for-line where observable.

use std::collections::BTreeMap;

use xcu_core::error::{XcuError, XcuResult};
use xcu_core::opts::CopyOpts;
use xcu_core::provider::FilesystemProvider;
use xcu_core::xpath::XPath;

use crate::fs_memory::{MemNode, MemoryFs};

impl MemoryFs {
    pub(crate) fn tree_copy(&self, src: &XPath, dst: &XPath, opts: CopyOpts) -> XcuResult<()> {
        let mut nodes = self.lock();
        let src_key = Self::key(src);
        let node = nodes
            .get(&src_key)
            .cloned()
            .ok_or_else(|| XcuError::not_found(src.as_posix()))?;

        match node {
            MemNode::Dir => {
                if !opts.recursive {
                    return Err(XcuError::invalid(format!(
                        "source '{}' is a directory; copying directories requires --recursive",
                        src.as_posix()
                    ))
                    .with_suggestion("pass -r/--recursive"));
                }
                let dst_is_dir = matches!(nodes.get(&Self::key(dst)), Some(MemNode::Dir));
                let dst_eff = if dst_is_dir && dst.file_name().is_some() {
                    dst.join_str(src.file_name().unwrap_or_default().as_str())?
                } else {
                    dst.clone()
                };
                let dst_key = Self::key(&dst_eff);
                nodes.insert(dst_key.clone(), MemNode::Dir);
                let src_prefix = Self::prefix_of(&src_key);
                let dst_prefix = Self::prefix_of(&dst_key);
                Self::clone_tree(&mut nodes, &src_prefix, &dst_prefix, opts.overwrite)
            }
            MemNode::File(_) => {
                if nodes.contains_key(&Self::key(dst)) && !opts.overwrite {
                    return Err(XcuError::already_exists(dst.as_posix())
                        .with_suggestion("pass --force to overwrite existing files"));
                }
                let data = match nodes.get(&src_key) {
                    Some(MemNode::File(d)) => d.clone(),
                    _ => Vec::new(),
                };
                Self::put_file(&mut nodes, &Self::key(dst), data)?;
                Ok(())
            }
        }
    }

    pub(crate) fn tree_move(&self, src: &XPath, dst: &XPath) -> XcuResult<()> {
        let is_dir_src = {
            let nodes = self.lock();
            matches!(nodes.get(&Self::key(src)), Some(MemNode::Dir))
        };

        // mv-into-directory semantics for files (mirrors HostFs).
        let dst_eff = if !is_dir_src {
            let dst_is_dir = {
                let nodes = self.lock();
                matches!(nodes.get(&Self::key(dst)), Some(MemNode::Dir))
            };
            if dst_is_dir {
                dst.join_str(src.file_name().unwrap_or_default().as_str())?
            } else {
                dst.clone()
            }
        } else {
            dst.clone()
        };

        if src == &dst_eff {
            return Ok(());
        }

        // Deterministic conflict policy (mirrors HostFs pre-checks).
        {
            let nodes = self.lock();
            let dst_key = Self::key(&dst_eff);
            if let Some(existing) = nodes.get(&dst_key) {
                match existing {
                    MemNode::Dir => {
                        if is_dir_src {
                            let prefix = Self::prefix_of(&dst_key);
                            let non_empty = nodes
                                .range(prefix.clone()..)
                                .take_while(|(k, _)| k.starts_with(&prefix))
                                .next()
                                .is_some();
                            if non_empty {
                                return Err(XcuError::already_exists(dst_eff.as_posix())
                                    .with_details("destination directory not empty"));
                            }
                        } else {
                            return Err(XcuError::already_exists(dst_eff.as_posix())
                                .with_details("cannot overwrite a directory with a file"));
                        }
                    }
                    MemNode::File(_) => {
                        if is_dir_src {
                            return Err(XcuError::already_exists(dst_eff.as_posix())
                                .with_details("cannot overwrite a file with a directory"));
                        }
                    }
                }
            }
        }

        self.tree_copy(src, &dst_eff, CopyOpts { overwrite: true, recursive: true })?;
        self.tree_delete(src, true)
    }

    pub(crate) fn tree_delete(&self, path: &XPath, recursive: bool) -> XcuResult<()> {
        let mut nodes = self.lock();
        let key = Self::key(path);
        if !nodes.contains_key(&key) {
            return Err(XcuError::not_found(path.as_posix()));
        }

        let is_file = matches!(nodes.get(&key), Some(MemNode::File(_)));
        if is_file {
            nodes.remove(&key);
            return Ok(());
        }

        let prefix = Self::prefix_of(&key);
        let doomed: Vec<String> = nodes
            .range(prefix.clone()..)
            .take_while(|(k, _)| k.starts_with(&prefix))
            .map(|(k, _)| k.clone())
            .collect();

        if !recursive {
            // Spec §0: deleting a directory ALWAYS requires --recursive,
            // even when it is empty — identical to HostFs behaviour.
            return Err(XcuError::invalid(format!(
                "refusing to delete directory '{}' without --recursive",
                path.as_posix()
            ))
            .with_suggestion("pass -r/--recursive to delete directories")
            .with_path(path.as_posix()));
        }
        for k in doomed {
            nodes.remove(&k);
        }
        nodes.remove(&key);
        Ok(())
    }

    /// Copy every entry under `src_prefix` onto `dst_prefix`.
    fn clone_tree(
        nodes: &mut BTreeMap<String, MemNode>,
        src_prefix: &str,
        dst_prefix: &str,
        overwrite: bool,
    ) -> XcuResult<()> {
        let entries: Vec<(String, MemNode)> = nodes
            .range(src_prefix.to_string()..)
            .take_while(|(k, _)| k.starts_with(src_prefix))
            .map(|(k, v)| (k.clone(), v.clone()))
            .collect();

        for (key, node) in entries {
            let suffix = key[src_prefix.len()..].to_string();
            if suffix.is_empty() {
                continue;
            }
            // Directories first (BTreeMap order guarantees parents before
            // children); files require an explicit-overwrite check.
            if matches!(node, MemNode::File(_))
                && nodes.get(&format!("{}{}", dst_prefix, suffix)).is_some()
                && !overwrite
            {
                return Err(XcuError::already_exists(format!("{}{}", dst_prefix, suffix))
                    .with_suggestion("pass --force to overwrite existing files"));
            }
            nodes.insert(format!("{}{}", dst_prefix, suffix), node);
        }
        Ok(())
    }

    /// Insert a file, enforcing that its parent directory exists — same error
    /// shape as HostFs when the destination parent is missing.
    fn put_file(
        nodes: &mut BTreeMap<String, MemNode>,
        key: &str,
        data: Vec<u8>,
    ) -> XcuResult<()> {
        let parent_ok = Self::parent_key(key)
            .and_then(|pk| nodes.get(&pk).cloned())
            .map(|n| matches!(n, MemNode::Dir))
            .unwrap_or(false);
        if !parent_ok {
            return Err(XcuError::not_found(Self::parent_key(key).unwrap_or_default())
                .with_details("destination parent directory does not exist"));
        }
        nodes.insert(key.to_string(), MemNode::File(data));
        Ok(())
    }
}
