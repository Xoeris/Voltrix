#!/usr/bin/env bash
set -Eeuo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
VOLTRIX_BIN="$(command -v vlt || true)"
[[ -n "$VOLTRIX_BIN" ]] || VOLTRIX_BIN="$ROOT_DIR/Manager/vlt"

# Dependency checks run before the interactive wizard, and can be used in
# non-interactive CI with --check-deps. Package installation is Arch/pacman-only.
# Native libraries correspond to the Smithay backend features in Cargo.toml.
REQUIRED_PACKAGES=(
    base-devel pkgconf git python rust cargo
    wayland libxkbcommon libinput libseat systemd-libs
    libdrm libgbm mesa libglvnd pixman libdisplay-info
    xorg-xwayland
)
OPTIONAL_PACKAGES=(
    pipewire pipewire-pulse wireplumber networkmanager
    bluez bluez-utils brightnessctl playerctl ffmpeg imagemagick
    wl-clipboard socat
    webkit2gtk-4.1 gst-plugins-good gst-libav
)
MISSING_REQUIRED=()
MISSING_OPTIONAL=()

have_dotnet_sdk() {
    command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks 2>/dev/null | grep -Eq "^$1\."
}
have_rust_toolchain() {
    command -v cargo >/dev/null 2>&1 && command -v rustc >/dev/null 2>&1 && return 0
    [[ -x "${CARGO_HOME:-$HOME/.cargo}/bin/cargo" && -x "${CARGO_HOME:-$HOME/.cargo}/bin/rustc" ]]
}
detect_pkg_manager() {
    if command -v pacman >/dev/null 2>&1; then echo pacman
    elif command -v apt-get >/dev/null 2>&1; then echo apt
    elif command -v dnf >/dev/null 2>&1; then echo dnf
    elif command -v zypper >/dev/null 2>&1; then echo zypper
    elif command -v xbps-install >/dev/null 2>&1; then echo xbps
    elif command -v apk >/dev/null 2>&1; then echo apk
    else echo unknown
    fi
}
install_distro_dependencies() {
    local pm="$1"
    local -a privilege=()
    if (( EUID != 0 )); then privilege=(sudo); fi
    case "$pm" in
        apt)
            "${privilege[@]}" apt-get update
            "${privilege[@]}" apt-get install -y \
                build-essential pkg-config git curl ffmpeg \
                libwayland-dev libxkbcommon-dev libinput-dev libgbm-dev libdrm-dev libudev-dev libseat-dev libpixman-1-dev \
                pipewire wireplumber network-manager bluez xwayland
            ;;
        dnf)
            "${privilege[@]}" dnf install -y \
                gcc gcc-c++ pkgconf-pkg-config git curl ffmpeg \
                wayland-devel libxkbcommon-devel libinput-devel mesa-libgbm-devel libdrm-devel systemd-devel libseat-devel pixman-devel \
                pipewire wireplumber NetworkManager bluez xorg-x11-server-Xwayland
            ;;
        zypper)
            "${privilege[@]}" zypper --non-interactive install \
                gcc gcc-c++ pkg-config git curl ffmpeg \
                wayland-devel libxkbcommon-devel libinput-devel Mesa-libGLESv2-devel libgbm-devel libdrm-devel libudev-devel libseat-devel pixman-devel \
                pipewire wireplumber NetworkManager bluez xwayland
            ;;
        xbps)
            "${privilege[@]}" xbps-install -Sy \
                base-devel pkg-config git curl ffmpeg \
                wayland-devel libxkbcommon-devel libinput-devel mesa-devel libdrm-devel eudev-libudev-devel seatd-devel pixman-devel \
                pipewire wireplumber NetworkManager bluez xorg-server-xwayland
            ;;
        apk)
            "${privilege[@]}" apk add --no-cache \
                build-base pkgconf git curl ffmpeg \
                wayland-dev libxkbcommon-dev libinput-dev mesa-dev libdrm-dev eudev-dev seatd-dev pixman-dev \
                pipewire wireplumber networkmanager bluez xwayland
            ;;
        *)
            printf 'Unsupported package manager. Install dependencies manually from README.md.\n' >&2
            return 2
            ;;
    esac
}
check_dependencies() {
    MISSING_REQUIRED=()
    MISSING_OPTIONAL=()
    local pm; pm="$(detect_pkg_manager)"
    if [[ "$pm" != pacman ]]; then
        printf '\n=== Voltrix dependency detection (%s) ===\n' "$pm"
        if ! have_rust_toolchain; then MISSING_REQUIRED+=(rust); fi
        if ! have_dotnet_sdk 8; then MISSING_REQUIRED+=(dotnet-sdk-8.0); fi
        if ! have_dotnet_sdk 10; then MISSING_REQUIRED+=(dotnet-sdk-10.0); fi
        if ! command -v ffmpeg >/dev/null 2>&1; then MISSING_REQUIRED+=(ffmpeg); fi
        if ((${#MISSING_REQUIRED[@]})); then
            printf 'Missing build/runtime requirements:\n'
            printf '  %s\n' "${MISSING_REQUIRED[@]}"
        else
            printf 'Core build/runtime toolchains detected for %s.\n' "$pm"
        fi
        return $((${#MISSING_REQUIRED[@]} > 0))
    fi
    local pkg
    for pkg in "${REQUIRED_PACKAGES[@]}"; do
        # Existing rustup-managed Rust/Cargo toolchains satisfy the requirement.
        if [[ "$pkg" == rust || "$pkg" == cargo ]] && have_rust_toolchain; then continue; fi
        if ! pacman -Qq "$pkg" >/dev/null 2>&1; then MISSING_REQUIRED+=("$pkg"); fi
    done
    if ! have_dotnet_sdk 8; then MISSING_REQUIRED+=(dotnet-sdk-8.0); fi
    if ! have_dotnet_sdk 10; then MISSING_REQUIRED+=(dotnet-sdk-10.0); fi
    for pkg in "${OPTIONAL_PACKAGES[@]}"; do
        if ! pacman -Qq "$pkg" >/dev/null 2>&1; then MISSING_OPTIONAL+=("$pkg"); fi
    done
    printf '\n=== Voltrix dependency detection ===\n'
    if ((${#MISSING_REQUIRED[@]})); then
        printf 'Missing build/runtime requirements:\n'
        printf '  %s\n' "${MISSING_REQUIRED[@]}"
    else
        printf 'All required Arch packages and .NET 8/10 SDKs detected.\n'
    fi
    if ((${#MISSING_OPTIONAL[@]})); then
        printf '\nMissing optional desktop integrations:\n'
        printf '  %s\n' "${MISSING_OPTIONAL[@]}"
    fi
    printf '\nNote: native build dependencies may vary with GPU drivers and enabled Cargo features.\n'
    ((${#MISSING_REQUIRED[@]} == 0))
}
install_dependencies() {
    local include_optional="${1:-0}"
    local pm; pm="$(detect_pkg_manager)"
    if [[ "$pm" != pacman ]]; then
        install_distro_dependencies "$pm"
        return $?
    fi
    check_dependencies || true
    local -a to_install=("${MISSING_REQUIRED[@]}")
    if [[ "$include_optional" == 1 ]]; then to_install+=("${MISSING_OPTIONAL[@]}"); fi
    if ((${#to_install[@]} == 0)); then echo 'No packages to install for the selected category.'; return 0; fi
    printf '\nPackages to install:\n'; printf '  %s\n' "${to_install[@]}"
    # Verify package names against the configured pacman repositories before
    # invoking the package manager. Never silently skip missing SDK packages.
    local pkg
    for pkg in "${to_install[@]}"; do
        if ! pacman -Si "$pkg" >/dev/null 2>&1; then
            printf 'Package %s is not available in enabled pacman repositories. Configure an appropriate repository or install manually.\n' "$pkg" >&2
            return 1
        fi
    done
    local -a privilege=()
    if (( EUID != 0 )); then privilege=(sudo); fi
    "${privilege[@]}" pacman -Syu --needed -- "${to_install[@]}"
    printf '\nRechecking after package installation...\n'
    check_dependencies
}

case "${1:-}" in
    --check-deps)
        check_dependencies
        exit $?
        ;;
    --install-deps)
        install_dependencies 0
        exit $?
        ;;
    --install-deps-all)
        install_dependencies 1
        exit $?
        ;;
    --help|-h)
        printf 'Usage: %s [--check-deps | --install-deps | --install-deps-all]\n' "$0"
        exit 0
        ;;
    '') ;;
    *) printf 'Unknown argument: %s\n' "$1" >&2; exit 2 ;;
esac

if [[ ! -t 0 || ! -t 1 ]]; then
    printf 'Installer.sh needs an interactive terminal. Run it in Kitty or another Linux terminal.\n' >&2
    exit 2
fi

if command -v tput >/dev/null 2>&1; then
    C_RESET="$(tput sgr0 2>/dev/null || true)"
    C_BOLD="$(tput bold 2>/dev/null || true)"
    C_GOLD="$(tput setaf 3 2>/dev/null || true)"
    C_CYAN="$(tput setaf 6 2>/dev/null || true)"
    C_DIM="$(tput dim 2>/dev/null || true)"
    C_RED="$(tput setaf 1 2>/dev/null || true)"
else
    C_RESET=''; C_BOLD=''; C_GOLD=''; C_CYAN=''; C_DIM=''; C_RED=''
fi

PAGE=0
PAGES=(Start About Licensing Notice Setup Theme Settings Adjustments Profile Advanced Finish)

render() {
    clear 2>/dev/null || true
    printf '%s%sV O L T R I X  •  INTERACTIVE SETUP%s\n' "$C_BOLD" "$C_GOLD" "$C_RESET"
    printf '%s%s%s\n' "$C_DIM" '──────────────────────────────────────────────────────────────────────────────' "$C_RESET"
    local i
    for i in "${!PAGES[@]}"; do
        if (( i == PAGE )); then printf ' %s[%s]%s ' "$C_GOLD" "${PAGES[i]}" "$C_RESET"; else printf ' %s%s%s ' "$C_DIM" "${PAGES[i]}" "$C_RESET"; fi
    done
    printf '\n%s%s%s\n\n' "$C_DIM" '──────────────────────────────────────────────────────────────────────────────' "$C_RESET"
}

pause() { printf '\n%sPress Enter to continue…%s' "$C_DIM" "$C_RESET"; IFS= read -r _ || true; }
ask() { local prompt="$1" __name="$2" value; printf '%s' "$prompt"; IFS= read -r value || return 1; printf -v "$__name" '%s' "$value"; }
menu() {
    local title="$1"; shift
    local -a choices=("$@")
    local answer i
    MENU_RESULT=''
    printf '%s%s%s\n' "$C_BOLD" "$title" "$C_RESET"
    for i in "${!choices[@]}"; do printf '  %s%2d)%s %s\n' "$C_CYAN" "$((i+1))" "$C_RESET" "${choices[i]}"; done
    while :; do
        printf '\n%sSelect an option (number, or 0 to go back): %s' "$C_GOLD" "$C_RESET"
        IFS= read -r answer || return 1
        [[ "$answer" == 0 ]] && return 0
        if [[ "$answer" =~ ^[0-9]+$ ]] && (( answer >= 1 && answer <= ${#choices[@]} )); then
            MENU_RESULT=$answer
            return 0
        fi
        printf '%sPlease enter a listed number.%s\n' "$C_RED" "$C_RESET"
    done
}

run_voltrix() {
    if [[ ! -x "$VOLTRIX_BIN" ]]; then
        printf '%sThe vlt command is not installed yet. Use Setup → Install Voltrix first.%s\n' "$C_RED" "$C_RESET"
        pause
        return 0
    fi
    set +e
    "$VOLTRIX_BIN" "$@"
    local result=$?
    set -e
    if (( result != 0 )); then printf '\n%sCommand exited with status %d.%s\n' "$C_RED" "$result" "$C_RESET"; fi
    pause
    return 0
}

prompt_run() {
    local label="$1"; shift
    local value
    ask "$label" value || return 0
    [[ -n "$value" ]] || { printf 'No value entered.\n'; pause; return 0; }
    run_voltrix "$@" "$value"
}

wallpaper_menu() {
    local -a surface=()
    local mode value
    menu 'Choose wallpaper target' \
        'All surfaces (Desktop, Lockscreen, Session Selector)' 'Desktop only' 'Lockscreen only' 'Session Selector only'
    [[ -n "${MENU_RESULT:-}" ]] || return 0
    case "$MENU_RESULT" in
        1) surface=(set wallpaper) ;;
        2) surface=(set desktop wallpaper) ;;
        3) surface=(set lockscreen wallpaper) ;;
        4) surface=(set session wallpaper) ;;
    esac
    MENU_RESULT=''
    menu 'Choose wallpaper mode' 'Static wallpaper' 'Solid color' 'Drawable file' 'Animation file' 'Toggle animation playback' 'Desktop live wallpaper'
    [[ -n "${MENU_RESULT:-}" ]] || return 0
    case "$MENU_RESULT" in
        1) run_voltrix "${surface[@]}" static ;;
        2)
            ask 'Color (for example #FFFFFF): ' value || return 0
            run_voltrix "${surface[@]}" color "$value" ;;
        3)
            ask 'Readable drawable path: ' value || return 0
            run_voltrix "${surface[@]}" drawable "$value" ;;
        4)
            ask 'Readable animation path: ' value || return 0
            run_voltrix "${surface[@]}" animation "$value" ;;
        5) run_voltrix "${surface[@]}" animation ;;
        6)
            if [[ "${surface[*]}" == 'set desktop wallpaper' ]]; then run_voltrix set desktop wallpaper live
            else printf 'Live wallpaper is available for the Desktop target only.\n'; pause; fi ;;
    esac
    MENU_RESULT=''
}

audio_menu() {
    local value
    menu 'Audio controls' 'Set volume (0–150)' 'Select output device' 'Toggle mute' 'Back'
    case "${MENU_RESULT:-}" in
        1) ask 'Volume (0–150): ' value && run_voltrix set audio volume "$value" ;;
        2)
            printf '\n%sAvailable sinks (if detected):%s\n' "$C_CYAN" "$C_RESET"
            if command -v wpctl >/dev/null; then wpctl status 2>/dev/null | sed -n '/Sinks:/,/Sources:/p' | head -25 || true
            elif command -v pactl >/dev/null; then pactl list short sinks 2>/dev/null || true
            else printf 'Neither wpctl nor pactl is installed.\n'; fi
            ask 'Output device name or id: ' value && run_voltrix set audio output "$value" ;;
        3) run_voltrix set audio mute ;;
        *) return 0 ;;
    esac
    MENU_RESULT=''
}

display_menu() {
    local value
    menu 'Display controls' \
        'Brightness (0–100)' 'Monitor number' 'Rotation (0, 90, 180, 270, 360)' 'Scale (example 1,5)' \
        'Top padding' 'Top margin' 'Toggle invert effect' 'Display off' 'Projection mode' 'Back'
    case "${MENU_RESULT:-}" in
        1) ask 'Brightness (0–100): ' value && run_voltrix set display brightness "$value" ;;
        2) ask 'Monitor number: ' value && run_voltrix set display monitor "$value" ;;
        3) ask 'Rotation: ' value && run_voltrix set display rotation "$value" ;;
        4) ask 'Scale: ' value && run_voltrix set display size "$value" ;;
        5) ask 'Top padding: ' value && run_voltrix set display padding top "$value" ;;
        6) ask 'Top margin: ' value && run_voltrix set display margin top "$value" ;;
        7) run_voltrix set display effect invert ;;
        8)
            printf '%sThis sets supported backlight brightness to zero. External monitors may not turn off.%s\n' "$C_DIM" "$C_RESET"
            menu 'Confirm display off?' 'Turn display off' 'Cancel'
            [[ "${MENU_RESULT:-}" == 1 ]] && run_voltrix set display off ;;
        9)
            menu 'Projection mode' 'Extend' 'Duplicate' 'First display only' 'Second display only'
            case "${MENU_RESULT:-}" in
                1) run_voltrix set display project extend ;; 2) run_voltrix set display project duplicate ;;
                3) run_voltrix set display project first ;; 4) run_voltrix set display project second ;;
            esac ;;
        *) return 0 ;;
    esac
    MENU_RESULT=''
}

