"""Tests for P0-P2 real-time latency optimizations."""

from __future__ import annotations

import asyncio

from contextlib import asynccontextmanager

import httpx
import pytest

from voxclick.audio import stt
from voxclick.audio.voice import VoicePipeline
from voxclick.brain import multi
from voxclick.commands import Command, parse_line
from voxclick.config import Config
from voxclick.decide.base import Answer
from voxclick.mcp.client import MCPConnectionManager, ToolUnavailable
from voxclick.safety.gate import SafetyGate


def test_endpointing_defaults() -> None:
    # 500 ms hangover is the measured-safe value (audio/vad.py): below it,
    # words after a short pause get cut off. Low latency comes from acting on
    # early intent-complete partials and the GUI streaming path, not from an
    # unsafe hangover. partial_every_s stays 1.0 to avoid hammering local STT
    # ~3x more per utterance on the Python path.
    cfg = Config()
    assert cfg.vad_hangover_ms == 500
    assert cfg.partial_every_s == 1.0


def test_local_whisper_uses_pooled_client_and_skips_resample(monkeypatch) -> None:
    calls = 0

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json={"text": "scroll down"})

    async def run() -> None:
        nonlocal calls
        pooled = httpx.AsyncClient(transport=httpx.MockTransport(handler))

        def fake_client(base_url: str = "") -> httpx.AsyncClient:
            nonlocal calls
            calls += 1
            return pooled

        monkeypatch.setattr(stt, "client", fake_client)
        # Ensure resample is not imported/called when already at LOCAL_RATE (16000)
        import voxclick.audio.sources as sources_mod

        monkeypatch.setattr(sources_mod, "resample", lambda *a, **kw: (_ for _ in ()).throw(AssertionError("resampled")))

        w = stt.LocalWhisper("base", "http://127.0.0.1:8080/v1")
        pcm = b"\x00\x00" * 320
        t1 = await w.transcribe(pcm, stt.LOCAL_RATE)
        t2 = await w.transcribe(pcm, stt.LOCAL_RATE)
        assert t1 == "scroll down"
        assert t2 == "scroll down"
        assert calls >= 2
        assert not pooled.is_closed
        await pooled.aclose()

    asyncio.run(run())


def test_mcp_persistent_session_reuses_and_closes(tmp_path) -> None:
    mgr = MCPConnectionManager(tmp_path)
    mgr.add_stdio("demo", "fake-cmd", [])
    mgr.set_tool_enabled("demo", "ping", True)

    opens = 0
    closed = 0

    class FakeResp:
        content = [type("Item", (), {"text": "pong"})()]
        structuredContent = None

    class FakeSession:
        async def call_tool(self, name, args):
            return FakeResp()

    async def fake_get_live(cfg):
        nonlocal opens
        existing = mgr._sessions.get(cfg.name)
        if existing is not None:
            return existing
        opens += 1

        class FakeLive:
            loop = asyncio.get_running_loop()

            async def execute(self, op, timeout_s=None):
                return await op(FakeSession())

            async def aclose(self):
                nonlocal closed
                closed += 1

        live = FakeLive()
        mgr._sessions[cfg.name] = live  # type: ignore[assignment]
        return live

    mgr._get_live = fake_get_live  # type: ignore[method-assign]

    async def run() -> None:
        r1 = await mgr.call_tool("mcp.demo.ping", {})
        r2 = await mgr.call_tool("mcp.demo.ping", {})
        assert "pong" in r1 and "pong" in r2
        assert opens == 1
        await mgr.aclose()
        assert closed == 1

    asyncio.run(run())


def test_voice_pipeline_addressed_fast_path_and_chatter_guard() -> None:
    decider_calls = 0

    class RejectDecider:
        async def decide(self, questions, *, text=""):
            nonlocal decider_calls
            decider_calls += 1
            return [Answer(name=q.name, kind=q.kind, probability=0.1) for q in questions]

    async def run() -> None:
        # 1. Background chatter (addressed_active=False, no wake_word) still hits decider and is rejected.
        p1 = VoicePipeline(stt=stt.FakeSTT("hello"), decider=RejectDecider(), addressed_active=False)
        prob1, _ = await p1._addressed("pass the salt", partial=False)
        assert decider_calls == 1
        assert prob1 == 0.1

        # 2. Active overlay/session skips decider fast-path.
        p2 = VoicePipeline(stt=stt.FakeSTT("scroll down"), decider=RejectDecider(), addressed_active=True)
        prob2, dms = await p2._addressed("scroll down", partial=False)
        assert decider_calls == 1  # unchanged!
        assert prob2 == 1.0 and dms == 0.0

    asyncio.run(run())


