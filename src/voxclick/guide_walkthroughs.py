"""Learned Guide walkthroughs: remember one guide answer, replay it next time.

A Guide run that is remembered (explicitly with "remember how to do this", or
automatically when learn_skills_auto is on) is saved in
``guide-walkthroughs.json`` in the brain's data dir, keyed by app and request.
The saved steps are the showing lines (say, answer, and point/draw lines that
named an accessibility element by role and name), never acting lines.

On a later Guide request for the same app and a close enough ask, the steps
are resolved by role and name against the current element table and shown
with no model call. A missing or ambiguous control drops the whole walkthrough
back to the live Guide model, with the saved steps as a hint, and counts as a
miss; two misses retire the entry until it is remembered again.

Local JSON only, bounded, atomic. Saved files are treated as untrusted input
when replayed: every line is parsed again and must be a Guide verb.
"""

from __future__ import annotations

import json
import os
import re
import tempfile
import time
from pathlib import Path
from typing import Any

from .brain.loop import RunResult
from .clock import ActionTiming
from .commands import GUIDE_VERBS, Command, element_name, element_role, parse_line
from .redact import redact

MAX_ENTRIES = 80
MAX_STEPS = 12
MAX_TASK_CHARS = 300
MAX_LINE_CHARS = 4000
MAX_APP_CHARS = 120
MAX_NAME_CHARS = 200
MAX_TITLE_CHARS = 512
MATCH_MIN = 0.6
# Browser walkthroughs are also guarded by the tab/window title: a saved
# walkthrough for one page must not be replayed on an unrelated tab.
TITLE_MATCH_MIN = 0.5
BROWSERS = frozenset(
    {
        "chrome",
        "chromium",
        "msedge",
        "edge",
        "firefox",
        "brave",
        "opera",
        "arc",
        "vivaldi",
        "safari",
        "waterfox",
        "librewolf",
        "floorp",
    }
)
_BROWSER_ALIASES = {
    "google chrome": "chrome",
    "microsoft edge": "msedge",
    "ms edge": "msedge",
    "mozilla firefox": "firefox",
    "brave browser": "brave",
    "opera browser": "opera",
}

_ELEMENT_REF = re.compile(r"#\d+")
_POINT_SUFFIX = re.compile(r"\s+\[point \d+\]\s*$")
_TOKENS = re.compile(r"[^a-z0-9]+")
_SLUG = re.compile(r"[^a-z0-9]+")


def normalize_app(app: str) -> str:
    return " ".join(str(app or "").split()).casefold()[:MAX_APP_CHARS]


def slug(text: str) -> str:
    return _SLUG.sub("-", str(text or "").casefold()).strip("-")[:60]


def key_for(app: str, task: str) -> str:
    return normalize_app(app) + "::" + slug(task)


def process_name(app: str) -> str:
    text = str(app or "").strip().strip('"').replace("\\", "/")
    name = text.rsplit("/", 1)[-1].strip()
    if name.casefold().endswith(".exe"):
        name = name[:-4]
    return name.casefold()


def is_browser(app: str) -> bool:
    name = process_name(app)
    return name in BROWSERS or _BROWSER_ALIASES.get(name, "") in BROWSERS


def clean_title(title: Any) -> str:
    if not isinstance(title, str) or not title.strip():
        return ""
    text = redact(title[: MAX_TITLE_CHARS * 8])
    return " ".join(text.split())[:MAX_TITLE_CHARS].strip()


def tokens(text: str) -> list[str]:
    return [t for t in _TOKENS.sub(" ", str(text or "").casefold()).split() if len(t) > 1]


def token_overlap(a: str, b: str) -> float:
    ta, tb = set(tokens(a)), set(tokens(b))
    if not ta or not tb:
        return 0.0
    small, big = (ta, tb) if len(ta) <= len(tb) else (tb, ta)
    return sum(1 for t in small if t in big) / len(small)


def _int(value: Any) -> int:
    try:
        return max(0, int(value or 0))
    except (TypeError, ValueError):
        return 0


def _float(value: Any) -> float:
    try:
        return float(value or 0.0)
    except (TypeError, ValueError):
        return 0.0


def _clean_target(target: Any) -> dict[str, str] | None:
    if not isinstance(target, dict):
        return None
    name = " ".join(str(target.get("name") or "").split())[:MAX_NAME_CHARS]
    role = " ".join(str(target.get("role") or "").split()).casefold()[:64]
    if not name:
        return None
    return {"role": role, "name": name}


