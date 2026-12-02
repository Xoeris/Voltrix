//! `XPath` — structured path type (spec §15.1).
//!
//! Stores components internally instead of a raw OS string so normalization,
//! comparison and cross-platform serialization are well-defined. Conversion to
//! the host's native path type happens only at the provider boundary
//! (`to_host`). Both `xcu ls ~/Documents` and `xcu ls %USERPROFILE%` resolve
//! through this same code path via [`expand_path`].

use std::fmt;

use crate::error::{XcuError, XcuResult};

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Component {
    Normal(String),
    ParentDir,
}

impl Component {
    pub fn as_str(&self) -> &str {
        match self {
            Self::Normal(n) => n.as_str(),
            Self::ParentDir => "..",
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct XPath {
    pub(crate) drive: Option<char>,
    pub(crate) unc: bool,
    pub(crate) absolute: bool,
    pub(crate) comps: Vec<Component>,
}

impl XPath {
    /// Parse and normalize any host path. Accepts `/` and `\` separators,
    /// Windows drive letters (`C:/...`), UNC prefixes (`//server/share`) and
    /// relative segments including `.` / `..`.
    ///
    /// Documented deviation: `C:name` is treated as drive-absolute (`C:/name`)
    /// rather than drive-relative, keeping semantics deterministic.
    pub fn parse(input: &str) -> XcuResult<Self> {
        if input.contains('\0') {
            return Err(XcuError::invalid("path contains NUL byte"));
        }
        let slashed = input.replace('\\', "/");
        let mut rest = slashed.as_str();
        let mut drive = None;
        let mut unc = false;
        let mut absolute = false;

        if rest.starts_with("//") {
            unc = true;
            absolute = true;
            rest = rest.trim_start_matches('/');
        } else {
            let bytes = rest.as_bytes();
            if bytes.len() >= 2 && bytes[1] == b':' && bytes[0].is_ascii_alphabetic() {
                drive = Some((bytes[0] as char).to_ascii_uppercase());
                rest = &rest[2..];
                absolute = true;
                rest = rest.trim_start_matches('/');
            } else if let Some(stripped) = rest.strip_prefix('/') {
                absolute = true;
                rest = stripped;
            }
        }

        // Normalize: drop ".", collapse "name/../", keep leading "../" only
        // for relative paths, ignore ".." at an absolute root.
        let mut comps: Vec<Component> = Vec::new();
        for part in rest.split('/').filter(|p| !p.is_empty()) {
            match part {
                "." => {}
                ".." => match comps.last() {
                    Some(Component::Normal(_)) => {
                        comps.pop();
                    }
                    _ if absolute || unc => {}
                    _ => comps.push(Component::ParentDir),
                },
                other => comps.push(Component::Normal(other.to_string())),
            }
        }

        Ok(Self { drive, unc, absolute, comps })
    }

    pub fn root() -> Self {
        Self { drive: None, unc: false, absolute: true, comps: Vec::new() }
    }

    pub fn current_directory() -> XcuResult<Self> {
        let cwd =
            std::env::current_dir().map_err(|e| XcuError::from(e).with_details("cwd unavailable"))?;
        Self::parse(&cwd.to_string_lossy())
    }

    pub fn home() -> XcuResult<Self> {
        let home = std::env::var("HOME")
            .or_else(|_| std::env::var("USERPROFILE"))
            .map_err(|_| XcuError::new(crate::error::XcuErrorCode::NotFound, "cannot resolve home directory (HOME/USERPROFILE unset)").with_suggestion("set HOME or USERPROFILE"))?;
        Self::parse(&home)
    }

    pub fn is_absolute(&self) -> bool {
        self.absolute || self.unc || self.drive.is_some()
    }

    pub fn components(&self) -> &[Component] {
        &self.comps
    }

    /// Join with a relative path; an absolute/drive-qualified `other` replaces
    /// `self` entirely.
    pub fn join(&self, other: &XPath) -> XPath {
        if other.is_absolute() || other.drive.is_some() {
            return other.clone();
        }
        let mut out = self.clone();
        out.comps.extend(other.comps.iter().cloned());
        out.normalize_relative_tail();
        out
    }

    /// Parse-and-join convenience for string fragments like `.xcu` or `data`.
    pub fn join_str(&self, rel: &str) -> XcuResult<XPath> {
        Ok(self.join(&XPath::parse(rel)?))
    }

    fn normalize_relative_tail(&mut self) {
        if self.is_absolute() {
            // Absolute paths cannot start with ".."
            while matches!(self.comps.first(), Some(Component::ParentDir)) {
                self.comps.remove(0);
            }
        }
    }

    pub fn parent(&self) -> Option<XPath> {
        if self.comps.is_empty() {
            return None;
        }
        let mut out = self.clone();
        out.comps.pop();
        Some(out)
    }

    pub fn file_name(&self) -> Option<String> {
        match self.comps.last() {
            Some(Component::Normal(n)) => Some(n.clone()),
            _ => None,
        }
    }

    pub fn extension(&self) -> Option<String> {
        let name = self.file_name()?;
        let dot = name.rfind('.')?;
        if dot == 0 {
            return None;
        }
        Some(name[dot + 1..].to_ascii_lowercase())
    }

    /// Canonical display form (POSIX style): used in JSON output, comparisons
    /// and as the internal key format of the in-memory provider.
    pub fn as_posix(&self) -> String {
        let body = self.body("/");
        if self.unc {
            format!("//{}", body)
        } else if let Some(d) = self.drive {
            if body.is_empty() {
                format!("{}:/", d)
            } else {
                format!("{}:/{}", d, body)
            }
        } else if self.absolute {
            format!("/{}", body)
        } else if body.is_empty() {
            ".".to_string()
        } else {
            body
        }
    }

    /// Render using the host's separator conventions (provider boundary).
    pub fn to_host(&self) -> String {
        #[cfg(windows)]
        {
            let body = self.body("\\");
            if self.unc {
                format!("\\\\{}", body.replace('/', "\\"))
            } else if let Some(d) = self.drive {
                if body.is_empty() {
                    format!("{}:\\", d)
                } else {
                    format!("{}:\\{}", d, body)
                }
            } else if self.absolute {
                format!("\\{}", body)
            } else if body.is_empty() {
                ".".to_string()
            } else {
                body
            }
        }
        #[cfg(not(windows))]
        {
            // A Windows-flavored path on unix loses its drive prefix.
            if self.unc || self.absolute {
                format!("/{}", self.body("/"))
            } else {
                let b = self.body("/");
                if b.is_empty() { ".".to_string() } else { b }
            }
        }
    }

    fn body(&self, sep: &str) -> String {
        self.comps
            .iter()
            .map(Component::as_str)
            .collect::<Vec<_>>()
            .join(sep)
    }
}

impl fmt::Display for XPath {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&self.as_posix())
    }
}

fn valid_var_name(s: &str) -> bool {
    !s.is_empty() && s.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'_')
}

