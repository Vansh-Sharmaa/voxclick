"""Restart recovery for long-running plans (P1-6).

A JSONL journal records the lifecycle of every plan step. After a crash the
journal says which steps finished, which safe steps may be replayed once, and
which side-effecting steps were left in flight and must never be replayed.
"""

from __future__ import annotations

import json
import os
import time
import uuid
from dataclasses import dataclass
from pathlib import Path
from typing import Any

JOURNAL_NAME = "recovery.jsonl"

# Read-only or local-only effects: repeating them is safe. Everything else
# (input, launches, writes, payments) is side-effecting and never replayed.
SAFE_ACTIONS = frozenset({"inspect", "query", "read", "say", "note", "focus"})
STARTED = "start"
RESUMED = "resume"
DONE = "done"
FAILED = "fail"
SKIPPED = "skip"
ABANDONED = "abandoned"
OUTCOME_STATUSES = frozenset({DONE, FAILED, SKIPPED, ABANDONED})
# What the planner reads back about recent work: the last few finished steps
# from the half hour before the current turn.
RECENT_WINDOW_S = 30 * 60
RECENT_LIMIT = 8


def _ago(seconds: float) -> str:
    s = max(0, int(seconds))
    return f"{s}s ago" if s < 60 else f"{round(s / 60)} min ago"


