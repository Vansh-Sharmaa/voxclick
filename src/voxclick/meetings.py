"""Meeting and long-form transcription.

A meeting is a named transcript made of timestamped, speaker-labelled
segments plus free-form session notes. Meetings live in one small JSON file
under the user's data folder so they stay local, are easy to back up, and can
be searched without a database. Long audio is transcribed in fixed windows so
an hour-long recording does not have to fit in one speech-to-text request.
"""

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

MAX_TITLE = 200
MAX_TEXT = 10_000
MAX_NOTES = 500
MAX_MEETINGS = 500
STORE_NAME = "meetings.json"


class MeetingError(ValueError):
    """A meeting operation failed; the message is for the user."""


def _clean(text: str, limit: int, *, allow_empty: bool = False) -> str:
    value = " ".join(str(text or "").split())
    if not value and not allow_empty:
        raise MeetingError("text cannot be blank")
    if len(value) > limit:
        raise MeetingError(f"text must be at most {limit} characters")
    return value


def _default_base() -> Path:
    try:
        from .identity import data_dir

        return data_dir()
    except Exception:
        return Path.home() / ".voxclick"


def _clock(seconds: float) -> str:
    total = max(0, int(round(float(seconds))))
    hours, rem = divmod(total, 3600)
    minutes, secs = divmod(rem, 60)
    return f"{hours:d}:{minutes:02d}:{secs:02d}" if hours else f"{minutes:02d}:{secs:02d}"


