//! Command registry schema (spec §6.1): registry metadata is *data*, not
//! parser side effects. `--help`, `xcu commands` and doc generation
//! (`xcu gen-docs`) all render from these static tables.

/// Bitmask of supported platforms for a command (spec §4).
pub type PlatformMask = u16;

pub mod platforms {
    use super::PlatformMask;

    pub const WINDOWS: PlatformMask = 1 << 0;
    pub const LINUX: PlatformMask = 1 << 1;
    pub const MACOS: PlatformMask = 1 << 2;
    pub const ANDROID: PlatformMask = 1 << 3;
    pub const BSD: PlatformMask = 1 << 4;
    pub const OTHER_UNIX: PlatformMask = 1 << 5;

    pub const ALL: PlatformMask =
        WINDOWS | LINUX | MACOS | ANDROID | BSD | OTHER_UNIX;
    pub const DESKTOP: PlatformMask = WINDOWS | LINUX | MACOS | BSD | OTHER_UNIX;
}

/// Current host platform as a registry name.
pub fn current_platform_name() -> &'static str {
    if cfg!(windows) {
        "windows"
    } else if cfg!(target_os = "macos") {
        "macos"
    } else if cfg!(target_os = "android") {
        "android"
    } else if cfg!(target_os = "linux") {
        "linux"
    } else if cfg!(unix) {
        // FreeBSD / NetBSD / OpenBSD / DragonFly / other unix-like
        "bsd/other-unix"
    } else {
        "unknown"
    }
}

pub fn current_platform_mask() -> PlatformMask {
    if cfg!(windows) {
        platforms::WINDOWS
    } else if cfg!(target_os = "macos") {
        platforms::MACOS
    } else if cfg!(target_os = "android") {
        platforms::ANDROID
    } else if cfg!(target_os = "linux") {
        platforms::LINUX
    } else if cfg!(unix) {
        platforms::BSD | platforms::OTHER_UNIX
    } else {
        0
    }
}

/// Support tier of the current platform per spec §4.1.
pub fn current_platform_tier() -> &'static str {
    match current_platform_name() {
        "windows" | "linux" => {
            // Tier 1 is arch-qualified in CI; report the OS-level tier here.
            "tier1"
        }
        "macos" => "tier1",
        "android" => "tier2",
        _ => "tier3",
    }
}

/// Bitmask of required runtime permissions (spec §6/§21).
pub type PermissionMask = u8;

pub mod perms {
    use super::PermissionMask;

    pub const NONE: PermissionMask = 0;
    pub const FS_READ: PermissionMask = 1 << 0;
    pub const FS_WRITE: PermissionMask = 1 << 1;
    pub const ENV_READ: PermissionMask = 1 << 2;
    pub const ENV_WRITE: PermissionMask = 1 << 3;
    pub const PROCESS: PermissionMask = 1 << 4;
    pub const NETWORK: PermissionMask = 1 << 5;

    pub fn describe(mask: PermissionMask) -> String {
        let mut parts: Vec<&str> = Vec::new();
        if mask & FS_READ != 0 { parts.push("fs-read"); }
        if mask & FS_WRITE != 0 { parts.push("fs-write"); }
        if mask & ENV_READ != 0 { parts.push("env-read"); }
        if mask & ENV_WRITE != 0 { parts.push("env-write"); }
        if mask & PROCESS != 0 { parts.push("process"); }
        if mask & NETWORK != 0 { parts.push("network"); }
        if parts.is_empty() { parts.push("none"); }
        parts.join("+")
    }
}

#[derive(Debug, Clone, Copy)]
pub struct ArgSpec {
    pub name: &'static str,
    pub description: &'static str,
    pub required: bool,
    pub variadic: bool,
}

#[derive(Debug, Clone, Copy)]
pub struct OptionSpec {
    pub long: &'static str,
    pub short: Option<char>,
    pub takes_value: bool,
    pub value_hint: &'static str,
    pub default: Option<&'static str>,
    pub description: &'static str,
}

impl OptionSpec {
    pub const fn flag(long: &'static str, short: Option<char>, description: &'static str) -> Self {
        Self { long, short, takes_value: false, value_hint: "", default: None, description }
    }

    pub const fn value(
        long: &'static str,
        short: Option<char>,
        hint: &'static str,
        default: Option<&'static str>,
        description: &'static str,
    ) -> Self {
        Self { long, short, takes_value: true, value_hint: hint, default, description }
    }
}

/// Registry entry for one command. All fields are compile-time data so help,
/// JSON output and generated docs can never drift apart (spec §30).
#[derive(Debug, Clone, Copy)]
pub struct CommandSpec {
    pub name: &'static str,
    pub aliases: &'static [&'static str],
    pub description: &'static str,
    pub args: &'static [ArgSpec],
    pub options: &'static [OptionSpec],
    pub platforms: PlatformMask,
    pub permissions: PermissionMask,
    pub exit_codes: &'static [(i32, &'static str)],
    pub examples: &'static [&'static str],
}

impl CommandSpec {
    pub fn matches(&self, token: &str) -> bool {
        token == self.name || self.aliases.contains(&token)
    }

    pub fn supports_current_platform(&self) -> bool {
        self.platforms & current_platform_mask() != 0
    }

    /// One-line usage string, e.g. `xcu cp [options] <source>... <destination>`.
    pub fn signature(&self) -> String {
        let mut s = format!("xcu {}", self.name);
        if !self.options.is_empty() {
            s.push_str(" [options]");
        }
        for a in self.args {
            let rendered = if a.variadic {
                format!("<{}>...", a.name)
            } else if a.required {
                format!("<{}>", a.name)
            } else {
                format!("[{}]", a.name)
            };
            s.push(' ');
            s.push_str(&rendered);
        }
        s
    }

    /// Full `--help` rendering derived purely from registry data.
    pub fn help_text(&self) -> String {
        let mut out = String::new();
        out.push_str(&self.signature());
        out.push('\n');
        out.push_str(self.description);
        out.push('\n');
        if !self.aliases.is_empty() {
            out.push_str(&format!("aliases: {}\n", self.aliases.join(", ")));
        }
        if !self.args.is_empty() {
            out.push_str("\narguments:\n");
            for a in self.args {
                out.push_str(&format!(
                    "  {:<14} {}{}\n",
                    a.name,
                    if a.required { "(required) " } else { "" },
                    a.description
                ));
            }
        }
        if !self.options.is_empty() {
            out.push_str("\noptions:\n");
            for o in self.options {
                let mut left = String::from("  ");
                match o.short {
                    Some(c) => left.push_str(&format!("-{}, --{}", c, o.long)),
                    None => left.push_str(&format!("    --{}", o.long)),
                }
                if o.takes_value {
                    left.push_str(&format!(" <{}>", o.value_hint));
                    if let Some(d) = o.default {
                        left.push_str(&format!(" (default: {})", d));
                    }
                }
                out.push_str(&format!("{:<34} {}\n", left, o.description));
            }
        }
        if !self.exit_codes.is_empty() {
            out.push_str("\nexit codes:\n");
            for (code, meaning) in self.exit_codes {
                out.push_str(&format!("  {:<3} {}\n", code, meaning));
            }
        }
        if !self.examples.is_empty() {
            out.push_str("\nexamples:\n");
            for e in self.examples {
                out.push_str(&format!("  $ {}\n", e));
            }
        }
        out
    }
}
