"""Saved workflows: named, parameterized sequences of command lines.

A workflow lives in the brain's data dir (`workflows.json`), so the Windows
app, the macOS app, the CLI and the brain server all share the same list.
Commands in the chat / command box / CLI:

    save workflow <name>: <step 1>; <step 2>; ...     ({{arg}} is the placeholder)
    run workflow <name> [with <arg>]
    delete workflow <name>
    list workflows

When a workflow runs, every expanded step is parsed as an ordinary command
line and goes through the same safety gate, approval preset and mode as a
line written by the model: nothing is bypassed. No model is called.

Examples:
    save workflow search: press cmd+l; type "{{arg}}"; press return
    run workflow search with best coffee near me
"""

from __future__ import annotations

import json
import os
import re
import tempfile
from pathlib import Path

from .commands import Command, parse_line

MAX_WORKFLOWS = 200
MAX_STEPS = 20
MAX_NAME_CHARS = 40
MAX_BODY_CHARS = 2000
PLACEHOLDER = "{{arg}}"
_NAME_RE = re.compile(r"^[a-z0-9][a-z0-9 _-]*$")
_ELEMENT_STEP = re.compile(r"^(?:press|type|focus|point|click)\s+#\d{1,4}\b", re.I)


class WorkflowError(ValueError):
    """A workflow could not be saved, found or expanded; the message is for the user."""


def normalize_name(name: str) -> str:
    n = re.sub(r"\s+", " ", (name or "").strip().lower())
    if not n:
        raise WorkflowError("a workflow needs a name")
    if len(n) > MAX_NAME_CHARS or not _NAME_RE.match(n):
        raise WorkflowError(
            f"workflow name {name!r} must be {MAX_NAME_CHARS} characters or fewer: letters, digits, spaces, - or _"
        )
    return n


def split_steps(body: str) -> list[str]:
    """Steps separated by ';' or a newline; blank ones dropped, whitespace trimmed."""
    steps = []
    for part in re.split(r"[;\n]", body or ""):
        step = part.strip()
        if step:
            steps.append(step)
    return steps


def validate_step(step: str) -> None:
    if _ELEMENT_STEP.match(step):
        return  # `press #2`: valid once the turn's element table exists
    parsed = parse_line(step)
    if isinstance(parsed, Command):
        return
    reason = getattr(parsed, "reason", "") or "not a command line"
    raise WorkflowError(f"step {step!r} is not a valid command ({reason})")


def validate_body(body: str) -> list[str]:
    steps = split_steps(body)
    if not steps:
        raise WorkflowError("a workflow needs at least one step")
    if len(steps) > MAX_STEPS:
        raise WorkflowError(f"a workflow can have at most {MAX_STEPS} steps (got {len(steps)})")
    if len(body) > MAX_BODY_CHARS:
        raise WorkflowError(f"a workflow body can be at most {MAX_BODY_CHARS} characters")
    for step in steps:
        validate_step(step)
    return steps


def expand_body(body: str, arg: str = "") -> list[str]:
    """Replace {{arg}} and split into command lines. Raises when the
    placeholder is used and no argument was given."""
    if PLACEHOLDER in body.lower() and not arg:
        raise WorkflowError("this workflow needs an argument: run workflow <name> with <value>")
    filled = re.sub(re.escape(PLACEHOLDER), lambda _m: arg, body, flags=re.I)
    steps = split_steps(filled)
    if not steps:
        raise WorkflowError("this workflow has no steps")
    for step in steps:
        if "\n" in step or "\r" in step:
            raise WorkflowError("a workflow step cannot contain a line break")
        validate_step(step)
    return steps


class WorkflowStore:
    """JSON file in the brain's data dir: {"name": "step 1; step 2"}."""

    def __init__(self, data_dir: str | os.PathLike | None = None):
        base = Path(data_dir) if data_dir else Path.home() / ".freefall"
        self.path = Path(base) / "workflows.json"

    def load(self) -> dict[str, str]:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except FileNotFoundError:
            return {}
        except (OSError, ValueError):
            return {}
        if not isinstance(raw, dict):
            return {}
        return {
            str(k).lower(): str(v)
            for k, v in raw.items()
            if isinstance(k, str) and isinstance(v, str) and k.strip() and v.strip()
        }

    def _write(self, data: dict[str, str]) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".workflows-", suffix=".tmp", dir=str(self.path.parent))
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(dict(sorted(data.items())), fh, indent=1)
            os.replace(tmp, self.path)
        except BaseException:
            try:
                os.unlink(tmp)
            except OSError:
                pass
            raise

    def list(self) -> list[tuple[str, str]]:
        return sorted(self.load().items())

    def get(self, name: str) -> str | None:
        return self.load().get(normalize_name(name))

    def save(self, name: str, body: str) -> str:
        key = normalize_name(name)
        validate_body(body)
        data = self.load()
        if key not in data and len(data) >= MAX_WORKFLOWS:
            raise WorkflowError(f"at most {MAX_WORKFLOWS} workflows can be saved")
        data[key] = body.strip()
        self._write(data)
        return key

    def delete(self, name: str) -> bool:
        key = normalize_name(name)
        data = self.load()
        if key not in data:
            return False
        del data[key]
        self._write(data)
        return True

    def expand(self, name: str, arg: str = "") -> list[str]:
        key = normalize_name(name)
        body = self.load().get(key)
        if body is None:
            raise WorkflowError(f'no workflow named "{key}" (list workflows to see saved ones)')
        return expand_body(body, arg.strip())


def parse_command(text: str) -> tuple[str, str, str] | None:
    """Recognise a workflow command in user text.

    Returns (action, name, value):
      ("save", name, body) | ("run", name, arg) | ("delete", name, "") | ("list", "", "")
    or None when the text is an ordinary request for the model.
    """
    if not isinstance(text, str):
        return None
    s = text.strip()
    if not s or "\n" in s:
        return None
    m = re.fullmatch(r"save\s+workflow\s+([^:]{1,60}?)\s*:\s*(.+)", s, re.I | re.S)
    if m:
        return ("save", m.group(1).strip().lower(), m.group(2).strip())
    m = re.fullmatch(r"delete\s+workflow\s+(.+)", s, re.I)
    if m:
        return ("delete", m.group(1).strip().lower(), "")
    m = re.fullmatch(r"run\s+workflow\s+(.+?)(?:\s+with\s+(.+))?", s, re.I | re.S)
    if m:
        return ("run", m.group(1).strip().lower(), (m.group(2) or "").strip())
    if re.fullmatch(r"(?:list|show)\s+workflows|workflows", s, re.I):
        return ("list", "", "")
    return None