/// Expand `%VAR%`, `$VAR`, `${VAR}` tokens. Unknown variables are left as-is.
pub fn expand_vars(input: &str, lookup: &dyn Fn(&str) -> Option<String>) -> String {
    let cs: Vec<char> = input.chars().collect();
    let mut out = String::with_capacity(input.len());
    let mut i = 0usize;

    while i < cs.len() {
        match cs[i] {
            '$' => {
                if i + 1 < cs.len() && cs[i + 1] == '{' {
                    // ${NAME}
                    match cs[i + 2..].iter().position(|&c| c == '}') {
                        Some(close) => {
                            let name: String = cs[i + 2..i + 2 + close].iter().collect();
                            if valid_var_name(&name) {
                                match lookup(&name) {
                                    Some(v) => out.push_str(&v),
                                    None => out.extend(cs[i..=i + 2 + close].iter()),
                                }
                                i += 3 + close;
                            } else {
                                out.push('$');
                                i += 1;
                            }
                        }
                        None => {
                            out.push('$');
                            i += 1;
                        }
                    }
                } else {
                    // $NAME
                    let mut j = i + 1;
                    while j < cs.len() && (cs[j].is_ascii_alphanumeric() || cs[j] == '_') {
                        j += 1;
                    }
                    if j > i + 1 {
                        let name: String = cs[i + 1..j].iter().collect();
                        match lookup(&name) {
                            Some(v) => out.push_str(&v),
                            None => out.extend(cs[i..j].iter()),
                        }
                        i = j;
                    } else {
                        out.push('$');
                        i += 1;
                    }
                }
            }
            '%' => {
                // %VAR%
                match cs[i + 1..].iter().position(|&c| c == '%') {
                    Some(close) => {
                        let name: String = cs[i + 1..i + 1 + close].iter().collect();
                        if valid_var_name(&name) {
                            match lookup(&name) {
                                Some(v) => out.push_str(&v),
                                None => out.extend(cs[i..=i + 1 + close].iter()),
                            }
                            i += 2 + close;
                        } else {
                            out.push('%');
                            i += 1;
                        }
                    }
                    None => {
                        out.push('%');
                        i += 1;
                    }
                }
            }
            other => {
                out.push(other);
                i += 1;
            }
        }
    }
    out
}

