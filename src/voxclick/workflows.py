"""Saved workflows: named, parameterized sequences of command lines.

A workflow lives in the brain's data dir (`workflows.json`), so the Windows
app, the macOS app, the CLI and the brain server all share the same list.
Commands in the chat / command box / CLI:

    save workflow <name>: <step 1>; <step 2>; ...     ({{arg}} is the placeholder)
    save workflow <name> ["<step 1>", "<step 2>"]     (JSON form)
    run workflow <name> [with <arg>]
    run workflow <name> with {"text": "...", "control": "..."}   (named inputs)
    learn workflow <name> | review workflow | cancel workflow     (workflow_learning.py)
    delete workflow <name>
    list workflows

Steps may carry named inputs such as {{text}} or {{control}}. One input is
filled by `with <value>`; several are filled by a JSON object keyed by name.
`click <control>` and `type "<text>" into <control>` name a control by its
visible name and are resolved against the turn's element table when the
workflow runs (brain/loop.py), never by remembered coordinates.

When a workflow runs, every expanded step is parsed as an ordinary command
line and goes through the same safety gate, approval preset and mode as a
line written by the model: nothing is bypassed. No model is called.

Examples:
    save workflow search: press cmd+l; type "{{arg}}"; press return
    run workflow search with best coffee near me
    save workflow find-text ["press cmd+f", "type \\"{{text}}\\"", "press return"]
    run workflow find-text with ferry tickets
"""

from __future__ import annotations

import json
import os
import re
import tempfile
import time
from pathlib import Path
from typing import Any

from .commands import Command, parse_line, quote

MAX_WORKFLOWS = 200
MAX_STEPS = 20
MAX_LEARNED_STEPS = 8  # learn workflow: the bar counts up to eight steps
MAX_NAME_CHARS = 40
MAX_BODY_CHARS = 2000
MAX_FIELD_CHARS = 5000  # one named input cap
MAX_CONTROL_CHARS = 96  # a control name a template may target
PLACEHOLDER = "{{arg}}"
_NAME_RE = re.compile(r"^[a-z0-9][a-z0-9 _-]*$")
_ELEMENT_STEP = re.compile(r"^(?:press|type|focus|point|click)\s+#\d{1,4}\b", re.I)
# Named inputs: {{text}}, {{text2}}, {{control}}... (template bind
# compile(): lowercase word, at most 32 characters).
_FIELD = re.compile(r"\{\{\s*([a-z][a-z0-9_]{0,31})\s*\}\}", re.I)
_FIELD_ONLY = re.compile(r"^\{\{\s*([a-z][a-z0-9_]{0,31})\s*\}\}$", re.I)
# `type "{{text}}"` / `type {{text}}`: the whole typed text is one input.
_TYPE_FIELD = re.compile(
    r'^type\s+(?:"\{\{\s*([a-z][a-z0-9_]{0,31})\s*\}\}"|\{\{\s*([a-z][a-z0-9_]{0,31})\s*\}\})$',
    re.I,
)
_NAMED_CLICK = re.compile(r"^click\s+(.+)$", re.I)
_NAMED_TYPE = re.compile(
    r"^type\s+(\"(?:[^\"\\]|\\.)*\"|'(?:[^'\\]|\\.)*'|\{\{[a-z][a-z0-9_]{0,31}\}\}|(?![{\"']).+?)"
    r"\s+into\s+(.+)$",
    re.I,
)
# Harness-layer workflow steps: wait for a named control to appear,
# or assert a control state before input. Handled by the workflow runner, not the
# low-level command parser.
_WAIT_STEP = re.compile(r"^wait\s+(\d{1,5})\s*(?:ms|milliseconds?)?$", re.I)
_WAIT_FOR_STEP = re.compile(r"^wait\s+for\s+(.+)$", re.I)
_STATES = "checked|unchecked|selected|unselected|expanded|collapsed"
_EXPECT_STEP = re.compile(r"^expect\s+(" + _STATES + r")\s+(.+)$", re.I)
_EXPECT_NAMED_STEP = re.compile(r"^expect\s+named\s+(.+)$", re.I)


