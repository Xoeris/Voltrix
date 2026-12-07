#!/usr/bin/env bash
set -Eeuo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
COMPOSITOR_DIR="$ROOT_DIR/Compositor"
BUILD_DIR="$ROOT_DIR/build"
RECOVERY_DIR="${VOLTRIX_RECOVERY_SOURCE:-$ROOT_DIR/Recovery}"
MODE="install"
SESSION_USER="${SUDO_USER:-${USER:-}}"
REPLACE_DISPLAY_MANAGER=0
COMPONENTS="all"
NO_RESTART=0
while (($#)); do
    case "$1" in
        --enable-session-service) MODE="install" ;;
        --disable-session-service) MODE="disable" ;;
        --user) (($# >= 2)) || { echo '--user requires a name' >&2; exit 2; }; SESSION_USER="$2"; shift ;;
        --replace-display-manager) REPLACE_DISPLAY_MANAGER=1 ;;
        --components) (($# >= 2)) || { echo '--components requires a list' >&2; exit 2; }; COMPONENTS="$2"; shift ;;
        --components=*) COMPONENTS="${1#*=}" ;;
        --no-restart) NO_RESTART=1 ;;
        *) printf 'Usage: %s [--enable-session-service [--user NAME] [--replace-display-manager] [--components LIST] [--no-restart] | --disable-session-service]\n' "$0" >&2; exit 2 ;;
    esac
    shift
done
# selected NAME: true when an optional subproject is included (default: all, including VoltArx).
# XCU and Terminal are merged into `terminal`; passing `xcu` selects `terminal` too.
if [[ "$COMPONENTS" != all ]]; then
    IFS=',' read -r -a _req_comps <<< "$COMPONENTS"
    _norm_comps=()
    for _c in "${_req_comps[@]}"; do
        [[ "$_c" == xcu ]] && _c="terminal"
        _norm_comps+=("$_c")
    done
    COMPONENTS="$(IFS=,; printf '%s' "${_norm_comps[*]}")"
fi
selected() { [[ "$COMPONENTS" == all || ",$COMPONENTS," == *",$1,"* ]]; }
INSTALL_PRIV=()
if [[ "$(id -u)" != "0" ]]; then INSTALL_PRIV=(sudo); fi
STATE_DIR=/var/lib/voltrix/session-service
CHANGES=()

if [[ "$MODE" == disable ]]; then
    "${INSTALL_PRIV[@]}" systemctl disable --now voltrix.service || true
    "${INSTALL_PRIV[@]}" rm -f /etc/systemd/system/voltrix.service
    if [[ -f "$STATE_DIR/default-target" ]]; then
        previous_target="$(cat "$STATE_DIR/default-target")"
        if [[ -n "$previous_target" ]]; then "${INSTALL_PRIV[@]}" systemctl set-default "$previous_target"; fi
    fi
    if [[ -f "$STATE_DIR/display-manager-enabled" ]] && [[ "$(cat "$STATE_DIR/display-manager-enabled")" == yes ]]; then
        dm_link="$(cat "$STATE_DIR/display-manager-link" 2>/dev/null || true)"
        if [[ "$dm_link" == /* ]]; then
            dm_target="$(readlink -f "$dm_link" 2>/dev/null || true)"
        else
            dm_target="$(readlink -f "/etc/systemd/system/$dm_link" 2>/dev/null || true)"
        fi
        if [[ -n "$dm_link" && "$dm_link" != *greetd* && -f "$dm_target" ]]; then
            "${INSTALL_PRIV[@]}" install -d /etc/systemd/system
            "${INSTALL_PRIV[@]}" ln -sfn "$dm_link" /etc/systemd/system/display-manager.service
            "${INSTALL_PRIV[@]}" systemctl enable "$(basename "$dm_link")" || true
        fi
    fi
    if [[ -f "$STATE_DIR/getty-tty2-enabled" ]] && [[ "$(cat "$STATE_DIR/getty-tty2-enabled")" == no ]]; then
        "${INSTALL_PRIV[@]}" systemctl disable getty@tty2.service || true
    fi
    "${INSTALL_PRIV[@]}" systemctl daemon-reload
    CHANGES+=("Disabled voltrix.service and removed its direct-session unit." "Restored the saved default target and prior non-greetd display-manager link when recorded.")
    printf 'Changes made:\n'; printf '  - %s\n' "${CHANGES[@]}"
    echo 'Direct Voltrix session service disabled; saved system target restored where recorded.'
    exit 0
fi

if [[ -z "$SESSION_USER" || "$SESSION_USER" == root ]]; then
    echo 'Choose a non-root session account with --user NAME (for example --user youruser).' >&2
    exit 1
fi
getent passwd "$SESSION_USER" >/dev/null || { echo "Unknown session user: $SESSION_USER" >&2; exit 1; }

DM_LINK=""
DM_TARGET=""
if [[ -L /etc/systemd/system/display-manager.service ]]; then
    DM_LINK="$(readlink /etc/systemd/system/display-manager.service 2>/dev/null || true)"
    DM_TARGET="$(readlink -f /etc/systemd/system/display-manager.service 2>/dev/null || true)"
fi
if [[ -n "$DM_TARGET" && "$DM_TARGET" != */voltrix.service && "$REPLACE_DISPLAY_MANAGER" == 0 ]]; then
    printf 'Another display manager is enabled: %s\n' "$DM_TARGET" >&2
    printf 'To replace it for direct tty1 login, rerun: sudo %q --enable-session-service --user %q --replace-display-manager\n' "$ROOT_DIR/Install.sh" "$SESSION_USER" >&2
    exit 1