@dataclass(frozen=True)
class RunRecord:
    run_id: str
    step_id: str
    action: str
    line: str
    status: str
    safe: bool
    at: float
    error: str = ""
    session: str = ""

    def as_dict(self) -> dict[str, Any]:
        return {
            "run_id": self.run_id,
            "step_id": self.step_id,
            "action": self.action,
            "line": self.line,
            "status": self.status,
            "safe": self.safe,
            "at": self.at,
            "error": self.error,
            "session": self.session,
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> RunRecord:
        return cls(
            run_id=str(data.get("run_id") or ""),
            step_id=str(data.get("step_id") or ""),
            action=str(data.get("action") or ""),
            line=str(data.get("line") or ""),
            status=str(data.get("status") or ""),
            safe=bool(data.get("safe")),
            at=float(data.get("at") or 0.0),
            error=str(data.get("error") or ""),
            session=str(data.get("session") or ""),
        )


@dataclass
class RecoveryReport:
    run_id: str
    resume: list[RunRecord]
    abandoned: list[RunRecord]
    completed: list[RunRecord]

    @property
    def needs_attention(self) -> bool:
        return bool(self.resume or self.abandoned)

    @property
    def lines(self) -> list[str]:
        """Ordinary command lines for the safe steps that may be replayed."""
        return [r.line for r in self.resume if r.line]

    def summary(self) -> str:
        if not self.needs_attention:
            return f"run {self.run_id}: {len(self.completed)} step(s) finished"
        parts = []
        if self.resume:
            parts.append(f"{len(self.resume)} safe step(s) can resume")
        if self.abandoned:
            parts.append(f"{len(self.abandoned)} side-effecting step(s) were left in flight and will not replay")
        return f"run {self.run_id}: " + "; ".join(parts)


class RunJournal:
    def __init__(self, path: str | Path | None = None) -> None:
        from ..identity import data_dir

        self.path = Path(path) if path else data_dir() / JOURNAL_NAME
        self.path.parent.mkdir(parents=True, exist_ok=True)
        try:
            os.chmod(self.path.parent, 0o700)
        except OSError:
            pass

    def new_run(self, session: str = "") -> str:
        return uuid.uuid4().hex[:12] + (("-" + session) if session else "")

    def _append(self, record: RunRecord) -> None:
        line = json.dumps(record.as_dict(), ensure_ascii=False)
        with self.path.open("a", encoding="utf-8") as fh:
            fh.write(line + "\n")
        try:
            os.chmod(self.path, 0o600)
        except OSError:
            pass

    def start(self, run_id: str, step_id: str, action: str, line: str, session: str = "") -> None:
        self._append(RunRecord(
            run_id=run_id, step_id=step_id, action=action, line=line,
            status=STARTED, safe=action in SAFE_ACTIONS, at=time.time(), session=session,
        ))

    def mark_resumed(self, run_id: str, step_id: str, action: str, line: str, session: str = "") -> None:
        self._append(RunRecord(
            run_id=run_id, step_id=step_id, action=action, line=line,
            status=RESUMED, safe=action in SAFE_ACTIONS, at=time.time(), session=session,
        ))

    def finish(self, run_id: str, step_id: str, status: str, error: str = "", *, action: str = "", line: str = "", session: str = "") -> None:
        if status not in (DONE, FAILED, SKIPPED, ABANDONED):
            raise ValueError(f"unknown status {status!r}")
        self._append(RunRecord(
            run_id=run_id, step_id=step_id, action=action, line=line, status=status,
            safe=action in SAFE_ACTIONS, at=time.time(), error=error, session=session,
        ))

    def records(self, run_id: str | None = None) -> list[RunRecord]:
        out: list[RunRecord] = []
        try:
            raw = self.path.read_text(encoding="utf-8")
        except OSError:
            return out
        for line in raw.splitlines():
            if not line.strip():
                continue
            try:
                record = RunRecord.from_dict(json.loads(line))
            except (ValueError, TypeError, KeyError):
                continue
            if run_id is None or record.run_id == run_id:
                out.append(record)
        return out

    def recent_outcomes(
        self, limit: int = RECENT_LIMIT, window_s: float = RECENT_WINDOW_S, now: float | None = None
    ) -> list[RunRecord]:
        """The last `limit` finished steps within `window_s`, newest last.
        One record per step (its latest status), duplicate outcomes collapsed."""
        now = time.time() if now is None else now
        latest: dict[tuple[str, str], RunRecord] = {}
        for record in self.records():
            if record.status not in OUTCOME_STATUSES or record.at < now - window_s or record.at > now:
                continue
            key = (record.run_id, record.step_id)
            previous = latest.get(key)
            if previous is None or record.at >= previous.at:
                latest[key] = record
        ordered = sorted(latest.values(), key=lambda r: r.at)
        seen: set[tuple[str, str]] = set()
        deduped: list[RunRecord] = []
        for record in reversed(ordered):
            signature = (record.status, record.line or record.action)
            if signature in seen:
                continue
            seen.add(signature)
            deduped.append(record)
        return list(reversed(deduped))[-limit:]

    def recent_lines(
        self, limit: int = RECENT_LIMIT, window_s: float = RECENT_WINDOW_S, now: float | None = None
    ) -> list[str]:
        """One prompt-ready line per recent outcome, e.g. `done: open "Brave" (3 min ago)`."""
        now = time.time() if now is None else now
        out: list[str] = []
        for record in self.recent_outcomes(limit=limit, window_s=window_s, now=now):
            what = " ".join((record.line or record.action).split())
            detail = f" ({record.error})" if record.error else ""
            out.append(f"{record.status}: {what}{detail} [{_ago(now - record.at)}]")
        return out

    def run_ids(self) -> list[str]:
        seen: list[str] = []
        for record in self.records():
            if record.run_id not in seen:
                seen.append(record.run_id)
        return seen

    def pending_reports(self) -> list[RecoveryReport]:
        """Reports for every run that still needs attention, oldest first."""
        out: list[RecoveryReport] = []
        for run_id in self.run_ids():
            report = self.recover(run_id)
            if report.needs_attention:
                out.append(report)
        return out

    def claim_recovery(self) -> list[RecoveryReport]:
        """Claim unfinished work once: safe steps become RESUMED, side effects
        become ABANDONED. Called before anything replays, so a crash during
        the replay never lets the same step run twice."""
        claimed: list[RecoveryReport] = []
        for report in self.pending_reports():
            for record in report.resume:
                self.mark_resumed(report.run_id, record.step_id, record.action, record.line, record.session)
            for record in report.abandoned:
                self._append(RunRecord(
                    run_id=report.run_id, step_id=record.step_id, action=record.action,
                    line=record.line, status=ABANDONED, safe=record.safe, at=time.time(),
                    error="not replayed after restart", session=record.session,
                ))
            claimed.append(report)
        return claimed

    def recover(self, run_id: str) -> RecoveryReport:
        """Latest status per step decides what may be replayed."""
        latest: dict[str, RunRecord] = {}
        for record in self.records(run_id):
            previous = latest.get(record.step_id)
            if previous is None or record.at >= previous.at:
                latest[record.step_id] = record
        resume: list[RunRecord] = []
        abandoned: list[RunRecord] = []
        completed: list[RunRecord] = []
        for record in latest.values():
            if record.status in (STARTED, RESUMED):
                if record.safe and record.status == STARTED:
                    resume.append(record)
                else:
                    abandoned.append(record)
            elif record.status == DONE:
                completed.append(record)
        resume.sort(key=lambda r: r.at)
        abandoned.sort(key=lambda r: r.at)
        return RecoveryReport(run_id, resume, abandoned, completed)