/// Full path-input expansion: environment variables plus a leading `~`
/// resolved against HOME/USERPROFILE (spec §15).
pub fn expand_path(raw: &str, lookup: &dyn Fn(&str) -> Option<String>) -> XcuResult<String> {
    let expanded = expand_vars(raw, lookup);
    if expanded == "~" || expanded.starts_with("~/") || expanded.starts_with("~\\") {
        let home = lookup("HOME")
            .filter(|h| !h.is_empty())
            .or_else(|| lookup("USERPROFILE").filter(|h| !h.is_empty()))
            .ok_or_else(|| {
                XcuError::invalid("cannot expand '~': HOME/USERPROFILE not set")
                    .with_suggestion("pass an explicit path instead of '~'")
            })?;
        let rest = &expanded[1..];
        return Ok(format!(
            "{}{}",
            home.trim_end_matches(['\\', '/']),
            rest.replace('\\', "/")
        ));
    }
    Ok(expanded)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parse_normalize() {
        assert_eq!(XPath::parse("a/b/../c").unwrap().as_posix(), "a/c");
        assert_eq!(XPath::parse("./x").unwrap().as_posix(), "x");
        assert_eq!(XPath::parse("..").unwrap().as_posix(), "..");
        assert_eq!(XPath::parse("../..").unwrap().as_posix(), "../..");
        assert_eq!(XPath::parse("/../x").unwrap().as_posix(), "/x");
        assert_eq!(XPath::parse("").unwrap().as_posix(), ".");
        assert_eq!(
            XPath::parse("c:\\Users\\test\\file.txt").unwrap().as_posix(),
            "C:/Users/test/file.txt"
        );
        assert_eq!(
            XPath::parse("//server/share/x").unwrap().as_posix(),
            "//server/share/x"
        );
        assert_eq!(XPath::parse("/a/b/").unwrap().as_posix(), "/a/b");
    }

    #[test]
    fn join_and_parent() {
        let base = XPath::parse("/base").unwrap();
        let joined = base.join_str("sub/file.txt").unwrap();
        assert_eq!(joined.as_posix(), "/base/sub/file.txt");
        assert_eq!(joined.parent().unwrap().as_posix(), "/base/sub");
        assert_eq!(joined.file_name().unwrap(), "file.txt");
        assert_eq!(joined.extension().unwrap(), "txt");

        let abs = XPath::parse("/elsewhere").unwrap();
        assert_eq!(base.join(&abs).as_posix(), "/elsewhere");

        assert!(XPath::root().parent().is_none());
    }

    #[test]
    fn equality_after_normalization() {
        assert_eq!(
            XPath::parse("/a/b/../b/c/./").unwrap(),
            XPath::parse("/a/b/c").unwrap()
        );
    }

    #[test]
    fn var_and_tilde_expansion() {
        let env = |k: &str| -> Option<String> {
            match k {
                "USERPROFILE" | "HOME" => Some("C:\\Users\\t".to_string()),
                "PROJ" => Some("myproj".to_string()),
                _ => None,
            }
        };
        assert_eq!(
            expand_path("%USERPROFILE%/docs", &env).unwrap(),
            "C:\\Users\\t/docs"
        );
        assert_eq!(expand_path("$PROJ/src", &env).unwrap(), "myproj/src");
        assert_eq!(expand_path("${PROJ}/src", &env).unwrap(), "myproj/src");
        assert_eq!(
            expand_path("~/Documents", &env).unwrap(),
            "C:\\Users\\t/Documents"
        );
        assert_eq!(expand_path("~", &env).unwrap(), "C:\\Users\\t");
        assert_eq!(expand_path("$NOPE/x", &env).unwrap(), "$NOPE/x");
    }

    #[test]
    fn rejects_nul() {
        assert!(XPath::parse("bad\0path").is_err());
    }
}
