#!/usr/bin/env bash
set -Eeuo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
BUILD_DIR="$ROOT_DIR/build"
INSTALL_PRIV=()
if [[ "$(id -u)" != "0" ]]; then INSTALL_PRIV=(sudo); fi

if [[ ! -x /usr/local/bin/voltrix-compositor ]]; then
    printf 'Voltrix is not installed at /usr/local/bin/voltrix-compositor. Run Install.sh first.\n' >&2
    exit 1
fi

printf '%s\n' \
    'This builds and updates all Voltrix components without restarting the current Voltrix session.'
read -r -p 'Continue with the update? [y/N] ' answer
case "$answer" in
    y|Y|yes|YES) ;;
    *) printf 'Update cancelled.\n'; exit 0 ;;
esac

RUNTIME_DIR="${XDG_RUNTIME_DIR:-}"
UPDATE_ACTIVE=""
UPDATE_COMPLETE=""
UPDATE_SUCCEEDED=0
if [[ -n "$RUNTIME_DIR" && -d "$RUNTIME_DIR" ]]; then
    UPDATE_ACTIVE="$RUNTIME_DIR/voltrix-update-in-progress"
    UPDATE_COMPLETE="$RUNTIME_DIR/voltrix-update-complete"
    : > "$UPDATE_ACTIVE"
fi
finish_update_marker() {
    if [[ -n "$UPDATE_ACTIVE" ]]; then
        rm -f -- "$UPDATE_ACTIVE"
        if (( UPDATE_SUCCEEDED )) && [[ -n "$UPDATE_COMPLETE" ]]; then : > "$UPDATE_COMPLETE"; fi
    fi
}
trap finish_update_marker EXIT

"$ROOT_DIR/Build.sh"

"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/manager/vlt.hardware" /usr/local/bin/vlt.hardware
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/manager/start-desktop.sh" /usr/local/bin/voltrix-session-start
"${INSTALL_PRIV[@]}" bash "$ROOT_DIR/compositor/install-tree.sh" "$BUILD_DIR/app-registry" /usr/lib/voltrix-app-registry
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/manager/vlt.scanner" /usr/local/bin/vlt.scanner
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/manager/vlt" /usr/local/bin/vlt
"${INSTALL_PRIV[@]}" rm -f /usr/local/bin/voltrix
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/compositor/target/release/voltrix-compositor" /usr/local/bin/voltrix-compositor
"${INSTALL_PRIV[@]}" bash "$ROOT_DIR/compositor/install-tree.sh" "$BUILD_DIR/shell" /usr/lib/voltrix
if [[ -x "$ROOT_DIR/xcu/xcu/target/release/xcu" ]]; then
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/xcu/xcu/target/release/xcu" /usr/local/bin/xcu
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/xcu/xcu/target/release/xcu" /usr/local/bin/vlt.xcu
fi
if [[ -x /usr/lib/voltrix/terminal/Voltrix.Terminal ]]; then
    "${INSTALL_PRIV[@]}" ln -sfn /usr/lib/voltrix/terminal/Voltrix.Terminal /usr/local/bin/voltrix-terminal
fi
xalme_wrapper="$(mktemp)"
printf '#!/bin/sh\nPYTHONPATH="%s${PYTHONPATH:+:$PYTHONPATH}" exec python3 -c "import sys; from xalme_cli.cli import main; sys.exit(main())" "$@"\n' "$ROOT_DIR/xcu/xalme-cli" > "$xalme_wrapper"
"${INSTALL_PRIV[@]}" install -Dm755 "$xalme_wrapper" /usr/local/bin/xalme
rm -f "$xalme_wrapper"
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/compositor/share/wayland-sessions/voltrix.desktop" /usr/share/wayland-sessions/voltrix.desktop
"${INSTALL_PRIV[@]}" bash "$ROOT_DIR/compositor/install-tree.sh" "$BUILD_DIR/session" /usr/lib/voltrix-session
"${INSTALL_PRIV[@]}" bash "$ROOT_DIR/compositor/install-tree.sh" "$BUILD_DIR/launcher" /usr/lib/voltrix-launcher
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/manager/voltrix-service-prepare" /usr/local/libexec/voltrix-service-prepare
session_user="$(sed -n 's/^User=//p' /etc/systemd/system/voltrix.service 2>/dev/null | head -n 1)"
if [[ -n "$session_user" && -f "$ROOT_DIR/manager/voltrix.service" ]]; then
    unit_tmp="$(mktemp)"
    sed "s/@VOLTRIX_SESSION_USER@/$session_user/g" "$ROOT_DIR/manager/voltrix.service" > "$unit_tmp"
    "${INSTALL_PRIV[@]}" install -Dm644 "$unit_tmp" /etc/systemd/system/voltrix.service
    rm -f "$unit_tmp"
    "${INSTALL_PRIV[@]}" systemctl daemon-reload
fi

if [[ -n "$UPDATE_ACTIVE" ]]; then
    rm -f -- "$UPDATE_ACTIVE"
    : > "$UPDATE_COMPLETE"
    UPDATE_ACTIVE=""
fi
UPDATE_SUCCEEDED=1
trap - EXIT
printf '\nVoltrix updated. The current session was left running; restart it when convenient to load the new files.\n'
