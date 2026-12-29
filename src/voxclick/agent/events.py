"""Structured agent event protocol shared by the engine, CLI and GUI.

Every event is a plain dict with a ``type`` field plus type-specific fields.
The GUI (``clients/web/src/bridge.ts``) consumes the same shapes through
``window.__voxclickDispatch``; the CLI writes them one JSON object per line
with ``--events``.
"""

from __future__ import annotations

import json
import sys
from typing import Any, Callable, TextIO

__all__ = ["EventEmitter", "JsonlEventSink", "make_event", "EVENT_TYPES"]

EVENT_TYPES = (
    "route",
    "phase",
    "plan",
    "job",
    "token",
    "message",
    "tool",
    "approval",
    "artifact",
    "model",
    "verification",
    "subagent",
    "result",
    "error",
    "done",
)


def make_event(event_type: str, **fields: Any) -> dict[str, Any]:
    event: dict[str, Any] = {"type": str(event_type)}
    event.update(fields)
    return event


class EventEmitter:
    """Collects events and forwards each one to an optional sink callable."""

    def __init__(self, sink: Callable[[dict[str, Any]], Any] | None = None) -> None:
        self.sink = sink
        self.events: list[dict[str, Any]] = []

    def emit(self, event_type: str, **fields: Any) -> dict[str, Any]:
        event = make_event(event_type, **fields)
        self.events.append(event)
        if self.sink is not None:
            try:
                self.sink(event)
            except Exception:
                pass
        return event

    def of_type(self, event_type: str) -> list[dict[str, Any]]:
        return [e for e in self.events if e.get("type") == event_type]

    def last(self, event_type: str) -> dict[str, Any] | None:
        for event in reversed(self.events):
            if event.get("type") == event_type:
                return event
        return None


class JsonlEventSink:
    """Write one JSON event per line to a text stream (stdout by default)."""

    def __init__(self, stream: TextIO | None = None) -> None:
        self.stream = stream or sys.stdout

    def __call__(self, event: dict[str, Any]) -> None:
        line = json.dumps(event, ensure_ascii=False, default=str)
        self.stream.write(line + "\n")
        self.stream.flush()
