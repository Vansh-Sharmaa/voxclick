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


def test_claim_recovery_resumes_safe_once_and_marks_side_effects_abandoned(tmp_path):
    from freefall.tasks.recovery import ABANDONED

    journal = RunJournal(tmp_path / "recovery.jsonl")
    journal.start("r1", "a", "inspect", "inspect 1 2 3 4")
    journal.start("r1", "b", "click", "click 10 10")
    journal.start("r1", "c", "say", 'say "done"')
    journal.finish("r1", "c", DONE, action="say", line='say "done"')

    claimed = journal.claim_recovery()
    assert len(claimed) == 1
    assert [r.step_id for r in claimed[0].resume] == ["a"]
    assert [r.step_id for r in claimed[0].abandoned] == ["b"]
    assert [r.step_id for r in claimed[0].completed] == ["c"]

    # A crash before replay finishes must not replay the safe step a second time:
    # its RESUMED marker now reads as abandoned, never as resumable.
    second = journal.recover("r1")
    assert second.resume == []
    assert [r.step_id for r in second.abandoned] == ["a"]
    records = journal.records("r1")
    assert any(r.step_id == "b" and r.status == ABANDONED for r in records)
    assert any(r.step_id == "a" and r.status == "resume" for r in records)

    # Running replay to completion marks the safe step done; nothing is left.
    journal.finish("r1", "a", DONE, action="inspect", line="inspect 1 2 3 4")
    fresh = RunJournal(tmp_path / "recovery.jsonl")
    assert fresh.pending_reports() == []


def test_session_boot_surfaces_recovery_card_and_resumes_safe_once(tmp_path):
    import json
    from collections import deque

    from freefall.config import Config
    from freefall.server.session import Session
    from freefall.types import Frame

    journal = RunJournal(tmp_path / "runs" / "recovery.jsonl")
    journal.start("r1", "a", "inspect", "inspect 10 10 20 20")
    journal.start("r1", "b", "click", "click 30 30")

    class WS:
        def __init__(self):
            self.events = []
            self.session = None

        async def send(self, raw):
            event = json.loads(raw)
            self.events.append(event)
            if event["type"] == "computer.commands" and self.session is not None:
                for cmd in event["data"]["cmds"]:
                    self.session.resolve(cmd["cmd_id"], {"ok": True, "at": 1.0})

    def make_session():
        cfg = Config(
            provider="fake",
            decider="fake",
            stt="fake",
            data_dir=str(tmp_path / "data"),
            runs_dir=str(tmp_path / "runs"),
        )
        ws = WS()
        s = Session(cfg, ws)
        ws.session = s
        s.ring.push(Frame(b"\xff\xd8jpeg", 1280, 720, 0.0))
        return s, ws

    async def run():
        s, ws = make_session()
        await s.create({"modes": ["dry-run", "background"], "mode": "dry-run"})
        assert s.recovery_tasks
        await asyncio.wait_for(asyncio.gather(*list(s.recovery_tasks)), 5)
        await s.close()

        cards = [e for e in ws.events if e["type"] == "recovery.card"]
        assert len(cards) == 1
        card = cards[0]["data"]
        assert card["run_id"] == "r1"
        assert card["auto_resumed"] is True
        assert [x["step_id"] for x in card["resume"]] == ["a"]
        assert [x["step_id"] for x in card["abandoned"]] == ["b"]
        sent = [c["line"] for e in ws.events if e["type"] == "computer.commands" for c in e["data"]["cmds"]]
        assert sent == ["inspect 10 10 20 20"]  # the click side effect never replayed

        saved = RunJournal(tmp_path / "runs" / "recovery.jsonl")
        latest_a = [r for r in saved.records("r1") if r.step_id == "a"][-1]
        assert latest_a.status == DONE

        again, ws2 = make_session()
        await again.create({"modes": ["dry-run", "background"], "mode": "dry-run"})
        assert not again.recovery_tasks
        await again.close()
        assert not [e for e in ws2.events if e["type"] == "recovery.card"]
        assert not [e for e in ws2.events if e["type"] == "computer.commands"]

    asyncio.run(run())
