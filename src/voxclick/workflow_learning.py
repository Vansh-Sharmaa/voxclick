"""Learn a workflow by doing it (OpenSky 0.9.8+ workflow-learning.js).

Typed in the bar while no model is needed:

    learn workflow <name>     start learning: the next steps you do are recorded
    review workflow           show the draft `save workflow <name> [...]`
    cancel workflow           throw the draft away

While a lesson is open, every command the user runs through the normal
session route (instant, local, planner) is turned into a workflow step:

    type "ferry tickets"        ->  type "{{text}}"
    click <control>             ->  click {{control}}
    type "text" into <control>  ->  type "{{text}}" into {{control}}
    press cmd+f                 ->  press cmd+f          (navigation keys only)
    open "Chrome"               ->  open "Chrome"
    wait 500                    ->  wait 500

Each typed value and each clicked control becomes its own input ({{text}},
{{text2}}, {{control}}...), never a recorded literal, coordinate or element
id. A step outside that vocabulary discards the whole draft: dropping one
step could turn the next key into a different action (OpenSky keeps the same
rule). The draft is only text in the bar until the user saves it through the
normal `save workflow` path, so the safety gate, approvals and validation are
the same as for a hand-written workflow.

Privacy: no screen images, model replies or click coordinates are kept.
"""

from __future__ import annotations

import json
import re

from .commands import Command, parse_line
from .workflows import (
    MAX_LEARNED_STEPS,
    MAX_NAME_CHARS,
    WorkflowError,
    _valid_control_name,
    named_step,
)

# Keys a learned workflow may press on its own: navigation and editing keys,
# never a key that can send, pay or delete (OpenSky's fixed phrase vocabulary
# covers the same set: tabs, address bar, zoom, page up/down, arrows, enter,
# escape, select all).
_NAV_KEYS = frozenset(
    {
        "tab", "return", "escape", "up", "down", "left", "right",
        "home", "end", "pageup", "pagedown", "delete", "backspace", "space",
    }
)
_NAV_COMBOS = frozenset(
    {
        ("cmd", "l"), ("cmd", "t"), ("cmd", "w"), ("cmd", "r"), ("cmd", "f"),
        ("cmd", "g"), ("cmd", "a"), ("cmd", "z"), ("cmd", "shift", "z"),
        ("cmd", "+"), ("cmd", "-"), ("cmd", "0"), ("cmd", "up"), ("cmd", "down"),
        ("cmd", "left"), ("cmd", "right"), ("cmd", "["), ("cmd", "]"),
        ("cmd", "home"), ("cmd", "end"),
        ("control", "tab"), ("control", "shift", "tab"), ("control", "l"),
        ("control", "f"), ("control", "r"), ("control", "home"), ("control", "end"),
        ("shift", "tab"),
        ("alt", "left"), ("alt", "right"), ("alt", "up"), ("alt", "down"),
        ("option", "left"), ("option", "right"),
        ("shift", "up"), ("shift", "down"), ("shift", "left"), ("shift", "right"),
        ("shift", "home"), ("shift", "end"), ("shift", "pageup"), ("shift", "pagedown"),
        ("shift", "return"),
    }
)
_LEARN_RE = re.compile(r"^learn\s+workflow\s+([a-z][a-z0-9 _-]*)$", re.I)
_RESERVED_RE = re.compile(r"^(?:learn|review|cancel)\s+workflows?\b", re.I)
_PREFIX_RE = re.compile(r"^(?:hey[,\s]+)?voxclick[,.!]?\s+|^(?:please[,\s]+)?(?:can|could)\s+you\s+|^please[,\s]+", re.I)
_NAME_RE = re.compile(r"^[a-z0-9][a-z0-9_-]*$")


def _clean(text: str) -> str:
    line = " ".join(str(text or "").strip().split())
    line = _PREFIX_RE.sub("", line).strip()
    return line.rstrip(".!?。").strip()


