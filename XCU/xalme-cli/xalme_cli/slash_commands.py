"""
Slash-command system for Xalme Code: command definitions used for autocomplete
suggestions (shown as you type "/"), plus the interactive /settings panel.
"""
from prompt_toolkit.completion import Completer, Completion

from .colors import C
from .menu import arrow_select
from .config import (
    DEFAULT_LOCAL_MODEL,
    DEFAULT_LOCAL_URL,
    DEFAULT_MODEL,
    PROVIDER_HOSTED,
    PROVIDER_LOCAL,
    detect_local_servers,
    display_model,
    get_local_url,
    get_provider,
    save_config,
)

# Popular free models on OpenRouter (changes over time - check
# https://openrouter.ai/models?max_price=0 for the current list)
FREE_MODELS = [
    "meta-llama/llama-3.3-70b-instruct:free",
    "deepseek/deepseek-chat-v3.1:free",
    "qwen/qwen3-coder:free",
    "google/gemini-2.0-flash-exp:free",
    "mistralai/mistral-small-3.2-24b-instruct:free",
    "nvidia/nemotron-nano-9b-v2:free",
]

# name -> short description, shown in the autocomplete dropdown
SLASH_COMMANDS = {
    "/add-dir": "Add another directory to the session's context",
    "/branch": "Create a branch of the current conversation at this point",
    "/btw": "Add a side-note to context without sending a turn",
    "/clear": "Clear conversation history",
    "/clear-context-window": "Clear session-scoped context window overrides",
    "/commit-message": "Configure commit attribution text",
    "/compact": "Clear conversation history but keep a summary in context",
    "/continue": "Continue the current task",
    "/copy": "Copy Xalme CLI's last response to clipboard",
    "/cost": "Show the total cost and duration of the current session",
    "/ctx": "Show context window usage and token breakdown",
    "/cwd": "Show current working directory",
    "/diagnostics": "Show available LSP diagnostics already captured for this session",
    "/effort": "Set reasoning effort (low/medium/high/none)",
    "/exit": "Exit Xalme Code",
    "/export": "Export the current conversation to a file or clipboard",
    "/help": "Show available commands",
    "/list models": "List available models (default + free)",
    "/mcp": "Manage MCP servers",
    "/memory": "Edit Xalme CLI memory files",
    "/model": "Switch the active model",
    "/permissions": "Manage allow & deny tool permission rules",
    "/plan": "Enable plan mode or view the current session plan",
    "/plugin": "Manage Xalme CLI plugins",
    "/quit": "Exit Xalme Code",
    "/providers": "Scan for available providers (Ollama/LM Studio/OpenRouter) and switch",
    "/quota": "Show OpenRouter credit usage for this API key",
    "/release-notes": "View release notes",
    "/reload-plugins": "Activate pending plugin changes in the current session",
    "/rename": "Rename the current conversation",
    "/System": "Talk to System, the built-in AI Agent for Xalme CLI",
    "/settings": "Open the settings panel (API key, model, provider, etc.)",
    "/skills": "List and activate skills",
    "/tools": "List tools Xalme Code can use",
}


class SlashCommandCompleter(Completer):
    """Shows a dropdown of slash commands as soon as the user types '/'."""

    def get_completions(self, document, complete_event):
        text = document.text_before_cursor
        if not text.startswith("/"):
            return
        for cmd, desc in SLASH_COMMANDS.items():
            if cmd.startswith(text):
                yield Completion(
                    cmd,
                    start_position=-len(text),
                    display=cmd,
                    display_meta=desc,
                )


def help_text(current_model):
    lines = [f"{C.BOLD}Commands:{C.RESET}"]
    for cmd, desc in SLASH_COMMANDS.items():
        lines.append(f"  {C.CYAN}{cmd:<12}{C.RESET} {desc}")
    lines.append("")
    lines.append(f"{C.GRAY}Usage:{C.RESET}")
    lines.append(f"  {C.CYAN}/add-dir <path>{C.RESET}   e.g. /add-dir ../shared-lib")
    lines.append(f"  {C.CYAN}/btw <note>{C.RESET}       e.g. /btw ignore the tests/ folder for now")
    lines.append(f"  {C.CYAN}/effort <level>{C.RESET}   low | medium | high | none")
    lines.append(f"  {C.CYAN}/providers{C.RESET}       scan for and switch between Ollama/LM Studio/OpenRouter")
    lines.append("")
    lines.append(f"{C.GRAY}Current model: {current_model}{C.RESET}")
    lines.append("Just type normally to chat / ask for code changes.")
    return "\n".join(lines)


def tools_text():
    return f"""{C.BOLD}Available tools (used automatically by the model):{C.RESET}
  {C.CYAN}read_file{C.RESET}     Read a file's contents
  {C.CYAN}write_file{C.RESET}    Create or overwrite a file
  {C.CYAN}edit_file{C.RESET}     Find-and-replace a snippet in a file
  {C.CYAN}list_dir{C.RESET}      List a directory's contents
  {C.CYAN}run_command{C.RESET}   Run a shell command"""


