"""Tests for Lite mode (small local models capability profile)."""

from __future__ import annotations

import asyncio

from brain_host import as_brain_host
from voxclick.act.events import HeldState
from voxclick.act.executor import ExecResult
from voxclick.brain.loop import Brain, BrainConfig
from voxclick.capture.ring import FrameRing
from voxclick.clock import SessionClock
from voxclick.config import load_config
from voxclick.providers.base import Message
from voxclick.safety.gate import SafetyGate
from voxclick.safety.killswitch import KillSwitch
from voxclick.server.session import Session
from voxclick.tools import ToolBelt, ToolSettings
from voxclick.types import Frame


class _RecordingExecutor:
    def __init__(self) -> None:
        self.held = HeldState()
        self.executed: list[str] = []

    async def execute(self, cmd, frame) -> ExecResult:
        self.executed.append(cmd.verb)
        return ExecResult(command=cmd)

    def release_all(self):
        return []


class _ScriptedProvider:
    name = "fake:lite"

    def __init__(self, lines: list[str]) -> None:
        self._lines = lines
        self.seen_images: list[int] = []
        self.seen_prompts: list[str] = []

    async def stream(self, messages: list[Message], images=(), max_tokens=600):
        self.seen_images.append(len(images or ()))
        if messages:
            self.seen_prompts.append(messages[0].content)
        for line in self._lines:
            yield line + "\n"


def test_lite_mode_config_roundtrip(tmp_path, monkeypatch):
    cfg_path = tmp_path / "config.toml"
    cfg_path.write_text("lite_mode = true\n", encoding="utf-8")
    cfg = load_config(path=cfg_path)
    assert cfg.lite_mode is True

    cfg_path.write_text("lite_mode = false\n", encoding="utf-8")
    cfg = load_config(path=cfg_path)
    assert cfg.lite_mode is False

    monkeypatch.setenv("VOXCLICK_LITE_MODE", "1")
    cfg = load_config(path=cfg_path)
    assert cfg.lite_mode is True


def test_lite_mode_brain_refuses_screen_and_app_commands_and_sends_no_frames(tmp_path, monkeypatch):
    as_brain_host(monkeypatch, "windows")

    async def run():
        clock = SessionClock()
        ring = FrameRing()
        ring.push(Frame(jpeg=b"fakejpeg", width=800, height=600, t=0.0, seq=1))
        executor = _RecordingExecutor()
        provider = _ScriptedProvider(
            [
                "click 100 100",
                'type "secret"',
                "press ctrl+c",
                'open "Notepad"',
                "circle 100 100 20",
                "inspect 0 0 100 100",
                'say "Lite mode response"',
                'done "Answered in lite mode"',
            ]
        )
        gate = SafetyGate(platform="windows")
        brain = Brain(
            provider=provider,
            decider=None,
            ring=ring,
            gate=gate,
            executor=executor,
            killswitch=KillSwitch(),
            clock=clock,
            config=BrainConfig(
                max_turns=1,
                dry_run=False,
                verify_done=False,
                lite_mode=True,
                platform="windows",
            ),
        )
        res = await brain.run("click the button and say hi")
        assert res.status == "done"
        # No screen/app/draw/inspect command ever reached the executor
        assert all(v in ("say", "done", "note", "task", "remind", "wait", "plan") for v in executor.executed)
        assert "click" not in executor.executed
        assert "type" not in executor.executed
        assert "press" not in executor.executed
        assert "open" not in executor.executed
        assert "circle" not in executor.executed
        assert "inspect" not in executor.executed
        # No images were sent to the model
        assert provider.seen_images == [0]
        assert "Lite mode" in provider.seen_prompts[0]
        assert any("Lite mode response" in s for s in brain.said)

    asyncio.run(run())


def test_lite_mode_session_refuses_instant_app_commands_but_allows_memory_schedules_web(tmp_path):
    import json

    async def run():
        cfg = load_config(overrides={"data_dir": str(tmp_path), "lite_mode": True})
        sent_events: list[tuple[str, dict]] = []

        class _FakeWs:
            async def send(self, raw: str):
                msg = json.loads(raw)
                sent_events.append((msg["type"], msg.get("data", {})))

        session = Session(cfg, _FakeWs())
        await session.create({"modes": ["dry-run", "drive"], "mode": "drive", "drive_consent": True, "displays": [{"id": 0}]})
        assert session.lite_mode is True

        # 1. Instant app control command ("scroll down") must be refused, never executed
        await session.start("scroll down", user=True)
        if session.job:
            await session.job
        assert any(
            kind == "say" and "Lite mode is on" in payload.get("text", "")
            for kind, payload in sent_events
        )

        # 2. Memory keeps working
        sent_events.clear()
        await session.start("remember that my favorite color is blue", user=True)
        if session.job:
            await session.job
        assert any(
            kind == "say" and "blue" in payload.get("text", "").lower()
            for kind, payload in sent_events
        )

        # 3. Schedules / reminders keep working
        sent_events.clear()
        await session.start("remind me to stretch in 10 minutes", user=True)
        if session.job:
            await session.job
        assert len(session.schedules.list()) >= 1

        # 4. Web tools keep working (mocked execute_request)
        sent_events.clear()

        async def fake_execute(req, strict=False):
            return "<untrusted-data source=\"web\">\nMock search result\n</untrusted-data>"

        session.toolbelt = ToolBelt(ToolSettings())
        session.toolbelt.execute_request = fake_execute  # type: ignore[method-assign]
        await session.start("search the web for python 3.14", user=True)
        if session.job:
            await session.job
        assert any(
            kind == "say" and "Mock search result" in payload.get("text", "")
            for kind, payload in sent_events
        )

    asyncio.run(run())