def workflow_control(step: str) -> dict | None:
    """Parse a harness-layer workflow control step, or None for a normal command.

    Supported (upper harness layer):
      wait 500 | wait 2s
      wait for <name>
      expect checked|unchecked|selected|unselected|expanded|collapsed <name>
      expect named <name>
    """
    s = (step or "").strip()
    m = _WAIT_STEP.fullmatch(s)
    if m:
        return {"kind": "wait", "ms": int(m.group(1))}
    m = re.fullmatch(r"wait\s+(\d{1,2})\s*s(?:ec(?:onds?)?)?", s, re.I)
    if m:
        return {"kind": "wait", "ms": int(m.group(1)) * 1000}
    m = _WAIT_FOR_STEP.fullmatch(s)
    if m:
        tail = m.group(1).strip().strip('\"\'')
        # `wait for selected Page 1` is the same control-state syntax as
        # `expect selected Page 1`, only the deadline differs.
        sm = re.match(r"^(" + _STATES + r")\s+(.+)$", tail, re.I)
        if sm:
            return {"kind": "wait_for", "state": sm.group(1).lower(), "name": sm.group(2).strip().strip('\"\'')}
        return {"kind": "wait_for", "name": tail}
    m = _EXPECT_STEP.fullmatch(s)
    if m:
        return {"kind": "expect", "state": m.group(1).lower(), "name": m.group(2).strip().strip('\"\'')}
    m = _EXPECT_NAMED_STEP.fullmatch(s)
    if m:
        return {"kind": "expect_named", "name": m.group(1).strip().strip('\"\'')}
    return None


def fields_in(body: str) -> list[str]:
    """Named inputs in order of first use: {{text}}, {{control}}, {{arg}}..."""
    seen: list[str] = []
    for m in _FIELD.finditer(body or ""):
        name = m.group(1).lower()
        if name not in seen:
            seen.append(name)
    return seen


def _valid_control_name(name: str) -> bool:
    """A control's visible name, not an id, coordinate or another template."""
    s = name.strip()
    if not (1 <= len(s) <= MAX_CONTROL_CHARS) or not s.isprintable():
        return False
    return not ("{" in s or "}" in s or s[0].isdigit() or s[0] in "#-")


def named_step(step: str) -> dict | None:
    """Parse a control-by-name workflow step, or None for an ordinary line.

    Supported (workflow templates):
      click <control name> | click {{control}}
      type "<text>" into <control name> | type "{{text}}" into {{control}}

    The name is resolved to a unique control in the turn's element table when
    the workflow runs, so a saved workflow never stores coordinates or ids.
    """
    s = (step or "").strip()
    m = _NAMED_CLICK.fullmatch(s)
    if m:
        name = m.group(1).strip()
        if len(name) >= 2 and name[0] == name[-1] and name[0] in "\"'":
            name = name[1:-1].strip()
        if _FIELD_ONLY.fullmatch(name) or _valid_control_name(name):
            return {"kind": "click", "name": name}
        return None
    m = _NAMED_TYPE.fullmatch(s)
    if m:
        text, name = m.group(1).strip(), m.group(2).strip()
        if len(name) >= 2 and name[0] == name[-1] and name[0] in "\"'":
            name = name[1:-1].strip()
        if _FIELD_ONLY.fullmatch(name) or _valid_control_name(name):
            return {"kind": "type", "text": text, "name": name}
        return None
    return None


