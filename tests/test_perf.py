"""Performance budget dashboard: read local logs, compare p95 to budgets."""

from __future__ import annotations

import json
from pathlib import Path

from voxclick import perf


def _cfg(tmp_path):
    class Cfg:
        data_dir = str(tmp_path / "data")
        runs_dir = str(tmp_path / "runs")
        startup_log = str(tmp_path / "startup-error.log")

    return Cfg()


def _write_jsonl(path: Path, rows: list[dict]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(json.dumps(row) for row in rows) + "\n", encoding="utf-8")


def _startup_log(tmp_path: Path) -> Path:
    path = tmp_path / "startup-error.log"
    path.write_text(
        "\n".join(
            [
                "2026-12-29 10:00:00 latency startup",
                "app 120.4ms | state 80ms | total 310.2ms",
                "2026-12-29 10:00:05 latency notch-paint",
                "webview 180ms | notch-ready 220ms | total 400ms | frames_count=1.0",
                "2026-12-29 10:01:00 latency voice",
                "mic 30ms | total 99999ms",
                "2026-12-29 10:02:00 reached running",
            ]
        )
        + "\n",
        encoding="utf-8",
    )
    return path


def test_performance_reads_every_source_and_meets_budgets(tmp_path):
    cfg = _cfg(tmp_path)
    data = Path(cfg.data_dir)
    _write_jsonl(
        data / "turns.jsonl",
        [
            {"phase": "start", "heard": "hi"},
            {"phase": "end", "heard": "hi", "ms": 900.0},
            {"phase": "end", "heard": "hi", "ms": 1100.0},
        ],
    )
    _write_jsonl(
        Path(cfg.runs_dir) / "s1.jsonl",
        [
            {"t": 1.0, "type": "turn_done", "ttft_ms": None},
            {"t": 2.0, "type": "turn_done", "ttft_ms": 400.0},
            {"t": 3.0, "type": "turn_done", "ttft_ms": 600.0},
        ],
    )
    job = data / "jobs" / "task-abc123"
    _write_jsonl(
        job / "events.jsonl",
        [
            {"ts": "2026-12-29T10:00:00+00:00", "type": "job_started", "message": "task"},
            {"ts": "2026-12-29T10:00:00.500000+00:00", "type": "tool_ok", "message": "read", "data": {"ms": 250}},
            {"ts": "2026-12-29T10:00:01+00:00", "type": "tool_ok", "message": "write", "data": {"ms": 750}},
            {"ts": "2026-12-29T10:00:05+00:00", "type": "finalized", "message": "done"},
            {"ts": "2026-12-29T10:00:05+00:00", "type": "job_finished", "message": "completed"},
        ],
    )
    _startup_log(tmp_path)

    view = perf.performance(cfg)
    by_key = {m["key"]: m for m in view["metrics"]}
    assert view["ok"] is True
    assert by_key["startup"]["samples"] == 1 and by_key["startup"]["p95"] == 310.2
    assert by_key["ui_paint"]["samples"] == 1 and by_key["ui_paint"]["p95"] == 400.0
    assert by_key["first_token"]["p50"] == 500.0 and by_key["first_token"]["p95"] == 600.0
    assert by_key["turn_latency"]["p95"] == 1100.0
    assert by_key["tool_latency"]["p50"] == 500.0 and by_key["tool_latency"]["p95"] == 750.0
    assert by_key["job_completion"]["samples"] == 1 and by_key["job_completion"]["p95"] == 5000.0
    for metric in by_key.values():
        assert metric["ok"] is True


def test_empty_sources_are_ok_and_show_no_samples(tmp_path):
    cfg = _cfg(tmp_path)
    view = perf.performance(cfg)
    assert view["ok"] is True
    assert all(m["samples"] == 0 and m["p50"] is None and m["p95"] is None for m in view["metrics"])
    assert "PASS" in perf.format_lines(view)[0]


def test_over_budget_marks_metric_and_dashboard_failed(tmp_path):
    cfg = _cfg(tmp_path)
    data = Path(cfg.data_dir)
    _write_jsonl(data / "turns.jsonl", [
        {"phase": "end", "heard": "slow", "ms": perf.BUDGETS["turn_latency"] + 1000},
    ])
    view = perf.performance(cfg)
    turns = next(m for m in view["metrics"] if m["key"] == "turn_latency")
    assert turns["ok"] is False
    assert view["ok"] is False
    assert any("OVER" in line for line in perf.format_lines(view))


def test_torn_rows_and_bad_timestamps_are_skipped(tmp_path):
    cfg = _cfg(tmp_path)
    turns = Path(cfg.data_dir) / "turns.jsonl"
    turns.parent.mkdir(parents=True, exist_ok=True)
    turns.write_text(
        json.dumps({"phase": "end", "ms": 500}) + "\n" + '{"phase": "end", "ms": 9' + "\n",
        encoding="utf-8",
    )
    job = Path(cfg.data_dir) / "jobs" / "bad-job-1"
    _write_jsonl(job / "events.jsonl", [
        {"ts": "not-a-date", "type": "job_started"},
        {"ts": "2026-12-29T10:00:01+00:00", "type": "job_finished"},
        {"ts": "2026-12-29T10:00:01+00:00", "type": "tool_ok", "data": "bad"},
    ])
    view = perf.performance(cfg)
    by_key = {m["key"]: m for m in view["metrics"]}
    assert by_key["turn_latency"]["samples"] == 1
    assert by_key["job_completion"]["samples"] == 0
    assert by_key["tool_latency"]["samples"] == 0
