"""Live step feed: a short, labelled list of what the agent just posted.

The brain emits one ``step`` wire event per command it has successfully sent.
The GUI shows these above the task list so a voice user can see what is
happening without following raw command lines.
"""

from __future__ import annotations

from collections import deque
from contextvars import ContextVar
from dataclasses import asdict, dataclass, field
from typing import Any

from ..commands import Command

MAX_STEPS = 40

# Set by the plan runner around each worker so the wire sink can tell plan
# lifecycle events apart from ordinary single-command steps.
STEP_CONTEXT: ContextVar[dict[str, Any] | None] = ContextVar("voxclick_step_context", default=None)


def _short(value: Any, limit: int = 48) -> str:
    text = " ".join(str(value or "").split())
    return text if len(text) <= limit else text[: limit - 1].rstrip() + "…"


_KEY_NAMES = {"control": "ctrl", "command": "cmd", "option": "alt", "return": "enter"}


def _keys(value: Any) -> str:
    if isinstance(value, (list, tuple)):
        return "+".join(_KEY_NAMES.get(str(part).lower(), str(part)) for part in value)
    return _short(value)


def app_for(cmd: Command) -> str:
    """The app or site a step is about, for the client's brand icon."""
    if cmd.verb == "open":
        text = str(cmd.args.get("text") or "").strip()
        if text:
            if "://" in text:
                host = text.split("://", 1)[1].split("/", 1)[0]
                return _short(host.removeprefix("www."), 32)
            return _short(text, 32)
    return ""


def short_text(value: Any, limit: int = 48) -> str:
    return _short(value, limit)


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
    cmd_id: Any = 0
    status: str = "done"
    step_id: str = ""
    worker: str = ""
    app: str = ""
    lane: str = ""
    parallel: bool = False
    duration_ms: float | None = None
    error: str = ""
    run_id: str = ""
    task_id: Any = None
    saw: str = ""
    did: str = ""

    def as_dict(self) -> dict[str, Any]:
        out = asdict(self)
        if out["duration_ms"] is None:
            out.pop("duration_ms")
        if out["task_id"] is None:
            out.pop("task_id")
        return out


@dataclass
class StepFeed:
    """A bounded, ordered list of the agent's recent steps (oldest first)."""

    max_steps: int = MAX_STEPS
    _steps: deque[StepEvent] = field(default_factory=deque, init=False, repr=False)
    _index: int = 0

    def _keep(self, event: StepEvent) -> StepEvent:
        self._steps.append(event)
        while len(self._steps) > self.max_steps:
            self._steps.popleft()
        return event

    def add(self, cmd: Command, cmd_id: Any = 0, **meta: Any) -> StepEvent:
        self._index += 1
        label = label_for(cmd)
        event = StepEvent(
            self._index, label, cmd.verb, cmd.raw, cmd_id,
            status=meta.pop("status", "done"),
            step_id=meta.pop("step_id", ""),
            worker=meta.pop("worker", ""),
            app=meta.pop("app", "") or app_for(cmd),
            lane=meta.pop("lane", ""),
            parallel=bool(meta.pop("parallel", False)),
            duration_ms=meta.pop("duration_ms", None),
            error=meta.pop("error", ""),
            run_id=meta.pop("run_id", ""),
            task_id=meta.pop("task_id", None),
            saw=str(meta.pop("saw", "") or ""),
            did=str(meta.pop("did", "") or label),
        )
        return self._keep(event)

    def start(self, cmd: Command, cmd_id: Any = 0, **meta: Any) -> StepEvent:
        meta["status"] = "running"
        meta.pop("duration_ms", None)
        return self.add(cmd, cmd_id, **meta)

    def start_label(self, label: str, verb: str, line: str, **meta: Any) -> StepEvent:
        """A running step for a tool worker that has no command line yet."""
        self._index += 1
        short = _short(label, 60)
        event = StepEvent(
            self._index, short, verb or "task", line or "", 0,
            status="running",
            step_id=meta.pop("step_id", ""),
            worker=meta.pop("worker", ""),
            app=meta.pop("app", ""),
            lane=meta.pop("lane", ""),
            parallel=bool(meta.pop("parallel", False)),
            run_id=meta.pop("run_id", ""),
            task_id=meta.pop("task_id", None),
            saw=str(meta.pop("saw", "") or ""),
            did=str(meta.pop("did", "") or short),
        )
        return self._keep(event)

    def update(self, event: StepEvent, **meta: Any) -> StepEvent:
        for name in ("cmd_id", "status", "worker", "app", "lane", "error", "run_id", "task_id", "saw", "did"):
            if name in meta and meta[name] is not None:
                setattr(event, name, meta[name])
        if "parallel" in meta and meta["parallel"] is not None:
            event.parallel = bool(meta["parallel"])
        if "duration_ms" in meta and meta["duration_ms"] is not None:
            event.duration_ms = round(float(meta["duration_ms"]), 1)
        return event

    def snapshot(self) -> list[dict[str, Any]]:
        return [step.as_dict() for step in self._steps]

    def clear(self) -> None:
        self._steps.clear()
        self._index = 0
