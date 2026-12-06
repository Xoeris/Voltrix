import argparse
import contextlib
import os
import re
import shutil
import sys
import threading

# Force UTF-8 encoding for stdout/stderr to prevent UnicodeEncodeErrors
# (like 'charmap' codec errors on Windows) when printing separators or
# AI-generated content.
if hasattr(sys.stdout, "reconfigure"):
    try:
        sys.stdout.reconfigure(encoding='utf-8')
    except Exception:
        pass
if hasattr(sys.stderr, "reconfigure"):
    try:
        sys.stderr.reconfigure(encoding='utf-8')
    except Exception:
        pass

from prompt_toolkit import PromptSession
from prompt_toolkit.formatted_text import ANSI
from prompt_toolkit.history import InMemoryHistory
from prompt_toolkit.key_binding import KeyBindings
from prompt_toolkit.patch_stdout import patch_stdout
from prompt_toolkit.styles import Style

from .agent import CancelController, run_agent_turn
from .colors import C
from .menu import arrow_select
from .status import GenerationStatus
from .xem import xem
from .engine import xxe_bridge
from .persona import get_System_banner
from .config import (
    DEFAULT_LOCAL_MODEL,
    DEFAULT_LOCAL_URL,
    DEFAULT_MODEL,
    PROVIDER_HOSTED,
    PROVIDER_LOCAL,
    PROVIDER_XALME_XE,
    REASONING_EFFORTS,
    detect_local_servers,
    display_model,
    fetch_key_info,
    get_api_key,
    get_local_url,
    get_provider,
    load_config,
    resolve_model,
    save_config,
)
from .skills import get_skill, list_skills
from .slash_commands import (
    FREE_MODELS,
    SlashCommandCompleter,
    help_text,
    run_settings_panel,
    tools_text,
)

# Dark-themed style for the prompt + autocomplete dropdown so the completion
# menu doesn't default to prompt_toolkit's light-gray-on-white theme, which
# looks broken against a black terminal background (see reported screenshot).
XALME_PROMPT_STYLE = Style.from_dict(
    {
        "completion-menu": "bg:#1c1c1c #d0d0d0",
        "completion-menu.completion": "bg:#1c1c1c #d0d0d0",
        "completion-menu.completion.current": "bg:#3a3a3a #ffffff bold",
        "completion-menu.meta.completion": "bg:#1c1c1c #808080",
        "completion-menu.meta.completion.current": "bg:#3a3a3a #cccccc",
        "scrollbar.background": "bg:#1c1c1c",
        "scrollbar.button": "bg:#555555",
        "prompt": "#00ffff bold",
    }
)
from .tools import list_dir as tool_list_dir
from .tools import register_search_dirs

# Wordmark shown at startup: "Xalme CLI" rendered in FIGlet's Slant font.
_LOGO = """\
   _  __      __                  ________    ____
  | |/ /___ _/ /___ ___  ___     / ____/ /   /  _/
  |   / __ `/ / __ `__ \\/ _ \\   / /   / /    / /  
 /   / /_/ / / / / / / /  __/  / /___/ /____/ /   
/_/|_\\__,_/_/_/ /_/ /_/\\___/   \\____/_____/___/   \
"""

BANNER = f"""{C.CYAN}{C.BOLD}
{_LOGO}
{C.RESET}{C.MAGENTA}  ⚡ AI pair programmer, right in your terminal ⚡{C.RESET}
{C.GRAY}  ─────────────────────────────────────────────────────────────
  Default model: {C.CYAN}{DEFAULT_MODEL}{C.GRAY} by Xoeris.
  Powered by XIME, XEM, and Xoeris Enhanced System Computing (XESC).
  Type "/" to see available commands.
  Use {C.CYAN}/providers{C.GRAY} to scan and switch between LLM providers.{C.RESET}
"""

ABOUT_XALME = f"""
 {C.BOLD}{C.CYAN}About Xalme CLI{C.RESET}

 Xalme CLI is a terminal-based AI pair programmer built by Xoeris. It can
 read and write files, run shell commands, and chat with you right inside
 your project directory - powered by OpenRouter (hosted) or a local LLM
 server (Ollama, LM Studio, etc.) of your choice.

 Type "/" at any time to see available commands, or "/help" for the full
 list.

 {C.GRAY}Press Enter to continue…{C.RESET}"""

SECURITY_NOTES = f"""
 {C.BOLD}Security notes:{C.RESET}

 1. Xalme CLI can make mistakes
    You should always review Xalme CLI's responses, especially when
    running code.

 2. Due to prompt injection risks, only use it with code you trust
    Repository files and tool output can contain instructions that try
    to steer Xalme CLI toward unsafe tool use.

 {C.GRAY}Press Enter to continue…{C.RESET}"""

def _workspace_trust_prompt(workspace):
    """Interactive Yes/No workspace-trust selector, built on the shared
    `arrow_select` menu helper. Returns True if "Yes, I trust this
    folder" is chosen, False otherwise (including Esc/Ctrl-C).
    """
    header = (
        f"{C.BOLD}Accessing workspace:{C.RESET}\n\n"
        f" {workspace}\n\n"
        f" {C.BOLD}Quick safety check:{C.RESET} Is this a project you created or one you trust? "
        f"(Like your own code, a well-known open source\n"
        f" project, or work from your team). If not, take a moment to review what's in this folder first.\n\n"
        f"{C.BOLD}Xalme CLI'll be able to read, edit, and execute files here.{C.RESET}\n\n"
        f"{C.GRAY}Security guide{C.RESET}"
    )
    footer = f"\n {C.GRAY}↑/↓ to choose · Enter to confirm · Esc to cancel{C.RESET}"

    idx = arrow_select(
        ["Yes, I trust this folder", "No, exit"],
        header=header,
        footer=footer,
    )
    return idx == 0