def _bind_fields(fields: list[str], arg: str) -> dict[str, str]:
    """Values for a template's named inputs, or WorkflowError.

    One input: `with <value>` (or a JSON object). Several inputs: a JSON
    object keyed by name, e.g. with {"text": "ferry tickets", "control": "Search"}.
    """
    raw = (arg or "").strip()
    if not fields:
        return {}
    if not raw:
        if len(fields) == 1:
            raise WorkflowError(
                f"this workflow needs an input: run workflow <name> with <value> (fills {{{{{fields[0]}}}}})"
            )
        raise WorkflowError(
            "this workflow needs inputs: " + ", ".join(fields)
            + ' — run it with {"' + '": "...", "'.join(fields) + '": "..."}'
        )
    if raw.startswith("{"):
        try:
            data = json.loads(raw)
        except ValueError as exc:
            if len(fields) == 1:
                data = None  # a plain value that happens to start with '{'
            else:
                raise WorkflowError(f"inputs must be a JSON object: {exc}") from exc
        if isinstance(data, dict):
            if not all(isinstance(k, str) and isinstance(v, str) for k, v in data.items()):
                raise WorkflowError('inputs must be a JSON object of text values, e.g. {"text": "..."}')
            values_by_key = {k.strip().lower(): v for k, v in data.items()}
            missing = [f for f in fields if f not in values_by_key]
            extra = [k for k in values_by_key if k not in fields]
            if missing or extra:
                raise WorkflowError(
                    "inputs must be exactly: " + ", ".join(fields)
                    + " (got: " + (", ".join(sorted(values_by_key)) or "none") + ")"
                )
            values = {f: values_by_key[f] for f in fields}
        elif len(fields) == 1:
            values = {fields[0]: raw}
        else:
            raise WorkflowError('inputs must be a JSON object of text values, e.g. {"text": "..."}')
    elif len(fields) == 1:
        values = {fields[0]: raw}
    else:
        raise WorkflowError(
            "this workflow needs inputs: " + ", ".join(fields)
            + ' — run it with {"' + '": "...", "'.join(fields) + '": "..."}'
        )
    for name, value in values.items():
        if not value.strip():
            raise WorkflowError(f"input {name!r} cannot be empty")
        if len(value) > MAX_FIELD_CHARS:
            raise WorkflowError(f"input {name!r} is longer than {MAX_FIELD_CHARS} characters")
        if "\n" in value or "\r" in value:
            raise WorkflowError(f"input {name!r} cannot contain a line break")
    return values


def _text_field(token: str) -> str | None:
    """The input name when `token` is exactly one placeholder, bare or as a
    whole quoted string (`{{text}}` or `"{{text}}"`), else None."""
    s = (token or "").strip()
    m = _FIELD_ONLY.fullmatch(s)
    if m:
        return m.group(1).lower()
    m = re.fullmatch(
        r'"(?:\{\{\s*([a-z][a-z0-9_]{0,31})\s*\}\})"|\'(?:\{\{\s*([a-z][a-z0-9_]{0,31})\s*\}\})\'',
        s,
        re.I,
    )
    if m:
        return (m.group(1) or m.group(2)).lower()
    return None


def _fill(step: str, values: dict[str, str]) -> str:
    """Fill one step's named inputs. A typed value is always quoted and a
    control value must be a plain visible name, so a value can never turn
    into a different command."""
    s = (step or "").strip()
    m = _TYPE_FIELD.fullmatch(s)
    if m:
        return "type " + quote(values[(m.group(1) or m.group(2)).lower()])
    m = _NAMED_TYPE.fullmatch(s)
    if m:
        text, target = m.group(1).strip(), m.group(2).strip()
        field = _text_field(text)
        if field is not None:
            text = quote(values[field])
        fm = _FIELD_ONLY.fullmatch(target)
        if fm:
            target = values[fm.group(1).lower()].strip()
            if not _valid_control_name(target):
                raise WorkflowError(
                    f"the value for {{{{{fm.group(1).lower()}}}}} must be the visible name of one control "
                    f"(1-{MAX_CONTROL_CHARS} characters)"
                )
        return f"type {text} into {target}"
    m = _NAMED_CLICK.fullmatch(s)
    if m:
        fm = _FIELD_ONLY.fullmatch(m.group(1).strip())
        if fm:
            name = values[fm.group(1).lower()].strip()
            if not _valid_control_name(name):
                raise WorkflowError(
                    f"the value for {{{{{fm.group(1).lower()}}}}} must be the visible name of one control "
                    f"(1-{MAX_CONTROL_CHARS} characters)"
                )
            return f"click {name}"
    return s


