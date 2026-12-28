"""What's new / release notes shown after an update (OpenUltron-style)."""

from __future__ import annotations

from importlib.metadata import PackageNotFoundError, version as pkg_version

NOTES: tuple[tuple[str, tuple[str, ...]], ...] = (
    (
        "New in this build",
        (
            "Blackout privacy mode (`voxclick blackout on|off|status`) locks VoxClick to local models, local STT, and blocks outbound network tools.",
            "Self-reflection lessons (`voxclick lessons list|clear`), live context snapshot, 45-day memory decay with immunity, and entity continuity.",
            "Daily markdown diary (`voxclick diary`), morning briefing (`voxclick briefing`), interval schedules (e.g. 'every 30 minutes'), local document RAG (`voxclick docs ingest|ask`), regex-first smart router, TTL reflex cache, workspace confinement, voice style presets, and safe plugin drafts.",
        ),
    ),
    (
        "Live 3D Lessons",
        (
            "Ask “how does an electric motor work?”, “explain gravity” or “what is DNA?” — VoxClick builds and "
            "animates a small 3D model beside you, one spoken sentence at a time.",
            "Say “pause”, “go back”, “restart”, “slower”, “faster” or “close” to control the lesson; follow-up "
            "questions change the model already on stage instead of starting over.",
            "Hand-checked lessons play instantly; new topics are written and animated by your configured model. "
            "Ten CC0 starter models remain available for explicit “show me a 3D torus” requests.",
        ),
    ),
    (
        "Faster first response",
        (
            "readAhead primes the planner with a one-token call while you are still speaking, "
            "warming TLS/HTTP/2 before the final transcript arrives.",
            "Instant OS controls (volume, media, window snap) and Windows Settings deep links run locally with no model call.",
        ),
    ),
    (
        "Safer actions",
        (
            "ActionPolicy refuses risky quit/close/delete shortcuts your request never asked for.",
            "Every tool result is scrubbed for passwords, OTPs, card numbers and private keys before any model sees it.",
        ),
    ),
    (
        "Camera and speaker",
        (
            "Webcam vision attaches one in-memory frame to a question about you; nothing is saved.",
            "Voice ID enrolls three phrases and stores only a local speaker vector.",
        ),
    ),
    (
        "Documents and PC care",
        (
            "Read whole PDF, Word, Excel, PowerPoint, CSV, JSON and Markdown files with redaction.",
            "PC care reports disk, memory, top processes and exact Windows Settings panes — read-only.",
        ),
    ),
    (
        "Notch & plugins",
        (
            "Switchable Terminal and Nixi notch themes, plus a setting to appear in screenshots.",
            "Approved single-file user plugins with SHA-256 pinning and timeout protection.",
        ),
    ),
)


def version() -> str:
    try:
        return pkg_version("voxclick")
    except PackageNotFoundError:
        return "0.2.0"


def notes(*, json_ready: bool = False) -> list[dict] | str:
    payload = [{"section": title, "items": list(items)} for title, items in NOTES]
    if json_ready:
        import json

        return json.dumps({"version": version(), "sections": payload}, ensure_ascii=False, indent=2)
    return payload


def render_text() -> str:
    lines = [f"VoxClick {version()} — what's new", ""]
    for title, items in NOTES:
        lines.append(f"## {title}")
        lines.extend(f"- {item}" for item in items)
        lines.append("")
    return "\n".join(lines).rstrip()


def render_html() -> str:
    import html

    parts = [
        "<!doctype html><meta charset='utf-8'><title>VoxClick — What's new</title>",
        "<style>body{background:#0a0a0b;color:#ededed;font:14px 'Segoe UI',sans-serif;max-width:720px;margin:48px auto;padding:0 24px}"
        "h1{font:700 20px 'Cascadia Mono',monospace;letter-spacing:.08em}h2{font:700 13px 'Cascadia Mono',monospace;"
        "color:#3882f6;letter-spacing:.1em;margin-top:28px}li{margin:8px 0;color:#b8b8c0;line-height:1.5}"
        ".tag{color:#fd4157}</style>",
        f"<h1><span class='tag'>✦</span> VOXCLICK {html.escape(version())} — WHAT'S NEW</h1>",
    ]
    for title, items in NOTES:
        parts.append(f"<h2>{html.escape(title.upper())}</h2><ul>")
        parts.extend(f"<li>{html.escape(item)}</li>" for item in items)
        parts.append("</ul>")
    return "".join(parts)
