import hashlib
import json
import os
import random
import re
import shutil
import sys
import threading
import time

import requests

from .colors import C
from .config import DEFAULT_LOCAL_URL, PROVIDER_HOSTED, PROVIDER_LOCAL, PROVIDER_XALME_XE
from .tools import TOOL_IMPLS, TOOLS_SCHEMA
from .xem import xem
from .engine import xxe_bridge
from .persona import get_System_system_prompt

OPENROUTER_URL = "https://openrouter.ai/api/v1/chat/completions"

# ---------------------------------------------------------------------------
# Animated "thinking" status line (antigravity-CLI-style: "● Elucidating...
# (esc to cancel · 12s)" plus a static tip line beneath it), shown from the
# moment a turn starts until the first real token or tool call arrives.
# ---------------------------------------------------------------------------

THINKING_WORDS = [
    "Elucidating", "Pondering", "Synthesizing", "Percolating", "Untangling",
    "Deliberating", "Composing", "Reticulating", "Assembling", "Contemplating",
    "Divining", "Marinating", "Puzzling", "Weaving", "Sifting", "Cogitating",
    "Noodling", "Mulling", "Conjuring", "Parsing",
]

TIPS = [
    "Use /btw to ask a quick side question without interrupting Claude's current work",
    "Type / on its own to see every available command",
    "Use /model <name> to switch models mid-session",
    "Press Esc while generating to cancel the current turn",
    "Use /add-dir to bring another folder into context",
    "Run /settings to change your API key, model, or provider",
]

# ---------------------------------------------------------------------------
# Topic-organized tip pools, used by _pick_smart_tip() below to weight the
# rotation toward whatever's actually relevant to the current session state
# (provider, effort, conversation length) rather than pulling from one flat,
# context-blind list. TIPS above is kept as the always-included baseline
# pool and as the fallback if anything ever calls random.choice(TIPS)
# directly (e.g. older code paths, tests).
# ---------------------------------------------------------------------------

TOPIC_TIPS = {
    # Moving around the CLI itself: commands, history, navigation.
    "navigation": [
        "Type / on its own to see every available command",
        "Use /clear to wipe conversation history and start fresh",
        "Use /compact to summarize history instead of clearing it outright",
        "Use /rename to give the current conversation a memorable name",
        "Use /branch to fork the conversation at this point without losing the original",
        "Use /export to save the conversation to a file or your clipboard",
        "Use /copy to copy Xalme CLI's last response to your clipboard",
    ],
    # Model / provider switching, reasoning effort, quotas.
    "models": [
        "Use /model <name> to switch models mid-session",
        "Run /list models to see the default model plus current free OpenRouter options",
        "Use /effort low|medium|high|none to control how much the model 'thinks' before answering",
        "Run /settings to change your API key, model, or provider from one menu",
        "Use /quota to check remaining OpenRouter credit for your API key",
    ],
    # Talking to a locally-hosted model instead of OpenRouter.
    "local": [
        "Use /local to scan for and switch to a local LLM server (LM Studio, Ollama, etc.)",
        "Use /hosted to switch back to OpenRouter if a local server feels slow or limited",
        "Local servers usually ignore /effort - it only affects hosted OpenRouter models",
        "If /local can't find your server, set its URL manually in /settings (option 6)",
    ],
    # Context window / long-running sessions.
    "context": [
        "Use /ctx to see context window usage and a token breakdown",
        "Use /compact to shrink a long conversation to a summary and free up context",
        "Use /add-dir to bring another project folder into context",
        "Use /clear-context-window to reset session-scoped context overrides",
    ],
    # Interrupting, canceling, or steering an in-flight turn.
    "control": [
        "Press Esc while generating to cancel the current turn",
        "Use /btw to add a side-note to context without spending a full turn",
        "Use /continue to pick a stalled or paused task back up",
    ],
    # Safety, tool visibility, and understanding what the model can do.
    "safety": [
        "Use /tools to see exactly which tools the model can call",
        "Use /permissions to manage which tools are auto-allowed or denied",
        "Review file edits and shell commands before approving anything destructive",
        "Xalme CLI only touches files inside directories you've added to context",
    ],
    # Cost/usage awareness (hosted provider specifically).
    "cost": [
        "Use /cost to see the total cost and duration of the current session",
        "Look for OpenRouter models tagged :free if you want zero-cost usage",
        "Use /quota to check remaining OpenRouter credit for your API key",
    ],
    # Skills / plugins / extensibility.
    "extensibility": [
        "Use /skills to list and activate skills for specialized tasks",
        "Use /plugin to manage Xalme CLI plugins",
        "Use /reload-plugins to pick up plugin changes without restarting",
        "Use /mcp to manage connected MCP servers",
    ],
}