def _body_steps(body: str) -> list[str]:
    """Steps of a workflow body: a JSON list or the
    original `;`/newline separated text."""
    s = (body or "").strip()
    if s.startswith("["):
        try:
            raw = json.loads(s)
        except ValueError as exc:
            raise WorkflowError(f"check the workflow JSON: {exc}") from exc
        if not isinstance(raw, list) or not raw or not all(isinstance(x, str) and x.strip() for x in raw):
            raise WorkflowError('a workflow JSON list holds 1+ text steps, e.g. ["press cmd+f", "type {{text}}"]')
        if len(raw) > MAX_STEPS:
            raise WorkflowError(f"a workflow can have at most {MAX_STEPS} steps (got {len(raw)})")
        steps = []
        for x in raw:
            step = x.strip()
            if ";" in step or "\n" in step or "\r" in step:
                raise WorkflowError("a step saved as JSON cannot contain ';' or a line break")
            steps.append(step)
        return steps
    return split_steps(s)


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
    s = (step or "").strip()
    if workflow_control(s):
        return  # harness-layer control step (wait / wait for / expect)
    if _ELEMENT_STEP.match(s):
        return  # `press #2`: valid once the turn's element table exists
    if _TYPE_FIELD.fullmatch(s):
        return  # `type "{{text}}"`: a named input, quoted when the workflow runs
    if named_step(s) is not None:
        return  # `click <control>` / `type "<text>" into <control>`
    if "{{" in s or "}}" in s:
        # A placeholder must be a whole input, never mixed
        # into a line, so a runtime value can only fill its own field.
        raise WorkflowError("use a separate input such as type {{query}}")
    parsed = parse_line(s)
    if isinstance(parsed, Command):
        return
    reason = getattr(parsed, "reason", "") or "not a command line"
    raise WorkflowError(f"step {step!r} is not a valid command ({reason})")


def validate_body(body: str) -> list[str]:
    steps = _body_steps(body)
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
    """Fill a workflow's named inputs and split it into command lines.

    One input takes `arg` as its value; several take a JSON object keyed by
    name. The legacy {{arg}} placeholder is simply an input named "arg".
    Raises WorkflowError when a needed input is missing or malformed.
    """
    steps_in = _body_steps(body)
    if not steps_in:
        raise WorkflowError("this workflow has no steps")
    values = _bind_fields(fields_in(body), arg)
    steps: list[str] = []
    for step in steps_in:
        filled = _fill(step, values)
        if "\n" in filled or "\r" in filled:
            raise WorkflowError("a workflow step cannot contain a line break")
        validate_step(filled)
        steps.append(filled)
    return steps


class WorkflowStore:
    """JSON file in the brain's data dir: {"name": "step 1; step 2"}."""

    def __init__(self, data_dir: str | os.PathLike | None = None):
        from .identity import data_dir as default_data_dir

        base = Path(data_dir) if data_dir else default_data_dir()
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
                # Flush before the rename: after a power cut a file that was
                # never flushed can keep its final name and contain zeros
                # Atomic file save. Some network drives refuse
                # the flush; saving there works as it did without it.
                try:
                    fh.flush()
                    os.fsync(fh.fileno())
                except OSError:
                    pass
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
        steps = validate_body(body)
        data = self.load()
        if key not in data and len(data) >= MAX_WORKFLOWS:
            raise WorkflowError(f"at most {MAX_WORKFLOWS} workflows can be saved")
        # Stored in one canonical form, whether saved as text, a JSON list or
        # learned: `step; step`. A JSON list's step boundaries are already
        # proved free of ';' by _body_steps.
        data[key] = "; ".join(steps)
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
    # JSON list form: save workflow find-text ["press cmd+f", "type \"{{text}}\""]
    # Checked before the colon form: a step may itself contain a colon.
    m = re.fullmatch(r"save\s+workflow\s+([^:\[\]]{1,60}?)\s+(\[.*\])\s*", s, re.I | re.S)
    if m:
        return ("save", m.group(1).strip().lower(), m.group(2).strip())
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


