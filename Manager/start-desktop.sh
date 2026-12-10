#!/usr/bin/env bash
set -Eeuo pipefail
# pam_systemd gives a local-seat session CAP_WAKE_ALARM as an *ambient* capability (default-capability-ambient-set), so every
# process of this session - the compositor and every app - holds a capability that xdg-desktop-portal (a systemd --user
# service) does not. The kernel then refuses the portal permission to read /proc/<app>/root, and every portal call fails with
# "Portal operation not allowed: Unable to open /proc/<pid>/root": apps such as PhotoCraft never reach the file chooser
# (Filewave) and fall back to their own dialog. Apps started by a normal desktop come from systemd --user and have no such
# capability. Drop it before anything else starts; set VOLTRIX_KEEP_AMBIENT_CAPS=1 to keep it.
if [[ -z "${VOLTRIX_CAPS_DROPPED:-}" && -z "${VOLTRIX_KEEP_AMBIENT_CAPS:-}" ]] && command -v setpriv >/dev/null 2>&1; then
    export VOLTRIX_CAPS_DROPPED=1
    exec setpriv --ambient-caps=-all --inh-caps=-all -- "$0" "$@"
fi
export VOLTRIX_SESSION_MANAGER=1
export VOLTRIX_SESSION_SELECTOR=/usr/lib/voltrix-session/VoltMgr
export VOLTRIX_DESKTOP_SHELL=/usr/lib/voltrix/VoltDsk
export VOLTRIX_WELCOMER=/usr/lib/voltrix/VoltWlc
export VOLTRIX_SHELL="$VOLTRIX_SESSION_SELECTOR"
export VOLTRIX_LOCKSCREEN=/usr/lib/voltrix/VoltLck
export VOLTRIX_VAULTER=/usr/lib/voltrix/Vaulter
unset VOLTRIX_START_LOCKED
# Consume the root-issued, short-lived account handoff exactly once.
export VOLTRIX_SESSION_AUTHENTICATED=0
marker="/run/voltrix-session-auth/$(id -u)"
if [[ -s "$marker" && ! -L "$marker" && "$(stat -c %u "$marker")" == "$(id -u)" ]]; then
    age=$(( $(date +%s) - $(stat -c %Y "$marker") ))
    : > "$marker"
    if (( age >= 0 && age < 60 )); then export VOLTRIX_SESSION_AUTHENTICATED=1; fi
fi
export XDG_SESSION_TYPE=wayland
export XDG_CURRENT_DESKTOP=Voltrix
export XDG_SESSION_DESKTOP=Voltrix
export DESKTOP_SESSION=voltrix
# GTK apps (GIMP, Firefox, Chromium-family and others) only call the file-chooser portal, which Voltrix answers with
# Filewave, when this is set; otherwise they open their own GTK dialog.
export GTK_USE_PORTAL=1
# Same for Qt apps (VLC, Telegram, Kate, ...): Qt's xdgdesktopportal platform theme (installed for Qt5 and Qt6) sends their file
# dialogs to the portal. Only set when the user has not chosen a platform theme; VOLTRIX_NO_QT_PORTAL=1 leaves Qt alone.
if [[ -z "${QT_QPA_PLATFORMTHEME:-}" && -z "${VOLTRIX_NO_QT_PORTAL:-}" ]]; then
    export QT_QPA_PLATFORMTHEME=xdgdesktopportal
fi
# Qt6 OpenGL widgets (e.g. Telegram Media Viewer) commit empty transparent buffers under
# libqwayland-egl on NVIDIA; default Qt apps to XWayland (xcb) unless overridden.
if [[ -z "${QT_QPA_PLATFORM:-}" && -z "${VOLTRIX_QT_WAYLAND:-}" ]]; then
    export QT_QPA_PLATFORM=xcb
fi
if [[ -z "${DBUS_SESSION_BUS_ADDRESS:-}" && -S "${XDG_RUNTIME_DIR:-/nonexistent}/bus" ]]; then
    export DBUS_SESSION_BUS_ADDRESS="unix:path=$XDG_RUNTIME_DIR/bus"
