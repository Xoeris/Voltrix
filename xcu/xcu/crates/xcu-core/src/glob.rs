//! Tiny wildcard matcher used by `xcu find --name` and the in-memory provider.
//!
//! Supports `*` (any sequence, including `/`), `?` (any single character).
//! Matching is ASCII case-insensitive so patterns behave consistently across
//! case-sensitive and case-insensitive filesystems.

pub fn glob_match(pattern: &str, text: &str) -> bool {
    let p = pattern.as_bytes();
    let t = text.as_bytes();
    let mut pi = 0usize;
    let mut ti = 0usize;
    let mut star: Option<usize> = None;
    let mut mark = 0usize;

    while ti < t.len() {
        if pi < p.len() && (p[pi] == b'?' || p[pi].eq_ignore_ascii_case(&t[ti])) {
            pi += 1;
            ti += 1;
        } else if pi < p.len() && p[pi] == b'*' {
            star = Some(pi);
            mark = ti;
            pi += 1;
        } else if let Some(sp) = star {
            pi = sp + 1;
            mark += 1;
            ti = mark;
        } else {
            return false;
        }
    }
    while pi < p.len() && p[pi] == b'*' {
        pi += 1;
    }
    pi == p.len()
}

#[cfg(test)]
mod tests {
    use super::glob_match as m;

    #[test]
    fn basic() {
        assert!(m("*.txt", "a.txt"));
        assert!(m("*.TXT", "notes.txt"));
        assert!(m("x?y", "xay"));
        assert!(!m("x?y", "xabcy"));
        assert!(m("*", "anything/with/slashes"));
        assert!(!m("a*", "b"));
        assert!(m("a*b*c", "a-x-b-y-c"));
        assert!(!m("a*b*c", "a-x-b-y"));
        assert!(m("", ""));
        assert!(!m("", "x"));
    }
}
