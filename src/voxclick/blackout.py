"""Blackout / offline privacy mode for VoxClick.

Persists a boolean `blackout` setting under ``<data_dir>/blackout.json`` and
also honours the ``VOXCLICK_BLACKOUT`` environment variable and ``cfg.blackout``.

When active:
- The planner provider is forced to the configured offline/local provider and
  the decider is forced to ``"local"``.
- Outbound network tools (web, search, news, weather, email send, calendar,
  browser, and network MCP tools) are refused at ``tools/pipeline.py``.
- Speech-to-text is restricted to local speech (``whisper-local`` / ``parakeet``).
- ``privacy_center.collect_report`` surfaces the active blackout state.
"""

from __future__ import annotations

import json
import os
import threading
from pathlib import Path
from typing import Any

_TRUTHY = frozenset({"1", "true", "yes", "on"})
_FALSY = frozenset({"0", "false", "no", "off"})

# Network-capable tool names blocked when blackout mode is active.
NETWORK_TOOL_NAMES: frozenset[str] = frozenset({
    "web_search",
    "news",
    "fetch_url",
    "weather",
    "youtube_latest",
    "list_emails",
    "send_email",
    "calendar_events",
    "create_event",
    "browse",
    "browser_open",
    "browser_click",
    "browser_type",
    "browser_navigate",
    "browser_snapshot",
    "browser_screenshot",
    "web_fetch",
    "rag_web",
    "crawl",
    "download_file",
})

NETWORK_TOOL_PREFIXES: tuple[str, ...] = (
    "mcp.",
    "mcp_",
    "browser_",
    "web_",
    "net_",
)

LOCAL_STT_VENDORS: frozenset[str] = frozenset({
    "whisper-local",
    "parakeet",
    "local",
    "offline",
    "fake",
})

_lock = threading.Lock()


def _default_store_path(data_dir: str | os.PathLike | None = None) -> Path:
    if data_dir is not None:
        return Path(data_dir) / "blackout.json"
    from .config import _default_data_dir

    return Path(_default_data_dir()) / "blackout.json"


def _read_file(path: Path) -> bool:
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        return bool(data.get("enabled", False))
    except (OSError, ValueError, AttributeError):
        return False


def _write_file(path: Path, enabled: bool) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps({"enabled": bool(enabled)}, indent=2), encoding="utf-8")


def is_blackout(cfg: Any = None, *, data_dir: str | os.PathLike | None = None) -> bool:
    """Return True if blackout mode is enabled via env, config, or persisted store."""
    env_val = os.environ.get("VOXCLICK_BLACKOUT", "").strip().lower()
    if env_val in _TRUTHY:
        return True
    if env_val in _FALSY:
        return False
    if cfg is not None and bool(getattr(cfg, "blackout", False)):
        return True
    resolved_dir = data_dir if data_dir is not None else getattr(cfg, "data_dir", None)
    with _lock:
        return _read_file(_default_store_path(resolved_dir))


def set_blackout(
    enabled: bool,
    *,
    cfg: Any = None,
    data_dir: str | os.PathLike | None = None,
) -> dict[str, Any]:
    """Persist blackout mode state and update ``cfg.blackout`` if provided."""
    val = bool(enabled)
    resolved_dir = data_dir if data_dir is not None else getattr(cfg, "data_dir", None)
    path = _default_store_path(resolved_dir)
    with _lock:
        _write_file(path, val)
    if cfg is not None and hasattr(cfg, "blackout"):
        cfg.blackout = val
    return get_blackout_status(cfg=cfg, data_dir=resolved_dir)


def get_blackout_status(
    cfg: Any = None,
    *,
    data_dir: str | os.PathLike | None = None,
) -> dict[str, Any]:
    """Return a structured status dict for CLI, GUI, and Privacy Center."""
    resolved_dir = data_dir if data_dir is not None else getattr(cfg, "data_dir", None)
    env_val = os.environ.get("VOXCLICK_BLACKOUT", "").strip().lower()
    enabled = is_blackout(cfg, data_dir=resolved_dir)
    source = (
        "env"
        if env_val in (_TRUTHY | _FALSY)
        else ("config" if (cfg is not None and bool(getattr(cfg, "blackout", False))) else "store")
    )
    return {
        "enabled": enabled,
        "source": source,
        "store_path": str(_default_store_path(resolved_dir)),
        "blocked_tools": sorted(NETWORK_TOOL_NAMES),
        "local_stt_only": enabled,
        "local_decide": "local" if enabled else "",
    }


def is_network_tool(name: str) -> bool:
    """Return True if ``name`` is a network-facing tool that blackout blocks."""
    norm = (name or "").strip().lower()
    if not norm:
        return False
    if norm in NETWORK_TOOL_NAMES:
        return True
    return any(norm.startswith(prefix) for prefix in NETWORK_TOOL_PREFIXES)


def is_tool_blocked(name: str, cfg: Any = None, *, data_dir: str | os.PathLike | None = None) -> bool:
    """Return True when blackout is active and ``name`` is a network tool."""
    return is_blackout(cfg, data_dir=data_dir) and is_network_tool(name)


def block_reason(name: str) -> str:
    """Clear refusal message returned when a tool is blocked by blackout mode."""
    return (
        f"Blocked by Blackout privacy mode: '{name}' requires network access. "
        "Disable blackout (`voxclick blackout off`) to allow outbound tools."
    )


def effective_provider(cfg: Any) -> str:
    """Return the provider spec to use, forcing local/offline during blackout."""
    if is_blackout(cfg):
        offline = str(getattr(cfg, "offline_provider", "") or "").strip()
        return offline or "local"
    return str(getattr(cfg, "provider", "") or "")


def effective_decider(cfg: Any) -> str:
    """Return the decider to use, forcing 'local' during blackout."""
    if is_blackout(cfg):
        return "local"
    return str(getattr(cfg, "decider", "local") or "local")


def effective_stt(cfg: Any) -> str:
    """Return the STT setting, forcing local speech when blackout is active."""
    stt = str(getattr(cfg, "stt", "") or "").strip()
    if is_blackout(cfg):
        vendor = stt.split(":", 1)[0].strip().lower()
        if vendor in LOCAL_STT_VENDORS:
            return stt
        return "whisper-local"
    return stt
