#!/usr/bin/env bash
set -Eeuo pipefail
ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

if [[ "${1:-}" == --help || "${1:-}" == -h ]]; then
    echo 'Usage: ./Uninstall.sh  # interactive, keeps recovery and user data'
    exit 0
fi
if (($#)); then echo 'Unknown uninstall option.' >&2; exit 2; fi
[[ -t 0 ]] || { echo 'Uninstall.sh requires an interactive terminal.' >&2; exit 2; }

# Do not stop the service from inside its own terminal; that would interrupt
# the script before its cleanup and potentially leave a partial uninstall.
if [[ "${XDG_CURRENT_DESKTOP:-}" == *Voltrix* || -n "${VOLTRIX_LOCK_SOCKET:-}" ]]; then
    cat >&2 <<'EOF'
Run the uninstaller from a separate TTY, not from inside Voltrix.
Press Ctrl+Alt+F2, log in, navigate to the source directory, and run ./Uninstall.sh.
EOF
    exit 1
fi

alternatives=()
shopt -s nullglob
for desktop in /usr/share/wayland-sessions/*.desktop /usr/share/xsessions/*.desktop; do
    [[ "$(basename "$desktop")" == voltrix.desktop ]] && continue
    alternatives+=("$(basename "$desktop")")
done
shopt -u nullglob
for dm in greetd.service sddm.service gdm.service lightdm.service; do
    if systemctl is-enabled --quiet "$dm" 2>/dev/null; then alternatives+=("$dm (enabled)"); fi
done

printf '\n========== VOLTRIX UNINSTALL WARNING ==========\n'
printf 'This removes the Voltrix direct tty1 session and installed compositor/shell.\n'
printf 'It does NOT install or configure a replacement graphical session.\n'
printf 'Your home settings and the independent recovery tools are retained.\n'
if ((${#alternatives[@]} == 0)); then
    printf '\nDANGER: No alternative enabled display manager or desktop session was found.\n'
    printf 'You may boot to a TEXT-ONLY console with NO graphical desktop.\n'
    printf 'Install/configure another compositor or display manager BEFORE uninstalling.\n'
    read -r -p 'Type NO GUI to acknowledge this risk (or press Enter to cancel): ' acknowledgement
    [[ "$acknowledgement" == 'NO GUI' ]] || { echo 'Cancelled.'; exit 0; }
else
    printf '\nOther session entries/services found (not guaranteed working):\n'
    printf '  %s\n' "${alternatives[@]}"
    printf 'Verify one works before proceeding.\n'
fi
if systemctl is-enabled --quiet getty@tty2.service 2>/dev/null; then
    echo 'TTY2 fallback: enabled.'
else
    echo 'WARNING: TTY2 fallback is not enabled. You may need another virtual console.'
fi
printf '\n'
read -r -p 'Type UNINSTALL VOLTRIX to continue: ' confirmation
[[ "$confirmation" == 'UNINSTALL VOLTRIX' ]] || { echo 'Uninstall cancelled.'; exit 0; }

PRIV=()
if (( EUID != 0 )); then PRIV=(sudo); fi
"$ROOT_DIR/Install.sh" --disable-session-service
session_user="${SUDO_USER:-${USER:-}}"
if [[ -n "$session_user" && "$session_user" != root ]] && command -v runuser >/dev/null 2>&1; then
    session_runtime="/run/user/$(id -u "$session_user")"
    if [[ -S "$session_runtime/bus" ]]; then
        if [[ "$(id -u)" == "$(id -u "$session_user")" ]]; then
            env XDG_RUNTIME_DIR="$session_runtime" DBUS_SESSION_BUS_ADDRESS="unix:path=$session_runtime/bus" systemctl --user disable --now voltrix-hardware-watch.service || true
        else
            "${PRIV[@]}" runuser -u "$session_user" -- env XDG_RUNTIME_DIR="$session_runtime" DBUS_SESSION_BUS_ADDRESS="unix:path=$session_runtime/bus" systemctl --user disable --now voltrix-hardware-watch.service || true
        fi
    fi
fi
"${PRIV[@]}" rm -f -- \
    /usr/local/bin/voltrix-compositor /usr/local/bin/voltrix-session-start \
    /usr/local/bin/vlt /usr/local/bin/vlt.config \
    /usr/local/bin/vlt.hardware /usr/local/bin/vlt.scanner /usr/local/bin/vlt.power /usr/local/bin/vlt.memory /usr/local/bin/vlt.cursor /usr/local/bin/vlt.audio /usr/local/bin/vlt.radio \
    /usr/local/bin/vlt.btr /usr/local/bin/vlt.msc /usr/local/bin/vlt.msf /usr/local/bin/vlt.arx /usr/local/bin/vlt.flw /usr/local/bin/vlt.mlx /usr/local/bin/vlt.hde /usr/local/bin/vlt.arv /usr/local/bin/vlt.set /usr/local/bin/vlt.ide /usr/share/applications/voltide.desktop /usr/share/applications/voltrix-hide.desktop /usr/share/applications/voltrix-hide-lite.desktop /usr/share/icons/hicolor/scalable/apps/voltrix-hide.svg /usr/share/icons/hicolor/256x256/apps/voltrix-hide.png /usr/local/bin/vlt.xcu /usr/local/bin/xcu /usr/local/bin/xalme /usr/local/bin/voltrix-terminal \
    /usr/local/libexec/voltrix-service-prepare \
    /usr/share/wayland-sessions/voltrix.desktop /etc/xdg/voltrix-mimeapps.list \
    /usr/lib/systemd/user/voltrix-hardware-watch.service \
    /usr/local/bin/voltrix-portal /usr/share/xdg-desktop-portal/portals/voltrix.portal /usr/share/xdg-desktop-portal/voltrix-portals.conf \
    /usr/share/dbus-1/services/org.freedesktop.impl.portal.desktop.voltrix.service /usr/lib/systemd/user/xdg-desktop-portal-voltrix.service \
    /etc/modprobe.d/voltrix-bluetooth.conf
for directory in /usr/lib/voltrix /usr/lib/voltrix-session /usr/lib/voltrix-launcher \
                 /usr/lib/voltrix-app-registry /usr/share/voltrix/device-profiles; do
    [[ ! -e "$directory" ]] || "${PRIV[@]}" rm -rf -- "$directory"
done
"${PRIV[@]}" rm -rf -- /var/lib/voltrix/session-service
"${PRIV[@]}" systemctl daemon-reload
printf '\nVoltrix session uninstalled. User settings and independent recovery retained.\n'
printf 'No replacement graphical session was installed.\n'
