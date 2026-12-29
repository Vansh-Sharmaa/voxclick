"""JobWorkspace: structured per-job workspace and reverse-chronological WORK.md index."""

from __future__ import annotations

import json
import os
import re
import tempfile
import time
import uuid
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

_SLUG_RE = re.compile(r"[^a-z0-9]+")
_WORK_ENTRY_RE = re.compile(r"<!--\s*job:([A-Za-z0-9_-]+)\s*-->")


def _utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


def slugify(text: str, *, max_len: int = 40, default: str = "job") -> str:
    """Convert an objective or title into a filesystem-safe lowercase slug."""
    cleaned = _SLUG_RE.sub("-", str(text or "").strip().lower()).strip("-")
    if not cleaned:
        return default
    return cleaned[:max_len].strip("-") or default


def _atomic_write_text(path: Path, content: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp = tempfile.mkstemp(prefix=f".{path.name}-", suffix=".tmp", dir=str(path.parent))
    with os.fdopen(fd, "w", encoding="utf-8") as fh:
        fh.write(content)
    for attempt in range(6):
        try:
            os.replace(tmp, path)
            return
        except PermissionError:
            if attempt == 5:
                try:
                    os.unlink(tmp)
                except OSError:
                    pass
                raise
            time.sleep(0.015 * (attempt + 1))


def _append_jsonl(path: Path, record: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    line = json.dumps(record, ensure_ascii=False) + "\n"
    with path.open("a", encoding="utf-8") as fh:
        fh.write(line)


def _read_jsonl(path: Path) -> list[dict[str, Any]]:
    if not path.is_file():
        return []
    out: list[dict[str, Any]] = []
    for raw in path.read_text(encoding="utf-8").splitlines():
        raw = raw.strip()
        if not raw:
            continue
        try:
            obj = json.loads(raw)
        except ValueError:
            continue
        if isinstance(obj, dict):
            out.append(obj)
    return out


class JobWorkspace:
    """Manages `<data_dir>/jobs/<slug>-<id>/` and `<data_dir>/jobs/WORK.md`."""

    def __init__(
        self,
        data_dir: str | os.PathLike,
        job_id: str,
        objective: str = "",
        *,
        slug: str | None = None,
        status: str = "active",
        acceptance: str = "",
        create: bool = True,
    ) -> None:
        self.data_dir = Path(data_dir)
        self.jobs_dir = self.data_dir / "jobs"
        self.job_id = self._sanitize_id(job_id)
        self.objective = " ".join(str(objective or "").split())
        self.acceptance = str(acceptance or "").strip()
        self.status = str(status or "active").strip() or "active"

        existing = self._find_existing_dir(self.jobs_dir, self.job_id)
        if existing is not None:
            self.root = existing
            prefix = existing.name[: -(len(self.job_id) + 1)]
            self.slug = prefix or slugify(slug or self.objective)
        else:
            self.slug = slugify(slug or self.objective)
            self.root = self.jobs_dir / f"{self.slug}-{self.job_id}"

        self.output_dir = self.root / "output"
        self.tmp_dir = self.root / "tmp"
        self.report_path = self.root / "report.md"
        self.memory_path = self.root / ".clicky" / "memory.md"
        self.events_path = self.root / "events.jsonl"
        self.steps_path = self.root / "steps.jsonl"
        self.work_index_path = self.jobs_dir / "WORK.md"

        if create:
            self.ensure_initialized()

    @staticmethod
    def _sanitize_id(job_id: str) -> str:
        cleaned = re.sub(r"[^A-Za-z0-9_-]+", "", str(job_id or "").strip())
        return cleaned or uuid.uuid4().hex[:12]

    @staticmethod
    def _find_existing_dir(jobs_dir: Path, job_id: str) -> Path | None:
        if not jobs_dir.is_dir():
            return None
        suffix = f"-{job_id}"
        for entry in jobs_dir.iterdir():
            if entry.is_dir() and entry.name.endswith(suffix):
                return entry
        return None

    @classmethod
    def create(
        cls,
        data_dir: str | os.PathLike,
        objective: str,
        *,
        job_id: str | None = None,
        slug: str | None = None,
        acceptance: str = "",
    ) -> "JobWorkspace":
        """Create a new JobWorkspace with a generated or explicit job_id."""
        jid = job_id or uuid.uuid4().hex[:12]
        return cls(
            data_dir,
            jid,
            objective,
            slug=slug,
            status="active",
            acceptance=acceptance,
            create=True,
        )

    @classmethod
    def open(cls, data_dir: str | os.PathLike, job_id: str) -> "JobWorkspace | None":
        """Open an existing workspace by `job_id`, or return None if not found."""
        jobs_dir = Path(data_dir) / "jobs"
        jid = cls._sanitize_id(job_id)
        existing = cls._find_existing_dir(jobs_dir, jid)
        if existing is None:
            return None
        return cls(data_dir, jid, create=False)

    def ensure_initialized(self) -> None:
        """Create workspace directories, starter files, and update WORK.md."""
        self.jobs_dir.mkdir(parents=True, exist_ok=True)
        self.root.mkdir(parents=True, exist_ok=True)
        self.output_dir.mkdir(parents=True, exist_ok=True)
        self.tmp_dir.mkdir(parents=True, exist_ok=True)
        self.memory_path.parent.mkdir(parents=True, exist_ok=True)

        if not self.memory_path.exists():
            _atomic_write_text(
                self.memory_path,
                f"# Job memory\n\n- Objective: {self.objective or self.root.name}\n",
            )

        if not self.report_path.exists():
            lines = [f"# {self.objective or self.root.name}", ""]
            lines.append(f"- **Job ID**: `{self.job_id}`")
            lines.append(f"- **Status**: `{self.status}`")
            if self.acceptance:
                lines.append(f"- **Acceptance**: {self.acceptance}")
            lines.append(f"- **Created**: {_utc_now()}")
            lines.append("")
            _atomic_write_text(self.report_path, "\n".join(lines))

        if not self.events_path.exists():
            self.events_path.touch()
        if not self.steps_path.exists():
            self.steps_path.touch()

        self._update_work_index(self.status)

    def log_event(self, event_type: str, message: str = "", **data: Any) -> dict[str, Any]:
        """Append a structured event record to `events.jsonl`."""
        record: dict[str, Any] = {
            "ts": _utc_now(),
            "type": str(event_type or "event"),
            "message": str(message or ""),
        }
        if data:
            record["data"] = data
        _append_jsonl(self.events_path, record)
        return record

    def log_step(
        self,
        step: int,
        note: str = "",
        *,
        status: str = "active",
        **data: Any,
    ) -> dict[str, Any]:
        """Append a structured step record to `steps.jsonl` and refresh WORK.md."""
        record: dict[str, Any] = {
            "ts": _utc_now(),
            "step": int(step),
            "status": str(status or "active"),
            "note": str(note or ""),
        }
        if data:
            record["data"] = data
        _append_jsonl(self.steps_path, record)
        self.status = record["status"]
        self._update_work_index(self.status)
        return record

    def read_events(self) -> list[dict[str, Any]]:
        return _read_jsonl(self.events_path)

    def append_memory(self, line: str) -> None:
        """Append one durable note to `.clicky/memory.md` (survives compaction)."""
        text = str(line or "").strip()
        if not text:
            return
        self.memory_path.parent.mkdir(parents=True, exist_ok=True)
        if not self.memory_path.exists():
            _atomic_write_text(self.memory_path, "# Job memory\n")
        with self.memory_path.open("a", encoding="utf-8") as fh:
            fh.write(text + "\n")

    def read_steps(self) -> list[dict[str, Any]]:
        return _read_jsonl(self.steps_path)

    def write_report(self, content: str, *, status: str | None = None) -> Path:
        """Write `report.md` atomically and optionally update WORK.md status."""
        _atomic_write_text(self.report_path, str(content))
        if status is not None:
            self.status = status
            self._update_work_index(self.status)
        return self.report_path

    def update_status(self, status: str, note: str = "") -> None:
        """Update job status in WORK.md and optionally log a status event."""
        self.status = str(status or "active").strip() or "active"
        self._update_work_index(self.status)
        if note:
            self.log_event("status", note, status=self.status)

    def finalize(self, status: str, evidence: str = "", *, report: str | None = None) -> Path:
        """Finalize the workspace report, log a completion event, and update WORK.md."""
        self.status = str(status or "completed").strip() or "completed"
        if report is not None:
            _atomic_write_text(self.report_path, str(report))
        else:
            existing = ""
            try:
                if self.report_path.is_file():
                    existing = self.report_path.read_text(encoding="utf-8")
            except OSError:
                existing = ""
            lines: list[str] = []
            if existing.strip():
                # Keep the running report (every turn logged by result_protocol)
                # and append the finalization footer instead of overwriting it.
                lines.append(existing.rstrip())
                lines.append("")
                lines.append(f"## Finalized · {self.status}")
                lines.append("")
            else:
                lines = [f"# {self.objective or self.root.name}", ""]
                lines.append(f"- **Job ID**: `{self.job_id}`")
                lines.append(f"- **Status**: `{self.status}`")
            if self.acceptance:
                lines.append(f"- **Acceptance**: {self.acceptance}")
            if evidence:
                lines.append(f"- **Evidence**: {evidence}")
            lines.append(f"- **Updated**: {_utc_now()}")
            lines.append("")
            _atomic_write_text(self.report_path, "\n".join(lines))
        self.log_event("finalized", evidence, status=self.status)
        self._update_work_index(self.status)
        return self.report_path

    def _format_work_line(self, status: str) -> str:
        title = self.objective or self.root.name
        ts = _utc_now()
        return (
            f"- [{status}] **{title}** (`{self.job_id}`) — "
            f"[{self.root.name}]({self.root.name}/report.md) · {ts} "
            f"<!-- job:{self.job_id} -->"
        )

    def _update_work_index(self, status: str) -> None:
        """Maintain `<data_dir>/jobs/WORK.md` in reverse-chronological order (newest first)."""
        self.jobs_dir.mkdir(parents=True, exist_ok=True)
        existing_lines: list[str] = []
        if self.work_index_path.is_file():
            for raw in self.work_index_path.read_text(encoding="utf-8").splitlines():
                stripped = raw.strip()
                if stripped.startswith("- ") and "<!-- job:" in stripped:
                    existing_lines.append(stripped)

        new_line = self._format_work_line(status)
        updated: list[str] = []
        replaced = False
        for line in existing_lines:
            m = _WORK_ENTRY_RE.search(line)
            if m and m.group(1) == self.job_id:
                if not replaced:
                    updated.append(new_line)
                    replaced = True
            else:
                updated.append(line)

        if not replaced:
            updated.insert(0, new_line)

        doc = "# Work Index\n\n" + "\n".join(updated) + ("\n" if updated else "")
        _atomic_write_text(self.work_index_path, doc)