fi
state_dir="${XDG_STATE_HOME:-$HOME/.local/state}/voltrix"
mkdir -p "$state_dir"
session_log="$state_dir/session.log"
# Rotate an oversized log, keeping its last 50 MB. The compositor does the same while it runs.
if [[ -f "$session_log" ]] && (( $(stat -c %s "$session_log") > 200 * 1024 * 1024 )); then
    tail -c 50M "$session_log" > "$session_log.1" && : > "$session_log"
fi
exec >>"$session_log" 2>&1

# Restore the per-user media graph on every service start, including a direct
# `vlt stop` / `vlt start` cycle. Missing optional units are skipped.
export XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-/run/user/$(id -u)}"
if [[ -S "$XDG_RUNTIME_DIR/bus" ]]; then
    export DBUS_SESSION_BUS_ADDRESS="${DBUS_SESSION_BUS_ADDRESS:-unix:path=$XDG_RUNTIME_DIR/bus}"
fi
for unit in pipewire.socket pipewire-pulse.socket wireplumber.service; do
    load_state="$(systemctl --user show --property=LoadState --value "$unit" 2>/dev/null || true)"
    if [[ -n "$load_state" && "$load_state" != not-found ]]; then
        systemctl --user enable --now "$unit" || echo "Voltrix: unable to enable/start optional audio unit $unit"
    fi
done

# Socket activation alone does not recover failed media services after a session
# teardown. Start the servers explicitly, then allow device discovery to settle.
for unit in pipewire.service pipewire-pulse.service wireplumber.service; do
    if [[ "$(systemctl --user show --property=LoadState --value "$unit" 2>/dev/null || true)" == loaded ]]; then
        systemctl --user reset-failed "$unit" 2>/dev/null || true
        systemctl --user start "$unit" || echo "Voltrix: unable to start $unit"
    fi
done
if command -v pactl >/dev/null 2>&1; then
    audio_ready=false
    for attempt in {1..20}; do
        if timeout 2 pactl list short sinks 2>/dev/null | grep -qv 'auto_null'; then
            audio_ready=true
            break
        fi
        sleep 0.5
    done
    if [[ "$audio_ready" == false ]]; then
        echo 'Voltrix: no hardware audio outputs after startup; refreshing device discovery'
        systemctl --user restart wireplumber.service || true
    fi
fi

# Keep the saved config/profile snapshot and wireless/audio reconnect watcher
# alive from the selector and lock screen too, not only after Desktop appears.
/usr/local/bin/vlt.config sync || echo 'Voltrix: saved config snapshot could not be synchronized'
systemctl --user enable voltrix-hardware-watch.service
systemctl --user restart voltrix-hardware-watch.service || echo 'Voltrix: unable to start the managed hardware watcher'
if [[ -f /usr/lib/systemd/user/voltrix-ariasphere.service ]]; then
    systemctl --user enable voltrix-ariasphere.service || true
    systemctl --user restart voltrix-ariasphere.service || echo 'Voltrix: unable to start Ariasphere Audio FX DSP'
fi
# Keep stereo Bluetooth playback when applications open a microphone, and default all audio routes to 100%.
if command -v wpctl >/dev/null 2>&1; then
    wpctl settings --save bluetooth.autoswitch-to-headset-profile false || true
    wpctl settings --save device.routes.default-sink-volume 1.0 || true
    wpctl settings --save device.routes.default-source-volume 1.0 || true
fi
export VOLTRIX_MANAGED_HARDWARE_WATCHER=1
developer_flag="${XDG_CONFIG_HOME:-$HOME/.config}/voltrix/developer-mode"
if [[ -f "$developer_flag" ]] && grep -qx enabled "$developer_flag"; then
    export VOLTRIX_DEVELOPER_MODE=1
    export RUST_BACKTRACE=full
fi
cursor_state="${XDG_CONFIG_HOME:-$HOME/.config}/voltrix/cursor-state.json"
if [[ -f "$cursor_state" ]]; then
    eval "$(python3 -c '
import json, shlex, sys
try:
    doc = json.load(open(sys.argv[1], encoding="utf-8"))
    theme = doc.get("theme_name")
    size = doc.get("size")
    if isinstance(theme, str) and theme:
        print(f"export XCURSOR_THEME={shlex.quote(theme)}")
    if isinstance(size, int) and size > 0:
        print(f"export XCURSOR_SIZE={size}")
except Exception:
    pass
' "$cursor_state" 2>/dev/null || true)"
fi
exec /usr/local/bin/voltrix-supervisor
