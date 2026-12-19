"""Wake-word gating for transcripts, the brain-side half of hands-free talk.

The Windows client already has a continuous "hey Vox" listener. This module is
the complementary guard for any surface that sends a transcript (CLI, headless
clients, the browser app): when a wake phrase is configured, speech that does
not begin with it never starts a task, and the phrase itself is stripped before
the planner sees the request.

With no phrase configured (the default) every transcript is accepted, exactly
as before. The gate is deliberately simple: it matches words at the start of
the transcript, allowing a couple of polite lead-ins ("hey", "please"). It is a
no-model, local check, so it costs nothing and works offline.
"""

from __future__ import annotations

import re
import unicodedata
from dataclasses import dataclass

_POLITE = frozenset({"hey", "hi", "hello", "ok", "okay", "please", "o", "a"})
_MAX_LEAD = 3
_WORD = re.compile(r"\w+", re.UNICODE)


def normalize_text(text: str) -> str:
    """Lower case, no accents or punctuation, single spaces."""
    s = unicodedata.normalize("NFKD", text or "")
    s = "".join(" " if unicodedata.category(ch)[0] == "P" else ch for ch in s if unicodedata.category(ch) != "Mn")
    return " ".join(s.lower().split())


def parse_phrases(spec: str | list[str] | tuple[str, ...]) -> list[str]:
    """A comma-separated config string, or an explicit sequence, to phrases."""
    if isinstance(spec, (list, tuple)):
        items = list(spec)
    else:
        items = (spec or "").split(",")
    out: list[str] = []
    for p in (normalize_text(i) for i in items):
        if p and p not in out:
            out.append(p)
    return out


@dataclass
class WakeCheck:
    """``acted`` says whether the transcript was meant for the agent; ``text``
    is the request with the wake phrase (and polite lead-ins) removed."""

    acted: bool
    text: str
    matched: str = ""


def strip_wake(text: str, phrases: str | list[str] | tuple[str, ...] = "") -> WakeCheck:
    """Gate one transcript. No configured phrase means no gate (accept as-is)."""
    candidates = parse_phrases(phrases)
    if not candidates:
        return WakeCheck(True, text)
    words = normalize_text(text).split()
    for phrase in candidates:
        pw = phrase.split()
        if not pw or len(pw) > len(words):
            continue
        for start in range(0, min(_MAX_LEAD, len(words) - len(pw)) + 1):
            if words[start : start + len(pw)] == pw and all(w in _POLITE for w in words[:start]):
                return WakeCheck(True, " ".join(words[start + len(pw) :]), phrase)
    return WakeCheck(False, text)


class WakeGate:
    """Reusable gate with the phrases fixed at construction."""

    def __init__(self, phrases: str | list[str] | tuple[str, ...] = ""):
        self.phrases = parse_phrases(phrases)

    @property
    def enabled(self) -> bool:
        return bool(self.phrases)

    def check(self, text: str) -> WakeCheck:
        return strip_wake(text, self.phrases)
