"""Multi-request rewriting: one spoken sentence, several standalone requests.

Line splits "open YouTube, open GitHub and calculator, then 35x44" with a
model call. VoxClick already runs a chain of *known* instant commands with no
model; this module covers the rest: a heuristic first decides a sentence even
looks compound (``looks_compound``), and the session may then ask the cheap
planner model to rewrite it as one request per line (``split_prompt``).

The splitter is a pre-router, never a bypass: each part re-enters
``Session.start`` through the normal route (instant -> tools -> planner), so
the safety gate, the target allow-list and the approval prompt apply to every
part exactly as they would to a sentence spoken on its own.
"""

from __future__ import annotations

import re

# Connectors a person uses between requests. "and" is the common one; the
# others matter because a recognizer writes "and" for them too.
_CONNECTOR = re.compile(
    r"(?:,|;|\band\b|\bthen\b|\bafter that\b|\balso\b|\bplus\b|\band then\b)",
    re.I,
)
# Each clause of a compound sentence usually opens with a verb or a question
# word. A clause that does not ("my calendar") is still a request; the verbs
# are what let us count requests, not what filters them.
_OPENER = re.compile(
    r"^(?:please\s+)?(?:open|close|quit|click|type|press|scroll|search|look|go|show|find|"
    r"tell|summari[sz]e|check|read|make|create|write|save|send|email|message|call|text|"
    r"play|pause|stop|start|set|turn|switch|add|remove|delete|copy|paste|share|download|"
    r"upload|book|order|buy|schedule|remind|calculate|compute|what|what's|how|how's|"
    r"who|when|where|why|which|can|could|is|are|do|does|did|in the background)\b",
    re.I,
)
# A "sentence" this short is one request with an "and" inside ("rock and roll").
_MIN_PART_WORDS = 2
_MAX_PARTS = 6
# Taste/form clauses are part of a shopping request, not a second one.
_LIST_NOUN = re.compile(
    r"\b(?:coffee|tea|water|juice|latte|sugar|milk|salt|rice|bread|pizza|burger)\b", re.I
)


def _norm(text: str) -> str:
    return " ".join(str(text or "").strip().split())


def looks_compound(text: str) -> bool:
    """True when a sentence plausibly holds two or more requests (no model).

    Deliberately cheap and conservative: a connector, at least two clauses
    that each open like a request, and none of the clauses being a continuation
    ("... with extra sugar"). False just means the sentence goes to the
    planner whole, as before.
    """
    clean = _norm(text)
    if not clean or "\n" in clean:
        return False
    if not _CONNECTOR.search(clean):
        return False
    parts = [p.strip() for p in re.split(r",|;|\band\s+then\b|\bthen\b|\band\b", clean, flags=re.I) if p.strip()]
    if len(parts) < 2 or len(parts) > _MAX_PARTS + 2:
        return False
    opened = 0
    for part in parts:
        if len(part.split()) < _MIN_PART_WORDS:
            # "open GitHub and calculator": a bare app name is a request part.
            continue
        if _OPENER.match(part):
            opened += 1
        elif _LIST_NOUN.search(part):
            continue  # "... and a large coffee" belongs to the previous part
        else:
            return False
    return opened >= 2


def parse_split(reply: str) -> list[str]:
    """The model's numbered or one-per-line rewrite -> the request parts.

    Lenient on purpose: models answer with "1. open YouTube", "- open GitHub",
    or bare lines. Anything with more than one part is accepted; a single
    part means the model judged the sentence to be one request.
    """
    parts: list[str] = []
    for raw in str(reply or "").splitlines():
        line = raw.strip()
        line = re.sub(r"^\s*(?:\d+[.)]|[-*•])\s*", "", line)
        line = line.strip().strip('"').strip()
        if not line or line.lower() in {"request", "requests", "commands"}:
            continue
        parts.append(line)
        if len(parts) >= _MAX_PARTS:
            break
    return parts


def split_prompt(text: str) -> str:
    """The cheap-model prompt: rewrite, never answer or run."""
    return (
        "Rewrite the user's spoken request as one standalone, self-contained request per line. "
        "Do not answer it, run it or add requests. Keep the user's words; "
        "one line per request; nothing else: the text, a blank line, then the request.\n\n"
        f"Request: {_norm(text)}"
    )


OPENS = frozenset({"open", "launch", "go", "visit"})
"""Parts that may run at the same time: opening pages does not touch the screen."""