class MeetingStore:
    """JSON-backed meeting transcripts, notes and full-text search."""

    def __init__(self, path: str | os.PathLike | None = None) -> None:
        base = Path(path) if path else _default_base() / STORE_NAME
        self.path = base if base.suffix else base / STORE_NAME
        self._meetings: list[dict[str, Any]] = []
        self._load()

    def _load(self) -> None:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return
        items = raw.get("meetings", []) if isinstance(raw, dict) else []
        if isinstance(items, list):
            self._meetings = [m for m in items if isinstance(m, dict) and m.get("id")]

    def _save(self) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        payload = {"version": 1, "meetings": self._meetings}
        fd, tmp = tempfile.mkstemp(prefix=".meetings-", suffix=".tmp", dir=str(self.path.parent))
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(payload, fh, ensure_ascii=False, indent=2)
            os.replace(tmp, self.path)
        except Exception:
            try:
                os.unlink(tmp)
            except OSError:
                pass
            raise

    def _find(self, meeting_id: str) -> dict[str, Any] | None:
        return next((m for m in self._meetings if m.get("id") == meeting_id), None)

    def _require(self, meeting_id: str) -> dict[str, Any]:
        meeting = self._find(meeting_id)
        if meeting is None:
            raise MeetingError(f"no meeting {meeting_id}")
        return meeting

    def create(
        self,
        title: str,
        *,
        started_at: float | None = None,
        speakers: list[str] | None = None,
        tags: list[str] | None = None,
    ) -> dict[str, Any]:
        now = time.time()
        if len(self._meetings) >= MAX_MEETINGS:
            raise MeetingError(f"at most {MAX_MEETINGS} meetings are stored")
        meeting = {
            "id": "mtg_" + uuid.uuid4().hex[:12],
            "title": _clean(title, MAX_TITLE),
            "started_at": float(started_at if started_at is not None else now),
            "ended_at": None,
            "created_at": now,
            "updated_at": now,
            "speakers": [],
            "tags": [],
            "segments": [],
            "notes": [],
        }
        for name in speakers or []:
            self._add_speaker(meeting, name, fail=False)
        for tag in tags or []:
            self._add_tag(meeting, tag, fail=False)
        self._meetings.append(meeting)
        self._save()
        return meeting

    def get(self, meeting_id: str) -> dict[str, Any] | None:
        return self._find(meeting_id)

    def rename(self, meeting_id: str, title: str) -> dict[str, Any]:
        meeting = self._require(meeting_id)
        meeting["title"] = _clean(title, MAX_TITLE)
        meeting["updated_at"] = time.time()
        self._save()
        return meeting

    def delete(self, meeting_id: str) -> bool:
        before = len(self._meetings)
        self._meetings = [m for m in self._meetings if m.get("id") != meeting_id]
        if len(self._meetings) == before:
            return False
        self._save()
        return True

    def end(self, meeting_id: str, ended_at: float | None = None) -> dict[str, Any]:
        meeting = self._require(meeting_id)
        meeting["ended_at"] = float(ended_at if ended_at is not None else time.time())
        meeting["updated_at"] = time.time()
        self._save()
        return meeting

    def _add_speaker(self, meeting: dict[str, Any], name: str, *, fail: bool = True) -> str | None:
        clean = _clean(name, MAX_TITLE, allow_empty=not fail)
        if not clean:
            return None
        if clean not in meeting["speakers"]:
            meeting["speakers"].append(clean)
        return clean

    def add_speaker(self, meeting_id: str, name: str) -> dict[str, Any]:
        meeting = self._require(meeting_id)
        self._add_speaker(meeting, name)
        meeting["updated_at"] = time.time()
        self._save()
        return meeting

    def rename_speaker(self, meeting_id: str, old: str, new: str) -> dict[str, Any]:
        meeting = self._require(meeting_id)
        old_clean = _clean(old, MAX_TITLE)
        new_clean = _clean(new, MAX_TITLE)
        if old_clean not in meeting["speakers"]:
            raise MeetingError(f"no speaker {old_clean!r}")
        meeting["speakers"] = [new_clean if s == old_clean else s for s in meeting["speakers"]]
        for seg in meeting["segments"]:
            if seg.get("speaker") == old_clean:
                seg["speaker"] = new_clean
        meeting["updated_at"] = time.time()
        self._save()
        return meeting

    def _add_tag(self, meeting: dict[str, Any], tag: str, *, fail: bool = True) -> str | None:
        clean = _clean(tag, 60, allow_empty=not fail)
        if not clean:
            return None
        if clean not in meeting["tags"]:
            meeting["tags"].append(clean)
        return clean

    def add_tag(self, meeting_id: str, tag: str) -> dict[str, Any]:
        meeting = self._require(meeting_id)
        self._add_tag(meeting, tag)
        meeting["updated_at"] = time.time()
        self._save()
        return meeting

    def append_segment(
        self,
        meeting_id: str,
        text: str,
        *,
        start: float = 0.0,
        end: float | None = None,
        speaker: str = "",
    ) -> dict[str, Any]:
        meeting = self._require(meeting_id)
        clean = _clean(text, MAX_TEXT)
        if start < 0:
            raise MeetingError("segment start cannot be negative")
        stop = float(end if end is not None else start)
        if stop < start:
            raise MeetingError("segment end cannot be before its start")
        label = _clean(speaker, MAX_TITLE, allow_empty=True) or "Speaker 1"
        self._add_speaker(meeting, label)
        segment = {
            "id": "seg_" + uuid.uuid4().hex[:10],
            "start": float(start),
            "end": stop,
            "speaker": label,
            "text": clean,
            "at": time.time(),
        }
        meeting["segments"].append(segment)
        meeting["updated_at"] = segment["at"]
        self._save()
        return segment

    def add_note(self, meeting_id: str, text: str, *, author: str = "") -> dict[str, Any]:
        meeting = self._require(meeting_id)
        if len(meeting["notes"]) >= MAX_NOTES:
            raise MeetingError(f"at most {MAX_NOTES} notes per meeting")
        note = {
            "id": "note_" + uuid.uuid4().hex[:10],
            "text": _clean(text, MAX_TEXT),
            "author": _clean(author, 80, allow_empty=True),
            "created_at": time.time(),
        }
        meeting["notes"].append(note)
        meeting["updated_at"] = note["created_at"]
        self._save()
        return note

    def update_note(self, meeting_id: str, note_id: str, text: str) -> dict[str, Any]:
        meeting = self._require(meeting_id)
        note = next((n for n in meeting["notes"] if n.get("id") == note_id), None)
        if note is None:
            raise MeetingError(f"no note {note_id}")
        note["text"] = _clean(text, MAX_TEXT)
        note["edited_at"] = time.time()
        meeting["updated_at"] = note["edited_at"]
        self._save()
        return note

    def delete_note(self, meeting_id: str, note_id: str) -> bool:
        meeting = self._require(meeting_id)
        before = len(meeting["notes"])
        meeting["notes"] = [n for n in meeting["notes"] if n.get("id") != note_id]
        if len(meeting["notes"]) == before:
            return False
        meeting["updated_at"] = time.time()
        self._save()
        return True

    @staticmethod
    def _haystack(meeting: dict[str, Any]) -> str:
        parts = [
            str(meeting.get("title") or ""),
            " ".join(str(s) for s in meeting.get("speakers") or []),
            " ".join(str(s) for s in meeting.get("tags") or []),
            " ".join(str(s.get("text") or "") for s in meeting.get("segments") or []),
            " ".join(str(n.get("text") or "") for n in meeting.get("notes") or []),
        ]
        return " ".join(parts).casefold()

    def list(self, *, query: str = "", limit: int | None = None) -> list[dict[str, Any]]:
        terms = [t for t in re.split(r"\s+", (query or "").strip().casefold()) if t]
        items = []
        for meeting in self._meetings:
            if terms:
                hay = self._haystack(meeting)
                if not all(t in hay for t in terms):
                    continue
            items.append(meeting)
        items.sort(key=lambda m: (m.get("started_at") or 0, m.get("created_at") or 0), reverse=True)
        return items[:limit] if limit else items

    def search(self, query: str, *, limit: int = 20) -> list[dict[str, Any]]:
        """Meetings matching every search term, with the matching lines and notes."""
        terms = [t for t in re.split(r"\s+", (query or "").strip().casefold()) if t]
        if not terms:
            return []
        hits: list[dict[str, Any]] = []
        for meeting in self._meetings:
            if not all(t in self._haystack(meeting) for t in terms):
                continue
            matches: list[dict[str, Any]] = []
            for seg in meeting.get("segments") or []:
                low = str(seg.get("text") or "").casefold()
                if any(t in low for t in terms):
                    matches.append(
                        {
                            "kind": "segment",
                            "id": seg.get("id"),
                            "speaker": seg.get("speaker", ""),
                            "start": seg.get("start", 0.0),
                            "text": seg.get("text", ""),
                        }
                    )
            for note in meeting.get("notes") or []:
                low = str(note.get("text") or "").casefold()
                if any(t in low for t in terms):
                    matches.append(
                        {"kind": "note", "id": note.get("id"), "text": note.get("text", "")}
                    )
            hits.append(
                {
                    "meeting": meeting.get("id"),
                    "title": meeting.get("title"),
                    "started_at": meeting.get("started_at"),
                    "matches": matches[:20],
                }
            )
        hits.sort(key=lambda h: h.get("started_at") or 0, reverse=True)
        return hits[: max(1, int(limit))]

    def export_markdown(self, meeting_id: str) -> str:
        meeting = self._require(meeting_id)
        when = datetime.fromtimestamp(float(meeting.get("started_at") or 0), timezone.utc)
        lines = [f"# {meeting.get('title', 'Meeting')}", "", f"Date: {when.strftime('%Y-%m-%d %H:%M UTC')}"]
        if meeting.get("ended_at"):
            minutes = max(0.0, (float(meeting["ended_at"]) - float(meeting["started_at"])) / 60.0)
            lines.append(f"Duration: {minutes:.1f} min")
        if meeting.get("speakers"):
            lines.append("Speakers: " + ", ".join(meeting["speakers"]))
        if meeting.get("tags"):
            lines.append("Tags: " + ", ".join(meeting["tags"]))
        lines += ["", "## Transcript", ""]
        if not meeting["segments"]:
            lines.append("_No transcript yet._")
        for seg in meeting["segments"]:
            lines.append(f"**[{_clock(seg.get('start', 0))}] {seg.get('speaker', '')}:** {seg.get('text', '')}")
        lines += ["", "## Notes", ""]
        if not meeting["notes"]:
            lines.append("_No notes yet._")
        for note in meeting["notes"]:
            who = f"{note.get('author')}: " if note.get("author") else ""
            lines.append(f"- {who}{note.get('text', '')}")
        return "\n".join(lines) + "\n"


