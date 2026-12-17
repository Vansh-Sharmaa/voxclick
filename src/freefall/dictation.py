"""Dictation mode: transcribe speech and paste it at the cursor, with a
vocabulary list and a searchable transcript history.

The agent loop is not involved unless cleanup is enabled. Files live under
Config.data_dir:

    vocabulary.txt             one term per line (# comments allowed)
    dictation-history.jsonl    {"t": iso, "text": ..., "app": ...}, 7-day retention
"""

from __future__ import annotations

import json
import os
import re
import tempfile
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any

DEFAULT_RETENTION_DAYS = 7
CLEANUP_SYSTEM = (
    "You clean up dictated text. Fix punctuation, capitalization and obvious speech-recognition "
    "mistakes without changing meaning or adding content. Return only the cleaned text."
)


class DictationError(RuntimeError):
    """Dictation failed; the message is for the user."""


class Vocabulary:
    """The user's vocabulary: names and terms speech-to-text should spell right."""

    def __init__(self, data_dir: str | os.PathLike | None = None):
        base = Path(data_dir) if data_dir else Path.home() / ".freefall"
        self.path = Path(base) / "vocabulary.txt"

    def list(self) -> list[str]:
        try:
            text = self.path.read_text(encoding="utf-8")
        except FileNotFoundError:
            return []
        out: list[str] = []
        seen: set[str] = set()
        for raw in text.splitlines():
            term = raw.strip()
            if not term or term.startswith("#"):
                continue
            key = term.casefold()
            if key not in seen:
                seen.add(key)
                out.append(term)
        return out

    def _write(self, terms: list[str]) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".vocabulary-", suffix=".tmp", dir=str(self.path.parent))
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            fh.write("\n".join(terms) + ("\n" if terms else ""))
        os.replace(tmp, self.path)

    def add(self, *terms: str) -> list[str]:
        current = self.list()
        seen = {t.casefold() for t in current}
        for raw in terms:
            if any(ord(c) < 32 for c in str(raw)):
                raise ValueError(f"invalid vocabulary term {raw!r}")
            term = " ".join(str(raw).split())
            if not term:
                continue
            if len(term) > 80 or any(ord(c) < 32 for c in term):
                raise ValueError(f"invalid vocabulary term {raw!r}")
            if term.casefold() not in seen:
                seen.add(term.casefold())
                current.append(term)
        self._write(current)
        return current

    def remove(self, term: str) -> bool:
        key = " ".join(term.split()).casefold()
        current = self.list()
        kept = [t for t in current if t.casefold() != key]
        if len(kept) == len(current):
            return False
        self._write(kept)
        return True

    def clear(self) -> None:
        self._write([])


def vocabulary_prompt(terms: list[str]) -> str:
    """A short prompt line for STT models that accept one."""
    if not terms:
        return ""
    return "Names and terms that may be spoken: " + ", ".join(terms[:100]) + "."


def _variants(term: str) -> list[re.Pattern[str]]:
    """Patterns matching a term written with different casing or spacing:
    "VoxClick" also matches "vox click", "Vox Click" and "voxclick"."""
    words = re.findall(r"[A-Z]+(?=[A-Z][a-z]|\b)|[A-Z]?[a-z]+|\d+", term)
    if not words:
        words = [term]
    joined = "".join(words)
    spaced = r"\s+".join(re.escape(w) for w in words)
    alternatives = {re.escape(term), spaced, re.escape(joined)}
    body = "|".join(sorted(alternatives, key=len, reverse=True))
    return re.compile(r"(?<!\w)(?:" + body + r")(?!\w)", re.IGNORECASE)


def apply_vocabulary(text: str, terms: list[str]) -> str:
    """Fix the spelling of known terms in a transcript, longest term first."""
    if not text or not terms:
        return text
    out = text
    for term in sorted(terms, key=len, reverse=True):
        try:
            out = _variants(term).sub(term, out)
        except re.error:
            continue
    return out


