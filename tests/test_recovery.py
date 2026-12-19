"""P1-6: restart recovery — safe steps resume once, side effects never."""

from __future__ import annotations

import asyncio

from freefall.act.ax import AXElement
from freefall.act.executor import Executor
from freefall.act.quartz import DryRunBackend
from freefall.brain import Brain, BrainConfig
from freefall.capture.ring import FrameRing
from freefall.clock import SessionClock
from freefall.decide.fake import FakeDecider
from freefall.providers.fake import FakeProvider
from freefall.safety.gate import SafetyGate
from freefall.safety.killswitch import KillSwitch
from freefall.tasks.recovery import DONE, FAILED, STARTED, RunJournal
from freefall.types import DisplayGeometry, Frame

DISPLAY = DisplayGeometry(1, 0, 0, 1512, 982, 2.0)


def test_safe_step_started_can_resume(tmp_path):
    journal = RunJournal(tmp_path / "recovery.jsonl")
    journal.start("r1", "a", "inspect", 'inspect 1 2 3 4')
    report = journal.recover("r1")
    assert [r.step_id for r in report.resume] == ["a"]
    assert report.lines == ['inspect 1 2 3 4']
    assert not report.abandoned


def test_side_effecting_step_is_never_replayed(tmp_path):
    journal = RunJournal(tmp_path / "recovery.jsonl")
    journal.start("r1", "a", "click", "click 10 10")
    report = journal.recover("r1")
    assert not report.resume
    assert [r.step_id for r in report.abandoned] == ["a"]
    assert not report.lines


def test_finished_steps_do_not_resume(tmp_path):
    journal = RunJournal(tmp_path / "recovery.jsonl")
    journal.start("r1", "a", "inspect", "inspect 1 2 3 4")
    journal.finish("r1", "a", DONE, action="inspect", line="inspect 1 2 3 4")
    report = journal.recover("r1")
    assert not report.needs_attention
    assert [r.step_id for r in report.completed] == ["a"]


def test_resumed_step_is_not_resumed_twice(tmp_path):
    journal = RunJournal(tmp_path / "recovery.jsonl")
    journal.start("r1", "a", "inspect", "inspect 1 2 3 4")
    journal.mark_resumed("r1", "a", "inspect", "inspect 1 2 3 4")
    report = journal.recover("r1")
    assert not report.resume
    assert [r.step_id for r in report.abandoned] == ["a"]


def test_journal_survives_restart(tmp_path):
    path = tmp_path / "recovery.jsonl"
    RunJournal(path).start("r1", "a", "say", 'say "done"')
    report = RunJournal(path).recover("r1")
    assert [r.step_id for r in report.resume] == ["a"]
    assert RunJournal(path).run_ids() == ["r1"]


def test_failed_step_is_recorded_as_abandoned(tmp_path):
    journal = RunJournal(tmp_path / "recovery.jsonl")
    journal.start("r1", "a", "type", 'type "hello"')
    journal.finish("r1", "a", FAILED, "denied", action="type", line='type "hello"')
    report = journal.recover("r1")
    assert not report.needs_attention


def make_brain(script, journal, tmp_path):
    clock = SessionClock()
    ring = FrameRing()
    ring.push(Frame(b"\xff\xd8jpeg", 1280, 720, clock.now(), display=DISPLAY))
    backend = DryRunBackend()
    ks = KillSwitch()
    decider = FakeDecider({"risk": 0, "step_done": 0.9})
    brain = Brain(
        provider=FakeProvider(script=script, chunk=5),
        decider=decider,
        ring=ring,
        executor=Executor(backend, clock, ks),
        gate=SafetyGate(decider),
        clock=clock,
        killswitch=ks,
        config=BrainConfig(
            max_turns=3, verify_done=False, plans=True, journal=journal,
        ),
        printer=lambda msg: None,
    )
    brain.ax_chain = lambda x, y: [AXElement("AXWindow", "Editor")]
    return brain


def test_brain_journals_plan_steps(tmp_path):
    import json
    steps = [
        {"id": "a", "action": "inspect", "line": "inspect 10 10 20 20", "role": "verifier"},
        {"id": "b", "action": "click", "line": "click 30 30", "role": "operator", "depends_on": ["a"]},
    ]
    journal = RunJournal(tmp_path / "recovery.jsonl")
    brain = make_brain("plan " + json.dumps(steps) + '\ndone "ok"\n', journal, tmp_path)
    asyncio.run(brain.run("compound"))
    records = journal.records()
    assert len(records) == 4  # start + finish per step
    assert all(r.status in (STARTED, DONE) for r in records)
    assert journal.recover(journal.run_ids()[0]).needs_attention is False
