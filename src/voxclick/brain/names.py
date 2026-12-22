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
import unicodedata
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

# Indic blocks share the same Brahmic layout for independent vowels, matras
# and the main consonant row (base+0x15..base+0x39), followed by virama at
# base+0x4D and anusvara/visarga at base+0x01/0x02 (nukta base+0x3C).
_INDIC_BASES = (
    0x0900,  # Devanagari: Hindi, Marathi, Nepali, Sanskrit
    0x0980,  # Bengali / Assamese
    0x0A00,  # Gurmukhi (Punjabi)
    0x0A80,  # Gujarati
    0x0B00,  # Odia
    0x0B80,  # Tamil
    0x0C00,  # Telugu
    0x0C80,  # Kannada
    0x0D00,  # Malayalam
)
_INDIC_OFFSETS = {
    0x01: "n", 0x02: "n", 0x03: "h", 0x3C: "", 0x4D: "",
    0x05: "a", 0x06: "aa", 0x07: "i", 0x08: "ii", 0x09: "u", 0x0A: "uu",
    0x0B: "ri", 0x0C: "li", 0x0D: "e", 0x0E: "e", 0x0F: "e", 0x10: "ai",
    0x11: "o", 0x12: "oo", 0x13: "au", 0x14: "au",
    0x15: "k", 0x16: "kh", 0x17: "g", 0x18: "gh", 0x19: "ng",
    0x1A: "ch", 0x1B: "chh", 0x1C: "j", 0x1D: "jh", 0x1E: "ny",
    0x1F: "tt", 0x20: "tth", 0x21: "dd", 0x22: "ddh", 0x23: "nn",
    0x24: "t", 0x25: "th", 0x26: "d", 0x27: "dh", 0x28: "n",
    0x29: "p", 0x2A: "ph", 0x2B: "b", 0x2C: "bh", 0x2D: "m",
    0x2E: "y", 0x2F: "r", 0x30: "l", 0x31: "l", 0x32: "v",
    0x33: "sh", 0x34: "sh", 0x35: "s", 0x36: "h",
    0x3E: "aa", 0x3F: "i", 0x40: "ii", 0x41: "u", 0x42: "uu",
    0x43: "ri", 0x44: "rri", 0x45: "e", 0x46: "e", 0x47: "e",
    0x48: "ai", 0x49: "o", 0x4A: "oo", 0x4B: "au", 0x4C: "au",
}
# Tamil has one-character vowels/consonants in the same slots, but its
# independent vowel row starts at 0B85 = base+0x05 as every other block.
_INDIC_TRANSLIT: dict[int, str] = {}
for _base in _INDIC_BASES:
    for _off, _latin in _INDIC_OFFSETS.items():
        _INDIC_TRANSLIT[_base + _off] = _latin
    for _d in range(10):  # script digits 0-9
        _INDIC_TRANSLIT[_base + 0x66 + _d] = str(_d)
_INDIC_TRANSLIT[0x0A70] = "n"  # Gurmukhi tippi (nasal)
_INDIC_TRANSLIT[0x0A71] = ""  # Gurmukhi adak (gemination mark)


def latinize(text: str) -> str:
    """Read Indic native script as Latin sound letters, keeping Latin text."""
    out: list[str] = []
    for ch in str(text or ""):
        cp = ord(ch)
        if cp < 0x80:
            out.append(ch.lower())
        elif cp in _INDIC_TRANSLIT:
            out.append(_INDIC_TRANSLIT[cp])
        elif ch.isalpha() and cp > 0x2FF:
            # Other scripts (e.g. Latin accents already split by category) do
            # not become noise letters in a phonetic key.
            out.append(" ")
        else:
            out.append(" ")
    return "".join(out)


def phon(text: str) -> str:
    """A consonant skeleton for matching names by sound: Ankit -> nkt, Raj -> rj.

    Devanagari, Bengali, Gurmukhi, Gujarati, Odia, Tamil, Telugu, Kannada and
    Malayalam are transliterated to Latin letters first, so "अंकित" and
    "అంకిత్" both get the same key as "Ankit".
    """
    words = re.findall(r"[a-z]+", latinize(text))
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
        folded = folded.replace("ng", "n")  # velar nasal and anusvara sound alike
        key = "".join(ch for ch in folded if ch not in _VOWELS)
        key = key.rstrip("h")  # trailing h is silent: syedh -> syed
        if key:
            out.append(key)
    return "".join(out)


