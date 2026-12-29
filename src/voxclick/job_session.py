"""Durable agent job session over a ``JobWorkspace``.

Owns the event stream and checkpoints for one job run: start/step/tool/
checkpoint/finish/fail/wait. The workspace's ``events.jsonl`` and
``steps.jsonl`` stay the durable log; ``.clicky/checkpoint.json`` stores the
model conversation so an interrupted job can resume.
"""

from __future__ import annotations

import json
import os
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Sequence

from .agent.events import EventEmitter
from .agent.llm import LLMMessage, message_from_dict, message_to_dict
from .job_workspace import JobWorkspace

__all__ = ["JobSession", "load_checkpoint"]


def _utc_now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


def _atomic_write_text(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + ".tmp")
    tmp.write_text(text, encoding="utf-8")
    os.replace(tmp, path)


class JobSession:
    """Event + checkpoint recorder for a single job execution."""

    def __init__(
        self,
        workspace: JobWorkspace,
        *,
        emitter: EventEmitter | None = None,
        max_steps: int = 12,
    ) -> None:
        self.ws = workspace
        self.emitter = emitter or EventEmitter()
        self.max_steps = int(max_steps)
        self.step = 0
        self.plan_steps: list[dict[str, Any]] = []
        self.status = "active"
        self.title = workspace.objective or workspace.root.name
        self.waiting_request: Any = None

    @property
    def checkpoint_path(self) -> Path:
        return self.ws.root / ".clicky" / "checkpoint.json"

    def start(self, title: str | None = None, **extra: Any) -> dict[str, Any]:
        if title:
            self.title = title
        self.status = "active"
        self.ws.log_event("job_started", self.title, **extra)
        self.emitter.emit(
            "job",
            id=self.ws.job_id,
            title=self.title,
            status="active",
            workspace=str(self.ws.root),
        )
        return self.emitter.last("job") or {}

    def plan(self, steps: Sequence[str]) -> None:
        self.plan_steps = [
            {"id": f"s{idx + 1}", "title": str(title), "status": "pending"}
            for idx, title in enumerate(steps)
            if str(title).strip()
        ]
        self.ws.log_event("plan", title=self.title, steps=[s["title"] for s in self.plan_steps])
        self.emitter.emit("plan", job_id=self.ws.job_id, steps=self.plan_steps)

    def begin_step(self, step: int, label: str = "") -> None:
        self.step = int(step)
        self.ws.log_step(self.step, label or f"Step {step}", status="active")
        if self.plan_steps:
            for idx, item in enumerate(self.plan_steps):
                if idx == self.step - 1:
                    item["status"] = "active"
                elif idx < self.step - 1:
                    item["status"] = "done"
            self.emitter.emit("plan", job_id=self.ws.job_id, steps=self.plan_steps)
        self.emitter.emit(
            "job",
            id=self.ws.job_id,
            title=self.title,
            status="active",
            step=self.step,
            workspace=str(self.ws.root),
        )

    def tool_event(
        self,
        tool_id: str,
        name: str,
        status: str,
        *,
        summary: str = "",
        args: Any = None,
        result: Any = None,
        error: str = "",
        duration: int | float | None = None,
    ) -> dict[str, Any]:
        fields: dict[str, Any] = {
            "id": tool_id,
            "name": name,
            "summary": summary or name,
            "status": status,
        }
        if args is not None:
            fields["args"] = args
        if result is not None:
            fields["result"] = result
        if error:
            fields["error"] = error
        if duration is not None:
            fields["duration"] = duration
        event = self.emitter.emit("tool", **fields)
        if status == "success":
            self.ws.log_event("tool_ok", name, ms=duration)
        elif status == "error":
            self.ws.log_event("tool_error", name, error=str(error)[:240])
        return event

    def checkpoint(
        self,
        messages: Sequence[LLMMessage],
        *,
        extra: dict[str, Any] | None = None,
    ) -> Path:
        payload: dict[str, Any] = {
            "version": 1,
            "job_id": self.ws.job_id,
            "objective": self.ws.objective,
            "step": self.step,
            "status": self.status,
            "updated_at": _utc_now(),
            "messages": [message_to_dict(m) for m in messages],
        }
        if extra:
            payload["extra"] = extra
        _atomic_write_text(
            self.checkpoint_path,
            json.dumps(payload, ensure_ascii=False, indent=2, default=str),
        )
        return self.checkpoint_path

    def load_messages(self) -> list[LLMMessage] | None:
        data = load_checkpoint(self.ws)
        if not data:
            return None
        raw = data.get("messages") or []
        messages = [message_from_dict(item) for item in raw if isinstance(item, dict)]
        return messages or None

    def update_status(self, status: str) -> None:
        self.status = status

    def finish(self, result: dict[str, Any], *, waiting: Any = None) -> None:
        status = "waiting" if waiting is not None else str(result.get("status") or "completed")
        self.status = status
        self.emitter.emit("result", **result)
        self.emitter.emit(
            "job",
            id=self.ws.job_id,
            title=self.title,
            status=status,
            workspace=str(self.ws.root),
            report=str(self.ws.report_path),
            artifacts=list(result.get("artifacts") or []),
        )
        self.emitter.emit("done", job_id=self.ws.job_id, status=status)

    def fail(self, error: str) -> None:
        self.status = "failed"
        self.ws.log_event("job_failed", error=str(error)[:400])
        self.emitter.emit("error", code="job_failed", message=str(error))
        self.emitter.emit(
            "job",
            id=self.ws.job_id,
            title=self.title,
            status="failed",
            workspace=str(self.ws.root),
            error=str(error),
        )
        self.emitter.emit("done", job_id=self.ws.job_id, status="failed")


def load_checkpoint(workspace: JobWorkspace) -> dict[str, Any] | None:
    """Read ``.clicky/checkpoint.json`` for a workspace if it exists and parses."""
    path = workspace.root / ".clicky" / "checkpoint.json"
    if not path.is_file():
        return None
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    return data if isinstance(data, dict) else None
