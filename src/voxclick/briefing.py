"""Deterministic morning / daily briefing for VoxClick.

Builds a concise summary from ``today.snapshot`` and (when online and
configured) ``ToolBelt`` (weather, news, calendar, unread mail), with
graceful offline/blackout fallback. No 10-feed dashboard, no new external APIs.
"""

from __future__ import annotations

import asyncio
from datetime import datetime
from typing import Any

from .blackout import is_blackout
from .today import snapshot


def _greeting(now: float | None = None) -> str:
    hour = (datetime.fromtimestamp(now) if now is not None else datetime.now()).hour
    if hour < 12:
        return "Good morning."
    if hour < 17:
        return "Good afternoon."
    return "Good evening."


async def generate_briefing_async(
    cfg: Any,
    *,
    belt: Any = None,
    now: float | None = None,
) -> dict[str, Any]:
    """Build a deterministic briefing dict with sections and plain summary text."""
    snap = snapshot(cfg, now=now)
    sections: list[str] = []

    due = snap.get("due") or []
    if due:
        items = "; ".join(f"{r.get('text', '')} ({r.get('when', '')})" for r in due[:4])
        sections.append(f"Scheduled ({len(due)}): {items}")
    else:
        sections.append("Scheduled: nothing due.")

    commits = snap.get("commitments") or []
    if commits:
        items = "; ".join(str(c.get("content", "")) for c in commits[:3])
        sections.append(f"Open commitments ({len(commits)}): {items}")

    yday = str(snap.get("yesterday") or "").strip()
    if yday:
        sections.append(f"Yesterday: {yday}")

    offline = is_blackout(cfg)
    if belt is not None and not offline:
        # Weather
        try:
            loc = getattr(getattr(belt, "settings", None), "weather_location", "") or ""
            if loc:
                w = await belt.weather(loc)
                if isinstance(w, dict) and w.get("summary"):
                    temp = w.get("temperature_c")
                    sky = str(w["summary"])
                    sections.append(f"Weather: {temp}°C, {sky}" if temp is not None else f"Weather: {sky}")
        except Exception:
            pass

        # Calendar
        try:
            ok, _ = belt.available("calendar")
            if ok:
                cal = await belt.calendar_events("today")
                events = cal.get("events") if isinstance(cal, dict) else None
                if events:
                    sections.append(f"Calendar today ({len(events)}): " + "; ".join(str(e.get("summary", "")) for e in events[:3]))
        except Exception:
            pass

        # Unread mail
        try:
            ok, _ = belt.available("email")
            if ok:
                mail = await belt.emails_latest(n=3)
                msgs = mail if isinstance(mail, list) else (mail.get("messages") if isinstance(mail, dict) else None)
                if msgs:
                    sections.append(f"Recent mail ({len(msgs)}): " + "; ".join(str(m.get("subject", "")) for m in msgs[:3]))
        except Exception:
            pass

        # News
        try:
            ok, _ = belt.available("web")
            if ok:
                n = await belt.news(max_results=3)
                res = n.get("results") if isinstance(n, dict) else None
                if res:
                    sections.append("Headlines: " + "; ".join(str(r.get("title", "")) for r in res[:3]))
        except Exception:
            pass
    elif offline:
        sections.append("Offline/Blackout mode active: skipped network feeds.")

    greeting = _greeting(now)
    text = greeting + "\n" + "\n".join(f"- {s}" for s in sections)
    return {
        "greeting": greeting,
        "offline": offline,
        "sections": sections,
        "text": text,
    }


def generate_briefing(cfg: Any, *, belt: Any = None, now: float | None = None) -> dict[str, Any]:
    """Synchronous wrapper for CLI and non-async callers."""
    try:
        asyncio.get_running_loop()
    except RuntimeError:
        return asyncio.run(generate_briefing_async(cfg, belt=belt, now=now))
    # Fallback if called inside a running loop without await: local snapshot only.
    snap = snapshot(cfg, now=now)
    greeting = _greeting(now)
    due = snap.get("due") or []
    sections = [f"Scheduled ({len(due)})." if due else "Scheduled: nothing due."]
    if snap.get("yesterday"):
        sections.append(f"Yesterday: {snap['yesterday']}")
    return {
        "greeting": greeting,
        "offline": is_blackout(cfg),
        "sections": sections,
        "text": greeting + "\n" + "\n".join(f"- {s}" for s in sections),
    }
