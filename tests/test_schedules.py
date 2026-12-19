"""P1-3: reminders and scheduled tasks."""

from __future__ import annotations

import asyncio
import json

from freefall.act.ax import AXElement
from freefall.act.executor import Executor
from freefall.act.quartz import DryRunBackend
from freefall.brain import Brain, BrainConfig
from freefall.capture.ring import FrameRing
from freefall.clock import SessionClock
from freefall.commands import Command, Rejected, parse_line
from freefall.decide.fake import FakeDecider
from freefall.providers.fake import FakeProvider
from freefall.safety.gate import SafetyGate
from freefall.safety.killswitch import KillSwitch
from freefall.schedules import ScheduleStore, format_when, parse_schedule
from freefall.types import DisplayGeometry, Frame

NOW = 1_800_000_000.0  # a fixed afternoon for deterministic clock tests
DISPLAY = DisplayGeometry(1, 0, 0, 1512, 982, 2.0)


def store_at(tmp_path):
    return ScheduleStore(tmp_path / "schedules.json")


def test_parse_relative_times():
    due, repeat = parse_schedule("in 5 minutes", NOW)
    assert due == NOW + 300 and repeat == ""
    assert parse_schedule("in 2 hours", NOW)[0] == NOW + 7200
    assert parse_schedule("in 30s", NOW)[0] == NOW + 30


def test_parse_clock_times_roll_to_next_day():
    due, _ = parse_schedule("at 18:00", NOW)
    assert due > NOW
    assert parse_schedule("at 6 pm", NOW)[0] == due
    assert parse_schedule("tomorrow at 9", NOW)[0] > due


def test_parse_repeating_times():
    due, repeat = parse_schedule("every day at 8", NOW)
    assert repeat == "daily" and due > NOW
    assert parse_schedule("every week at 9", NOW)[1] == "weekly"


def test_unparseable_time_returns_none():
    assert parse_schedule("soon", NOW) is None
    assert parse_schedule("", NOW) is None


def test_store_add_list_remove_and_persist(tmp_path):
    store = store_at(tmp_path)
    first = store.add("buy milk", NOW + 60)
    second = store.add("standup", NOW + 120, repeat="daily")
    assert [r.id for r in store.list()] == [first.id, second.id]
    assert store.remove(first.id)
    assert [r.id for r in store.list()] == [second.id]
    reopened = ScheduleStore(tmp_path / "schedules.json")
    assert [r.id for r in reopened.list()] == [second.id]
    assert reopened.list()[0].repeat == "daily"


def test_due_and_mark_fired(tmp_path):
    store = store_at(tmp_path)
    once = store.add("once", NOW + 10)
    daily = store.add("daily", NOW + 20, repeat="daily")
    assert [r.id for r in store.due(NOW + 30)] == [once.id, daily.id]
    fired = store.mark_fired(once.id, NOW + 30)
    assert fired.done
    assert store.list() == [r for r in store.list() if r.id == daily.id]
    rolled = store.mark_fired(daily.id, NOW + 30)
    assert not rolled.done and rolled.due_at > NOW + 30


def test_format_when_is_readable():
    assert format_when(NOW + 60, NOW).startswith("today ")
    assert format_when(NOW + 86400 + 60, NOW).startswith("tomorrow ")


def test_remind_line_parses():
    cmd = parse_line('remind "buy milk" at 18:00')
    assert isinstance(cmd, Command)
    assert cmd.verb == "remind"
    assert cmd.args == {"text": "buy milk", "when": "at 18:00"}
    assert isinstance(parse_line("remind buy milk at 6"), Rejected)


def make_brain(script, store, **cfg):
    clock = SessionClock()
    ring = FrameRing()
    ring.push(Frame(b"\xff\xd8jpeg", 1280, 831, clock.now(), display=DISPLAY))
    backend = DryRunBackend()
    ks = KillSwitch()
    provider = FakeProvider(script=script, chunk=5)
    decider = FakeDecider({"risk": 0, "step_done": 0.9})
    brain = Brain(
        provider=provider,
        decider=decider,
        ring=ring,
        executor=Executor(backend, clock, ks),
        gate=SafetyGate(decider),
        clock=clock,
        killswitch=ks,
        config=BrainConfig(**{
            "max_turns": 3, "verify_done": False, "schedules": store, **cfg
        }),
        printer=lambda msg: None,
    )
    brain.ax_chain = lambda x, y: [AXElement("AXWindow", "Editor")]
    return brain


def test_brain_saves_a_reminder_from_the_planner(tmp_path):
    store = store_at(tmp_path)
    brain = make_brain('remind "buy milk" in 5 minutes\ndone "ok"\n', store)
    asyncio.run(brain.run("remind me"))
    items = store.list()
    assert len(items) == 1
    assert items[0].text == "buy milk"
    assert any("saved" in c for c in brain.confirmed)


def test_brain_reports_an_unparseable_time(tmp_path):
    store = store_at(tmp_path)
    brain = make_brain('remind "buy milk" sometime\ndone "ok"\n', store)
    asyncio.run(brain.run("remind me"))
    assert not store.list()
    assert any("do not understand" in f for f in brain.feedback)
