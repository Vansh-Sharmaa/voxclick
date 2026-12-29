"""Durable JobSession bookkeeping for scheduled routines.

Every routine execution gets its own ``JobWorkspace`` under
``<data_dir>/jobs`` with a ``.clicky/routine.json`` marker, a JobSession
event log and a finalized report. Interrupted runs (app closed mid-run) are
recovered on demand via :func:`recover_routine_jobs`, so the scheduler never
leaves a routine silently stuck in the running state after a restart.
"""

from __future__ import annotations

import json
import os
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

from .job_session import JobSession
from .job_workspace import JobWorkspace

ROUTINE_META_NAME = "routine.json"


def _utc_now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


def _atomic_write_json(path: Path, data: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + ".tmp")
    tmp.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
    os.replace(tmp, path)


def _meta_path(root: Path) -> Path:
    return root / ".clicky" / ROUTINE_META_NAME


def start_routine_run(cfg: Any, item: Any) -> dict[str, Any] | None:
    """Create a durable JobWorkspace + JobSession for one routine run."""
    try:
        data_dir = str(getattr(cfg, "data_dir", "") or "").strip()
        if not data_dir:
            return None
        text = " ".join(str(getattr(item, "text", "") or "").split()) or f"routine-{item.id}"
        instruction = str(getattr(item, "instruction", "") or text)
        ws = JobWorkspace.create(data_dir, f"Routine: {text}", slug=f"routine-{item.id}")
        sess = JobSession(ws)
        title = f"Routine: {text}"
        sess.start(
            title,
            routine_id=item.id,
            instruction=instruction,
            repeat=str(getattr(item, "repeat", "") or ""),
            due_at=getattr(item, "due_at", 0),
        )
        started_at = time.time()
        meta = {
            "routine_id": item.id,
            "title": text,
            "instruction": instruction,
            "repeat": str(getattr(item, "repeat", "") or ""),
            "job_id": ws.job_id,
            "workspace": str(ws.root),
            "started_at": started_at,
            "status": "running",
        }
        _atomic_write_json(_meta_path(ws.root), meta)
        ws.log_event("routine_started", text, routine_id=item.id, instruction=instruction)
        ws.update_status("active", "routine running")
        return {"workspace": ws, "session": sess, "title": title, "meta": meta}
    except Exception:
        return None


def finish_routine_run(
    handle: dict[str, Any] | None,
    *,
    status: str,
    answer: str = "",
    error: str = "",
    run_id: str = "",
) -> dict[str, Any] | None:
    """Finalize the durable workspace/session for a completed routine run."""
    if not handle:
        return None
    try:
        ws: JobWorkspace = handle["workspace"]
        sess: JobSession = handle["session"]
        title = str(handle.get("title") or ws.objective or ws.root.name)
        normalized = "completed" if status == "done" else ("cancelled" if status == "cancelled" else "failed")
        started = float((handle.get("meta") or {}).get("started_at") or time.time())
        elapsed_s = round(max(0.0, time.time() - started), 3)
        summary = (answer or "").strip()[:1000]
        report_lines = [
            f"# {title}",
            "",
            f"- **Routine ID**: {handle.get('meta', {}).get('routine_id')}",
            f"- **Status**: {normalized}",
            f"- **Duration**: {elapsed_s}s",
            "",
            summary or (error if normalized == "failed" else "Routine finished."),
        ]
        if error and normalized == "failed" and summary:
            report_lines.extend(["", f"**Error**: {error}"])
        ws.log_event(
            "routine_finished",
            title,
            routine_id=handle.get("meta", {}).get("routine_id"),
            status=status,
            error=error,
            run_id=run_id,
            duration_s=elapsed_s,
        )
        result = {
            "job_id": ws.job_id,
            "title": title,
            "status": normalized,
            "answer": summary or (error if normalized == "failed" else f"Routine {title}: {status}"),
            "artifacts": [],
            "next_actions": [],
            "waiting": None,
            "workspace": str(ws.root),
            "report": str(ws.report_path),
            "steps": 1,
            "usage": {"input_tokens": 0, "output_tokens": 0},
            "routine_id": handle.get("meta", {}).get("routine_id"),
        }
        if normalized == "failed":
            ws.finalize("failed", evidence=(error or summary)[:200], report="\n".join(report_lines))
            sess.fail(error or summary or "Routine failed.")
        else:
            ws.finalize(normalized, evidence=summary[:200], report="\n".join(report_lines))
            sess.finish(result)
        meta = dict(handle.get("meta") or {})
        meta.update(
            {
                "status": normalized,
                "finished_at": time.time(),
                "duration_s": elapsed_s,
                "error": error,
                "run_id": run_id,
            }
        )
        _atomic_write_json(_meta_path(ws.root), meta)
        return meta
    except Exception:
        return None


def _has_finished(events: list[dict[str, Any]]) -> bool:
    for event in events:
        if event.get("type") in ("routine_finished", "finalized", "job_failed"):
            return True
    return False


def recover_routine_jobs(cfg: Any, *, limit_days: float = 30.0) -> list[dict[str, Any]]:
    """Mark routine workspaces that were interrupted by a restart as failed."""
    recovered: list[dict[str, Any]] = []
    try:
        data_dir = str(getattr(cfg, "data_dir", "") or "").strip()
        jobs_dir = Path(data_dir) / "jobs"
        if not data_dir or not jobs_dir.is_dir():
            return recovered
    except OSError:
        return recovered
    cutoff = time.time() - max(1.0, float(limit_days)) * 86400.0
    for entry in sorted(jobs_dir.iterdir()):
        if not entry.is_dir():
            continue
        meta_file = _meta_path(entry)
        if not meta_file.is_file():
            continue
        try:
            meta = json.loads(meta_file.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            continue
        if not isinstance(meta, dict) or meta.get("status") != "running":
            continue
        if float(meta.get("started_at") or 0) < cutoff:
            continue
        try:
            ws = JobWorkspace.open(data_dir, str(meta.get("job_id") or ""))
            if ws is None:
                continue
            if _has_finished(ws.read_events()):
                meta["status"] = "completed"
                _atomic_write_json(meta_file, meta)
                continue
            sess = JobSession(ws)
            error = "Interrupted by restart"
            ws.log_event("routine_recovered", str(meta.get("title") or ws.objective), error=error)
            ws.finalize("failed", evidence=error)
            sess.fail(error)
            meta.update({"status": "failed", "finished_at": time.time(), "error": error})
            _atomic_write_json(meta_file, meta)
            recovered.append({"job_id": ws.job_id, "routine_id": meta.get("routine_id"), "title": meta.get("title")})
        except Exception:
            continue
    return recovered