def _mask_key(key):
    if not key:
        return "(not set)"
    if len(key) <= 8:
        return "*" * len(key)
    return key[:4] + "..." + key[-4:]


def run_settings_panel(cfg, model):
    """Interactive settings menu. Returns the (possibly updated) model."""
    while True:
        provider = get_provider(cfg)
        provider_label = "Local" if provider == PROVIDER_LOCAL else "Hosted (OpenRouter)"

        menu_items = [
            f"API key:      {_mask_key(cfg.get('api_key'))}",
            f"Model:        {display_model(model)}",
            "Browse free models",
            "Clear saved config (reset)",
            f"Provider:     {provider_label}  {C.GRAY}(local <-> hosted){C.RESET}",
            f"Local server URL: {get_local_url(cfg)}",
            "Back to chat",
        ]
        header = f"{C.BOLD}{C.CYAN}Xalme Code — Settings{C.RESET}"
        footer = f"\n {C.GRAY}↑/↓ to choose · Enter to confirm · Esc to go back{C.RESET}"
        idx = arrow_select(menu_items, header=header, footer=footer)

        if idx is None or idx == 6:
            break
        choice = str(idx + 1)

        if choice == "1":
            new_key = input("Paste new OpenRouter API key (blank to cancel): ").strip()
            if new_key:
                cfg["api_key"] = new_key
                save_config(cfg)
                print(f"{C.GREEN}API key updated.{C.RESET}")
        elif choice == "2":
            new_model = input(f"Enter model name (blank to keep '{display_model(model)}'): ").strip()
            if new_model:
                model = new_model
                cfg["model"] = model
                save_config(cfg)
                print(f"{C.GREEN}Model set to: {display_model(model)}{C.RESET}")
        elif choice == "3":
            model_labels = [f"{DEFAULT_MODEL} {C.GRAY}(Xoeris default){C.RESET}"] + list(FREE_MODELS)
            picked = arrow_select(
                model_labels,
                header=f"{C.BOLD}Free models on OpenRouter:{C.RESET}",
                footer=f"\n {C.GRAY}↑/↓ to choose · Enter to confirm · Esc to cancel{C.RESET}",
            )
            if picked is not None:
                model = DEFAULT_MODEL if picked == 0 else FREE_MODELS[picked - 1]
                cfg["model"] = model
                save_config(cfg)
                print(f"{C.GREEN}Model set to: {display_model(model)}{C.RESET}")
        elif choice == "4":
            picked = arrow_select(
                ["Yes, clear config", "No, cancel"],
                header=f"{C.BOLD}Clear API key and model settings?{C.RESET}",
                footer=f"\n {C.GRAY}↑/↓ to choose · Enter to confirm · Esc to cancel{C.RESET}",
            )
            if picked == 0:
                cfg.clear()
                save_config(cfg)
                model = DEFAULT_MODEL
                print(f"{C.YELLOW}Config cleared. Model reset to default.{C.RESET}")
        elif choice == "5":
            provider = get_provider(cfg)
            new_provider = PROVIDER_HOSTED if provider == PROVIDER_LOCAL else PROVIDER_LOCAL
            cfg["provider"] = new_provider
            save_config(cfg)
            label = "Local" if new_provider == PROVIDER_LOCAL else "Hosted (OpenRouter)"
            print(f"{C.GREEN}Provider switched to: {label}{C.RESET}")
            if new_provider == PROVIDER_LOCAL:
                print(f"{C.GRAY}Scanning for local LLM servers...{C.RESET}")
                servers = detect_local_servers()
                if servers:
                    chosen = servers[0]
                    cfg["local_url"] = chosen["chat_url"]
                    print(f"{C.GREEN}Detected {chosen['name']} at {chosen['chat_url']}{C.RESET}")
                    if chosen["models"]:
                        model = chosen["models"][0]
                        cfg["model"] = model
                        print(f"{C.GREEN}Model set to: {model}{C.RESET}")
                    elif not cfg.get("model"):
                        model = DEFAULT_LOCAL_MODEL
                        cfg["model"] = model
                    save_config(cfg)
                else:
                    print(f"{C.YELLOW}No local server detected. Use option 6 to set the endpoint "
                          f"manually, or /providers from the chat prompt to rescan.{C.RESET}")
                    if not cfg.get("model"):
                        model = DEFAULT_LOCAL_MODEL
                        cfg["model"] = model
                        save_config(cfg)
        elif choice == "6":
            new_url = input(
                f"Enter local server chat/completions URL (blank to keep '{get_local_url(cfg)}'): "
            ).strip()
            if new_url:
                cfg["local_url"] = new_url
                save_config(cfg)
                print(f"{C.GREEN}Local server URL set to: {new_url}{C.RESET}")

    return model
