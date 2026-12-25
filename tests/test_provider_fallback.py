"""Tests for provider fallback chain and offline Lite-mode degrade."""

from __future__ import annotations

import asyncio

import pytest

from brain_host import as_brain_host
from voxclick.act.events import HeldState
from voxclick.act.executor import ExecResult
from voxclick.brain.loop import Brain, BrainConfig
from voxclick.capture.ring import FrameRing
from voxclick.clock import SessionClock
from voxclick.config import ConfigError, load_config
from voxclick.providers.base import Message, ProviderError, StreamTiming
from voxclick.safety.gate import SafetyGate
from voxclick.safety.killswitch import KillSwitch
from voxclick.server.session import Session
from voxclick.types import Frame


class _Exec:
    def __init__(self) -> None:
        self.held = HeldState()
        self.executed: list[str] = []

    async def execute(self, cmd, frame) -> ExecResult:
        self.executed.append(cmd.verb)
        return ExecResult(command=cmd)

    def release_all(self):
        return []


class _FailingProvider:
    def __init__(self, name: str, exc: Exception, *, emit_first: list[str] | None = None) -> None:
        self.name = name
        self.model = name.split(":", 1)[-1]
        self._exc = exc
        self._emit_first = emit_first or []
        self.timing = StreamTiming()
        self.calls = 0

    async def stream(self, messages: list[Message], images=(), max_tokens=600):
        self.calls += 1
        for line in self._emit_first:
            yield line + "\n"
        raise self._exc


class _OkProvider:
    def __init__(self, name: str, lines: list[str], *, in_tok: int = 10, out_tok: int = 5) -> None:
        self.name = name
        self.model = name.split(":", 1)[-1]
        self._lines = lines
        self.timing = StreamTiming()
        self._in_tok = in_tok
        self._out_tok = out_tok
        self.seen_images: list[int] = []
        self.seen_prompts: list[str] = []

    async def stream(self, messages: list[Message], images=(), max_tokens=600):
        self.seen_images.append(len(images or ()))
        if messages:
            self.seen_prompts.append(messages[0].content)
        self.timing.input_tokens = self._in_tok
        self.timing.output_tokens = self._out_tok
        for line in self._lines:
            yield line + "\n"


def test_fallback_config_roundtrip_validation_and_cwd_untrusted(tmp_path, monkeypatch):
    cfg_file = tmp_path / "config.toml"
    cfg_file.write_text(
        'provider = "openai:gpt-4.1-mini"\n'
        'fallback_providers = ["anthropic:claude-sonnet-4-5", "openai:gpt-4.1-mini", "anthropic:claude-sonnet-4-5"]\n'
        'offline_provider = "ollama:qwen3:8b"\n',
        encoding="utf-8",
    )
    cfg = load_config(path=cfg_file)
    assert cfg.fallback_providers == ["anthropic:claude-sonnet-4-5"]
    assert cfg.offline_provider == "ollama:qwen3:8b"

    monkeypatch.setenv("VOXCLICK_FALLBACK_PROVIDERS", "gemini:gemini-2.5-flash,ollama:qwen3:8b")
    monkeypatch.setenv("VOXCLICK_OFFLINE_PROVIDER", "lmstudio:qwen")
    cfg_env = load_config(path=cfg_file)
    assert cfg_env.fallback_providers == ["gemini:gemini-2.5-flash", "ollama:qwen3:8b"]
    assert cfg_env.offline_provider == "lmstudio:qwen"

    # Cloud/fake offline_provider must be rejected
    monkeypatch.delenv("VOXCLICK_OFFLINE_PROVIDER", raising=False)
    bad = tmp_path / "bad.toml"
    bad.write_text('offline_provider = "openai:gpt-4.1-mini"\n', encoding="utf-8")
    with pytest.raises(ConfigError):
        load_config(path=bad)
    bad2 = tmp_path / "bad2.toml"
    bad2.write_text('offline_provider = "fake:demo"\n', encoding="utf-8")
    with pytest.raises(ConfigError):
        load_config(path=bad2)

    # CWD ./voxclick.toml cannot set fallback_providers or offline_provider
    monkeypatch.delenv("VOXCLICK_FALLBACK_PROVIDERS", raising=False)
    monkeypatch.delenv("VOXCLICK_OFFLINE_PROVIDER", raising=False)
    monkeypatch.chdir(tmp_path)
    (tmp_path / "voxclick.toml").write_text(
        'fallback_providers = ["anthropic:claude-sonnet-4-5"]\noffline_provider = "ollama:qwen3:8b"\n',
        encoding="utf-8",
    )
    cwd_cfg = load_config()
    assert cwd_cfg.fallback_providers == []
    assert cwd_cfg.offline_provider == ""


