"""
Cross-platform ANSI color support.
On Windows, legacy cmd.exe doesn't interpret raw ANSI escape codes unless
colorama patches stdout, so we initialize colorama there. On Termux, Linux,
and macOS terminals, ANSI codes work natively and colorama is a no-op.

Colors automatically adapt to light or dark terminal backgrounds:
  - Dark background (default): brighter foreground colors
  - Light background: darker foreground colors
Detection uses several heuristics in order:
  1. NO_COLOR env var → colors are disabled entirely
  2. COLORFGBG env var (set by most Linux/macOS terminals) → parse the
     background color value
  3. CLICOLOR / CLICOLOR_FORCE are respected but don't imply background
  4. Fallback to dark (most common terminal theme)
"""
import os
import sys

try:
    import colorama

    colorama.init()
except ImportError:
    # colorama not installed - on Windows terminals this means colors may not
    # render, but the CLI still works fine (just plain text).
    pass


# ---------------------------------------------------------------------------
# Terminal background detection
# ---------------------------------------------------------------------------

def _query_osc11_background():
    """
    Best-effort live query of the terminal's actual background color via the
    OSC 11 escape sequence (supported by most modern terminal emulators:
    xterm, iTerm2, kitty, Alacritty, WezTerm, Windows Terminal, GNOME
    Terminal, Konsole, ...).

    Returns:
        True  -> confirmed light background
        False -> confirmed dark background
        None  -> query unsupported / timed out / not a real tty
    """
    # Only meaningful on POSIX ttys where we can flip to raw/no-echo mode.
    if os.name != "posix" or not sys.stdin.isatty() or not sys.stdout.isatty():
        return None

    try:
        import re
        import select
        import termios
        import tty

        fd = sys.stdin.fileno()
        old_settings = termios.tcgetattr(fd)
        try:
            tty.setraw(fd)
            # Ask the terminal to report its background color.
            sys.stdout.write("\033]11;?\033\\")
            sys.stdout.flush()

            ready, _, _ = select.select([fd], [], [], 0.15)
            if not ready:
                return None

            response = ""
            # Drain whatever the terminal sends back within the window.
            while select.select([fd], [], [], 0.05)[0]:
                chunk = os.read(fd, 1024).decode(errors="ignore")
                if not chunk:
                    break
                response += chunk
                if "\\" in chunk or "\x07" in chunk:
                    break
        finally:
            termios.tcsetattr(fd, termios.TCSADRAIN, old_settings)

        # Expected format: \x1b]11;rgb:RRRR/GGGG/BBBB\x1b\\ (or BEL-terminated)
        match = re.search(r"rgb:([0-9a-fA-F]+)/([0-9a-fA-F]+)/([0-9a-fA-F]+)", response)
        if not match:
            return None

        r, g, b = (int(v[:2], 16) for v in match.groups())
        # Standard relative luminance approximation.
        luminance = (0.299 * r + 0.587 * g + 0.114 * b) / 255
        return luminance > 0.5
    except Exception:
        # Any failure (unsupported platform, permission issues, non-standard
        # terminal, etc.) just falls back to the static heuristics below.
        return None


def _detect_terminal_background():
    """
    Determine the terminal's background color.
    Returns:
        True  if the terminal background is light (use dark text)
        False if the terminal background is dark (use light text)
        None  if uncertain / colors should be disabled
    """

    # Respect the NO_COLOR convention: https://no-color.org/
    if os.environ.get("NO_COLOR"):
        return None

    # Explicit user override, e.g. XALME_THEME=light|dark
    forced = os.environ.get("XALME_THEME", "").strip().lower()
    if forced in ("light", "dark"):
        return forced == "light"

    # 1. Most accurate: ask the terminal directly via OSC 11. This works
    # live, regardless of what the terminal emulator does or doesn't export
    # as environment variables.
    live = _query_osc11_background()
    if live is not None:
        return live

    # 2. COLORFGBG is set by most Xterm-compatible terminals (Linux, macOS,
    # Termux). Format: "<fg>,<bg>" where values are numeric indices (0-255)
    # into the 256-color palette.
    cfb = os.environ.get("COLORFGBG")
    if cfb:
        parts = cfb.split(",")
        if len(parts) >= 2:
            try:
                bg = int(parts[-1])  # last value is background
            except ValueError:
                bg = -1

            # 232-255 = grayscale ramp (232=darkest, 255=lightest)
            if 232 <= bg <= 255:
                luminance_index = (bg - 232) / 23  # 0..1
                if luminance_index > 0.6:
                    return True   # light background
                return False      # dark background

            # 0-7 = dark palette entries, 8-15 = bright variants. Either way
            # this is a legacy 16-color terminal; can't be certain, so
            # default to dark (overwhelmingly the common case here).
            return False

    # 3. Known terminal-program specific defaults, sourced from env vars
    # each emulator sets on its integrated/external shells.
    term_program = os.environ.get("TERM_PROGRAM", "").lower()
    if term_program == "apple_terminal":
        # macOS Terminal.app: "Basic" theme (light) is still occasionally
        # the default on fresh installs, but "Pro"/dark has been default
        # since Catalina. No reliable env signal beyond this, so fall through.
        pass
    if os.environ.get("WT_SESSION"):
        # Windows Terminal defaults to a dark theme ("Campbell" / "One Half
        # Dark" etc.) out of the box.
        return False
    if term_program in ("vscode", "cursor"):
        # VS Code / Cursor integrated terminals inherit COLORFGBG when set;
        # if we're here, it wasn't. Their default themes are dark.
        return False

    # Unknown / can't determine → assume dark background.
    # This is the safer default because the vast majority of terminal
    # themes (and all default themes in modern terminal apps) are dark.
    return False