def _terminal_width():
    """Live terminal column count.

    shutil.get_terminal_size() checks the COLUMNS/LINES env vars *before*
    querying the tty, and many shells (Termux included) export COLUMNS once
    at session start and never refresh it afterwards. That means
    pinch-zooming to a different font size - which changes the real column
    count - has no effect on what shutil returns, so separators / the
    submitted-input highlight bar keep being drawn at the old zoom level's
    width. os.get_terminal_size() on the stdout fd talks to the ioctl
    directly and ignores those env vars, so it always reflects the
    terminal's current actual size. Fall back to shutil's version (env
    vars, then its own default) only if stdout isn't a real tty, e.g. when
    output is piped/redirected.
    """
    try:
        return os.get_terminal_size(sys.stdout.fileno()).columns
    except (OSError, ValueError, AttributeError):
        return shutil.get_terminal_size(fallback=(80, 24)).columns


_ANSI_RE = re.compile(r"\x1b\[[0-9;]*m")


def _truncate_visible(s, max_width):
    """
    Truncate `s` (which may contain ANSI color escapes) to at most
    `max_width` *visible* characters, leaving the escape sequences
    themselves untouched and always closing with a reset code.

    Why this exists: the live spinner/tip lines in _render_prompt_message
    are re-evaluated on every redraw tick (refresh_interval) and handed to
    prompt_toolkit as the `message` for the live Application. prompt_toolkit's
    renderer does a differential repaint keyed on how many terminal rows the
    previous frame occupied vs. the new one - if a logical line is short
    enough to fit on one row at one width but wraps onto two rows after a
    pinch-zoom changes the column count mid-generation, the previous
    frame's row bookkeeping goes stale relative to the new width and the
    erase/repaint can leave stray glyphs behind (looks like duplicated,
    smeared spinner text, e.g. overlapping "Noodling" fragments). Keeping
    each status/tip line within the current terminal width guarantees it
    always renders as exactly one row, which keeps that row accounting
    correct even if the width changes between one redraw tick and the
    next. Only used for the short status/tip lines, never for the
    streamed answer preview - that's real content and is *supposed* to
    wrap across multiple rows.
    """
    if max_width <= 0:
        return ""
    out = []
    visible = 0
    i = 0
    while i < len(s):
        m = _ANSI_RE.match(s, i)
        if m:
            out.append(m.group())
            i = m.end()
            continue
        if visible >= max_width:
            break
        out.append(s[i])
        visible += 1
        i += 1
    return "".join(out) + C.RESET


def _rule():
    """A full-width horizontal separator line, redrawn to fit the current
    terminal width (antigravity-CLI-style box around the input line)."""
    width = _terminal_width()
    # Use a standard ASCII dash if the terminal encoding doesn't support
    # the prettier Unicode box-drawing character.
    char = '─'
    try:
        char.encode(sys.stdout.encoding or 'utf-8')
    except UnicodeEncodeError:
        char = '-'
    return f"{C.GRAY}{char * width}{C.RESET}"


def _echo_submitted(text):
    """
    Redraw the line prompt_toolkit just finished rendering as a highlighted
    gray 'chip' bar (background color spanning the terminal width), so a
    just-submitted turn visually separates from history the same way the
    reference UI shows past inputs as filled bars and only the live input
    line stays plain.

    Assumes the submission was a single visual line (true for prompt_toolkit
    single-line prompts and the input() fallback); multi-line pastes will
    only have their first line re-styled, which is a acceptable degrade
    rather than a crash.
    """
    width = _terminal_width()
    label = f"> {text}" if text else ">"
    # Trim to terminal width at a word boundary rather than mid-character,
    # so zooming in doesn't produce a ragged cut through the middle of a word.
    if len(label) > width:
        truncated = label[:width]
        # Find the last space within the allowed width and break there.
        space_idx = truncated.rfind(" ")
        label = truncated[:space_idx] if space_idx > 0 else truncated
    pad = width - len(label)
    # \033[1A: move up to the line just rendered by session.prompt()/input().
    # \033[2K: clear it fully before redrawing with the highlight background.
    print(f"\033[1A\033[2K{C.BG_GRAY}{C.DIM_TEXT}{C.BOLD}{label}{' ' * pad}{C.RESET}")


def _prompt_footer(model, provider):
    """Small status line shown under the input box, mirroring antigravity's
    '? for shortcuts ... model info' footer."""
    if provider == PROVIDER_XALME_XE:
        provider_label = "xalme-xe"
    else:
        provider_label = "local" if provider == PROVIDER_LOCAL else "hosted"
    return f"{C.GRAY}? for shortcuts{C.RESET}" + " " * 4 + f"{C.GRAY}{display_model(model)} - {provider_label}{C.RESET}"


_ROTOR_FRAMES = ["|", "/", "—", "\\", "—"]


