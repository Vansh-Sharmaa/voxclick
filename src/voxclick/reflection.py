"""Reflection / learned lessons engine for VoxClick.

Provides a zero-cost regex gate for user corrections (English + Hindi/Hinglish)
and repeated action/tool failures, stores structured behavioral lessons in
``MemoryStore`` (``category="lesson"``, ``source="reflection"``), and retrieves
app-relevant lessons as prompt hints without blocking the active turn.
"""

from __future__ import annotations

import asyncio
import json
import re
from dataclasses import dataclass
from typing import Any, Callable

LESSON_CATEGORY = "lesson"
LESSON_SOURCE = "reflection"
MAX_LESSONS = 60
MIN_CONFIDENCE = 0.5
DEFAULT_DIAGNOSTIC_TIMEOUT_S = 4.0

# Zero-cost regex gate for explicit user corrections (English + Hindi/Hinglish).
CORRECTION_RE = re.compile(
    r"(?:"
    r"\bthat(?:'s| is)\s+(?:wrong|incorrect|not\s+(?:right|what\s+i))\b"
    r"|\bno[,\s]+i\s+(?:said|meant|asked|wanted)\b"
    r"|\bnot\s+that\b"
    r"|\byou\s+(?:got\s+it|did\s+it|clicked)\s+wrong\b"
    r"|\bwrong\s+(?:button|app|window|field|tab|one)\b"
    r"|\b(?:galat|ghalat)\b"
    r"|\bnahi+\b"
    r"|\bye\s+nahi+\b"
    r"|\byeh\s+nahi+\b"
    r"|\baisa\s+nahi+\b"
    r"|\bdoosra\b"
    r"|\bdusra\b"
    r")",
    re.IGNORECASE,
)


@dataclass(frozen=True)
class Lesson:
    app: str
    trigger: str
    fix: str
    confidence: float = 0.7

    def to_content(self) -> str:
        app_part = f"[{self.app}] " if self.app else ""
        return f"{app_part}When {self.trigger} -> {self.fix}"

    def to_dict(self) -> dict[str, Any]:
        return {
            "app": self.app,
            "trigger": self.trigger,
            "fix": self.fix,
            "confidence": round(float(self.confidence), 3),
        }


def is_correction(text: str) -> bool:
    """Zero-cost regex gate: True when ``text`` looks like a user correction."""
    if not text or not isinstance(text, str):
        return False
    return bool(CORRECTION_RE.search(text.strip()))


def _normalize_app(app: str) -> str:
    return " ".join((app or "").strip().lower().split())


def _fact_key(app: str, trigger: str) -> str:
    norm_app = _normalize_app(app) or "global"
    slug = re.sub(r"[^a-z0-9]+", "_", (trigger or "").lower()).strip("_")[:48]
    return f"lesson:{norm_app}:{slug or 'general'}"


def _parse_lesson_json(raw: str, *, default_app: str, default_conf: float) -> Lesson | None:
    match = re.search(r"\{.*\}", raw or "", re.DOTALL)
    if not match:
        return None
    try:
        data = json.loads(match.group(0))
    except ValueError:
        return None
    trigger = str(data.get("trigger") or "").strip()
    fix = str(data.get("fix") or "").strip()
    if not trigger or not fix:
        return None
    try:
        conf = float(data.get("confidence", default_conf))
    except (TypeError, ValueError):
        conf = default_conf
    app = str(data.get("app") or default_app or "").strip()
    return Lesson(app=app, trigger=trigger, fix=fix, confidence=conf)


def store_lesson(
    memory_store: Any,
    lesson: Lesson,
    *,
    max_lessons: int = MAX_LESSONS,
    min_confidence: float = MIN_CONFIDENCE,
) -> str | None:
    """Store a lesson in MemoryStore with dedup, confidence gate, and cap."""
    if memory_store is None:
        return None
    if lesson.confidence < min_confidence:
        return None
    trigger = " ".join(lesson.trigger.split())[:160]
    fix = " ".join(lesson.fix.split())[:220]
    if not trigger or not fix:
        return None
    clean = Lesson(app=lesson.app.strip(), trigger=trigger, fix=fix, confidence=min(1.0, max(0.0, lesson.confidence)))
    fkey = _fact_key(clean.app, clean.trigger)

    # Deduplicate against existing active lessons.
    existing = [
        r for r in memory_store.list_facts(status="active", limit=max(max_lessons * 4, 200))
        if r.get("category") == LESSON_CATEGORY
    ]
    for row in existing:
        if row.get("fact_key") == fkey or row.get("content", "").lower() == clean.to_content().lower():
            # Reinforce confidence slightly instead of duplicating.
            new_conf = min(1.0, max(float(row.get("confidence", 0.7)), clean.confidence) + 0.05)
            with memory_store._connect() as con:
                con.execute(
                    "UPDATE facts SET confidence = ?, updated_at = strftime('%s', 'now') WHERE id = ?",
                    (new_conf, row["id"]),
                )
            return str(row["id"])

    # Enforce cap by retiring oldest lowest-confidence lessons.
    if len(existing) >= max_lessons:
        overflow = len(existing) - max_lessons + 1
        victim_rows = sorted(existing, key=lambda r: (float(r.get("confidence", 0.5)), float(r.get("updated_at", 0.0))))
        with memory_store._connect() as con:
            for v in victim_rows[:overflow]:
                con.execute(
                    "UPDATE facts SET status = 'superseded' WHERE id = ?",
                    (v["id"],),
                )

    res = memory_store.remember(
        clean.to_content(),
        category=LESSON_CATEGORY,
        source=LESSON_SOURCE,
        confidence=clean.confidence,
        fact_key=fkey,
    )
    if isinstance(res, dict) and res.get("id"):
        with memory_store._connect() as con:
            con.execute(
                "UPDATE facts SET meta = ? WHERE id = ?",
                (json.dumps(clean.to_dict(), ensure_ascii=False), res["id"]),
            )
    return res.get("id") if isinstance(res, dict) else None