fi

if [[ ! -e "$STATE_DIR/initialized" ]]; then
    "${INSTALL_PRIV[@]}" install -d -m755 "$STATE_DIR"
    "${INSTALL_PRIV[@]}" systemctl get-default | "${INSTALL_PRIV[@]}" tee "$STATE_DIR/default-target" >/dev/null
    if [[ -n "$DM_LINK" ]]; then printf '%s\n' "$DM_LINK" | "${INSTALL_PRIV[@]}" tee "$STATE_DIR/display-manager-link" >/dev/null; fi
    if systemctl is-enabled --quiet display-manager.service 2>/dev/null; then echo yes | "${INSTALL_PRIV[@]}" tee "$STATE_DIR/display-manager-enabled" >/dev/null; else echo no | "${INSTALL_PRIV[@]}" tee "$STATE_DIR/display-manager-enabled" >/dev/null; fi
    if systemctl is-enabled --quiet getty@tty2.service 2>/dev/null; then echo yes | "${INSTALL_PRIV[@]}" tee "$STATE_DIR/getty-tty2-enabled" >/dev/null; else echo no | "${INSTALL_PRIV[@]}" tee "$STATE_DIR/getty-tty2-enabled" >/dev/null; fi
    "${INSTALL_PRIV[@]}" touch "$STATE_DIR/initialized"
fi
if [[ -n "$DM_TARGET" && "$REPLACE_DISPLAY_MANAGER" == 1 ]]; then
    "${INSTALL_PRIV[@]}" systemctl disable display-manager.service "$(basename "$DM_TARGET")"
    CHANGES+=("Disabled conflicting display manager $DM_TARGET as explicitly requested.")
    echo "Disabled conflicting display manager: $DM_TARGET"
fi

