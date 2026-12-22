"""The Today snapshot (S4-4): one read-only shape the GUI, CLI and Session share.

`snapshot()` must reflect the stores the brain already keeps and must never
write to them — claiming, recurring or clearing reminders is not its job. The
GUI's Today panel, `voxclick today` and Session.call("today") print this data,
so a regression here would silently show a wrong day.
"""

from __future__ import annotations

import json

from voxclick.memory import MemoryStore
from voxclick.schedules import ScheduleStore
from voxclick.tasks.recovery import RunJournal
from voxclick.today import format_lines, snapshot
from voxclick.turns import Turn, TurnLog


def _cfg(tmp_path):
    class Cfg:
        data_dir = str(tmp_path / "data")
        runs_dir = str(tmp_path / "runs")

    return Cfg()


def test_an_empty_day_is_empty_everywhere(tmp_path):
    view = snapshot(_cfg(tmp_path))

    assert view["due"] == []
    assert view["commitments"] == []
    assert view["recovery"] == []
    assert view["recent"] == []
    lines = format_lines(view)
    assert "due: nothing scheduled" in lines
    assert "commitments: none open" in lines
    assert "unfinished runs: none" in lines
    assert "recent: no turns recorded" in lines


def test_scheduled_reminders_and_open_commitments_show_up_in_order(tmp_path):
    cfg = _cfg(tmp_path)
    data = tmp_path / "data"
    now = 1_800_000_000.0

    store = ScheduleStore(data / "schedules.json")
    store.add("stretch", due_at=now + 3600, repeat="daily", now=now)
    store.add("pay the invoice", due_at=now + 60, kind="task", instruction="pay it", now=now)

    memory = MemoryStore(data / "memory.db")
    try:
        memory.add_commitment("send the deck to Priya")
    finally:
        memory.close()

    view = snapshot(cfg, now=now)

    assert [row["text"] for row in view["due"]] == ["pay the invoice", "stretch"]
    assert view["due"][1]["repeat"] == "daily"
    # Instructions stay internal: the page shows the text, not the plan.
    assert all("instruction" not in row for row in view["due"])
    assert [row["content"] for row in view["commitments"]] == ["send the deck to Priya"]
    # Read-only: the reminder is still there for the scheduler that owns it.
    assert len(ScheduleStore(data / "schedules.json").list()) == 2

    lines = format_lines(snapshot(cfg, now=now))
    assert "due (2):" in lines
    assert any("stretch" in line and "daily" in line for line in lines)
    assert any("[task]" in line for line in lines)


def test_an_unfinished_run_is_reported_but_a_finished_one_is_not(tmp_path):
    cfg = _cfg(tmp_path)
    journal = RunJournal(tmp_path / "runs" / "recovery.jsonl")

    crashed = journal.new_run(session="s_1")
    journal.start(crashed, "step_1", "inspect", "read the order")
    journal.start(crashed, "step_2", "click", "click Send")

    clean = journal.new_run(session="s_1")
    journal.start(clean, "step_1", "click", "click Send")
    journal.finish(clean, "step_1", "done", action="click", line="click Send")

    view = snapshot(cfg)
    assert [report["run_id"] for report in view["recovery"]] == [crashed]
    assert view["recovery"][0]["resume"] == 1
    assert view["recovery"][0]["abandoned"] == 1
    assert "1 safe step" in view["recovery"][0]["summary"]
    assert any("1 safe step" in line for line in format_lines(view))


def test_recent_turns_keep_only_finished_turns_newest_last(tmp_path):
    cfg = _cfg(tmp_path)
    log = TurnLog(cfg.data_dir)

    for i in range(7):
        turn = log.start(Turn(heard=f"request {i}", route="instant", task_id=i))
        log.finish(turn, status="done", reply=f"reply {i}", ms=100.0 * (i + 1))

    # An error turn adds a lone end record; it should not break the scan.
    log.finish(Turn(heard="half", route="tools", task_id=99), status="error", error="boom")

    view = snapshot(cfg)
    # Newest first five end rows; the lone error end is a real attempt and keeps
    # its slot rather than being silently dropped.
    assert len(view["recent"]) == 5
    assert [row["task_id"] for row in view["recent"]] == [3, 4, 5, 6, 99]
    assert view["recent"][-1]["status"] == "error"
    assert view["recent"][-2]["heard"] == "request 6"
    assert view["recent"][-2]["ms"] == 700.0

    lines = format_lines(view)
    assert "recent (5):" in lines
    assert any("[#99]" in line and "error" in line for line in lines)


def test_the_cli_subcommand_prints_the_same_shape(tmp_path):
    from voxclick.cli import main

    data = tmp_path / "data"
    memory = MemoryStore(data / "memory.db")
    try:
        memory.add_commitment("water the plants")
    finally:
        memory.close()

    import io
    from contextlib import redirect_stdout

    buffer = io.StringIO()
    with redirect_stdout(buffer):
        code = main(["today", "--json", "--config", _write_config(tmp_path)])

    assert code == 0
    view = json.loads(buffer.getvalue())
    assert [row["content"] for row in view["commitments"]] == ["water the plants"]
    assert "now" in view


def _write_config(tmp_path) -> str:
    path = tmp_path / "config.toml"
    path.write_text(
        f"data_dir = '{(tmp_path / 'data').as_posix()}'\n"
        f"runs_dir = '{(tmp_path / 'runs').as_posix()}'\n",
        encoding="utf-8",
    )
    return str(path)


def test_quality_reads_the_real_suites_without_regrading(monkeypatch):
    from brain_host import as_brain_host
    from voxclick import evals
    from voxclick.quality import quality

    monkeypatch.setattr(evals, "_pin_brain_host", lambda platform: as_brain_host(monkeypatch, platform))

    view = quality()
    results = evals.run()

    assert view["total"] == sum(r.total for r in results)
    assert view["passed"] == sum(r.passed for r in results)
    assert view["ok"] == evals.passes(results)
    assert {row["name"] for row in view["suites"]} == {r.name for r in results}
    for row in view["suites"]:
        assert row["floor"] == evals.FLOORS.get(row["name"], 0.0)
        assert row["ok"] == (row["rate"] >= row["floor"])
