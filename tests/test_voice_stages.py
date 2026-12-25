"""Voice pipeline stage log: every stage is visible, and a dead decider says so.

A failed addressed-to-agent decision drops the utterance on purpose (fail
closed). Before the trace, that silence was indistinguishable from a quiet
room: no error, no log, no action.
"""

from __future__ import annotations

import asyncio

from voxclick.audio.stt import FakeSTT
from voxclick.audio.voice import VoicePipeline
from voxclick.decide.base import Answer


PCM_1S = b"\x00\x00" * 16000


class DownDecider:
    name = "down"

    async def decide(self, questions, *, text="", images=(), state=None):
        raise RuntimeError("decider unreachable")


class YesDecider:
    name = "yes"

    async def decide(self, questions, *, text="", images=(), state=None):
        return [Answer(name=q.name, kind=q.kind, probability=0.95) for q in questions]


def _final(pipe: VoicePipeline) -> None:
    asyncio.run(pipe._final(PCM_1S, 16000, 0.0, None))


def test_decider_failure_is_logged_not_silent():
    lines: list[str] = []
    pipe = VoicePipeline(stt=FakeSTT("open notepad"), decider=DownDecider(), trace=lines.append)
    _final(pipe)

    assert pipe.had_final_decision_failure is True
    assert pipe.decision_errors == ["RuntimeError"]
    assert pipe.events[-1].kind == "ignored"
    assert any("decide_error" in line and "RuntimeError" in line for line in lines)
    assert any("ignored" in line for line in lines)


def test_understood_turn_logs_transcript_decide_and_action():
    lines: list[str] = []
    fired: list[str] = []
    pipe = VoicePipeline(
        stt=FakeSTT("open notepad"),
        decider=YesDecider(),
        trace=lines.append,
        on_final=fired.append,
    )
    _final(pipe)

    assert pipe.events[-1].kind == "final"
    assert fired == ["open notepad"]
    joined = "\n".join(lines)
    assert "transcript" in joined
    assert "decide" in joined and "p=0.95" in joined
    assert "action" in joined
    # Every line carries the pipeline stamp, so stages can be ordered.
    assert all("ms " in line for line in lines)


class UnreachableDecider:
    name = "nemotron"

    async def decide(self, questions, *, text="", images=(), state=None):
        raise ConnectionError("no server answered")


def test_unreachable_decider_falls_back_to_the_offline_one():
    # An endpoint that is down is not a user who stayed quiet: the same words
    # are judged offline instead of being dropped after a 2.5 s wait.
    lines: list[str] = []
    fired: list[str] = []
    pipe = VoicePipeline(
        stt=FakeSTT("open notepad"),
        decider=UnreachableDecider(),
        fallback_decider=YesDecider(),
        trace=lines.append,
        on_final=fired.append,
    )
    _final(pipe)

    assert pipe.events[-1].kind == "final"
    assert fired == ["open notepad"]
    assert pipe.had_final_decision_failure is False
    # The recovered turn is not a decision failure.
    assert pipe.decision_errors == []
    assert any("decide_fallback" in line for line in lines)


def test_unsure_decider_does_not_fall_back():
    # A decider that answered (or broke for another reason) keeps the
    # fail-closed rule: no task starts from an unjudged transcript.
    pipe = VoicePipeline(
        stt=FakeSTT("open notepad"),
        decider=DownDecider(),
        fallback_decider=YesDecider(),
    )
    _final(pipe)
    assert pipe.events[-1].kind == "ignored"
    assert pipe.had_final_decision_failure is True


def test_trace_errors_never_break_the_turn():
    def broken(_line: str) -> None:
        raise OSError("disk full")

    pipe = VoicePipeline(stt=FakeSTT("open notepad"), decider=YesDecider(), trace=broken)
    _final(pipe)
    assert pipe.events[-1].kind == "final"