def record_correction(
    memory_store: Any,
    user_text: str,
    *,
    app: str = "",
    last_action: str = "",
    llm_diagnose: Callable[[str], str] | None = None,
) -> str | None:
    """Record a lesson when ``user_text`` passes the correction gate."""
    if not is_correction(user_text):
        return None
    lesson: Lesson | None = None
    if llm_diagnose is not None:
        try:
            prompt = (
                "Extract one concise behavioral lesson as JSON "
                '{"app": "...", "trigger": "...", "fix": "...", "confidence": 0.75}.\n'
                f"App: {app or 'desktop'}\n"
                f"Last action: {last_action or 'unknown'}\n"
                f"User correction: {user_text[:400]}"
            )
            lesson = _parse_lesson_json(llm_diagnose(prompt), default_app=app, default_conf=0.75)
        except Exception:
            lesson = None
    if lesson is None:
        trig = f"user says '{user_text.strip()[:80]}'" + (f" after '{last_action[:60]}'" if last_action else "")
        fix = "stop and verify the target control before acting again"
        lesson = Lesson(app=app, trigger=trig, fix=fix, confidence=0.7)
    return store_lesson(memory_store, lesson)


def record_failure(
    memory_store: Any,
    *,
    app: str = "",
    action: str = "",
    error: str = "",
    repeat_count: int = 1,
) -> str | None:
    """Record a lesson from repeated failed actions or tool errors."""
    if repeat_count < 2 and not error:
        return None
    trig = f"running '{action[:70]}'" if action else "executing action"
    if error:
        fix = f"avoid repeating blindly; handle error ({error[:100]})"
    else:
        fix = "try an alternate control or ask for clarification instead of repeating"
    conf = 0.75 if repeat_count >= 2 else 0.6
    return store_lesson(memory_store, Lesson(app=app, trigger=trig, fix=fix, confidence=conf))


async def record_correction_async(
    memory_store: Any,
    user_text: str,
    *,
    app: str = "",
    last_action: str = "",
    llm_diagnose: Callable[[str], Any] | None = None,
    timeout_s: float = DEFAULT_DIAGNOSTIC_TIMEOUT_S,
) -> str | None:
    """Non-blocking wrapper for Session.brain / turn hooks."""
    if not is_correction(user_text):
        return None
    diag_fn: Callable[[str], str] | None = None
    if llm_diagnose is not None:
        try:
            prompt = (
                "Extract one concise behavioral lesson as JSON "
                '{"app": "...", "trigger": "...", "fix": "...", "confidence": 0.75}.\n'
                f"App: {app or 'desktop'}\nLast action: {last_action or 'unknown'}\n"
                f"User correction: {user_text[:400]}"
            )
            async with asyncio.timeout(timeout_s):
                res = llm_diagnose(prompt)
                if asyncio.iscoroutine(res):
                    res = await res
            raw = str(res or "")
            diag_fn = lambda _p, r=raw: r  # noqa: E731
        except Exception:
            diag_fn = None
    return record_correction(memory_store, user_text, app=app, last_action=last_action, llm_diagnose=diag_fn)


def list_lessons(memory_store: Any, *, app: str = "", limit: int = 20) -> list[dict[str, Any]]:
    """List active stored lessons, optionally filtered to a foreground app."""
    if memory_store is None:
        return []
    rows = [
        r for r in memory_store.list_facts(status="active", limit=max(limit * 4, 200))
        if r.get("category") == LESSON_CATEGORY
    ]
    norm_app = _normalize_app(app)
    out: list[dict[str, Any]] = []
    for row in rows:
        meta = row.get("meta") if isinstance(row.get("meta"), dict) else {}
        if not meta and isinstance(row.get("meta"), str):
            try:
                meta = json.loads(row["meta"])
            except ValueError:
                meta = {}
        row_app = _normalize_app(str(meta.get("app") or ""))
        if norm_app and row_app and row_app != norm_app and row_app != "global":
            continue
        out.append({
            "id": row.get("id"),
            "app": meta.get("app") or "",
            "trigger": meta.get("trigger") or "",
            "fix": meta.get("fix") or "",
            "content": row.get("content") or "",
            "confidence": float(row.get("confidence", 0.7)),
        })
        if len(out) >= limit:
            break
    return out


def clear_lessons(memory_store: Any) -> int:
    """Delete/supersede all stored reflection lessons and return count cleared."""
    if memory_store is None:
        return 0
    rows = [
        r for r in memory_store.list_facts(status="active", limit=500)
        if r.get("category") == LESSON_CATEGORY
    ]
    if not rows:
        return 0
    with memory_store._connect() as con:
        con.execute(
            "UPDATE facts SET status = 'superseded' WHERE status = 'active' AND category = ?",
            (LESSON_CATEGORY,),
        )
    return len(rows)


def lessons_hint(memory_store: Any, *, app: str = "", limit: int = 5) -> str:
    """Format active lessons for the current app as a compact prompt hint."""
    items = list_lessons(memory_store, app=app, limit=limit)
    if not items:
        return ""
    lines = ["Learned lessons (avoid repeating past mistakes):"]
    for item in items:
        lines.append(f"- {item['content']}")
    return "\n".join(lines)
