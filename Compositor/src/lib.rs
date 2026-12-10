#![warn(rust_2018_idioms)]
#![allow(clippy::collapsible_match)]
// If no backend is enabled, a large portion of the codebase is unused.
// So silence this useless warning for the CI.
#![cfg_attr(
    not(any(feature = "winit", feature = "x11", feature = "udev")),
    allow(dead_code, unused_imports)
)]

#[cfg(any(feature = "udev", feature = "xwayland"))]
pub mod audio_guard;
pub mod mode_transition;
pub mod cursor;
pub mod drawing;
pub mod focus;
pub mod input_handler;
pub mod log_writer;
#[cfg(feature = "libei")]
pub mod libei;
pub mod gpu_blur;
pub mod render;
pub mod shell;
pub mod stall_watchdog;
pub mod state;
#[cfg(feature = "udev")]
pub mod udev;
#[cfg(feature = "winit")]
pub mod winit;
#[cfg(feature = "x11")]
pub mod x11;

pub use state::{AnvilState, ClientState};
pub static RESTART_REQUESTED: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);

type LogFilterHandle = tracing_subscriber::reload::Handle<tracing_subscriber::EnvFilter, tracing_subscriber::Registry>;
static LOG_FILTER: std::sync::OnceLock<LogFilterHandle> = std::sync::OnceLock::new();

pub fn init_logging() {
    use tracing_subscriber::prelude::*;
    let initial = if std::env::var_os("VOLTRIX_DEVELOPER_MODE").is_some() {
        tracing_subscriber::EnvFilter::new("trace")
    } else {
        tracing_subscriber::EnvFilter::try_from_default_env()
            .unwrap_or_else(|_| tracing_subscriber::EnvFilter::new("info"))
    };
    let (filter, handle) = tracing_subscriber::reload::Layer::new(initial);
    let _ = LOG_FILTER.set(handle);
    tracing_subscriber::registry()
        .with(filter)
        .with(tracing_subscriber::fmt::layer().compact().with_writer(|| log_writer::QueuedWriter))
        .init();
}

pub fn set_developer_logging(enabled: bool) -> bool {
    LOG_FILTER.get().is_some_and(|handle| {
        let filter = if enabled { "trace" } else { "info" };
        handle.reload(tracing_subscriber::EnvFilter::new(filter)).is_ok()
    })
}
