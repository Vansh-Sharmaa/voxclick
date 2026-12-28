"""One read-only snapshot of the assistant's day: what is scheduled, what was
promised, what a restart left unfinished, and how the last few turns went.

Only reads the stores the brain already keeps (schedules, memory commitments,
the run journal, `turns.jsonl`); nothing here claims, recurs or writes. The
GUI's Today panel, `voxclick today` and Session.call("today") all print this
one shape, so they can never disagree about what is due.
"""

from __future__ import annotations

import time
from pathlib import Path
from typing import Any

from .memory import MemoryStore
from .schedules import ScheduleStore, format_when
from .tasks.recovery import RunJournal
from .turns import TurnLog

DUE_LIMIT = 10
COMMITMENT_LIMIT = 10
RECENT_LIMIT = 5
# A turn's start and end share a task id; five finished turns is at most ten
# rows, but error turns can add extra records, so scan with headroom.
RECENT_SCAN = 40


def snapshot(cfg, now: float | None = None) -> dict[str, Any]:
    """The day as data: due items, open commitments, unfinished runs, recent turns."""
    now = time.time() if now is None else now
    data = Path(cfg.data_dir)

    due = []
    for reminder in ScheduleStore(data / "schedules.json").list():
        row = reminder.as_dict()
        row["when"] = format_when(reminder.due_at, now)
        row.pop("instruction", None)
        due.append(row)

    memory = MemoryStore(data / "memory.db")
    try:
        commitments = memory.list_commitments(status="open", limit=COMMITMENT_LIMIT)
    finally:
        memory.close()

    recovery = [
        {
            "run_id": report.run_id,
            "resume": len(report.resume),
            "abandoned": len(report.abandoned),
            "completed": len(report.completed),
            "summary": report.summary(),
        }
        for report in RunJournal(Path(cfg.runs_dir) / "recovery.jsonl").pending_reports()
    ]

    recent = []
    for row in TurnLog(cfg.data_dir).recent(RECENT_SCAN):
        if row.get("phase") != "end":
            continue
        recent.append(
            {
                "task_id": row.get("task_id"),
                "heard": (row.get("heard") or "")[:120],
                "route": row.get("route") or "",
                "status": row.get("status") or "",
                "reply": (row.get("reply") or "")[:160],
                "ms": row.get("ms"),
            }
        )
    recent = recent[-RECENT_LIMIT:]

    from .diary import DiaryStore

    yesterday = DiaryStore(data).yesterday_excerpt()

    return {
        "now": now,
        "due": due[:DUE_LIMIT],
        "commitments": commitments,
        "recovery": recovery,
        "recent": recent,
        "yesterday": yesterday,
    }


def format_lines(view: dict[str, Any]) -> list[str]:
    """Human lines for `voxclick today` (the JSON op keeps the raw shape)."""
    lines: list[str] = []
    due = view.get("due") or []
    lines.append(f"due ({len(due)}):" if due else "due: nothing scheduled")
    for row in due:
        repeat = f" · {row['repeat']}" if row.get("repeat") else ""
        kind = "" if row.get("kind") == "reminder" else f" [{row.get('kind')}]"
        lines.append(f"  #{row['id']} {row.get('when')}  {row.get('text')}{kind}{repeat}")

    commitments = view.get("commitments") or []
    lines.append(f"commitments ({len(commitments)}):" if commitments else "commitments: none open")
    for row in commitments:
        lines.append(f"  {row.get('content')}")

    recovery = view.get("recovery") or []
    lines.append(f"unfinished runs ({len(recovery)}):" if recovery else "unfinished runs: none")
    for report in recovery:
        lines.append(f"  {report['summary']}")

    recent = view.get("recent") or []
    lines.append(f"recent ({len(recent)}):" if recent else "recent: no turns recorded")
    for row in recent:
        ms = f" {row['ms'] / 1000.0:.2f}s" if row.get("ms") else ""
        lines.append(f"  [#{row.get('task_id')}] {row.get('heard')} → {row.get('status')}{ms}")

    yesterday = str(view.get("yesterday") or "").strip()
    if yesterday:
        lines.append(f"yesterday: {yesterday}")
    return lines
