#!/usr/bin/env bash
set -Eeuo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
COMPOSITOR_DIR="$ROOT_DIR/Compositor"
COMPOSITOR="$COMPOSITOR_DIR/target/release/voltrix-compositor"
RUNTIME_DIR="${XDG_RUNTIME_DIR:-}"
PREVIEW_FULLSCREEN="${VOLTRIX_PREVIEW_FULLSCREEN:-0}"
CARGO_BIN="${CARGO:-$(command -v cargo 2>/dev/null || true)}"
if [[ -z "$CARGO_BIN" || ! -x "$CARGO_BIN" ]]; then
    USER_HOME="${HOME:-$(getent passwd "$(id -u)" | cut -d: -f6)}"
    CARGO_HOME_RESOLVED="${CARGO_HOME:-$USER_HOME/.cargo}"
    if [[ -x "$CARGO_HOME_RESOLVED/bin/cargo" ]]; then
        CARGO_BIN="$CARGO_HOME_RESOLVED/bin/cargo"
        # Cargo invokes rustc and related rustup shims by name. A terminal
        # launcher such as kitty can omit ~/.cargo/bin from its child PATH.
        export PATH="$(dirname -- "$CARGO_BIN"):$PATH"
    fi
fi

if [[ "${1:-}" == "--help" || "${1:-}" == "-h" ]]; then
    printf 'Usage: %s [--session | --welcomer | --stop-preview]\n  (default) Build and launch/refresh nested Voltrix preview.\n  --session Launch the session selector preview.\n  --welcomer Build and launch only the Welcomer first-run setup flow.\n  --stop-preview Stop only nested previews created by Preview.sh.\n' "$0"
    exit 0
