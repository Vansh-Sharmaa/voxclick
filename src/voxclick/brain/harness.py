"""Agent Harness: Durable Goal Runtime (GoalStore) and Loop/Stall Guard (LoopGuard)."""

from __future__ import annotations

import json
import os
import re
import tempfile
import uuid
from collections import deque
from dataclasses import asdict, dataclass, field
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import TYPE_CHECKING, Any

if TYPE_CHECKING:
    from ..job_workspace import JobWorkspace


def _utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


@dataclass
class Goal:
    id: str
    objective: str
    acceptance: str = ""
    status: str = "active"  # active | completed | blocked | cancelled
    steps_taken: int = 0
    max_steps: int = 20
    last_checkpoint: str = ""
    evidence: str = ""
    created_at: str = field(default_factory=_utc_now)
    updated_at: str = field(default_factory=_utc_now)


class GoalStore:
    """Atomic JSON store for durable multi-step agent goals."""

    def __init__(self, data_dir: str | os.PathLike, *, use_workspace: bool = False):
        self.data_dir = Path(data_dir)
        self.path = self.data_dir / "goals.json"
        self.use_workspace = bool(use_workspace)
        self._goals: dict[str, Goal] = {}
        self._workspaces: dict[str, JobWorkspace] = {}
        self._load()

    def workspace(self, goal_id: str | None = None) -> JobWorkspace | None:
        """Return the JobWorkspace for `goal_id` (or active goal) if enabled or present on disk."""
        gid = goal_id or (self.active().id if self.active() else None)
        if not gid:
            return None
        if gid in self._workspaces:
            return self._workspaces[gid]
        from ..job_workspace import JobWorkspace

        ws = JobWorkspace.open(self.data_dir, gid)
        if ws is None and self.use_workspace and gid in self._goals:
            goal = self._goals[gid]
            ws = JobWorkspace(
                self.data_dir,
                goal.id,
                goal.objective,
                status=goal.status,
                acceptance=goal.acceptance,
                create=True,
            )
        if ws is not None:
            self._workspaces[gid] = ws
        return ws

    def _load(self) -> None:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return
        if not isinstance(raw, list):
            return
        for item in raw:
            if not isinstance(item, dict) or not item.get("id"):
                continue
            try:
                g = Goal(**{k: item[k] for k in Goal.__dataclass_fields__ if k in item})
                self._goals[g.id] = g
            except TypeError:
                continue

    def _save(self) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        payload = [asdict(g) for g in self._goals.values()]
        fd, tmp = tempfile.mkstemp(prefix=".goals-", suffix=".tmp", dir=str(self.path.parent))
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            json.dump(payload, fh, ensure_ascii=False, indent=2)
        # On Windows a reader or the indexer can hold the target briefly while
        # the notch redraws; retry the atomic replace instead of losing the
        # checkpoint (WinError 5 / 32).
        import time

        for attempt in range(6):
            try:
                os.replace(tmp, self.path)
                return
            except PermissionError:
                if attempt == 5:
                    try:
                        os.unlink(tmp)
                    except OSError:
                        pass
                    raise
                time.sleep(0.015 * (attempt + 1))

    def active(self) -> Goal | None:
        for g in self._goals.values():
            if g.status == "active":
                return g
        return None

    def get(self, goal_id: str) -> Goal | None:
        return self._goals.get(goal_id)

    def list(self, *, status: str | None = None) -> list[Goal]:
        items = list(self._goals.values())
        if status:
            items = [g for g in items if g.status == status]
        return items

    def create(
        self,
        objective: str,
        *,
        acceptance: str = "",
        max_steps: int = 20,
        replace: bool = False,
        workspace: bool | None = None,
    ) -> Goal:
        clean_obj = " ".join(str(objective or "").split())
        if not clean_obj:
            raise ValueError("goal objective cannot be empty")
        existing = self.active()
        if existing is not None:
            if not replace:
                raise ValueError(f"active goal already exists: {existing.id}")
            existing.status = "cancelled"
            existing.updated_at = _utc_now()
            existing_ws = self.workspace(existing.id)
            if existing_ws is not None:
                existing_ws.finalize("cancelled", "replaced by new goal")
        goal = Goal(
            id=uuid.uuid4().hex[:12],
            objective=clean_obj,
            acceptance=str(acceptance or "").strip(),
            max_steps=max(1, int(max_steps)),
        )
        self._goals[goal.id] = goal
        self._save()
        use_ws = self.use_workspace if workspace is None else bool(workspace)
        if use_ws:
            from ..job_workspace import JobWorkspace

            ws = JobWorkspace(
                self.data_dir,
                goal.id,
                goal.objective,
                status=goal.status,
                acceptance=goal.acceptance,
                create=True,
            )
            ws.log_event("goal_created", goal.objective, max_steps=goal.max_steps)
            self._workspaces[goal.id] = ws
        return goal

    def checkpoint(self, goal_id: str, note: str, *, step_delta: int = 1) -> Goal:
        goal = self._goals.get(goal_id)
        if goal is None:
            raise KeyError(f"unknown goal: {goal_id}")
        if goal.status != "active":
            raise ValueError(f"goal {goal_id} is {goal.status}, not active")
        goal.steps_taken += max(0, int(step_delta))
        goal.last_checkpoint = str(note or "").strip()
        goal.updated_at = _utc_now()
        if goal.steps_taken >= goal.max_steps:
            goal.status = "blocked"
            goal.evidence = f"step budget reached ({goal.steps_taken}/{goal.max_steps})"
        self._save()
        ws = self.workspace(goal_id)
        if ws is not None:
            ws.log_step(goal.steps_taken, goal.last_checkpoint, status=goal.status)
            if goal.status == "blocked":
                ws.finalize("blocked", goal.evidence)
        return goal

    def complete(self, goal_id: str, evidence: str = "") -> Goal:
        goal = self._goals.get(goal_id)
        if goal is None:
            raise KeyError(f"unknown goal: {goal_id}")
        goal.status = "completed"
        goal.evidence = str(evidence or "").strip()
        goal.updated_at = _utc_now()
        self._save()
        ws = self.workspace(goal_id)
        if ws is not None:
            ws.finalize("completed", goal.evidence)
        return goal

    def block(self, goal_id: str, reason: str) -> Goal:
        goal = self._goals.get(goal_id)
        if goal is None:
            raise KeyError(f"unknown goal: {goal_id}")
        goal.status = "blocked"
        goal.evidence = str(reason or "").strip()
        goal.updated_at = _utc_now()
        self._save()
        ws = self.workspace(goal_id)
        if ws is not None:
            ws.finalize("blocked", goal.evidence)
        return goal

    def cancel(self, goal_id: str, reason: str = "") -> Goal:
        goal = self._goals.get(goal_id)
        if goal is None:
            raise KeyError(f"unknown goal: {goal_id}")
        goal.status = "cancelled"
        if reason:
            goal.evidence = str(reason).strip()
        goal.updated_at = _utc_now()
        self._save()
        ws = self.workspace(goal_id)
        if ws is not None:
            ws.finalize("cancelled", goal.evidence)
        return goal