def _rotor_frame(elapsed, speed=0.12):
    """A classic loading spinner that cycles | -> / -> — -> \\ -> — (loop)."""
    return _ROTOR_FRAMES[int(elapsed / speed) % len(_ROTOR_FRAMES)]


def _shimmer_word(word, elapsed, band=3, speed=0.09):
    """
    Render `word` with a bright highlight band that sweeps across it from
    right to left, looping continuously once the band exits past the left
    edge - the Antigravity-CLI-style animated thinking label. Replaces the
    old static-colored word plus trailing '.'/'..'/'...' dots.
    """
    n = len(word)
    if n == 0:
        return word
    # Extra padding so the band fully enters from the right and fully
    # exits past the left before looping, instead of an abrupt jump cut.
    span = n + band
    step = int(elapsed / speed) % span
    band_right = (n - 1 + band) - step
    out = []
    for i, ch in enumerate(word):
        dist = band_right - i
        if 0 <= dist < band:
            out.append(f"{C.BOLD}{C.ORANGE}{ch}{C.RESET}")
        else:
            out.append(f"{C.GRAY}{ch}{C.RESET}")
    return "".join(out)


def _format_elapsed_secs(seconds):
    seconds = max(0, int(seconds))
    if seconds < 60:
        return f"{seconds}s"
    m, s = divmod(seconds, 60)
    return f"{m}m {s:02d}s"


def _render_prompt_message(status_sink):
    """
    Callable passed as the `message` argument to session.prompt(). Unlike
    `bottom_toolbar` (which prompt_toolkit always renders *below* the input
    buffer, not where we want it), `message` is what's shown immediately
    before the editable input — so building it dynamically here places the
    spinner/tip block (or the growing answer preview, once streaming
    starts) right above the "> " prompt, through prompt_toolkit's own
    re-evaluation of `message` on every redraw (refresh_interval, set
    below) instead of manual cursor movement or print().

    This is the ONLY place the in-progress answer is ever displayed while
    it's still in progress — see status.py's module docstring for why
    routing it through print()/patch_stdout instead (as an earlier version
    did) corrupted the display. Once the answer is complete, agent.py
    prints it for real as permanent scrollback and clears status_sink, at
    which point this reverts to just showing the plain "> " prompt again.
    """
    prompt_part = f"{C.CYAN}{C.BOLD}> {C.RESET}"

    snap = status_sink.snapshot()
    if snap is not None:
        word, tip, elapsed = snap
        width = _terminal_width()
        icon = _rotor_frame(elapsed)
        status_line = (
            f"{C.ORANGE}{icon}{C.RESET} {_shimmer_word(word, elapsed)} "
            f"{C.GRAY}(esc to cancel - {_format_elapsed_secs(elapsed)}){C.RESET}"
        )
        tip_line = f"  {C.GRAY}L Tip: {tip}{C.RESET}"
        # Keep each to one row: see _truncate_visible for why a wrapped
        # spinner/tip line can corrupt the display across a mid-generation
        # zoom/resize.
        status_line = _truncate_visible(status_line, width)
        tip_line = _truncate_visible(tip_line, width)
        return ANSI(status_line + "\n" + tip_line + "\n" + _rule() + "\n" + prompt_part)

    partial = status_sink.partial_snapshot()
    if partial:
        return ANSI(f"{C.GREEN}{partial}{C.RESET}\n" + _rule() + "\n" + prompt_part)

    return ANSI(prompt_part)



def _format_credits(value):
    """OpenRouter reports credit fields as floats (or null for unlimited).
    Render both cleanly instead of printing 'None' or long float tails."""
    if value is None:
        return "unlimited"
    return f"${value:,.4f}".rstrip("0").rstrip(".")


