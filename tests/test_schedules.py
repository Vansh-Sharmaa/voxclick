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


# ---- S3-3: scheduled tasks v2 ----------------------------------------------


def test_parse_weekday_and_morning_schedules():
    from datetime import datetime

    due, repeat = parse_schedule("every morning at 8", NOW)
    assert repeat == "daily" and datetime.fromtimestamp(due).hour == 8
    due, repeat = parse_schedule("every weekday at 8", NOW)
    assert repeat == "weekdays" and datetime.fromtimestamp(due).weekday() < 5
    due, repeat = parse_schedule("every monday at 9", NOW)
    assert repeat == "weekly" and datetime.fromtimestamp(due).weekday() == 0
    due, repeat = parse_schedule("every morning", NOW)
    assert repeat == "daily" and datetime.fromtimestamp(due).hour == 8


def test_store_task_kind_instruction_and_update(tmp_path):
    store = store_at(tmp_path)
    task = store.add("Morning mail", NOW + 10, repeat="daily", now=NOW, kind="task", instruction="summarize my emails")
    assert task.kind == "task" and task.instruction == "summarize my emails"
    reopened = ScheduleStore(tmp_path / "schedules.json")
    loaded = reopened.list()[0]
    assert loaded.kind == "task" and loaded.instruction == "summarize my emails" and loaded.repeat == "daily"
    edited = reopened.update(task.id, text="Weekday mail", when="every weekday at 8", now=NOW)
    assert edited.text == "Weekday mail" and edited.repeat == "weekdays"
    assert reopened.list()[0].text == "Weekday mail"


def test_claim_due_advances_before_return_and_never_fires_twice(tmp_path):
    from datetime import datetime

    store = store_at(tmp_path)
    friday = datetime(2026, 12, 18, 8, 0).timestamp()
    store.add("standup", friday, repeat="weekdays", now=friday - 60)
    first = store.claim_due(friday + 1)
    assert len(first) == 1 and first[0][1] is False
    assert first[0][0].due_at == friday  # snapshot keeps the original due time
    reopened = ScheduleStore(tmp_path / "schedules.json")
    rolled = reopened.list()[0]
    assert rolled.due_at == datetime(2026, 12, 21, 8, 0).timestamp()  # skips the weekend
    assert reopened.claim_due(friday + 2) == []  # already claimed: no duplicate


def test_claim_due_reports_missed_and_one_shot_is_done(tmp_path):
    store = store_at(tmp_path)
    item = store.add("stretch", NOW + 10, now=NOW)
    missed = store.claim_due(NOW + 10 + 1000)
    assert len(missed) == 1 and missed[0][1] is True and missed[0][0].id == item.id
    reopened = ScheduleStore(tmp_path / "schedules.json")
    assert reopened.list() == []
    assert reopened.claim_due(NOW + 5000) == []
    reopened.record_result(item.id, "done", NOW + 1001)


def test_instant_scheduled_task_grammar_and_simple_reminders():
    from freefall import instant

    task = instant.match("every morning at 8 summarize my mail")
    assert task is not None and task.kind == "remind" and task.task is True
    assert task.when == "every morning at 8" and task.text == "summarize my mail"
    weekday_task = instant.match("every weekday at eight summarize my last 5 emails")
    assert weekday_task is not None and weekday_task.task and weekday_task.when == "every weekday at 8"
    assert weekday_task.text == "summarize my last 5 emails"
    reminder = instant.match("remind me every morning at 8 to stretch")
    assert reminder is not None and reminder.kind == "remind" and reminder.task is False
    assert reminder.when == "every morning at 8" and reminder.text == "stretch"
    assert instant.match("remind me in the morning to stretch") is None


class _FakeWS:
    def __init__(self):
        self.events = []

    async def send(self, raw):
        self.events.append(json.loads(raw))


def _session(tmp_path, ws=None, belt=None):
    from freefall.config import Config
    from freefall.server.session import Session

    cfg = Config(
        provider="fake",
        decider="fake",
        stt="fake:search",
        data_dir=str(tmp_path / "data"),
        runs_dir=str(tmp_path / "runs"),
    )
    s = Session(cfg, ws or _FakeWS())
    if belt is not None:
        s.toolbelt = belt
    return s


