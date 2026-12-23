"""Local-only activity log (`activity.jsonl`) with secret redaction.

Records redacted summaries of tasks, routine outcomes, approval decisions,
MCP tool calls, and provider fallbacks. Never stores full prompts, responses,
raw tool arguments, or API keys/tokens.
"""

from __future__ import annotations

import json
import os
import time
from pathlib import Path
from typing import Any

from .redact import redact

ACTIVITY_FILE = "activity.jsonl"
MAX_RECORDS = 5000


def _owner_only(path: Path) -> None:
    try:
        os.chmod(path, 0o600)
    except OSError:
        pass


def _clean_text(value: str, limit: int = 240) -> str:
    if not value:
        return ""
    scrubbed = redact(str(value))
    collapsed = " ".join(scrubbed.split())
    return collapsed[:limit]


class ActivityStore:
    """Append-only local activity log in `cfg.data_dir/activity.jsonl`."""

    def __init__(self, data_dir: str | Path, *, max_records: int = MAX_RECORDS) -> None:
        self.path = Path(data_dir) / ACTIVITY_FILE
        self.max_records = max(1, max_records)
        self.path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        if self.path.exists():
            self._trim()

    def _trim(self) -> None:
        try:
            lines = self.path.read_text(encoding="utf-8", errors="replace").splitlines()
            if len(lines) <= self.max_records:
                return
            self.path.write_text("\n".join(lines[-self.max_records :]) + "\n", encoding="utf-8")
            _owner_only(self.path)
        except OSError:
            pass

    def append(
        self,
        kind: str,
        status: str,
        summary: str = "",
        *,
        error: str = "",
        task_id: int | None = None,
        run_id: str = "",
        routine_id: int | None = None,
        scope: str = "",
        tool: str = "",
        mutating: bool | None = None,
        provider: str = "",
        ts: float | None = None,
    ) -> dict[str, Any]:
        row: dict[str, Any] = {
            "t": round(time.time() if ts is None else ts, 3),
            "kind": str(kind or "event")[:40],
            "status": str(status or "")[:40],
            "summary": _clean_text(summary, 240),
        }
        clean_err = _clean_text(error, 240)
        if clean_err:
            row["error"] = clean_err
        if task_id is not None:
            row["task_id"] = int(task_id)
        if run_id:
            row["run_id"] = str(run_id)[:120]
        if routine_id is not None:
            row["routine_id"] = int(routine_id)
        if scope:
            row["scope"] = str(scope)[:80]
        if tool:
            row["tool"] = str(tool)[:120]
        if mutating is not None:
            row["mutating"] = bool(mutating)
        if provider:
            row["provider"] = str(provider)[:120]

        try:
            fd = os.open(self.path, os.O_CREAT | os.O_APPEND | os.O_WRONLY, 0o600)
            with os.fdopen(fd, "a", encoding="utf-8") as fh:
                fh.write(json.dumps(row, ensure_ascii=False) + "\n")
            _owner_only(self.path)
        except OSError:
            pass
        return row

    def list(
        self,
        *,
        kind: str | None = None,
        failed: bool = False,
        limit: int = 100,
    ) -> list[dict[str, Any]]:
        try:
            lines = self.path.read_text(encoding="utf-8", errors="replace").splitlines()
        except OSError:
            return []
        out: list[dict[str, Any]] = []
        for line in reversed(lines):
            if not line.strip():
                continue
            try:
                row = json.loads(line)
            except json.JSONDecodeError:
                continue
            if not isinstance(row, dict):
                continue
            if kind and row.get("kind") != kind:
                continue
            if failed and row.get("status") not in ("failed", "error", "denied", "timed_out", "timeout"):
                continue
            out.append(row)
            if len(out) >= max(1, limit):
                break
        return out

    def count(self) -> int:
        return len(self.list(limit=self.max_records))

    def clear(self) -> None:
        try:
            if self.path.exists():
                self.path.unlink()
        except OSError:
            pass
