"""Dictation mode: transcribe speech and paste it at the cursor, with a
vocabulary list and a searchable transcript history.

The agent loop is not involved unless cleanup is enabled. Files live under
Config.data_dir:

    vocabulary.txt             one term per line (# comments allowed)
    dictation-history.jsonl    {"t": iso, "text": ..., "app": ...}, 7-day retention
"""

from __future__ import annotations

import asyncio
import ctypes
import json
import os
import re
import sys
import tempfile
from dataclasses import dataclass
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


def _default_base() -> Path:
    try:
        from .identity import data_dir

        return data_dir()
    except Exception:
        return Path.home() / ".voxclick"


class OutputPipeline:
    """Per-app Output templates applied after cleanup and before history/paste.

    A profile is a small ordered list of literal replacements plus an optional
    prefix, suffix and trailing-period trim. ``default`` applies to every app
    and is merged with the app's own profile. Rules live in
    ``dictation-pipelines.json`` in the data folder.
    """

    MAX_APPS = 100
    MAX_RULES = 100

    def __init__(self, data_dir: str | os.PathLike | None = None):
        base = Path(data_dir) if data_dir else _default_base()
        self.path = Path(base) / "dictation-pipelines.json"
        self._data: dict[str, Any] = {"default": {}, "apps": {}}
        self._load()

    @staticmethod
    def _key(app: str) -> str:
        return " ".join(str(app or "").split()).casefold()

    def _load(self) -> None:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return
        if not isinstance(raw, dict):
            return
        default = raw.get("default")
        apps = raw.get("apps")
        self._data = {
            "default": default if isinstance(default, dict) else {},
            "apps": {str(k): v for k, v in apps.items() if isinstance(v, dict)} if isinstance(apps, dict) else {},
        }

    def _save(self) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".dictation-pipeline-", suffix=".tmp", dir=str(self.path.parent))
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            json.dump(self._data, fh, ensure_ascii=False, indent=2)
        os.replace(tmp, self.path)

    @staticmethod
    def _clean_profile(profile: dict[str, Any]) -> dict[str, Any]:
        if not isinstance(profile, dict):
            raise ValueError("profile must be an object")
        out: dict[str, Any] = {}
        replacements = []
        raw_rules = profile.get("replacements") or []
        if not isinstance(raw_rules, list):
            raise ValueError("replacements must be a list of [from, to] pairs")
        if len(raw_rules) > OutputPipeline.MAX_RULES:
            raise ValueError(f"at most {OutputPipeline.MAX_RULES} replacements per app")
        for rule in raw_rules:
            if isinstance(rule, (list, tuple)) and len(rule) == 2:
                source, target = str(rule[0]), str(rule[1])
            elif isinstance(rule, dict) and "from" in rule and "to" in rule:
                source, target = str(rule["from"]), str(rule["to"])
            else:
                raise ValueError("each replacement must be [from, to]")
            if not source or len(source) > 500 or len(target) > 2000:
                raise ValueError("replacement text is empty or too long")
            replacements.append([source, target])
        if replacements:
            out["replacements"] = replacements
        prefix = str(profile.get("prefix") or "")
        suffix = str(profile.get("suffix") or "")
        if len(prefix) > 500 or len(suffix) > 500:
            raise ValueError("prefix or suffix is too long")
        if prefix:
            out["prefix"] = prefix
        if suffix:
            out["suffix"] = suffix
        if profile.get("strip_trailing_period"):
            out["strip_trailing_period"] = True
        return out

    def get(self, app: str = "") -> dict[str, Any]:
        key = self._key(app)
        merge = dict(self._data.get("default") or {})
        app_profile = self._data.get("apps", {}).get(key) if key else None
        if isinstance(app_profile, dict):
            merge.update(app_profile)
        return merge

    def profiles(self) -> dict[str, Any]:
        return {"default": dict(self._data.get("default") or {}), "apps": dict(self._data.get("apps") or {})}

    def set(self, app: str, profile: dict[str, Any]) -> dict[str, Any]:
        key = self._key(app)
        clean = self._clean_profile(profile)
        if not key:
            self._data["default"] = clean
        else:
            apps = self._data.setdefault("apps", {})
            if key not in apps and len(apps) >= self.MAX_APPS:
                raise ValueError(f"at most {self.MAX_APPS} app profiles are allowed")
            apps[key] = clean
        self._save()
        return clean

    def remove(self, app: str) -> bool:
        key = self._key(app)
        if not key:
            had = bool(self._data.get("default"))
            self._data["default"] = {}
        else:
            had = key in self._data.get("apps", {})
            self._data.get("apps", {}).pop(key, None)
        if had:
            self._save()
        return had

    def clear(self) -> None:
        self._data = {"default": {}, "apps": {}}
        self._save()

    def apply(self, text: str, app: str = "") -> str:
        if not text:
            return text
        out = text
        for profile in (self._data.get("default") or {}, self._data.get("apps", {}).get(self._key(app)) or {}):
            if not isinstance(profile, dict):
                continue
            for source, target in profile.get("replacements") or []:
                if source:
                    out = out.replace(source, target)
            if profile.get("strip_trailing_period"):
                out = re.sub(r"[.。]+\s*$", "", out)
            prefix = str(profile.get("prefix") or "")
            suffix = str(profile.get("suffix") or "")
            if prefix:
                out = prefix + out
            if suffix:
                out = out + suffix
        return out


