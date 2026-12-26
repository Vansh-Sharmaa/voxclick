"""Regression tests for real-time latency and reliability policies."""

from __future__ import annotations

import asyncio

import pytest

from voxclick.clock import SessionClock
from voxclick.commands import Command, parse_line
from voxclick.decide.fake import FakeDecider
from voxclick.safety.gate import SafetyGate
from voxclick.types import Frame
from voxclick.brain.prompt import system_prompt
from voxclick.brain.realtime import (
    ActionPolicy,
    FreshnessPolicy,
    LoopObserver,
    RiskBatcher,
    execute_with_policy,
    pick_fresh_frame,
)
from voxclick.server.dispatch import recoverable


@pytest.fixture(autouse=True)
def _pin_host(monkeypatch):
    import brain_host

    brain_host.as_brain_host(monkeypatch, "windows")


def frame(seq=1, t=1.0, jpeg=b"fake-jpeg"):
    return Frame(jpeg=jpeg, width=1280, height=720, t=t, seq=seq, observation_id=f"obs-{seq}")


def cmd(line):
    c = parse_line(line, width=1280, height=720)
    assert isinstance(c, Command), line
    return c


def test_frame_b64_is_cached():
    f = frame()
    assert f.b64() is f.b64()
    assert f.b64() == "ZmFrZS1qcGVn"


def test_system_prompt_is_memoized():
    a = system_prompt(platform="windows", app_client=True, draw=True, elements=True)
    b = system_prompt(platform="windows", app_client=True, draw=True, elements=True)
    assert a is b
    assert system_prompt(platform="windows", app_client=True, draw=True, elements=False) != a


async def _risk_batch(gate, lines, *, decider_answers=None):
    batch = RiskBatcher(gate, coalesce_s=0.01)
    f = frame()
    futs = [batch.submit(cmd(line), frame=f, context="Task: open the page") for line in lines]
    await batch.flush()
    verdicts = [await fut for fut, _ in futs]
    return verdicts, batch


def test_risk_batcher_sends_one_request_and_one_screenshot_for_many_lines():
    decider = FakeDecider({"risk": 4})
    gate = SafetyGate(decider=decider, mode="mutating", threshold=0.6, platform="windows")
    lines = ['click 10 10', 'type "hello"', 'click 40 40', 'press return']
    verdicts, batch = asyncio.run(_risk_batch(gate, lines))
    assert len(verdicts) == 4
    assert all(v.action == "confirm" for v in verdicts)
    assert len(decider.calls) == 1  # one decider HTTP request, not four
    assert len(decider.calls[0]["questions"]) == 4
    assert len(set(decider.calls[0]["questions"])) == 4
    assert decider.calls[0]["images"] == 1  # one screenshot upload
    assert batch.decider_calls == 1 and batch.questions_batched == 4
    # Each question carries its own action so the decider scores them separately.
    assert "Proposed action: press return" in decider.calls[0]["instructions"][-1]


def test_risk_batcher_keeps_fast_path_and_no_risk_lines_local():
    decider = FakeDecider({"risk": 4})
    gate = SafetyGate(decider=decider, mode="mutating", threshold=0.6, platform="windows")
    # move needs no risk check; el_type on a plain named field takes the fast path.
    fast_cmd = Command(
        "el_type",
        {"text": "hello", "el": 1, "element": {"role": "AXTextField", "title": "Search"}},
        'type #1 "hello"',
        0,
    )
    batch = RiskBatcher(gate, coalesce_s=0.01)
    f = frame()

    async def run():
        a1, _ = batch.submit(cmd("move 10 10"), frame=f, context="Task: x")
        a2, _ = batch.submit(fast_cmd, frame=f, context="Task: x")
        await batch.flush()
        return await a1, await a2

    v1, v2 = asyncio.run(run())
    assert v1.action == "allow" and not v1.fast
    assert v2.action == "allow" and v2.fast
    assert batch.decider_calls == 0 and len(decider.calls) == 0


def test_risk_batcher_cache_avoids_repeat_question_on_same_observation():
    decider = FakeDecider({"risk": 0})
    gate = SafetyGate(decider=decider, mode="mutating", threshold=0.6, platform="windows")
    batch = RiskBatcher(gate, coalesce_s=0.01)
    f = frame()

    async def run():
        a1, _ = batch.submit(cmd("click 10 10"), frame=f, context="Task: x")
        await batch.flush()
        a2, _ = batch.submit(cmd("click 10 10"), frame=f, context="Task: x")
        await batch.flush()
        return await a1, await a2

    v1, v2 = asyncio.run(run())
    assert v1.action == v2.action == "allow"
    assert len(decider.calls) == 1
    assert batch.cache_hits == 1


