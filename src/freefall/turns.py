"""Per-turn log: one JSON line per request the brain handled.

Answers "why didn't that work?" from the outside: what the user said, which
route handled it, which tools ran, how long it took, what failed, and what
the reply was. Unlike the per-session telemetry file, this is one rolling
file (`turns.jsonl` in the data dir) so a user can read a single history.

Nothing here goes to a model or over the wire. Like `runs/`, it holds the
user's own words: the folder and the file are owner-only, and a turn record
never includes frame pixels or an API key.
"""

from __future__ import annotations

import json
import os
import time
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

TURNS_FILE = "turns.jsonl"
# Keep the file readable: past this many lines the next start rewrites the
# tail. 2000 turns is weeks of use for a heavy voice user.
MAX_LINES = 2000


def _owner_only(path: Path) -> None:
    try:
        os.chmod(path, 0o600)
    except OSError:  # Windows ACLs, or a filesystem without modes
        pass


@dataclass
class Turn:
    """One request and what the brain did with it."""

    heard: str = ""
    route: str = ""  # "instant" | "tools" | "planner" | "plan" | "workflow" | "schedule" | ...
    mode: str = ""
    session: str = ""
    task_id: int | None = None
    tools: list[str] = field(default_factory=list)
    started_at: float = field(default_factory=time.time)
    error: str = ""

    def as_dict(self) -> dict[str, Any]:
        return {
            "t": round(self.started_at, 3),
            "heard": self.heard[:500],
            "route": self.route,
            "mode": self.mode,
            "session": self.session,
            "task_id": self.task_id,
            "tools": list(self.tools),
        }


class TurnLog:
    """Append-only turn history with an optional rotation on open."""

    def __init__(self, data_dir: str | Path, *, max_lines: int = MAX_LINES) -> None:
        self.path = Path(data_dir) / TURNS_FILE
        self.max_lines = max(1, max_lines)
        self.path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        if self.path.exists():
            self._trim()

    def _trim(self) -> None:
        try:
            lines = self.path.read_text(encoding="utf-8", errors="replace").splitlines()
            if len(lines) <= self.max_lines:
                return
            keep = lines[-self.max_lines :]
            self.path.write_text("\n".join(keep) + "\n", encoding="utf-8")
            _owner_only(self.path)
        except OSError:
            pass

    def record(self, turn: Turn, **extra: Any) -> None:
        row = turn.as_dict() | {k: v for k, v in extra.items() if v not in (None, "")}
        try:
            fd = os.open(self.path, os.O_CREAT | os.O_APPEND | os.O_WRONLY, 0o600)
            with os.fdopen(fd, "a", encoding="utf-8") as fh:
                fh.write(json.dumps(row, ensure_ascii=False, default=str) + "\n")
        except OSError:
            pass  # a full disk must not fail a task

    def start(self, turn: Turn) -> Turn:
        """The request line, written before anything runs so a crash or a
        restart still leaves a trace of what was asked."""
        self.record(turn, phase="start")
        return turn

    def finish(self, turn: Turn, *, status: str, reply: str = "", ms: float = 0.0, error: str = "") -> None:
        self.record(
            turn,
            phase="end",
            status=status,
            reply=(reply or "").strip()[:600],
            ms=round(ms, 1),
            error=error[:300],
        )

    def recent(self, limit: int = 20) -> list[dict[str, Any]]:
        try:
            lines = self.path.read_text(encoding="utf-8", errors="replace").splitlines()
        except OSError:
            return []
        out = []
        for line in lines[-max(1, limit) :]:
            try:
                row = json.loads(line)
            except json.JSONDecodeError:
                continue
            if isinstance(row, dict):
                out.append(row)
        return out