async def transcribe_meeting(
    store: MeetingStore,
    meeting_id: str,
    stt: Any,
    pcm: bytes,
    rate: int,
    *,
    speaker: str = "Speaker 1",
    chunk_seconds: float = 30.0,
) -> list[dict[str, Any]]:
    """Transcribe long PCM16 audio in windows and store each non-empty segment.

    `rate` is the sample rate; PCM is mono 16-bit little-endian. A final odd
    byte or short window is handled without failing the whole recording.
    """
    from .audio.utterance import clean_transcript

    if rate <= 0:
        raise MeetingError("sample rate must be positive")
    if chunk_seconds <= 0:
        raise MeetingError("chunk_seconds must be positive")
    chunk_bytes = max(2, int(rate * float(chunk_seconds)) * 2)
    chunk_start = 0
    offset = 0.0
    added: list[dict[str, Any]] = []
    data = bytes(pcm or b"")
    for pos in range(0, len(data), chunk_bytes):
        piece = data[pos : pos + chunk_bytes]
        if len(piece) % 2:
            piece = piece[:-1]
        if not piece:
            continue
        length_s = len(piece) / (2.0 * rate)
        try:
            text = await stt.transcribe(piece, rate)
        except Exception as exc:  # keep the earlier windows and report through the error
            raise MeetingError(f"transcription failed at {_clock(offset)}: {exc}") from exc
        clean = clean_transcript(str(text or "").strip())
        if clean:
            added.append(
                store.append_segment(
                    meeting_id,
                    clean,
                    start=offset,
                    end=offset + length_s,
                    speaker=speaker,
                )
            )
        offset += length_s
        chunk_start += 1
    if chunk_start and store.get(meeting_id) and store.get(meeting_id).get("ended_at") is None:
        store.end(meeting_id)
    return added