def _is_word_char(ch: str) -> bool:
    return ch.isalnum() or unicodedata.category(ch).startswith("M")


def _tokenize(text: str) -> list[str]:
    """Split into word runs (letters plus Indic combining marks) and the rest."""
    tokens: list[str] = []
    buf: list[str] = []
    current = None
    for ch in text:
        kind = _is_word_char(ch)
        if current is None or kind == current:
            buf.append(ch)
            current = kind
        else:
            tokens.append("".join(buf))
            buf = [ch]
            current = kind
    if buf:
        tokens.append("".join(buf))
    return tokens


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

    def _lookup(self, words: list[str]) -> tuple[str, bool, list[str]] | None:
        """(canonical name, ambiguous, candidates) for a span, or None.

        An exact key wins; otherwise the closest key within a small edit
        distance does ("and kit" -> ndkt is one insertion from Ankit's nkt, and
        a clipped "kit" is a substring of it). Native-script words are
        transliterated by ``phon`` before comparison.
        """
        key = phon(" ".join(words))
        if len(key) < _MIN_KEY:
            return None
        names = self._by_key.get(key)
        if names:
            ordered = sorted(names)
            return ordered[0], len(ordered) > 1, ordered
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
        ordered = sorted(found)
        return ordered[0], len(ordered) > 1, ordered

    def correct(self, text: str) -> tuple[str, list[dict[str, Any]]]:
        """Replace name-sounding spans with the contact's canonical name.

        Returns (corrected text, hits). A hit is {"heard", "name", "ambiguous"}.
        Only runs when the sentence asks to contact someone, and never rewrites
        a word that is already the canonical name.
        """
        if not text or not self._by_key or not CONTACT_VERB.search(text):
            return text, []
        canonical_lower = {name.lower() for names in self._by_key.values() for name in names}

        def is_word(token: str) -> bool:
            return bool(token) and all(_is_word_char(ch) for ch in token)

        tokens = _tokenize(text)
        out: list[str] = []
        hits: list[dict[str, Any]] = []
        i = 0
        while i < len(tokens):
            token = tokens[i]
            if not is_word(token):
                out.append(token)
                i += 1
                continue
            word = token.lower()
            latin_word = latinize(token).strip()
            canonical_word = latin_word or word
            if canonical_word in canonical_lower and latin_word:
                # Already the canonical name (native script or Latin): leave it.
                out.append(token)
                i += 1
                continue
            if word in canonical_lower or (word in _STOP and word not in _SPAN_LEADERS):
                out.append(token)
                i += 1
                continue
            # "and kit" -> Ankit: a two-word span is tried before the single word.
            span = [word]
            if i + 2 < len(tokens) and tokens[i + 1] == " " and is_word(tokens[i + 2]):
                next_word = tokens[i + 2].lower()
                next_latin = latinize(tokens[i + 2]).strip() or next_word
                if next_word not in _STOP and next_word not in canonical_lower and next_latin not in canonical_lower:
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
                name, ambiguous, candidates = found
                out.append(name)
                hits.append(
                    {
                        "heard": " ".join(span),
                        "name": name,
                        "ambiguous": ambiguous,
                        "candidates": candidates,
                    }
                )
                i += consumed
                continue
            out.append(token)
            i += 1
        return "".join(out), hits


def correct_transcript(memory: Any, text: str) -> tuple[str, list[dict[str, Any]]]:
    """Convenience: build a matcher from memory and repair the transcript."""
    return NameMatcher.from_memory(memory).correct(text)


def ambiguity_hint(hits: list[dict[str, Any]]) -> str:
    """One planner hint for contacts that sounded alike, or empty string."""
    parts = []
    for hit in hits:
        choices = hit.get("candidates") or []
        if not hit.get("ambiguous") or len(choices) < 2:
            continue
        parts.append(f"heard {hit.get('heard')!r} -> could be {', '.join(choices)}")
    if not parts:
        return ""
    return (
        "Ambiguous contact name (private): "
        + "; ".join(parts)
        + ". Ask the user which contact they meant before calling, messaging or emailing."
    )


def hint_terms(memory: Any, text: str) -> list[str]:
    """Contact names to add to the recognizer's vocabulary for the next utterance.

    Only when the sentence asks to contact someone: a vocabulary full of names
    on every request would poison the echo guard.
    """
    if not text or not CONTACT_VERB.search(text):
        return []
    return NameMatcher.from_memory(memory).contacts()
