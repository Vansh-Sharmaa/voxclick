"""Live step feed: a short, labelled list of what the agent just posted.

The brain emits one ``step`` wire event per command it has successfully sent.
The GUI shows these above the task list so a voice user can see what is
happening without following raw command lines.
"""

from __future__ import annotations

from collections import deque
from dataclasses import asdict, dataclass, field
from typing import Any

from ..commands import Command

MAX_STEPS = 40


def _short(value: Any, limit: int = 48) -> str:
    text = " ".join(str(value or "").split())
    return text if len(text) <= limit else text[: limit - 1].rstrip() + "…"


_KEY_NAMES = {"control": "ctrl", "command": "cmd", "option": "alt", "return": "enter"}


def _keys(value: Any) -> str:
    if isinstance(value, (list, tuple)):
        return "+".join(_KEY_NAMES.get(str(part).lower(), str(part)) for part in value)
    return _short(value)


def label_for(cmd: Command) -> str:
    """One short, human-readable line for a command the agent posted."""
    verb, args = cmd.verb, cmd.args
    if verb == "open":
        return f"Open {_short(args.get('text'))}"
    if verb in ("say", "answer", "el_answer"):
        return f"Say {_short(args.get('text'))}"
    if verb == "done":
        return f"Done · {_short(args.get('text'))}"
    if verb == "type":
        return f"Type {_short(args.get('text'))}" if args.get("text") else "Type"
    if verb == "press":
        return f"Press {_keys(args.get('keys'))}"
    if verb in ("hold", "release"):
        return f"{verb.capitalize()} {_keys(args.get('keys'))}"
    if verb == "click":
        return "Right-click" if args.get("button") == "right" else "Click"
    if verb == "double":
        return "Double-click"
    if verb == "drag":
        return "Drag"
    if verb == "scroll":
        return "Scroll down" if (args.get("dy") or 0) > 0 else "Scroll up"
    if verb == "wait":
        ms = args.get("ms") or 0
        return f"Wait {ms / 1000:.1f}s"
    if verb == "inspect":
        return "Zoom in"
    if verb == "copy":
        return "Copy to clipboard"
    if verb == "task":
        return f"Task {_short(args.get('op'))}"
    return verb.replace("_", " ").capitalize()


@dataclass
class StepEvent:
    index: int
    label: str
    verb: str
    line: str
    cmd_id: int = 0

    def as_dict(self) -> dict[str, Any]:
        return asdict(self)


@dataclass
class StepFeed:
    """A bounded, ordered list of the agent's recent steps (oldest first)."""

    max_steps: int = MAX_STEPS
    _steps: deque[StepEvent] = field(default_factory=deque, init=False, repr=False)
    _index: int = 0

    def add(self, cmd: Command, cmd_id: int = 0) -> StepEvent:
        self._index += 1
        event = StepEvent(self._index, label_for(cmd), cmd.verb, cmd.raw, cmd_id)
        self._steps.append(event)
        while len(self._steps) > self.max_steps:
            self._steps.popleft()
        return event

    def snapshot(self) -> list[dict[str, Any]]:
        return [step.as_dict() for step in self._steps]

    def clear(self) -> None:
        self._steps.clear()
        self._index = 0
