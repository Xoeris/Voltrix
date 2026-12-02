import json
import os
from pathlib import Path

import requests

CONFIG_DIR = Path.home() / ".xalme"
CONFIG_FILE = CONFIG_DIR / "config.json"

# ---------------------------------------------------------------------------
# Model branding
# ---------------------------------------------------------------------------
# Xoeris ships Xalme Code with a branded default model name rather than
# exposing the raw underlying OpenRouter model id everywhere. "Xalme 1.1" is
# the display/config name; MODEL_ALIASES maps it (and a few equivalent
# spellings a user might type) to the real OpenRouter model string that
# actually gets sent to the API. Any model id NOT in this map is treated as
# a raw OpenRouter model string and passed through unchanged, so users can
# still `/model <anything>` to pick a different underlying model directly.
XALME_DEFAULT_MODEL_NAME = "Xalme1.1"
_XALME_DEFAULT_UNDERLYING_MODEL = "poolside/laguna-s-2.1:free"

MODEL_ALIASES = {
    "xalme1.1": _XALME_DEFAULT_UNDERLYING_MODEL,
    "xalme-1.1": _XALME_DEFAULT_UNDERLYING_MODEL,
    "xalme 1.1": _XALME_DEFAULT_UNDERLYING_MODEL,
}

DEFAULT_MODEL = XALME_DEFAULT_MODEL_NAME

# Valid values for the OpenRouter unified `reasoning.effort` request field.
# https://openrouter.ai/docs/use-cases/reasoning-tokens - not every model
# honors this; unsupported models should just ignore it.
REASONING_EFFORTS = ("low", "medium", "high")

OPENROUTER_KEY_INFO_URL = "https://openrouter.ai/api/v1/auth/key"

# ---------------------------------------------------------------------------
# Provider selection (hosted OpenRouter vs. a local OpenAI-compatible server)
# ---------------------------------------------------------------------------
# "hosted"   -> talk to OpenRouter (requires an API key)
# "local"    -> talk to a local OpenAI-compatible chat/completions endpoint
# "xalme-xe" -> native local transformer inference using xalme-xe package
PROVIDER_HOSTED = "hosted"
PROVIDER_LOCAL = "local"
PROVIDER_XALME_XE = "xalme-xe"
VALID_PROVIDERS = (PROVIDER_HOSTED, PROVIDER_LOCAL, PROVIDER_XALME_XE)

DEFAULT_PROVIDER = PROVIDER_HOSTED
# Ollama is the most commonly pre-installed local server, so it's the
# fallback used before any detection/config has happened. /local always
# overrides this with whatever it actually finds running.
DEFAULT_LOCAL_URL = "http://localhost:11434/v1/chat/completions"
DEFAULT_LOCAL_MODEL = "local-model"


def get_provider(cfg):
    """Return the configured provider, defaulting to 'hosted'."""
    provider = cfg.get("provider", DEFAULT_PROVIDER)
    return provider if provider in VALID_PROVIDERS else DEFAULT_PROVIDER


def get_local_url(cfg):
    """Return the configured local server URL (chat/completions endpoint)."""
    return cfg.get("local_url", DEFAULT_LOCAL_URL)


# ---------------------------------------------------------------------------
# Local server auto-detection
# ---------------------------------------------------------------------------
# Known local OpenAI-compatible servers and their default ports. Each entry
# gives the base URL (no path) plus the specific `/v1/models` and
# `/v1/chat/completions` paths, since a couple of servers (notably plain
# Ollama, pre-OpenAI-compat) use slightly different routes.
LOCAL_SERVER_PRESETS = [
    {"name": "Ollama", "base": "http://localhost:11434", "models_path": "/v1/models", "chat_path": "/v1/chat/completions"},
    {"name": "LM Studio", "base": "http://localhost:1234", "models_path": "/v1/models", "chat_path": "/v1/chat/completions"},
    {"name": "text-generation-webui", "base": "http://localhost:5000", "models_path": "/v1/models", "chat_path": "/v1/chat/completions"},
    {"name": "koboldcpp", "base": "http://localhost:5001", "models_path": "/v1/models", "chat_path": "/v1/chat/completions"},
    {"name": "vLLM", "base": "http://localhost:8000", "models_path": "/v1/models", "chat_path": "/v1/chat/completions"},
    {"name": "llama.cpp server", "base": "http://localhost:8080", "models_path": "/v1/models", "chat_path": "/v1/chat/completions"},
    {"name": "LocalAI", "base": "http://localhost:8081", "models_path": "/v1/models", "chat_path": "/v1/chat/completions"},
]