def _handle_providers_command(cfg):
    """Handle the `/providers` command: scan for available LLM providers
    (Ollama, LM Studio locally + OpenRouter as the hosted option) and let
    the user pick one with the arrow-key menu. Replaces the old separate
    `/local` and `/hosted` commands with a single unified entry point.
    """
    print(f"{C.GRAY}Scanning for providers (Ollama, LM Studio, OpenRouter)...{C.RESET}")
    detected = detect_local_servers()
    local_servers = [s for s in detected if s["name"] in ("Ollama", "LM Studio")]

    options = []
    options.append({"kind": "local", "label": "Local LLM (Ollama/LM Studio)", "server": None})
    options.append({"kind": "hosted", "label": "OpenRouter (hosted)", "server": None})
    
    if xxe_bridge.is_ready:
        options.append({"kind": "xalme-xe", "label": "Xalme-XE (Native Transformer)", "server": None})

    current_provider = get_provider(cfg)
    current_local_url = get_local_url(cfg)

    labels = []
    for opt in options:
        # Note: options[] here is the static top-level menu (Local / Hosted
        # / Xalme-XE), so opt["server"] is always None at this point - the
        # actual server dict only gets picked once you drill into "Local
        # LLM" below. So "current" for the local entry just means "we're
        # currently on the local provider at all", not a URL match (that
        # used to crash with a NoneType subscript trying to read
        # opt["server"]["chat_url"] on a None server).
        is_current = (
            (opt["kind"] == "hosted" and current_provider == PROVIDER_HOSTED)
            or (opt["kind"] == "local" and current_provider == PROVIDER_LOCAL)
            or (opt["kind"] == "xalme-xe" and current_provider == PROVIDER_XALME_XE)
        )
        marker = f" {C.GRAY}(current){C.RESET}" if is_current else ""
        labels.append(f"{opt['label']}{marker}")

    header = f"{C.BOLD}{C.CYAN}Available providers:{C.RESET}"
    if not local_servers:
        header += f"\n{C.GRAY}(No local servers detected on the usual Ollama/LM Studio ports.){C.RESET}"
    footer = f"\n {C.GRAY}↑/↓ to choose · Enter to confirm · Esc to cancel{C.RESET}"

    idx = arrow_select(labels, header=header, footer=footer)
    if idx is None:
        print(f"{C.YELLOW}Cancelled.{C.RESET}")
        return
    chosen = options[idx]

    if chosen["kind"] == "hosted":
        cfg["provider"] = PROVIDER_HOSTED
        save_config(cfg)
        print(f"{C.GREEN}Switched to OpenRouter (hosted).{C.RESET}")
        get_api_key(cfg)
        return

    if chosen["kind"] == "xalme-xe":
        cfg["provider"] = PROVIDER_XALME_XE
        save_config(cfg)
        print(f"{C.GREEN}Switched to Xalme-XE (Native).{C.RESET}")
        return

    # Local LLM
    print(f"{C.GRAY}Scanning for local servers...{C.RESET}")
    detected = detect_local_servers()
    if not detected:
        print(f"{C.RED}No local servers found.{C.RESET}")
        return

    if len(detected) == 1:
        server = detected[0]
    else:
        s_labels = [f"{s['name']} - {s['chat_url']}" for s in detected]
        s_idx = arrow_select(s_labels, header=f"{C.BOLD}{C.CYAN}Select local server:{C.RESET}")
        if s_idx is None: return
        server = detected[s_idx]

    cfg["provider"] = PROVIDER_LOCAL
    cfg["local_url"] = server["chat_url"]
    save_config(cfg)
    print(f"{C.GREEN}Switched to {server['name']} at {server['chat_url']}{C.RESET}")

    models = server["models"]
    if not models:
        print(f"{C.YELLOW}Server reported no loaded models. Set one with /model <name> once you've "
              f"loaded/pulled one.{C.RESET}")
        return

    if len(models) == 1:
        chosen_model = models[0]
    else:
        midx = arrow_select(
            models,
            header=f"{C.BOLD}{C.CYAN}Available models:{C.RESET}",
            footer=f"\n {C.GRAY}↑/↓ to choose · Enter to confirm · Esc to cancel{C.RESET}",
        )
        chosen_model = models[midx] if midx is not None else models[0]

    cfg["model"] = chosen_model
    save_config(cfg)
    print(f"{C.GREEN}Model set to: {chosen_model}{C.RESET}")


def _print_quota(api_key):
    try:
        data = fetch_key_info(api_key)
    except RuntimeError as e:
        print(f"{C.RED}Could not fetch quota: {e}{C.RESET}")
        return

    label = data.get("label", "(unlabeled key)")
    usage = data.get("usage")
    limit = data.get("limit")
    limit_remaining = data.get("limit_remaining")
    is_free_tier = data.get("is_free_tier")
    rate_limit = data.get("rate_limit") or {}

    print(f"\n{C.BOLD}{C.CYAN}OpenRouter Quota - {label}{C.RESET}")
    print(f"  {C.GRAY}Used:{C.RESET}      {_format_credits(usage)}")
    print(f"  {C.GRAY}Limit:{C.RESET}     {_format_credits(limit)}")
    print(f"  {C.GRAY}Remaining:{C.RESET} {_format_credits(limit_remaining)}")
    if is_free_tier is not None:
        print(f"  {C.GRAY}Free tier:{C.RESET} {'yes' if is_free_tier else 'no'}")
    if rate_limit:
        rl_requests = rate_limit.get("requests")
        rl_interval = rate_limit.get("interval")
        if rl_requests is not None:
            print(f"  {C.GRAY}Rate limit:{C.RESET} {rl_requests} requests / {rl_interval}")
    print()


def _handle_add_dir(arg, extra_dirs, messages):
    if not arg:
        print(f"{C.YELLOW}Usage: /add-dir <path>{C.RESET}")
        return
    path = os.path.abspath(os.path.expanduser(arg))
    if not os.path.isdir(path):
        print(f"{C.RED}Not a directory: {path}{C.RESET}")
        return
    if path in extra_dirs:
        print(f"{C.YELLOW}Already added: {path}{C.RESET}")
        return

    listing = tool_list_dir(path)
    extra_dirs.append(path)
    register_search_dirs(extra_dirs)
    messages.append(
        {
            "role": "system",
            "content": (
                f"The user added another directory to the session's context: {path}\n"
                f"Top-level contents:\n{listing}\n"
                "Files in this directory can be read/edited/listed the same way as "
                "files in the main working directory - just use their full path."
            ),
        }
    )
    print(f"{C.GREEN}Added directory: {path}{C.RESET}")
    print(f"{C.GRAY}{listing}{C.RESET}")


def _handle_btw(arg, messages):
    if not arg:
        print(f"{C.YELLOW}Usage: /btw <note>{C.RESET}")
        return
    messages.append({"role": "user", "content": f"[Note from user, not a request to act on yet] {arg}"})
    print(f"{C.GRAY}Noted - will be included as context with your next message.{C.RESET}")


