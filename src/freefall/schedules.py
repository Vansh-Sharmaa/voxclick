"""Reminders and scheduled tasks (P1-3).

A small JSON store in the user's data directory plus a natural-language time
parser. No database, no daemon of its own: the app session ticks it, and the
CLI can list or add reminders while the app is closed.
"""

from __future__ import annotations

import json
import re
import time
from dataclasses import dataclass
from datetime import datetime, timedelta
from pathlib import Path
from typing import Any

MAX_REMINDERS = 200
MAX_TEXT_CHARS = 300
STORE_NAME = "schedules.json"

_UNITS = {
    "s": 1, "sec": 1, "secs": 1, "second": 1, "seconds": 1,
    "m": 60, "min": 60, "mins": 60, "minute": 60, "minutes": 60,
    "h": 3600, "hr": 3600, "hrs": 3600, "hour": 3600, "hours": 3600,
    "d": 86400, "day": 86400, "days": 86400,
}
_CLOCK = re.compile(r"^at\s+(\d{1,2})(?::(\d{2}))?\s*(am|pm)?$")


@dataclass(frozen=True)
class Reminder:
    id: int
    text: str
    due_at: float
    created_at: float
    repeat: str = ""  # "", "daily", "weekly"
    done: bool = False

    def as_dict(self) -> dict[str, Any]:
        return {
            "id": self.id,
            "text": self.text,
            "due_at": self.due_at,
            "created_at": self.created_at,
            "repeat": self.repeat,
            "done": self.done,
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> Reminder:
        return cls(
            id=int(data["id"]),
            text=str(data.get("text") or ""),
            due_at=float(data.get("due_at") or 0.0),
            created_at=float(data.get("created_at") or 0.0),
            repeat=str(data.get("repeat") or ""),
            done=bool(data.get("done")),
        )


def parse_schedule(when: str, now: float | None = None) -> tuple[float, str] | None:
    """Turn "in 5 minutes", "at 6", "tomorrow at 9", "every day at 8" into
    ``(epoch seconds, repeat)``. Returns None when the phrase is not a time.
    """
    now = time.time() if now is None else now
    from .brain.numbers import normalize_schedule_phrase

    phrase = normalize_schedule_phrase(when)
    if not phrase:
        return None
    repeat = ""
    daily = re.match(r"^every\s+(day|week)\s+at\s+(.+)$", phrase)
    if daily:
        repeat = "daily" if daily.group(1) == "day" else "weekly"
        phrase = "at " + daily.group(2)

    relative = re.match(r"^in\s+(\d+(?:\.\d+)?)\s*([a-z]+)$", phrase)
    if relative and relative.group(2) in _UNITS:
        return now + float(relative.group(1)) * _UNITS[relative.group(2)], repeat

    offset = 0
    if phrase.startswith("tomorrow "):
        offset, phrase = 1, phrase[len("tomorrow "):]
    elif phrase.startswith("today "):
        phrase = phrase[len("today "):]
    clock = _CLOCK.match(phrase)
    if not clock:
        return None
    hour = int(clock.group(1))
    minute = int(clock.group(2) or 0)
    meridiem = clock.group(3)
    if meridiem:
        if meridiem == "pm" and hour < 12:
            hour += 12
        elif meridiem == "am" and hour == 12:
            hour = 0
    if not (0 <= hour <= 23 and 0 <= minute <= 59):
        return None
    local = datetime.fromtimestamp(now)
    due = datetime(local.year, local.month, local.day, hour, minute) + timedelta(days=offset)
    due_ts = due.timestamp()
    if offset == 0 and due_ts <= now:
        due_ts += 86400  # a bare "at 6" always means the next 6 o'clock
    return due_ts, repeat


def format_when(ts: float, now: float | None = None) -> str:
    """Short human-readable due time for lists and confirmations."""
    now = time.time() if now is None else now
    due = datetime.fromtimestamp(ts)
    today = datetime.fromtimestamp(now)
    prefix = ""
    if due.date() == today.date():
        prefix = "today "
    elif due.date() == (today + timedelta(days=1)).date():
        prefix = "tomorrow "
    return f"{prefix}{due:%H:%M}"


class ScheduleStore:
    """JSON-backed reminder store, safe to use from several processes."""

    def __init__(self, path: str | Path | None = None) -> None:
        self.path = Path(path) if path else Path.home() / ".freefall" / STORE_NAME
        self._items: list[Reminder] = []
        self._next_id = 1
        self._load()

    def _load(self) -> None:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return
        if not isinstance(raw, dict):
            return
        for item in raw.get("reminders", []):
            try:
                reminder = Reminder.from_dict(item)
            except (KeyError, TypeError, ValueError):
                continue
            if reminder.id >= self._next_id:
                self._next_id = reminder.id + 1
            self._items.append(reminder)

    def _save(self) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        payload = {"reminders": [r.as_dict() for r in self._items]}
        tmp = self.path.with_suffix(".json.tmp")
        tmp.write_text(json.dumps(payload, indent=2), encoding="utf-8")
        tmp.replace(self.path)

    def add(self, text: str, due_at: float, repeat: str = "", now: float | None = None) -> Reminder:
        clean = " ".join(str(text or "").split())
        if not clean or len(clean) > MAX_TEXT_CHARS:
            raise ValueError(f"reminder text must be 1-{MAX_TEXT_CHARS} characters")
        if repeat not in ("", "daily", "weekly"):
            raise ValueError("repeat must be daily, weekly or empty")
        active = [r for r in self._items if not r.done]
        if len(active) >= MAX_REMINDERS:
            raise ValueError(f"at most {MAX_REMINDERS} active reminders are allowed")
        reminder = Reminder(
            id=self._next_id,
            text=clean,
            due_at=float(due_at),
            created_at=time.time() if now is None else now,
            repeat=repeat,
        )
        self._next_id += 1
        self._items.append(reminder)
        self._save()
        return reminder

    def add_phrase(self, text: str, when: str, now: float | None = None) -> Reminder:
        parsed = parse_schedule(when, now)
        if parsed is None:
            raise ValueError(f"do not understand the time {when!r}")
        due, repeat = parsed
        return self.add(text, due, repeat, now)

    def list(self, include_done: bool = False) -> list[Reminder]:
        items = self._items if include_done else [r for r in self._items if not r.done]
        return sorted(items, key=lambda r: (r.done, r.due_at))

    def get(self, reminder_id: int) -> Reminder | None:
        return next((r for r in self._items if r.id == reminder_id), None)

    def remove(self, reminder_id: int) -> bool:
        before = len(self._items)
        self._items = [r for r in self._items if r.id != reminder_id]
        if len(self._items) != before:
            self._save()
            return True
        return False

    def due(self, now: float | None = None) -> list[Reminder]:
        t = time.time() if now is None else now
        return [r for r in self._items if not r.done and r.due_at <= t]

    def mark_fired(self, reminder_id: int, now: float | None = None) -> Reminder | None:
        """Fire a reminder; repeating ones roll forward, one-shots are done."""
        reminder = self.get(reminder_id)
        if reminder is None or reminder.done:
            return None
        if reminder.repeat:
            step = 86400 if reminder.repeat == "daily" else 7 * 86400
            t = time.time() if now is None else now
            due = reminder.due_at
            while due <= t:
                due += step
            index = self._items.index(reminder)
            self._items[index] = Reminder(
                id=reminder.id, text=reminder.text, due_at=due,
                created_at=reminder.created_at, repeat=reminder.repeat,
            )
        else:
            index = self._items.index(reminder)
            self._items[index] = Reminder(
                id=reminder.id, text=reminder.text, due_at=reminder.due_at,
                created_at=reminder.created_at, repeat=reminder.repeat, done=True,
            )
        self._save()
        return self.get(reminder_id)

    def summary(self, now: float | None = None) -> str:
        active = self.list()
        if not active:
            return "No reminders."
        first = active[0]
        return f"{len(active)} reminder(s); next: {first.text} at {format_when(first.due_at, now)}"