profile_menu() {
    local old new value
    menu 'User profile' 'Change username' 'Change password' 'Set profile image' 'Set profile animation' 'Set profile bio' 'Back'
    case "${MENU_RESULT:-}" in
        1)
            ask 'Current username: ' old || return 0
            ask 'New username: ' new || return 0
            run_voltrix set profile username "$old" "$new" ;;
        2) run_voltrix set profile password - ;;
        3) ask 'Readable image path: ' value && run_voltrix set profile drawable "$value" ;;
        4) ask 'Readable animation path: ' value && run_voltrix set profile animation "$value" ;;
        5) ask 'Profile bio: ' value && run_voltrix set profile bio "$value" ;;
        *) return 0 ;;
    esac
    MENU_RESULT=''
}

configuration_menu() {
    local name
    menu 'Named configurations and keymaps' \
        'Create configuration snapshot' 'Activate named configuration' 'Edit active configuration' \
        'List supported keymaps' 'Create keymap profile' 'Activate keymap profile' 'Edit keymap file' 'Back'
    case "${MENU_RESULT:-}" in
        1) ask 'Configuration name (blank for default): ' name && { if [[ -n "$name" ]]; then run_voltrix set config new "$name"; else run_voltrix set config new; fi; } ;;
        2) ask 'Configuration name: ' name && run_voltrix set config active "$name" ;;
        3) run_voltrix set config ;;
        4) run_voltrix set keymap list ;;
        5) ask 'New keymap name: ' name && run_voltrix set keymap new "$name" ;;
        6) ask 'Keymap name: ' name && run_voltrix set keymap active "$name" ;;
        7) run_voltrix set keymap ;;
        *) return 0 ;;
    esac
    MENU_RESULT=''
}