def test_session_schedules_a_recurring_task_without_a_model_or_frame(tmp_path):
    ws = _FakeWS()
    s = _session(tmp_path, ws)

    async def run():
        await s.start("every morning at 8 summarize my mail", user=True)
        await s.job
        if s.reminder_task:
            s.reminder_task.cancel()
            try:
                await s.reminder_task
            except asyncio.CancelledError:
                pass

    asyncio.run(run())
    saved = ScheduleStore(tmp_path / "data" / "schedules.json").list()
    assert len(saved) == 1
    assert saved[0].kind == "task" and saved[0].repeat == "daily"
    assert saved[0].instruction == "summarize my mail"
    says = [e["data"]["text"] for e in ws.events if e["type"] == "say"]
    assert any("Scheduled task set" in text for text in says)


def test_due_task_schedule_runs_itself_and_records_result(tmp_path):
    from freefall.tools import ToolBelt, ToolSettings

    async def reader(n):
        return [{"id": "1", "from": "Dr Rao <dr@clinic.example>", "subject": "Appointment", "text": "Tomorrow at 9."}]

    belt = ToolBelt(
        ToolSettings(email_address="me@example.com", email_password="pw"),
        email_reader=reader,
    )
    ws = _FakeWS()
    s = _session(tmp_path, ws, belt)
    s.schedules.add(
        "Morning mail", NOW + 10, repeat="daily", now=NOW, kind="task", instruction="summarize my emails"
    )

    async def run():
        claimed = await s._fire_due(NOW + 11)
        assert len(claimed) == 1 and claimed[0][1] is False
        tasks = list(s.scheduled_tasks)
        assert tasks
        await asyncio.gather(*tasks)

    asyncio.run(run())
    says = [e["data"]["text"] for e in ws.events if e["type"] == "say"]
    assert any("Appointment" in text and "Dr Rao" in text for text in says)
    reopened = ScheduleStore(tmp_path / "data" / "schedules.json").list()
    assert reopened[0].last_result == "done"
    assert reopened[0].due_at > NOW + 11  # rolling daily schedule advanced


def test_missed_reminder_says_missed_and_does_not_refire_after_restart(tmp_path):
    s = _session(tmp_path)
    s.schedules.add("stretch", NOW + 10, now=NOW)

    async def run():
        first = await s._fire_due(NOW + 1000)
        assert len(first) == 1 and first[0][1] is True
        restarted = _session(tmp_path)
        assert await restarted._fire_due(NOW + 2000) == []

    asyncio.run(run())
    says = [e["data"]["text"] for e in s.ws.events if e["type"] == "say"]
    assert any("Missed reminder: stretch" in text for text in says)
    assert ScheduleStore(tmp_path / "data" / "schedules.json").list() == []


def test_missed_task_schedule_is_reported_and_not_run_late(tmp_path):
    s = _session(tmp_path)
    s.schedules.add(
        "Morning mail", NOW + 10, now=NOW, kind="task", instruction="summarize my emails"
    )

    async def run():
        claimed = await s._fire_due(NOW + 1000)
        assert len(claimed) == 1 and claimed[0][1] is True
        assert not s.scheduled_tasks

    asyncio.run(run())
    says = [e["data"]["text"] for e in s.ws.events if e["type"] == "say"]
    assert any("Missed scheduled task: Morning mail" in text for text in says)
    saved = ScheduleStore(tmp_path / "data" / "schedules.json").list()
    assert saved == []  # one-shot claimed done, never run late

def test_cli_remind_v2_add_task_list_edit_and_remove(tmp_path, capsys):
    from freefall.cli import main

    cfg = tmp_path / "config.toml"
    cfg.write_text(f"data_dir = '{tmp_path / 'data'}'\n", encoding="utf-8")

    def cli(*argv):
        code = main(["remind", "--config", str(cfg), *argv])
        out = capsys.readouterr()
        return code, out.out, out.err

    code, out, _ = cli(
        "add", "--task", "Morning mail", "every weekday at 8",
        "--instruction", "summarize my last 5 emails", "--json",
    )
    assert code == 0
    added = json.loads(out)["reminder"]
    assert added["kind"] == "task"
    assert added["instruction"] == "summarize my last 5 emails"
    assert added["repeat"] == "weekdays"
    rid = added["id"]

    code, out, _ = cli("list", "--json")
    listed = json.loads(out)["reminders"]
    assert [r["id"] for r in listed] == [rid]
    assert listed[0]["kind"] == "task"

    code, out, _ = cli("edit", str(rid), "--text", "Evening mail", "--when", "every day at 19", "--json")
    assert code == 0
    edited = json.loads(out)["reminder"]
    assert edited["text"] == "Evening mail"
    assert edited["repeat"] == "daily"
    assert edited["kind"] == "task"

    code, out, _ = cli("remove", str(rid), "--json")
    assert code == 0 and json.loads(out)["removed"] == rid
    code, out, _ = cli("list", "--json")
    assert code == 0 and json.loads(out)["reminders"] == []

