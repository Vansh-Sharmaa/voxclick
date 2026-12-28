"""Deterministic daily diary under ``<data_dir>/diary/YYYY-MM-DD.md``.

Appends session summaries, actions taken, routines fired, and reminders
without any LLM calls. Provides a short "yesterday" excerpt for ``today.snapshot``.
"""

from __future__ import annotations

import os
from datetime import date, datetime, timedelta
from pathlib import Path
from typing import Any


class DiaryStore:
    """Append-only markdown diary partitioned by local calendar date."""

    def __init__(self, data_dir: str | os.PathLike) -> None:
        self.diary_dir = Path(data_dir) / "diary"
        self.diary_dir.mkdir(parents=True, exist_ok=True)

    def path_for(self, day: date | str | None = None) -> Path:
        if isinstance(day, str):
            return self.diary_dir / f"{day.strip()}.md"
        d = day or date.today()
        return self.diary_dir / f"{d.isoformat()}.md"

    def append(
        self,
        title: str,
        body: str = "",
        *,
        kind: str = "entry",
        day: date | str | None = None,
        now: float | None = None,
    ) -> Path:
        path = self.path_for(day)
        dt = datetime.fromtimestamp(now) if now is not None else datetime.now()
        stamp = dt.strftime("%H:%M")
        clean_title = " ".join(str(title or "").split())
        clean_body = str(body or "").strip()
        lines = [f"## {stamp} — {kind}"]
        if clean_title:
            lines.append(clean_title)
        if clean_body:
            lines.append(clean_body)
        lines.append("")
        with path.open("a", encoding="utf-8") as fh:
            fh.write("\n".join(lines) + "\n")
        return path

    def read(self, day: date | str | None = None) -> str:
        path = self.path_for(day)
        if not path.is_file():
            return ""
        try:
            return path.read_text(encoding="utf-8", errors="replace")
        except OSError:
            return ""

    def recent(self, n: int = 7) -> list[dict[str, str]]:
        if not self.diary_dir.is_dir():
            return []
        files = sorted(p for p in self.diary_dir.glob("*.md") if p.is_file())[-max(1, int(n)):]
        out: list[dict[str, str]] = []
        for path in files:
            try:
                text = path.read_text(encoding="utf-8", errors="replace")
            except OSError:
                continue
            excerpt = ""
            for line in text.splitlines():
                s = line.strip()
                if s and not s.startswith("#"):
                    excerpt = s[:160]
                    break
            out.append({"date": path.stem, "path": str(path), "excerpt": excerpt})
        return out

    def yesterday_excerpt(self, *, today_date: date | None = None, max_chars: int = 260) -> str:
        ref = today_date or date.today()
        yday = ref - timedelta(days=1)
        text = self.read(yday)
        if not text:
            return ""
        lines = [ln.strip() for ln in text.splitlines() if ln.strip() and not ln.strip().startswith("#")]
        if not lines:
            return ""
        joined = " | ".join(lines)
        return joined if len(joined) <= max_chars else joined[: max_chars - 1].rstrip() + "…"
