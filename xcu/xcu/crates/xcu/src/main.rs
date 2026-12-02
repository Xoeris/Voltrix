fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();

    // Hidden internal entry: `xcu --service` runs the Runtime Service loop
    // (spawned detached by `xcu svc start`). Never documented on purpose.
    if args.first().map(|a| a == "--service").unwrap_or(false) {
        let paths = xcu::commands::svc::SvcPathsPublic::from_default();
        std::process::exit(xcu::commands::svc::run_service_public(&paths));
    }

    // Bare `xcu` or `xcu shell|repl|sh` drops into the interactive `xcu>`
    // prompt; anything else is a normal one-shot invocation.
    let interactive = args.is_empty()
        || matches!(args[0].as_str(), "shell" | "repl" | "sh");

    if interactive {
        std::process::exit(xcu::run_shell());
    }

    std::process::exit(xcu::run_cli(args));
}
