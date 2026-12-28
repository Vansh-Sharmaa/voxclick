"""Tests for VoxClick Agent Harness (GoalStore, LoopGuard, MemoryDreamer, NotificationEvaluator)."""

from datetime import datetime, timedelta, timezone

import pytest

from voxclick.brain.harness import (
    DreamEntry,
    GoalStore,
    LoopGuard,
    MemoryDreamer,
    NotificationEvaluator,
)


def test_goal_store_lifecycle_and_persistence(tmp_path):
    store = GoalStore(tmp_path)
    assert store.active() is None

    g = store.create("Open Notepad and write summary", acceptance="File saved", max_steps=5)
    assert store.active().id == g.id

    with pytest.raises(ValueError, match="active goal already exists"):
        store.create("Another goal")

    store.checkpoint(g.id, "Opened Notepad")
    assert store.get(g.id).steps_taken == 1

    # Reload from disk
    reloaded = GoalStore(tmp_path)
    assert reloaded.active().last_checkpoint == "Opened Notepad"

    reloaded.complete(g.id, evidence="Saved notes.txt")
    assert reloaded.active() is None
    assert reloaded.get(g.id).status == "completed"


def test_goal_store_blocks_when_budget_exhausted(tmp_path):
    store = GoalStore(tmp_path)
    g = store.create("Bounded task", max_steps=2)
    store.checkpoint(g.id, "step 1")
    updated = store.checkpoint(g.id, "step 2")
    assert updated.status == "blocked"
    assert "step budget reached" in updated.evidence


def test_loop_guard_detects_repeated_failures_oscillation_and_budget():
    guard = LoopGuard(max_steps=10, max_repeat_failures=3)
    assert not guard.record("click #1", ok=False).stalled
    assert not guard.record("click #1", ok=False).stalled
    v = guard.record("click #1", ok=False)
    assert v.stalled and "repeated_failure" in v.reason

    osc = LoopGuard(max_steps=10)
    assert not osc.record("focus chrome", ok=True).stalled
    assert not osc.record("focus notepad", ok=True).stalled
    assert not osc.record("focus chrome", ok=True).stalled
    v2 = osc.record("focus notepad", ok=True)
    assert v2.stalled and "oscillation" in v2.reason

    budget = LoopGuard(max_steps=2)
    assert not budget.record("step 1", ok=True).stalled
    v3 = budget.record("step 2", ok=True)
    assert v3.stalled and "step_budget_exceeded" in v3.reason


def test_memory_dreamer_tags_ttl_and_dedup():
    now = datetime.now(timezone.utc)
    dreamer = MemoryDreamer(ephemeral_ttl_days=30)
    entries = [
        DreamEntry("[skip] transient debug trace"),
        DreamEntry("[permanent] User prefers Hinglish replies"),
        DreamEntry("[durable] User prefers Hinglish replies"),  # duplicate
        DreamEntry("[ephemeral] Old sprint goal", created_at=now - timedelta(days=45)),
        DreamEntry("[ephemeral] Active sprint goal", created_at=now - timedelta(days=2)),
        DreamEntry("[durable] Meeting at 5pm"),
        DreamEntry("[correction] Meeting at 6pm"),
    ]
    res = dreamer.consolidate(entries, now=now)
    assert res.kept == [
        "User prefers Hinglish replies",
        "Active sprint goal",
        "Meeting at 6pm",
    ]
    assert res.dropped == 3  # skip + expired ephemeral + replaced 5pm
    assert res.deduplicated == 1


def test_notification_evaluator_gates_noise_and_meta():
    ev = NotificationEvaluator()
    assert not ev.evaluate("").notify
    assert not ev.evaluate("Routine check: nothing new.").notify
    assert not ev.evaluate("Reading HEARTBEAT.md before deciding whether to notify").notify
    assert ev.evaluate("All clear.", kind="reminder").notify
    assert ev.evaluate("Build failed on step 2", is_error=True).notify
    assert ev.evaluate("Saved weekly summary to Desktop/report.md").notify


def test_cli_harness_goal_evaluate_and_schedule_gate(tmp_path, monkeypatch, capsys):
    import json
    from voxclick import cli
    from voxclick.schedules import should_notify_routine

    monkeypatch.setenv("VOXCLICK_DATA_DIR", str(tmp_path))
    assert cli.main(["harness", "goal", "--set", "Ship v1", "--json"]) == 0
    g = json.loads(capsys.readouterr().out)
    assert g["objective"] == "Ship v1"
    assert cli.main(["harness", "goal", "--complete", g["id"], "--reason", "done", "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["status"] == "completed"

    assert cli.main(["harness", "evaluate", "Everything is normal.", "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["notify"] is False

    notify, reason = should_notify_routine("Routine check: nothing new.")
    assert not notify and reason == "routine_no_change"
    assert cli.main(["harness", "goal", "--complete", "nonexistent", "--json"]) == 1


def test_goal_cancel_records_reason(tmp_path):
    store = GoalStore(tmp_path)
    g = store.create("Disconnected mid-run")
    cancelled = store.cancel(g.id, "session disconnected")
    assert cancelled.status == "cancelled"
    assert cancelled.evidence == "session disconnected"
    assert store.active() is None
    assert GoalStore(tmp_path).get(g.id).evidence == "session disconnected"


def test_session_stop_and_close_abandon_active_goal(tmp_path):
    import asyncio

    from voxclick.config import load_config
    from voxclick.server.session import Session

    async def exercise():
        cfg = load_config(overrides={"data_dir": str(tmp_path)})
        s = Session(cfg)
        g = s.goals.create("Stop me mid-run", max_steps=6)
        await s.stop(False)
        reloaded = GoalStore(tmp_path)
        assert reloaded.active() is None
        assert reloaded.get(g.id).status == "cancelled"
        assert "stopped" in reloaded.get(g.id).evidence

        g2 = s.goals.create("Disconnect me mid-run", max_steps=6)
        await s.close()
        reloaded = GoalStore(tmp_path)
        assert reloaded.active() is None
        assert reloaded.get(g2.id).status == "cancelled"

    asyncio.run(exercise())
