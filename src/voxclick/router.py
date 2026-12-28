"""Regex-first smart router with 3-strike clarify cap.

Classifies user requests into ``SIMPLE``, ``MEDIUM``, ``COMPLEX``, or
``CLARIFY`` using precompiled regex patterns (zero LLM round-trip).
- ``SIMPLE``: text-only Q&A without screenshot/VLM capture.
- ``MEDIUM``: single-app/single-tool action.
- ``COMPLEX``: multi-step or cross-app workflow.
- ``CLARIFY``: genuinely underspecified request; asks at most 3 questions
  per topic before auto-escalating to ``COMPLEX`` so VoxClick starts acting.
"""

from __future__ import annotations

import re
from dataclasses import dataclass

TIER_SIMPLE = "SIMPLE"
TIER_MEDIUM = "MEDIUM"
TIER_COMPLEX = "COMPLEX"
TIER_CLARIFY = "CLARIFY"
MAX_CLARIFY_STRIKES = 3

_CLARIFY_RE = re.compile(
    r"^(?:do\s+it|fix\s+(?:it|this|that)|help(?:\s+me)?|check\s+(?:it|this|that)|handle\s+(?:it|this)|something|anything)\.?$",
    re.IGNORECASE,
)

_SIMPLE_RE = re.compile(
    r"^(?:"
    r"(?:what|who|when|where|why|how|define|explain|meaning\s+of|convert|calculate|translate)\b"
    r"|(?:hi|hello|hey|good\s+(?:morning|afternoon|evening)|thanks|thank\s+you)\b"
    r"|(?:tell\s+me\s+(?:a\s+joke|about)|what\s+time\s+is\s+it|what(?:'s|\s+is)\s+the\s+date)\b"
    r")",
    re.IGNORECASE,
)

_SCREEN_WORDS_RE = re.compile(
    r"\b(?:screen|window|button|click|tap|scroll|type|press|open|close|drag|select|tab|menu|app|folder|file|save|download|screenshot|here|this\s+(?:page|app|button|tab))\b",
    re.IGNORECASE,
)

_COMPLEX_RE = re.compile(
    r"\b(?:and\s+then|after\s+that|followed\s+by|first\b.*\bthen\b|step\s+by\s+step|workflow|automate|schedule\s+.*and|organise|organize|compare\s+.*\band\b)\b",
    re.IGNORECASE,
)


@dataclass(frozen=True)
class RouteDecision:
    tier: str
    text_only: bool
    clarify_count: int = 0
    escalated: bool = False


class SmartRouter:
    """Stateless-friendly regex router with per-session/topic clarify tracking."""

    def __init__(self, *, max_clarify: int = MAX_CLARIFY_STRIKES) -> None:
        self.max_clarify = max(1, int(max_clarify))
        self._clarify_counts: dict[str, int] = {}

    def reset_topic(self, topic_key: str = "default") -> None:
        self._clarify_counts.pop(topic_key, None)

    def classify(self, text: str, *, topic_key: str = "default") -> RouteDecision:
        raw = " ".join((text or "").strip().split())
        if not raw:
            count = self._clarify_counts.get(topic_key, 0) + 1
            self._clarify_counts[topic_key] = count
            if count > self.max_clarify:
                self._clarify_counts[topic_key] = 0
                return RouteDecision(TIER_COMPLEX, text_only=False, clarify_count=count, escalated=True)
            return RouteDecision(TIER_CLARIFY, text_only=True, clarify_count=count)

        if _COMPLEX_RE.search(raw):
            self._clarify_counts.pop(topic_key, None)
            return RouteDecision(TIER_COMPLEX, text_only=False)

        if _SIMPLE_RE.match(raw) and not _SCREEN_WORDS_RE.search(raw):
            self._clarify_counts.pop(topic_key, None)
            return RouteDecision(TIER_SIMPLE, text_only=True)

        if _CLARIFY_RE.match(raw) or (len(raw.split()) == 1 and not _SCREEN_WORDS_RE.search(raw) and len(raw) < 6):
            count = self._clarify_counts.get(topic_key, 0) + 1
            self._clarify_counts[topic_key] = count
            if count > self.max_clarify:
                self._clarify_counts[topic_key] = 0
                return RouteDecision(TIER_COMPLEX, text_only=False, clarify_count=count, escalated=True)
            return RouteDecision(TIER_CLARIFY, text_only=True, clarify_count=count)

        # Any clear non-clarify request resets the clarify counter for that topic.
        self._clarify_counts.pop(topic_key, None)

        return RouteDecision(TIER_MEDIUM, text_only=False)
