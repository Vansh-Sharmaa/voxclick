"""Phonetic contact names: "and kit" -> "Ankit", before the planner reads it.

The recognizer spells Indian names as it hears them ("an kit", "priyaa",
"raaj"). This module builds a sound key for every contact in memory (canonical
name and aliases) and repairs 1-2 word spans in a transcript that sound like a
contact, so "message and kit" reaches the planner as "message Ankit". The same
keys feed a vocabulary hint so the recognizer spells the names right the next
time the user asks to call, message or email someone.
"""

from __future__ import annotations

import re
from typing import Any

# A contact request is what makes a name plausible: "open the kit app" must
# never become "open the Ankit app". Only these verbs turn repair on.
CONTACT_VERB = re.compile(r"\b(?:call|message|msg|send|email|mail|text|whatsapp|forward|ring|dial)\b", re.I)

# Words that glue a sentence together, never a name by themselves. "and", "a"
# and "an" may still lead a name span: the recognizer hears "Ankit" as
# "and kit".
_STOP = {
    "a", "an", "the", "and", "or", "to", "for", "with", "from", "at", "in", "on", "of",
    "please", "me", "my", "him", "her", "them", "that", "this", "it", "is", "are",
    "send", "call", "message", "email", "mail", "text", "about", "say", "saying",
}
_SPAN_LEADERS = {"and", "a", "an"}

_VOWELS = set("aeiou")
_MIN_KEY = 2


def phon(text: str) -> str:
    """A consonant skeleton for matching names by sound: Ankit -> nkt, Raj -> rj."""
    words = re.findall(r"[a-z]+", (text or "").lower())
    out = []
    for word in words:
        folded = (
            word.replace("aa", "a")
            .replace("ee", "i")
            .replace("ii", "i")
            .replace("oo", "u")
            .replace("ou", "u")
        )
        folded = re.sub(r"(.)\1+", r"\1", folded)  # collapse doubles: raaj -> raj
        key = "".join(ch for ch in folded if ch not in _VOWELS)
        key = key.rstrip("h")  # trailing h is silent: syedh -> syed
        if key:
            out.append(key)
    return "".join(out)


def _distance(a: str, b: str) -> int:
    """Levenshtein distance, short strings only (sound keys)."""
    if a == b:
        return 0
    previous = list(range(len(b) + 1))
    for i, ca in enumerate(a, 1):
        current = [i]
        for j, cb in enumerate(b, 1):
            current.append(min(previous[j] + 1, current[j - 1] + 1, previous[j - 1] + (ca != cb)))
        previous = current
    return previous[-1]


class NameMatcher:
    """Contacts from memory, matchable by sound. Built once per transcript."""

    def __init__(self, entities: list[dict[str, Any]]):
        self._by_key: dict[str, set[str]] = {}
        for entity in entities:
            canonical = str(entity.get("canonical_name") or "").strip()
            if not canonical:
                continue
            for name in [canonical, *(entity.get("aliases") or [])]:
                key = phon(name)
                if len(key) >= _MIN_KEY:
                    self._by_key.setdefault(key, set()).add(canonical)
        # Longest keys first: the two-word span's key must win over a prefix.
        self._keys = sorted(self._by_key, key=len, reverse=True)

    @classmethod
    def from_memory(cls, memory: Any) -> "NameMatcher":
        if memory is None:
            return cls([])
        try:
            return cls(memory.list_entities("person"))
        except Exception:
            return cls([])

    def __bool__(self) -> bool:
        return bool(self._by_key)

    def contacts(self, limit: int = 40) -> list[str]:
        """Canonical names, for the recognizer's vocabulary prompt."""
        names = sorted({name for names in self._by_key.values() for name in names})
        return names[:limit]

    def _lookup(self, words: list[str]) -> tuple[str, bool] | None:
        """(canonical name, ambiguous) for a span, or None.

        An exact key wins; otherwise the closest key within a small edit
        distance does ("and kit" -> ndkt is one insertion from Ankit's nkt, and
        a clipped "kit" is a substring of it).
        """
        key = phon(" ".join(words))
        if len(key) < _MIN_KEY:
            return None
        names = self._by_key.get(key)
        if names:
            return sorted(names)[0], len(names) > 1
        best = None
        matches: list[str] = []
        for candidate in self._keys:
            # A clipped single word may sit inside a name ("kit" in Ankit); a
            # two-word span must sound like the whole name, or "priyaa now"
            # would swallow "now" just because Priya's key is its prefix.
            if key in candidate or (len(words) == 1 and candidate in key):
                distance = 0
            elif min(len(key), len(candidate)) < 3:
                continue  # a two-letter key edits into anything ("demo" -> "dt")
            else:
                distance = _distance(key, candidate)
                allowed = 1 if max(len(key), len(candidate)) <= 6 else 2
                if distance > allowed:
                    continue
            if best is None or distance < best:
                best, matches = distance, [candidate]
            elif distance == best:
                matches.append(candidate)
        if not matches:
            return None
        found: set[str] = set()
        for candidate in matches:
            found |= self._by_key[candidate]
        return sorted(found)[0], len(found) > 1

    def correct(self, text: str) -> tuple[str, list[dict[str, Any]]]:
        """Replace name-sounding spans with the contact's canonical name.

        Returns (corrected text, hits). A hit is {"heard", "name", "ambiguous"}.
        Only runs when the sentence asks to contact someone, and never rewrites
        a word that is already the canonical name.
        """
        if not text or not self._by_key or not CONTACT_VERB.search(text):
            return text, []
        canonical_lower = {name.lower() for names in self._by_key.values() for name in names}
        tokens = re.findall(r"[A-Za-z]+|[^A-Za-z]+", text)
        out: list[str] = []
        hits: list[dict[str, Any]] = []
        i = 0
        while i < len(tokens):
            token = tokens[i]
            if not re.fullmatch(r"[A-Za-z]+", token):
                out.append(token)
                i += 1
                continue
            word = token.lower()
            if word in canonical_lower or (word in _STOP and word not in _SPAN_LEADERS):
                out.append(token)
                i += 1
                continue
            # "and kit" -> Ankit: a two-word span is tried before the single word.
            span = [word]
            if i + 2 < len(tokens) and tokens[i + 1] == " " and re.fullmatch(r"[A-Za-z]+", tokens[i + 2]):
                next_word = tokens[i + 2].lower()
                if next_word not in _STOP and next_word not in canonical_lower:
                    span = [word, next_word]
            if len(span) == 1 and word in _SPAN_LEADERS:
                out.append(token)  # a lone "and" is just a conjunction
                i += 1
                continue
            found = self._lookup(span)
            if found is None and len(span) == 2:
                # "call priyaa now": the next word is not part of the name.
                span = [word]
                found = self._lookup(span)
            consumed = 3 if len(span) == 2 else 1
            if found is not None:
                name, ambiguous = found
                out.append(name)
                hits.append({"heard": " ".join(span), "name": name, "ambiguous": ambiguous})
                i += consumed
                continue
            out.append(token)
            i += 1
        return "".join(out), hits


def correct_transcript(memory: Any, text: str) -> tuple[str, list[dict[str, Any]]]:
    """Convenience: build a matcher from memory and repair the transcript."""
    return NameMatcher.from_memory(memory).correct(text)


def hint_terms(memory: Any, text: str) -> list[str]:
    """Contact names to add to the recognizer's vocabulary for the next utterance.

    Only when the sentence asks to contact someone: a vocabulary full of names
    on every request would poison the echo guard.
    """
    if not text or not CONTACT_VERB.search(text):
        return []
    return NameMatcher.from_memory(memory).contacts()
