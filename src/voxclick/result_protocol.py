"""Structured agent output: result cards, checkpoints and WAIT_FOR resumes.

An agent's final message may carry machine-readable blocks next to the prose
report:

    The Flexispot E7 at $499 is the pick.
    <ANSWER>{"outcome": "...", "numbers": [...], "list": [...], ...}</ANSWER>
    <ARTIFACTS>
    - C:\\path\\to\\file.pdf
    </ARTIFACTS>
    <NEXT_ACTIONS>
    - Compare it with the E7 Pro
    </NEXT_ACTIONS>
    <LEARNED>
    - Inbox: receipts live in the "Bills" label
    </LEARNED>
    <WAIT_FOR>{"step": "Sign the lease", "page": "https://...", "done_when_url_contains": "/signing/complete"}</WAIT_FOR>

This module parses those blocks, normalises the result card, and records the
outcome in a :class:`~voxclick.job_workspace.JobWorkspace` (events, steps,
report, memory and pending wait state). Pure functions, no model calls.
"""

from __future__ import annotations

import json
import re
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

BLOCK_NAMES = ("ANSWER", "ARTIFACTS", "NEXT_ACTIONS", "LEARNED", "WAIT_FOR")
_BLOCK_RE = re.compile(r"<(" + "|".join(BLOCK_NAMES) + r")>\s*(.*?)\s*</\1>", re.DOTALL)
_LIST_ITEM_RE = re.compile(r"^\s*(?:[-*•]|\d+[.)])\s*(.+?)\s*$")

CARD_KEYS = frozenset({"outcome", "numbers", "list", "done", "draft", "ask", "note", "next", "quiet"})
NUMBER_KEYS = frozenset({"value", "label", "was", "better", "of"})
LIST_KEYS = frozenset({"text", "detail", "ranked"})
DONE_KEYS = frozenset({"did", "what", "link"})
ASK_KEYS = frozenset({"answer", "detail", "file"})


def _utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


def _parse_list(raw: str | list[str]) -> list[str]:
    if isinstance(raw, list):
        return [str(item).strip() for item in raw if str(item).strip()]
    items: list[str] = []
    for line in str(raw or "").splitlines():
        if not line.strip():
            continue
        m = _LIST_ITEM_RE.match(line)
        value = (m.group(1) if m else line).strip()
        if value:
            items.append(value)
    return items


def _dict_or_none(raw: Any) -> dict[str, Any] | None:
    if isinstance(raw, dict):
        return raw
    if isinstance(raw, str) and raw.strip():
        try:
            value = json.loads(raw)
        except ValueError:
            return None
        return value if isinstance(value, dict) else None
    return None


def parse_output(text: str) -> "ParsedOutput":
    """Split an agent message into its prose report and structured blocks."""
    raw = str(text or "")
    warnings: list[str] = []
    found: dict[str, str] = {}

    def _capture(match: re.Match[str]) -> str:
        name = match.group(1)
        body = match.group(2)
        if name in found:
            warnings.append(f"duplicate <{name}> block; kept the first")
            return ""
        found[name] = body
        return ""

    report = _BLOCK_RE.sub(_capture, raw).strip()
    # Collapse the blank lines left behind by removed blocks.
    report = re.sub(r"\n{3,}", "\n\n", report).strip()

    answer: dict[str, Any] | None = None
    if "ANSWER" in found:
        answer = _dict_or_none(found["ANSWER"])
        if answer is None:
            warnings.append("<ANSWER> was not a JSON object")
        else:
            unknown = set(answer) - CARD_KEYS
            if unknown:
                warnings.append(f"<ANSWER> has unknown keys: {', '.join(sorted(unknown))}")

    artifacts = _parse_list(found.get("ARTIFACTS", ""))
    next_actions = _parse_list(found.get("NEXT_ACTIONS", ""))
    learned = _parse_list(found.get("LEARNED", ""))

    wait_for: dict[str, Any] | None = None
    if "WAIT_FOR" in found:
        wait_for = _dict_or_none(found["WAIT_FOR"])
        if wait_for is None:
            warnings.append("<WAIT_FOR> was not a JSON object")
        elif not str(wait_for.get("step") or "").strip():
            warnings.append("<WAIT_FOR> needs a \"step\"")

    return ParsedOutput(
        report=report,
        answer=answer,
        artifacts=artifacts,
        next_actions=next_actions,
        learned=learned,
        wait_for=wait_for,
        warnings=warnings,
        raw=raw,
    )