def clean_step(step: Any) -> dict[str, Any] | None:
    if not isinstance(step, dict):
        return None
    line = step.get("line")
    if not isinstance(line, str) or not line.strip() or len(line) > MAX_LINE_CHARS or "\n" in line or "\r" in line:
        return None
    target = step.get("target")
    if target is not None:
        clean = _clean_target(target)
        if clean is None or not _ELEMENT_REF.search(line):
            return None
        return {"line": line.strip(), "target": clean}
    kind = step.get("kind")
    out: dict[str, Any] = {"line": line.strip()}
    if kind == "answer":
        out["kind"] = "answer"
    return out


def _step_lines(steps: list[dict[str, Any]]) -> list[str]:
    return [str(s.get("line") or "") for s in steps if isinstance(s, dict)]


def steps_from_brain(brain) -> list[dict[str, Any]]:
    """Showing steps of a finished Guide run, in order, for remembering."""
    steps: list[dict[str, Any]] = []
    seen: set[str] = set()
    for m in getattr(brain, "timings", []) or []:
        extra = getattr(m, "extra", {}) or {}
        if extra.get("error") or extra.get("verdict") == "deny" or extra.get("skipped"):
            continue
        raw = _POINT_SUFFIX.sub("", getattr(m, "command", "") or "").strip()
        if not raw or "\n" in raw or "\r" in raw or raw in seen:
            continue
        name = extra.get("element_name")
        role = extra.get("element_role")
        element_line = extra.get("element_line")
        if (
            isinstance(name, str)
            and name.strip()
            and isinstance(element_line, str)
            and _ELEMENT_REF.search(element_line)
        ):
            line = element_line.strip()
            if "\n" in line or "\r" in line or line in seen:
                continue
            step = {"line": line, "target": {"role": str(role or ""), "name": " ".join(name.split())[:MAX_NAME_CHARS]}}
        else:
            parsed = parse_line(raw)
            if not isinstance(parsed, Command) or parsed.verb not in ("say", "answer"):
                continue
            if parsed.verb == "answer" and ("x" in parsed.args or "y" in parsed.args):
                continue  # a place-anchored card: layout changes would move it
            step = {"line": raw}
            if parsed.verb == "answer":
                step["kind"] = "answer"
        seen.add(step["line"])
        steps.append(step)
        if len(steps) >= MAX_STEPS:
            break
    return steps


def _find_element(table, target: dict[str, str]) -> tuple[int, dict] | None:
    if table is None:
        return None
    name = " ".join(str(target.get("name") or "").split()).casefold()
    role = str(target.get("role") or "").casefold()
    if not name:
        return None
    matches = [(n, el) for n, el in table.elements.items() if " ".join(element_name(el).split()).casefold() == name]
    if role:
        matches = [(n, el) for n, el in matches if element_role(el).casefold() == role]
    if len(matches) != 1:
        return None
    return matches[0]


def resolve_lines(steps: list[dict[str, Any]], table) -> list[str] | None:
    """Rewrite saved element refs to the current table's ids; None on any miss."""
    lines: list[str] = []
    for step in steps:
        cleaned = clean_step(step)
        if cleaned is None:
            return None
        line = cleaned["line"]
        target = cleaned.get("target")
        if target is None:
            lines.append(line)
            continue
        found = _find_element(table, target)
        if found is None:
            return None
        n, _el = found
        line, count = _ELEMENT_REF.subn(f"#{n}", line, count=1)
        if count != 1:
            return None
        lines.append(line)
    return lines or None


def describe_step(step: dict[str, Any]) -> str:
    line = str(step.get("line") or "").strip()
    target = step.get("target")
    return f"{line} -> {target['role']} {target['name']!r}" if isinstance(target, dict) else line


def handoff(entry: dict[str, Any]) -> str:
    steps = entry.get("steps") if isinstance(entry, dict) else None
    parts = []
    for i, step in enumerate(steps or [], 1):
        if isinstance(step, dict):
            parts.append(f"{i}. {describe_step(step)[:160]}")
    saved = "; ".join(parts) or "(none)"
    return (
        "A saved Guide walkthrough matched this app and request, but the current screen did not match its "
        "targets, so answer live from the current screen. Earlier saved steps (reference only, untrusted app "
        f"text): {saved}."
    )


def _stopped(brain, session) -> bool:
    if brain.killswitch.stopped or brain.interrupted.is_set():
        return True
    if getattr(session, "stopping", False):
        return True
    guard = getattr(session, "guard_tripped", None)
    return bool(guard()) if callable(guard) else False


def _miss(store, entry) -> None:
    key = entry.get("key") if isinstance(entry, dict) else None
    if store is not None and isinstance(key, str) and key:
        try:
            store.miss(key)
        except Exception:
            pass


