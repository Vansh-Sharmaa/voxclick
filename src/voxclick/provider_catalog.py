"""One provider table shared by every VoxClick client.

Defaults, credential env names, base URLs, default models and the offline
model suggestions live in ``providers.json`` next to this file, so a model
or endpoint change is a data change, not a code change in Python, C#, Rust
and Swift. The Windows build links the same file into the app.

Runtime model lists should be discovered from the provider (GET /models) and
cached; the suggestions here are only what the pickers show before that.
"""

from __future__ import annotations

import json
from functools import lru_cache
from pathlib import Path
from typing import Any

CATALOG_FILE = Path(__file__).with_name("providers.json")

_FALLBACK_DEFAULTS = {
    "provider": "openrouter:google/gemini-3.1-flash-lite",
    "decider": "openai:gpt-6-luna",
    "stt": "openai:gpt-4o-mini-transcribe",
    "live_provider": "gemini-live:gemini-4-live",
    "grounder": "gemini-computer-use:gemini-3.5-flash-lite",
}


@lru_cache(maxsize=1)
def catalog() -> dict[str, Any]:
    try:
        data = json.loads(CATALOG_FILE.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}
    return data if isinstance(data, dict) else {}


def providers() -> list[dict[str, Any]]:
    return [p for p in catalog().get("providers") or [] if isinstance(p, dict) and p.get("id")]


def defaults() -> dict[str, str]:
    out = dict(_FALLBACK_DEFAULTS)
    configured = catalog().get("defaults")
    if isinstance(configured, dict):
        out.update({str(k): str(v) for k, v in configured.items() if isinstance(v, str) and v})
    return out


def _vendor_keyed(field: str) -> dict[str, Any]:
    """The vendor -> value map config uses (key_envs, base_urls).

    Only entries whose id is the vendor itself are included: an alias entry
    such as 9Router has its own base URL but shares the
    ``openai-compatible`` vendor, and letting it overwrite the vendor default
    would move every custom OpenAI-compatible server to the router's port.
    """
    out: dict[str, Any] = {}
    for entry in providers():
        vendor = str(entry.get("vendor") or "").strip()
        if not vendor or vendor != str(entry.get("id") or "").strip():
            continue
        value = entry.get(field)
        if not value:
            continue
        out[vendor] = list(value) if isinstance(value, list) else str(value)
    return out


def key_envs() -> dict[str, list[str]]:
    return {vendor: [str(name) for name in envs] for vendor, envs in _vendor_keyed("key_envs").items()}


def base_urls() -> dict[str, str]:
    return {vendor: url for vendor, url in _vendor_keyed("base_url").items()}


def provider(id_or_name: str | None) -> dict[str, Any] | None:
    """Entry by id, vendor or display name (case-insensitive), or None."""
    wanted = (id_or_name or "").strip().lower()
    if not wanted:
        return None
    for entry in providers():
        names = [entry.get("id"), entry.get("vendor"), entry.get("name"), *(entry.get("aliases") or [])]
        if any(str(name).strip().lower() == wanted for name in names if name):
            return entry
    return None


def default_model(id_or_name: str | None) -> str:
    entry = provider(id_or_name)
    return str((entry or {}).get("default_model") or "")


def model_suggestions(id_or_name: str | None) -> list[str]:
    entry = provider(id_or_name)
    return [str(m) for m in (entry or {}).get("model_suggestions") or []]


def vision_fallback_model(id_or_name: str | None = None) -> str:
    """The model the vision loop may fall back to after a real provider error."""
    direct = str((provider(id_or_name) or {}).get("vision_fallback_model") or "")
    if direct:
        return direct
    return default_model(id_or_name)


def brain_default_port() -> int:
    port = catalog().get("brain_port")
    try:
        return int(port.get("default") or 8765) if isinstance(port, dict) else 8765
    except (TypeError, ValueError):
        return 8765


def discovery_file_name() -> str:
    port = catalog().get("brain_port")
    name = port.get("discovery_file") if isinstance(port, dict) else None
    return str(name) if name else "brain.json"