@dataclass
class ParsedOutput:
    report: str = ""
    answer: dict[str, Any] | None = None
    artifacts: list[str] = field(default_factory=list)
    next_actions: list[str] = field(default_factory=list)
    learned: list[str] = field(default_factory=list)
    wait_for: dict[str, Any] | None = None
    warnings: list[str] = field(default_factory=list)
    raw: str = ""

    @property
    def has_blocks(self) -> bool:
        return self.answer is not None or bool(self.artifacts or self.next_actions or self.learned or self.wait_for)

    def to_dict(self) -> dict[str, Any]:
        return {
            "report": self.report,
            "answer": self.answer,
            "artifacts": list(self.artifacts),
            "next_actions": list(self.next_actions),
            "learned": list(self.learned),
            "wait_for": self.wait_for,
            "warnings": list(self.warnings),
        }

    def result_card(self, *, title: str = "") -> dict[str, Any]:
        """Normalised card for the UI. Only known keys are kept."""
        src = self.answer or {}
        card: dict[str, Any] = {
            "outcome": str(src.get("outcome") or "").strip(),
            "numbers": [n for n in _as_list(src.get("numbers")) if isinstance(n, dict) and "value" in n],
            "list": [row for row in _as_list(src.get("list")) if isinstance(row, dict) and "text" in row],
            "done": [row for row in _as_list(src.get("done")) if isinstance(row, dict) and row.get("what")],
            "note": str(src.get("note") or "").strip(),
            "next": src.get("next") if isinstance(src.get("next"), dict) else None,
            "quiet": bool(src.get("quiet", False)),
            "artifacts": list(self.artifacts),
            "next_actions": list(self.next_actions),
        }
        draft = src.get("draft")
        if isinstance(draft, dict) and draft.get("text"):
            card["draft"] = {"text": str(draft.get("text")), "to": str(draft.get("to") or "")}
        ask = [a for a in _as_list(src.get("ask")) if isinstance(a, dict)]
        if ask:
            card["ask"] = ask
        if self.wait_for:
            card["wait_for"] = self.wait_for
            card["waiting"] = True
        if not card["outcome"]:
            if self.wait_for and self.wait_for.get("step"):
                card["outcome"] = f"Waiting for you: {self.wait_for['step']}"
            else:
                first = next((ln.strip() for ln in self.report.splitlines() if ln.strip()), "")
                card["outcome"] = first[:200]
        if title:
            card["title"] = title
        return {k: v for k, v in card.items() if v not in (None, "", [], False) or k in ("outcome",)}


def _as_list(value: Any) -> list[Any]:
    return value if isinstance(value, list) else []


# ------------------------------------------------------------------ workspace recording
def record_plan(workspace, steps: list[str], *, status: str = "in_progress") -> list[dict[str, Any]]:
    """Record the agent's user-visible plan as `steps.jsonl` entries."""
    records: list[dict[str, Any]] = []
    for i, step in enumerate(steps, 1):
        text = str(step).strip()
        if not text:
            continue
        records.append(workspace.log_step(i, text, status=status if i == 1 else "pending", plan=True))
    return records


def record_checkpoint(workspace, step: int, note: str, *, status: str = "in_progress", **data: Any) -> dict[str, Any]:
    """Record one checkpoint of an in-flight step."""
    return workspace.log_step(step, note, status=status, **data)


def _append_memory(workspace, lines: list[str]) -> None:
    if not lines:
        return
    try:
        workspace.append_memory("\n".join(f"- {line}" for line in lines))
    except Exception:
        # Memory is best-effort and must never break recording a result.
        pass


