from __future__ import annotations

from voxclick.approvals import ApprovalStore
from voxclick.brain.harness import GoalStore
from voxclick.config import Config
from voxclick.live_context import LiveContextCache, build_live_context_block
from voxclick.memory import MemoryStore


def test_live_context_block_and_cache(tmp_path):
    cfg = Config(data_dir=str(tmp_path), runs_dir=str(tmp_path / "runs"))
    mem = MemoryStore(tmp_path / "memory.db")
    mem.add_commitment("Send weekly report")
    GoalStore(tmp_path).create("Organize downloads")
    ApprovalStore(tmp_path).grant("mcp_tool", "mcp_tool:echo", label="echo")

    block = build_live_context_block(
        cfg,
        state={"frontmost_app": "VS Code", "frontmost_window_title": "harness.py"},
        memory_store=mem,
    )
    assert "VS Code" in block
    assert "Send weekly report" in block
    assert "Organize downloads" in block
    assert "Active approvals: 1" in block

    cache = LiveContextCache(ttl_s=8.0)
    b1 = cache.get_block(cfg, state={"frontmost_app": "VS Code"}, memory_store=mem)
    b2 = cache.get_block(cfg, state={"frontmost_app": "VS Code"}, memory_store=mem)
    assert b1 == b2
    mem.close()
