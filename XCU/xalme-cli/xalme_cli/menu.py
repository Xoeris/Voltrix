"""
Small reusable arrow-key-navigable menu selector shared by cli.py and
slash_commands.py, so every "pick one of a few options" prompt in Xalme
CLI behaves the same way: Up/Down (or j/k) moves a `>` highlight, Enter
confirms, Esc/Ctrl-C cancels. Replaces the older pattern of printing a
numbered list and reading a typed number via input().
"""
from prompt_toolkit.application import Application
from prompt_toolkit.formatted_text import ANSI
from prompt_toolkit.key_binding import KeyBindings
from prompt_toolkit.layout import Layout
from prompt_toolkit.layout.containers import Window
from prompt_toolkit.layout.controls import FormattedTextControl

from .colors import C


def arrow_select(options, header="", footer="", initial_index=0):
    """
    Render `options` (a list of already-colored/plain label strings, one
    per line) as a navigable menu. Up/Down or j/k moves the highlighted
    `>` marker, Enter confirms the highlighted option, Esc/Ctrl-C cancels.

    `header` and `footer` are optional pre-formatted text blocks shown
    above/below the option list (e.g. a title line or a key-hint line).

    Returns the 0-based index of the confirmed option, or None if the
    user cancelled.
    """
    if not options:
        return None

    state = {"index": max(0, min(initial_index, len(options) - 1))}
    result = {"index": None}

    def get_text():
        lines = []
        for i, opt in enumerate(options):
            if i == state["index"]:
                lines.append(f" {C.GREEN}> {opt}{C.RESET}")
            else:
                lines.append(f"   {opt}")
        body = "\n".join(lines)
        parts = [p for p in (header, body, footer) if p]
        return ANSI("\n".join(parts))

    kb = KeyBindings()

    @kb.add("up")
    @kb.add("k")
    def _move_up(event):
        state["index"] = (state["index"] - 1) % len(options)

    @kb.add("down")
    @kb.add("j")
    def _move_down(event):
        state["index"] = (state["index"] + 1) % len(options)

    @kb.add("enter")
    def _confirm(event):
        result["index"] = state["index"]
        event.app.exit()

    @kb.add("escape")
    @kb.add("c-c")
    def _cancel(event):
        result["index"] = None
        event.app.exit()

    Application(
        layout=Layout(Window(FormattedTextControl(get_text))),
        key_bindings=kb,
        full_screen=False,
    ).run()

    return result["index"]
