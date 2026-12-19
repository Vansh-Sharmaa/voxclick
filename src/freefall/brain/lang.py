"""Two-way language lock, enforced in code rather than only in the prompt.

Input: when the recognizer returns a script outside the languages the user
actually speaks, the audio is read again with the primary language pinned.
Output: when a reply is written in a look-alike script, the brain is told so
and can correct itself on the next turn. English (Latin script) is always left
alone — a romanised question or an English answer is never treated as a drift.

This is modelled on Line's ``lang.py`` / ``voice.keep_language``; it is a
re-implementation, not copied code.
"""

from __future__ import annotations

from collections import Counter
from dataclasses import dataclass

# Unicode script block starts (ord(ch) & ~0x7F) -> the code we compare against.
_SCRIPTS = {
    0x0900: "hi-IN",  # Devanagari (Hindi, Marathi, ...)
    0x0980: "bn-IN",  # Bengali
    0x0A00: "pa-IN",  # Gurmukhi
    0x0A80: "gu-IN",  # Gujarati
    0x0B00: "od-IN",  # Oriya
    0x0B80: "ta-IN",  # Tamil
    0x0C00: "te-IN",  # Telugu
    0x0C80: "kn-IN",  # Kannada
    0x0D00: "ml-IN",  # Malayalam
}
# ISO 639-1 (what config uses) -> script code. Latin-script languages all map
# to en-IN: this lock detects Indic script drift, not flavour of Latin.
_ISO_TO_SCRIPT = {
    "hi": "hi-IN", "mr": "hi-IN", "bn": "bn-IN", "pa": "pa-IN", "gu": "gu-IN",
    "od": "od-IN", "ta": "ta-IN", "te": "te-IN", "kn": "kn-IN", "ml": "ml-IN",
}
def detect(text: str) -> str:
    """The dominant script of `text`: an Indic code, or "en-IN" for Latin."""
    counts: Counter[str] = Counter()
    for ch in text or "":
        if not ch.isalpha():
            continue
        counts[_SCRIPTS.get(ord(ch) & ~0x7F, "en-IN")] += 1
    return counts.most_common(1)[0][0] if counts else "en-IN"


def _iso(code: str | None) -> str:
    return (code or "").strip().lower().replace("_", "-").split("-", 1)[0]


def allowed(cfg) -> list[str]:
    """Script codes the user speaks, from `language` and `stt_language`."""
    out: list[str] = []
    for code in (_iso(getattr(cfg, "language", "")), _iso(getattr(cfg, "stt_language", ""))):
        if not code:
            continue
        script = _ISO_TO_SCRIPT.get(code, "en-IN")
        if script not in out:
            out.append(script)
    return out or ["en-IN"]


def primary(cfg) -> str:
    """The language to pin when re-reading: prefer the explicit reply language."""
    codes = allowed(cfg)
    for code in codes:
        if code != "en-IN":
            return code
    return codes[0]


def needs_reread(detected: str, allowed_scripts: list[str]) -> bool:
    """True when a non-Latin transcript left the set of languages the user speaks."""
    if detected == "en-IN" or detected in allowed_scripts:
        return False
    return any(code != "en-IN" for code in allowed_scripts)


def conform(detected: str, allowed_scripts: list[str]) -> tuple[str, bool]:
    """Clamp a detected script into the allowed set; (value, was_changed)."""
    if detected in allowed_scripts:
        return detected, False
    target = next((c for c in allowed_scripts if c != "en-IN"), allowed_scripts[0])
    return target, True


def reply_ok(reply: str, instruction: str, allowed_scripts: list[str]) -> bool:
    """True when a reply may stand. English answers and romanised questions are
    always allowed; a non-Latin question must get a reply in that same script."""
    if not reply:
        return True
    shown, asked = detect(reply), detect(instruction)
    if shown == "en-IN":
        return True
    if asked == "en-IN":
        return shown in allowed_scripts
    return shown == asked


def rewrite_target(reply: str, instruction: str, allowed_scripts: list[str]) -> str:
    """The script a wrong-script reply should be rewritten into.

    A non-Latin request pins the reply to that request's script; otherwise the
    user's primary configured script. The answer is only a hint for the
    rewriter, validated again with :func:`reply_ok` afterwards.
    """
    asked = detect(instruction)
    if asked != "en-IN":
        return asked
    for code in allowed_scripts:
        if code != "en-IN":
            return code
    return "en-IN"


def rewrite_prompt(reply: str, instruction: str, target: str) -> str:
    """Prompt for the fast reply-language rewriter (one short spoken reply)."""
    return (
        f"Rewrite the assistant reply so it is written in the {target} script/language, "
        "matching the user's request. Keep the same meaning, keep it short and natural "
        "for speech, and output only the rewritten reply text with no quotes, notes or "
        "extra lines.\n\n"
        f"User request:\n{instruction}\n\n"
        f"Reply to rewrite:\n{reply}"
    )


@dataclass
class LanguageLock:
    """Configured guard; construct from a Config and pass to the voice pipeline."""

    scripts: list[str]
    pin: str

    @classmethod
    def from_config(cls, cfg) -> "LanguageLock":
        return cls(allowed(cfg), primary(cfg))

    @property
    def enabled(self) -> bool:
        return any(code != "en-IN" for code in self.scripts)

    def needs_reread(self, text: str) -> bool:
        return self.enabled and needs_reread(detect(text), self.scripts)

    def conform(self, text: str) -> tuple[str, bool]:
        return conform(detect(text), self.scripts)

    def reply_ok(self, reply: str, instruction: str) -> bool:
        return not self.enabled or reply_ok(reply, instruction, self.scripts)

    def rewrite_target(self, reply: str, instruction: str) -> str:
        return rewrite_target(reply, instruction, self.scripts)
