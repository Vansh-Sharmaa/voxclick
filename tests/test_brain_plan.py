"""P1-1 integration: the brain runs typed plans through the scheduler."""

from __future__ import annotations

import asyncio
import json

from freefall.act.ax import AXElement
from freefall.act.executor import Executor
from freefall.act.quartz import DryRunBackend
from freefall.brain import Brain, BrainConfig
from freefall.brain.prompt import system_prompt
from freefall.capture.ring import FrameRing
from freefall.clock import SessionClock
from freefall.commands import Command, Rejected, parse_line
from freefall.decide.fake import FakeDecider
from freefall.providers.fake import FakeProvider
from freefall.safety.gate import SafetyGate
from freefall.safety.killswitch import KillSwitch
from freefall.types import DisplayGeometry, Frame

DISPLAY = DisplayGeometry(1, 0, 0, 1512, 982, 2.0)


def make(script, **cfg):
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
        config=BrainConfig(**{"max_turns": 3, "verify_done": False, **cfg}),
        printer=lambda msg: None,
    )
    brain.ax_chain = lambda x, y: [AXElement("AXWindow", "Editor")]
    return brain, backend


def test_plan_line_parses_a_json_array():
    steps = [{"id": "a", "action": "open", "line": 'open "Brave"', "role": "navigator"}]
    cmd = parse_line("plan " + json.dumps(steps))
    assert isinstance(cmd, Command)
    assert cmd.verb == "plan"
    assert cmd.args["steps"] == steps


def test_plan_line_rejects_bad_json():
    assert isinstance(parse_line("plan not json"), Rejected)


def test_dependent_plan_steps_run_in_order():
    steps = [
        {"id": "first", "action": "press", "line": "press a", "role": "operator"},
        {"id": "second", "action": "press", "line": "press b", "role": "operator", "depends_on": ["first"]},
    ]
    brain, backend = make("plan " + json.dumps(steps) + '\ndone "ok"\n')
    result = asyncio.run(brain.run("press two keys"))
    assert result.status == "done"
    keys = [e.key for e in backend.posted if e.kind == "key_down"]
    assert keys == ["a", "b"]
    assert any("2 step(s)" in c for c in brain.confirmed)


def test_plan_refuses_a_step_without_a_line():
    steps = [{"id": "a", "action": "open"}]
    brain, backend = make("plan " + json.dumps(steps) + '\ndone "ok"\n')
    asyncio.run(brain.run("bad plan"))
    assert not backend.posted
    assert any("no command line" in f for f in brain.feedback)


def test_plan_refuses_a_dependency_cycle():
    steps = [
        {"id": "a", "action": "press", "line": "press a", "depends_on": ["b"]},
        {"id": "b", "action": "press", "line": "press b", "depends_on": ["a"]},
    ]
    brain, backend = make("plan " + json.dumps(steps) + '\ndone "ok"\n')
    asyncio.run(brain.run("cyclic plan"))
    assert not backend.posted
    assert any("cycle" in f for f in brain.feedback)


def test_prompt_hint_is_opt_in():
    assert "Typed plans" not in system_prompt()
    assert "Typed plans" in system_prompt(plans=True)


def test_worker_roles_and_instruction_render_dependency_results():
    steps = [
        {"id": "find", "action": "say", "line": 'say "top trending repo"', "worker": "browser"},
        {
            "id": "tell",
            "action": "say",
            "worker": "reporter",
            "depends_on": ["find"],
            "instruction": "Tell me: {find}",
        },
    ]
    brain, backend = make("plan " + json.dumps(steps) + '\ndone "ok"\n')
    result = asyncio.run(brain.run("find the top repo and tell me"))
    assert result.status == "done"
    assert "top trending repo" in brain.said
    assert "Tell me: top trending repo" in brain.said


def test_reporter_without_instruction_summarizes_only_completed_steps():
    steps = [
        {"id": "ok", "action": "say", "line": 'say "found it"', "worker": "desktop"},
        {"id": "bad", "action": "open", "line": "not a command", "worker": "desktop"},
        {"id": "report", "action": "say", "worker": "reporter", "depends_on": ["ok", "bad"]},
    ]
    brain, backend = make("plan " + json.dumps(steps) + '\ndone "ok"\n')
    asyncio.run(brain.run("run two things"))
    # The reporter depends on failed `bad`, so it is skipped and never invents
    # a result for it.
    assert not any("bad" in s for s in brain.said)


def test_prompt_documents_worker_instruction_and_placeholders():
    prompt = system_prompt(plans=True)
    assert "worker" in prompt and "instruction" in prompt and "{id}" in prompt
    assert "completed results" in prompt
