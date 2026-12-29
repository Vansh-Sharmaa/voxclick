"""Prefix-locked ``readAhead`` model priming.

While the user is still talking, send one tiny ``max_tokens=1`` request to the
provider that will handle the turn. Providers share an ``httpx.AsyncClient``
pool per origin and event loop (:mod:`voxclick.providers._http`), so this warms
TCP/TLS/HTTP/2 *and* the provider's cached prompt prefix before the final
transcript arrives.

A naive prime with a different ``systemInstruction`` warms only the socket:
provider prefix caches require a byte-identical prefix starting at token 0, so
the real turn's system prompt, history and image tokens are all re-prefilled.
:func:`canonical_system` therefore reproduces the planner's exact system
prompt, and the brain passes the speculative screen frame so the image prefix
matches too. A prime is strictly best-effort: it never executes anything and
never raises into the WebSocket receive loop.
"""

from __future__ import annotations

import asyncio
import time
from dataclasses import dataclass
from typing import Any

from .providers import get_provider
from .types import Frame, Message

PRIME_MAX_TOKENS = 1
PRIME_TIMEOUT_S = 12.0
_PRIME_SYSTEM = "Warm-up only. Output a single space."
_PRIME_USER = "Ready."


@dataclass(frozen=True)
class PrimeResult:
    ok: bool
    ms: float
    reason: str = ""


def canonical_system(cfg: Any) -> str:
    """Reproduce the planner system prompt for the session's BrainConfig.

    Mirrors the flags in ``brain/loop.py`` where the real turn builds its
    ``Message("system", prompt)``. Used only when the planner has not yet
    recorded its exact prompt on this session.
    """
    from .brain.prompt import system_prompt

    return system_prompt(
        getattr(cfg, "coordinate_space", "auto"),
        pointer=not getattr(cfg, "guide", False) and not getattr(cfg, "lite_mode", False),
        elements=bool(getattr(cfg, "a11y_first", True)) and not getattr(cfg, "lite_mode", False),
        guide=bool(getattr(cfg, "guide", False)),
        platform=getattr(cfg, "platform", None),
        language=getattr(cfg, "language", "") or "",
        app_client=bool(getattr(cfg, "app_client", False)),
        draw=bool(getattr(cfg, "draw", True)) and not getattr(cfg, "lite_mode", False),
        draw_visible=bool(getattr(cfg, "draw_visible", False)) and not getattr(cfg, "lite_mode", False),
        voice_profile=getattr(cfg, "voice_profile", "") or "",
        plans=bool(getattr(cfg, "plans", False)),
        named_tools=bool(getattr(cfg, "named_tools", False)),
        reminders=getattr(cfg, "schedules", None) is not None,
        lite_mode=bool(getattr(cfg, "lite_mode", False)),
    )


async def prime_stream(
    provider,
    *,
    frame: Frame | None = None,
    system: str | None = None,
    user: str | None = None,
    timeout_s: float = PRIME_TIMEOUT_S,
) -> PrimeResult:
    """Run one minimal stream on `provider` and stop at the first delta.

    `system`/`user` default to the legacy short warm-up strings for callers
    without session context; the brain passes the canonical prompt so the
    provider's prefix cache can actually be reused on the real turn.
    """
    t0 = time.monotonic()
    messages = [
        Message("system", _PRIME_SYSTEM if system is None else system),
        Message("user", _PRIME_USER if user is None else user),
    ]
    images = (frame,) if frame is not None else ()

    async def _once() -> None:
        async for _ in provider.stream(messages, images=images, max_tokens=PRIME_MAX_TOKENS):
            return

    try:
        async with asyncio.timeout(timeout_s):
            await _once()
        return PrimeResult(True, round((time.monotonic() - t0) * 1000, 1))
    except Exception as exc:  # noqa: BLE001 - priming must never break a turn
        return PrimeResult(False, round((time.monotonic() - t0) * 1000, 1), type(exc).__name__)


async def prime_spec(
    spec: str,
    config,
    *,
    frame: Frame | None = None,
    system: str | None = None,
    user: str | None = None,
) -> PrimeResult:
    """Resolve `spec` and prime it. Used by the `readahead.prime` client event."""
    try:
        provider = get_provider(spec, config)
    except Exception as exc:  # noqa: BLE001
        return PrimeResult(False, 0.0, type(exc).__name__)
    return await prime_stream(provider, frame=frame, system=system, user=user)
