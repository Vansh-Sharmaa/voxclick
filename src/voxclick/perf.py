"""Performance budget dashboard (Phase 5).

Reads measurements the app already keeps — C# `LatencyTrace` summaries in
`startup-error.log`, Python `turn_done.ttft_ms` telemetry, `turns.jsonl` turn
latency, and job `events.jsonl` tool/completion timings — and compares their
p95 against explicit budgets. Nothing here runs a benchmark or calls a model:
it is a read-only view over local logs.
"""

from __future__ import annotations

import json
import math
import os
import re
from datetime import datetime
from pathlib import Path
from statistics import median
from typing import Any

from .telemetry import iter_run

# Budgets are p95 ceilings in milliseconds. They are high enough for local
# models with headroom, low enough that a lost streaming path, an extra model
# round-trip or a stalled job fails the panel.
BUDGETS: dict[str, float] = {
    "startup": 2500.0,
    "ui_paint": 4000.0,
    "first_token": 2000.0,
    "turn_latency": 6000.0,
    "tool_latency": 5000.0,
    "job_completion": 300000.0,
}

LABELS: dict[str, str] = {
    "startup": "Startup",
    "ui_paint": "UI paint",
    "first_token": "First token",
    "turn_latency": "Turn latency",
    "tool_latency": "Tool latency",
    "job_completion": "Job completion",
}

SOURCES: dict[str, str] = {
    "startup": "startup-error.log (LatencyTrace)",
    "ui_paint": "startup-error.log (LatencyTrace)",
    "first_token": "runs/*.jsonl turn_done.ttft_ms",
    "turn_latency": "turns.jsonl",
    "tool_latency": "jobs/*/events.jsonl tool_ok",
    "job_completion": "jobs/*/events.jsonl",
}

_RUN_FILES = 10
_JOB_FILES = 30
_MAX_ROWS = 500
_TURN_LINES = 1000
_STARTUP_LINES = 10000
_LATENCY_HEADER = re.compile(r"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} latency (.+)$")
_TOTAL_MS = re.compile(r"\btotal\s+([0-9]+(?:\.[0-9]+)?)\s*ms\b")


def _percentiles(values: list[float]) -> tuple[float | None, float | None]:
    clean = sorted(v for v in values if isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v) and v >= 0)
    if not clean:
        return None, None
    p50 = float(median(clean))
    idx = max(0, math.ceil(0.95 * len(clean)) - 1)
    return round(p50, 1), round(float(clean[idx]), 1)


def _jsonl(path: Path) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return rows
    for line in text.splitlines()[-_MAX_ROWS:]:
        try:
            row = json.loads(line)
        except json.JSONDecodeError:
            continue  # a torn tail must not hide earlier rows
        if isinstance(row, dict):
            rows.append(row)
    return rows


def _turn_samples(cfg) -> list[float]:
    path = Path(getattr(cfg, "data_dir", "") or "") / "turns.jsonl"
    values: list[float] = []
    try:
        lines = path.read_text(encoding="utf-8", errors="replace").splitlines()[-_TURN_LINES:]
    except OSError:
        return values
    for line in lines:
        try:
            row = json.loads(line)
        except json.JSONDecodeError:
            continue
        if not isinstance(row, dict) or row.get("phase") != "end":
            continue
        ms = row.get("ms")
        if isinstance(ms, (int, float)) and not isinstance(ms, bool) and ms >= 0:
            values.append(float(ms))
    return values


def _ttft_samples(cfg) -> list[float]:
    runs = Path(getattr(cfg, "runs_dir", "") or "")
    if not runs.is_dir():
        return []
    files = sorted(runs.glob("*.jsonl"), key=lambda p: p.stat().st_mtime, reverse=True)[:_RUN_FILES]
    values: list[float] = []
    for path in files:
        try:
            for event in iter_run(path):
                if event.get("type") != "turn_done":
                    continue
                ttft = event.get("ttft_ms")
                if isinstance(ttft, (int, float)) and not isinstance(ttft, bool) and ttft > 0:
                    values.append(float(ttft))
        except (OSError, ValueError):
            continue
    return values[-_MAX_ROWS:]


def _parse_ts(value: Any) -> datetime | None:
    if not isinstance(value, str) or not value:
        return None
    try:
        return datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError:
        return None