# ---------------------------------------------------------------------------
# Adaptive color palette
# ---------------------------------------------------------------------------

def _build_palette(is_light):
    """Return a dict of color names → ANSI escape sequences for the
    given background light/dark state."""

    # Base SGR codes that don't change with background:
    reset = "\033[0m"
    bold = "\033[1m"

    if is_light:
        # Light background → use darker / standard-intensity foreground colors
        cyan = "\033[36m"       # dark cyan
        green = "\033[32m"      # dark green
        yellow = "\033[33m"     # dark yellow (orange)
        magenta = "\033[35m"    # dark magenta
        gray = "\033[90m"       # bright black (still readable on light)
        red = "\033[31m"        # dark red
        blue = "\033[34m"       # dark blue
        orange = "\033[38;5;166m"   # burnt orange, reads on light bg
        bg_gray = "\033[48;5;250m"  # light gray highlight bar
        dim_text = "\033[38;5;236m"  # near-black text for use on bg_gray
    else:
        # Dark background → use brighter foreground colors
        cyan = "\033[96m"       # bright cyan
        green = "\033[92m"      # bright green
        yellow = "\033[93m"     # bright yellow
        magenta = "\033[95m"    # bright magenta
        gray = "\033[90m"       # bright black / gray
        red = "\033[91m"        # bright red
        blue = "\033[94m"       # dark blue (or 27 for brighter)
        orange = "\033[38;5;208m"   # matches the "Garnishing..." spinner color
        bg_gray = "\033[48;5;236m"  # dark gray highlight bar (submitted-input chip)
        dim_text = "\033[38;5;253m"  # near-white text for use on bg_gray

    return {
        "RESET": reset,
        "BOLD": bold,
        "CYAN": cyan,
        "GREEN": green,
        "YELLOW": yellow,
        "MAGENTA": magenta,
        "GRAY": gray,
        "RED": red,
        "BLUE": blue,
        "ORANGE": orange,
        "BG_GRAY": bg_gray,
        "DIM_TEXT": dim_text,
    }


_bg = _detect_terminal_background()

# Build the color constants dynamically
if _bg is None:
    # Colors disabled
    _PALETTE = {k: "" for k in ["RESET", "BOLD", "CYAN", "GREEN", "YELLOW",
                                 "MAGENTA", "GRAY", "RED", "BLUE", "ORANGE",
                                 "BG_GRAY", "DIM_TEXT"]}
else:
    _PALETTE = _build_palette(_bg)


class C:
    RESET = _PALETTE["RESET"]
    BOLD = _PALETTE["BOLD"]
    CYAN = _PALETTE["CYAN"]
    GREEN = _PALETTE["GREEN"]
    YELLOW = _PALETTE["YELLOW"]
    MAGENTA = _PALETTE["MAGENTA"]
    GRAY = _PALETTE["GRAY"]
    RED = _PALETTE["RED"]
    BLUE = _PALETTE["BLUE"]
    ORANGE = _PALETTE["ORANGE"]
    BG_GRAY = _PALETTE["BG_GRAY"]
    DIM_TEXT = _PALETTE["DIM_TEXT"]


# Convenience exports for introspection / debugging
TERMINAL_IS_LIGHT = _bg if _bg is not None else False
COLORS_ENABLED = _bg is not None


def supports_color():
    """Best-effort check if the current terminal likely supports color."""
    if not COLORS_ENABLED:
        return False
    if not hasattr(sys.stdout, "isatty") or not sys.stdout.isatty():
        return False
    return True