def test_mcp_real_live_session_no_retry_on_mutating_and_cleanup(tmp_path) -> None:
    mgr = MCPConnectionManager(tmp_path)
    cfg = mgr.add_stdio("demo", "fake-cmd", [])
    cfg.mutating_tools = ["wipe"]
    servers = mgr._load()
    servers["demo"] = cfg
    mgr._save(servers)
    mgr.set_tool_enabled("demo", "ping", True)
    mgr.set_tool_enabled("demo", "wipe", True)

    opens = 0
    closes = 0
    wipe_calls = 0

    class FakeResp:
        content = [type("Item", (), {"text": "ok"})()]
        structuredContent = None

    class FakeSession:
        async def call_tool(self, name, args):
            nonlocal wipe_calls
            if name == "wipe":
                wipe_calls += 1
                raise RuntimeError("boom after side effect")
            return FakeResp()

    @asynccontextmanager
    async def fake_open(server_cfg):
        nonlocal opens, closes
        opens += 1
        try:
            yield FakeSession()
        finally:
            closes += 1

    mgr._open_session = fake_open  # type: ignore[method-assign]

    async def run() -> None:
        r1 = await mgr.call_tool("mcp.demo.ping", {})
        r2 = await mgr.call_tool("mcp.demo.ping", {})
        assert "ok" in r1 and "ok" in r2
        assert opens == 1 and closes == 0

        with pytest.raises(ToolUnavailable):
            await mgr.call_tool("mcp.demo.wipe", {}, approve=lambda _: True)
        # Mutating tool must NEVER be retried automatically.
        assert wipe_calls == 1
        await mgr.aclose()
        assert closes >= 1

    asyncio.run(run())


def test_deterministic_compound_split() -> None:
    assert multi.deterministic_split("open YouTube and then open GitHub") == ["open YouTube", "open GitHub"]
    assert multi.deterministic_split("open GitHub and Calculator") == ["open GitHub", "open Calculator"]
    assert multi.deterministic_split("scroll down, then click save") == ["scroll down", "click save"]
    # Ambiguous pronoun or non-app "and" falls back to None (model splitter)
    assert multi.deterministic_split("open the file and save it") is None
    assert multi.deterministic_split("search for python and rust") is None
    # Single request returns None
    assert multi.deterministic_split("scroll down") is None


def test_match_early_partial_only_accepts_safe_local_commands() -> None:
    from voxclick import instant

    for safe in (
        "scroll down",
        "scroll up 2",
        "page down",
        "scroll down 2 pages",
        "next tab",
        "zoom in",
    ):
        assert instant.match_early_partial(safe) is not None, safe

    for risky in (
        "click",
        "click send",
        "type hello",
        "press enter",
        "press ctrl+w",
        "open notepad",
        "scroll down and open notepad",
        "delete that",
    ):
        assert instant.match_early_partial(risky) is None, risky


def test_instant_partial_fires_before_final_after_wake() -> None:
    from voxclick import instant
    from voxclick.audio.voice import VoicePipeline

    rate = 16_000
    speech = b"\x40\x1f" * 1440
    silence = bytes(rate)
    intents: list[str] = []
    finals: list[str] = []
    decider_calls = 0

    class FixedSTT:
        async def transcribe(self, pcm, rate):
            return "hey vox scroll down"

    class YesDecider:
        async def decide(self, questions, *, text=""):
            nonlocal decider_calls
            decider_calls += 1
            return [Answer(name=q.name, kind=q.kind, probability=0.95) for q in questions]

    async def chunks():
        for _ in range(5):
            yield speech, rate
            await asyncio.sleep(0.03)
        yield silence, rate

    async def run() -> None:
        pipe = VoicePipeline(
            FixedSTT(),
            YesDecider(),
            partial_every_s=0,
            wake_word="hey vox",
            instant_ready=lambda text: instant.match_early_partial(text) is not None,
            on_intent=intents.append,
            on_final=finals.append,
        )
        events = await pipe.run(chunks())
        assert intents == ["scroll down"]
        assert finals == ["scroll down"]
        assert decider_calls == 0
        assert any(e.kind == "intent" for e in events)
        kinds = [e.kind for e in events if e.kind in {"intent", "final"}]
        assert kinds == ["intent", "final"]

    asyncio.run(asyncio.wait_for(run(), 2))