printf '%s\n' 'Building and installing Voltrix as a direct systemd PAM session on tty1.'
"$ROOT_DIR/Build.sh" --components "$COMPONENTS"
VOLTRIX_RECOVERY_SKIP_BUILD=1 VOLTRIX_RECOVERY_BUILD_DIR="$BUILD_DIR/recovery" VOLTRIX_SOURCE_DIR="$ROOT_DIR" VOLTRIX_NO_RESTART="$NO_RESTART" bash "$RECOVERY_DIR/Install.sh"
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/vlt.config" /usr/local/bin/vlt.config
for device_profile in "$ROOT_DIR"/Manager/device-profiles/*.json; do
    "${INSTALL_PRIV[@]}" install -Dm644 "$device_profile" "/usr/share/voltrix/device-profiles/$(basename "$device_profile")"
done
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/vlt.hardware" /usr/local/bin/vlt.hardware
if [[ ! -e /etc/modprobe.d/voltrix-bluetooth.conf ]]; then
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/voltrix-bluetooth.conf" /etc/modprobe.d/voltrix-bluetooth.conf
fi
if [[ ! -e /etc/modprobe.d/voltrix-lenovo-fans.conf ]]; then
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/voltrix-lenovo-fans.conf" /etc/modprobe.d/voltrix-lenovo-fans.conf
fi
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/vlt.radio" /usr/local/bin/vlt.radio
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/vlt.usb" /usr/local/bin/vlt.usb
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/vlt.power" /usr/local/bin/vlt.power
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/vlt.memory" /usr/local/bin/vlt.memory
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/vlt.cursor" /usr/local/bin/vlt.cursor
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/vlt.audio" /usr/local/bin/vlt.audio
# VoltBtr (Bootrunner): installs the helper and theme files only. It never touches GRUB/Plymouth until `vlt boot ...` is run.
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Bootrunner/vlt.btr" /usr/local/bin/vlt.btr
"${INSTALL_PRIV[@]}" bash -c 'rm -rf /usr/share/voltbtr && mkdir -p /usr/share/voltbtr && cp -r "$1"/. /usr/share/voltbtr/' bash "$ROOT_DIR/Bootrunner/theme"
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/voltrix-radio.service" /etc/systemd/system/voltrix-radio.service
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/voltrix-usb.service" /etc/systemd/system/voltrix-usb.service
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/voltrix-external-mount" /usr/local/sbin/voltrix-external-mount
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/voltrix-external-mount@.service" /etc/systemd/system/voltrix-external-mount@.service
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/udisks2-mount-options.conf" /etc/udisks2/mount_options.conf
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/90-voltrix-radio" /etc/NetworkManager/dispatcher.d/90-voltrix-radio
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/90-voltrix-radio.rules" /etc/udev/rules.d/90-voltrix-radio.rules
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/90-voltrix-usb.rules" /etc/udev/rules.d/90-voltrix-usb.rules
"${INSTALL_PRIV[@]}" systemctl daemon-reload
"${INSTALL_PRIV[@]}" systemctl enable voltrix-radio.service
"${INSTALL_PRIV[@]}" systemctl enable voltrix-usb.service
"${INSTALL_PRIV[@]}" udevadm control --reload-rules
if "${INSTALL_PRIV[@]}" systemctl is-active --quiet udisks2.service 2>/dev/null; then
    "${INSTALL_PRIV[@]}" systemctl restart udisks2.service || true
fi
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/start-desktop.sh" /usr/local/bin/voltrix-session-start
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/voltrix-supervisor" /usr/local/bin/voltrix-supervisor
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/voltrix-hardware-watch.service" /usr/lib/systemd/user/voltrix-hardware-watch.service
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/90-voltrix-audio-defaults.conf" /etc/wireplumber/wireplumber.conf.d/90-voltrix-audio-defaults.conf
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/90-voltrix-pipewire-stability.conf" /etc/pipewire/pipewire.conf.d/90-voltrix-pipewire-stability.conf
# File chooser for the whole session: a portal backend that opens Filewave, so browsers (Opera GX, Chrome, Firefox) and
# GTK/Qt apps get the same chooser as Settings, with no GTK/zenity/KDE dialog.
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/voltrix-portal" /usr/local/bin/voltrix-portal
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/portal/voltrix.portal" /usr/share/xdg-desktop-portal/portals/voltrix.portal
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/portal/voltrix-portals.conf" /usr/share/xdg-desktop-portal/voltrix-portals.conf
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/portal/org.freedesktop.impl.portal.desktop.voltrix.service" /usr/share/dbus-1/services/org.freedesktop.impl.portal.desktop.voltrix.service
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/portal/xdg-desktop-portal-voltrix.service" /usr/lib/systemd/user/xdg-desktop-portal-voltrix.service
# Folders: "Show in folder" from browsers/Electron/Telegram (org.freedesktop.FileManager1) and xdg-open of a folder open Filewave.
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/voltrix-filemanager" /usr/local/bin/voltrix-filemanager
# Mont is the Voltrix interface font: every app asks for it by name, so it is installed before any of them start.
# The Mont files are not redistributed with the source; add your own licensed copies to branding/fonts/mont/ to install them.
for font in "$ROOT_DIR"/branding/fonts/mont/*.otf; do
    [[ -e "$font" ]] || continue
    "${INSTALL_PRIV[@]}" install -Dm644 "$font" "/usr/share/fonts/voltrix/$(basename "$font")"
done
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/branding/fonts/60-voltrix-mont.conf" /etc/fonts/conf.d/60-voltrix-mont.conf
"${INSTALL_PRIV[@]}" install -d /usr/share/fonts/voltrix
"${INSTALL_PRIV[@]}" fc-cache -f /usr/share/fonts/voltrix
for wp in "$ROOT_DIR"/assets/wallpaper0*.png; do
    [[ -e "$wp" ]] || continue
    "${INSTALL_PRIV[@]}" install -Dm644 "$wp" "/usr/share/voltrix/wallpapers/$(basename "$wp")"
done
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/voltrix-default-filemanager" /usr/local/bin/voltrix-default-filemanager
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/portal/org.freedesktop.FileManager1.service" /usr/share/dbus-1/services/org.freedesktop.FileManager1.service
"${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/portal/voltrix-filewave.desktop" /usr/share/applications/voltrix-filewave.desktop
if selected filewave; then
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Filewave/vlt.flw" /usr/local/bin/vlt.flw
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/filewave.svg" /usr/share/icons/hicolor/scalable/apps/voltrix-filewave.svg
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/filewave.png" /usr/share/icons/hicolor/256x256/apps/voltrix-filewave.png
fi
if selected arx; then
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/XoArx/vlt.arx" /usr/local/bin/vlt.arx
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/XoArx/voltrix-arx.desktop" /usr/share/applications/voltrix-arx.desktop
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/XoArx/xoarx-mime.xml" /usr/share/mime/packages/voltrix-xoarx.xml
    "${INSTALL_PRIV[@]}" update-mime-database /usr/share/mime
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/arx.svg" /usr/share/icons/hicolor/scalable/apps/voltrix-arx.svg
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/arx.png" /usr/share/icons/hicolor/256x256/apps/voltrix-arx.png
fi
# HIDE replaces the old VoltDoc "IDE": its desktop entry and icons go, HIDE's come in.
if selected hide; then
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/HIDE/vlt.hde" /usr/local/bin/vlt.hde
    "${INSTALL_PRIV[@]}" rm -f /usr/share/applications/voltide.desktop /usr/local/bin/vlt.ide /usr/share/icons/hicolor/scalable/apps/voltide.svg /usr/share/icons/hicolor/256x256/apps/voltide.png
    "${INSTALL_PRIV[@]}" rm -f /usr/share/applications/voltrix-ide.desktop /usr/share/icons/hicolor/scalable/apps/voltrix-ide.svg /usr/share/icons/hicolor/256x256/apps/voltrix-ide.png
    "${INSTALL_PRIV[@]}" rm -rf /usr/lib/voltrix/ide /usr/lib/voltrix/doc
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/HIDE/voltrix-hide.desktop" /usr/share/applications/voltrix-hide.desktop
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/HIDE/voltrix-hide-lite.desktop" /usr/share/applications/voltrix-hide-lite.desktop
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/hide.svg" /usr/share/icons/hicolor/scalable/apps/voltrix-hide.svg
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/hide.png" /usr/share/icons/hicolor/256x256/apps/voltrix-hide.png
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/hide-lite.svg" /usr/share/icons/hicolor/scalable/apps/voltrix-hide-lite.svg
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/hide-lite.png" /usr/share/icons/hicolor/256x256/apps/voltrix-hide-lite.png
fi
"${INSTALL_PRIV[@]}" bash "$COMPOSITOR_DIR/install-tree.sh" "$BUILD_DIR/app-registry" /usr/lib/voltrix-app-registry
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/vlt.scanner" /usr/local/bin/vlt.scanner
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/vlt" /usr/local/bin/vlt
# The command used to be called `voltrix`; remove the old name so only `vlt` exists.
"${INSTALL_PRIV[@]}" rm -f /usr/local/bin/voltrix
# Subproject commands are now vlt.<name>; remove the old names so only the new ones exist (keep `xcu` merged with Terminal).
"${INSTALL_PRIV[@]}" rm -f /usr/local/bin/voltrix-config /usr/local/bin/voltrix-hardware /usr/local/bin/voltrix-power /usr/local/bin/voltrix-radio \
    /usr/local/bin/voltrix-scanner /usr/local/bin/voltbtr /usr/local/bin/musify
# The Musify command (musify play, pause, status ...): built with VoltMsc, which Install.sh installs below with the rest of the shell.
if selected msc; then
    "${INSTALL_PRIV[@]}" rm -f /usr/local/bin/vlt.msc
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Musify/vlt.msf" /usr/local/bin/vlt.msf
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Musify/voltrix-musify.desktop" /usr/share/applications/voltrix-musify.desktop
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/musify.svg" /usr/share/icons/hicolor/scalable/apps/voltrix-musify.svg
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/musify.png" /usr/share/icons/hicolor/256x256/apps/voltrix-musify.png
fi
if selected aur; then
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Aurevia/vlt.arv" /usr/local/bin/vlt.arv
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/portal/voltrix-mimeapps.list" /etc/xdg/voltrix-mimeapps.list
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Aurevia/voltrix-aurevia.desktop" /usr/share/applications/voltrix-aurevia.desktop
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/aurevia.svg" /usr/share/icons/hicolor/scalable/apps/voltrix-aurevia.svg
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/aurevia.png" /usr/share/icons/hicolor/256x256/apps/voltrix-aurevia.png
fi
if selected medialux; then
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Medialux/vlt.mlx" /usr/local/bin/vlt.mlx
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Medialux/voltrix-medialux.desktop" /usr/share/applications/voltrix-medialux.desktop
    # Refresh the file-type cache so "Open with" and default-app pickers list Medialux for photos and videos.
    "${INSTALL_PRIV[@]}" update-desktop-database -q /usr/share/applications 2>/dev/null || true
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/medialux.svg" /usr/share/icons/hicolor/scalable/apps/voltrix-medialux.svg
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/medialux.png" /usr/share/icons/hicolor/256x256/apps/voltrix-medialux.png
fi
if selected afx; then
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Ariasphere/native/build/voltrix-ariasphere" /usr/local/bin/voltrix-ariasphere
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Ariasphere/native/ariasphere-rt-priority.sh" /usr/local/bin/voltrix-ariasphere-rt
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Ariasphere/vlt.afx" /usr/local/bin/vlt.afx
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Ariasphere/voltrix-ariasphere.service" /usr/lib/systemd/user/voltrix-ariasphere.service
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Ariasphere/voltrix-ariasphere.desktop" /usr/share/applications/voltrix-ariasphere.desktop
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/ariasphere.svg" /usr/share/icons/hicolor/scalable/apps/voltrix-ariasphere.svg
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Launcher/Assets/app-icons/ariasphere.png" /usr/share/icons/hicolor/256x256/apps/voltrix-ariasphere.png
    "${INSTALL_PRIV[@]}" rm -f /usr/share/voltrix/ariasphere/presets/*.fac
    for preset_file in "$ROOT_DIR"/Ariasphere/native/presets/*.xafx; do
        "${INSTALL_PRIV[@]}" install -Dm644 "$preset_file" "/usr/share/voltrix/ariasphere/presets/$(basename "$preset_file")"
    done
    CHANGES+=("Installed VoltAfx (Ariasphere Audio FX) GUI, PipeWire DfxDsp daemon, factory presets, and vlt.afx CLI.")
fi
# Merged XCU Terminal component: xcu CLI (installed as both `xcu` and `vlt.xcu`), xalme AI CLI, and voltrix-terminal launcher.
if selected settings; then
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Settings/vlt.set" /usr/local/bin/vlt.set
fi
if selected terminal; then
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/XCU/xcu/target/release/xcu" /usr/local/bin/xcu
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/XCU/xcu/target/release/xcu" /usr/local/bin/vlt.xcu
    "${INSTALL_PRIV[@]}" ln -sfn /usr/lib/voltrix/terminal/Voltrix.Terminal /usr/local/bin/voltrix-terminal
    xalme_wrapper="$(mktemp)"
    printf '#!/bin/sh\nPYTHONPATH="%s${PYTHONPATH:+:$PYTHONPATH}" exec python3 -c "import sys; from xalme_cli.cli import main; sys.exit(main())" "$@"\n' "$ROOT_DIR/XCU/xalme-cli" > "$xalme_wrapper"
    "${INSTALL_PRIV[@]}" install -Dm755 "$xalme_wrapper" /usr/local/bin/xalme
    rm -f "$xalme_wrapper"
fi
if [[ "$COMPONENTS" != all && -d /usr/lib/voltrix ]]; then
    for sub_comp in filewave:filewave arx:arx doc:doc msc:msc aur:aurevia medialux:medialux afx:afx hide:hide ide:ide terminal:terminal settings:settings raven:raven; do
        comp_name="${sub_comp%%:*}"
        sub_dir="${sub_comp#*:}"
        if ! selected "$comp_name" && [[ ! -d "$BUILD_DIR/shell/$sub_dir" && -d "/usr/lib/voltrix/$sub_dir" ]]; then
            cp -a "/usr/lib/voltrix/$sub_dir" "$BUILD_DIR/shell/$sub_dir"
        fi
    done
    if ! selected desktop && [[ ! -e "$BUILD_DIR/shell/VoltDsk" ]]; then
        cp -a /usr/lib/voltrix/VoltDsk* "$BUILD_DIR/shell/" 2>/dev/null || true
    fi
    if ! selected welcomer && [[ ! -e "$BUILD_DIR/shell/VoltWlc" ]]; then
        cp -a /usr/lib/voltrix/VoltWlc* "$BUILD_DIR/shell/" 2>/dev/null || true
    fi
    if ! selected lockscreen && [[ ! -e "$BUILD_DIR/shell/VoltLck" ]]; then
        cp -a /usr/lib/voltrix/VoltLck* "$BUILD_DIR/shell/" 2>/dev/null || true
    fi
fi
"${INSTALL_PRIV[@]}" install -Dm755 "$COMPOSITOR_DIR/target/release/voltrix-compositor" /usr/local/bin/voltrix-compositor
"${INSTALL_PRIV[@]}" bash "$COMPOSITOR_DIR/install-tree.sh" "$BUILD_DIR/shell" /usr/lib/voltrix
# After the tree above, which replaces /usr/lib/voltrix.
if selected raven && [[ -x "$ROOT_DIR/build/raven/raven-run" ]]; then
    "${INSTALL_PRIV[@]}" mkdir -p /usr/lib/voltrix/raven
    "${INSTALL_PRIV[@]}" cp -a "$ROOT_DIR/build/raven/." /usr/lib/voltrix/raven/
    "${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Raven/vlt.raven" /usr/local/bin/vlt.raven
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Raven/voltrix-raven.desktop" /usr/share/applications/voltrix-raven.desktop
    "${INSTALL_PRIV[@]}" install -Dm644 "$ROOT_DIR/Manager/portal/voltrix-mimeapps.list" /etc/xdg/voltrix-mimeapps.list
    "${INSTALL_PRIV[@]}" update-desktop-database -q /usr/share/applications 2>/dev/null || true
    CHANGES+=("Installed RAVEN; .apk files open with it.")
fi
"${INSTALL_PRIV[@]}" install -Dm644 "$COMPOSITOR_DIR/share/wayland-sessions/voltrix.desktop" /usr/share/wayland-sessions/voltrix.desktop
"${INSTALL_PRIV[@]}" bash "$COMPOSITOR_DIR/install-tree.sh" "$BUILD_DIR/session" /usr/lib/voltrix-session
if selected launcher; then
    "${INSTALL_PRIV[@]}" bash "$COMPOSITOR_DIR/install-tree.sh" "$BUILD_DIR/launcher" /usr/lib/voltrix-launcher
fi
"${INSTALL_PRIV[@]}" install -Dm755 "$ROOT_DIR/Manager/voltrix-service-prepare" /usr/local/libexec/voltrix-service-prepare
"${INSTALL_PRIV[@]}" install -o root -g root -Dm4755 "$BUILD_DIR/voltrix-session-switch" /usr/local/libexec/voltrix-session-switch
unit_tmp="$(mktemp)"
sed "s/@VOLTRIX_SESSION_USER@/$SESSION_USER/g" "$ROOT_DIR/Manager/voltrix.service" > "$unit_tmp"
"${INSTALL_PRIV[@]}" install -Dm644 "$unit_tmp" /etc/systemd/system/voltrix.service
rm -f "$unit_tmp"
user_tmp="$(mktemp)"
printf '%s\n' "$SESSION_USER" > "$user_tmp"
"${INSTALL_PRIV[@]}" install -Dm644 "$user_tmp" "$STATE_DIR/user"
rm -f "$user_tmp"

# Remove files left by earlier XIME4L installs only after Voltrix copies exist.
LEGACY_PATHS=(/usr/local/bin/xime /usr/local/bin/xime-config /usr/local/bin/xime-hardware /usr/local/bin/xime.recovery /usr/local/bin/xime4l-compositor /usr/local/bin/xime4l-session-start /usr/local/bin/xime4l-session-greeter /usr/local/libexec/xime4l-service-prepare /usr/local/libexec/xime4l-recovery-console /usr/lib/xime4l /usr/lib/xime4l-session /usr/lib/xime4l-launcher /usr/lib/xime4l-recovery /usr/share/xime4l /usr/share/wayland-sessions/xime4l.desktop /etc/systemd/system/xime.service /etc/systemd/system/xime.recovery.service)
for old_path in "${LEGACY_PATHS[@]}"; do "${INSTALL_PRIV[@]}" rm -rf -- "$old_path"; done
"${INSTALL_PRIV[@]}" systemctl set-default graphical.target
for hardware_unit in NetworkManager.service bluetooth.service; do
    load_state="$("${INSTALL_PRIV[@]}" systemctl show --property=LoadState --value "$hardware_unit" 2>/dev/null || true)"
    if [[ -n "$load_state" && "$load_state" != not-found ]]; then
        if "${INSTALL_PRIV[@]}" systemctl enable --now "$hardware_unit"; then
            CHANGES+=("Enabled and started $hardware_unit for automatic Wi-Fi/Bluetooth availability.")
        else
            echo "Warning: could not enable/start optional hardware service $hardware_unit." >&2
        fi
    fi
done
"${INSTALL_PRIV[@]}" systemctl enable voltrix.service
"${INSTALL_PRIV[@]}" systemctl enable getty@tty2.service
"${INSTALL_PRIV[@]}" systemctl daemon-reload
SESSION_UID="$(id -u "$SESSION_USER")"
SESSION_RUNTIME="/run/user/$SESSION_UID"
if [[ -S "$SESSION_RUNTIME/bus" ]]; then
    if [[ "$(id -u)" == "$SESSION_UID" ]]; then
        user_systemctl() {
            env XDG_RUNTIME_DIR="$SESSION_RUNTIME" DBUS_SESSION_BUS_ADDRESS="unix:path=$SESSION_RUNTIME/bus" systemctl --user "$@"
        }
    elif command -v runuser >/dev/null 2>&1; then
        user_systemctl() {
            runuser -u "$SESSION_USER" -- env XDG_RUNTIME_DIR="$SESSION_RUNTIME" DBUS_SESSION_BUS_ADDRESS="unix:path=$SESSION_RUNTIME/bus" systemctl --user "$@"
        }
    else
        user_systemctl() { return 1; }
    fi
    # --no-restart: enable the watcher for the next start but leave running user services untouched.
    if ((NO_RESTART)); then
        watcher_ok=0; user_systemctl daemon-reload && user_systemctl enable voltrix-hardware-watch.service && watcher_ok=1
        if selected afx; then user_systemctl enable voltrix-ariasphere.service || true; fi
    else
        watcher_ok=0; user_systemctl daemon-reload && user_systemctl enable --now voltrix-hardware-watch.service \
            && user_systemctl restart voltrix-hardware-watch.service && watcher_ok=1
        if selected afx; then user_systemctl enable --now voltrix-ariasphere.service && user_systemctl restart voltrix-ariasphere.service || true; fi
    fi
    if ((watcher_ok)); then
        CHANGES+=("Enabled the single-instance audio/connectivity watcher in the $SESSION_USER user service manager; restored saved audio profiles where available.")
        # A per-user portal config overrides the system one, so make sure it also routes the file chooser to Voltrix;
        # then clear any start-limit state of the portal services and reload them.
        SESSION_HOME="$(getent passwd "$SESSION_USER" | cut -d: -f6)"
        portal_user_conf="$SESSION_HOME/.config/xdg-desktop-portal/voltrix-portals.conf"
        as_session_user() { if [[ "$(id -u)" == "$SESSION_UID" ]]; then "$@"; else runuser -u "$SESSION_USER" -- "$@"; fi; }
        # Folders open with Filewave unless the user already has a working file manager as the default (see the helper).
        as_session_user /usr/local/bin/voltrix-default-filemanager || true
        if [[ -f "$portal_user_conf" ]]; then
            as_session_user sed -i -e '/^org.freedesktop.impl.portal.FileChooser=/d' -e '/^\[preferred\]/a org.freedesktop.impl.portal.FileChooser=voltrix' "$portal_user_conf" || true
        fi
        if ((NO_RESTART == 0)); then
            user_systemctl reset-failed 'xdg-desktop-portal*.service' 2>/dev/null || true
            user_systemctl restart xdg-desktop-portal.service 2>/dev/null || true
        fi
        if [[ -S "$SESSION_RUNTIME/voltrix-supervisor.sock" ]]; then
            if as_session_user env XDG_RUNTIME_DIR="$SESSION_RUNTIME" /usr/local/bin/vlt standby >/dev/null 2>&1; then
                CHANGES+=("Staged the updated Voltrix compositor in standby (run 'vlt reload' to switch seamlessly).")
            fi
        fi
        CHANGES+=("Installed the Voltrix file-chooser portal backend (Filewave) and reloaded the desktop portal.")
    else
        echo "Warning: could not start the $SESSION_USER hardware watcher now; it will be started by the next Voltrix session." >&2
    fi
else
    echo "User service manager for $SESSION_USER is not running; the Voltrix startup script will start the hardware watcher later." >&2
fi
CHANGES+=("Built and installed Voltrix binaries and shell." "Installed direct PAM unit for $SESSION_USER on tty1 and enabled it at graphical.target." "Enabled getty@tty2 as the text-login fallback." "Kept voltrix.service stopped; no session was started.")
printf 'Changes made:\n'; printf '  - %s\n' "${CHANGES[@]}"
printf 'Installed and enabled the direct PAM session for %s. It was not started. Reboot, or run sudo systemctl start voltrix from a TTY. Ctrl+Alt+F2 remains the text-login fallback.\n' "$SESSION_USER"
printf 'To preview inside your current graphical desktop, run %q\n' "$ROOT_DIR/Preview.sh"
