"""Tests for Memory & Privacy Center (`privacy_center.collect_report`), CLI, and PRIVACY.md."""

from __future__ import annotations

import json
from pathlib import Path

from voxclick.activity import ActivityStore
from voxclick.app_notes import AppNotes
from voxclick.approvals import ApprovalStore
from voxclick.cli import main as cli_main
from voxclick.config import Config
from voxclick.mcp.client import MCPConnectionManager
from voxclick.memory import MemoryStore
from voxclick.privacy_center import LOCAL_DATA_FILES, collect_report
from voxclick.schedules import ScheduleStore
from voxclick.shortcuts import ShortcutStore
from voxclick.skills import SkillStore
from voxclick.usage import UsageStore
from voxclick.workflows import WorkflowStore


def test_collect_report_aggregates_counts_and_hides_secrets(tmp_path: Path) -> None:
    data_dir = tmp_path / "data"
    data_dir.mkdir()

    mem = MemoryStore(data_dir / "memory.db")
    mem.remember("User prefers dark mode", source="user")
    mem.propose("User works in VS Code", source="task")

    AppNotes.in_data_dir(data_dir).add("notepad", "Use monospace font")

    sched = ScheduleStore(data_dir / "schedules.json")
    r1 = sched.add("Morning brief", 0.0, kind="task", instruction="Summarize inbox")
    sched.record_result(r1.id, "failed", status="failed", error="timeout")
    r2 = sched.add("Evening check", 9999999999.0, kind="task", instruction="Check calendar")
    sched.pause(r2.id)

    WorkflowStore(data_dir).save("open_mail", "open mail")
    ShortcutStore(data_dir).learn("Open notepad", ["open notepad"])
    SkillStore(data_dir).install(
        {
            "name": "daily_standup",
            "description": "Summarize git log",
            "steps": ["open notepad"],
            "source_url": "https://example.com/skill.md",
        },
        confirmed=True,
    )

    mcp = MCPConnectionManager(data_dir)
    mcp.add_stdio(
        name="github",
        command="npx",
        args=["-y", "@modelcontextprotocol/server-github"],
        env={"GITHUB_TOKEN": "ghp_super_secret_token_1234567890"},
    )

    UsageStore(data_dir).record(
        provider="anthropic",
        model="claude-sonnet-4-5",
        input_tokens=100,
        output_tokens=50,
    )
    ApprovalStore(data_dir).grant("mcp_tool", "mcp_tool:github.list_issues", "List issues")
    ActivityStore(data_dir).append("task", "done", "Opened notepad")

    cfg = Config(
        data_dir=str(data_dir),
        provider="anthropic:claude-sonnet-4-5",
        fallback_providers=["ollama:qwen3:8b"],
        offline_provider="ollama:qwen3:8b",
        lite_mode=False,
    )

    report = collect_report(cfg)

    assert report["memory"]["active_count"] == 1
    assert report["memory"]["proposals_count"] == 1
    assert report["memory"]["facts"][0]["text"] == "User prefers dark mode"
    assert report["app_notes"] == {"notepad": ["Use monospace font"]}
    assert report["routines"] == {"total": 2, "due": 1, "paused": 1, "failed": 1}
    assert report["skills"] == {"workflows": 1, "shortcuts": 1, "installed": 1}
    assert report["mcp_servers"] == [
        {"name": "github", "transport": "stdio", "enabled": True, "tool_count": 0}
    ]
    assert report["activity_count"] == 1
    assert report["approvals_count"] == 1
    assert report["destinations"]["provider"] == "anthropic:claude-sonnet-4-5"
    assert report["destinations"]["fallback_providers"] == ["ollama:qwen3:8b"]
    assert report["destinations"]["offline_provider"] == "ollama:qwen3:8b"

    serialized = json.dumps(report)
    assert "ghp_super_secret_token_1234567890" not in serialized
    assert "GITHUB_TOKEN" not in serialized

    reported_names = {p["name"] for p in report["local_paths"]}
    assert "data_dir" in reported_names
    for fname in LOCAL_DATA_FILES:
        assert fname in reported_names


def test_collect_report_handles_missing_and_corrupt_files(tmp_path: Path) -> None:
    data_dir = tmp_path / "corrupt_data"
    data_dir.mkdir()
    for fname in ("schedules.json", "app-notes.json", "connections.json", "approvals.json"):
        (data_dir / fname).write_text("{not valid json", encoding="utf-8")
    (data_dir / "usage.jsonl").write_text("bad json line\n", encoding="utf-8")
    (data_dir / "activity.jsonl").write_text("bad json line\n", encoding="utf-8")

    cfg = Config(data_dir=str(data_dir))
    report = collect_report(cfg)

    assert report["memory"]["active_count"] == 0
    assert report["routines"]["total"] == 0
    assert report["mcp_servers"] == []
    assert report["activity_count"] == 0
    assert report["approvals_count"] == 0


def test_cli_privacy_report_and_open_json(tmp_path: Path, monkeypatch, capsys) -> None:
    data_dir = tmp_path / "cli_data"
    data_dir.mkdir()
    monkeypatch.setenv("VOXCLICK_DATA_DIR", str(data_dir))

    rc = cli_main(["privacy", "report", "--json"])
    assert rc == 0
    payload = json.loads(capsys.readouterr().out)
    assert "destinations" in payload
    assert "local_paths" in payload

    rc = cli_main(["privacy", "open", "--json"])
    assert rc == 0
    opened = json.loads(capsys.readouterr().out)
    assert opened["data_dir"] == str(data_dir)


def test_privacy_md_lists_all_local_data_files() -> None:
    repo_root = Path(__file__).resolve().parent.parent
    privacy_md = (repo_root / "PRIVACY.md").read_text(encoding="utf-8")
    assert "workflows/" not in privacy_md
    for fname in (*LOCAL_DATA_FILES, "runs/"):
        assert fname in privacy_md, f"{fname} missing from PRIVACY.md"