def detect_local_servers(timeout=0.6):
    """
    Probe well-known local OpenAI-compatible server ports and return a list
    of dicts for every one that responds successfully:

        {"name": "Ollama", "chat_url": "...", "models": ["llama3.2:latest", ...]}

    `models` is whatever the server's `/v1/models` endpoint reports (may be
    empty if the server is up but has nothing loaded/pulled yet). Servers
    that don't respond within `timeout` seconds, or that error, are skipped
    silently — this is best-effort discovery, not a hard requirement.
    """
    found = []
    for preset in LOCAL_SERVER_PRESETS:
        models_url = preset["base"] + preset["models_path"]
        try:
            resp = requests.get(models_url, timeout=timeout)
        except requests.RequestException:
            continue
        if resp.status_code != 200:
            continue
        try:
            body = resp.json()
        except Exception:
            continue

        model_ids = []
        data = body.get("data") if isinstance(body, dict) else None
        if isinstance(data, list):
            for item in data:
                model_id = item.get("id") if isinstance(item, dict) else None
                if model_id:
                    model_ids.append(model_id)

        found.append(
            {
                "name": preset["name"],
                "chat_url": preset["base"] + preset["chat_path"],
                "models": model_ids,
            }
        )
    return found


def is_local_url_alive(chat_url, timeout=0.5):
    """
    Quick reachability check for a configured local chat/completions URL.
    Derives the sibling `/v1/models` endpoint (swap the last path segment)
    and does a lightweight GET. Returns True only on a clean 200 response;
    any connection failure, timeout, or non-200 status means False, so a
    stale/wrong URL (server restarted on a different port, etc.) is
    correctly reported as not alive.
    """
    if not chat_url:
        return False
    models_url = chat_url.rsplit("/", 1)[0] + "/models" if chat_url.endswith("/chat/completions") else chat_url
    try:
        resp = requests.get(models_url, timeout=timeout)
    except requests.RequestException:
        return False
    return resp.status_code == 200


def resolve_model(model_name):
    """
    Translate a branded/display model name (e.g. "Xalme1.1") into the real
    OpenRouter model id that should actually be sent in API requests. Any
    name not found in MODEL_ALIASES is assumed to already be a raw
    OpenRouter model string and is returned unchanged, so power users can
    still target arbitrary models directly.
    """
    return MODEL_ALIASES.get(model_name.strip().lower(), model_name)


def display_model(model_name):
    """
    The inverse of resolve_model: given either a branded name or the raw
    underlying model id, return the name that should be shown to the user
    in banners, /help, /model, and /settings. Keeps the Xoeris branding
    visible even if a raw alias target ends up stored (e.g. from an older
    config file written before this branding existed).
    """
    if model_name.strip().lower() in MODEL_ALIASES:
        return XALME_DEFAULT_MODEL_NAME
    if model_name == _XALME_DEFAULT_UNDERLYING_MODEL:
        return XALME_DEFAULT_MODEL_NAME
    return model_name


def ensure_config_dir():
    CONFIG_DIR.mkdir(parents=True, exist_ok=True)


def load_config():
    ensure_config_dir()
    if CONFIG_FILE.exists():
        try:
            return json.loads(CONFIG_FILE.read_text())
        except Exception:
            return {}
    return {}


def save_config(cfg):
    ensure_config_dir()
    CONFIG_FILE.write_text(json.dumps(cfg, indent=2))


def get_api_key(cfg):
    key = os.environ.get("OPENROUTER_API_KEY") or cfg.get("api_key")
    if not key:
        print("No OpenRouter API key found.")
        print("Get a free one at: https://openrouter.ai/keys")
        key = input("Paste your OpenRouter API key: ").strip()
        cfg["api_key"] = key
        save_config(cfg)
    return key


def fetch_key_info(api_key):
    """
    Query OpenRouter's key-info endpoint for credit usage / limits tied to
    the current API key. Returns the parsed `data` object on success.
    Raises RuntimeError with a readable message on any failure so callers
    can print it directly without needing to know about requests/HTTP.
    """
    try:
        resp = requests.get(
            OPENROUTER_KEY_INFO_URL,
            headers={"Authorization": f"Bearer {api_key}"},
            timeout=15,
        )
    except requests.RequestException as e:
        raise RuntimeError(f"could not reach OpenRouter: {e}")

    if resp.status_code != 200:
        raise RuntimeError(f"OpenRouter API error {resp.status_code}: {resp.text[:300]}")

    try:
        body = resp.json()
    except Exception:
        raise RuntimeError("OpenRouter returned a non-JSON response")

    data = body.get("data")
    if data is None:
        raise RuntimeError("unexpected response shape from OpenRouter (no 'data' field)")
    return data
