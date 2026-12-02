"""
Xalme-XE Bridge
---------------
Interfaces with the standalone xalme-xe package for native transformer
inference.  Includes a ReAct-style tool-calling layer that lets the raw
completion model invoke XCU commands and file operations mid-generation.
"""

import re
import sys
import json
import subprocess
import torch
from pathlib import Path
from .xem import xem

# Add the engine directory to sys.path so we can import xalme_xe without
# pip install -e during dev.  Root is E:/.../Xalme/
sys.path.append(str(Path(__file__).parent.parent.parent / "engine"))

try:
    from xalme_xe import XalmeTransformer, XalmeTokenizer
    _HAS_XE = True
except ImportError:
    _HAS_XE = False

# ---------------------------------------------------------------------------
# XCU binary resolution
# ---------------------------------------------------------------------------
_XCU_SEARCH = [
    Path(__file__).parent.parent.parent / "xcu" / "target" / "release" / "xcu",
    Path("/usr/lib/voltrix/terminal/xcu"),
    Path(__file__).parent.parent.parent / "utilities" / "target" / "release" / "xcu.exe",
    Path(__file__).parent.parent.parent / "utilities" / "target" / "release" / "xcu",
    Path(__file__).parent.parent.parent / "utilities" / "target" / "xcu.exe",
    Path(__file__).parent.parent.parent / "utilities" / "target" / "xcu",
]


def _find_xcu():
    for p in _XCU_SEARCH:
        if p.exists():
            return str(p)
    import shutil
    return shutil.which("xcu") or "vlt.xcu"


_XCU_BIN = _find_xcu()

# ---------------------------------------------------------------------------
# APEX-CLI binary resolution
# ---------------------------------------------------------------------------
_APEX_PATH = Path(__file__).parent.parent.parent / "apex" / "apex.py"
_APEX_BIN = str(_APEX_PATH) if _APEX_PATH.exists() else None

# Pattern to detect tool calls in the model's output
_TOOL_RE = re.compile(r"<tool>(.*?)</tool>", re.DOTALL)


