"""
Shared, thread-safe status object that drives the interactive REPL's live
spinner AND its in-progress streamed-answer preview — both rendered inside
cli.py's `message` callable (_render_prompt_message), i.e. as part of the
same live prompt_toolkit Application that owns the input box.

Why this exists: agent.py knows *when* a turn is "thinking" vs. actively
streaming tokens, but it has no business touching prompt_toolkit directly —
only cli.py owns the live Application. Earlier versions had agent.py's
ThinkingStatus animate itself with raw cursor-movement ANSI escapes
(`\033[2A`, `\033[2K`, ...) printed directly to the terminal, and later
(still wrong) tried streaming the answer word-by-word via repeated
print(word, end="") calls under patch_stdout. Both broke for the same
underlying reason: content written outside prompt_toolkit's own managed
render cycle has no way to safely coexist with a concurrently-redrawing
input box — patch_stdout can insert *complete, newline-terminated* prints
above a live Application just fine, but a partial line split across many
separate writes has no unambiguous hand-off point, so the live redraw and
our own writes end up fighting over the same terminal rows.

The fix used here: nothing about an in-progress turn is ever printed while
it's in progress. Both the spinner and the growing answer text live only
in this object; cli.py's `message` callable reads them and renders them as
part of the Application's own layout (the same trick already proven safe
for the spinner), which prompt_toolkit redraws itself on its own timer
(`refresh_interval`, see PromptSession in cli.py) — same pattern used for
e.g. a live clock in prompt_toolkit's own examples. Only once a turn's
answer is completely known does agent.py print it, exactly once, as a
single complete, newline-terminated block — which is the one thing
patch_stdout was always safe for.
"""
import threading
import time


class GenerationStatus:
    def __init__(self):
        self._lock = threading.Lock()
        self.active = False
        self.word = ""
        self.tip = ""
        self.start_time = 0.0
        self.content_started = False
        self.partial_text = ""

    def begin(self, word, tip):
        """Call when a 'thinking' phase starts (before the first streamed
        token or tool call of this sub-turn)."""
        with self._lock:
            self.word = word
            self.tip = tip
            self.start_time = time.time()
            self.content_started = False
            self.partial_text = ""
            self.active = True

    def append_partial(self, piece):
        """Call as streamed content arrives. This only ever mutates this
        object's own text — cli.py's `message` callable reads it back via
        partial_snapshot() and renders it as part of the SAME live
        prompt_toolkit Application already showing the spinner and input
        box, so growing it is exactly as safe as the spinner was. This is
        deliberately never routed through print()/patch_stdout: a
        streamed answer split across many print() calls with no trailing
        newline has no unambiguous point for patch_stdout to hand it off
        to prompt_toolkit's live redraw, which is what caused words to
        visibly overwrite each other in earlier attempts at this. Once the
        full answer is known it's printed exactly once, complete, with a
        trailing newline — see agent.py's _stream_assistant_turn."""
        with self._lock:
            self.partial_text += piece

    def mark_content_started(self):
        """Call the instant real output (streamed text or a tool call)
        starts, so the toolbar stops showing the spinner without us needing
        to know anything about turn boundaries."""
        with self._lock:
            self.content_started = True

    def end(self):
        """Call when the whole turn (all sub-turns/tool round-trips) is
        done, cancelled, or errored. Idempotent."""
        with self._lock:
            self.active = False
            self.content_started = False
            self.partial_text = ""

    def snapshot(self):
        """Returns None if the spinner shouldn't be shown right now, else
        (word, tip, elapsed_seconds). Safe to call from any thread —
        this is what the bottom_toolbar callable calls on every redraw."""
        with self._lock:
            if not self.active or self.content_started:
                return None
            return self.word, self.tip, time.time() - self.start_time

    def partial_snapshot(self):
        """Returns the in-progress answer text so far, or None if there's
        nothing to show (not generating, still thinking, or already
        finished/cleared). Safe to call from any thread."""
        with self._lock:
            if not self.active or not self.content_started or not self.partial_text:
                return None
            return self.partial_text