advanced_menu() {
    local value
    menu 'Session and developer commands' \
        'Start Voltrix' 'Stop / log out' 'Stop all and fresh restart' 'Pause / resume session' \
        'Reload System UI' 'Reboot computer' 'Shut down computer' 'Kill all Voltrix processes (dangerous)' \
        'Developer mode on' 'Developer mode off' 'Start nested emulation' 'View command help' \
        'Follow all logs' 'Follow crash logs' 'Follow error logs' 'Follow warning logs' 'Save diagnostic bundle' 'Copy logs / capture diagnostics' 'Back'
    case "${MENU_RESULT:-}" in
        1) run_voltrix start ;; 2) run_voltrix stop ;; 3) run_voltrix stop all ;; 4) run_voltrix pause ;;
        5) run_voltrix reload ;; 6) run_voltrix reboot ;; 7) run_voltrix shutdown ;;
        8)
            printf '%sWARNING: vlt kill terminates all accessible Voltrix processes. It can leave the display unusable until the login service is restarted.%s\n' "$C_RED" "$C_RESET"
            printf 'The vlt command will ask you to type CONTINUE before it proceeds.\n\n'
            run_voltrix kill ;;
        9) run_voltrix developer enable ;; 10) run_voltrix developer disable ;;
        11) run_voltrix start emulation ;; 12) run_voltrix help ;;
        13) run_voltrix logs all ;; 14) run_voltrix logs crash ;; 15) run_voltrix logs errors ;; 16) run_voltrix logs warnings ;;
        17)
            ask 'Bundle path (blank for timestamped default): ' value || return 0
            if [[ -n "$value" ]]; then run_voltrix logs save "$value"; else run_voltrix logs save; fi ;;
        18) run_voltrix logs clipboard ;;
        *) return 0 ;;
    esac
    MENU_RESULT=''
}

