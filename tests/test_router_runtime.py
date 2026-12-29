from __future__ import annotations

import asyncio

from voxclick.act.executor import Executor
from voxclick.act.quartz import DryRunBackend
from voxclick.brain import Brain, BrainConfig
from voxclick.capture.ring import FrameRing
from voxclick.clock import SessionClock
from voxclick.decide.fake import FakeDecider
from voxclick.providers.fake import FakeProvider
from voxclick.safety.gate import SafetyGate
from voxclick.safety.killswitch import KillSwitch
from voxclick.types import DisplayGeometry, Frame

DISPLAY = DisplayGeometry(1, 0, 0, 1512, 982, 2.0)


def test_text_only_turn_with_zero_frames_does_not_crash():
    clock = SessionClock()
    ring = FrameRing()
    ring.push(Frame(b"\xff\xd8jpeg", 1280, 831, clock.now(), display=DISPLAY))
    ks = KillSwitch()
    provider = FakeProvider(script='done "Paris is the capital of France."\n', chunk=5)
    brain = Brain(
        provider=provider,
        decider=FakeDecider({"risk": 0, "step_done": 0.9}),
        ring=ring,
        executor=Executor(DryRunBackend(), clock, ks),
        gate=SafetyGate(FakeDecider({"risk": 0, "step_done": 0.9})),
        clock=clock,
        killswitch=ks,
        config=BrainConfig(max_turns=1, frames_per_turn=0, verify_done=False),
        printer=lambda _msg: None,
    )
    result = asyncio.run(brain.run("what is the capital of France?"))
    assert result.status == "done"
    # SIMPLE route sends no screenshot to the model.
    assert provider.timing is not None
