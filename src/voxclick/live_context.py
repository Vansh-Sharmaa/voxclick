"""Live context snapshot for VoxClick.

Maintains a lightweight cached snapshot refreshed at most every ~5-8 seconds
(or when explicitly invalidated on state change) with zero extra LLM calls.
Reuses ``today.snapshot`` and formats a compact hint for ``Session.brain()``.
"""

from __future__ import annotations

import threading
import time
from datetime import datetime
from pathlib import Path
from typing import Any

DEFAULT_TTL_S = 6.0


class LiveContextCache:
    """Thread-safe TTL cache for the current live context block."""

    def __init__(self, ttl_s: float = DEFAULT_TTL_S) -> None:
        self.ttl_s = float(ttl_s)
        self._lock = threading.Lock()
        self._last_ts: float = 0.0
        self._last_key: tuple[str, str, str] = ("", "", "")
        self._cached_block: str = ""

    def invalidate(self) -> None:
        with self._lock:
            self._last_ts = 0.0

    def get_block(
        self,
        cfg: Any,
        *,
        state: dict[str, Any] | None = None,
        memory_store: Any = None,
        now: float | None = None,
    ) -> str:
        """Return a compact live context string, refreshing at most once per TTL."""
        ts = time.monotonic()
        st = state or {}
        fg_app = str(st.get("frontmost_app") or st.get("app") or "").strip()
        fg_title = str(st.get("frontmost_window_title") or st.get("window_title") or "").strip()
        key = (fg_app, fg_title, str(getattr(cfg, "data_dir", "")))

        with self._lock:
            if self._cached_block and key == self._last_key and (ts - self._last_ts) < self.ttl_s:
                return self._cached_block

        block = build_live_context_block(cfg, state=st, memory_store=memory_store, now=now)
        with self._lock:
            self._cached_block = block
            self._last_ts = time.monotonic()
            self._last_key = key
        return block


def build_live_context_block(
    cfg: Any,
    *,
    state: dict[str, Any] | None = None,
    memory_store: Any = None,
    now: float | None = None,
) -> str:
    """Build a compact, single-block live context hint without any LLM calls."""
    wall_now = time.time() if now is None else now
    local_dt = datetime.fromtimestamp(wall_now)
    parts: list[str] = [f"Current time: {local_dt.strftime('%Y-%m-%d %H:%M (%a)')}"]

    st = state or {}
    fg_app = str(st.get("frontmost_app") or st.get("app") or "").strip()
    fg_title = str(st.get("frontmost_window_title") or st.get("window_title") or "").strip()
    if fg_app or fg_title:
        win_desc = f"{fg_app} — {fg_title}" if fg_app and fg_title else (fg_app or fg_title)
        parts.append(f"Foreground: {win_desc[:120]}")

    try:
        from .today import snapshot

        snap = snapshot(cfg, now=wall_now)
        due = snap.get("due") or []
        due_now = [r for r in due if float(r.get("due_at", 0.0)) <= wall_now and not r.get("paused")]
        if due_now:
            parts.append("Due now: " + "; ".join(str(r.get("text", ""))[:60] for r in due_now[:3]))
        elif due:
            nxt = due[0]
            parts.append(f"Next scheduled: {nxt.get('text', '')[:60]} ({nxt.get('when', '')})")
        commits = snap.get("commitments") or []
        if commits:
            parts.append("Open commitments: " + "; ".join(str(c.get("content", ""))[:60] for c in commits[:3]))
    except Exception:
        pass

    data_dir = Path(getattr(cfg, "data_dir", "."))
    try:
        from .approvals import ApprovalStore

        pending = ApprovalStore(data_dir).list()
        if pending:
            parts.append(f"Active approvals: {len(pending)}")
    except Exception:
        pass

    try:
        from .brain.harness import GoalStore

        goal = GoalStore(data_dir).active()
        if goal is not None:
            parts.append(f"Active goal: {goal.objective[:80]} ({goal.steps_taken}/{goal.max_steps} steps)")
    except Exception:
        pass

    if memory_store is not None:
        try:
            conflicts = memory_store.list_conflicts(status="open")
            if conflicts:
                parts.append(f"Open memory conflicts: {len(conflicts)}")
        except Exception:
            pass

    return "[Live context]\n" + "\n".join(parts)


_DEFAULT_CACHE = LiveContextCache()


def get_live_context_hint(
    cfg: Any,
    *,
    state: dict[str, Any] | None = None,
    memory_store: Any = None,
) -> str:
    """Module-level convenience wrapper using the shared 6s TTL cache."""
    return _DEFAULT_CACHE.get_block(cfg, state=state, memory_store=memory_store)
