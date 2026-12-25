"""Transient provider error classification and fallback helpers."""

from __future__ import annotations

import asyncio
import re

import httpx

OFFLINE_VENDORS = frozenset({"ollama", "lmstudio", "vllm", "local", "local-only", "offline"})

_AUTH_RE = re.compile(
    r"\b(?:401|403|unauthorized|forbidden|invalid[\s_-]?api[\s_-]?key|authentication|"
    r"no\s+[a-z0-9_]+\s+api\s+key|permission[\s_-]?denied|account\s+disabled)\b",
    re.I,
)
_BAD_REQUEST_RE = re.compile(
    r"\b(?:400|404|422|bad[\s_-]?request|model[\s_-]?not[\s_-]?found|unknown\s+provider|"
    r"invalid[\s_-]?request|validation[\s_-]?error|content[\s_-]?policy|safety)\b",
    re.I,
)
_TRANSIENT_RE = re.compile(
    r"\b(?:429|500|502|503|504|529|rate[\s_-]?limit|too\s+many\s+requests|"
    r"timeout|timed\s+out|connection|connect[\s_-]?error|dns|name\s+resolution|"
    r"unavailable|overloaded|service\s+unavailable|bad\s+gateway|gateway\s+timeout|"
    r"reset\s+by\s+peer|broken\s+pipe|eof|temporarily)\b",
    re.I,
)


def is_transient_provider_error(exc: BaseException) -> bool:
    """True only for transient availability/rate-limit/network errors.

    Never falls back on cancellation, auth errors (401/403), invalid config/model,
    or safety/validation errors.
    """
    if isinstance(exc, (asyncio.CancelledError, KeyboardInterrupt, ValueError)):
        return False
    if isinstance(exc, (TimeoutError, ConnectionError, httpx.TimeoutException, httpx.NetworkError)):
        return True
    msg = str(exc or "")
    if _AUTH_RE.search(msg) or _BAD_REQUEST_RE.search(msg):
        return False
    return bool(_TRANSIENT_RE.search(msg))


_RATE_LIMIT_RE = re.compile(r"\b(?:429|rate[\s_-]?limit|too\s+many\s+requests)\b", re.I)
_SERVER_RE = re.compile(r"\b(?:500|502|503|504|529|overloaded|unavailable|bad\s+gateway)\b", re.I)
_TIMEOUT_RE = re.compile(r"\b(?:timeout|timed\s+out|gateway\s+timeout)\b", re.I)


def provider_cooldown_seconds(exc: BaseException) -> float:
    """How long to skip a provider after a transient failure.

    Mirrors the GUI failover windows so a rate-limited provider is not retried
    on every turn before falling back.
    """
    msg = str(exc or "")
    if _RATE_LIMIT_RE.search(msg):
        return 20.0
    if _SERVER_RE.search(msg):
        return 5.0
    if _TIMEOUT_RE.search(msg):
        return 5.0
    if isinstance(exc, ConnectionError) or re.search(
        r"\b(?:connection|connect[\s_-]?error|dns|name\s+resolution|reset\s+by\s+peer|broken\s+pipe|eof)\b",
        msg,
        re.I,
    ):
        return 3.0
    return 5.0