@dataclass(frozen=True)
class StallVerdict:
    stalled: bool
    reason: str = ""


class LoopGuard:
    """Detects repeated failed actions, A/B ping-pong oscillation, and step budget exhaustion."""

    def __init__(self, *, max_steps: int = 20, max_repeat_failures: int = 3, window: int = 12):
        self.max_steps = max(1, int(max_steps))
        self.max_repeat_failures = max(2, int(max_repeat_failures))
        self._history: deque[tuple[str, bool]] = deque(maxlen=max(4, int(window)))
        self.steps = 0

    def record(self, action_signature: str, *, ok: bool) -> StallVerdict:
        sig = " ".join(str(action_signature or "").split()).casefold()
        self.steps += 1
        self._history.append((sig, bool(ok)))

        if self.steps >= self.max_steps:
            return StallVerdict(True, f"step_budget_exceeded ({self.steps}/{self.max_steps})")

        # 1. Repeated identical failed action
        if not ok and len(self._history) >= self.max_repeat_failures:
            tail = list(self._history)[-self.max_repeat_failures :]
            if all(s == sig and not s_ok for s, s_ok in tail):
                return StallVerdict(True, f"repeated_failure: {sig}")

        # 2. A/B ping-pong oscillation over the last 4 steps
        if len(self._history) >= 4:
            a1, a2, a3, a4 = [s for s, _ in list(self._history)[-4:]]
            if a1 == a3 and a2 == a4 and a1 != a2:
                return StallVerdict(True, f"oscillation: {a1} <-> {a2}")

        return StallVerdict(False, "")


_TAG_RE = re.compile(r"^\s*\[(skip|correction|permanent|durable|ephemeral)\]\s*", re.IGNORECASE)


@dataclass(frozen=True)
class DreamEntry:
    text: str
    tag: str = "durable"
    created_at: datetime | None = None


