//! Host filesystem provider: real `std::fs` implementation of
//! `FilesystemProvider` with XCU-defined semantics identical on every
//! platform (spec §0, §27, §32).

use std::fs::{self, File, OpenOptions};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};

use xcu_core::error::{XcuError, XcuErrorCode, XcuResult};
use xcu_core::meta::{EntryKind, EntryMeta};
use xcu_core::opts::{CopyOpts, FindQuery, WriteOpts};
use xcu_core::provider::FilesystemProvider;
use xcu_core::glob::glob_match;
use xcu_core::XPath;

pub struct HostFs;

impl HostFs {
    pub fn new() -> Self {
        HostFs
    }
}

impl Default for HostFs {
    fn default() -> Self {
        Self::new()
    }
}

fn host_path(x: &XPath) -> PathBuf {
    PathBuf::from(x.to_host())
}

fn mtime_unix(m: &fs::Metadata) -> Option<i64> {
    m.modified()
        .ok()
        .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
        .map(|d| d.as_secs() as i64)
}

fn is_hidden(hp: &Path, name: &str) -> bool {
    if name.starts_with('.') {
        return true;
    }
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        if let Ok(md) = fs::symlink_metadata(hp) {
            return md.file_attributes() & 0x2 != 0;
        }
    }
    #[cfg(not(windows))]
    {
        let _ = hp;
    }
    false
}

fn make_meta(xp: XPath) -> XcuResult<EntryMeta> {
    let hp = host_path(&xp);
    let sym = fs::symlink_metadata(&hp)?;
    let is_link = sym.file_type().is_symlink();
    let kind = if is_link {
        EntryKind::Symlink
    } else if sym.is_dir() {
        EntryKind::Dir
    } else {
        EntryKind::File
    };

    // Follow symlinks for size/mtime of the target when possible.
    let (size_bytes, modified_unix) = if is_link {
        match fs::metadata(&hp) {
            Ok(m) => (m.len(), mtime_unix(&m)),
            Err(_) => (sym.len(), mtime_unix(&sym)),
        }
    } else {
        (sym.len(), mtime_unix(&sym))
    };

    let name = xp.file_name().unwrap_or_else(|| xp.as_posix());
    Ok(EntryMeta {
        readonly: sym.permissions().readonly(),
        hidden: is_hidden(&hp, &name),
        name,
        path: xp.as_posix(),
        kind,
        size_bytes,
        modified_unix,
    })
}

fn ensure_parent_exists(dst: &XPath) -> XcuResult<()> {
    if let Some(parent) = dst.parent() {
        if !host_path(&parent).as_path().exists() {
            return Err(XcuError::not_found(parent.as_posix())
                .with_details("destination parent directory does not exist"));
        }
    }
    Ok(())
}

fn copy_file(src_hp: &Path, dst: &XPath, overwrite: bool) -> XcuResult<()> {
    let dst_hp = host_path(dst);
    if fs::symlink_metadata(&dst_hp).is_ok() && !overwrite {
        return Err(XcuError::already_exists(dst.as_posix())
            .with_suggestion("pass --force to overwrite existing files"));
    }
    ensure_parent_exists(dst)?;
    fs::copy(src_hp, &dst_hp)?;
    Ok(())
}

fn copy_dir_walk(
    provider: &HostFs,
    src: &XPath,
    dst: &XPath,
    opts: CopyOpts,
) -> XcuResult<()> {
    fs::create_dir_all(host_path(dst))?;
    for meta in provider.list(src)? {
        let child_src = src.join_str(&meta.name)?;
        let child_dst = dst.join_str(&meta.name)?;
        match meta.kind {
            EntryKind::Dir => copy_dir_walk(provider, &child_src, &child_dst, opts)?,
            EntryKind::Symlink => {
                return Err(XcuError::not_supported(format!(
                    "copying symlinks is not supported in v0.1: {}",
                    meta.path
                )))
            }
            _ => copy_file(&host_path(&child_src), &child_dst, opts.overwrite)?,
        }
    }
    Ok(())
}

