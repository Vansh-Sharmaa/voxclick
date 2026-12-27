"""Regression tests for VoxClick latency and scaling upgrades."""

from __future__ import annotations

import asyncio

from voxclick.audio.stt import FakeSTT
from voxclick.audio.voice import VoicePipeline
from voxclick.decide.base import Answer
from voxclick.providers._http import prewarm
from voxclick.tasks.scheduler import Scheduler, Step
from voxclick.tools.registry import ToolRegistry, ToolSpec


def test_scheduler_deduplicates_readonly_steps():
    calls: list[str] = []

    async def execute(step: Step, _ctx) -> str:
        calls.append(step.id)
        return f"result:{step.instruction}"

    steps = [
        {"id": "r1", "action": "read", "instruction": "same query", "worker": "research"},
        {"id": "r2", "action": "read", "instruction": "same query", "worker": "research"},
        {"id": "r3", "action": "read", "instruction": "other query", "worker": "research"},
        {"id": "m1", "action": "press", "line": "press return", "worker": "desktop"},
        {"id": "m2", "action": "press", "line": "press return", "worker": "desktop"},
    ]
    report = asyncio.run(Scheduler(concurrency=4).run(steps, execute))
    assert report.ok
    assert report.results["r1"].value == report.results["r2"].value == "result:same query"
    # r1 and r2 share one execution; r3, m1, m2 each execute once.
    assert len(calls) == 4
    assert calls.count("r3") == 1
    assert calls.count("m1") == 1
    assert calls.count("m2") == 1


def test_registry_prompt_hint_compacts_when_over_twelve_tools():
    reg = ToolRegistry()
    long_desc = "A" * 140
    for i in range(14):
        reg.register(
            ToolSpec(
                name=f"tool_{i}",
                description=long_desc,
                parameters={"type": "object", "properties": {"q": {"type": "string"}}},
                handler=lambda _a, _c: "",
            )
        )
    hint = reg.prompt_hint(max_desc=50)
    assert "tool_0(q):" in hint
    assert long_desc not in hint
    assert "…" in hint


def test_voice_smart_turn_allows_punctuated_two_word_partial():
    intents: list[str] = []

    class YesDecider:
        name = "yes"

        async def decide(self, questions, *, text="", images=(), state=None):
            return [Answer(questions[0].id, 0.95)]

    async def chunks():
        yield (b"\x40\x1f" * 1600, 16000)  # 100 ms speech
        await asyncio.sleep(0.03)
        yield (b"\x00\x00" * 1600, 16000)  # silence triggers partial
        await asyncio.sleep(0.03)
        yield (b"\x00\x00" * 9600, 16000)  # hangover closes utterance

    vp = VoicePipeline(
        stt=FakeSTT("Open notepad."),
        decider=YesDecider(),
        on_intent=intents.append,
        min_words_for_intent=4,
        act_threshold=0.7,
        partial_every_s=0.01,
        addressed_active=True,
    )
    asyncio.run(vp.run(chunks()))
    assert intents == ["Open notepad."]


def test_http_prewarm_ignores_empty_and_invalid_urls():
    asyncio.run(prewarm(""))
    asyncio.run(prewarm("not-a-valid-url"))


def test_stream_write_text_halts_when_target_window_changes(tmp_path):
    import pytest
    from voxclick.config import Config
    from voxclick.dictation import DictationError, TargetWindowLock, stream_write_text

    class FlippingLock(TargetWindowLock):
        def __init__(self):
            super().__init__(12345, "Editor")
            self.calls = 0

        def verify(self, current_hwnd=None) -> bool:
            self.calls += 1
            return self.calls == 1  # first chunk allowed, second chunk window switched

    cfg = Config(data_dir=str(tmp_path))

    async def chunks():
        yield "Hello "
        yield "world"

    with pytest.raises(DictationError, match="target window changed during write"):
        asyncio.run(stream_write_text(cfg, chunks(), live=True, expected_lock=FlippingLock()))