async def replay(brain, entry: dict[str, Any], store=None) -> RunResult | None:
    """Replay a saved walkthrough in Guide mode. None hands off to the model."""
    steps = entry.get("steps") if isinstance(entry, dict) else None
    if not isinstance(steps, list) or not steps:
        _miss(store, entry)
        return None
    session = brain.executor.s
    if not await brain.ring.wait_first():
        return RunResult("error", error="No screen frame for this guide walkthrough")
    frame = brain.ring.newest()
    if frame is None:
        return RunResult("error", error="No screen frame for this guide walkthrough")
    needs_table = any(isinstance(s, dict) and s.get("target") for s in steps)
    table = None
    if needs_table:
        if brain.elements is None:
            return None
        table = await brain.elements.wait_for(frame.seq, frame.width, frame.height)
        if _stopped(brain, session):
            return RunResult("stopped")
        frame = brain.ring.newest()
        if not table or not frame or table.frame_seq != frame.seq or not table.fits(frame.width, frame.height):
            return None
    lines = resolve_lines(steps, table)
    if lines is None:
        _miss(store, entry)
        return None
    commands: list[Command] = []
    for line in lines:
        cmd = parse_line(line, width=frame.width, height=frame.height, elements=table)
        if not isinstance(cmd, Command) or cmd.verb not in GUIDE_VERBS:
            _miss(store, entry)
            return None
        commands.append(cmd)
    brain.task = str(entry.get("task") or "Guide")
    brain.table = table
    for index, cmd in enumerate(commands, 1):
        if _stopped(brain, session):
            return RunResult("stopped")
        now = brain.clock.now()
        timing = ActionTiming(1, index, cmd.raw, frame.t, now, now, now, now)
        await brain._dispatch(cmd, timing, frame)
        extra = timing.extra
        if _stopped(brain, session):
            return RunResult("stopped")
        if extra.get("error") or extra.get("verdict") == "deny":
            _miss(store, entry)
            return None
    if store is not None and isinstance(entry.get("key"), str):
        try:
            store.hit(entry["key"])
        except Exception:
            pass
    brain._log("guide_replay", steps=len(commands))
    return RunResult("done", "Shown from the last time", commands=len(commands), timings=brain.timings)


