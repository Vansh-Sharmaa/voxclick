"""Learned whole-sentence shortcuts (SPEED_PLAN_V4 Sprint 2).

When a confident planner task succeeds, its request and the action lines that
ran are remembered in ``shortcuts.json`` in the brain data dir. A request with
a repeatable shape ("play <q> on youtube") becomes a template; a later request
matching the whole sentence runs those lines with zero model calls through the
same safety gate as any other line. Matching is anchored to the whole sentence:
unusual extra words never match part of a template.
"""

from __future__ import annotations

import json
import os
import re
import tempfile
import time
from pathlib import Path
from typing import Any
from urllib.parse import quote_plus

MAX_SHORTCUTS = 100
MAX_TEMPLATE_CHARS = 120
MAX_LINES = 12
MAX_LINE_CHARS = 2000

_PUNCT = re.compile(r"[^\w\s{}:]", re.UNICODE)
_SPACE = re.compile(r"\s+")
_PLACEHOLDER = re.compile(r"\{q(?::url)?\}", re.I)
_HEURISTICS = (
    # play arijit singh on youtube -> play {q} on youtube
    re.compile(
        r"^(?P<pre>play|listen to|watch)\s+(?P<q>.+?)\s+(?P<link>on|in)\s+(?P<site>youtube|youtube music|spotify)$",
        re.I,
    ),
    # search best coffee on google -> search {q} on google
    re.compile(
        r"^(?P<pre>search|look up|find|google)\s+(?:for\s+)?(?P<q>.+?)(?:\s+(?P<link>on)\s+(?P<site>google|youtube))?$",
        re.I,
    ),
)


def normalize_sentence(text: str) -> str:
    """Lowercase, strip punctuation and collapse whitespace for matching."""
    s = _PUNCT.sub(" ", (text or "").strip().lower())
    return _SPACE.sub(" ", s).strip()


def _template_pattern(template: str) -> re.Pattern[str]:
    parts = []
    last = 0
    for m in _PLACEHOLDER.finditer(template):
        parts.append(re.escape(_SPACE.sub(" ", template[last:m.start()]).strip()))
        parts.append(r"(.+?)")
        last = m.end()
    tail = _SPACE.sub(" ", template[last:]).strip()
    if tail:
        parts.append(re.escape(tail))
    body = r"\s+".join(p for p in parts if p)
    return re.compile(r"^" + body + r"$", re.I)


def _render_line(line: str, value: str, encoded: bool) -> str:
    def repl(match: re.Match[str]) -> str:
        token = match.group(0).lower()
        return quote_plus(value) if ":url" in token else value

    if encoded:
        # A URL-encoded capture came from {q:url}; plain {q} still gets raw text.
        return _PLACEHOLDER.sub(repl, line)
    return _PLACEHOLDER.sub(repl, line)


def _build_template(text: str, lines: list[str]) -> tuple[str, list[str]]:
    """Turn one confident request + lines into (sentence template, line templates)."""
    norm = normalize_sentence(text)
    for pattern in _HEURISTICS:
        m = pattern.match(norm)
        if not m:
            continue
        groups = m.groupdict()
        raw = (groups.get("q") or "").strip()
        if len(raw.split()) == 0 or len(raw) > 80:
            continue
        pieces = [groups["pre"], "{q}"]
        if groups.get("link"):
            pieces.append(groups["link"])
        if groups.get("site"):
            pieces.append(groups["site"])
        template = " ".join(pieces)
        url = quote_plus(raw)
        out: list[str] = []
        hit = False
        for line in lines:
            # Replace the URL-encoded form first (it contains no spaces).
            new = line
            if url and url.lower() != raw.lower():
                pat = re.compile(re.escape(url), re.I)
                if pat.search(new):
                    new = pat.sub("{q:url}", new)
                    hit = True
            pat = re.compile(re.escape(raw), re.I)
            if pat.search(new):
                new = pat.sub("{q}", new)
                hit = True
            out.append(new)
        if hit:
            return template, out
    return norm, list(lines)