class Vocabulary:
    """The user's vocabulary: names and terms speech-to-text should spell right."""

    def __init__(self, data_dir: str | os.PathLike | None = None):
        base = Path(data_dir) if data_dir else _default_base()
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


# The separator around the marker is matched by look-around, not consumed: when
# it consumed ". " the clause check lost the sentence dot of the clause it was
# about to drop, and a trailing domain went with it
# ("email example.com. Scratch that, send it to bob" kept only "send it to bob").
_REPAIR_MARKER_RE = re.compile(
    r"(?:^|(?<=[.,;!?\s]))(?:scratch that|no,?\s+i mean|make that)(?=[,:;\s—–-]|$)",
    re.IGNORECASE,
)
_PROTECTED_TOKEN_RE = re.compile(
    r"https?://[^\s,;\")]+|"
    r"\b[\w.+-]+@[\w-]+\.[\w.-]+\b|"
    r"[A-Za-z]:\\[^\s,;\")]+|"
    r"\b\d+(?:[.,:/-]\d+)*\b"
)


def apply_spoken_repairs(text: str) -> str:
    """Apply bounded spoken self-corrections within an utterance.

    Handles explicit markers ("scratch that", "no, I mean", "make that")
    by dropping the immediately preceding clause up to the marker.
    Bare "actually" without punctuation is intentionally left untouched.
    """
    if not text:
        return text
    out = text
    for _ in range(4):
        match = _REPAIR_MARKER_RE.search(out)
        if not match:
            break
        before = out[: match.start()].rstrip(" ,;:-—–")
        after = out[match.end() :].lstrip(" ,;:-—–")
        # Keep everything up to the previous sentence/clause boundary, but do
        # not split a domain ("example.com") or a decimal ("10.5"): a dot
        # surrounded by alphanumerics is not a sentence boundary.
        boundaries = [
            m.end() - 1
            for m in re.finditer(r"[.!?;\n,]", before)
            if not (
                m.group() == "."
                and m.start() > 0
                and m.end() < len(before)
                and before[m.start() - 1].isalnum()
                and before[m.end()].isalnum()
            )
        ]
        boundary = max(boundaries) if boundaries else -1
        prefix = before[: boundary + 1].rstrip() if boundary >= 0 else ""
        if prefix and after:
            out = f"{prefix} {after}"
        elif after:
            out = after
        else:
            out = prefix
    return " ".join(out.split()) if out != text else out


def preserve_protected_tokens(source: str, cleaned: str) -> str:
    """Return `cleaned` only if it preserves all URLs, emails, paths, and numbers from `source`."""
    if not cleaned or not cleaned.strip():
        return source
    tokens = _PROTECTED_TOKEN_RE.findall(source)
    if not tokens:
        return cleaned
    lowered = cleaned.casefold()
    for tok in tokens:
        if tok.casefold() not in lowered:
            return source
    return cleaned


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
        base = Path(data_dir) if data_dir else _default_base()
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

    def __init__(self, cfg, stt=None, *, history: DictationHistory | None = None,
                 vocabulary: Vocabulary | None = None, pipeline: OutputPipeline | None = None):
        from .audio.stt import make_stt

        self.cfg = cfg
        self.stt = stt or make_stt(cfg.stt, cfg)
        self.history = history or DictationHistory(cfg.data_dir)
        self.vocabulary = vocabulary or Vocabulary(cfg.data_dir)
        self.pipeline = pipeline or OutputPipeline(cfg.data_dir)
        self.terms = self.vocabulary.list()
        prompt = vocabulary_prompt(self.terms)
        if prompt and hasattr(self.stt, "vocabulary"):
            self.stt.vocabulary = prompt

    def postprocess(self, text: str) -> str:
        from .audio.utterance import clean_transcript

        repaired = apply_spoken_repairs(clean_transcript(text))
        return apply_vocabulary(repaired, self.terms)

    async def cleanup(self, text: str, *, timeout_s: float = 15.0) -> str:
        from .providers import get_provider
        from .types import Message

        async def _run() -> str:
            provider = get_provider(self.cfg.provider, self.cfg)
            chunks: list[str] = []
            async for delta in provider.stream(
                [Message("system", CLEANUP_SYSTEM), Message("user", text)], max_tokens=600
            ):
                chunks.append(str(delta))
            return "".join(chunks).strip()

        try:
            async with asyncio.timeout(timeout_s):
                out = await _run()
        except Exception:
            return text
        return preserve_protected_tokens(text, out)

    async def transcribe(self, pcm: bytes, rate: int, *, app: str = "", cleanup: bool = False) -> str:
        raw = await self.stt.transcribe(pcm, rate)
        text = self.postprocess(raw)
        if not text:
            raise DictationError("nothing was recognized")
        if cleanup:
            text = await self.cleanup(text)
        text = self.pipeline.apply(text, app)
        self.history.append(text, app=app)
        return text

    async def accept(self, text: str, *, app: str = "", cleanup: bool = False) -> str:
        cleaned = self.postprocess(text)
        if not cleaned:
            raise DictationError("nothing to dictate")
        if cleanup:
            cleaned = await self.cleanup(cleaned)
        cleaned = self.pipeline.apply(cleaned, app)
        self.history.append(cleaned, app=app)
        return cleaned