def learning_command(text: str) -> dict | None:
    """Recognise a workflow-learning command, or None for anything else.

    Returns {"action": "learn", "name": ...} | {"action": "review"} |
    {"action": "cancel"} | {"action": "invalid"} (malformed but reserved:
    never sent to a model).
    """
    line = _clean(text)
    if not line or not _RESERVED_RE.match(line):
        return None
    if re.fullmatch(r"cancel\s+workflow", line, re.I):
        return {"action": "cancel"}
    if re.fullmatch(r"review\s+workflow", line, re.I):
        return {"action": "review"}
    m = _LEARN_RE.fullmatch(line)
    if m:
        name = re.sub(r" +", "-", m.group(1).strip().lower())
        if name and len(name) <= MAX_NAME_CHARS and _NAME_RE.match(name):
            return {"action": "learn", "name": name}
    return {"action": "invalid"}


class WorkflowLesson:
    """A draft workflow built from steps the user just performed."""

    def __init__(self, name: str):
        self.name = name
        self.lines: list[str] = []
        self.fields = {"text": 0, "control": 0}
        self.failed = False
        self.reason = ""

    def _field(self, kind: str) -> str:
        self.fields[kind] += 1
        n = self.fields[kind]
        return "{{" + kind + ("" if n == 1 else str(n)) + "}}"

    def _press(self, keys: list[str]) -> str | None:
        combo = tuple(keys)
        if len(combo) == 1 and combo[0] in _NAV_KEYS:
            return "press " + combo[0]
        if combo in _NAV_COMBOS:
            return "press " + "+".join(combo)
        return None

    def template(self, line: str) -> str | None:
        """The template for one executed command line, or None when the step
        cannot be replayed safely from a saved workflow."""
        raw = (line or "").strip()
        if not raw:
            return None
        step = named_step(raw)
        if step is not None:
            if step["kind"] == "click":
                name = step["name"]
                if not _valid_control_name(name):
                    return None
                return "click " + self._field("control")
            # type "<text>" into <control>
            parsed = parse_line("type " + step["text"])
            if not isinstance(parsed, Command) or not parsed.args.get("text"):
                return None
            name = step["name"]
            if not _valid_control_name(name):
                return None
            return f"type {self._field('text')} into {self._field('control')}"
        parsed = parse_line(raw)
        if not isinstance(parsed, Command):
            return None
        verb = parsed.verb
        if verb == "type":
            return f"type {self._field('text')}"
        if verb == "press":
            return self._press(list(parsed.args.get("keys") or []))
        if verb == "open":
            text = str(parsed.args.get("text") or "")
            if not text or len(text) > 96:
                return None
            # Keep the app/folder name literal; re-quote so the template is
            # one canonical command line.
            return "open " + json.dumps(text, ensure_ascii=False)
        if verb == "wait":
            ms = int(parsed.args.get("ms") or 0)
            return f"wait {ms}" if 0 < ms <= 15000 else None
        return None

    def add(self, lines: list[str]) -> None:
        """Record executed command lines. One unsupported step (or running
        past the step cap) discards the entire draft."""
        if self.failed:
            return
        for line in lines:
            tpl = self.template(line)
            if tpl is None or len(self.lines) >= MAX_LEARNED_STEPS:
                self.lines = []
                self.failed = True
                self.reason = (
                    f"a workflow learned in the bar can hold at most {MAX_LEARNED_STEPS} steps"
                    if tpl is not None
                    else "one of the steps cannot be replayed safely from a workflow"
                )
                return
            self.lines.append(tpl)

    def draft(self) -> str | None:
        """The `save workflow <name> [...]` line to show for review, or None
        when there is nothing replayable to save."""
        if self.failed or not self.lines or not any(not line.startswith("wait") for line in self.lines):
            return None
        return "save workflow " + self.name + " " + json.dumps(self.lines, ensure_ascii=False)


__all__ = ["WorkflowLesson", "learning_command", "WorkflowError"]
