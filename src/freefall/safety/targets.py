"""Target allow-list: untrusted text may fill a body, never choose where it goes.

The rule is Line's sentinel, enforced outside the model: an email address, phone
number or URL that came from a tool result, mail body or web page may not become
the recipient of an action unless it is a known contact (memory entities, the
profile's own email) or the user typed it this turn. Approval still applies on
top; this check runs first and refuses before anything is sent.
"""

from __future__ import annotations

import re
from typing import Any

EMAIL_RE = re.compile(r"[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+")
PHONE_RE = re.compile(r"(?<!\d)(?:\+?91[\s-]?)?[6-9]\d{4}[\s-]?\d{5}(?!\d)")
URL_RE = re.compile(r"https?://[^\s<>\"']+|www\.[^\s<>\"']+", re.I)


def normalize_phone(value: str) -> str:
    """The ten digits of an Indian number, whichever prefix form it arrived in."""
    digits = re.sub(r"\D", "", str(value or ""))
    if len(digits) == 12 and digits.startswith("91"):
        digits = digits[2:]
    elif len(digits) == 11 and digits.startswith("0"):
        digits = digits[1:]
    return digits


def user_typed_targets(text: str) -> set[str]:
    """Every email and phone the user typed, in a form comparable across sources."""
    found = {m.lower() for m in EMAIL_RE.findall(text or "")}
    found |= {normalize_phone(m) for m in PHONE_RE.findall(text or "") if normalize_phone(m)}
    return found


def known_targets(memory: Any) -> tuple[set[str], set[str]]:
    """Contacts already in memory: entity identifiers plus the profile email."""
    emails: set[str] = set()
    phones: set[str] = set()
    if memory is None:
        return emails, phones
    try:
        for entity in memory.list_entities("person"):
            identifiers = entity.get("identifiers") or {}
            if identifiers.get("email"):
                emails.add(str(identifiers["email"]).strip().lower())
            if identifiers.get("phone"):
                phones.add(normalize_phone(identifiers["phone"]))
        profile_email = (memory.get_profile("email") or {}).get("value", "")
        if profile_email:
            emails.add(str(profile_email).strip().lower())
    except Exception:
        pass  # an unreadable memory must not block a user-typed send
    return emails, phones


def _known(value: str, emails: set[str], phones: set[str], typed: set[str]) -> bool:
    low = value.strip().lower()
    if "@" in low:
        return low in emails or low in typed
    digits = normalize_phone(low)
    return bool(digits) and (digits in phones or digits in typed)


def check_text(memory: Any, text: str, user_typed: set[str] | None = None) -> dict[str, Any]:
    """What action targets this (untrusted) text tries to introduce, and which are unknown.

    URLs are always unknown: a link from untrusted content is never a destination.
    """
    emails, phones = known_targets(memory)
    typed = {t.strip().lower() for t in (user_typed or set()) if str(t).strip()}
    typed |= {normalize_phone(t) for t in typed if "@" not in t}
    found = list(EMAIL_RE.findall(text or "")) + list(PHONE_RE.findall(text or ""))
    found += list(URL_RE.findall(text or ""))
    unknown = [t for t in found if t.startswith(("http://", "https://", "www.")) or not _known(t, emails, phones, typed)]
    return {"targets": found, "unknown": unknown, "blocked": bool(unknown)}


def authorize_send(memory: Any, recipients: list[str], user_typed: set[str] | None = None) -> list[str]:
    """The recipients that may not be sent to; empty means allowed.

    A recipient is allowed when it is a known contact email or phone, or the
    user typed it this turn (the address is in the message they sent).
    """
    emails, phones = known_targets(memory)
    typed = {t.strip().lower() for t in (user_typed or set()) if str(t).strip()}
    typed |= {normalize_phone(t) for t in typed if "@" not in t}
    return [r for r in recipients if r and not _known(r, emails, phones, typed)]
