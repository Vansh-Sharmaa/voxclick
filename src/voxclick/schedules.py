"""Reminders and scheduled tasks (P1-3).

A small JSON store in the user's data directory plus a natural-language time
parser. No database, no daemon of its own: the app session ticks it, and the
CLI can list or add reminders while the app is closed.
"""

from __future__ import annotations

import json
import os
import re
import time
from contextlib import contextmanager
from dataclasses import dataclass, replace
import calendar
from datetime import datetime, timedelta
from pathlib import Path
from typing import Any, Iterator

MAX_REMINDERS = 200
MAX_TEXT_CHARS = 300
MAX_INSTRUCTION_CHARS = 600
STORE_NAME = "schedules.json"
MISSED_AFTER_S = 300.0  # due longer ago than this counts as missed (app was closed)
_WEEKDAYS = {
    "monday": 0, "tuesday": 1, "wednesday": 2, "thursday": 3,
    "friday": 4, "saturday": 5, "sunday": 6,
}
_PERIOD_DEFAULTS = {"morning": "8", "afternoon": "14", "evening": "18", "night": "21"}
_KINDS = ("reminder", "task")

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
    repeat: str = ""  # "", "daily", "weekly", "weekdays"
    done: bool = False
    kind: str = "reminder"  # "reminder" | "task"
    instruction: str = ""  # task: what to ask the brain at due time
    last_run_at: float = 0.0
    last_result: str = ""
    anchor_day: int = 0  # monthly: original day of month (31 survives February)
    paused: bool = False
    last_run_id: str = ""
    last_status: str = ""  # "done" | "failed" | "cancelled" | "asked" | "missed" | ""
    last_error: str = ""

    def as_dict(self) -> dict[str, Any]:
        return {
            "id": self.id,
            "text": self.text,
            "due_at": self.due_at,
            "created_at": self.created_at,
            "repeat": self.repeat,
            "done": self.done,
            "kind": self.kind,
            "instruction": self.instruction,
            "last_run_at": self.last_run_at,
            "last_result": self.last_result,
            "anchor_day": self.anchor_day,
            "paused": self.paused,
            "last_run_id": self.last_run_id,
            "last_status": self.last_status,
            "last_error": self.last_error,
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
            kind=str(data.get("kind") or "reminder"),
            instruction=str(data.get("instruction") or ""),
            last_run_at=float(data.get("last_run_at") or 0.0),
            last_result=str(data.get("last_result") or ""),
            anchor_day=int(data.get("anchor_day") or 0),
            paused=bool(data.get("paused", False)),
            last_run_id=str(data.get("last_run_id") or ""),
            last_status=str(data.get("last_status") or ""),
            last_error=str(data.get("last_error") or ""),
        )


def _parse_clock(phrase: str) -> tuple[int, int] | None:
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
    return hour, minute


def _month_add(dt: datetime, months: int, anchor_day: int) -> datetime:
    total = dt.year * 12 + (dt.month - 1) + months
    year, month = divmod(total, 12)
    month += 1
    day = min(anchor_day, calendar.monthrange(year, month)[1])
    return dt.replace(year=year, month=month, day=day)


def _cron_set(field: str, low: int, high: int) -> set[int] | None:
    """Parse one cron field into values; None when the field is invalid."""
    values: set[int] = set()
    for part in field.split(","):
        part = part.strip()
        if not part:
            return None
        step = 1
        base = part
        if "/" in part:
            base, _, step_text = part.partition("/")
            try:
                step = int(step_text)
            except ValueError:
                return None
            if step <= 0:
                return None
        if base in ("*", "?"):
            start, end = low, high
        elif "-" in base:
            a, _, b = base.partition("-")
            try:
                start, end = int(a), int(b)
            except ValueError:
                return None
        else:
            try:
                start = end = int(base)
            except ValueError:
                return None
        if start > end or start < low or end > high:
            return None
        values.update(range(start, end + 1, step))
    return values or None


