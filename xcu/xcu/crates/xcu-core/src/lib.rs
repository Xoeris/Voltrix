//! xcu-core — foundation types for XCU (Xalme Command Utilities).
//!
//! This crate is intentionally platform-neutral: it defines the error system,
//! exit codes, `XPath`, provider traits, the registry schema and the stable
//! JSON envelope. Platform branching lives in `xcu-providers` (§12 of the spec).

pub mod envelope;
pub mod error;
pub mod exit;
pub mod glob;
pub mod locations;
pub mod meta;
pub mod opts;
pub mod provider;
pub mod registry;
pub mod xpath;

pub use envelope::{Envelope, ErrorDto};
pub use error::{XcuError, XcuErrorCode, XcuResult};
pub use meta::{EntryKind, EntryMeta};
pub use registry::{ArgSpec, CommandSpec, OptionSpec};
pub use xpath::XPath;

/// XCU version, shared across the workspace.
pub const VERSION: &str = env!("CARGO_PKG_VERSION");