def _job_samples(cfg) -> tuple[list[float], list[float]]:
    jobs = Path(getattr(cfg, "data_dir", "") or "") / "jobs"
    if not jobs.is_dir():
        return [], []
    dirs = sorted((p for p in jobs.iterdir() if p.is_dir()), key=lambda p: p.stat().st_mtime, reverse=True)[:_JOB_FILES]
    tool_ms: list[float] = []
    job_ms: list[float] = []
    for folder in dirs:
        rows = _jsonl(folder / "events.jsonl")
        started: datetime | None = None
        finished: datetime | None = None
        for row in rows:
            kind = row.get("type")
            data = row.get("data") if isinstance(row.get("data"), dict) else {}
            if kind == "tool_ok":
                ms = data.get("ms")
                if isinstance(ms, (int, float)) and not isinstance(ms, bool) and ms >= 0:
                    tool_ms.append(float(ms))
            elif kind == "job_started" and started is None:
                started = _parse_ts(row.get("ts"))
            elif kind in ("job_finished", "job_failed", "finalized"):
                parsed = _parse_ts(row.get("ts"))
                if parsed is not None:
                    finished = parsed
                    if kind in ("job_finished", "job_failed"):
                        break
        if started is not None and finished is not None:
            diff = (finished - started).total_seconds() * 1000.0
            if diff >= 0:
                job_ms.append(diff)
    return tool_ms[-_MAX_ROWS:], job_ms[-_JOB_FILES:]


def startup_log_path(cfg) -> Path:
    explicit = getattr(cfg, "startup_log", None) or os.environ.get("VOXCLICK_STARTUP_LOG")
    if explicit:
        return Path(explicit)
    candidates: list[Path] = []
    data_dir = getattr(cfg, "data_dir", None)
    if data_dir:
        candidates.append(Path(data_dir) / "startup-error.log")
    local = os.environ.get("LOCALAPPDATA")
    if local:
        candidates.append(Path(local) / "VoxClick" / "startup-error.log")
    for candidate in candidates:
        if candidate.exists():
            return candidate
    return candidates[0] if candidates else Path("startup-error.log")


def _startup_samples(path: Path) -> dict[str, list[float]]:
    found: dict[str, list[float]] = {"startup": [], "notch-paint": []}
    try:
        lines = path.read_text(encoding="utf-8", errors="replace").splitlines()[-_STARTUP_LINES:]
    except OSError:
        return found
    pending: str | None = None
    for line in lines:
        match = _LATENCY_HEADER.match(line.strip())
        if match:
            pending = match.group(1).strip()
            continue
        if pending is None:
            continue
        total = _TOTAL_MS.search(line)
        if total and pending in found:
            found[pending].append(float(total.group(1)))
        pending = None
    return found


def _metric(key: str, values: list[float]) -> dict[str, Any]:
    p50, p95 = _percentiles(values)
    budget = BUDGETS[key]
    ok = True if p95 is None else p95 <= budget
    return {
        "key": key,
        "label": LABELS[key],
        "source": SOURCES[key],
        "unit": "ms",
        "samples": len(values),
        "p50": p50,
        "p95": p95,
        "budget_p95": budget,
        "ok": ok,
    }


def performance(cfg) -> dict[str, Any]:
    """Every performance budget line in one dict, read from local logs only."""
    turns = _turn_samples(cfg)
    ttft = _ttft_samples(cfg)
    tool_ms, job_ms = _job_samples(cfg)
    startup_log = _startup_samples(startup_log_path(cfg))

    metrics = [
        _metric("startup", startup_log["startup"]),
        _metric("ui_paint", startup_log["notch-paint"]),
        _metric("first_token", ttft),
        _metric("turn_latency", turns),
        _metric("tool_latency", tool_ms),
        _metric("job_completion", job_ms),
    ]
    return {
        "ok": all(m["ok"] for m in metrics),
        "metrics": metrics,
    }


def format_lines(view: dict[str, Any]) -> list[str]:
    lines = [f"performance: {'PASS' if view.get('ok') else 'FAIL'}"]
    for m in view.get("metrics", []):
        p50 = "-" if m["p50"] is None else f"{m['p50']:.0f}"
        p95 = "-" if m["p95"] is None else f"{m['p95']:.0f}"
        status = "ok" if m["ok"] else "OVER"
        lines.append(
            f"  {m['label']:<15} p50={p50:>6}ms p95={p95:>6}ms budget={m['budget_p95']:.0f}ms "
            f"n={m['samples']:<4} {status}"
        )
    return lines