def parse_cron(expr: str) -> dict[str, object] | None:
    """Parse a five-field cron expression (minute hour day month weekday)."""
    fields = " ".join(str(expr or "").split()).split(" ")
    if len(fields) != 5:
        return None
    minute = _cron_set(fields[0], 0, 59)
    hour = _cron_set(fields[1], 0, 23)
    dom = _cron_set(fields[2], 1, 31)
    month = _cron_set(fields[3], 1, 12)
    dow = _cron_set(fields[4], 0, 7)
    if minute is None or hour is None or dom is None or month is None or dow is None:
        return None
    if 7 in dow:
        dow = (dow - {7}) | {0}
    return {
        "minute": minute,
        "hour": hour,
        "dom": dom,
        "month": month,
        "dow": dow,
        "dom_any": fields[2] in ("*", "?"),
        "dow_any": fields[4] in ("*", "?"),
    }


def next_cron(expr: str, now: float) -> float | None:
    """The first local minute after `now` matching a five-field cron."""
    parsed = parse_cron(expr)
    if parsed is None:
        return None
    local = datetime.fromtimestamp(now)
    start_date = local.date()
    # Weekdays in cron: 0 is Sunday, 6 Saturday; Python: 0 Monday, 6 Sunday.
    def cron_dow(dt: datetime) -> int:
        return (dt.weekday() + 1) % 7

    for day_offset in range(0, 366 * 8):
        day = start_date + timedelta(days=day_offset)
        dt_day = datetime(day.year, day.month, day.day)
        if day.month not in parsed["month"]:
            continue
        dom_ok = day.day in parsed["dom"]
        dow_ok = cron_dow(dt_day) in parsed["dow"]
        if parsed["dom_any"] and parsed["dow_any"]:
            day_ok = True
        elif parsed["dom_any"]:
            day_ok = dow_ok
        elif parsed["dow_any"]:
            day_ok = dom_ok
        else:
            day_ok = dom_ok or dow_ok
        if not day_ok:
            continue
        for hour in sorted(parsed["hour"]):
            for minute in sorted(parsed["minute"]):
                when = datetime(day.year, day.month, day.day, hour, minute)
                if when.timestamp() > now:
                    return when.timestamp()
    return None


def _valid_repeat(repeat: str) -> bool:
    if repeat in ("", "daily", "weekly", "weekdays", "monthly"):
        return True
    return repeat.startswith("cron ") and parse_cron(repeat[5:]) is not None