def _handle_effort(arg, cfg, effort):
    valid = REASONING_EFFORTS + ("none",)
    if not arg:
        current = effort or "none"
        print(f"{C.GRAY}Current reasoning effort: {current}{C.RESET}")
        print(f"{C.YELLOW}Usage: /effort <{'|'.join(valid)}>{C.RESET}")
        return effort

    level = arg.strip().lower()
    if level not in valid:
        print(f"{C.RED}Invalid level '{level}'. Choose one of: {', '.join(valid)}{C.RESET}")
        return effort

    new_effort = None if level == "none" else level
    cfg["effort"] = new_effort
    save_config(cfg)
    print(f"{C.GREEN}Reasoning effort set to: {level}{C.RESET}")
    return new_effort


def _handle_list_models(current_model):
    print(f"\n{C.BOLD}{C.CYAN}Available models{C.RESET}")
    marker = f"{C.GREEN}*{C.RESET} "
    blank = "  "

    is_default = current_model.strip().lower() in ("xalme1.1", "xalme-1.1", "xalme 1.1") or current_model == DEFAULT_MODEL
    print(f"{marker if is_default else blank}{C.CYAN}{DEFAULT_MODEL}{C.RESET} {C.GRAY}(Xoeris default){C.RESET}")

    for m in FREE_MODELS:
        pointer = marker if current_model == m else blank
        print(f"{pointer}{C.CYAN}{m}{C.RESET}")

    print(f"\n{C.GRAY}Use {C.RESET}/model <name>{C.GRAY} to switch.{C.RESET}\n")


def _handle_skills(messages, active_skill):
    skills = list_skills()
    if not skills:
        print(f"{C.YELLOW}No skills found.{C.RESET}")
        return active_skill

    labels = []
    for skill in skills:
        marker = f"{C.GREEN}*{C.RESET} " if active_skill and skill["id"] == active_skill["id"] else ""
        desc = f" - {skill['description']}" if skill["description"] else ""
        labels.append(f"{marker}{C.CYAN}{skill['name']}{C.RESET}{desc}")
    labels.append(f"{C.GRAY}Deactivate current skill / cancel{C.RESET}")

    header = f"{C.BOLD}{C.CYAN}Skills{C.RESET}"
    footer = f"\n {C.GRAY}↑/↓ to choose · Enter to confirm · Esc to cancel{C.RESET}"
    idx = arrow_select(labels, header=header, footer=footer)

    if idx is None or idx == len(skills):
        if active_skill:
            print(f"{C.YELLOW}Deactivated skill: {active_skill['name']}{C.RESET}")
        return None

    skill = skills[idx]
    messages.append(
        {
            "role": "system",
            "content": f"[Active skill: {skill['name']}]\n{skill['body']}",
        }
    )
    print(f"{C.GREEN}Activated skill: {skill['name']}{C.RESET}")
    return skill


