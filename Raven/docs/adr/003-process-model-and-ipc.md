# ADR-003: Process Model, Sandboxing, and IPC

- **Status:** Proposed
- **Date:** 2026-12-06
- **Decision Makers:** Xoeris / RAVEN maintainers

## Context

APKs are untrusted third-party code. A crash, hang, or exploit in an Android app must never compromise or crash the Voltrix compositor (`voltrix-compositor`), desktop shell (`VoltDsk`), or TTY8 recovery service.

## Decision

1. **Process split:**
   - `raven-sysd` (one per user session, systemd user service, **Rust**): lightweight `system_server` owning the package DB, activity/task stack, runtime permission grants, intent resolution, clipboard, and notification routing.
   - `raven-host` (one OS process per running package): spawned by `raven-sysd` via `raven-launcher` (Rust) with Linux user/mount/PID/IPC namespaces, seccomp-bpf allowlist, and cgroup v2 memory/CPU/PID limits.
   - `vlt android ...` and Settings UI (**C#**): user-facing control plane talking to `raven-sysd`.
2. **IPC transport:**
   - Replace Android Binder with a versioned, length-prefixed binary protocol over a per-user Unix domain socket (`$XDG_RUNTIME_DIR/voltrix/raven-sysd.sock`) with `SO_PEERCRED` peer verification.
   - Wire format: compact tagged binary framing (or Protobuf once `raven-sysd` schema stabilizes in Phase 2); avoid D-Bus for hot-path host<->sysd calls.
3. **Display & input:**
   - Each `raven-host` is an ordinary Wayland client (`xdg_toplevel`, app ID `raven.<package>`). No Android code runs inside the compositor or shell.
4. **Storage layout:**
   - Per-app private data: `~/.local/share/voltrix/raven/apps/<package>/` (`base.apk`, `lib/`, `oat/`, `data/`, `cache/`, `files/`, `databases/`, `shared_prefs/`).
   - Shared emulated storage: `~/Android/` (exposed only via explicit permission / SAF grants).

## Consequences

- Crash isolation is guaranteed at the OS process boundary.
- `raven-sysd` and `raven-launcher` share Rust tooling and system-programming idioms with `Compositor/`.
- C# tooling (`pkg/`, `raven-inspect`, `vlt`, Settings) stays clean and decoupled from native sandboxing code.
