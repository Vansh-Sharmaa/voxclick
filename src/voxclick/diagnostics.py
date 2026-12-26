"""Self-diagnostics for desktop readiness (ported from OpenSky app/diagnostics.js).

Recognises `check my computer` and `use this window` before any model call,
and probes screen capture, display bounds/scale, keyboard focus, pointer
position, and voice readiness without leaking raw coordinates or image bytes.
"""

from __future__ import annotations

import inspect
import math
import re
import sys
from dataclasses import dataclass
from typing import Any, Callable

_PREFIX_RE = re.compile(
    r"^(?:hey[,\s]+)?voxclick[,.!]?\s+|^(?:please[,\s]+)?(?:can|could)\s+you\s+|^please[,\s]+",
    re.I,
)
_RESERVED_RE = re.compile(r"^(?:use this window|check my computer)\b", re.I)


@dataclass(frozen=True)
class CheckRow:
    name: str
    ok: bool
    detail: str
    skipped: bool = False


def desktop_command(text: str) -> str | None:
    """Recognise `use this window` or `check my computer` (or `invalid` if malformed)."""
    line = " ".join(str(text or "").strip().split())
    line = _PREFIX_RE.sub("", line).strip()
    line = line.rstrip(".!?。").strip().lower()
    if line == "use this window":
        return "window"
    if line == "check my computer":
        return "check"
    if _RESERVED_RE.match(line):
        return "invalid"
    return None


async def _call_probe(fn: Callable[[], Any] | None) -> Any:
    if fn is None:
        return None
    try:
        res = fn()
        if inspect.isawaitable(res):
            return await res
        return res
    except Exception:
        return None


def _available(value: Any) -> bool:
    return value in ("ready", "test", True)


async def computer_check(
    *,
    platform: str = sys.platform,
    permissions: dict[str, Any] | None = None,
    restricted: bool = False,
    capture: Callable[[], Any] | None = None,
    display: Callable[[], Any] | None = None,
    focus: Callable[[], Any] | None = None,
    pointer: Callable[[], Any] | None = None,
    voice: str = "off",
    speech: Callable[[], Any] | None = None,
) -> list[CheckRow]:
    """Run non-destructive desktop readiness probes and return structured rows."""
    perms = permissions or {}
    rows: list[CheckRow] = []

    screen_ok = (
        not restricted
        and _available(perms.get("screen"))
        and bool(await _call_probe(capture))
    )
    if restricted:
        screen_msg = "One window only is on. Screen test skipped."
    elif screen_ok:
        screen_msg = "The test picture was discarded."
    elif platform == "win32":
        screen_msg = "VoxClick couldn't see the screen. Check screen capture in Windows Settings."
    elif platform.startswith("linux") and _available(perms.get("screen")):
        screen_msg = "VoxClick couldn't see the screen."
    else:
        screen_msg = "Turn on screen access and reopen VoxClick."
    rows.append(CheckRow("Screen capture", screen_ok, screen_msg, skipped=bool(restricted)))

    monitor = await _call_probe(display)
    bounds = (monitor or {}).get("bounds") if isinstance(monitor, dict) else getattr(monitor, "bounds", None)
    if isinstance(bounds, dict):
        x, y, w, h = bounds.get("x"), bounds.get("y"), bounds.get("width"), bounds.get("height")
    elif bounds is not None:
        x = getattr(bounds, "x", None)
        y = getattr(bounds, "y", None)
        w = getattr(bounds, "width", None)
        h = getattr(bounds, "height", None)
    else:
        x = y = w = h = None
    scale = (monitor or {}).get("scaleFactor") if isinstance(monitor, dict) else getattr(monitor, "scaleFactor", None)
    if scale is None and isinstance(monitor, dict):
        scale = monitor.get("scale")
    elif scale is None and monitor is not None:
        scale = getattr(monitor, "scale", None)

    valid_display = (
        all(isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v) for v in (x, y, w, h, scale))
        and w > 0
        and h > 0
        and scale > 0
    )
    rows.append(
        CheckRow(
            "Display",
            valid_display,
            f"{int(w)} × {int(h)} · {round(scale * 100)}%" if valid_display else "Check your display selection.",
        )
    )

    input_avail = _available(perms.get("input"))
    focus_ok = input_avail and bool(await _call_probe(focus))
    focus_skipped = focus is None and input_avail
    if focus_ok:
        focus_msg = "The active window was identified."
    elif focus_skipped:
        focus_msg = "This desktop can't report keyboard focus."
    else:
        focus_msg = "Check input access and focus a window."
    rows.append(CheckRow("Keyboard focus", focus_ok, focus_msg, skipped=focus_skipped))

    point = await _call_probe(pointer)
    px = point.get("x") if isinstance(point, dict) else getattr(point, "x", None)
    py = point.get("y") if isinstance(point, dict) else getattr(point, "y", None)
    pointer_ok = (
        valid_display
        and isinstance(px, (int, float))
        and isinstance(py, (int, float))
        and not isinstance(px, bool)
        and not isinstance(py, bool)
        and math.isfinite(px)
        and math.isfinite(py)
        and x <= px < x + w
        and y <= py < y + h
    )
    rows.append(
        CheckRow(
            "Pointer",
            pointer_ok,
            "Position checked without clicking." if pointer_ok else "Move the pointer onto the selected display.",
        )
    )

    if voice == "off":
        rows.append(CheckRow("Voice", True, "Voice is off.", skipped=True))
    elif not _available(perms.get("mic")):
        rows.append(CheckRow("Voice", False, "Check microphone access."))
    elif voice == "remote":
        rows.append(CheckRow("Voice", True, "Online voice was not tested.", skipped=True))
    else:
        speech_ok = bool(await _call_probe(speech))
        rows.append(
            CheckRow(
                "Voice",
                speech_ok,
                "Local speech is ready." if speech_ok else "Check local speech setup.",
            )
        )
    return rows


def format_computer_check(rows: list[CheckRow]) -> str:
    """Format diagnostic rows as a concise multi-line summary."""
    parts = []
    for row in rows:
        tag = "SKIP" if row.skipped else ("OK" if row.ok else "FAIL")
        parts.append(f"[{tag}] {row.name}: {row.detail}")
    return "\n".join(parts)
