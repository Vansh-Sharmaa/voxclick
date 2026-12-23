"""Tests for local token usage/cost tracking and Claude subscription sign-in."""

from __future__ import annotations

import asyncio
import json
import sys
from pathlib import Path

from voxclick import cli, pricing
from voxclick.config import Config
from voxclick.providers import get_provider
from voxclick.providers.base import Message
from voxclick.providers.claude_plan import ClaudePlanProvider, detect_claude
from voxclick.usage import UsageStore, estimate_cost, format_cost


def test_unknown_model_price_displays_unknown_never_zero(tmp_path):
    assert estimate_cost("completely-unknown-model-xyz", 1000, 500) is None
    assert format_cost(None) == "unknown"

    store = UsageStore(tmp_path)
    rec = store.record(
        provider="ollama:qwen3:8b",
        model="qwen3:8b",
        input_tokens=1200,
        output_tokens=300,
        session="s1",
    )
    assert rec is not None
    assert rec.cost_usd is None
    summary = store.summary(session="s1")
    assert summary["total"]["cost_usd"] is None
    assert summary["total"]["cost_display"] == "unknown"
    assert summary["session"]["total_tokens"] == 1500
    assert summary["by_provider"]["ollama"]["cost_display"] == "unknown"


def test_known_model_price_uses_pricing_json(tmp_path):
    known_models = list(pricing.prices().keys())
    assert known_models, "pricing.json should have at least one priced model"
    model = known_models[0]

    store = UsageStore(tmp_path)
    rec = store.record(
        provider=f"openai:{model}",
        model=model,
        input_tokens=1000,
        output_tokens=500,
        session="s2",
    )
    assert rec is not None
    assert rec.cost_usd is not None and rec.cost_usd >= 0
    summary = store.summary(session="s2")
    assert summary["total"]["cost_usd"] == round(rec.cost_usd, 6)
    assert summary["total"]["cost_display"] != "unknown"


def test_usage_cli_json_and_clear(tmp_path, monkeypatch, capsys):
    store = UsageStore(tmp_path)
    store.record(provider="anthropic:claude-haiku-5-5", model="claude-haiku-5-5", input_tokens=100, output_tokens=50, session="s1")
    monkeypatch.setenv("VOXCLICK_DATA_DIR", str(tmp_path))

    rc = cli.main(["usage", "--json"])
    assert rc == 0
    out = json.loads(capsys.readouterr().out)
    assert out["total"]["turns"] == 1
    assert out["total"]["input_tokens"] == 100
    assert out["total"]["output_tokens"] == 50

    rc = cli.main(["usage", "--clear", "--json"])
    assert rc == 0
    assert json.loads(capsys.readouterr().out)["cleared"] is True
    assert store.records() == []


def _write_claude_stub(tmp_path: Path, *, logged_in: bool, reply_text: str = 'say "hello from claude"\ndone "ok"\n') -> Path:
    script = tmp_path / "claude_stub.py"
    script.write_text(
        f"""import sys
args = sys.argv[1:]
if args[:2] == ["auth", "status"]:
    if {logged_in!r}:
        print("Logged in to Claude")
        sys.exit(0)
    else:
        print("Not logged in")
        sys.exit(1)
prompt = sys.stdin.read()
sys.stdout.write({reply_text!r})
""",
        encoding="utf-8",
    )
    if sys.platform == "win32":
        wrapper = tmp_path / "claude.cmd"
        wrapper.write_text(f'@echo off\r\n"{sys.executable}" "{script}" %*\r\n', encoding="utf-8")
    else:
        wrapper = tmp_path / "claude"
        wrapper.write_text(f'#!/bin/sh\nexec "{sys.executable}" "{script}" "$@"\n', encoding="utf-8")
        wrapper.chmod(0o755)
    return wrapper


def test_claude_plan_unavailable_when_missing(tmp_path, monkeypatch):
    monkeypatch.setenv("PATH", str(tmp_path))
    monkeypatch.setenv("VOXCLICK_CLAUDE_BIN", "")
    monkeypatch.setattr("voxclick.providers.claude_plan._WINDOWS_DIRS", ())
    monkeypatch.setattr("voxclick.providers.claude_plan._USUAL_DIRS", ())
    status = detect_claude(Config())
    assert status["installed"] is False
    assert status["signed_in"] is False
    assert status["state"] == "unavailable"


def test_claude_plan_connected_and_signed_out_with_stub(tmp_path, monkeypatch):
    stub = _write_claude_stub(tmp_path, logged_in=True)
    cfg = Config(claude_bin=str(stub))
    status = detect_claude(cfg)
    assert status["installed"] is True
    assert status["signed_in"] is True
    assert status["state"] == "connected"

    provider = get_provider("claude-plan:sonnet", cfg)
    assert isinstance(provider, ClaudePlanProvider)

    async def run():
        chunks = []
        async for chunk in provider.stream([Message("system", "sys"), Message("user", "hi")]):
            chunks.append(chunk)
        return "".join(chunks)

    text = asyncio.run(run())
    assert 'say "hello from claude"' in text

    stub_out = _write_claude_stub(tmp_path, logged_in=False)
    monkeypatch.setattr("voxclick.providers.claude_plan._has_local_claude_credentials", lambda: False)
    status_out = detect_claude(Config(claude_bin=str(stub_out)))
    assert status_out["installed"] is True
    assert status_out["signed_in"] is False
    assert status_out["state"] == "signed_out"