impl FilesystemProvider for HostFs {
    fn copy(&self, src: &XPath, dst: &XPath, opts: CopyOpts) -> XcuResult<()> {
        let src_hp = host_path(src);
        let smd = fs::symlink_metadata(&src_hp)?;
        if smd.file_type().is_symlink() {
            return Err(XcuError::not_supported(format!(
                "copying symlinks is not supported in v0.1: {}",
                src.as_posix()
            )));
        }

        if smd.is_dir() {
            if !opts.recursive {
                return Err(XcuError::invalid(format!(
                    "source '{}' is a directory; copying directories requires --recursive",
                    src.as_posix()
                ))
                .with_suggestion("pass -r/--recursive"));
            }
            // cp -r semantics: into an existing directory, else replace it.
            let dst_eff = if fs::metadata(host_path(dst)).map(|m| m.is_dir()).unwrap_or(false)
                && dst.file_name().is_some()
            {
                dst.join_str(src.file_name().unwrap().as_str())?
            } else {
                dst.clone()
            };
            copy_dir_walk(self, src, &dst_eff, opts)
        } else {
            // Deliberate deviation from GNU cp: the destination parent must
            // already exist (predictable, no accidental deep trees).
            copy_file(&src_hp, dst, opts.overwrite)
        }
    }

    fn r#move(&self, src: &XPath, dst: &XPath) -> XcuResult<()> {
        let src_hp = host_path(src);
        let smd = fs::symlink_metadata(&src_hp)?;
        let is_dir_src = smd.is_dir() && !smd.file_type().is_symlink();

        // mv-into-directory semantics when destination is an existing dir.
        let dst_eff = if !is_dir_src {
            match fs::metadata(host_path(dst)) {
                Ok(m) if m.is_dir() => dst.join_str(src.file_name().unwrap_or_default().as_str())?,
                _ => dst.clone(),
            }
        } else {
            dst.clone()
        };

        if src == &dst_eff {
            return Ok(());
        }