def main():
    parser = argparse.ArgumentParser(description="Xalme CLI (OpenRouter edition)")
    parser.add_argument("prompt", nargs="*", help="One-shot prompt (non-interactive mode)")
    parser.add_argument("--model", default=None, help="Model name to use")
    parser.add_argument("--set-key", action="store_true", help="Set/replace stored API key")
    parser.add_argument(
        "--reset-onboarding",
        action="store_true",
        help="Show the About/Security onboarding screens again on next launch "
             "(they only appear once per ~/.xalme/config.json, which survives "
             "pip uninstall/reinstall since it lives outside the package)",
    )
    parser.add_argument(
        "--effort",
        default=None,
        choices=list(REASONING_EFFORTS),
        help="Reasoning effort for models that support it (low/medium/high)",
    )
    args = parser.parse_args()

    cfg = load_config()

    if args.reset_onboarding:
        cfg.pop("onboarded", None)
        save_config(cfg)
        print("Onboarding reset. The About/Security screens will show again on your next launch.")
        return

    if args.set_key:
        key = input("Paste your OpenRouter API key: ").strip()
        cfg["api_key"] = key
        save_config(cfg)
        print("API key saved.")
        return

    provider = get_provider(cfg)
    base_url = get_local_url(cfg)
    # Local providers usually need no API key; only force the OpenRouter
    # key prompt when actually talking to the hosted provider.
    api_key = get_api_key(cfg) if provider == PROVIDER_HOSTED else cfg.get("api_key", "")
    model = args.model or cfg.get("model", DEFAULT_MODEL if provider == PROVIDER_HOSTED else DEFAULT_LOCAL_MODEL)
    effort = args.effort or cfg.get("effort")

    messages = [{"role": "system", "content": ""}]  # Content set in run_agent_turn

    # One-shot mode: `xalme "fix the bug in app.py"`
    if args.prompt:
        prompt_text = " ".join(args.prompt)
        messages.append({"role": "user", "content": prompt_text})
        run_agent_turn(
            api_key,
            resolve_model(model) if provider == PROVIDER_HOSTED else model,
            messages,
            effort=effort,
            provider=provider,
            base_url=base_url,
        )
        return

    # Interactive REPL mode with slash-command autocomplete
    print(BANNER)

    # About Xalme + Security notes are onboarding-only: shown on the very
    # first run (tracked via a flag persisted in ~/.xalme/config.json) and
    # skipped on every subsequent launch so returning users aren't forced
    # to dismiss the same screens every time.
    if not cfg.get("onboarded"):
        input(ABOUT_XALME)
        input(SECURITY_NOTES)
        cfg["onboarded"] = True
        save_config(cfg)

    trusted = _workspace_trust_prompt(f"{C.CYAN}{os.getcwd()}{C.RESET}")
    if not trusted:
        print(f"{C.YELLOW}Exiting: Workspace not trusted.{C.RESET}")
        return

    status_sink = GenerationStatus()

    session_kwargs = {
        "history": InMemoryHistory(),
        "completer": SlashCommandCompleter(),
        "complete_while_typing": True,
        "style": XALME_PROMPT_STYLE,
        # refresh_interval makes prompt_toolkit re-render the prompt (and
        # thus re-call our `message` callable, _render_prompt_message) on a
        # timer using its own managed render loop — this is what animates
        # both the spinner dots/elapsed time AND the word-by-word answer
        # reveal (status_sink.partial_text grows roughly every _WORD_DELAY
        # in agent.py) without us ever touching raw cursor-movement ANSI
        # or print(). 0.08s (~12fps) keeps the reveal looking smooth
        # rather than arriving in visible chunks.
        "refresh_interval": 0.08,
    }

    try:
        session = PromptSession(**session_kwargs)
    except Exception:
        # If Win32 console detection fails (common in some IDE terminals),
        # try to force VT100 output which often works in these environments.
        try:
            from prompt_toolkit.output.vt100 import Vt100_Output
            session = PromptSession(
                **session_kwargs,
                output=Vt100_Output(sys.stdout, get_default_color_depth=lambda: None)
            )
        except Exception:
            print(f"{C.YELLOW}Warning: Interactive prompt failed to initialize. Falling back to simple input.{C.RESET}")
            session = None

    extra_dirs = []
    active_skill = None

    # --- Concurrent generation state -------------------------------------
    # `busy` is set for the lifetime of a background turn; `cancel_event` is
    # how Esc/Ctrl-C (via the key bindings below) or a newly-submitted
    # message tell an in-flight turn to stop. `gen_thread` is the worker
    # currently running run_agent_turn, if any.
    #
    # This IS concurrent again — a live, editable "> " prompt stays on
    # screen while the previous turn streams its reply above it — but
    # unlike the earlier version, the spinner is driven entirely through
    # `status_sink` + _render_prompt_message above, which go through
    # prompt_toolkit's own managed redraw (message is re-evaluated every
    # `refresh_interval`, just like bottom_toolbar, but renders in the
    # right spot: directly above the editable input, not below it). The
    # only raw terminal writes left during generation are plain print()
    # calls for streamed content and tool output, which `patch_stdout`
    # already knows how to insert above a running Application safely.
    busy = threading.Event()
    # CancelController behaves like threading.Event (is_set/set/clear) but
    # also closes the in-flight HTTP response the instant it's cancelled,
    # so Esc/Ctrl-C interrupts a blocked network read immediately instead
    # of waiting for the next chunk to arrive on its own. See its
    # docstring in agent.py for the full story.
    cancel_event = CancelController()
    gen_thread = None

    def _cancel_and_join(note=None):
        """Stop whatever's currently generating and wait for it to unwind
        cleanly before we touch `messages` or start another turn."""
        if not busy.is_set():
            return
        cancel_event.set()
        if gen_thread is not None:
            gen_thread.join(timeout=15)
        if note:
            print(f"{C.YELLOW}{note}{C.RESET}")

    kb = KeyBindings()

    @kb.add("c-c")
    def _(event):
        if busy.is_set():
            cancel_event.set()
        else:
            event.app.exit(exception=KeyboardInterrupt)

    @kb.add("escape", eager=True)
    def _(event):
        if busy.is_set():
            cancel_event.set()
            # Force an immediate redraw instead of waiting for the next
            # refresh_interval tick, so the "(esc to cancel)" line reacts
            # the instant you press it rather than up to 80ms later.
            event.app.invalidate()

    session_kwargs["key_bindings"] = kb
    if session is not None:
        # PromptSession re-reads this attribute each time .prompt() builds
        # its Application, so setting it post-construction is sufficient —
        # no need to reconstruct the session.
        session.key_bindings = kb
        # Default ttimeoutlen is 0.5s: prompt_toolkit waits that long after
        # a bare Escape press to see if more bytes follow (i.e. it's really
        # the start of an Alt-combo or CSI sequence) before treating it as
        # a standalone Escape and firing our "escape" binding above. That
        # made Esc-to-cancel feel unresponsive while a turn was generating.
        # Cutting it down makes it fire close to instantly instead.
        session.app.ttimeoutlen = 0.05

    def _worker(msgs, mdl, prov, burl, akey):
        nonlocal messages
        try:
            messages = run_agent_turn(
                akey,
                resolve_model(mdl) if prov == PROVIDER_HOSTED else mdl,
                msgs,
                effort=effort,
                provider=prov,
                base_url=burl,
                cancel_event=cancel_event,
                status_sink=status_sink,
                extra_dirs=extra_dirs,
            )
        except Exception as e:
            print(f"\n{C.RED}Unexpected error: {e}{C.RESET}")
            status_sink.end()
        finally:
            busy.clear()

    # raw=True: by default patch_stdout neutralizes ANSI escape codes in
    # anything printed while a prompt is active (so stray control codes
    # can't corrupt the prompt's own rendering) - which is exactly why our
    # color codes were showing up as literal "?[90m" text. raw=True lets
    # real ANSI sequences (our C.* color codes) pass through and render
    # normally instead of being escaped.
    #
    # We only use patch_stdout if we successfully initialized a session;
    # otherwise (in "simple input" fallback mode) it would try to create
    # a new output and fail with the same NoConsoleScreenBufferError.
    if session:
        try:
            stdout_proxy = patch_stdout(raw=True)
        except Exception:
            stdout_proxy = contextlib.nullcontext()
    else:
        stdout_proxy = contextlib.nullcontext()

    with stdout_proxy:
        while True:

            provider = get_provider(cfg)
            print()
            print(_rule())
            try:
                if session:
                    user_input = session.prompt(
                        lambda: _render_prompt_message(status_sink),
                    ).strip()
                else:
                    user_input = input("> ").strip()
            except (EOFError, KeyboardInterrupt):
                if busy.is_set():
                    _cancel_and_join("! Generation cancelled.")
                    continue
                print("\nExiting Xalme Code. Bye!")
                break

            if not user_input:
                # Empty submission: undo the blank line + rule we just drew
                # (above) instead of drawing a fresh rule/footer on top of
                # them, which was making the whole input box appear to get
                # "recreated" every time Enter was pressed on nothing.
                # \033[1A moves up one line, \033[2K clears it - we do this
                # for every line the prompt actually occupied, then the
                # rule above it, then the blank spacer line, leaving the
                # screen exactly as it was before this empty Enter.
                #
                # The prompt isn't always 1 line: while a turn is busy,
                # _render_prompt_message renders a taller block (spinner
                # line + tip line + rule + "> ", or partial-answer + rule +
                # "> "). Erasing a hardcoded 3 lines in that case left the
                # extra spinner rows behind as stale on-screen debris,
                # which is what made the input box appear to "stack" a new
                # copy of itself on every empty Enter pressed while
                # waiting.
                prompt_lines = 1
                snap = status_sink.snapshot()
                if snap is not None:
                    prompt_lines = 4  # status_line + tip_line + rule + "> "
                else:
                    partial = status_sink.partial_snapshot()
                    if partial:
                        prompt_lines = 3  # partial + rule + "> "
                lines_to_clear = prompt_lines + 2  # + the rule/blank we printed above
                for _ in range(lines_to_clear):
                    print("\033[1A\033[2K", end="")
                continue

            _echo_submitted(user_input)
            print(_rule())
            print(_prompt_footer(model, provider))

            if user_input in ("/exit", "/quit"):
                _cancel_and_join()
                print("Exiting Xalme CLI. Bye!")
                break

            if user_input.startswith("/") and user_input != "/" and busy.is_set():
                print(f"{C.YELLOW}A turn is still generating - press Esc to cancel it, "
                      f"or wait, before running commands.{C.RESET}")
                continue

            if user_input == "/help":
                print(help_text(display_model(model)))
                continue
            elif user_input == "/tools":
                print(tools_text())
                continue
            elif user_input == "/settings":
                model = run_settings_panel(cfg, model)
                api_key = cfg.get("api_key", api_key)
                continue
            elif user_input == "/providers":
                _handle_providers_command(cfg)
                api_key = cfg.get("api_key", api_key)
                model = cfg.get("model", model)
                continue
            elif user_input == "/System":
                print(get_System_banner())
                
                # Switch to Native Engine if available
                if xxe_bridge.is_ready:
                    cfg["provider"] = PROVIDER_XALME_XE
                    save_config(cfg)
                    print(f"  {C.GREEN}Switched to Xalme-XE native engine for System Agent.{C.RESET}")
                else:
                    print(f"  {C.YELLOW}Native engine not ready. System will run on current provider.{C.RESET}")

                messages.append(
                    {
                        "role": "system",
                        "content": "[System Model Agent Activated]",
                    }
                )
                print(f"{C.GREEN}System persona activated for this session.{C.RESET}")
                continue
            elif user_input == "/clear":
                messages = [{"role": "system", "content": ""}]  # Content set in run_agent_turn
                extra_dirs = []
                register_search_dirs(extra_dirs)
                active_skill = None
                print(f"  {C.GRAY}L (no content){C.RESET}")
                continue
            elif user_input == "/cwd":
                print(f"  {C.GRAY}L {os.getcwd()}{C.RESET}")
                continue
            elif user_input.startswith("/model"):
                parts = user_input.split(maxsplit=1)
                if len(parts) == 2:
                    model = parts[1].strip()
                    cfg["model"] = model
                    save_config(cfg)
                    print(f"Model set to: {display_model(model)}")
                else:
                    print(f"Current model: {display_model(model)}")
                continue
            elif user_input.startswith("/add-dir"):
                parts = user_input.split(maxsplit=1)
                arg = parts[1].strip() if len(parts) == 2 else ""
                _handle_add_dir(arg, extra_dirs, messages)
                continue
            elif user_input == "/xem" and os.environ.get("XALME_DEV") == "1" and xem.is_unlocked:
                print(f"\n{C.BOLD}XEM (Dev Mode - Unlocked){C.RESET}")
                print(f"Version: {xem.knowledge['metadata']['version']}")
                print(f"Principles: {len(xem.knowledge.get('principles', []))}")
                print(f"Patterns: {len(xem.knowledge.get('patterns', {}))}")
                continue
            elif user_input == "/xem" and os.environ.get("XALME_DEV") == "1":
                print(f"{C.RED}XEM is locked. Mandatory compiled activation file 'xalme.xem' not found or invalid.{C.RESET}")
                continue
            elif user_input.startswith("/btw"):
                parts = user_input.split(maxsplit=1)
                arg = parts[1].strip() if len(parts) == 2 else ""
                _handle_btw(arg, messages)
                continue
            elif user_input == "/cost":
                print(f"  {C.GRAY}L Cost and duration metrics not available for this provider.{C.RESET}")
                continue
            elif user_input == "/ctx":
                print(f"  {C.GRAY}L Context window metrics not implemented.{C.RESET}")
                continue
            elif user_input == "/plan":
                print(f"  {C.GRAY}L Plan mode not implemented.{C.RESET}")
                continue
            elif user_input == "/memory":
                print(f"  {C.GRAY}L Memory editing not implemented.{C.RESET}")
                continue
            elif user_input == "/mcp":
                print(f"  {C.GRAY}L MCP management not implemented.{C.RESET}")
                continue
            elif user_input == "/permissions":
                print(f"  {C.GRAY}L Tool permissions management not implemented.{C.RESET}")
                continue
            elif user_input == "/plugin":
                print(f"  {C.GRAY}L Plugin management not implemented.{C.RESET}")
                continue
            elif user_input == "/reload-plugins":
                print(f"  {C.GRAY}L No plugins to reload.{C.RESET}")
                continue
            elif user_input == "/release-notes":
                print(f"\n{C.BOLD}Xalme Code Release Notes{C.RESET}")
                print(f"  {C.CYAN}v1.1.0{C.RESET} - Initial OpenRouter integration and multi-provider support.")
                print(f"  {C.CYAN}v1.1.1{C.RESET} - Added security notes and workspace trust safety checks.")
                print(f"  {C.CYAN}v1.1.2{C.RESET} - Added System persona and extended slash command definitions.")
                continue
            elif user_input == "/branch":
                print(f"  {C.GRAY}L Conversation branching not implemented.{C.RESET}")
                continue
            elif user_input == "/compact":
                print(f"  {C.GRAY}L Conversation compaction not implemented.{C.RESET}")
                continue
            elif user_input == "/continue":
                print(f"  {C.GRAY}L Task continuation logic not implemented.{C.RESET}")
                continue
            elif user_input.startswith("/copy"):
                print(f"  {C.GRAY}L Clipboard interaction not implemented.{C.RESET}")
                continue
            elif user_input == "/export":
                print(f"  {C.GRAY}L Export to file not implemented.{C.RESET}")
                continue
            elif user_input == "/rename":
                print(f"  {C.GRAY}L Conversation renaming not implemented.{C.RESET}")
                continue
            elif user_input == "/diagnostics":
                print(f"  {C.GRAY}L LSP diagnostics not captured.{C.RESET}")
                continue
            elif user_input == "/clear-context-window":
                print(f"  {C.GRAY}L Context window overrides cleared.{C.RESET}")
                continue
            elif user_input == "/commit-message":
                print(f"  {C.GRAY}L Commit attribution not configured.{C.RESET}")
                continue
            elif user_input == "/quota":
                if get_provider(cfg) != PROVIDER_HOSTED:
                    print(f"{C.YELLOW}Quota only applies to the hosted (OpenRouter) provider. "
                          f"Switch with /providers.{C.RESET}")
                else:
                    _print_quota(api_key)
                continue
            elif user_input.startswith("/effort"):
                parts = user_input.split(maxsplit=1)
                arg = parts[1].strip() if len(parts) == 2 else ""
                effort = _handle_effort(arg, cfg, effort)
                continue
            elif user_input == "/skills":
                active_skill = _handle_skills(messages, active_skill)
                continue
            elif user_input == "/list models":
                _handle_list_models(model)
                continue
            elif user_input.startswith("/") and user_input not in ("/",):
                print(f"{C.YELLOW}Unknown command: {user_input}{C.RESET}  (try /help)")
                continue

            # A new message while a previous turn is still generating
            # interrupts it — cancel and wait for the worker to unwind
            # before touching `messages` or starting the next turn.
            if busy.is_set():
                _cancel_and_join("! Previous generation interrupted.")

            messages.append({"role": "user", "content": user_input})
            provider = get_provider(cfg)
            base_url = get_local_url(cfg)
            api_key = cfg.get("api_key", api_key) if provider == PROVIDER_HOSTED else cfg.get("api_key", "")

            cancel_event.clear()
            busy.set()
            gen_thread = threading.Thread(
                target=_worker,
                args=(messages, model, provider, base_url, api_key),
                daemon=True,
            )
            gen_thread.start()
            # Loop straight back to the top: a fresh "> " prompt is shown
            # immediately below, and the reply streams in above it as it
            # arrives. patch_stdout inserts our plain print() calls above
            # the live Application correctly; the spinner shown just above
            # that "> " line is driven by status_sink and redrawn by
            # prompt_toolkit's own refresh_interval timer — so nothing here
            # does raw cursor-movement math that could race with it.


if __name__ == "__main__":
    main()