def test_risk_batcher_concurrent_flush_does_not_drop_verdicts():
    """The end-of-stream flush must await, not cancel, an in-flight timer flush."""
    gate = SafetyGate(decider=FakeDecider(delay_s=0.05), mode="mutating", threshold=0.6, platform="windows")
    batch = RiskBatcher(gate, coalesce_s=0.01)
    f = frame()

    async def run():
        futs = [batch.submit(cmd(line), frame=f, context="Task: x")[0] for line in ("click 10 10", "press return")]
        await asyncio.sleep(0.04)  # the coalescing timer is already awaiting the decider
        await batch.flush()  # the stream ends while that flush is in flight
        async with asyncio.timeout(2):
            return await asyncio.gather(*futs)

    verdicts = asyncio.run(run())
    assert len(verdicts) == 2
    assert all(v.action in ("allow", "confirm") for v in verdicts)
    assert batch.decider_calls == 1


def test_risk_batcher_fails_closed_when_decider_is_unreachable():
    class Dead:
        name = "dead"

        async def decide(self, questions, *, text="", images=(), state=None):
            raise ConnectionRefusedError("down")

    gate = SafetyGate(decider=Dead(), mode="mutating", threshold=0.6, platform="windows")
    verdicts, _ = asyncio.run(_risk_batch(gate, ['click 10 10', 'press return']))
    assert all(v.action in ("allow", "confirm") for v in verdicts)
    assert gate.decider_unreachable == "ConnectionRefusedError"


def test_action_policy_retries_only_idempotent_verbs():
    calls = []

    class Res:
        def __init__(self, error=None):
            self.error = error

    async def flaky():
        calls.append(1)
        return Res("no acknowledgement" if len(calls) == 1 else None)

    policy = ActionPolicy(timeout_s=1.0, max_attempts=2, backoff_s=0.0)
    out = asyncio.run(execute_with_policy(flaky, cmd("scroll 100 100 0 3"), policy))
    assert out.attempts == 2 and out.error is None
    assert len(calls) == 2

    calls.clear()
    out = asyncio.run(execute_with_policy(flaky, cmd("click 10 10"), policy))
    assert out.attempts == 1 and len(calls) == 1  # never auto-retry a click


def test_action_policy_bounds_timeout():
    class Res:
        error = None

    async def hung():
        await asyncio.sleep(5)
        return Res()

    out = asyncio.run(
        execute_with_policy(hung, cmd("move 10 10"), ActionPolicy(timeout_s=0.05, max_attempts=2))
    )
    assert out.timed_out and out.error and "timeout" in out.error
    assert out.recovery == "recover"


def test_pick_fresh_frame_reuses_recent_and_waits_when_stale():
    from voxclick.capture.ring import FrameRing

    ring = FrameRing()
    clock = SessionClock()
    old = Frame(jpeg=b"a", width=10, height=10, t=clock.now() - 0.2)
    ring.push(old)
    got = asyncio.run(
        pick_fresh_frame(ring, clock, fresh_after=0.0, policy=FreshnessPolicy(max_age_s=1.5, wait_s=0.1))
    )
    assert got is old

    async def late():
        async def later():
            await asyncio.sleep(0.03)
            ring.push(Frame(jpeg=b"b", width=10, height=10, t=clock.now()))

        asyncio.create_task(later())
        return await pick_fresh_frame(
            ring, clock, fresh_after=old.t + 10, policy=FreshnessPolicy(max_age_s=1.5, wait_s=0.3)
        )

    assert asyncio.run(late()) is not old


def test_loop_observer_never_raises():
    events = []

    async def broken(stage, data):
        events.append(stage)
        raise RuntimeError("ui down")

    observer = LoopObserver(on_event=broken)
    asyncio.run(observer.stage("plan", turn=1))
    assert events == ["plan"]


def test_recovery_hints_are_explicit():
    assert recoverable("no_target_app", "background")
    assert recoverable("stale_target", "background") is None
    assert not recoverable("no_target_app", "drive")


def test_realtime_config_defaults_and_validation():
    from voxclick.config import Config, ConfigError, load_config

    cfg = Config()
    assert cfg.action_timeout_s == 8.0
    assert cfg.action_max_attempts == 2
    assert cfg.risk_batch is False
    assert cfg.loop_trace is False
    assert load_config(overrides={"risk_batch": True, "action_timeout_s": 4.0}).risk_batch is True
    with pytest.raises(ConfigError, match="action_max_attempts"):
        load_config(overrides={"action_max_attempts": 9})