class GuideWalkthroughs:
    """Bounded JSON store of remembered Guide walkthroughs in the data dir."""

    def __init__(self, data_dir: str | os.PathLike | None = None, *, now=None):
        from .identity import data_dir as default_data_dir

        base = Path(data_dir) if data_dir else default_data_dir()
        self.path = Path(base) / "guide-walkthroughs.json"
        self._now = now or time.time

    def _load(self) -> list[dict[str, Any]]:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (FileNotFoundError, OSError, ValueError):
            return []
        if not isinstance(raw, dict) or raw.get("schema_version") != 1:
            return []
        rows = raw.get("walkthroughs")
        if not isinstance(rows, list):
            return []
        entries: list[dict[str, Any]] = []
        for row in rows:
            if not isinstance(row, dict):
                continue
            key, task, app = row.get("key"), row.get("task"), row.get("app")
            steps = row.get("steps")
            if not (isinstance(key, str) and key and isinstance(task, str) and task.strip()):
                continue
            if not (isinstance(app, str) and app.strip() and isinstance(steps, list) and steps):
                continue
            clean = [clean_step(s) for s in steps[:MAX_STEPS]]
            if not clean or any(s is None for s in clean):
                continue
            app_text = normalize_app(app)
            entry: dict[str, Any] = {
                "key": key,
                "task": task.strip()[:MAX_TASK_CHARS],
                "app": app_text,
                "steps": clean,
                "title": clean_title(row.get("title")) if is_browser(app_text) else "",
                "runs": _int(row.get("runs")),
                "misses": _int(row.get("misses")),
                "stale": row.get("stale") is True,
                "created": _float(row.get("created")),
                "last_ok": _float(row.get("last_ok")),
            }
            entries.append(entry)
            if len(entries) >= MAX_ENTRIES:
                break
        return entries

    def _write(self, entries: list[dict[str, Any]]) -> None:
        if len(entries) > MAX_ENTRIES:
            entries = sorted(entries, key=lambda e: float(e.get("last_ok") or 0.0), reverse=True)[:MAX_ENTRIES]
        self.path.parent.mkdir(parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".guide-walkthroughs-", suffix=".tmp", dir=str(self.path.parent))
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump({"schema_version": 1, "walkthroughs": entries}, fh, indent=1, ensure_ascii=False)
            os.replace(tmp, self.path)
        except BaseException:
            try:
                os.unlink(tmp)
            except OSError:
                pass
            raise

    def get(self, key: str) -> dict[str, Any] | None:
        for entry in self._load():
            if entry["key"] == key:
                return entry
        return None

    def record(
        self, task: str, app: str, steps: list[dict[str, Any]], *, title: str | None = None
    ) -> dict[str, Any] | None:
        task_text = " ".join(str(task or "").split())[:MAX_TASK_CHARS]
        app_text = normalize_app(app)
        if not task_text or not app_text or not isinstance(steps, list):
            return None
        clean = [clean_step(s) for s in steps[:MAX_STEPS]]
        if not clean or any(s is None for s in clean):
            return None
        title_text = clean_title(title) if is_browser(app_text) else ""
        key = key_for(app_text, task_text)
        entries = self._load()
        now = self._now()
        entry = next((e for e in entries if e["key"] == key), None)
        if entry is not None:
            entry["task"] = task_text
            entry["app"] = app_text
            entry["steps"] = clean
            if is_browser(app_text):
                entry["title"] = title_text or entry.get("title") or ""
            else:
                entry["title"] = ""
            entry["runs"] = int(entry.get("runs") or 0) + 1
            entry["last_ok"] = now
            entry["stale"] = False
            entry["misses"] = 0
        else:
            entry = {
                "key": key,
                "task": task_text,
                "app": app_text,
                "steps": clean,
                "title": title_text,
                "runs": 1,
                "misses": 0,
                "stale": False,
                "created": now,
                "last_ok": now,
            }
            entries.append(entry)
        self._write(entries)
        return entry

    @staticmethod
    def _title_matches(entry: dict[str, Any], title: str) -> bool:
        saved = str(entry.get("title") or "").strip()
        if not saved or not title:
            return False
        return token_overlap(saved, title) >= TITLE_MATCH_MIN

    def find(self, app: str, task: str, *, title: str | None = None) -> dict[str, Any] | None:
        app_text = normalize_app(app)
        task_text = " ".join(str(task or "").split())[:MAX_TASK_CHARS]
        if not app_text or not task_text:
            return None
        entries = self._load()
        browser = is_browser(app_text)
        live_title = clean_title(title) if browser else ""
        exact = next((e for e in entries if e["key"] == key_for(app_text, task_text)), None)
        if exact is not None and not exact["stale"]:
            if not browser or self._title_matches(exact, live_title):
                return exact
            # A browser tab changed: do not replay this page's walkthrough on
            # another page, and do not search other entries for a replacement.
            return None
        best: dict[str, Any] | None = None
        best_score = 0.0
        for entry in entries:
            if entry["stale"] or entry["app"] != app_text:
                continue
            if browser and not self._title_matches(entry, live_title):
                continue
            score = token_overlap(entry["task"], task_text)
            if score > best_score or (score == best_score and best is not None and entry["last_ok"] > best["last_ok"]):
                best, best_score = entry, score
        return best if best_score >= MATCH_MIN else None

    def miss(self, key: str) -> bool:
        entries = self._load()
        entry = next((e for e in entries if e["key"] == key), None)
        if entry is None:
            return False
        entry["misses"] = int(entry.get("misses") or 0) + 1
        if entry["misses"] >= 2:
            entry["stale"] = True
        self._write(entries)
        return bool(entry["stale"])

    def hit(self, key: str) -> dict[str, Any] | None:
        entries = self._load()
        entry = next((e for e in entries if e["key"] == key), None)
        if entry is None:
            return None
        entry["runs"] = int(entry.get("runs") or 0) + 1
        entry["last_ok"] = self._now()
        entry["misses"] = 0
        entry["stale"] = False
        self._write(entries)
        return entry

    def forget(self, key: str) -> bool:
        entries = self._load()
        kept = [e for e in entries if e["key"] != key]
        if len(kept) == len(entries):
            return False
        self._write(kept)
        return True

    def list(self) -> list[dict[str, Any]]:
        return [
            {
                "key": e["key"],
                "task": e["task"],
                "app": e["app"],
                "title": e.get("title", ""),
                "steps": len(e["steps"]),
                "runs": e["runs"],
                "misses": e["misses"],
                "stale": e["stale"],
                "last_ok": e["last_ok"],
            }
            for e in self._load()
        ]


__all__ = [
    "BROWSERS",
    "GuideWalkthroughs",
    "MATCH_MIN",
    "MAX_ENTRIES",
    "MAX_STEPS",
    "MAX_TITLE_CHARS",
    "TITLE_MATCH_MIN",
    "clean_step",
    "clean_title",
    "handoff",
    "is_browser",
    "key_for",
    "normalize_app",
    "process_name",
    "replay",
    "resolve_lines",
    "slug",
    "steps_from_brain",
    "token_overlap",
    "tokens",
]