        let shp = host_path(src);
        let dhp = host_path(&dst_eff);
        match fs::rename(&shp, &dhp) {
            Ok(()) => Ok(()),
            Err(e) => {
                let cross_device =
                    matches!(e.raw_os_error(), Some(18) | Some(17)); // EXDEV / ERROR_NOT_SAME_DEVICE
                if cross_device {
                    if is_dir_src {
                        self.copy(
                            src,
                            &dst_eff,
                            CopyOpts { overwrite: true, recursive: true },
                        )?;
                        self.delete(src, true)
                    } else {
                        self.copy(
                            src,
                            &dst_eff,
                            CopyOpts { overwrite: true, recursive: false },
                        )?;
                        self.delete(src, false)
                    }
                } else {
                    Err(XcuError::from(e).with_path(dst_eff.as_posix()))
                }
            }
        }
    }

    fn delete(&self, path: &XPath, recursive: bool) -> XcuResult<()> {
        let hp = host_path(path);
        let sym = fs::symlink_metadata(&hp)?;

        if sym.file_type().is_symlink() {
            // Directory symlinks on Windows need remove_dir.
            let target_is_dir =
                fs::metadata(&hp).map(|m| m.is_dir()).unwrap_or(false);
            if cfg!(windows) && target_is_dir {
                fs::remove_dir(&hp)?;
            } else {
                fs::remove_file(&hp)?;
            }
            return Ok(());
        }

        if sym.is_file() {
            fs::remove_file(&hp)?;
            return Ok(());
        }

        // Directory: --recursive is mandatory everywhere (spec §0).
        if !recursive {
            return Err(XcuError::invalid(format!(
                "refusing to delete directory '{}' without --recursive",
                path.as_posix()
            ))
            .with_suggestion("pass -r/--recursive to delete directories")
            .with_path(path.as_posix()));
        }
        fs::remove_dir_all(&hp)?;
        Ok(())
    }

    fn mkdir(&self, path: &XPath, parents: bool) -> XcuResult<()> {
        let hp = host_path(path);
        if parents {
            fs::create_dir_all(&hp)?;
        } else {
            fs::create_dir(&hp)?;
        }
        Ok(())
    }

    fn touch(&self, path: &XPath) -> XcuResult<()> {
        let hp = host_path(path);
        if fs::symlink_metadata(&hp).is_ok() {
            let f = OpenOptions::new().append(true).open(&hp)?;
            f.set_modified(SystemTime::now())?;
        } else {
            File::create(&hp)?;
        }
        Ok(())
    }

    fn list(&self, path: &XPath) -> XcuResult<Vec<EntryMeta>> {
        let hp = host_path(path);
        let sym = fs::symlink_metadata(&hp)?;
        if !sym.is_dir() {
            return Err(XcuError::invalid(format!(
                "'{}' is not a directory",
                path.as_posix()
            ))
            .with_path(path.as_posix()));
        }
        let mut metas = Vec::new();
        for entry in fs::read_dir(&hp)? {
            let entry = entry?;
            let name = entry.file_name().to_string_lossy().to_string();
            let child = path.join_str(&name)?;
            match make_meta(child) {
                Ok(m) => metas.push(m),
                // Entry vanished mid-listing: skip instead of failing.
                Err(e) if e.code == XcuErrorCode::NotFound => continue,
                Err(e) => return Err(e),
            }
        }
        metas.sort_by(|a, b| a.name.to_lowercase().cmp(&b.name.to_lowercase()));
        Ok(metas)
    }

    fn read(&self, path: &XPath) -> XcuResult<Vec<u8>> {
        let hp = host_path(path);
        let sym = fs::symlink_metadata(&hp)?;
        if !sym.file_type().is_symlink() && sym.is_dir() {
            return Err(XcuError::new(
                XcuErrorCode::IoError,
                format!("'{}' is a directory", path.as_posix()),
            )
            .with_path(path.as_posix()));
        }
        fs::read(&hp).map_err(XcuError::from)
    }

    fn write(&self, path: &XPath, data: &[u8], opts: WriteOpts) -> XcuResult<()> {
        let hp = host_path(path);
        let mut file = OpenOptions::new()
            .write(true)
            .create(opts.create)
            .truncate(opts.truncate && !opts.append)
            .append(opts.append)
            .open(&hp)?;
        file.write_all(data)?;
        Ok(())
    }

    fn stat(&self, path: &XPath) -> XcuResult<EntryMeta> {
        make_meta(path.clone())
    }

    fn find(&self, root: &XPath, query: &FindQuery) -> XcuResult<Vec<XPath>> {
        let max_depth = query.max_depth.unwrap_or(usize::MAX);
        let limit = query.limit.unwrap_or(usize::MAX);
        let mut results: Vec<XPath> = Vec::new();
        let mut stack: Vec<(XPath, usize)> = vec![(root.clone(), 0)];

        while let Some((dir, depth)) = stack.pop() {
            let mut children = self.list(&dir)?;
            // Deterministic depth-first order.
            children.sort_by(|a, b| a.name.cmp(&b.name));
            for meta in children {
                let child = dir.join_str(&meta.name)?;
                let matches_kind =
                    query.kind.map(|k| k == meta.kind).unwrap_or(true);
                let matches_name = query
                    .name_pattern
                    .as_deref()
                    .map(|p| glob_match(p, &meta.name))
                    .unwrap_or(true);
                if matches_kind && matches_name {
                    results.push(child.clone());
                    if results.len() >= limit {
                        return Ok(results);
                    }
                }
                if meta.kind == EntryKind::Dir && depth + 1 <= max_depth {
                    stack.push((child, depth + 1));
                }
            }
        }
        results.sort_by(|a, b| a.as_posix().cmp(&b.as_posix()));
        Ok(results)
    }
}