class XalmeEngineBridge:
    def __init__(self):
        self.model = None
        self.tokenizer = None
        self.is_ready = False
        self.model_name = ""
        self.available_models = []
        self._initialize()

    def _initialize(self):
        if not _HAS_XE:
            return

        # Search for .xesc models in xalme_cli/models/
        models_dir = Path(__file__).parent / "models"

        # Default model is 1.1 Forge when present; anything else ships
        # alongside it (e.g. xalme1.5-atlas.xesc) without changing defaults.
        DEFAULT_XESC = "xalme1.1-forge.xesc"
        model_path = None
        self.available_models = []

        if models_dir.is_dir():
            xesc_files = sorted(models_dir.glob("*.xesc"))
            self.available_models = [p.name for p in xesc_files]
            named = next((p for p in xesc_files if p.name == DEFAULT_XESC), None)
            model_path = named or (xesc_files[0] if xesc_files else None)

        if model_path and model_path.exists():
            try:
                self.model_name = model_path.stem
                self.model = XalmeTransformer.load(str(model_path))
                self.tokenizer = XalmeTokenizer.load(str(model_path))
                self.is_ready = True
            except Exception as e:
                print(f"Warning: Native engine failed to load {model_path.name}: {e}")

    # ------------------------------------------------------------------
    # Public API — called by agent.py's call_llm_stream
    # ------------------------------------------------------------------

    def generate_stream(self, messages):
        """Yield OpenAI-compatible chunk dicts, with a ReAct tool loop.

        The raw completion model doesn't natively support tool calling, so
        we detect `<tool>...</tool>` markers in its output, execute them,
        feed the results back as context, and let the model continue.
        """
        if not self.is_ready:
            yield self._make_chunk(
                "Error: Xalme-XE is not ready. "
                "Ensure a .xesc model is in the models/ folder."
            )
            return

        # Compact chat prompt with embedded tool hints + few-shot examples
        # (see _format_chat_prompt for why the full system prompt can't be
        # used - small .xesc context windows crop it out).
        augmented = list(messages)

        # Up to 5 tool round-trips per turn to prevent runaway loops
        for _round in range(5):
            prompt = self._format_chat_prompt(augmented)
            full_text = ""
            tool_call = None

            for piece in self._generate_once(prompt):
                full_text += piece
                # Wrap each token in an OpenAI-compatible chunk dict —
                # call_llm_stream/_stream_assistant_turn expect
                # {"choices": [{"delta": {...}}]}, never raw strings.
                yield self._make_chunk(piece)

                # Check if we've accumulated a complete <tool>...</tool>
                if tool_call is None:
                    m = _TOOL_RE.search(full_text)
                    if m:
                        tool_call = m.group(1).strip()

            if tool_call is None:
                # No tool call — generation is done
                return

            # Execute the tool and feed the result back
            result = self._execute_tool(tool_call)
            # Append the model's text + tool result as an assistant turn
            augmented.append({
                "role": "assistant",
                "content": full_text,
            })
            augmented.append({
                "role": "user",
                "content": f"[Tool Result: {result}]",
            })

    # ------------------------------------------------------------------
    # Single-shot generation (no tool loop)
    # ------------------------------------------------------------------

    def _generate_once(self, prompt):
        """Yield token text chunks for a single generation pass."""
        device = next(self.model.parameters()).device
        input_ids = torch.tensor(
            [self.tokenizer.encode(prompt)], dtype=torch.long, device=device
        )
        prompt_len = input_ids.size(1)

        temperature = 0.7
        top_k = 40
        repetition_penalty = 1.2
        no_repeat_ngram_size = 3

        stop_ids = self._stop_token_ids()
        # Turn-boundary markers plus the special-token spellings. The model
        # sometimes emits "<|endoftext|>" etc. as LITERAL text (regular BPE
        # tokens) because those strings appear inside its training corpus,
        # so they must be caught as strings too, not just as token ids.
        # Emission is buffered until the held-back tail provably can't grow
        # into any of these, so nothing stop-like ever reaches the UI.
        stop_strings = (
            "<|endoftext|>",
            "</s>",
            "<pad>",
            "<unk>",
            "\nUser:",
            "\nSystem:",
            "\nAssistant:",
        )
        max_hold = max(len(s) for s in stop_strings) - 1

        with torch.no_grad():
            idx = input_ids
            pending = ""
            for _ in range(1024):
                idx_cond = (
                    idx
                    if idx.size(1) <= self.model.config.block_size
                    else idx[:, -self.model.config.block_size :]
                )
                logits, _ = self.model(idx_cond)
                logits = logits[:, -1, :] / max(temperature, 1e-5)

                # Penalize only GENERATED tokens - penalizing the prompt too
                # distorts the distribution away from words in the preamble,
                # which visibly degrades response coherence.
                if repetition_penalty and repetition_penalty != 1.0:
                    gen_start = max(prompt_len - 1, 0)
                    seen = torch.unique(idx[0, gen_start:])
                    seen_logits = logits[0, seen]
                    logits[0, seen] = torch.where(
                        seen_logits > 0,
                        seen_logits / repetition_penalty,
                        seen_logits * repetition_penalty,
                    )

                if no_repeat_ngram_size and idx.size(1) >= no_repeat_ngram_size:
                    n = no_repeat_ngram_size
                    seq = idx[0].tolist()
                    prefix = tuple(seq[-(n - 1) :])
                    banned = set()
                    for i in range(len(seq) - n + 1):
                        if tuple(seq[i : i + n - 1]) == prefix:
                            banned.add(seq[i + n - 1])
                    if banned:
                        logits[0, list(banned)] = -float("Inf")

                v, _ = torch.topk(logits, top_k)
                logits[logits < v[:, [-1]]] = -float("Inf")

                probs = torch.nn.functional.softmax(logits, dim=-1)
                idx_next = torch.multinomial(probs, num_samples=1)

                token_id = idx_next[0].item()

                # Special/EOS tokens end the reply and are never emitted -
                # this is what kept "<|endoftext|>" visible in responses.
                if token_id in stop_ids:
                    break

                idx = torch.cat((idx, idx_next), dim=1)
                pending += self.tokenizer.decode([token_id])

                cut = len(pending)
                stop_hit = False
                for s in stop_strings:
                    p = pending.find(s)
                    if p != -1 and p < cut:
                        cut = p
                        stop_hit = True
                if not stop_hit:
                    cut = max(0, cut - max_hold)
                if cut > 0:
                    yield pending[:cut]
                    pending = pending[cut:]
                if stop_hit:
                    return

            if pending:
                yield pending

    def _stop_token_ids(self):
        """Ids that terminate generation silently (from the .xesc tokenizer's
        special tokens plus generic </s>)."""
        ids = set()
        for name in ("<|endoftext|>", "<pad>", "<unk>", "</s>"):
            try:
                tid = self.tokenizer.token_to_id(name)
            except Exception:
                tid = None
            if tid is not None:
                ids.add(tid)
        return ids

    # ------------------------------------------------------------------
    # Prompt formatting
    # ------------------------------------------------------------------

    def _format_chat_prompt(self, messages):
        """Format messages as a chat prompt the raw model understands.

        The .xesc models ship with a small block_size (e.g. 512 tokens),
        and generate() crops to the LAST block_size tokens - so the full
        agent system prompt plus verbose tool docs would push the system
        context out of the window entirely. Instead we emit a COMPACT
        purpose-built preamble plus tiny few-shot examples that prime
        conversational behavior, and keep only recent turns.
        """
        lines = [
            "You are Xalme Code, a friendly, concise AI coding assistant by Xoeris.",
            "Answer questions directly in plain text.",
            "Tools (only when file/build action needed):",
            "<tool>xcu read FILE</tool> read | <tool>xcu ls DIR</tool> list | "
            "<tool>write_file FILE CONTENT</tool> write | "
            "<tool>edit_file FILE OLD NEW</tool> edit | "
            "<tool>xcu replace FILE OLD NEW</tool> sed-like replace | "
            "<tool>apex ARGS</tool> android build/deploy.",
            "",
            "Examples:",
            "User: hi",
            "Assistant: Hello! How can I help you with your project today?",
            "",
            "User: what is python?",
            "Assistant: Python is a high-level programming language known for its "
            "readable syntax. It's popular for web backends, automation, data "
            "science, and scripting.",
            "",
            "User: read main.py",
            "Assistant: <tool>xcu read main.py</tool>",
            "",
        ]

        # Recent conversation, newest-last, budgeted so total fits the
        # model's context window alongside room to generate.
        history = []
        for m in reversed(messages):
            role = m.get("role", "")
            content = (m.get("content") or "").strip()
            if not content or role == "system":
                continue
            if len(content) > 300:
                content = content[:300]
            if role == "user":
                history.append(f"User: {content}")
            elif role == "assistant":
                history.append(f"Assistant: {content}")
            if len(history) >= 6:
                break
        history.reverse()

        # Ends exactly at "Assistant:" - matches the fine-tuning template
        # "User: {q}\nAssistant: {a}<|endoftext|>" where the reply begins
        # on the SAME line, so train/inference formats are identical.
        return "\n".join(lines + history + ["Assistant:"])

    # ------------------------------------------------------------------
    # Tool execution
    # ------------------------------------------------------------------

    def _execute_tool(self, tool_call):
        """Parse and execute a tool call string.  Returns the result text."""
        # write_file PATH CONTENT  (content everything up to end of string)
        m = re.match(r"write_file\s+(\S+)\s", tool_call)
        if m:
            path = m.group(1)
            content = tool_call[m.end() :]
            return self._tool_write_file(path, content)

        # edit_file PATH OLD_STR NEW_STR
        m = re.match(r"edit_file\s+(\S+)\s", tool_call)
        if m:
            path = m.group(1)
            rest = tool_call[m.end() :]
            parts = rest.split("\n", 2)
            if len(parts) >= 3:
                old_str, new_str = parts[0], parts[1]
                return self._tool_edit_file(path, old_str, new_str)
            return "ERROR: edit_file needs PATH, OLD_STR, NEW_STR (one per line)"

        # apex <args>
        if tool_call.startswith("apex ") or tool_call == "apex":
            apex_args = tool_call[len("apex ") :].strip() if tool_call != "apex" else []
            return self._tool_apex(apex_args)

        # xcu <args>
        if tool_call.startswith("xcu ") or tool_call == "xcu":
            xcu_args = tool_call[len("xcu ") :].strip() if tool_call != "xcu" else []
            return self._tool_xcu(xcu_args)

        return f"ERROR: unknown tool: {tool_call.split()[0] if tool_call else '(empty)'}"

    def _tool_xcu(self, args_str):
        """Execute an XCU command and return its output."""
        if not args_str:
            args_str = "help"
        try:
            result = subprocess.run(
                [_XCU_BIN] + args_str.split(),
                capture_output=True,
                text=True,
                timeout=30,
                encoding="utf-8",
                errors="replace",
            )
            out = result.stdout[-4000:] if result.stdout else ""
            err = result.stderr[-4000:] if result.stderr else ""
            if result.returncode != 0 and err:
                return f"exit_code: {result.returncode}\n{err}\n{out}"
            return out or err or "(no output)"
        except subprocess.TimeoutExpired:
            return "ERROR: xcu command timed out after 30s"
        except Exception as e:
            return f"ERROR running xcu: {e}"

    def _tool_apex(self, args_str):
        """Execute an APEX-CLI command and return its output."""
        if not _APEX_BIN:
            return "ERROR: APEX-CLI not found at apex/apex.py"
        if not args_str:
            args_str = "help"
        try:
            cmd = [sys.executable, _APEX_BIN] + args_str.split()
            result = subprocess.run(
                cmd,
                capture_output=True,
                text=True,
                timeout=120,
                encoding="utf-8",
                errors="replace",
                cwd=str(Path(_APEX_BIN).parent),
            )
            out = result.stdout[-4000:] if result.stdout else ""
            err = result.stderr[-4000:] if result.stderr else ""
            if result.returncode != 0 and err:
                return f"exit_code: {result.returncode}\n{err}\n{out}"
            return out or err or "(no output)"
        except subprocess.TimeoutExpired:
            return "ERROR: apex command timed out after 120s"
        except Exception as e:
            return f"ERROR running apex: {e}"

    def _tool_write_file(self, path, content):
        """Create or overwrite a file."""
        try:
            p = Path(path).expanduser()
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_text(content, encoding="utf-8")
            return f"OK: wrote {len(content)} chars to {path}"
        except Exception as e:
            return f"ERROR writing {path}: {e}"

    def _tool_edit_file(self, path, old_str, new_str):
        """Find-and-replace in a file."""
        try:
            p = Path(path).expanduser()
            if not p.exists():
                return f"ERROR: file not found: {path}"
            text = p.read_text(encoding="utf-8")
            count = text.count(old_str)
            if count == 0:
                return "ERROR: old_str not found in file"
            if count > 1:
                return f"ERROR: old_str appears {count} times — provide more context"
            p.write_text(text.replace(old_str, new_str, 1), encoding="utf-8")
            return f"OK: edited {path}"
        except Exception as e:
            return f"ERROR editing {path}: {e}"

    # ------------------------------------------------------------------
    # Helpers
    # ------------------------------------------------------------------

    @staticmethod
    def _make_chunk(content):
        return {
            "choices": [
                {
                    "delta": {"content": content},
                    "index": 0,
                    "finish_reason": None,
                }
            ]
        }


# Singleton bridge
xxe_bridge = XalmeEngineBridge()