MAX_CACHE_ENTRIES = 200


class WorkflowCache:
    """Fast replay cache mapping normalized task descriptions to verified steps.

    Stored as JSON in the brain's data dir (`workflow_cache.json`). Each entry
    holds validated command/control lines that completed a task successfully.
    """

    def __init__(self, data_dir: str | os.PathLike | None = None):
        from .identity import data_dir as default_data_dir

        base = Path(data_dir) if data_dir else default_data_dir()
        self.path = Path(base) / "workflow_cache.json"

    @staticmethod
    def _normalize_key(task: str) -> str:
        return " ".join(str(task or "").split()).casefold()

    def _load(self) -> dict[str, dict[str, Any]]:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (FileNotFoundError, OSError, ValueError):
            return {}
        if not isinstance(raw, dict):
            return {}
        out: dict[str, dict[str, Any]] = {}
        for k, v in raw.items():
            if isinstance(k, str) and isinstance(v, dict) and isinstance(v.get("steps"), list):
                out[k] = v
        return out

    def _write(self, data: dict[str, dict[str, Any]]) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".wfcache-", suffix=".tmp", dir=str(self.path.parent))
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(data, fh, ensure_ascii=False, indent=1)
                try:
                    fh.flush()
                    os.fsync(fh.fileno())
                except OSError:
                    pass
            os.replace(tmp, self.path)
        except BaseException:
            try:
                os.unlink(tmp)
            except OSError:
                pass
            raise

    def lookup_cached_steps(self, task: str, *, max_age_s: float | None = None) -> list[str] | None:
        """Return cached verified steps for `task`, or None on miss/expiry."""
        key = self._normalize_key(task)
        if not key:
            return None
        entry = self._load().get(key)
        if not entry:
            return None
        if max_age_s is not None:
            verified_at = entry.get("verified_at")
            if not isinstance(verified_at, (int, float)) or (time.time() - verified_at) > max_age_s:
                return None
        steps = [str(s) for s in entry.get("steps", []) if isinstance(s, str) and s.strip()]
        return steps or None

    def record_verified_steps(
        self,
        task: str,
        steps: list[str],
        *,
        app: str = "",
        verified_p: float | None = None,
    ) -> bool:
        """Validate and persist verified steps for `task`."""
        key = self._normalize_key(task)
        clean_steps = [str(s).strip() for s in (steps or []) if isinstance(s, str) and s.strip()]
        if not key or not clean_steps or len(clean_steps) > MAX_STEPS:
            return False
        for step in clean_steps:
            validate_step(step)
        data = self._load()
        if key not in data and len(data) >= MAX_CACHE_ENTRIES:
            oldest_key = min(
                data,
                key=lambda k: float(data[k].get("verified_at", 0.0))
                if isinstance(data[k].get("verified_at"), (int, float))
                else 0.0,
            )
            del data[oldest_key]
        data[key] = {
            "task": " ".join(str(task or "").split()),
            "steps": clean_steps,
            "app": str(app or "").strip(),
            "verified_p": float(verified_p) if verified_p is not None else None,
            "verified_at": time.time(),
        }
        self._write(data)
        return True

    def invalidate(self, task: str) -> bool:
        """Remove cached steps for `task` if present."""
        key = self._normalize_key(task)
        if not key:
            return False
        data = self._load()
        if key not in data:
            return False
        del data[key]
        self._write(data)
        return True

    def clear(self) -> int:
        """Clear all cached entries and return how many were removed."""
        data = self._load()
        count = len(data)
        if count:
            self._write({})
        return count

    def list_entries(self) -> list[dict[str, Any]]:
        """Return cached entries sorted newest-first."""
        return sorted(
            self._load().values(),
            key=lambda e: float(e.get("verified_at", 0.0))
            if isinstance(e.get("verified_at"), (int, float))
            else 0.0,
            reverse=True,
        )