def parse_schedule(when: str, now: float | None = None) -> tuple[float, str] | None:
    """Turn "in 5 minutes", "at 6", "tomorrow at 9", "every day at 8",
    "every weekday at 8", "every morning at 8" into ``(epoch seconds, repeat)``.
    Returns None when the phrase is not a time.
    """
    now = time.time() if now is None else now
    from .brain.numbers import normalize_schedule_phrase

    phrase = normalize_schedule_phrase(when)
    if not phrase:
        return None
    if phrase.startswith("daily "):
        phrase = "every day " + phrase[6:]
    elif phrase.startswith("weekdays "):
        phrase = "every weekday " + phrase[9:]
    elif phrase.startswith("weekly "):
        phrase = "every week " + phrase[7:]
    local = datetime.fromtimestamp(now)
    cron_match = re.match(r"^(?:every\s+)?cron\s+(.+)$", phrase)
    if cron_match:
        expr = " ".join(cron_match.group(1).split())
        due = next_cron(expr, now)
        return (due, "cron " + expr) if due is not None else None
    month_match = re.match(
        r"^every month(?:\s+on\s+(?:the\s+)?(\d{1,2})(?:st|nd|rd|th)?)?(?:\s+at\s+(.+))?$",
        phrase,
    )
    if month_match:
        day = int(month_match.group(1)) if month_match.group(1) else local.day
        if not 1 <= day <= 31:
            return None
        at = (month_match.group(2) or "9").strip()
        clock = _parse_clock("at " + at if not at.startswith("at ") else at)
        if clock is None:
            return None
        hour, minute = clock
        anchor = min(day, calendar.monthrange(local.year, local.month)[1])
        due = datetime(local.year, local.month, anchor, hour, minute)
        while due <= local:
            due = _month_add(due, 1, day)
        return due.timestamp(), "monthly"
    if phrase.startswith("every "):
        rest = phrase[len("every "):].strip()
        interval_m = re.match(
            r"^(?:(\d+)\s+)?(min|mins|minute|minutes|m|hr|hrs|hour|hours|h)$",
            rest,
        )
        if interval_m:
            count = int(interval_m.group(1) or 1)
            unit = interval_m.group(2)
            if count <= 0:
                return None
            if unit in ("min", "mins", "minute", "minutes", "m"):
                if count >= 60:
                    hours = max(1, count // 60)
                    expr = f"{local.minute} */{hours} * * *" if hours > 1 else f"{local.minute} * * * *"
                else:
                    expr = "* * * * *" if count == 1 else f"*/{count} * * * *"
            else:
                if count > 23:
                    return None
                expr = f"{local.minute} * * * *" if count == 1 else f"{local.minute} */{count} * * *"
            due = next_cron(expr, now)
            return (due, "cron " + expr) if due is not None else None
        m = re.match(r"^([a-z]+)(?:\s+at\s+(.+))?$", rest)
        if not m:
            return None
        word, at = m.group(1), (m.group(2) or "").strip()
        repeat = "daily"
        target_weekday: int | None = None
        weekdays_only = False
        if word == "day":
            pass
        elif word == "week":
            repeat = "weekly"
        elif word in ("weekday", "weekdays"):
            repeat = "weekdays"
            weekdays_only = True
        elif word in _PERIOD_DEFAULTS:
            repeat = "daily"
            at = at or _PERIOD_DEFAULTS[word]
        elif word in _WEEKDAYS:
            repeat = "weekly"
            target_weekday = _WEEKDAYS[word]
        else:
            return None
        clock = _parse_clock("at " + at if at and not at.startswith("at ") else at)
        if clock is None:
            return None
        hour, minute = clock
        due = datetime(local.year, local.month, local.day, hour, minute)
        if target_weekday is not None:
            for _ in range(14):
                if due > local and due.weekday() == target_weekday:
                    break
                due += timedelta(days=1)
            else:
                return None
        elif weekdays_only:
            for _ in range(14):
                if due > local and due.weekday() < 5:
                    break
                due += timedelta(days=1)
            else:
                return None
        elif due <= local:
            due += timedelta(days=1)  # a bare "at 6" always means the next 6 o'clock
        return due.timestamp(), repeat

    relative = re.match(r"^in\s+(\d+(?:\.\d+)?)\s*([a-z]+)$", phrase)
    if relative and relative.group(2) in _UNITS:
        return now + float(relative.group(1)) * _UNITS[relative.group(2)], ""
    # "in 2 days at 9:30" (what "parso at 9:30" becomes): the day offset, then the clock.
    relative_at = re.match(r"^in\s+(\d+(?:\.\d+)?)\s*([a-z]+)\s+at\s+(.+)$", phrase)
    if relative_at and relative_at.group(2) in _UNITS:
        base = datetime.fromtimestamp(now + float(relative_at.group(1)) * _UNITS[relative_at.group(2)])
        clock = _parse_clock("at " + relative_at.group(3))
        if clock is None:
            return None
        due = base.replace(hour=clock[0], minute=clock[1], second=0, microsecond=0)
        return due.timestamp(), ""

    offset = 0
    if phrase.startswith("tomorrow "):
        offset, phrase = 1, phrase[len("tomorrow "):]
    elif phrase.startswith("today "):
        phrase = phrase[len("today "):]
    clock = _parse_clock(phrase)
    if clock is None:
        return None
    hour, minute = clock
    due_dt = datetime(local.year, local.month, local.day, hour, minute) + timedelta(days=offset)
    due_ts = due_dt.timestamp()
    if offset == 0 and due_ts <= now:
        due_ts += 86400  # a bare "at 6" always means the next 6 o'clock
    return due_ts, ""


def _next_repeat_due(due_at: float, repeat: str, now: float, anchor_day: int = 0) -> float:
    if repeat.startswith("cron "):
        nxt = next_cron(repeat[5:], max(now, due_at))
        return nxt if nxt is not None else due_at
    if repeat == "monthly":
        anchor_day = anchor_day or datetime.fromtimestamp(due_at).day
        due = datetime.fromtimestamp(due_at)
        while due.timestamp() <= now:
            due = _month_add(due, 1, anchor_day)
        return due.timestamp()
    if repeat == "daily":
        due = due_at
        while due <= now:
            due += 86400
        return due
    if repeat == "weekly":
        due = due_at
        while due <= now:
            due += 7 * 86400
        return due
    if repeat == "weekdays":
        due = datetime.fromtimestamp(due_at)
        while due.timestamp() <= now or due.weekday() >= 5:
            due += timedelta(days=1)
        return due.timestamp()
    return due_at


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
    """JSON-backed reminder/task schedule store, safe to use from several processes."""

    def __init__(self, path: str | Path | None = None) -> None:
        from .identity import data_dir

        self.path = Path(path) if path else data_dir() / STORE_NAME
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

    def _reload(self) -> None:
        self._items = []
        self._load()

    def _save(self) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        payload = {"reminders": [r.as_dict() for r in self._items]}
        tmp = self.path.with_suffix(".json.tmp")
        tmp.write_text(json.dumps(payload, indent=2), encoding="utf-8")
        tmp.replace(self.path)

    @contextmanager
    def _locked(self) -> Iterator[None]:
        """Cross-process claim lock so two app instances never fire the same run."""
        self.path.parent.mkdir(parents=True, exist_ok=True)
        lock = self.path.with_suffix(self.path.suffix + ".lock")
        acquired = False
        deadline = time.time() + 5.0
        while True:
            try:
                fd = os.open(str(lock), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                os.close(fd)
                acquired = True
                break
            except FileExistsError:
                try:
                    if time.time() - lock.stat().st_mtime > 10.0:
                        lock.unlink(missing_ok=True)
                        continue
                except OSError:
                    pass
                if time.time() >= deadline:
                    break  # never hang the loop; proceed after waiting
                time.sleep(0.02)
            except OSError:
                break
        try:
            yield
        finally:
            if acquired:
                try:
                    lock.unlink(missing_ok=True)
                except OSError:
                    pass

    @staticmethod
    def _clean_text(text: str) -> str:
        clean = " ".join(str(text or "").split())
        if not clean or len(clean) > MAX_TEXT_CHARS:
            raise ValueError(f"reminder text must be 1-{MAX_TEXT_CHARS} characters")
        return clean

    @staticmethod
    def _clean_instruction(instruction: str) -> str:
        clean = " ".join(str(instruction or "").split())
        if len(clean) > MAX_INSTRUCTION_CHARS:
            raise ValueError(f"instruction must be at most {MAX_INSTRUCTION_CHARS} characters")
        return clean

    def add(
        self,
        text: str,
        due_at: float,
        repeat: str = "",
        now: float | None = None,
        *,
        kind: str = "reminder",
        instruction: str = "",
    ) -> Reminder:
        clean = self._clean_text(text)
        if not _valid_repeat(repeat):
            raise ValueError("repeat must be daily, weekly, weekdays, monthly, cron <expr> or empty")
        if kind not in _KINDS:
            raise ValueError("kind must be reminder or task")
        inst = self._clean_instruction(instruction)
        if kind == "task" and not inst:
            inst = clean
        with self._locked():
            self._reload()
            active = [r for r in self._items if not r.done]
            if len(active) >= MAX_REMINDERS:
                raise ValueError(f"at most {MAX_REMINDERS} active reminders are allowed")
            reminder = Reminder(
                id=self._next_id,
                text=clean,
                due_at=float(due_at),
                created_at=time.time() if now is None else now,
                repeat=repeat,
                kind=kind,
                instruction=inst,
                anchor_day=datetime.fromtimestamp(float(due_at)).day if repeat == "monthly" else 0,
            )
            self._next_id += 1
            self._items.append(reminder)
            self._save()
            return reminder

    def add_phrase(
        self,
        text: str,
        when: str,
        now: float | None = None,
        *,
        kind: str = "reminder",
        instruction: str = "",
    ) -> Reminder:
        parsed = parse_schedule(when, now)
        if parsed is None:
            raise ValueError(f"do not understand the time {when!r}")
        due, repeat = parsed
        return self.add(text, due, repeat, now, kind=kind, instruction=instruction)

    def update(
        self,
        reminder_id: int,
        *,
        text: str | None = None,
        when: str | None = None,
        instruction: str | None = None,
        kind: str | None = None,
        now: float | None = None,
    ) -> Reminder | None:
        with self._locked():
            self._reload()
            reminder = self.get(reminder_id)
            if reminder is None:
                return None
            new_text = self._clean_text(text) if text is not None else reminder.text
            new_kind = reminder.kind
            if kind is not None:
                if kind not in _KINDS:
                    raise ValueError("kind must be reminder or task")
                new_kind = kind
            new_instruction = (
                self._clean_instruction(instruction) if instruction is not None else reminder.instruction
            )
            if new_kind == "task" and not new_instruction:
                new_instruction = new_text
            new_due, new_repeat, new_done = reminder.due_at, reminder.repeat, reminder.done
            new_anchor = reminder.anchor_day
            if when is not None:
                parsed = parse_schedule(when, now)
                if parsed is None:
                    raise ValueError(f"do not understand the time {when!r}")
                new_due, new_repeat = parsed
                new_done = False
                new_anchor = datetime.fromtimestamp(new_due).day if new_repeat == "monthly" else 0
            updated = replace(
                reminder,
                text=new_text,
                due_at=new_due,
                repeat=new_repeat,
                done=new_done,
                kind=new_kind,
                instruction=new_instruction,
                anchor_day=new_anchor,
            )
            index = self._items.index(reminder)
            self._items[index] = updated
            self._save()
            return updated

    def list(self, include_done: bool = False) -> list[Reminder]:
        items = self._items if include_done else [r for r in self._items if not r.done]
        return sorted(items, key=lambda r: (r.done, r.due_at))

    def routines(self, include_done: bool = True) -> list[Reminder]:
        items = [r for r in self._items if r.kind == "task" and (include_done or not r.done)]
        return sorted(items, key=lambda r: (r.done, r.paused, r.due_at))

    def pause(self, reminder_id: int) -> Reminder | None:
        with self._locked():
            self._reload()
            reminder = self.get(reminder_id)
            if reminder is None:
                return None
            updated = replace(reminder, paused=True)
            self._items[self._items.index(reminder)] = updated
            self._save()
            return updated

    def resume(self, reminder_id: int, now: float | None = None) -> Reminder | None:
        t = time.time() if now is None else now
        with self._locked():
            self._reload()
            reminder = self.get(reminder_id)
            if reminder is None:
                return None
            due = reminder.due_at
            if reminder.repeat and due <= t - MISSED_AFTER_S:
                due = _next_repeat_due(due, reminder.repeat, t, reminder.anchor_day)
            updated = replace(reminder, paused=False, due_at=due)
            self._items[self._items.index(reminder)] = updated
            self._save()
            return updated

    def claim_now(self, reminder_id: int, now: float | None = None) -> Reminder | None:
        """Atomically claim a routine for immediate 'Run now' execution."""
        t = time.time() if now is None else now
        with self._locked():
            self._reload()
            reminder = self.get(reminder_id)
            if reminder is None:
                return None
            snapshot = reminder
            if reminder.repeat:
                due = _next_repeat_due(reminder.due_at, reminder.repeat, t, reminder.anchor_day) if reminder.due_at <= t else reminder.due_at
                updated = replace(reminder, due_at=due, last_run_at=t)
            else:
                updated = replace(reminder, done=True, last_run_at=t)
            self._items[self._items.index(reminder)] = updated
            self._save()
            return snapshot

    def get(self, reminder_id: int) -> Reminder | None:
        return next((r for r in self._items if r.id == reminder_id), None)

    def remove(self, reminder_id: int) -> bool:
        with self._locked():
            self._reload()
            before = len(self._items)
            self._items = [r for r in self._items if r.id != reminder_id]
            if len(self._items) != before:
                self._save()
                return True
            return False

    def due(self, now: float | None = None) -> list[Reminder]:
        t = time.time() if now is None else now
        return [r for r in self._items if not r.done and not r.paused and r.due_at <= t]

    def _advance(self, reminder: Reminder, now: float) -> Reminder:
        """Claim a due item: repeat rolls forward, one-shot becomes done.

        Callers save before running the item so a crash never fires it twice.
        """
        index = self._items.index(reminder)
        if reminder.repeat:
            due = _next_repeat_due(reminder.due_at, reminder.repeat, now, reminder.anchor_day)
            updated = replace(reminder, due_at=due, last_run_at=now)
        else:
            updated = replace(reminder, done=True, last_run_at=now)
        self._items[index] = updated
        return updated

    def mark_fired(self, reminder_id: int, now: float | None = None) -> Reminder | None:
        """Fire a reminder; repeating ones roll forward, one-shots are done."""
        t = time.time() if now is None else now
        with self._locked():
            self._reload()
            reminder = self.get(reminder_id)
            if reminder is None or reminder.done:
                return None
            self._advance(reminder, t)
            self._save()
            return self.get(reminder_id)

    def claim_due(
        self, now: float | None = None, *, missed_after: float = MISSED_AFTER_S
    ) -> list[tuple[Reminder, bool]]:
        """Atomically claim every due item and advance it BEFORE anything runs.

        Returns ``(snapshot_before_claim, missed)`` pairs. The snapshot's
        due_at is the original due time; the saved store already moved on, so
        a crash or restart cannot fire the same occurrence twice.
        """
        t = time.time() if now is None else now
        with self._locked():
            self._reload()
            due = [r for r in self._items if not r.done and not r.paused and r.due_at <= t]
            if not due:
                return []
            claimed: list[tuple[Reminder, bool]] = []
            for reminder in due:
                missed = (t - reminder.due_at) > missed_after
                claimed.append((reminder, missed))
                self._advance(reminder, t)
            self._save()
            return claimed

    def record_result(
        self,
        reminder_id: int,
        result: str,
        now: float | None = None,
        *,
        run_id: str = "",
        status: str = "",
        error: str = "",
    ) -> Reminder | None:
        from .redact import redact

        t = time.time() if now is None else now
        with self._locked():
            self._reload()
            reminder = self.get(reminder_id)
            if reminder is None:
                return None
            clean_err = " ".join(redact(str(error or "")).split())[:240]
            updated = replace(
                reminder,
                last_run_at=reminder.last_run_at or t,
                last_result=str(result or "")[:500],
                last_run_id=str(run_id or reminder.last_run_id)[:120],
                last_status=str(status or reminder.last_status)[:40],
                last_error=clean_err,
            )
            self._items[self._items.index(reminder)] = updated
            self._save()
            return updated

    def summary(self, now: float | None = None) -> str:
        active = self.list()
        if not active:
            return "No reminders."
        first = active[0]
        return f"{len(active)} reminder(s); next: {first.text} at {format_when(first.due_at, now)}"


def should_notify_routine(response: str, *, kind: str = "routine", is_error: bool = False) -> tuple[bool, str]:
    """Gate routine/reminder outputs through NotificationEvaluator to suppress noise."""
    from .brain.harness import NotificationEvaluator

    decision = NotificationEvaluator().evaluate(response, kind=kind, is_error=is_error)
    return decision.notify, decision.reason
