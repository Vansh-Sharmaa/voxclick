"""Small in-memory TTL reflex cache for ToolBelt queries.

Keyed by ``(kind, normalized_query)`` so repeated weather, news, or system
health requests skip redundant network/system calls within their TTL window.
"""

from __future__ import annotations

import threading
import time
from typing import Any, Callable

DEFAULT_TTLS: dict[str, float] = {
    "weather": 300.0,
    "news": 300.0,
    "system_health": 10.0,
}


def normalize_key(kind: str, query: str = "") -> tuple[str, str]:
    return (
        (kind or "").strip().lower(),
        " ".join((query or "").strip().lower().split()),
    )


class ReflexCache:
    """Thread-safe in-memory TTL cache."""

    def __init__(self, *, now_fn: Callable[[], float] | None = None) -> None:
        self._now = now_fn or time.monotonic
        self._lock = threading.Lock()
        self._entries: dict[tuple[str, str], tuple[float, Any]] = {}

    def get(self, kind: str, query: str = "") -> tuple[bool, Any]:
        key = normalize_key(kind, query)
        now = float(self._now())
        with self._lock:
            item = self._entries.get(key)
            if item is None:
                return False, None
            expires_at, value = item
            if now >= expires_at:
                self._entries.pop(key, None)
                return False, None
            return True, value

    def set(self, kind: str, query: str, value: Any, *, ttl_s: float | None = None) -> None:
        ttl = float(ttl_s if ttl_s is not None else DEFAULT_TTLS.get((kind or "").lower(), 60.0))
        if ttl <= 0:
            return
        key = normalize_key(kind, query)
        expires_at = float(self._now()) + ttl
        with self._lock:
            self._entries[key] = (expires_at, value)

    def clear(self) -> None:
        with self._lock:
            self._entries.clear()