# Tracks the last tip shown so back-to-back turns don't repeat one. There's
# one CLI session per process, so a module-level global is fine here.
_last_tip = None


def _pick_smart_tip(messages=None, provider=PROVIDER_HOSTED, effort=None):
    """
    Pick a tip weighted toward what's actually relevant to the current
    session state, instead of a context-blind random.choice() over one
    flat list. Falls back to the general TIPS pool when nothing more
    specific applies, and avoids repeating the immediately preceding tip.

    Weighting is deliberately soft (a relevant topic's tips are added to
    the candidate pool twice, not used exclusively) so the rotation still
    feels varied rather than robotically switching to "the local server
    tip" the instant provider == local, every single time.
    """
    global _last_tip

    relevant_topics = []

    if provider == PROVIDER_LOCAL:
        relevant_topics.append("local")
    else:
        relevant_topics.append("cost")

    if effort is None:
        relevant_topics.append("models")

    msg_count = len(messages) if messages else 0
    if msg_count > 20:
        # Long-running session: context-management tips become useful.
        relevant_topics.append("context")

    # Always keep a baseline of generally-useful topics in the mix.
    relevant_topics.extend(["navigation", "control", "safety"])

    # Weight relevant topics by including their tips twice, so they're
    # more likely to be picked without excluding everything else.
    candidates = list(TIPS)
    for topic in relevant_topics:
        candidates.extend(TOPIC_TIPS.get(topic, []))
        candidates.extend(TOPIC_TIPS.get(topic, []))
    # Give every topic at least one pass, so nothing is ever totally
    # unreachable even if it wasn't flagged "relevant" above.
    for tips in TOPIC_TIPS.values():
        candidates.extend(tips)

    # Avoid repeating the exact same tip twice in a row.
    pool = [t for t in candidates if t != _last_tip] or candidates
    tip = random.choice(pool)
    _last_tip = tip
    return tip


def _pick_thinking_word(messages):
    """Deterministically choose a thinking-verb based on the latest user
    message so the same prompt tends to show the same flavor of status
    (and different prompts show visibly different ones)."""
    last_user = ""
    for m in reversed(messages):
        if m.get("role") == "user":
            last_user = m.get("content") or ""
            break
    digest = hashlib.sha256(last_user.encode("utf-8", errors="ignore")).hexdigest()
    return THINKING_WORDS[int(digest, 16) % len(THINKING_WORDS)]


def _format_elapsed(seconds):
    seconds = max(0, int(seconds))
    if seconds < 60:
        return f"{seconds}s"
    m, s = divmod(seconds, 60)
    return f"{m}m {s:02d}s"


def _terminal_width():
    """Live terminal column count - see cli.py's identical helper for why
    this uses os.get_terminal_size() instead of shutil's (which checks the
    COLUMNS env var first, and that var goes stale after a pinch-zoom)."""
    try:
        return os.get_terminal_size(sys.stdout.fileno()).columns
    except (OSError, ValueError, AttributeError):
        return shutil.get_terminal_size(fallback=(80, 24)).columns


_ANSI_RE = re.compile(r"\x1b\[[0-9;]*m")


def _word_wrap(text, width=None):
    """
    Wrap `text` at word boundaries so the terminal never has to break a
    line mid-word when the user has zoomed in or out.

    Each paragraph (block separated by \n\n) is reflowed independently so
    blank-line spacing is preserved. Single newlines inside a paragraph are
    also respected (e.g. code blocks or bullet lists), meaning we only reflow
    runs of prose — any line that's shorter than `width` already is left
    alone; only lines that would exceed `width` characters are broken at the
    nearest preceding space.

    ANSI color escapes are counted as zero-width so the visual column count
    stays accurate even when the text contains color codes.
    """
    if width is None:
        width = _terminal_width()
    if width <= 0:
        return text

    def _visible_len(s):
        """Length of s ignoring ANSI escape sequences."""
        return len(_ANSI_RE.sub("", s))

    def _wrap_line(line):
        """Wrap a single line at word boundaries."""
        if _visible_len(line) <= width:
            return line
        words = line.split(" ")
        result_lines = []
        current = ""
        for word in words:
            candidate = current + (" " if current else "") + word
            if _visible_len(candidate) <= width:
                current = candidate
            else:
                if current:
                    result_lines.append(current)
                # If a single word is wider than the terminal, keep it whole
                # rather than breaking in the middle of it.
                current = word
        if current:
            result_lines.append(current)
        return "\n".join(result_lines)

    # Process line by line so single newlines (code blocks, bullets, etc.) are
    # respected while still reflowing any individual line that is too long.
    output_lines = []
    for line in text.split("\n"):
        output_lines.append(_wrap_line(line))
    return "\n".join(output_lines)



