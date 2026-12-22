"""What a push-to-talk recording asks for, before anything is planned.

  heard_speech(pcm, rate)   False for silence: nothing is transcribed (or sent
                            to a cloud speech service) for a recording without
                            a single loud enough moment
  clean_transcript(text)    drops the non-speech tags speech-to-text writes for
                            noise ("[BLANK_AUDIO]", "(coughing)", "[gunshot]", "♪")
  sanitize_transcript(...)  clean_transcript plus two hallucination gates:
                            implausible word counts and transcripts that merely
                            echo the recognition hints (vocabulary terms)
  is_stop(text)             True when the whole utterance is a stop word
                            ("stop", "arrête", "توقف" ...): the session stops
                            the running task instead of starting a new one

Stop words are whole utterances only, so "stop the timer" stays a task.
"""

from __future__ import annotations

import re
import unicodedata
from dataclasses import dataclass

from .vad import rms_dbfs

# Quieter than this in every 30 ms window: digital or near silence. Far below
# speech from any microphone (about -40 to -15 dBFS), so a quiet speaker
# still gets through; a noisy room does too and is left to the transcript check.
SILENCE_DBFS = -55.0
_WINDOW_S = 0.03


def heard_speech(pcm: bytes, rate: int) -> bool:
    step = max(2, int(rate * _WINDOW_S) * 2)
    return any(rms_dbfs(pcm[i : i + step]) > SILENCE_DBFS for i in range(0, len(pcm), step))


# [BLANK_AUDIO], [ Silence ], (coughs), (music), *laughs*, ♪ ... ♪
_TAGS = re.compile(r"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|[♪♫]+")


def clean_transcript(text: str) -> str:
    """The spoken words only; "" when the transcript holds nothing but noise tags."""
    words = _TAGS.sub(" ", text or "")
    if not any(unicodedata.category(ch)[0] in "LN" for ch in words):
        return ""
    return " ".join(words.split())


# A recognizer can hallucinate on noise or on its own prompt. Two cheap checks
# catch the common cases before a transcript is ever planned (Line's harness
# uses the same guards): too many words for the length of the recording, and a
# transcript that is mostly the hint list read back. Both are deliberately
# conservative: a short exclamation or one vocabulary name in a real request
# stays a request.
MAX_WORDS_PER_S = 6.0  # fast speech is about 4 words/s; 6 leaves generous headroom
MIN_WORDS_FOR_IMPLAUSIBLE = 8
_HINT_MIN_LEN = 3
# Fillers a recognizer echoing its prompt still emits; ignored when measuring
# how much of a transcript is the hint list.
_HINT_FILLERS = {
    "and", "the", "for", "with", "please", "hey", "hi", "ok", "okay", "open",
    "send", "show", "my", "to", "a", "in", "on", "of", "is", "it", "then", "and",
}


@dataclass
class TranscriptCheck:
    """Result of sanitizing a transcript. ``reason`` is "" when the text is kept."""

    text: str
    reason: str = ""  # "" | "empty" | "implausible" | "hint_echo"


def implausible(text: str, seconds: float, max_words_per_s: float = MAX_WORDS_PER_S) -> bool:
    """True when a short clip somehow produced far more words than it could hold."""
    words = len(re.findall(r"\w+", text or ""))
    return seconds > 0 and words > MIN_WORDS_FOR_IMPLAUSIBLE and words / seconds > max_words_per_s


def echoes_hints(text: str, hints: list[str] | tuple[str, ...]) -> bool:
    """True when a transcript is mostly the hint list read back on silence/noise.

    Real speech with one or two names in it is fine: this needs both a majority
    of hint words *and* several distinct hint terms actually named.
    """
    if not text or not hints:
        return False
    words = [w for w in re.findall(r"\w+", (text or "").lower()) if w not in _HINT_FILLERS]
    if len(words) < 3:
        return False
    hint_words = {w for term in hints for w in re.findall(r"\w+", term.lower()) if len(w) > 2}
    hit = sum(1 for w in words if w in hint_words)
    named = {t for t in hints if t and t.lower() in text.lower() and len(t) > _HINT_MIN_LEN}
    return hit / len(words) >= 0.8 and len(named) >= 3


def sanitize_transcript(
    text: str,
    *,
    pcm: bytes | None = None,
    rate: int = 0,
    hints: list[str] | tuple[str, ...] = (),
) -> TranscriptCheck:
    """Clean noise tags and drop hallucinated transcripts.

    Pass ``pcm``/``rate`` for the word-per-second check and ``hints`` (the
    vocabulary fed to the recognizer) for the echo check. Either guard is
    optional; with neither, this is ``clean_transcript`` with a reason.
    """
    cleaned = clean_transcript(text)
    if not cleaned:
        return TranscriptCheck("", "empty")
    if hints and echoes_hints(cleaned, hints):
        return TranscriptCheck("", "hint_echo")
    if pcm and rate > 0:
        seconds = len(pcm) / (2 * rate)
        if implausible(cleaned, seconds):
            return TranscriptCheck("", "implausible")
    return TranscriptCheck(cleaned, "")


def _norm(text: str) -> str:
    """Lower case, no punctuation except ' and -, no combining marks (Arabic
    short vowels, decomposed accents), single spaces."""
    s = unicodedata.normalize("NFD", text.replace("’", "'").lower())
    s = "".join(
        " " if unicodedata.category(ch)[0] == "P" and ch not in "'-" else ch
        for ch in s
        if unicodedata.category(ch) != "Mn"
    )
    return " ".join(s.split()).strip(" '-")


_STOP_WORDS = {
    # English
    "stop",
    "stop it",
    "stop now",
    "stop that",
    "stop stop",
    "cancel",
    "cancel that",
    "cancel it",
    "abort",
    "halt",
    "never mind",
    "nevermind",
    "freeze",
    # French
    "arrête",
    "arrete",
    "arrêtez",
    "arretez",
    "arrête-toi",
    "arrête toi",
    "arrête ça",
    "stoppe",
    "annule",
    "annuler",
    # Spanish, Portuguese
    "para",
    "pare",
    "detente",
    "alto",
    "cancela",
    "basta",
    "parar",
    # German
    "stopp",
    "abbrechen",
    "aufhören",
    "hör auf",
    # Arabic (with and without the article and hamza forms)
    "توقف",
    "وقف",
    "قف",
    "أوقف",
    "اوقف",
    "كفى",
    "إلغاء",
    "الغاء",
    "ألغ",
    "الغ",
    # Hindi, Chinese, Japanese, Korean, Russian
    "रुको",
    "बंद करो",
    "रुक जाओ",
    "停",
    "停止",
    "停下",
    "别动",
    "取消",
    "止めて",
    "やめて",
    "ストップ",
    "止まれ",
    "멈춰",
    "그만",
    "정지",
    "стоп",
    "остановись",
    "хватит",
    "отмена",
}
_STOP_WORDS = {_norm(w) for w in _STOP_WORDS}
_POLITE = r"hey|ok|okay|please|voxclick|s'il te plait|por favor|bitte|من فضلك"
_LEAD = re.compile(rf"^(?:(?:{_POLITE})\s+)+")
_TRAIL = re.compile(rf"(?:\s+(?:{_POLITE}))+$")


def is_stop(text: str) -> bool:
    s = _norm(clean_transcript(text))
    s = _TRAIL.sub("", _LEAD.sub("", s)).strip()
    if s in _STOP_WORDS:
        return True
    # "stop, stop" / "arrête arrête"
    parts = s.split()
    return len(parts) in (2, 3) and len(set(parts)) == 1 and parts[0] in _STOP_WORDS
