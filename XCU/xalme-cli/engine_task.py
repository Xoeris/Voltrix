"""
engine_task.py - XCU -> Xalme Engine task bridge
------------------------------------------------
Called by `xcu fix` / `xcu explain` (Rust side) to route a structured coding
question through the local Xalme-XE engine (or any configured provider) and
print plain-text results.

Usage (from xcu):
    python engine_task.py explain --file main.py --line 20
    python engine_task.py fix     --file main.py --line 20 --error "IndexError..."

Discovers the Xalme CLI package relative to this script so it works both in
dev checkouts and pip-installed layouts.
"""

import argparse
import sys
from pathlib import Path


def _load_bridge():
    here = Path(__file__).resolve().parent
    candidates = [
        here,                       # cli/ (this file lives there in dev)
        here.parent / "applications" / "Xalme" / "cli",
    ]
    for c in candidates:
        if (c / "xalme_cli" / "engine.py").exists():
            sys.path.insert(0, str(c))
            break
    else:
        print("ERROR: could not locate the xalme_cli package", file=sys.stderr)
        sys.exit(9)

    try:
        from xalme_cli.engine import xxe_bridge  # noqa: E402
        return xxe_bridge
    except Exception as e:  # noqa: BLE001
        print(f"ERROR: Xalme engine unavailable: {e}", file=sys.stderr)
        sys.exit(9)


def _read_snippet(path: Path, line: int | None, radius: int = 10) -> str:
    try:
        lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
    except OSError as e:
        print(f"ERROR: cannot read {path}: {e}", file=sys.stderr)
        sys.exit(3)

    if line is None:
        lo, hi = 0, min(len(lines), 200)
        header = f"(whole file, first {hi} lines)"
    else:
        lo = max(0, line - 1 - radius)
        hi = min(len(lines), line - 1 + radius + 1)
        header = f"(lines {lo + 1}-{hi}, target line {line})"

    out = [f"# {path.name} {header}"]
    for i in range(lo, hi):
        marker = ">>>" if line is not None and i == line - 1 else "   "
        out.append(f"{marker} {i + 1:4d}| {lines[i]}")
    return "\n".join(out)


def main() -> None:
    p = argparse.ArgumentParser(description="Route a coding task through the Xalme engine")
    p.add_argument("task", choices=["explain", "fix", "refactor"])
    p.add_argument("--file", required=True)
    p.add_argument("--line", type=int, default=None)
    p.add_argument("--error", default="", help="captured compiler/runtime error text")
    args = p.parse_args()

    bridge = _load_bridge()
    if not bridge.is_ready:
        print("ERROR: Xalme-XE engine has no loaded model (.xesc)", file=sys.stderr)
        sys.exit(9)

    snippet = _read_snippet(Path(args.file), args.line)

    if args.task == "explain":
        question = (
            "Explain concisely what this code does"
            + (f" and why line {args.line} fails" if args.line else "")
            + ".\nError output:\n"
            + (args.error or "(none)")
            + "\n\nCode:\n" + snippet
        )
    elif args.task == "refactor":
        question = (
            "Refactor this code for clarity, structure and efficiency while "
            "preserving behavior.\nReply format:\n"
            "NOTES: bullet list of what changed\nPATCH: the refactored code block\n"
            + ("\nFocus area:\n" + args.error + "\n" if args.error else "")
            + "\nCode:\n" + snippet
        )
    else:
        question = (
            "Diagnose the problem and propose a minimal corrected version of "
            + (f"line {args.line} only." if args.line else "the problematic section.")
            + "\nReply format:\nCAUSE: one short paragraph\nPATCH: the replacement code block\n"
            + "\nError output:\n" + (args.error or "(none)")
            + "\n\nCode:\n" + snippet
        )

    messages = [
        {"role": "system", "content": "You are Xalme Code, a precise debugging assistant."},
        {"role": "user", "content": question},
    ]

    out = []
    for chunk in bridge.generate_stream(messages):
        delta = chunk.get("choices", [{}])[0].get("delta", {})
        piece = delta.get("content", "")
        if piece:
            out.append(piece)
    print("".join(out))


if __name__ == "__main__":
    main()