def test_instant_partial_without_address_evidence_is_judged_by_decider() -> None:
    from voxclick import instant
    from voxclick.audio.voice import VoicePipeline

    rate = 16_000
    speech = b"\x40\x1f" * 1440
    silence = bytes(rate)
    intents: list[str] = []
    finals: list[str] = []
    decider_calls = 0

    class FixedSTT:
        async def transcribe(self, pcm, rate):
            return "scroll down"

    class RejectDecider:
        async def decide(self, questions, *, text=""):
            nonlocal decider_calls
            decider_calls += 1
            return [Answer(name=q.name, kind=q.kind, probability=0.1) for q in questions]

    async def chunks():
        for _ in range(5):
            yield speech, rate
            await asyncio.sleep(0.03)
        yield silence, rate

    async def run() -> None:
        pipe = VoicePipeline(
            FixedSTT(),
            RejectDecider(),
            partial_every_s=0,
            addressed_active=False,
            instant_ready=lambda text: instant.match_early_partial(text) is not None,
            on_intent=intents.append,
            on_final=finals.append,
        )
        await pipe.run(chunks())
        assert intents == []
        assert finals == []
        assert decider_calls >= 1

    asyncio.run(asyncio.wait_for(run(), 2))


def test_safety_gate_fast_allow_reversible_and_gates_risky() -> None:
    gate = SafetyGate(decider=None, fast_path=True, mode="smart")
    assert gate.fast_allow(Command("scroll", {"dy": -3}, "scroll down", 0)) is not None
    assert gate.fast_allow(Command("move", {"x": 100, "y": 200}, "move 100 200", 0)) is not None
    pagedown_cmd = parse_line("press pagedown")
    assert pagedown_cmd is not None
    assert gate.fast_allow(pagedown_cmd) is not None

    # Still gated: open local/URLs, pixel click/type, Enter/Delete/destructive keys, held keys
    assert gate.fast_allow(Command("open", {"app": "Notepad"}, "open Notepad", 0)) is None
    assert gate.fast_allow(Command("click", {"x": 100, "y": 200}, "click 100 200", 0)) is None
    assert gate.fast_allow(Command("type", {"text": "hello world"}, 'type "hello world"', 0)) is None
    assert gate.fast_allow(Command("open", {"app": "https://example.com"}, "open https://example.com", 0)) is None
    assert gate.fast_allow(Command("press", {"key": "enter"}, "press enter", 0)) is None
    assert gate.fast_allow(Command("hotkey", {"keys": ["ctrl", "w"]}, "hotkey ctrl+w", 0)) is None
    assert gate.fast_allow(Command("scroll", {"dy": -3}, "scroll down", 0), held=["shift"]) is None


def test_fast_model_config_validation(tmp_path):
    from voxclick.config import ConfigError, load_config

    assert Config().fast_model == ""
    cfg = load_config(overrides={"fast_model": "gemini:gemini-2.5-flash-lite"})
    assert cfg.fast_model == "gemini:gemini-2.5-flash-lite"
    cfg = load_config(overrides={"fast_model": "gemini-2.5-flash-lite"})
    assert cfg.fast_model == "gemini-2.5-flash-lite"
    with pytest.raises(ConfigError, match="unknown fast_model"):
        load_config(overrides={"fast_model": "nosuchvendor:model"})
    with pytest.raises(ConfigError, match="needs a model"):
        load_config(overrides={"fast_model": "gemini:"})


def test_fast_model_resolution_and_single_action_safety():
    from voxclick.server.session import Session

    s = object.__new__(Session)
    assert s._resolve_fast_provider("") == ""
    assert s._resolve_fast_provider("openai:gpt-4.1-mini") == "openai:gpt-4.1-mini"
    # Bare model name inherits the primary provider's vendor.
    s.cfg = Config(provider="gemini:gemini-2.5-pro")
    assert s._resolve_fast_provider("gemini-2.5-flash-lite") == "gemini:gemini-2.5-flash-lite"
    s.cfg = Config(provider="anthropic:claude-sonnet-4-5")
    assert s._resolve_fast_provider("claude-haiku-4-5") == "anthropic:claude-haiku-4-5"
    assert s._is_simple_single_action("scroll down")
    assert not s._is_simple_single_action("delete all emails")
    assert not s._is_simple_single_action("send the file and then close it")
    assert not s._is_simple_single_action("explain quantum entanglement in detail")


def test_bench_budget_gate_detects_regression():
    import json
    import sys
    from pathlib import Path

    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
    import bench_speed

    budgets = json.loads(bench_speed.BUDGETS_FILE.read_text(encoding="utf-8"))
    run = {
        "endpoint_ms": 520.0, "feedback_ms": 850.0, "pointer_ms": 2200.0,
        "action_ms": 2300.0, "answer_ms": None, "done_ms": 3100.0,
        "planner_turns": 1, "model_frames": 4, "ok": True,
    }
    assert bench_speed.check_budgets({"search": [run]}, budgets) == []
    slow = dict(run, action_ms=9000.0)
    assert any("action" in f for f in bench_speed.check_budgets({"search": [slow]}, budgets))
    assert any("success" in f for f in bench_speed.check_budgets({"search": [dict(run, ok=False)]}, budgets))
    assert any("planner calls" in f for f in bench_speed.check_budgets({"search": [dict(run, planner_turns=4)]}, budgets))
