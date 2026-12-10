static POSSIBLE_BACKENDS: &[&str] = &[
    #[cfg(feature = "winit")]
    "--winit / --nested : Run Voltrix inside another desktop for safe testing.",
    #[cfg(feature = "udev")]
    "--tty-udev / --session : Run Voltrix as the active Linux display session.",
    #[cfg(feature = "x11")]
    "--x11 : Run Voltrix inside an X11 desktop.",
];

#[cfg(feature = "profile-with-tracy-mem")]
#[global_allocator]
static GLOBAL: profiling::tracy_client::ProfiledAllocator<std::alloc::System> =
    profiling::tracy_client::ProfiledAllocator::new(std::alloc::System, 10);

// Allow in this function because of existing usage
#[allow(clippy::uninlined_format_args)]
fn main() {
    voltrix_compositor::init_logging();

    #[cfg(feature = "profile-with-tracy")]
    profiling::tracy_client::Client::start();

    profiling::register_thread!("Main Thread");

    #[cfg(feature = "profile-with-puffin")]
    let _server = puffin_http::Server::new(&format!("0.0.0.0:{}", puffin_http::DEFAULT_PORT)).unwrap();
    #[cfg(feature = "profile-with-puffin")]
    profiling::puffin::set_scopes_on(true);

    let arg = ::std::env::args().nth(1);
    match arg.as_ref().map(|s| &s[..]) {
        #[cfg(feature = "winit")]
        Some("--winit") | Some("--nested") => {
            tracing::info!("Starting Voltrix with nested Winit backend");
            voltrix_compositor::winit::run_winit();
        }
        #[cfg(feature = "udev")]
        Some("--tty-udev") | Some("--session") => {
            tracing::info!("Starting Voltrix as the active display session");
            voltrix_compositor::udev::run_udev();
        }
        #[cfg(feature = "x11")]
        Some("--x11") => {
            tracing::info!("Starting Voltrix with X11 backend");
            voltrix_compositor::x11::run_x11();
        }
        Some(other) => {
            tracing::error!("Unknown backend: {}", other);
        }
        None => {
            #[allow(clippy::disallowed_macros)]
            {
                println!("USAGE: voltrix-compositor --backend");
                println!();
                println!("Possible backends are:");
                for b in POSSIBLE_BACKENDS {
                    println!("\t{b}");
                }
            }
        }
    }
    if voltrix_compositor::RESTART_REQUESTED.load(std::sync::atomic::Ordering::SeqCst) {
        use std::os::unix::process::CommandExt;
        // Backend state has dropped and released its seat/sockets before exec.
        let executable = std::env::current_exe().expect("Cannot locate compositor executable");
        let path = executable.to_string_lossy().trim_end_matches(" (deleted)").to_owned();
        voltrix_compositor::log_writer::flush();
        let error = std::process::Command::new(path).args(std::env::args_os().skip(1)).exec();
        tracing::error!(%error, "Could not restart Voltrix");
        voltrix_compositor::log_writer::flush();
        std::process::exit(1);
    }
    voltrix_compositor::log_writer::flush();
}