def _append_report(workspace, parsed: ParsedOutput, *, label: str) -> None:
    path = workspace.report_path
    existing = ""
    try:
        if path.is_file():
            existing = path.read_text(encoding="utf-8")
    except OSError:
        existing = ""
    if not existing.strip():
        existing = f"# {workspace.objective or workspace.root.name}\n\n"
    parts = [existing.rstrip(), "", f"## {label}", ""]
    if parsed.report:
        parts.append(parsed.report)
    if parsed.answer:
        parts.append("\n**Result:** " + str(parsed.answer.get("outcome") or "").strip())
    if parsed.artifacts:
        parts.append("\n**Artifacts:**\n" + "\n".join(f"- {a}" for a in parsed.artifacts))
    if parsed.wait_for:
        parts.append("\n**Waiting for:** " + str(parsed.wait_for.get("step") or ""))
    parts.append("")
    workspace.write_report("\n".join(parts))


def record_output(workspace, text: str, *, label: str | None = None, finalize: bool = True) -> ParsedOutput:
    """Parse an agent message and persist it into the job workspace.

    Writes events.jsonl, appends to report.md, learns into .clicky/memory.md,
    and stores a pending WAIT_FOR. Finalises the job as completed when there is
    no WAIT_FOR (and `finalize` is true).
    """
    parsed = parse_output(text)
    when = label or datetime.now(timezone.utc).strftime("%Y-%m-%d %H:%M UTC")
    workspace.log_event(
        "agent_output",
        parsed.report[:200],
        answer=parsed.answer,
        artifacts=parsed.artifacts,
        next_actions=parsed.next_actions,
        learned=parsed.learned,
        wait_for=parsed.wait_for,
        warnings=parsed.warnings,
    )
    _append_report(workspace, parsed, label=when)
    _append_memory(workspace, parsed.learned)

    if parsed.wait_for:
        _write_waiting(workspace, parsed.wait_for)
        workspace.update_status("waiting")
    elif finalize:
        workspace.finalize("completed", parsed.answer.get("outcome", "") if parsed.answer else "")
    return parsed


def _waiting_path(workspace) -> Path:
    return workspace.root / "waiting.json"


def _write_waiting(workspace, wait_for: dict[str, Any]) -> None:
    from .job_workspace import _atomic_write_text

    payload = {"since": _utc_now(), **wait_for}
    _atomic_write_text(_waiting_path(workspace), json.dumps(payload, ensure_ascii=False, indent=2))


def record_wait(workspace, wait_for: dict[str, Any]) -> dict[str, Any]:
    """Persist a WAIT_FOR requested by a tool (e.g. ``wait_for_user``)."""
    if not isinstance(wait_for, dict):
        raise ValueError("wait_for must be an object")
    cleaned = dict(wait_for)
    if not str(cleaned.get("step") or "").strip():
        fallback = str(cleaned.get("reason") or cleaned.get("page") or cleaned.get("url") or "").strip()
        cleaned["step"] = fallback or "Waiting for user"
    _write_waiting(workspace, cleaned)
    workspace.update_status("waiting")
    workspace.log_event("waiting", str(cleaned.get("step") or ""), wait_for=cleaned)
    return cleaned


def clear_waiting(workspace) -> bool:
    """Remove a pending WAIT_FOR (used when the user manually resumes)."""
    path = _waiting_path(workspace)
    if not path.is_file():
        return False
    try:
        path.unlink()
    except OSError:
        return False
    return True


def waiting(workspace) -> dict[str, Any] | None:
    """Return the pending WAIT_FOR for this workspace, or None."""
    path = _waiting_path(workspace)
    if not path.is_file():
        return None
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    return data if isinstance(data, dict) else None


def resume_check(workspace, url: str = "", *, page: str = "") -> bool:
    """Resolve a pending WAIT_FOR when the user reaches the expected URL.

    Returns True when the wait matched (and is now cleared), False otherwise.
    A WAIT_FOR without `done_when_url_contains` can be resolved by passing the
    matching `page` (or by calling this with the same `page` it stored).
    """
    pending = waiting(workspace)
    if pending is None:
        return False
    needle = str(pending.get("done_when_url_contains") or "").strip()
    target = str(url or page or "").strip()
    matched = False
    if needle:
        matched = needle in target
    elif target and pending.get("page"):
        matched = target == str(pending.get("page"))
    if not matched:
        return False
    try:
        _waiting_path(workspace).unlink()
    except OSError:
        pass
    workspace.log_event("resumed", f"WAIT_FOR resolved: {pending.get('step', '')}", url=target)
    workspace.update_status("active")
    return True