def test_transient_error_falls_back_and_attributes_usage(monkeypatch):
    as_brain_host(monkeypatch, "windows")

    async def run():
        ring = FrameRing()
        ring.push(Frame(jpeg=b"img", width=800, height=600, t=0.0, seq=1))
        primary = _FailingProvider("openai:gpt-4.1-mini", ProviderError("HTTP 429 rate limit exceeded"))
        secondary = _OkProvider("anthropic:claude-sonnet-4-5", ['say "from fallback"', 'done "ok"'], in_tok=42, out_tok=11)
        notices: list[tuple] = []
        usages: list[tuple] = []

        brain = Brain(
            provider=primary,
            decider=None,
            ring=ring,
            gate=SafetyGate(platform="windows"),
            executor=_Exec(),
            killswitch=KillSwitch(),
            clock=SessionClock(),
            config=BrainConfig(
                max_turns=1,
                dry_run=False,
                verify_done=False,
                platform="windows",
                fallback_providers=[secondary],
                on_fallback=lambda f, t, d, off: notices.append((f, t, off)),
                on_usage=lambda p, m, i, o: usages.append((p, m, i, o)),
            ),
        )
        res = await brain.run("say hi")
        assert res.status == "done", res.error
        assert notices == [("openai:gpt-4.1-mini", "anthropic:claude-sonnet-4-5", False)]
        assert usages == [("anthropic:claude-sonnet-4-5", "claude-sonnet-4-5", 42, 11)]

    asyncio.run(run())


def test_transient_failure_cools_down_provider_for_following_turns(monkeypatch):
    as_brain_host(monkeypatch, "windows")

    async def run():
        ring = FrameRing()
        ring.push(Frame(jpeg=b"img", width=800, height=600, t=0.0, seq=1))
        primary = _FailingProvider("openai:gpt-4.1-mini", ProviderError("HTTP 429 rate limit exceeded"))
        secondary = _OkProvider("anthropic:claude-sonnet-4-5", ['say "from fallback"', 'done "ok"'])

        def make_brain() -> Brain:
            return Brain(
                provider=primary,
                decider=None,
                ring=ring,
                gate=SafetyGate(platform="windows"),
                executor=_Exec(),
                killswitch=KillSwitch(),
                clock=SessionClock(),
                config=BrainConfig(
                    max_turns=1,
                    dry_run=False,
                    verify_done=False,
                    platform="windows",
                    fallback_providers=[secondary],
                ),
            )

        first = make_brain()
        res = await first.run("say hi")
        assert res.status == "done", res.error
        assert primary.calls == 1
        assert len(secondary.seen_prompts) == 1
        key = Brain._provider_key(primary)
        assert first._provider_cooldown[key] > first.clock.now()

        # Next turn skips the cooling primary and goes straight to fallback.
        second = make_brain()
        second._provider_cooldown[key] = second.clock.now() + 30.0
        res2 = await second.run("say again")
        assert res2.status == "done", res2.error
        assert primary.calls == 1
        assert len(secondary.seen_prompts) == 2

        # Once the cooldown expires the primary is tried again.
        primary._exc = ProviderError("HTTP 503 service unavailable")
        third = make_brain()
        third._provider_cooldown[key] = third.clock.now() - 1.0
        res3 = await third.run("say once more")
        assert res3.status == "done", res3.error
        assert primary.calls == 2
        assert len(secondary.seen_prompts) == 3

    asyncio.run(run())