fi
if (($# > 1)); then printf 'Too many arguments.\n' >&2; exit 2; fi
if [[ "${1:-}" != "" && "${1:-}" != "--session" && "${1:-}" != "--welcomer" && "${1:-}" != "--stop-preview" && "${1:-}" != "--launch-preview" ]]; then
    printf 'Unknown Preview.sh option: %s\n' "$1" >&2; exit 2
fi

PREVIEW_SELECTOR="${VOLTRIX_PREVIEW_SELECTOR:-0}"
PREVIEW_WELCOMER=0
if [[ "${1:-}" == "--session" ]]; then PREVIEW_SELECTOR=1; fi
if [[ "${1:-}" == "--welcomer" ]]; then PREVIEW_WELCOMER=1; fi
export VOLTRIX_PREVIEW_SELECTOR="$PREVIEW_SELECTOR"

if [[ "$PREVIEW_FULLSCREEN" != "0" && "$PREVIEW_FULLSCREEN" != "1" ]]; then
    printf 'VOLTRIX_PREVIEW_FULLSCREEN must be 0 (windowed) or 1 (fullscreen).\n' >&2
    exit 2
fi
if [[ -z "$RUNTIME_DIR" || ! -d "$RUNTIME_DIR" ]]; then
    printf 'XDG_RUNTIME_DIR is not set to an existing directory. Run this from your logged-in desktop session.\n' >&2
    exit 1
fi

CURRENT_INSTANCE_FILE="$RUNTIME_DIR/voltrix-preview.current"
UPDATE_SHELL_STAGE=""
UPDATE_LOCK_STAGE=""

cleanup_update_stages() {
    [[ -z "$UPDATE_SHELL_STAGE" ]] || rm -rf -- "$UPDATE_SHELL_STAGE"
    [[ -z "$UPDATE_LOCK_STAGE" ]] || rm -rf -- "$UPDATE_LOCK_STAGE"
}
trap cleanup_update_stages EXIT

find_preview_records() {
    local proc exe args entry shell_app instance
    for proc in /proc/[0-9]*; do
        [[ -r "$proc/cmdline" && -r "$proc/environ" && -e "$proc/exe" ]] || continue
        exe="$(readlink -f "$proc/exe" 2>/dev/null || true)"
        exe="${exe% (deleted)}"
        [[ "$exe" == "$COMPOSITOR" ]] || continue
        args="$(tr '\0' ' ' < "$proc/cmdline" 2>/dev/null || true)"
        [[ "$args" == *"--nested"* ]] || continue
        shell_app=""
        local managed=0
        while IFS= read -r entry; do
            case "$entry" in
                VOLTRIX_SHELL=*) shell_app="${entry#VOLTRIX_SHELL=}" ;;
                VOLTRIX_MANAGED_PREVIEW=1) managed=1 ;;
            esac
        done < <(tr '\0' '\n' < "$proc/environ" 2>/dev/null || true)
        [[ "$managed" == 1 && "$shell_app" == "$RUNTIME_DIR"/voltrix-preview.*/shell/* ]] || continue
        instance="${shell_app%/shell/*}"
        [[ -d "$instance" && -f "$instance/compositor.log" ]] || continue
        printf '%s|%s\n' "${proc##*/}" "$instance"
    done
}

find_preview_pids() {
    find_preview_records | cut -d '|' -f 1
}

find_active_instance() {
    local marked records
    if [[ -f "$CURRENT_INSTANCE_FILE" ]]; then
        marked="$(<"$CURRENT_INSTANCE_FILE")"
        records="$(find_preview_records || true)"
        if [[ -n "$marked" && "$records" == *"|$marked"* ]]; then
            printf '%s\n' "$marked"
            return 0
        fi
        if [[ -z "$records" ]]; then rm -f -- "$CURRENT_INSTANCE_FILE"; fi
    fi
    records="$(find_preview_records || true)"
    if [[ -n "$records" ]]; then
        # Prefer the newest compositor if multiple preview sessions exist.
        printf '%s\n' "$records" | sort -t '|' -k1,1nr | head -n 1 | cut -d '|' -f 2-
    fi
}

build_preview_payload() {
    local instance_dir="$1"
    UPDATE_SHELL_STAGE="$(mktemp -d "$instance_dir/.shell-update.XXXXXX")"
    UPDATE_LOCK_STAGE="$(mktemp -d "$instance_dir/.lockscreen-update.XXXXXX")"

    printf 'Building Voltrix shell, lockscreen, and session selector…\n'
    dotnet publish "$ROOT_DIR/Launcher/VoltDsk.csproj" \
        -c Release -r linux-x64 --self-contained false -p:UseAppHost=true -o "$UPDATE_SHELL_STAGE"
    dotnet publish "$ROOT_DIR/Locker/VoltLck.csproj" \
        -c Release -r linux-x64 --self-contained false -p:UseAppHost=true -o "$UPDATE_LOCK_STAGE"
    dotnet publish "$ROOT_DIR/Settings/Voltrix.Settings.csproj" \
        -c Release -r linux-x64 --self-contained false -p:AllowMissingPrunePackageData=true -p:UseAppHost=true -o "$UPDATE_SHELL_STAGE/settings"
    dotnet publish "$ROOT_DIR/Filewave/Filewave.csproj" \
        -c Release -r linux-x64 --self-contained false -p:UseAppHost=true -o "$UPDATE_SHELL_STAGE/filewave"
    dotnet publish "$ROOT_DIR/XCU/terminal/Voltrix.Terminal.csproj" \
        -c Release -r linux-x64 --self-contained false -p:UseAppHost=true -o "$UPDATE_SHELL_STAGE/terminal"
    dotnet publish "$ROOT_DIR/Manager/VoltMgr.csproj" \
        -c Release -r linux-x64 --self-contained false -p:UseAppHost=true -o "$UPDATE_SHELL_STAGE/session"
    if [[ -z "$CARGO_BIN" || ! -x "$CARGO_BIN" ]]; then
        printf 'Rust Cargo was not found. Run ./Installer.sh --install-deps or set CARGO to its executable path.\n' >&2
        return 127
    fi
    "$CARGO_BIN" build --release --manifest-path "$COMPOSITOR_DIR/Cargo.toml"

    local required
    for required in "$COMPOSITOR" "$UPDATE_SHELL_STAGE/VoltDsk" \
        "$UPDATE_LOCK_STAGE/VoltLck" "$UPDATE_SHELL_STAGE/Filewave/Filewave" \
        "$UPDATE_SHELL_STAGE/terminal/Voltrix.Terminal" "$UPDATE_SHELL_STAGE/session/VoltMgr"; do
        if [[ ! -x "$required" ]]; then
            printf 'Build did not produce the preview executable: %s\n' "$required" >&2
            return 1
        fi
    done

    replace_directory() {
        local staged="$1" target="$2" backup="$3"
        rm -rf -- "$backup"
        if [[ -e "$target" ]]; then mv -- "$target" "$backup"; fi
        if ! mv -- "$staged" "$target"; then
            [[ ! -e "$backup" ]] || mv -- "$backup" "$target"
            return 1
        fi
        rm -rf -- "$backup"
    }

    replace_directory "$UPDATE_SHELL_STAGE" "$instance_dir/shell" "$instance_dir/.shell-previous"
    UPDATE_SHELL_STAGE=""
    replace_directory "$UPDATE_LOCK_STAGE" "$instance_dir/lockscreen" "$instance_dir/.lockscreen-previous"
    UPDATE_LOCK_STAGE=""
}

build_welcomer_preview_payload() {
    local instance_dir="$1"
    UPDATE_SHELL_STAGE="$(mktemp -d "$instance_dir/.shell-update.XXXXXX")"

    printf 'Building Voltrix Welcomer and compositor…\n'
    dotnet publish "$ROOT_DIR/Welcomer/VoltWlc.csproj" \
        -c Release -r linux-x64 --self-contained false -nr:false -p:UseSharedCompilation=false -p:UseAppHost=true -o "$UPDATE_SHELL_STAGE"
    if [[ -z "$CARGO_BIN" || ! -x "$CARGO_BIN" ]]; then
        printf 'Rust Cargo was not found. Run ./Installer.sh --install-deps or set CARGO to its executable path.\n' >&2
        return 127
    fi
    "$CARGO_BIN" build --release --manifest-path "$COMPOSITOR_DIR/Cargo.toml"

    local required
    for required in "$COMPOSITOR" "$UPDATE_SHELL_STAGE/VoltWlc"; do
        if [[ ! -x "$required" ]]; then
            printf 'Build did not produce the preview executable: %s\n' "$required" >&2
            return 1
        fi
    done

    rm -rf -- "$instance_dir/shell"
    mv -- "$UPDATE_SHELL_STAGE" "$instance_dir/shell"
    UPDATE_SHELL_STAGE=""
}

if [[ "${1:-}" == "--launch-preview" ]]; then
    INSTANCE_DIR="${VOLTRIX_PREVIEW_INSTANCE_DIR:?Missing detached preview directory}"
    SHELL_APP="$INSTANCE_DIR/shell/VoltDsk"
    if [[ "$PREVIEW_SELECTOR" == 1 ]]; then SHELL_APP="$INSTANCE_DIR/shell/session/VoltMgr"; fi
    LOCK_APP="$INSTANCE_DIR/lockscreen/VoltLck"
    LOG_FILE="$INSTANCE_DIR/compositor.log"
    exec setsid env \
        -u VOLTRIX_SESSION_MANAGER \
        -u VOLTRIX_SESSION_SELECTOR \
        -u VOLTRIX_DESKTOP_SHELL \
        -u VOLTRIX_START_LOCKED \
        -u VOLTRIX_LOCK_SOCKET \
        VOLTRIX_SESSION_MANAGER=1 VOLTRIX_SESSION_SELECTOR="$INSTANCE_DIR/shell/session/VoltMgr" VOLTRIX_DESKTOP_SHELL="$SHELL_APP" VOLTRIX_MANAGED_PREVIEW=1 VOLTRIX_PREVIEW_FULLSCREEN="$PREVIEW_FULLSCREEN" VOLTRIX_SHELL="$SHELL_APP" VOLTRIX_LOCKSCREEN="$LOCK_APP" \
        "$COMPOSITOR" --nested </dev/null >>"$LOG_FILE" 2>&1
fi

if [[ "${1:-}" == "--stop-preview" ]]; then
    PREVIEW_PIDS="$(find_preview_pids || true)"
    if [[ -n "$PREVIEW_PIDS" ]]; then
        while IFS= read -r pid; do
            [[ -n "$pid" ]] && kill -TERM "$pid" 2>/dev/null || true
        done <<< "$PREVIEW_PIDS"
        for _ in {1..50}; do
            sleep 0.1
            STILL_RUNNING="$(find_preview_pids || true)"
            [[ -z "$STILL_RUNNING" ]] && break
        done
        STILL_RUNNING="$(find_preview_pids || true)"
        if [[ -n "$STILL_RUNNING" ]]; then
            while IFS= read -r pid; do
                [[ -n "$pid" ]] && kill -KILL "$pid" 2>/dev/null || true
            done <<< "$STILL_RUNNING"
        fi
    fi
    # Stop selector previews only when both their executable and explicit
    # VOLTRIX_INIT_SESSION marker match this source tree. Never touch the
    # installed /usr/lib/voltrix-session selector or the real PAM session.
    SELECTOR="$ROOT_DIR/Manager/publish/VoltMgr"
    for proc in /proc/[0-9]*; do
        [[ -r "$proc/environ" && -e "$proc/exe" ]] || continue
        [[ "$(stat -c '%u' "$proc" 2>/dev/null || true)" == "$(id -u)" ]] || continue
        [[ "$(readlink -f "$proc/exe" 2>/dev/null || true)" == "$SELECTOR" ]] || continue
        if tr '\0' '\n' < "$proc/environ" 2>/dev/null | grep -qx 'VOLTRIX_INIT_SESSION=1'; then
            kill -TERM "${proc##*/}" 2>/dev/null || true
        fi
    done
    rm -f -- "$CURRENT_INSTANCE_FILE"
    printf 'Stopped managed Voltrix previews only. The installed Voltrix session was not touched.\n'
    exit 0
fi

# Welcomer-only preview: build only VoltWlc + Compositor and launch directly into the OOBE scene flow.
if [[ "$PREVIEW_WELCOMER" == 1 ]]; then
    while IFS= read -r pid; do
        [[ -n "$pid" ]] && kill -TERM "$pid" 2>/dev/null || true
    done < <(find_preview_pids || true)
    INSTANCE_DIR="$(mktemp -d "$RUNTIME_DIR/voltrix-preview.XXXXXX")"
    mkdir -p "$INSTANCE_DIR"
    build_welcomer_preview_payload "$INSTANCE_DIR"
    printf '%s\n' "$INSTANCE_DIR" > "$CURRENT_INSTANCE_FILE.tmp"
    mv -f -- "$CURRENT_INSTANCE_FILE.tmp" "$CURRENT_INSTANCE_FILE"
    printf 'Started Voltrix Welcomer preview in a window. Set VOLTRIX_PREVIEW_FULLSCREEN=1 for fullscreen preview.\n'
    printf 'Preview log: %s/compositor.log\n' "$INSTANCE_DIR"
    exec setsid env \
        -u VOLTRIX_SESSION_MANAGER \
        -u VOLTRIX_SESSION_SELECTOR \
        -u VOLTRIX_DESKTOP_SHELL \
        -u VOLTRIX_START_LOCKED \
        -u VOLTRIX_LOCK_SOCKET \
        VOLTRIX_MANAGED_PREVIEW=1 \
        VOLTRIX_PREVIEW_FULLSCREEN="$PREVIEW_FULLSCREEN" \
        VOLTRIX_FORCE_WELCOMER=1 \
        VOLTRIX_WELCOMER_PREVIEW=1 \
        VOLTRIX_WELCOMER="$INSTANCE_DIR/shell/VoltWlc" \
        VOLTRIX_SHELL="$INSTANCE_DIR/shell/VoltWlc" \
        "$COMPOSITOR" --nested \
        </dev/null >"$INSTANCE_DIR/compositor.log" 2>&1
fi

# A selector launch needs the compositor's new session lifecycle from startup.
if [[ "$PREVIEW_SELECTOR" == 1 ]]; then
    while IFS= read -r pid; do
        [[ -n "$pid" ]] && kill -TERM "$pid" 2>/dev/null || true
    done < <(find_preview_pids || true)
    INSTANCE_DIR=""
else
    INSTANCE_DIR="$(find_active_instance || true)"
fi
if [[ -n "$INSTANCE_DIR" ]]; then
    printf '%s\n' "$INSTANCE_DIR" > "$CURRENT_INSTANCE_FILE.tmp"
    mv -f -- "$CURRENT_INSTANCE_FILE.tmp" "$CURRENT_INSTANCE_FILE"
    printf 'Refreshing the running Voltrix preview in place…\n'
    build_preview_payload "$INSTANCE_DIR"
    printf 'Build complete. The running compositor will reload its shell without closing the preview window.\n'
    printf 'Preview log: %s/compositor.log\n' "$INSTANCE_DIR"
    exit 0
fi

INSTANCE_DIR="$(mktemp -d "$RUNTIME_DIR/voltrix-preview.XXXXXX")"
mkdir -p "$INSTANCE_DIR"
build_preview_payload "$INSTANCE_DIR"
printf '%s\n' "$INSTANCE_DIR" > "$CURRENT_INSTANCE_FILE.tmp"
mv -f -- "$CURRENT_INSTANCE_FILE.tmp" "$CURRENT_INSTANCE_FILE"
printf 'Started a new Voltrix preview in a window. Set VOLTRIX_PREVIEW_FULLSCREEN=1 for fullscreen preview.\n'
printf 'Preview log: %s/compositor.log\n' "$INSTANCE_DIR"
exec setsid env \
    -u VOLTRIX_SESSION_MANAGER \
    -u VOLTRIX_SESSION_SELECTOR \
    -u VOLTRIX_DESKTOP_SHELL \
    -u VOLTRIX_START_LOCKED \
    -u VOLTRIX_LOCK_SOCKET \
    VOLTRIX_SESSION_MANAGER=1 \
    VOLTRIX_SESSION_SELECTOR="$INSTANCE_DIR/shell/session/VoltMgr" \
    VOLTRIX_DESKTOP_SHELL="$INSTANCE_DIR/shell/VoltDsk" \
    VOLTRIX_MANAGED_PREVIEW=1 \
    VOLTRIX_SKIP_WELCOMER=1 \
    VOLTRIX_PREVIEW_FULLSCREEN="$PREVIEW_FULLSCREEN" \
    VOLTRIX_SHELL="$(if [[ "$PREVIEW_SELECTOR" == 1 ]]; then echo "$INSTANCE_DIR/shell/session/VoltMgr"; else echo "$INSTANCE_DIR/shell/VoltDsk"; fi)" \
    VOLTRIX_LOCKSCREEN="$INSTANCE_DIR/lockscreen/VoltLck" \
    "$COMPOSITOR" --nested \
    </dev/null >"$INSTANCE_DIR/compositor.log" 2>&1