@dataclass(frozen=True)
class TargetWindowLock:
    """Captures foreground window identity at dictation start for fail-closed paste."""

    hwnd: int = 0
    title: str = ""

    @classmethod
    def capture_foreground(cls) -> TargetWindowLock:
        if sys.platform != "win32":
            return cls(0, "")
        try:
            user32 = ctypes.windll.user32
            hwnd = int(user32.GetForegroundWindow())
            if not hwnd:
                return cls(0, "")
            buf = ctypes.create_unicode_buffer(512)
            user32.GetWindowTextW(hwnd, buf, 512)
            return cls(hwnd, buf.value)
        except Exception:
            return cls(0, "")

    def verify(self, current_hwnd: int | None = None) -> bool:
        # Fail closed when the foreground window could not be captured: without
        # an identity there is nothing to verify against.
        if self.hwnd == 0:
            return False
        if current_hwnd is not None:
            return int(current_hwnd) == self.hwnd
        if sys.platform != "win32":
            return True
        try:
            return int(ctypes.windll.user32.GetForegroundWindow()) == self.hwnd
        except Exception:
            return False


async def paste_text(
    cfg,
    text: str,
    *,
    live: bool = True,
    expected_lock: TargetWindowLock | None = None,
) -> None:
    """Type `text` at the cursor through the same executor a `type` line uses.

    When `expected_lock` is provided and `live=True`, verifies that the foreground
    window still matches the captured target before typing (fail-closed).
    """
    from .act.backend import make_input_backend
    from .act.executor import Executor
    from .clock import SessionClock
    from .commands import Command, parse_line, quote

    if live and expected_lock is not None and not expected_lock.verify():
        raise DictationError(
            f"target window changed before paste (expected {expected_lock.title or expected_lock.hwnd!r}); aborted"
        )

    line = "type " + quote(text)
    cmd = parse_line(line)
    if not isinstance(cmd, Command):
        raise DictationError(f"cannot paste text: {getattr(cmd, 'reason', 'invalid text')}")
    executor = Executor(make_input_backend(live), SessionClock(), live=live)
    result = await executor.execute(cmd, None)
    if result.error:
        raise DictationError(result.error)


async def stream_write_text(
    cfg,
    chunks,
    *,
    live: bool = True,
    expected_lock: TargetWindowLock | None = None,
) -> str:
    """Stream text chunks into the focused app, halting fail-closed on window change.

    Returns the concatenated text written so far before completion or abort.
    """
    from .act.backend import make_input_backend
    from .act.executor import Executor
    from .clock import SessionClock
    from .commands import Command, parse_line, quote

    lock = expected_lock if expected_lock is not None else (TargetWindowLock.capture_foreground() if live else None)
    executor = Executor(make_input_backend(live), SessionClock(), live=live)
    written: list[str] = []

    async def _emit_chunk(raw: str) -> None:
        chunk = str(raw or "")
        if not chunk:
            return
        if live and lock is not None and not lock.verify():
            raise DictationError(
                f"target window changed during write (expected {lock.title or lock.hwnd!r}); halted"
            )
        cmd = parse_line("type " + quote(chunk))
        if not isinstance(cmd, Command):
            raise DictationError(f"cannot stream chunk: {getattr(cmd, 'reason', 'invalid text')}")
        res = await executor.execute(cmd, None)
        if res.error:
            raise DictationError(res.error)
        written.append(chunk)

    if hasattr(chunks, "__aiter__"):
        async for part in chunks:
            await _emit_chunk(part)
    else:
        for part in chunks:
            await _emit_chunk(part)
    return "".join(written)