def test_auth_error_does_not_fallback_and_executed_action_does_not_replay(monkeypatch):
    as_brain_host(monkeypatch, "windows")

    async def run():
        ring = FrameRing()
        ring.push(Frame(jpeg=b"img", width=800, height=600, t=0.0, seq=1))

        # 1. Auth error must NOT fall back
        p_auth = _FailingProvider("openai:gpt-4.1-mini", ProviderError("HTTP 401 unauthorized invalid api key"))
        fb = _OkProvider("anthropic:claude-sonnet-4-5", ['done "should not run"'])
        b1 = Brain(
            provider=p_auth,
            decider=None,
            ring=ring,
            gate=SafetyGate(platform="windows"),
            executor=_Exec(),
            killswitch=KillSwitch(),
            clock=SessionClock(),
            config=BrainConfig(max_turns=1, dry_run=True, verify_done=False, platform="windows", fallback_providers=[fb]),
        )
        res1 = await b1.run("hi")
        assert res1.status == "error"
        assert fb.seen_prompts == []

        # 2. Transient error AFTER a command was already dispatched must NOT replay on fallback
        ex = _Exec()
        p_mid = _FailingProvider("openai:gpt-4.1-mini", ProviderError("HTTP 503 service unavailable"), emit_first=['say "step 1"'])
        fb2 = _OkProvider("anthropic:claude-sonnet-4-5", ['say "replayed"', 'done "ok"'])
        b2 = Brain(
            provider=p_mid,
            decider=None,
            ring=ring,
            gate=SafetyGate(platform="windows"),
            executor=ex,
            killswitch=KillSwitch(),
            clock=SessionClock(),
            config=BrainConfig(max_turns=1, dry_run=False, verify_done=False, platform="windows", fallback_providers=[fb2]),
        )
        res2 = await b2.run("hi")
        assert res2.status == "error"
        assert fb2.seen_prompts == []

    asyncio.run(run())


def test_offline_degrade_enforces_lite_mode_for_that_turn_only(monkeypatch):
    as_brain_host(monkeypatch, "windows")

    async def run():
        ring = FrameRing()
        ring.push(Frame(jpeg=b"img", width=800, height=600, t=0.0, seq=1))
        p_cloud = _FailingProvider("openai:gpt-4.1-mini", TimeoutError("timed out"))
        p_off = _OkProvider("ollama:qwen3:8b", ["click 100 100", 'say "offline answer"', 'done "ok"'])
        ex = _Exec()
        notices: list[tuple] = []

        cfg = BrainConfig(
            max_turns=1,
            dry_run=False,
            verify_done=False,
            platform="windows",
            lite_mode=False,
            offline_provider=p_off,
            on_fallback=lambda f, t, d, off: notices.append((f, t, off)),
        )
        brain = Brain(
            provider=p_cloud,
            decider=None,
            ring=ring,
            gate=SafetyGate(platform="windows"),
            executor=ex,
            killswitch=KillSwitch(),
            clock=SessionClock(),
            config=cfg,
        )
        res = await brain.run("click button")
        assert res.status == "done", res.error
        assert p_off.seen_images == [0]
        assert "Lite mode" in p_off.seen_prompts[0]
        assert "click" not in ex.executed
        assert notices == [("openai:gpt-4.1-mini", "ollama:qwen3:8b", True)]
        # Next turn still retries primary (lite_mode was not persisted)
        assert cfg.lite_mode is False
        assert brain._turn_lite is False

        # All fail with no offline -> honest error
        p_cloud2 = _FailingProvider("openai:gpt-4.1-mini", ConnectionError("offline"))
        p_fb2 = _FailingProvider("anthropic:claude-sonnet-4-5", ProviderError("503 service unavailable"))
        b_fail = Brain(
            provider=p_cloud2,
            decider=None,
            ring=ring,
            gate=SafetyGate(platform="windows"),
            executor=_Exec(),
            killswitch=KillSwitch(),
            clock=SessionClock(),
            config=BrainConfig(max_turns=1, dry_run=True, verify_done=False, platform="windows", fallback_providers=[p_fb2]),
        )
        res_fail = await b_fail.run("hi")
        assert res_fail.status == "error"
        assert "All providers failed" in res_fail.error

    asyncio.run(run())


def test_session_create_cannot_disable_config_lite_mode(tmp_path):
    async def run():
        cfg = load_config(overrides={"data_dir": str(tmp_path), "lite_mode": True})

        class _Ws:
            async def send(self, _raw: str):
                pass

        session = Session(cfg, _Ws())
        await session.create({"modes": ["dry-run"], "mode": "dry-run", "displays": [{"id": 0}], "lite_mode": False})
        assert session.lite_mode is True

    asyncio.run(run())
