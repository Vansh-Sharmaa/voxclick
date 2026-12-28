from __future__ import annotations

import asyncio

import pytest

from voxclick import blackout
from voxclick.config import Config
from voxclick.privacy_center import collect_report
from voxclick.tools.pipeline import ToolPipeline
from voxclick.tools.registry import ToolContext, ToolRegistry, ToolSpec


def test_blackout_persistence_and_env_override(tmp_path, monkeypatch):
    monkeypatch.delenv("VOXCLICK_BLACKOUT", raising=False)
    cfg = Config(data_dir=str(tmp_path), provider="openai:gpt-4o", decider="openai", stt="openai:whisper-1")
    assert blackout.is_blackout(cfg) is False

    status = blackout.set_blackout(True, cfg=cfg)
    assert status["enabled"] is True
    assert blackout.is_blackout(cfg) is True
    assert blackout.effective_provider(cfg) == "local"
    assert blackout.effective_decider(cfg) == "local"
    assert blackout.effective_stt(cfg) == "whisper-local"

    monkeypatch.setenv("VOXCLICK_BLACKOUT", "0")
    assert blackout.is_blackout(cfg) is False


def test_blackout_blocks_network_tools_in_pipeline(tmp_path, monkeypatch):
    monkeypatch.setenv("VOXCLICK_BLACKOUT", "1")
    reg = ToolRegistry()

    async def dummy(_args: dict, _ctx: ToolContext) -> str:
        return "ok"

    reg.register(
        ToolSpec(
            name="web_search",
            description="search",
            parameters={"type": "object", "properties": {}},
            handler=dummy,
        )
    )
    reg.register(
        ToolSpec(
            name="docs_ask",
            description="local rag",
            parameters={"type": "object", "properties": {}},
            handler=dummy,
        )
    )
    pipe = ToolPipeline(reg, confirmations=False)

    with pytest.raises(PermissionError, match="Blackout"):
        asyncio.run(pipe.execute("web_search", {}))

    res = asyncio.run(pipe.execute("docs_ask", {}))
    assert res.ok is True
    assert res.output == "ok"


def test_privacy_center_includes_blackout(tmp_path, monkeypatch):
    monkeypatch.delenv("VOXCLICK_BLACKOUT", raising=False)
    cfg = Config(data_dir=str(tmp_path))
    blackout.set_blackout(True, cfg=cfg)
    report = collect_report(cfg)
    assert report["blackout"]["enabled"] is True
    assert report["destinations"]["blackout"] is True
