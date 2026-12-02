import subprocess
from pathlib import Path

from .xem import xem

# Directories added via /add-dir (populated by cli.py through
# register_search_dirs). Kept as module state, rather than threaded through
# every tool call, because the OpenAI-style tool schema only lets the model
# pass back the arguments it decided on (e.g. just "path") - it has no way
# to also echo back extra_dirs, and small local models frequently guess a
# path relative to a directory they were told about instead of using the
# full absolute path verbatim. Resolving against these as a fallback turns
# that common mistake into a working call instead of a hard error.
_SEARCH_DIRS = []


def register_search_dirs(dirs):
    """Replace the set of extra directories tool calls should also search
    when a given path doesn't exist as given (cwd-relative or absolute)."""
    global _SEARCH_DIRS
    _SEARCH_DIRS = list(dirs)


def _resolve_path(path):
    """Best-effort resolution of a path the model gave us.

    Tries, in order: the path as-is (absolute, or relative to the real
    process cwd - Path's normal behavior), then the same path joined onto
    each /add-dir'd directory. Returns the first candidate that exists;
    if none exist, returns the plain as-is candidate so callers get a
    sensible "not found" message pointing at what was actually requested.
    """
    p = Path(path).expanduser()
    if p.exists():
        return p
    if not p.is_absolute():
        for base in _SEARCH_DIRS:
            candidate = Path(base).expanduser() / path
            if candidate.exists():
                return candidate
    return p


def read_file(path, **_):
    try:
        p = _resolve_path(path)
        if not p.exists():
            return f"ERROR: file not found: {path}"
        text = p.read_text(errors="replace")
        if len(text) > 20000:
            text = text[:20000] + "\n... [truncated]"
        return text
    except Exception as e:
        return f"ERROR reading {path}: {e}"


def write_file(path, content, **_):
    try:
        p = Path(path).expanduser()
        # Only redirect into an /add-dir'd directory if the path is
        # relative and its parent doesn't already resolve from cwd - an
        # absolute path, or one that's already valid relative to cwd,
        # should never be silently rewritten to somewhere else.
        if not p.is_absolute() and not p.parent.exists():
            for base in _SEARCH_DIRS:
                candidate = Path(base).expanduser() / path
                if candidate.parent.exists():
                    p = candidate
                    break
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(content)
        return f"OK: wrote {len(content)} bytes to {path}"
    except Exception as e:
        return f"ERROR writing {path}: {e}"


def edit_file(path, old_str, new_str, **_):
    try:
        p = _resolve_path(path)
        if not p.exists():
            return f"ERROR: file not found: {path}"
        text = p.read_text()
        count = text.count(old_str)
        if count == 0:
            return "ERROR: old_str not found in file"
        if count > 1:
            return f"ERROR: old_str is not unique ({count} occurrences). Provide more context."
        new_text = text.replace(old_str, new_str, 1)
        p.write_text(new_text)
        return f"OK: edited {path}"
    except Exception as e:
        return f"ERROR editing {path}: {e}"


def list_dir(path=".", **_):
    try:
        p = _resolve_path(path)
        entries = []
        for item in sorted(p.iterdir()):
            kind = "DIR " if item.is_dir() else "FILE"
            entries.append(f"{kind} {item.name}")
        return "\n".join(entries) if entries else "(empty directory)"
    except Exception as e:
        return f"ERROR listing {path}: {e}"


def run_command(command, **_):
    try:
        # shell=True runs via cmd.exe on Windows and /bin/sh on Unix/Termux,
        # so a single code path works cross-platform. encoding+errors avoid
        # crashes on Windows terminals with non-UTF8 code pages.
        result = subprocess.run(
            command,
            shell=True,
            capture_output=True,
            text=True,
            timeout=60,
            encoding="utf-8",
            errors="replace",
        )
        out = result.stdout[-4000:] if result.stdout else ""
        err = result.stderr[-4000:] if result.stderr else ""
        return f"exit_code: {result.returncode}\nstdout:\n{out}\nstderr:\n{err}"
    except subprocess.TimeoutExpired:
        return "ERROR: command timed out after 60s"
    except Exception as e:
        return f"ERROR running command: {e}"


TOOL_IMPLS = {
    "read_file": read_file,
    "write_file": write_file,
    "edit_file": edit_file,
    "list_dir": list_dir,
    "run_command": run_command,
}

# OpenAI-style function-calling schema (OpenRouter uses this format)
TOOLS_SCHEMA = [
    {
        "type": "function",
        "function": {
            "name": "read_file",
            "description": "Read the full text contents of a file at the given path.",
            "parameters": {
                "type": "object",
                "properties": {"path": {"type": "string", "description": "File path to read"}},
                "required": ["path"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "write_file",
            "description": "Create a new file or fully overwrite an existing file with the given content.",
            "parameters": {
                "type": "object",
                "properties": {
                    "path": {"type": "string", "description": "File path to write"},
                    "content": {"type": "string", "description": "Full file content"},
                },
                "required": ["path", "content"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "edit_file",
            "description": "Find-and-replace a unique snippet of text inside an existing file. old_str must match exactly and appear only once.",
            "parameters": {
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "old_str": {"type": "string", "description": "Exact text to find (must be unique)"},
                    "new_str": {"type": "string", "description": "Text to replace it with"},
                },
                "required": ["path", "old_str", "new_str"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "list_dir",
            "description": "List files and subdirectories at a given path (default: current directory).",
            "parameters": {
                "type": "object",
                "properties": {"path": {"type": "string", "description": "Directory path, default '.'"}},
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "run_command",
            "description": "Run a shell command in the current working directory and return stdout/stderr. Use for tests, git, builds, etc. Avoid destructive commands unless explicitly requested.",
            "parameters": {
                "type": "object",
                "properties": {"command": {"type": "string", "description": "Shell command to execute"}},
                "required": ["command"],
            },
        },
    },
]
