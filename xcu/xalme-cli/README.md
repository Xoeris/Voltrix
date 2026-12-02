# Xalme CLI (Python / pip / OpenRouter edition)

> PyPI package: **`xalme-cli`** · Command after install: **`xalme`**

A terminal-based AI coding assistant — reads/writes files, runs shell commands, and chats
with you right inside your project directory. Powered by **OpenRouter** (so you can use
free models). Installable via **pip** and works the same everywhere:
**Windows, macOS, Linux, and Termux (Android)**.

## 1. Install Python (if needed)

| Platform | Command |
|---|---|
| Termux (Android) | `pkg update && pkg upgrade -y && pkg install python -y` |
| Windows | Install from [python.org](https://python.org) (check "Add Python to PATH" during setup) |
| macOS | `brew install python` (or use the python.org installer) |
| Linux | Usually preinstalled; otherwise `sudo apt install python3 python3-pip` (Debian/Ubuntu) or your distro's equivalent |

Confirm it worked:
```bash
python --version    # Windows
python3 --version   # macOS / Linux / Termux
```

## 2. Get the code onto your device

Unzip/copy the `xalme-cli` folder wherever you like, then open a terminal in it:

```bash
cd xalme-cli
```

## 3. Install it with pip

Once published, anyone can install it globally with:

```bash
pip install xalme-cli
```

On Termux or some Linux systems with a locked-down system Python, you may need:
```bash
pip install xalme-cli --break-system-packages
```

On Windows, use `pip` or `python -m pip`:
```bash
python -m pip install xalme-cli
```

This registers the `xalme` command globally — it works from **any directory**, on any
of the four platforms.

To upgrade later:
```bash
pip install --upgrade xalme-cli
```

### Installing from source instead

If you're working from this source folder rather than PyPI:

```bash
pip install .
```

> **Important:** use `pip install .` (not `pip install -e .`) unless you're actively
> developing the CLI itself. The `-e` (editable) flag links the installed command back
> to this exact source folder — if you later move, rename, or delete that folder, the
> `xalme` command breaks with an error like `No such file or directory`. A plain
> `pip install .` copies the package into Python's site-packages, so it keeps working
> no matter what you do with the original folder.

## 4. Get a free OpenRouter API key

1. Go to https://openrouter.ai and sign up (free).
2. Go to https://openrouter.ai/keys and create a key.
3. OpenRouter has several models tagged `:free` (zero cost) — e.g.
   `meta-llama/llama-3.3-70b-instruct:free`, `deepseek/deepseek-chat-v3.1:free`,
   `qwen/qwen3-coder:free`. Check https://openrouter.ai/models?max_price=0 for the
   current free lineup — it changes over time.

Set the key as an environment variable:

```bash
export OPENROUTER_API_KEY="sk-or-v1-..."     # macOS / Linux / Termux, add to ~/.bashrc to persist
```
```powershell
setx OPENROUTER_API_KEY "sk-or-v1-..."       # Windows (PowerShell), restart terminal after
```

...or just run `xalme` and paste it when prompted — it'll be saved to
`~/.xalme/config.json` (`%USERPROFILE%\.xalme\config.json` on Windows) for next time.

## 5. Run it

```bash
xalme
```

You'll see a banner and a `xalme>` prompt. Type `/` on its own to see a dropdown of
every available command (autocomplete works as you type, just like Claude Code's CLI).

```
xalme> create a file called hello.py that prints "Hello from Xalme CLI"
xalme> run hello.py and show me the output
xalme> read main.py and explain what it does
```

### One-shot mode (no REPL)

```bash
xalme "list the files in this directory and summarize the project"
```

### Slash commands (type `/` to see autocomplete suggestions)

- `/help` — show all commands
- `/settings` — open the interactive settings panel (see below)
- `/model <name>` — switch model directly
- `/tools` — list the tools the model can use
- `/clear` — clear conversation history
- `/cwd` — print current working directory
- `/exit` or `/quit` — quit

### Settings panel

Run `/settings` inside the REPL to open an interactive menu:

```
Xalme CLI — Settings
  1) API key:      sk-o...w9x2
  2) Model:        meta-llama/llama-3.3-70b-instruct:free
  3) Browse free models
  4) Clear saved config (reset)
  0) Back to chat
```

- **Option 1** lets you paste a new API key without leaving the CLI.
- **Option 2** lets you type any model name directly.
- **Option 3** shows a curated list of current free OpenRouter models you can pick by
  number — no need to remember exact model ID strings.
- **Option 4** wipes `~/.xalme/config.json` and resets to defaults.

Your API key is partially masked (`sk-o...w9x2`) so it's safe to have on screen.

## What it can do

Xalme CLI gives the model OpenAI-style function-calling access to your filesystem
and shell:

| Tool | Purpose |
|---|---|
| `read_file` | Read a file's contents |
| `write_file` | Create or overwrite a file |
| `edit_file` | Find-and-replace a unique snippet in a file |
| `list_dir` | List a directory's contents |
| `run_command` | Run a shell command — uses cmd.exe on Windows, sh on Unix/Termux automatically |

All tool calls and their results print to your terminal so you can see exactly what
Xalme CLI is doing before it does more.

**Note:** Not every free OpenRouter model supports tool/function calling well. If a
model ignores the tools or errors oddly, try one explicitly listed as supporting tool
use on OpenRouter's model page (look for the "Tools" capability badge).

## Cross-platform details

- **Config location:** `Path.home() / ".xalme"` resolves correctly on every OS —
  `~/.xalme` on Unix-like systems, `C:\Users\<you>\.xalme` on Windows.
- **Colors:** uses `colorama` (auto-installed on Windows only) so ANSI colors render
  correctly in `cmd.exe` and PowerShell, not just Unix terminals.
- **Shell commands:** `run_command` uses Python's `subprocess` with `shell=True`,
  which automatically dispatches to `cmd.exe` on Windows and `/bin/sh` elsewhere —
  no platform-specific code needed in your prompts.
- **No hardcoded paths:** nothing in the codebase assumes Termux, a specific OS, or a
  specific install location.

## Robustness notes

- **Message sanitizing:** some OpenRouter providers (e.g. Poolside) attach non-standard
  extra fields like `reasoning_content` to their responses. Echoing those back verbatim
  on the next request can cause `duplicate field` errors. Xalme CLI strips assistant
  messages down to only the standard OpenAI-compatible fields before storing them.
- **Turn rollback:** if a request fails partway through a multi-step tool-use turn,
  history is rolled back to before that turn started, so a failed turn doesn't poison
  future requests.

## Troubleshooting

**`xalme: command not found` after install**
Your Python "Scripts"/"bin" directory isn't on PATH. Find it with
`python -m site --user-base` and add the `bin` (or `Scripts` on Windows) subfolder to
your PATH, or reinstall inside a virtualenv.

**`No such file or directory` when running `xalme`**
You installed with `pip install -e .` and then moved/renamed/deleted the source
folder. Reinstall with a plain `pip install .` from the current location of the
source folder — this copies the code so the source folder's location no longer
matters afterward.

**Colors look like garbled `\033[...]` text on Windows**
Make sure `colorama` installed correctly: `pip show colorama`. If missing, run
`pip install colorama`.

## Safety

`run_command` executes real shell commands. Review what Xalme CLI proposes before
approving destructive actions (it's instructed to avoid these unless you explicitly
ask, but always keep backups of anything important).

## Project structure

```
xalme-cli/
├── xalme_cli/
│   ├── __init__.py
│   ├── cli.py               # REPL + one-shot mode, banner, main loop
│   ├── agent.py               # OpenRouter API calls + tool-use loop + sanitizing/rollback
│   ├── tools.py                # local tool implementations + schema (cross-platform)
│   ├── slash_commands.py        # autocomplete + /settings panel + /help /tools text
│   ├── colors.py                 # cross-platform ANSI color handling (colorama on Windows)
│   └── config.py                  # API key / model config storage
├── setup.py
├── pyproject.toml
├── requirements.txt
└── README.md
```