show_license() {
    local file="$ROOT_DIR/LICENSE"
    if [[ -f "$file" ]]; then sed -n '1,80p' "$file"; else printf 'MIT License. See the LICENSE file in the project directory.\n'; fi
    printf '\n%sThird-party software and assets keep their respective licenses. See THIRD_PARTY_NOTICES.md when present.%s\n' "$C_DIM" "$C_RESET"
}

# Subprojects that can be left out of the build. Core parts (compositor, session, app registry, recovery) always install.
COMPONENT_KEYS=(desktop welcomer lockscreen filewave arx hide msc aur terminal settings launcher)
COMPONENT_LABELS=(
    'Desktop shell (VoltDsk)' 'First-run Welcomer (VoltWlc)' 'Lock screen (VoltLck)' 'Filewave file manager' 'VoltArx archiver'
    'HIDE code editor / IDE' 'VoltMsc music player (Musify)' 'Aurevia web browser' 'Terminal (XCU terminal, xcu & xalme)' 'Settings app' 'App launcher'
)
COMPONENT_ON=(1 1 1 1 1 1 1 1 1 1 1)
INSTALL_COMPONENTS="all"

# Lets the user toggle subprojects before installing. Everything is on by default, VoltArx included.
choose_components() {
    local value i index chosen=()
    while :; do
        render
        printf '%sChoose subprojects to install. Core parts are always installed.%s\n\n' "$C_BOLD" "$C_RESET"
        for i in "${!COMPONENT_KEYS[@]}"; do
            local mark=' '
            (( COMPONENT_ON[i] )) && mark='x'
            printf '  %s%2d)%s [%s] %s\n' "$C_CYAN" "$((i+1))" "$C_RESET" "$mark" "${COMPONENT_LABELS[i]}"
        done
        printf '\n%sEnter numbers to toggle, a = all, n = none, Enter = continue: %s' "$C_GOLD" "$C_RESET"
        IFS= read -r value || return 1
        case "$value" in
            '') break ;;
            a|A) for i in "${!COMPONENT_ON[@]}"; do COMPONENT_ON[i]=1; done ;;
            n|N) for i in "${!COMPONENT_ON[@]}"; do COMPONENT_ON[i]=0; done ;;
            *)
                for index in $value; do
                    if [[ "$index" =~ ^[0-9]+$ ]] && (( index >= 1 && index <= ${#COMPONENT_KEYS[@]} )); then
                        COMPONENT_ON[index-1]=$(( 1 - COMPONENT_ON[index-1] ))
                    else
                        printf '%sIgnored: %s%s\n' "$C_RED" "$index" "$C_RESET"
                    fi
                done ;;
        esac
    done
    for i in "${!COMPONENT_KEYS[@]}"; do
        if (( COMPONENT_ON[i] )); then chosen+=("${COMPONENT_KEYS[i]}"); fi
    done
    if (( ${#chosen[@]} == ${#COMPONENT_KEYS[@]} )); then
        INSTALL_COMPONENTS="all"
    else
        INSTALL_COMPONENTS="$(IFS=,; printf '%s' "${chosen[*]}")"
    fi
    if [[ -z "$INSTALL_COMPONENTS" ]]; then INSTALL_COMPONENTS="none"; fi
    printf '\nSelected: %s\n' "$INSTALL_COMPONENTS"
    pause
}

wizard() {
    local choice value
    while :; do
        PAGE=0; render
        printf 'Welcome. This terminal installer guides you through setup and the available Voltrix controls.\n\n'
        menu 'Start' 'Begin guided setup' 'Open all Voltrix command menus' 'Exit'
        case "${MENU_RESULT:-}" in
            1) break ;;
            2) while :; do render; menu 'Voltrix command center' 'Wallpaper and theme' 'Audio settings' 'Display settings' 'Profile' 'Configurations and keymaps' 'Session and developer commands' 'Return to installer'; case "${MENU_RESULT:-}" in 1) wallpaper_menu;; 2) audio_menu;; 3) display_menu;; 4) profile_menu;; 5) configuration_menu;; 6) advanced_menu;; *) break;; esac; done ;;
            *) return 0 ;;
        esac
    done

    PAGE=1; render
    printf 'Voltrix is a Linux Wayland desktop session with its own compositor, desktop shell, apps drawer, dock, lock screen, and session selector.\n'
    printf 'This installer runs in your terminal and configures the installed session through the vlt command.\n'
    menu 'About' 'Continue' 'Quit installer'; [[ "${MENU_RESULT:-}" == 1 ]] || return 0

    PAGE=2; render
    printf 'Project license: MIT. Voltrix includes third-party software and assets with separate license terms.\n\n'
    show_license
    printf '\n'
    menu 'Licensing' 'I have reviewed the license information; continue' 'Exit installer'; [[ "${MENU_RESULT:-}" == 1 ]] || return 0

    PAGE=3; render
    printf '%sPlease review these setup notes:%s\n' "$C_BOLD" "$C_RESET"
    printf ' • Required dependencies are checked before building; package installation requires confirmation.\n'
    printf ' • Installing writes Voltrix binaries and session files to system directories (Install.sh uses sudo when needed).\n'
    printf ' • Hardware controls depend on available Linux utilities and supported devices.\n'
    printf ' • vlt set profile username/password changes the Linux account and may request administrator access.\n'
    printf ' • vlt set display off can blank supported backlights; use it carefully on remote systems.\n'
    printf ' • vlt kill can terminate the session and leave the display unusable; it requires typing CONTINUE.\n'
    menu 'Notice' 'Continue' 'Exit installer'; [[ "${MENU_RESULT:-}" == 1 ]] || return 0

    while :; do
        PAGE=4; render
        printf 'Detect and install dependencies before building. Optional integrations are not required to compile.\n\n'
        menu 'Setup' 'Detect required libraries' 'Install missing required libraries' \
            'Install missing required + optional integrations' 'Build and install Voltrix now' \
            'Continue without installing' 'Exit installer'
        case "${MENU_RESULT:-}" in
            1) check_dependencies || true; pause ;;
            2)
                check_dependencies || true
                ask 'Download and install missing required packages with pacman? [y/N] ' value || return 0
                if [[ "$value" =~ ^[Yy]([Ee][Ss])?$ ]]; then install_dependencies 0 || { pause; continue; }; fi
                pause ;;
            3)
                check_dependencies || true
                ask 'Install required and optional packages with pacman? [y/N] ' value || return 0
                if [[ "$value" =~ ^[Yy]([Ee][Ss])?$ ]]; then install_dependencies 1 || { pause; continue; }; fi
                pause ;;
            4)
                check_dependencies || true
                if ((${#MISSING_REQUIRED[@]})); then
                    printf '\nMissing required dependencies; install them first.\n'
                    pause
                    continue
                fi
                printf '\n'
                choose_components || continue
                printf '\n'
                if bash "$ROOT_DIR/Install.sh" --components "$INSTALL_COMPONENTS"; then
                    VOLTRIX_BIN="$(command -v vlt || printf '%s' /usr/local/bin/vlt)"
                    pause
                    break
                else
                    printf 'Installation failed; see the errors above.\n' >&2
                    pause
                    continue
                fi ;;
            5) break ;;
            *) return 0 ;;
        esac
    done

    PAGE=5; render
    printf 'Choose a wallpaper style for the desktop, lock screen, and session selector, or configure one surface at a time.\n\n'
    menu 'Theme' 'Configure wallpaper' 'Skip theme for now' 'Exit installer'
    case "${MENU_RESULT:-}" in 1) wallpaper_menu;; 2) :;; *) return 0;; esac

    PAGE=6; render
    printf 'Audio and display settings are optional. Unsupported hardware may report an error.\n\n'
    menu 'Settings' 'Audio settings' 'Display settings' 'Configure wallpaper' 'Continue' 'Exit installer'
    case "${MENU_RESULT:-}" in 1) audio_menu;; 2) display_menu;; 3) wallpaper_menu;; 4) :;; *) return 0;; esac

    PAGE=7; render
    printf 'Adjust the display and presentation to suit this device. These values use the same commands available after setup.\n\n'
    menu 'Adjustments' 'Display controls' 'Audio controls' 'Wallpaper controls' 'Continue' 'Exit installer'
    case "${MENU_RESULT:-}" in 1) display_menu;; 2) audio_menu;; 3) wallpaper_menu;; 4) :;; *) return 0;; esac

    PAGE=8; render
    printf 'Configure the current Linux user profile. Account changes affect the system account.\n\n'
    menu 'Profile' 'Edit profile details' 'Skip profile for now' 'Exit installer'
    case "${MENU_RESULT:-}" in 1) profile_menu;; 2) :;; *) return 0;; esac

    PAGE=9; render
    printf 'Additional commands include lifecycle, keymap/configuration, diagnostics, developer tools, and per-surface wallpaper controls.\n\n'
    menu 'Advanced' 'Open all Voltrix command menus' 'Create or activate configurations / keymaps' 'Session and developer commands' 'Finish setup' 'Exit installer'
    case "${MENU_RESULT:-}" in 1) while :; do render; menu 'Command center' 'Wallpaper and theme' 'Audio settings' 'Display settings' 'Profile' 'Configurations and keymaps' 'Session and developer commands' 'Return to installer'; case "${MENU_RESULT:-}" in 1) wallpaper_menu;; 2) audio_menu;; 3) display_menu;; 4) profile_menu;; 5) configuration_menu;; 6) advanced_menu;; *) break;; esac; done ;;
        2) configuration_menu;; 3) advanced_menu;; 4) :;; *) return 0;; esac

    PAGE=10; render
    printf '%sSetup flow complete.%s\n\n' "$C_GOLD" "$C_RESET"
    printf 'Use “Open all Voltrix command menus” from Start to revisit wallpaper, audio, display, profile, configuration, keymap, session, and developer options.\n'
    printf 'The equivalent command-line reference is available with: %s%s help%s\n' "$C_CYAN" "$VOLTRIX_BIN" "$C_RESET"
    printf '\nIf an install ran, reboot into the direct Voltrix session, or start it from a TTY with sudo systemctl start voltrix.\n'
    pause
}

wizard
