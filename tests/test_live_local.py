"""Local Live backend: on-device STT + a local vision provider, no cloud."""

import array
import asyncio

import pytest

from voxclick.audio.stt import FakeSTT
from voxclick.config import Config
from voxclick.live import make_backend
from voxclick.live.base import LiveEvent
from voxclick.live.local import LocalLiveBackend, planner_spec
from voxclick.types import Frame


class StubProvider:
    name = "ollama:stub"
    supports_images = True
    supports_audio_in = False

    def __init__(self, reply='click 100 200\nsay "done"\n'):
        self.reply = reply
        self.calls = []

    async def stream(self, messages, *, images=(), tools=(), max_tokens=800):
        self.calls.append({"messages": messages, "images": len(images)})
        yield self.reply


def test_planner_spec_only_allows_local_vendors():
    cfg = Config(provider="openai:gpt-6-luna")
    assert planner_spec("", cfg) == "ollama:qwen2.5vl"
    assert planner_spec("qwen2.5vl", cfg) == "ollama:qwen2.5vl"
    assert planner_spec("qwen2.5vl:7b", cfg) == "ollama:qwen2.5vl:7b"
    assert planner_spec("ollama:llava", cfg) == "ollama:llava"
    assert planner_spec("lmstudio:qwen", cfg) == "lmstudio:qwen"
    with pytest.raises(ValueError, match="local model"):
        planner_spec("openai:gpt-4o", cfg)
    assert planner_spec("", Config(provider="ollama:qwen2.5vl")) == "ollama:qwen2.5vl"


def test_make_backend_registers_local_live():
    cfg = Config(stt="whisper-local", provider="ollama:qwen2.5vl")
    backend = make_backend("local:ollama:qwen2.5vl", cfg)
    assert isinstance(backend, LocalLiveBackend)
    assert backend.local is True
    assert backend.name == "local:ollama:qwen2.5vl"


def test_local_live_requires_local_speech_to_text():
    cfg = Config(stt="openai:gpt-4o-mini-transcribe", provider="ollama:qwen2.5vl")
    with pytest.raises(ValueError, match="on-device speech-to-text"):
        make_backend("local:ollama:qwen2.5vl", cfg)


def loud(rate=16000, seconds=0.1):
    return array.array("h", [12000] * int(rate * seconds)).tobytes()


def quiet(rate=16000, seconds=0.1):
    return bytes(int(rate * seconds) * 2)


def test_local_live_turn_audio_to_tool_call():
    cfg = Config(stt="fake:unused", provider="ollama:qwen2.5vl")
    provider = StubProvider()
    backend = LocalLiveBackend("ollama:qwen2.5vl", cfg, stt=FakeSTT("click save"), provider=provider, silence_ms=50)
    frame = Frame(jpeg=b"", width=640, height=400, t=1.0, seq=1)

    async def run():
        await backend.connect("system prompt", [])
        assert await backend.send_frame(frame) is True
        await backend.send_audio(loud(), 16000)
        await backend.send_audio(quiet(), 16000)
        events = []
        for _ in range(6):
            ev = await asyncio.wait_for(backend.q.get(), 2)
            events.append(ev)
            if ev.kind == "turn_complete":
                break
        await backend.close()
        return events

    events = asyncio.run(run())
    kinds = [e.kind for e in events]
    assert "activity" in kinds and "transcript_in" in kinds and "tool_call" in kinds
    call = next(e for e in events if e.kind == "tool_call")
    assert call.name == "act" and call.args["lines"] == ["click 100 200", 'say "done"']
    assert backend.frames_sent == 1
    assert provider.calls and provider.calls[0]["images"] == 1


def test_local_live_prose_becomes_spoken_reply():
    cfg = Config(stt="fake:unused", provider="ollama:qwen2.5vl")
    backend = LocalLiveBackend(
        "ollama:qwen2.5vl", cfg, stt=FakeSTT("x"), provider=StubProvider("I cannot see a button."), silence_ms=50
    )

    async def run():
        await backend.connect("", [])
        await backend.send_text("where is save?")
        events = []
        for _ in range(6):
            ev = await asyncio.wait_for(backend.q.get(), 2)
            events.append(ev)
            if ev.kind == "turn_complete":
                break
        return events

    events = asyncio.run(run())
    assert any(e.kind == "transcript_out" and "cannot see" in e.text for e in events)
    assert not any(e.kind == "tool_call" for e in events)


def test_local_live_usage_is_free():
    ev = LiveEvent("usage")
    assert ev.kind == "usage"
