"""Tests for ActivityStore, ApprovalStore, scoped approvals, and routine notifications."""

from __future__ import annotations

import asyncio
import json

from voxclick import cli
from voxclick.activity import ActivityStore
from voxclick.approvals import ApprovalStore
from voxclick.config import Config, load_config
from voxclick.server.session import Session


def test_activity_store_redacts_secrets_and_tolerates_corrupt_lines(tmp_path, monkeypatch):
    monkeypatch.setenv("OPENAI_API_KEY", "sk-super-secret-value-12345")
    store = ActivityStore(tmp_path, max_records=5)
    store.append("task", "started", "run task with sk-super-secret-value-12345")
    store.append("mcp", "error", "call mcp.demo.send", error="Bearer my-secret-bearer-token-999")
    # Inject a corrupt line
    with store.path.open("a", encoding="utf-8") as fh:
        fh.write("{corrupt-json\n")
    store.append("routine", "failed", "Morning sync", error="timed out", routine_id=1)

    rows = store.list()
    assert len(rows) == 3
    assert rows[0]["kind"] == "routine" and rows[0]["status"] == "failed"
    assert all("sk-super-secret-value-12345" not in json.dumps(r) for r in rows)
    assert all("my-secret-bearer-token-999" not in json.dumps(r) for r in rows)
    assert "[redacted]" in rows[1]["error"]

    failed_only = store.list(failed=True)
    assert len(failed_only) == 2

    store.clear()
    assert store.list() == []


def test_approval_store_exact_scopes_and_persistence(tmp_path):
    store = ApprovalStore(tmp_path)
    # Wildcards must be rejected
    try:
        store.grant("mcp_tool", "mcp_tool:*", "all")
        raise AssertionError("wildcard should be rejected")
    except ValueError:
        pass

    entry = store.grant("mcp_tool", "mcp_tool:mcp.demo.send", "mcp.demo.send")
    assert store.has_active("mcp_tool:mcp.demo.send") is not None
    assert store.has_active("mcp_tool:mcp.demo.other") is None

    # Restart persistence
    reloaded = ApprovalStore(tmp_path)
    assert reloaded.has_active("mcp_tool:mcp.demo.send") is not None
    assert reloaded.revoke(entry["id"]) is True
    assert reloaded.has_active("mcp_tool:mcp.demo.send") is None


def test_session_scoped_approval_always_allow_every_mode_and_routine_failure(tmp_path):
    async def run():
        cfg = load_config(overrides={"data_dir": str(tmp_path)})
        events: list[tuple[str, dict]] = []

        class _FakeWs:
            async def send(self, raw: str):
                msg = json.loads(raw)
                events.append((msg["type"], msg.get("data", {})))
                if msg["type"] == "confirm.request":
                    cid = msg["data"]["confirm_id"]
                    await session.receive(
                        json.dumps(
                            {
                                "type": "confirm.reply",
                                "data": {"confirm_id": cid, "approved": True, "always_allow": True},
                            }
                        )
                    )

        session = Session(cfg, _FakeWs())
        await session.create({"modes": ["dry-run"], "mode": "dry-run", "displays": [{"id": 0}]})

        # 1. First call prompts and grants always_allow
        ok1 = await session.request_tool_approval(
            "run mcp.demo.send", scope_key="mcp_tool:mcp.demo.send", scope_label="mcp.demo.send"
        )
        assert ok1 is True
        assert sum(1 for k, _ in events if k == "confirm.request") == 1
        assert session.approvals.has_active("mcp_tool:mcp.demo.send") is not None

        # 2. Second identical call in smart mode skips prompt and logs activity
        events.clear()
        ok2 = await session.request_tool_approval(
            "run mcp.demo.send", scope_key="mcp_tool:mcp.demo.send", scope_label="mcp.demo.send"
        )
        assert ok2 is True
        assert sum(1 for k, _ in events if k == "confirm.request") == 0

        # 3. approval_mode="every" STILL prompts even with active scope
        session.approval_mode = "every"
        events.clear()
        ok3 = await session.request_tool_approval(
            "run mcp.demo.send", scope_key="mcp_tool:mcp.demo.send", scope_label="mcp.demo.send"
        )
        assert ok3 is True
        assert sum(1 for k, _ in events if k == "confirm.request") == 1

        # 4. Revoke re-prompts even in smart mode
        session.approval_mode = "smart"
        assert session.approvals.revoke("mcp_tool:mcp.demo.send") is True
        events.clear()
        ok4 = await session.request_tool_approval(
            "run mcp.demo.send", scope_key="mcp_tool:mcp.demo.send", scope_label="mcp.demo.send"
        )
        assert ok4 is True
        assert sum(1 for k, _ in events if k == "confirm.request") == 1

        # 5. Routine failure sets last_status="failed" + last_error and logs activity
        r = session.schedules.add_phrase("Failing job", "daily at 09:00", kind="task", instruction="scroll down")
        async def boom(_text, user=False):
            raise RuntimeError("boom error")
        session.start = boom  # type: ignore[method-assign]
        await session._run_scheduled_task(r)
        updated = session.schedules.get(r.id)
        assert updated is not None
        assert updated.last_status == "failed"
        assert "boom error" in updated.last_error
        act_rows = session.activity.list(kind="routine")
        assert act_rows and act_rows[0]["status"] == "failed"

    asyncio.run(run())


def test_activity_and_approvals_cli_json(tmp_path, monkeypatch, capsys):
    monkeypatch.setenv("VOXCLICK_DATA_DIR", str(tmp_path))
    ActivityStore(tmp_path).append("task", "done", "Opened notes")
    ApprovalStore(tmp_path).grant("mcp_tool", "mcp_tool:mcp.demo.read", "mcp.demo.read")

    assert cli.main(["activity", "list", "--json"]) == 0
    assert len(json.loads(capsys.readouterr().out)) == 1
    assert cli.main(["activity", "clear", "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["cleared"] is True

    assert cli.main(["approvals", "list", "--json"]) == 0
    rows = json.loads(capsys.readouterr().out)
    assert len(rows) == 1
    assert cli.main(["approvals", "revoke", rows[0]["id"], "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["revoked"] == rows[0]["id"]


def test_mcp_dry_run_skips_execution_and_no_double_activity_log(tmp_path):
    cfg = Config(data_dir=str(tmp_path), dry_run=True)
    session = Session(cfg)
    called = []

    class FakeMcp:
        async def call_tool(self, name, args, approve=None):
            called.append((name, args))
            return "ok"

    session.mcp_manager = FakeMcp()  # type: ignore[assignment]
    res = asyncio.run(session.call_mcp_tool("mcp.demo.write", {"x": 1}))
    assert res.startswith("[dry-run] skipped MCP tool")
    assert called == []

    # Non-dry-run with turn_log=None should log only one "mcp" activity entry, not a duplicate "task" entry.
    session.cfg.dry_run = False
    session.turn_log = None
    res2 = asyncio.run(session.call_mcp_tool("mcp.demo.read", {}))
    assert res2 == "ok"
    rows = session.activity.list()
    assert len(rows) == 1
    assert rows[0]["kind"] == "mcp"
