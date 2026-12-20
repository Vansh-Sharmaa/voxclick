"""Gap #9: recent-action journal reaches the planner prompt (last N, 30 min)."""

from __future__ import annotations

import asyncio
import time

from freefall.act.executor import Executor
from freefall.act.quartz import DryRunBackend
from freefall.brain import Brain, BrainConfig
from freefall.brain.prompt import build_context
from freefall.capture.ring import FrameRing
from freefall.clock import SessionClock
from freefall.decide.fake import FakeDecider
from freefall.providers.fake import FakeProvider
from freefall.safety.gate import SafetyGate
from freefall.safety.killswitch import KillSwitch
from freefall.tasks.recovery import DONE, FAILED, RECENT_WINDOW_S, SKIPPED, STARTED, RunJournal
from freefall.types import DisplayGeometry, Frame

DISPLAY = DisplayGeometry(1, 0, 0, 1512, 982, 2.0)


def frame():
    return Frame(b"\xff\xd8jpeg", 1280, 720, 0.0, display=DISPLAY)


def test_recent_outcomes_keeps_finished_steps_inside_window_newest_last(tmp_path):
    journal = RunJournal(tmp_path / "recovery.jsonl")
    start = time.time()
    journal.start("r1", "a", "open", "open Brave")
    journal.finish("r1", "a", DONE, action="open", line="open Brave")
    journal.start("r1", "b", "click", "click 30 30")
    journal.finish("r1", "b", FAILED, "denied", action="click", line="click 30 30")
    journal.start("r1", "c", "type", 'type "hi"')
    journal.finish("r1", "c", SKIPPED, action="type", line='type "hi"')
    journal.start("r1", "d", "inspect", "inspect 1 2 3 4")  # still started: not an outcome

    out = journal.recent_outcomes(now=start + 1)
    assert [r.line for r in out] == ["open Brave", "click 30 30", 'type "hi"']
    assert [r.status for r in out] == [DONE, FAILED, SKIPPED]

    # Rows older than 30 minutes drop out.
    later = journal.recent_outcomes(now=start + RECENT_WINDOW_S + 5)
    assert later == []


def test_recent_outcomes_collapses_duplicates_and_honours_limit(tmp_path):
    journal = RunJournal(tmp_path / "recovery.jsonl")
    journal.finish("r1", "a", DONE, action="open", line="open Brave")
    journal.finish("r1", "b", DONE, action="open", line="open Brave")
    for i in range(5):
        journal.finish("r2", f"s{i}", DONE, action="open", line=f"open App{i}")
    out = journal.recent_outcomes(limit=3)
    assert [r.line for r in out] == ["open App2", "open App3", "open App4"]


def test_recent_lines_carry_status_outcome_and_age(tmp_path):
    journal = RunJournal(tmp_path / "recovery.jsonl")
    now = time.time()
    journal.finish("r1", "a", DONE, action="open", line="open Brave")
    journal.finish("r1", "b", FAILED, "denied", action="click", line="click 30 30")
    lines = journal.recent_lines(now=now + 120)
    assert lines == [
        "done: open Brave [2 min ago]",
        "fail: click 30 30 (denied) [2 min ago]",
    ]


def test_build_context_prints_recent_actions_only_when_present():
    base = dict(
        task="open brave", frame=frame(), turn=1, max_turns=4, held="",
        confirmed=[], feedback=[],
    )
    assert "Recent actions" not in build_context(**base)
    ctx = build_context(**base, recent_actions=["done: open Brave [3 min ago]"])
    assert "Recent actions (newest last, last 30 min" in ctx
    assert "- done: open Brave [3 min ago]" in ctx


def test_brain_planner_sees_recent_journal_outcomes(tmp_path):
    journal = RunJournal(tmp_path / "recovery.jsonl")
    journal.start("older", "a", "open", "open Brave")
    journal.finish("older", "a", DONE, action="open", line="open Brave")

    clock = SessionClock()
    ring = FrameRing()
    ring.push(Frame(b"\xff\xd8jpeg", 1280, 720, clock.now(), display=DISPLAY))
    ks = KillSwitch()
    decider = FakeDecider({"risk": 0, "step_done": 0.9})
    provider = FakeProvider(script='say "already open"\ndone "ok"\n', chunk=5)
    brain = Brain(
        provider=provider,
        decider=decider,
        ring=ring,
        executor=Executor(DryRunBackend(), clock, ks),
        gate=SafetyGate(decider),
        clock=clock,
        killswitch=ks,
        config=BrainConfig(max_turns=2, verify_done=False, journal=journal),
        printer=lambda _: None,
    )
    asyncio.run(brain.run("open brave"))
    prompt = provider.calls[0]["messages"][-1].content
    assert "Recent actions" in prompt
    assert "done: open Brave" in prompt