def _truncate_visible(s, max_width):
    """Truncate `s` (which may contain ANSI escapes) to at most
    `max_width` visible characters - see cli.py's identical helper for the
    full rationale. Used here so ThinkingStatus's raw `\\033[2A` (cursor up
    2 lines) redraw stays valid: it assumes each status/tip line occupies
    exactly one terminal row, which a pinch-zoom mid-generation can break
    if the line is left free to wrap."""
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


_ROTOR_FRAMES = ["x", "+", "X", "+"]


def _rotor_frame(elapsed, speed=0.12):
    """A loading icon that cycles x -> + -> X -> + -> (loop), i.e. an X
    rotating through its only two distinct 45-degree-apart silhouettes
    (an X and a +), with case/weight changes on top to read as motion
    rather than a slow blink. Replaces the old static '*' icon. Kept in
    sync with the identical helper in cli.py (used for the interactive
    REPL's spinner) - agent.py and cli.py are separate processes/import
    paths, so this is duplicated rather than shared."""
    return _ROTOR_FRAMES[int(elapsed / speed) % len(_ROTOR_FRAMES)]


def _shimmer_word(word, elapsed, band=3, speed=0.09):
    """
    Render `word` with a bright highlight band that sweeps across it from
    right to left, looping continuously once the band exits past the left
    edge - the Antigravity-CLI-style animated thinking label. Replaces the
    old static-colored word plus trailing '.'/'..'/'...' dots. See the
    identical helper in cli.py for the interactive REPL's version.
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


class ThinkingStatus:
    """
    Renders a single animated status line:

        x Elucidating...  (esc to cancel - 12s)  |  <tip>

    redrawn in-place with \r\033[2K on every tick. Using a single line
    means we never need \033[2A cursor-up, which broke when the terminal
    was zoomed mid-generation (the cursor ended up on the wrong physical
    row, leaving ghost spinner lines on screen). \r always returns to
    column 0 of the current row regardless of width changes, so zooming
    in or out has no effect on the redraw.
    """

    # Redraw frequency. Needs to be fast enough that the shimmer sweep and
    # rotor icon (both stepped in ~0.09-0.12s increments, see
    # _shimmer_word/_rotor_frame) look like continuous motion rather than
    # jumping several steps per redraw. This is only two short print()
    # calls per tick, so 10/sec is cheap.
    HEARTBEAT_EVERY = 0.1

    def __init__(self, word, cancel_event=None, messages=None, provider=PROVIDER_HOSTED, effort=None):
        self.word = word
        self.cancel_event = cancel_event
        self.messages = messages
        self.provider = provider
        self.effort = effort
        self._stop = threading.Event()
        self._start_time = time.time()
        self._thread = threading.Thread(target=self._run, daemon=True)
        self._printed = False

    def start(self):
        self._thread.start()

    def _run(self):
        tip = _pick_smart_tip(self.messages, self.provider, self.effort)
        # Track how many physical rows the last output occupied so we can
        # erase them all before redrawing. 0 = nothing printed yet.
        self._prev_rows = 0
        while not self._stop.is_set():
            if self.cancel_event is not None and self.cancel_event.is_set():
                break
            raw_elapsed = time.time() - self._start_time
            elapsed = _format_elapsed(raw_elapsed)
            width = _terminal_width()
            icon = _rotor_frame(raw_elapsed)

            # Single status line: truncated to (width-1) visible chars so the
            # terminal never soft-wraps it — wrapping is what causes ghost rows.
            status_part = (
                f"{C.ORANGE}{icon}{C.RESET} {_shimmer_word(self.word, raw_elapsed)} "
                f"{C.GRAY}(esc to cancel - {elapsed}){C.RESET}"
            )
            tip_part = f"  {C.GRAY}| {tip}{C.RESET}"
            combined = _truncate_visible(status_part + tip_part, max(1, width - 1))

            # Erase the previous output before redrawing.
            # \r\033[2K clears the bottom row; then for each additional row
            # above, move up one row and clear it too.
            erase = "\r\033[2K"
            for _ in range(self._prev_rows - 1):
                erase += "\033[1A\r\033[2K"
            sys.stdout.write(erase + combined)
            sys.stdout.flush()

            # Record how many physical rows this output occupies so the next
            # tick knows how much to erase.
            vis_len = len(_ANSI_RE.sub("", combined))
            self._prev_rows = max(1, (vis_len + width - 1) // width) if width > 0 else 1

            self._printed = True
            self._stop.wait(self.HEARTBEAT_EVERY)

    def stop(self):
        self._stop.set()
        self._thread.join(timeout=1)
        if self._printed:
            # Erase all physical rows the last output occupied.
            erase = "\r\033[2K"
            for _ in range(getattr(self, "_prev_rows", 1) - 1):
                erase += "\033[1A\r\033[2K"
            sys.stdout.write(erase)
            sys.stdout.flush()
            self._printed = False

def _get_system_prompt(cwd=None, extra_dirs=None):
    """Construct the system prompt, including XEM knowledge if unlocked.

    `cwd`/`extra_dirs` are stamped in explicitly because without them the
    model has no idea what "." or a bare relative path actually resolves
    to, and (especially with small local models) tends to hallucinate a
    plausible-looking relative path instead - which then fails in
    list_dir/read_file with a "path not found" error. Giving it the real
    absolute paths up front lets it call tools correctly on the first try.
    """
    cwd = cwd or os.getcwd()
    dirs_block = ""
    if extra_dirs:
        dirs_list = "\n".join(f"- {d}" for d in extra_dirs)
        dirs_block = f"\nAdditional directories added to this session (use their full absolute path):\n{dirs_list}\n"

    base = f"""You are Xalme Code, an AI coding assistant running in a terminal (CLI) by Xoeris.
You help the user write, debug, explain, and refactor code directly in their project directory.
Current working directory: {cwd}
{dirs_block}You have access to tools: read_file, write_file, edit_file, list_dir, and run_command.
Always pass full absolute paths to tools (e.g. based on the working directory above), not a
guessed relative path - if unsure what exists, call list_dir on the working directory or one of
the additional directories above first.
Use tools when the user asks you to inspect or change real files, run something, or otherwise
needs information about the actual project - never guess at file content or command output.
Do NOT call any tool for greetings, small talk, or general questions that don't reference the
project's files, directories, or commands (e.g. "hi", "thanks", "what can you do?") - just reply
normally in plain text for those.
Be concise in your explanations. Prefer showing diffs/edits over long prose.
When running shell commands, avoid destructive operations unless the user clearly asked for them."""

    if not xem.is_unlocked:
        return base

    knowledge = xem.knowledge
    principles = "\n- ".join(knowledge.get("principles", []))
    patterns = json.dumps(knowledge.get("patterns", {}), indent=2)
    practices = json.dumps(knowledge.get("best_practices", {}), indent=2)

    xem_block = f"\n\n[XEM Core Knowledge]\nPrinciples:\n- {principles}\n\nPatterns:\n{patterns}\n\nBest Practices:\n{practices}"
    return base + xem_block

class CancelController:
    """Drop-in replacement for threading.Event (used everywhere as
    `cancel_event`) that additionally keeps a reference to the in-flight
    `requests.Response` for the current stream, if any.

    Why: `call_llm_stream` used to only check `cancel_event.is_set()`
    between lines yielded by `resp.iter_lines()`. That read is a *blocking*
    socket call - while we're waiting on the server for the next byte
    (e.g. during the model's initial "thinking" delay before the first
    token, or any slow gap mid-stream), nothing re-checks the event until
    a line actually arrives. So pressing Esc could sit there doing
    nothing for several seconds, until the network happened to deliver
    more data - it looked like the cancel wasn't working.

    `set()` here closes the registered response immediately (from
    whatever thread called it - normally the prompt_toolkit key-binding
    handler on the main thread), which makes the blocked
    `iter_lines()`/`iter_content()` read raise right away instead of
    waiting for the next chunk. `is_set()`/`clear()` behave exactly like
    threading.Event so nothing else needs to change.
    """

    def __init__(self):
        self._event = threading.Event()
        self._resp = None
        self._lock = threading.Lock()

    def is_set(self):
        return self._event.is_set()

    def clear(self):
        self._event.clear()
        with self._lock:
            self._resp = None

    def set(self):
        self._event.set()
        with self._lock:
            resp = self._resp
        if resp is not None:
            try:
                resp.close()
            except Exception:
                pass

    def _register(self, resp):
        """Called by call_llm_stream once it has a live response. If a
        cancel already landed in the tiny window before this registers,
        close it immediately instead of leaving it dangling."""
        with self._lock:
            self._resp = resp
            already_cancelled = self._event.is_set()
        if already_cancelled:
            try:
                resp.close()
            except Exception:
                pass


def call_llm_stream(api_key, model, messages, effort=None, provider=PROVIDER_HOSTED, base_url=None, cancel_event=None):
    """
    Streams a chat completion as Server-Sent Events and yields each parsed
    JSON chunk (OpenAI-compatible `chat.completion.chunk` objects). Raises
    RuntimeError on a non-200 response or an in-band `{"error": ...}`
    payload.

    Works against either provider:
      - "hosted": OpenRouter (requires api_key, sends OpenRouter-specific
        headers, and supports the unified `reasoning.effort` field).
      - "local":  any OpenAI-compatible local server (LM Studio, Ollama's
        OpenAI-compat route, text-generation-webui, etc). `base_url` is the
        full chat/completions endpoint; api_key is optional and only sent
        if provided (most local servers don't require one).

    `effort`, if given, is one of "low"/"medium"/"high" and is passed
    through as OpenRouter's unified `reasoning.effort` field when talking
    to the hosted provider. Local servers generally ignore it, so it's
    omitted from the payload for that provider.

    `cancel_event`, if given, is a threading.Event checked before the
    request goes out and again on every streamed line. If it's set, the
    in-flight HTTP response is closed and GenerationCancelled is raised so
    the caller can unwind cleanly (used to let the user interrupt a
    generation by pressing Esc/Ctrl-C, or by sending a new message).
    """
    if cancel_event is not None and cancel_event.is_set():
        raise GenerationCancelled()

    if provider == PROVIDER_XALME_XE:
        # Native transformer route
        for chunk in xxe_bridge.generate_stream(messages):
            if cancel_event is not None and cancel_event.is_set():
                raise GenerationCancelled()
            yield chunk
        return

    is_local = provider == PROVIDER_LOCAL
    url = (base_url or DEFAULT_LOCAL_URL) if is_local else OPENROUTER_URL

    payload = {
        "model": model,
        "messages": messages,
        "tools": TOOLS_SCHEMA,
        "max_tokens": 102400,
        "stream": True,
    }
    if effort and not is_local:
        payload["reasoning"] = {"effort": effort}

    headers = {"Content-Type": "application/json"}
    if is_local:
        # Local OpenAI-compatible servers usually need no auth, but honor
        # a key if the user configured one (e.g. a proxied local server).
        if api_key:
            headers["Authorization"] = f"Bearer {api_key}"
    else:
        headers["Authorization"] = f"Bearer {api_key}"
        headers["X-Title"] = "Xalme CLI"

    try:
        resp = requests.post(url, headers=headers, json=payload, stream=True, timeout=120)
    except requests.RequestException as e:
        target = "local server" if is_local else "OpenRouter"
        raise RuntimeError(f"could not reach {target} at {url}: {e}")

    if resp.status_code != 200:
        target = "Local server" if is_local else "OpenRouter API"
        raise RuntimeError(f"{target} error {resp.status_code}: {resp.text[:500]}")

    # Hand the live response to the CancelController (if that's what we
    # were given) so a mid-stream cancel can close the socket immediately
    # instead of waiting for iter_lines() to naturally yield again. Plain
    # threading.Event instances (e.g. from callers/tests that don't need
    # this) simply won't have `_register` and are left alone.
    if cancel_event is not None and hasattr(cancel_event, "_register"):
        cancel_event._register(resp)
        if cancel_event.is_set():
            raise GenerationCancelled()

    # SSE bodies from both OpenRouter and local OpenAI-compatible servers are
    # always UTF-8, but requests only honors that when .encoding is set
    # explicitly - left unset, iter_lines(decode_unicode=True) falls back to
    # guessing the encoding per chunk, and for short streamed lines it can
    # guess wrong (e.g. Latin-1), mangling multi-byte characters like emoji
    # into mojibake (e.g. "ð" instead of "👋"). Forcing it here fixes that.
    resp.encoding = "utf-8"

    for raw_line in resp.iter_lines(decode_unicode=True):
        if cancel_event is not None and cancel_event.is_set():
            resp.close()
            raise GenerationCancelled()
        if not raw_line:
            continue
        if not raw_line.startswith("data:"):
            continue
        payload = raw_line[len("data:"):].strip()
        if payload == "[DONE]":
            return
        try:
            chunk = json.loads(payload)
        except json.JSONDecodeError:
            # Ignore stray keep-alive / malformed lines rather than dying mid-stream.
            continue

        if isinstance(chunk, dict) and chunk.get("error"):
            err = chunk["error"]
            raise RuntimeError(err.get("message") if isinstance(err, dict) else str(err))

        yield chunk


class GenerationCancelled(Exception):
    """Raised (internally, never surfaced to the user as a traceback) when
    a cancel_event is set mid-stream — either by pressing Esc/Ctrl-C while
    a turn is generating, or by submitting a new message that interrupts
    the in-flight one."""


# Splits streamed text into "words" (a run of non-whitespace plus the
# whitespace right after it), so the reply can be printed one word at a
# time instead of appearing all at once.
_WORD_RE = re.compile(r"\S+\s*|\s+")

# Delay between words as they're printed — gives the word-by-word "typing"
# effect. Only used in one-shot mode (status_sink is None), where there's
# no concurrent prompt_toolkit Application to conflict with — see the
# _stream_assistant_turn docstring for why the interactive REPL path can't
# safely do this.
_WORD_DELAY = 0.02


def _stream_assistant_turn(api_key, model, messages, effort=None, provider=PROVIDER_HOSTED, base_url=None, cancel_event=None, status_sink=None):
    """
    Consumes the streamed response for one assistant turn. If `status_sink`
    (a status.GenerationStatus) is given — the interactive REPL always
    passes one — this only mutates that shared object; cli.py's live
    `message` callable (_render_prompt_message) is what actually renders
    both the spinner and the growing answer text, via prompt_toolkit's own
    managed redraw loop (see status.py's module docstring for the full
    story on why it has to work this way — the short version: content
    written via print() while it's still in progress has no safe way to
    coexist with a concurrently-redrawing input box, so nothing about an
    in-progress turn is ever printed; only status_sink.append_partial() is
    called while streaming, and the complete answer is print()'d exactly
    once, as a single block, right at the end).

    If `status_sink` is None (one-shot `xalme "..."` mode, where there's no
    live prompt to conflict with), streams word-by-word directly to the
    terminal via the self-contained ThinkingStatus/print() path instead,
    which is safe there because nothing else is redrawing concurrently.

    Returns (content, tool_calls) where tool_calls is a list of standard
    OpenAI-style tool_call dicts (possibly empty).

    Raises GenerationCancelled (propagated from call_llm_stream) if
    cancel_event is set before or during the stream — callers should let
    it bubble up to run_agent_turn, which handles the cleanup/rollback.
    """
    word = _pick_thinking_word(messages)
    spinner = None
    if status_sink is not None:
        tip = _pick_smart_tip(messages, provider, effort)
        status_sink.begin(word, tip)
    else:
        # ThinkingStatus picks its own (smart) tip lazily in _run(), using
        # the same messages/provider/effort context passed through here.
        spinner = ThinkingStatus(word, cancel_event=cancel_event, messages=messages, provider=provider, effort=effort)
        spinner.start()

    def _hide_spinner():
        if status_sink is not None:
            status_sink.mark_content_started()
        elif spinner is not None:
            spinner.stop()

    content_started = False
    tool_call_started = False
    content_parts = []
    pending = ""
    # index -> {"id": str, "name": str, "arguments": str}
    tool_calls_acc = {}

    def _flush_words(buf, final=False):
        """One-shot mode: print every complete word currently in buf to
        the real terminal. Interactive REPL mode: reveal them into
        status_sink instead (no terminal writes at all — see the
        docstring above). Either way, returns whatever trailing partial
        word is left over (unless final=True, which flushes everything)."""
        out = []
        pos = 0
        for m in _WORD_RE.finditer(buf):
            token = m.group(0)
            if not final and m.end() == len(buf) and not token[-1:].isspace():
                # last token has no trailing whitespace yet — might still
                # be a partial word, hold it back for the next chunk
                break
            out.append(token)
            pos = m.end()
        for token in out:
            if status_sink is not None:
                # Interactive REPL: mirror tokens into status_sink as fast
                # as they arrive from the network — no artificial delay.
                # The live preview is driven by prompt_toolkit's own
                # refresh_interval (see _render_prompt_message in cli.py),
                # so sleeping here only holds up this same loop from
                # reading the next network chunk, making the preview lag
                # behind the actual stream instead of tracking it live.
                status_sink.append_partial(token)
            else:
                # One-shot mode: no live-preview redraw loop is watching
                # status_sink, so a small per-word delay here is what
                # creates the word-by-word "typing" effect on real
                # terminal output.
                # Wrap at word boundaries using the live terminal width so
                # zooming in/out never causes mid-word line breaks.
                print(f"{C.GREEN}{token}{C.RESET}", end="", flush=True)
                if token.strip():
                    time.sleep(_WORD_DELAY)
        return buf[pos:]

    try:
        for chunk in call_llm_stream(api_key, model, messages, effort=effort, provider=provider, base_url=base_url, cancel_event=cancel_event):
            choices = chunk.get("choices") or []
            if not choices:
                continue
            delta = choices[0].get("delta") or {}

            # Some reasoning-capable models stream their chain-of-thought as a
            # separate `reasoning` field ahead of the actual `content`. It's
            # intentionally never printed raw - local/small models often echo
            # a full draft answer into `reasoning` before repeating it in
            # `content`, which would otherwise look like a duplicated response.

            piece = delta.get("content")
            if piece:
                if not content_started:
                    _hide_spinner()
                    content_started = True
                content_parts.append(piece)
                pending += piece
                pending = _flush_words(pending)

            tc_deltas = delta.get("tool_calls") or []
            if tc_deltas and not content_started and not tool_call_started:
                _hide_spinner()
                tool_call_started = True
            for tc_delta in tc_deltas:
                idx = tc_delta.get("index", 0)
                entry = tool_calls_acc.setdefault(idx, {"id": None, "name": "", "arguments": ""})
                if tc_delta.get("id"):
                    entry["id"] = tc_delta["id"]
                fn = tc_delta.get("function") or {}
                if fn.get("name"):
                    entry["name"] += fn["name"]
                if fn.get("arguments"):
                    entry["arguments"] += fn["arguments"]

        if pending:
            _flush_words(pending, final=True)
    finally:
        # Guarantees the spinner/toolbar/partial-preview clears even on
        # GenerationCancelled or an unexpected exception mid-stream, not
        # just the happy path. In the interactive REPL path this is also
        # what clears status_sink.partial_text right as we're about to
        # print the same content permanently below.
        if status_sink is not None:
            status_sink.end()
        elif spinner is not None:
            spinner.stop()  # no-op if already stopped

    if status_sink is None:
        if content_started:
            print()  # blank line after streamed prose
    else:
        # Interactive REPL path: the answer was only ever visible as a
        # live preview inside status_sink (now cleared by end() above) —
        # this is its one and only appearance as permanent scrollback,
        # emitted as a single clean, newline-terminated print().
        full_text = "".join(content_parts)
        if full_text:
            # Apply word-wrap so that zoom-in/zoom-out never causes the
            # terminal to break a line in the middle of a word. We wrap at
            # the live terminal width (queried fresh here, after generation
            # is done, so a mid-generation zoom is picked up correctly).
            wrapped = _word_wrap(full_text)
            print(f"{C.GREEN}{wrapped}{C.RESET}\n")

    tool_calls = []
    for idx in sorted(tool_calls_acc):
        entry = tool_calls_acc[idx]
        tool_calls.append(
            {
                "id": entry["id"],
                "type": "function",
                "function": {"name": entry["name"], "arguments": entry["arguments"]},
            }
        )

    return "".join(content_parts), tool_calls


def _tool_result_is_error(result_text):
    """True if a tool's result string represents a failure - either an
    explicit 'ERROR: ...' string (unknown tool, exception, etc.) or a
    run_command result with a non-zero exit_code."""
    if result_text.startswith("ERROR"):
        return True
    m = re.search(r"exit_code:\s*(-?\d+)", result_text)
    if m and m.group(1) != "0":
        return True
    return False


def run_agent_turn(api_key, model, messages, verbose=True, effort=None, provider=PROVIDER_HOSTED, base_url=None, cancel_event=None, status_sink=None, extra_dirs=None):
    # Snapshot length so we can roll back cleanly if this turn fails partway
    # through (e.g. after a tool call was appended but the follow-up request
    # errors out), or is cancelled by the user mid-stream. Prevents a broken
    # half-turn from poisoning future requests.
    turn_start_length = len(messages)

    # See the "not tool_calls" branch below: tracks whether the most recent
    # round of tool calls contained a failure, and how many times we've
    # already nudged the model to react to a failure instead of going
    # silent, so we never loop on this indefinitely.
    had_tool_error = False
    empty_after_error_retries = 0
    MAX_EMPTY_AFTER_ERROR_RETRIES = 2

    # Ensure system prompt is up to date with XEM knowledge
    if messages and messages[0]["role"] == "system":
        base_prompt = _get_system_prompt(extra_dirs=extra_dirs)
        
        # Check if System Agent is active in history
        is_System = False
        for m in messages:
            if m["role"] == "system" and "[System Model Agent Activated]" in m.get("content", ""):
                is_System = True
                break
        
        if is_System:
            messages[0]["content"] = get_System_system_prompt(base_prompt)
        else:
            messages[0]["content"] = base_prompt

    while True:
        if cancel_event is not None and cancel_event.is_set():
            print(f"\n{C.YELLOW}! Generation cancelled.{C.RESET}")
            del messages[turn_start_length:]
            return messages
        try:
            content, tool_calls = _stream_assistant_turn(
                api_key, model, messages, effort=effort, provider=provider, base_url=base_url,
                cancel_event=cancel_event, status_sink=status_sink
            )
        except GenerationCancelled:
            print(f"\n{C.YELLOW}! Generation cancelled.{C.RESET}")
            del messages[turn_start_length:]
            return messages
        except Exception as e:
            print(f"\n{C.RED}API error: {e}{C.RESET}")
            err_text = str(e).lower()
            if provider == PROVIDER_LOCAL and ("connection refused" in err_text or "could not reach" in err_text):
                print(
                    f"{C.YELLOW}Couldn't reach your local server at {base_url or DEFAULT_LOCAL_URL}.{C.RESET}\n"
                    f"{C.GRAY}- Make sure it's actually running (e.g. `ollama serve`, or LM Studio's server toggle).\n"
                    f"- Run {C.CYAN}/local{C.GRAY} to rescan and pick the right server/port.\n"
                    f"- Or set it manually with {C.CYAN}/settings{C.GRAY} -> option 6.{C.RESET}"
                )
            del messages[turn_start_length:]
            return messages

        clean_msg = {"role": "assistant"}
        if content:
            clean_msg["content"] = content
        if tool_calls:
            clean_msg["tool_calls"] = tool_calls
            # Some providers require a non-empty content string alongside tool_calls
            if "content" not in clean_msg:
                clean_msg["content"] = ""
        elif "content" not in clean_msg:
            clean_msg["content"] = ""

        messages.append(clean_msg)

        if not tool_calls:
            # The model stopped calling tools. Normally that means it's done
            # and has something to say - but if the *previous* round ended
            # in a tool error (e.g. a failed shell command) and the model
            # came back with nothing (empty content, no new tool_calls), a
            # weak/local model has effectively given up silently instead of
            # retrying or explaining the failure. Nudge it to actually
            # react instead of just handing an empty turn back to the user.
            # Bounded to a couple of nudges so a model that keeps going
            # blank can't turn this into an infinite loop.
            if (
                not content
                and had_tool_error
                and empty_after_error_retries < MAX_EMPTY_AFTER_ERROR_RETRIES
            ):
                empty_after_error_retries += 1
                messages.append(
                    {
                        "role": "user",
                        "content": (
                            "The last command/tool call failed. Look at the "
                            "error above, then either retry with a corrected "
                            "command/arguments or explain to the user what "
                            "went wrong and suggest a fix. Don't just stop."
                        ),
                    }
                )
                continue
            return messages

        had_tool_error = False
        for tc in tool_calls:
            if cancel_event is not None and cancel_event.is_set():
                print(f"{C.YELLOW}! Generation cancelled - skipping remaining tool calls.{C.RESET}")
                break
            name = tc["function"]["name"]
            try:
                args = json.loads(tc["function"].get("arguments") or "{}")
            except Exception:
                args = {}

            if verbose:
                preview = json.dumps(args)
                if len(preview) > 120:
                    preview = preview[:120] + "..."
                print(f"{C.CYAN}> {name}{C.RESET}{C.GRAY}({preview}){C.RESET}", flush=True)

            impl = TOOL_IMPLS.get(name)
            result = impl(**args) if impl else f"ERROR: unknown tool {name}"
            result_text = str(result).strip() or "(no content)"
            is_error = _tool_result_is_error(result_text)
            if is_error:
                had_tool_error = True
            status = C.RED if is_error else C.GRAY
            # Multi-line results get their own indented block under a single
            # "└" branch marker, matching the tree-style output in the
            # reference UI, instead of one long unbroken line.
            preview_lines = result_text[:500].splitlines() or ["(no content)"]
            print(f"  {status}L {preview_lines[0]}{C.RESET}")
            for extra in preview_lines[1:]:
                print(f"    {status}{extra}{C.RESET}")
            if len(result_text) > 500:
                print(f"    {C.GRAY}... [truncated]{C.RESET}")

            messages.append(
                {
                    "role": "tool",
                    "tool_call_id": tc.get("id"),
                    "content": str(result),
                }
            )
        # Successful tool calls reset the nudge counter - only consecutive
        # failed-then-silent rounds should count toward the retry cap.
        if not had_tool_error:
            empty_after_error_retries = 0
        # loop again so the model can react to tool results; the next
        # _stream_assistant_turn call prints its own "Thinking..." status.