class DictationHistory:
    """Append-only JSONL transcript history with a retention window."""

    def __init__(self, data_dir: str | os.PathLike | None = None, retention_days: int = DEFAULT_RETENTION_DAYS):
        base = Path(data_dir) if data_dir else Path.home() / ".freefall"
        self.path = Path(base) / "dictation-history.jsonl"
        self.retention_days = max(0, int(retention_days))

    def _cutoff(self, now: datetime | None = None) -> datetime:
        return (now or datetime.now(timezone.utc)) - timedelta(days=self.retention_days)

    def _load(self) -> list[dict[str, Any]]:
        try:
            lines = self.path.read_text(encoding="utf-8").splitlines()
        except FileNotFoundError:
            return []
        entries = []
        for line in lines:
            try:
                item = json.loads(line)
            except ValueError:
                continue
            if isinstance(item, dict) and isinstance(item.get("text"), str):
                entries.append(item)
        return entries

    def _fresh(self, entries: list[dict[str, Any]], now: datetime | None = None) -> list[dict[str, Any]]:
        cutoff = self._cutoff(now)
        out = []
        for item in entries:
            try:
                t = datetime.fromisoformat(str(item.get("t", "")))
                if t.tzinfo is None:
                    t = t.replace(tzinfo=timezone.utc)
            except ValueError:
                continue
            if t >= cutoff:
                out.append(item)
        return out

    def _rewrite(self, entries: list[dict[str, Any]]) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".dictation-", suffix=".tmp", dir=str(self.path.parent))
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            for item in entries:
                fh.write(json.dumps(item, ensure_ascii=False) + "\n")
        os.replace(tmp, self.path)

    def append(self, text: str, *, app: str = "", at: datetime | None = None) -> dict[str, Any]:
        now = at or datetime.now(timezone.utc)
        entry = {"t": now.astimezone(timezone.utc).isoformat(), "text": text, "app": app}
        entries = self._fresh(self._load(), now)
        entries.append(entry)
        self._rewrite(entries)
        return entry

    def entries(self, *, query: str = "", limit: int | None = None, now: datetime | None = None) -> list[dict[str, Any]]:
        items = self._fresh(self._load(), now)
        if query:
            q = query.casefold()
            items = [i for i in items if q in i["text"].casefold() or q in str(i.get("app", "")).casefold()]
        return items[-limit:] if limit else items

    def last(self) -> str | None:
        items = self.entries(limit=1)
        return items[-1]["text"] if items else None

    def clear(self) -> None:
        self._rewrite([])


class Dictation:
    """Transcribe audio (or accept text), apply vocabulary, store history,
    and optionally clean up with the configured model."""

    def __init__(self, cfg, stt=None, *, history: DictationHistory | None = None, vocabulary: Vocabulary | None = None):
        from .audio.stt import make_stt

        self.cfg = cfg
        self.stt = stt or make_stt(cfg.stt, cfg)
        self.history = history or DictationHistory(cfg.data_dir)
        self.vocabulary = vocabulary or Vocabulary(cfg.data_dir)
        self.terms = self.vocabulary.list()
        prompt = vocabulary_prompt(self.terms)
        if prompt and hasattr(self.stt, "vocabulary"):
            self.stt.vocabulary = prompt

    def postprocess(self, text: str) -> str:
        from .audio.utterance import clean_transcript

        return apply_vocabulary(clean_transcript(text), self.terms)

    async def cleanup(self, text: str) -> str:
        from .providers import get_provider
        from .types import Message

        provider = get_provider(self.cfg.provider, self.cfg)
        chunks: list[str] = []
        async for delta in provider.stream(
            [Message("system", CLEANUP_SYSTEM), Message("user", text)], max_tokens=600
        ):
            chunks.append(str(delta))
        out = "".join(chunks).strip()
        return out or text

    async def transcribe(self, pcm: bytes, rate: int, *, app: str = "", cleanup: bool = False) -> str:
        raw = await self.stt.transcribe(pcm, rate)
        text = self.postprocess(raw)
        if not text:
            raise DictationError("nothing was recognized")
        if cleanup:
            text = await self.cleanup(text)
        self.history.append(text, app=app)
        return text

    async def accept(self, text: str, *, app: str = "", cleanup: bool = False) -> str:
        cleaned = self.postprocess(text)
        if not cleaned:
            raise DictationError("nothing to dictate")
        if cleanup:
            cleaned = await self.cleanup(cleaned)
        self.history.append(cleaned, app=app)
        return cleaned


async def paste_text(cfg, text: str, *, live: bool = True) -> None:
    """Type `text` at the cursor through the same executor a `type` line uses."""
    from .act.backend import make_input_backend
    from .act.executor import Executor
    from .clock import SessionClock
    from .commands import Command, parse_line, quote

    line = "type " + quote(text)
    cmd = parse_line(line)
    if not isinstance(cmd, Command):
        raise DictationError(f"cannot paste text: {getattr(cmd, 'reason', 'invalid text')}")
    executor = Executor(make_input_backend(live), SessionClock(), live=live)
    result = await executor.execute(cmd, None)
    if result.error:
        raise DictationError(result.error)
