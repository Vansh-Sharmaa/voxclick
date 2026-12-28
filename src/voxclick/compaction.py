"""Token-aware context compaction with identifier preservation.

Estimates token count at ``chars / 4``. When conversation history exceeds a
configured token budget, older turns are compacted into a bounded summary
while preserving file paths, URLs, UUIDs, SHA hashes, IP addresses, and Windows
paths verbatim. Recent turns remain intact.
"""

from __future__ import annotations

import re
from typing import Any, Sequence

DEFAULT_TOKEN_BUDGET = 1200
DEFAULT_KEEP_RECENT = 4
DEFAULT_SUMMARY_CHARS = 900

_IDENTIFIER_RE = re.compile(
    r"(?:"
    r"[A-Za-z]:\\(?:[^\s,;\"'<>|]+)"  # Windows paths
    r"|/(?:[\w.-]+/)+[\w.-]+"  # POSIX paths
    r"|https?://[^\s<>\"']+"  # URLs
    r"|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}"  # UUIDs
    r"|\b[0-9a-fA-F]{16,64}\b"  # SHA/hex hashes
    r"|\b(?:\d{1,3}\.){3}\d{1,3}(?::\d{1,5})?\b"  # IPv4(:port)
    r")"
)


def estimate_tokens(text: str) -> int:
    """Fast token estimate using ``len(text) // 4``."""
    if not text:
        return 0
    return max(1, len(text) // 4)


def extract_identifiers(text: str) -> list[str]:
    """Extract unique paths, URLs, UUIDs, hashes, and IPs in order of appearance."""
    seen: set[str] = set()
    out: list[str] = []
    for match in _IDENTIFIER_RE.findall(text or ""):
        token = match.rstrip(".,;:)")
        if token and token not in seen:
            seen.add(token)
            out.append(token)
    return out


def _entry_to_text(item: Any) -> str:
    if isinstance(item, (tuple, list)) and len(item) >= 2:
        req = str(item[0] or "").strip()
        res = str(item[1] or "").strip()
        return f"User: {req} -> Assistant: {res}"
    if isinstance(item, dict):
        req = str(item.get("request") or item.get("heard") or item.get("user") or "").strip()
        res = str(item.get("result") or item.get("reply") or item.get("assistant") or "").strip()
        return f"User: {req} -> Assistant: {res}"
    return str(item or "").strip()


def compact_history(
    history: Sequence[Any],
    *,
    token_budget: int = DEFAULT_TOKEN_BUDGET,
    keep_recent: int = DEFAULT_KEEP_RECENT,
    max_summary_chars: int = DEFAULT_SUMMARY_CHARS,
) -> str:
    """Format ``history`` within ``token_budget``, compacting older turns.

    Recent ``keep_recent`` entries are preserved verbatim; older entries are
    compressed into a bounded summary that retains all extracted identifiers.
    """
    items = list(history or [])
    if not items:
        return ""

    lines = [_entry_to_text(x) for x in items if _entry_to_text(x)]
    if not lines:
        return ""

    full = "\n".join(lines)
    if estimate_tokens(full) <= token_budget or len(lines) <= keep_recent:
        return full

    split = max(0, len(lines) - keep_recent)
    older = lines[:split]
    recent = lines[split:]

    identifiers: list[str] = []
    seen_ids: set[str] = set()
    snippets: list[str] = []
    for line in older:
        for ident in extract_identifiers(line):
            if ident not in seen_ids:
                seen_ids.add(ident)
                identifiers.append(ident)
        compact_line = " ".join(line.split())
        snippets.append(compact_line[:110] + ("..." if len(compact_line) > 110 else ""))

    summary_parts = ["Earlier summary: " + " | ".join(snippets)]
    if identifiers:
        summary_parts.append("Preserved identifiers: " + ", ".join(identifiers))

    summary = "\n".join(summary_parts)
    if len(summary) > max_summary_chars:
        id_block = ("Preserved identifiers: " + ", ".join(identifiers)) if identifiers else ""
        avail = max(80, max_summary_chars - len(id_block) - 2)
        head = summary_parts[0][:avail].rstrip() + "..."
        summary = f"{head}\n{id_block}".strip() if id_block else head

    recent_block = "\n".join(recent)
    return f"{summary}\n\nRecent turns:\n{recent_block}".strip()
