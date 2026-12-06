//! Network domain: `get` (HTTP via platform curl), `dns` (native resolver),
//! `ip` (local address via UDP-connect trick). No new dependencies.

use serde_json::json;
use std::net::{UdpSocket, ToSocketAddrs};

use super::{CmdOutcome, FS_EXIT_CODES};
use crate::parser::{require_at_least, ParsedArgs};
use crate::ui::Ctx;
use xcu_core::error::{XcuError, XcuResult};
use xcu_core::registry::{perms, platforms, ArgSpec, OptionSpec};
use xcu_core::CommandSpec;

// ---------------------------------------------------------------------------
// get
// ---------------------------------------------------------------------------

static GET_OPTIONS: &[OptionSpec] = &[
    OptionSpec::value("out", Some('o'), "FILE", None, "write the body to a file"),
    OptionSpec::value("header", None, "K:V", None, "extra request header (repeatable)"),
    OptionSpec::flag("head", Some('I'), "HEAD request only"),
    OptionSpec::value("max-time", None, "SECS", None, "timeout seconds (default 30)"),
];

pub static GET_SPEC: CommandSpec = CommandSpec {
    name: "get",
    aliases: &["fetch"],
    description: "Download a URL over HTTP(S).",
    args: &[ArgSpec { name: "url", description: "target URL", required: true, variadic: false }],
    options: GET_OPTIONS,
    platforms: platforms::DESKTOP,
    permissions: perms::NETWORK | perms::FS_WRITE,
    exit_codes: FS_EXIT_CODES,
    examples: &[
        "xcu get https://example.com",
        "xcu get https://x.com/data.json -o data.json",
        "xcu get https://api.github.com/zen --header \"Accept: text/plain\"",
    ],
};

pub fn get(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&GET_SPEC, a, 1)?;
    let url = a.pos(0).expect("url").to_string();
    let out_file = a.value("out");
    let head = a.flag("head");
    let max_time = a.value("max-time").unwrap_or("30").to_string();

    if !url.starts_with("http://") && !url.starts_with("https://") {
        return Err(XcuError::invalid("URL must start with http:// or https://"));
    }

    let mut cmd = std::process::Command::new("curl");
    cmd.arg("-sSLf").arg("--max-time").arg(&max_time);
    if head {
        cmd.arg("-I");
    }
    for h in collect_headers(a) {
        cmd.arg("-H").arg(h);
    }
    match out_file {
        Some(f) => cmd.arg("-o").arg(f),
        None => &mut cmd,
    };
    cmd.arg(&url);

    let out = cmd.output().map_err(|e| {
        XcuError::not_found(format!("curl unavailable ({}) - install curl or add it to PATH", e))
    })?;

    let code = out.status.code().unwrap_or(1);
    if code != 0 {
        return Err(XcuError::network(format!(
            "request failed (curl exit {}): {}",
            code,
            String::from_utf8_lossy(&out.stderr).trim()
        )));
    }

    if let Some(f) = out_file {
        println!("Saved {} -> {}", url, f);
        Ok(CmdOutcome::ok(Some(json!({ "url": url, "saved_to": f }))))
    } else {
        let body = String::from_utf8_lossy(&out.stdout);
        print!("{}", body);
        if !body.ends_with('\n') {
            println!();
        }
        Ok(CmdOutcome::ok(Some(json!({
            "url": url, "bytes": body.len() }))))
    }
}

fn collect_headers(a: &ParsedArgs) -> Vec<String> {
    // The parser stores one value per long flag; repeatable headers use the
    // `--header K:V` form once each. For multiple, users pass several
    // `--header` occurrences — last-wins per parser, so also accept
    // semicolon-separated bundles: --header "A: 1;B: 2".
    let raw = match a.value("header") {
        Some(h) => h.to_string(),
        None => return Vec::new(),
    };
    raw.split(';').map(|s| s.trim().to_string()).filter(|s| !s.is_empty()).collect()
}

// ---------------------------------------------------------------------------
// dns — native resolution via ToSocketAddrs
// ---------------------------------------------------------------------------

static DNS_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "host",
    description: "hostname (optionally host:port, default port 80)",
    required: true,
    variadic: true,
}];

pub static DNS_SPEC: CommandSpec = CommandSpec {
    name: "dns",
    aliases: &[],
    description: "Resolve hostnames to IP addresses using the system resolver.",
    args: DNS_ARGS,
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::NETWORK,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu dns example.com", "xcu dns github.com:443"],
};

pub fn dns(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&DNS_SPEC, a, 1)?;
    let mut results = Vec::new();

    for raw in &a.positionals {
        let hostport = if raw.contains(':') { raw.clone() } else { format!("{}:80", raw) };
        let addrs: Vec<_> = hostport
            .to_socket_addrs()
            .map_err(|e| XcuError::network(format!("could not resolve '{}': {}", raw, e)))?
            .map(|s| s.to_string())
            .collect();
        if addrs.is_empty() {
            return Err(XcuError::not_found(format!("no addresses for '{}'", raw)));
        }
        println!("{} ->", raw);
        for ad in &addrs {
            println!("    {}", ad.rsplit_once(':').map(|(h, _)| h.to_string()).unwrap_or_else(|| ad.clone()));
        }
        results.push(json!({ "host": raw, "addresses": addrs }));
    }
    Ok(CmdOutcome::ok(Some(json!(results))))
}

// ---------------------------------------------------------------------------
// ip — local address without external services
// ---------------------------------------------------------------------------

pub static IP_SPEC: CommandSpec = CommandSpec {
    name: "ip",
    aliases: &[],
    description: "Show this machine's primary local IP address.",
    args: &[],
    options: &[],
    platforms: platforms::DESKTOP,
    permissions: perms::NETWORK,
    exit_codes: FS_EXIT_CODES,
    examples: &["xcu ip"],
};

pub fn ip(_ctx: &mut Ctx, _a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    // Connect a UDP socket to a public address (nothing is sent); the OS
    // then tells us which local interface would be used.
    let socket = UdpSocket::bind("0.0.0.0:0")
        .map_err(|e| XcuError::io(format!("cannot bind UDP socket: {e}")))?;
    socket
        .connect("8.8.8.8:80")
        .map_err(|e| XcuError::network(format!("no route to network: {e}")))?;
    let local = socket.local_addr().map_err(XcuError::from)?;

    println!("{}", local.ip());
    Ok(CmdOutcome::ok(Some(json!({ "ip": local.ip().to_string(),
                                    "port": local.port() }))))
}