@dataclass(frozen=True)
class DreamResult:
    kept: list[str]
    dropped: int
    deduplicated: int


class MemoryDreamer:
    """Consolidates memory entries using structured retention tags."""

    def __init__(self, *, ephemeral_ttl_days: int = 30):
        self.ephemeral_ttl_days = max(1, int(ephemeral_ttl_days))

    @staticmethod
    def parse_tag(raw: str) -> tuple[str, str]:
        m = _TAG_RE.match(raw or "")
        if not m:
            return "durable", " ".join((raw or "").split())
        tag = m.group(1).lower()
        body = " ".join((raw[m.end() :]).split())
        return tag, body

    def consolidate(self, entries: list[DreamEntry], *, now: datetime | None = None) -> DreamResult:
        ref = now or datetime.now(timezone.utc)
        cutoff = ref - timedelta(days=self.ephemeral_ttl_days)
        kept: list[str] = []
        seen: set[str] = set()
        dropped = 0
        deduped = 0

        for entry in entries:
            tag, body = self.parse_tag(entry.text)
            if entry.tag in ("skip", "correction", "permanent", "durable", "ephemeral") and not _TAG_RE.match(entry.text or ""):
                tag = entry.tag
            if not body or tag == "skip":
                dropped += 1
                continue
            if tag == "ephemeral" and entry.created_at is not None:
                ts = entry.created_at if entry.created_at.tzinfo else entry.created_at.replace(tzinfo=timezone.utc)
                if ts < cutoff:
                    dropped += 1
                    continue
            if tag == "correction" and kept:
                # Replace the most recent conflicting entry and free its dedup key.
                removed = kept.pop()
                seen.discard(removed.casefold())
                dropped += 1
            key = body.casefold()
            if key in seen:
                deduped += 1
                continue
            seen.add(key)
            kept.append(body)

        return DreamResult(kept=kept, dropped=dropped, deduplicated=deduped)

    def consolidate_store(self, mem_store, *, now: datetime | None = None) -> DreamResult:
        """Apply Dream consolidation directly to a MemoryStore instance."""
        facts = mem_store.list_facts(status="active", limit=500)
        seen: set[str] = set()
        kept: list[str] = []
        dropped = 0
        deduped = 0
        ref = now or datetime.now(timezone.utc)
        cutoff = ref - timedelta(days=self.ephemeral_ttl_days)

        for f in facts:
            fid = str(f.get("id") or "")
            raw = str(f.get("content") or f.get("text") or "")
            tag, body = self.parse_tag(raw)
            if not body or tag == "skip":
                if fid:
                    mem_store.delete(fid)
                dropped += 1
                continue
            key = body.casefold()
            if key in seen:
                if fid:
                    mem_store.delete(fid)
                deduped += 1
                continue
            if tag == "ephemeral":
                created_raw = f.get("created_at")
                if isinstance(created_raw, (int, float)) and created_raw < cutoff.timestamp():
                    if fid:
                        mem_store.delete(fid)
                    dropped += 1
                    continue
            seen.add(key)
            if body != raw and fid:
                mem_store.update(fid, body, source=str(f.get("source") or "dream"))
            kept.append(body)

        if hasattr(mem_store, "decay"):
            mem_store.decay(now=ref.timestamp())

        return DreamResult(kept=kept, dropped=dropped, deduplicated=deduped)


@dataclass(frozen=True)
class NotifyDecision:
    notify: bool
    reason: str


class NotificationEvaluator:
    """Gate for background agent / routine outputs (suppresses routine noise)."""

    _NOISE_PHRASES = (
        "nothing new",
        "no changes",
        "everything is normal",
        "all clear",
        "heartbeat ok",
        "no updates",
    )
    _META_MARKERS = (
        "heartbeat.md",
        "awareness.md",
        "deciding whether to notify",
        "evaluate_notification",
    )

    def evaluate(self, response: str, *, kind: str = "routine", is_error: bool = False) -> NotifyDecision:
        text = " ".join(str(response or "").split())
        if not text:
            return NotifyDecision(False, "empty_response")
        lowered = text.casefold()
        if any(m in lowered for m in self._META_MARKERS):
            return NotifyDecision(False, "meta_reasoning_suppressed")
        if is_error:
            return NotifyDecision(True, "error_alert")
        if kind == "reminder":
            return NotifyDecision(True, "user_reminder")
        if any(p in lowered for p in self._NOISE_PHRASES) and len(text) < 140:
            return NotifyDecision(False, "routine_no_change")
        return NotifyDecision(True, "actionable_deliverable")
