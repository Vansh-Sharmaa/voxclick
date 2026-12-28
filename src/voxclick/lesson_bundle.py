"""Persistent lesson bundles under `<data_dir>/lessons/<id>/lesson.json`."""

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

from .explain_lesson import LessonBeat, LessonState

_SAFE_ID_RE = re.compile(r"[^A-Za-z0-9_-]+")


def _utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


def _sanitize_lesson_id(lesson_id: str | None) -> str:
    cleaned = _SAFE_ID_RE.sub("", str(lesson_id or "").strip())
    return cleaned or uuid.uuid4().hex[:12]


def _atomic_write_json(path: Path, payload: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp = tempfile.mkstemp(prefix=f".{path.name}-", suffix=".tmp", dir=str(path.parent))
    with os.fdopen(fd, "w", encoding="utf-8") as fh:
        json.dump(payload, fh, ensure_ascii=False, indent=2)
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


def lesson_bundle_path(data_dir: str | os.PathLike, lesson_id: str) -> Path:
    """Return `<data_dir>/lessons/<id>/lesson.json` for a sanitized `lesson_id`."""
    lid = _sanitize_lesson_id(lesson_id)
    return Path(data_dir) / "lessons" / lid / "lesson.json"


def _serialize_state(state: LessonState | dict[str, Any], lesson_id: str) -> dict[str, Any]:
    if isinstance(state, LessonState):
        beats = [{"lines": list(b.lines), "say": b.say} for b in state.beats]
        return {
            "version": 1,
            "id": lesson_id,
            "token": state.token or lesson_id,
            "title": state.title,
            "beats": beats,
            "applied": state.applied,
            "speed": state.speed,
            "paused": state.paused,
            "revision": state.revision,
            "threejs_code": state.threejs_code,
            "threejs_say": state.threejs_say,
            "manim_status": state.manim_status,
            "manim_video": state.manim_video,
            "manim_say": state.manim_say,
            "saved_at": _utc_now(),
        }

    raw_beats = state.get("beats") or []
    beats_out: list[dict[str, Any]] = []
    for item in raw_beats:
        if isinstance(item, LessonBeat):
            beats_out.append({"lines": list(item.lines), "say": item.say})
        elif isinstance(item, dict):
            beats_out.append(
                {
                    "lines": [str(x) for x in (item.get("lines") or [])],
                    "say": str(item.get("say") or ""),
                }
            )
    return {
        "version": int(state.get("version") or 1),
        "id": lesson_id,
        "token": str(state.get("token") or lesson_id),
        "title": str(state.get("title") or ""),
        "beats": beats_out,
        "applied": int(state.get("applied") or 0),
        "speed": float(state.get("speed") or 1.0),
        "paused": bool(state.get("paused") or False),
        "revision": int(state.get("revision") or 0),
        "threejs_code": str(state.get("threejs_code") or ""),
        "threejs_say": str(state.get("threejs_say") or ""),
        "manim_status": str(state.get("manim_status") or ""),
        "manim_video": str(state.get("manim_video") or ""),
        "manim_say": str(state.get("manim_say") or ""),
        "saved_at": _utc_now(),
    }


def lesson_state_from_bundle(bundle: dict[str, Any]) -> LessonState:
    """Reconstruct a `LessonState` from a loaded lesson bundle dict."""
    beats: list[LessonBeat] = []
    for item in bundle.get("beats") or []:
        if isinstance(item, dict):
            lines = tuple(str(x)[:400] for x in (item.get("lines") or []))
            say = str(item.get("say") or "")[:600]
            beats.append(LessonBeat(lines=lines, say=say))
    return LessonState(
        token=str(bundle.get("token") or bundle.get("id") or ""),
        title=str(bundle.get("title") or "")[:160],
        beats=beats,
        applied=int(bundle.get("applied") or 0),
        speed=float(bundle.get("speed") or 1.0),
        paused=bool(bundle.get("paused") or False),
        revision=int(bundle.get("revision") or 0),
        threejs_code=str(bundle.get("threejs_code") or ""),
        threejs_say=str(bundle.get("threejs_say") or "")[:600],
        manim_status=str(bundle.get("manim_status") or "")[:160],
        manim_video=str(bundle.get("manim_video") or ""),
        manim_say=str(bundle.get("manim_say") or "")[:600],
    )


def save_lesson_bundle(
    data_dir: str | os.PathLike,
    state: LessonState | dict[str, Any],
    *,
    lesson_id: str | None = None,
) -> Path:
    """Save a lesson bundle to `<data_dir>/lessons/<id>/lesson.json`."""
    raw_id = lesson_id
    if not raw_id:
        if isinstance(state, LessonState):
            raw_id = state.token
        else:
            raw_id = str(state.get("id") or state.get("token") or "")
    lid = _sanitize_lesson_id(raw_id)
    path = lesson_bundle_path(data_dir, lid)
    payload = _serialize_state(state, lid)
    _atomic_write_json(path, payload)
    return path


def load_lesson_bundle(
    data_dir: str | os.PathLike,
    lesson_id: str,
) -> dict[str, Any] | None:
    """Load a lesson bundle from `<data_dir>/lessons/<id>/lesson.json`, or None."""
    path = lesson_bundle_path(data_dir, lesson_id)
    try:
        raw = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    if not isinstance(raw, dict):
        return None
    return raw


def list_lesson_bundles(data_dir: str | os.PathLike) -> list[dict[str, Any]]:
    """List saved lesson bundles under `<data_dir>/lessons/` newest-first."""
    lessons_dir = Path(data_dir) / "lessons"
    if not lessons_dir.is_dir():
        return []
    entries: list[dict[str, Any]] = []
    for sub in lessons_dir.iterdir():
        if not sub.is_dir():
            continue
        bundle_file = sub / "lesson.json"
        if not bundle_file.is_file():
            continue
        try:
            raw = json.loads(bundle_file.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            continue
        if not isinstance(raw, dict):
            continue
        beats = raw.get("beats") if isinstance(raw.get("beats"), list) else []
        entries.append(
            {
                "id": str(raw.get("id") or sub.name),
                "token": str(raw.get("token") or raw.get("id") or sub.name),
                "title": str(raw.get("title") or ""),
                "beats_count": len(beats),
                "saved_at": str(raw.get("saved_at") or ""),
                "path": str(bundle_file),
            }
        )
    entries.sort(key=lambda item: item.get("saved_at") or "", reverse=True)
    return entries