class ShortcutStore:
    """JSON list of learned shortcuts in the brain's data dir."""

    def __init__(self, data_dir: str | os.PathLike | None = None):
        from .identity import data_dir as default_data_dir

        base = Path(data_dir) if data_dir else default_data_dir()
        self.path = Path(base) / "shortcuts.json"

    def load(self) -> list[dict[str, Any]]:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except FileNotFoundError:
            return []
        except (OSError, ValueError):
            return []
        if isinstance(raw, dict):
            raw = raw.get("shortcuts", [])
        if not isinstance(raw, list):
            return []
        out: list[dict[str, Any]] = []
        for item in raw:
            if not isinstance(item, dict):
                continue
            template = normalize_sentence(str(item.get("template") or ""))
            lines = item.get("lines")
            if not template or not isinstance(lines, list) or not lines:
                continue
            if not all(isinstance(x, str) and x.strip() for x in lines):
                continue
            try:
                uses = int(item.get("uses") or 0)
            except (TypeError, ValueError):
                uses = 0
            out.append(
                {
                    "template": template,
                    "lines": [x.strip() for x in lines[:MAX_LINES]],
                    "uses": max(0, uses),
                    "created": float(item.get("created") or 0.0),
                }
            )
        return out[:MAX_SHORTCUTS]

    def _write(self, data: list[dict[str, Any]]) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".shortcuts-", suffix=".tmp", dir=str(self.path.parent))
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(data, fh, indent=1)
            os.replace(tmp, self.path)
        except BaseException:
            try:
                os.unlink(tmp)
            except OSError:
                pass
            raise

    def list(self) -> list[dict[str, Any]]:
        return self.load()

    def match(self, text: str) -> tuple[dict[str, Any], list[str]] | None:
        """Whole-sentence match -> (entry, expanded lines), or None."""
        norm = normalize_sentence(text)
        if not norm:
            return None
        for entry in self.load():
            pattern = _template_pattern(entry["template"])
            m = pattern.match(norm)
            if not m:
                continue
            groups = m.groups()
            value = groups[0] if groups else ""
            if _PLACEHOLDER.search(entry["template"]) and not value.strip():
                continue
            lines = [_render_line(line, value, bool(groups)) for line in entry["lines"]]
            if not lines:
                continue
            return entry, lines
        return None

    def lines_for(self, text: str, *, count: bool = True) -> list[str] | None:
        found = self.match(text)
        if found is None:
            return None
        entry, lines = found
        if count:
            data = self.load()
            for item in data:
                if item["template"] == entry["template"]:
                    item["uses"] = int(item.get("uses") or 0) + 1
                    self._write(data)
                    break
        return lines

    def learn(self, text: str, lines: list[str]) -> dict[str, Any] | None:
        """Remember a confident request -> action lines. Returns the entry."""
        norm = normalize_sentence(text)
        clean = [line.strip() for line in lines or [] if isinstance(line, str) and line.strip()]
        if not norm or len(norm) > MAX_TEMPLATE_CHARS or not clean or len(clean) > MAX_LINES:
            return None
        if any(len(line) > MAX_LINE_CHARS or "\n" in line or "\r" in line for line in clean):
            return None
        data = self.load()
        for entry in data:
            if _template_pattern(entry["template"]).match(norm):
                entry["uses"] = int(entry.get("uses") or 0) + 1
                self._write(data)
                return entry
        template, line_templates = _build_template(text, clean)
        if not template or len(template) > MAX_TEMPLATE_CHARS:
            return None
        entry = {"template": template, "lines": line_templates, "uses": 1, "created": time.time()}
        if len(data) >= MAX_SHORTCUTS:
            data.sort(key=lambda e: (int(e.get("uses") or 0), float(e.get("created") or 0.0)))
            data = data[1:]
        data.append(entry)
        self._write(data)
        return entry

    def delete(self, template: str) -> bool:
        key = normalize_sentence(template)
        data = self.load()
        kept = [e for e in data if e["template"] != key]
        if len(kept) == len(data):
            return False
        self._write(kept)
        return True

    def clear(self) -> None:
        if self.path.exists():
            self._write([])
