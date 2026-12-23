"""Tests for Routines (scheduled agent jobs)."""

from __future__ import annotations

import asyncio
import json

from voxclick import cli
from voxclick.config import load_config
from voxclick.schedules import ScheduleStore
from voxclick.server.session import Session
from voxclick.tools import ToolBelt, ToolSettings


def test_routines_pause_resume_and_no_duplicate_after_restart(tmp_path):
    store = ScheduleStore(tmp_path / "schedules.json")
    base_t = 1_700_000_000.0
    item = store.add_phrase("Morning digest", "in 10 seconds", kind="task", instruction="remember that routine ran", now=base_t)
    assert item.kind == "task"
    assert item.paused is False

    # Pause prevents claim_due from firing
    paused = store.pause(item.id)
    assert paused is not None and paused.paused is True
    assert store.claim_due(now=base_t + 20) == []

    # Resume allows claim_due
    resumed = store.resume(item.id, now=base_t + 20)
    assert resumed is not None and resumed.paused is False
    claimed = store.claim_due(now=base_t + 20)
    assert len(claimed) == 1
    assert claimed[0][0].id == item.id

    # Reloading from disk after restart must NOT duplicate the claimed run
    restarted_store = ScheduleStore(tmp_path / "schedules.json")
    assert restarted_store.claim_due(now=base_t + 25) == []


def test_routines_due_execution_run_now_and_no_auto_approve(tmp_path):
    async def run():
        cfg = load_config(overrides={"data_dir": str(tmp_path)})
        events: list[tuple[str, dict]] = []

        class _FakeWs:
            async def send(self, raw: str):
                msg = json.loads(raw)
                events.append((msg["type"], msg.get("data", {})))

        session = Session(cfg, _FakeWs())
        await session.create({"modes": ["dry-run"], "mode": "dry-run", "displays": [{"id": 0}]})

        # 1. Due execution runs instruction as a normal agent turn and records result + run_id
        now = 1_700_000_000.0
        r1 = session.schedules.add_phrase("Remember routine", "in 1 second", kind="task", instruction="remember that tea is ready", now=now)
        claimed = await session._fire_due(now + 2.0)
        assert len(claimed) == 1
        # Wait for scheduled task
        for task in list(session.scheduled_tasks):
            await task
        updated = session.schedules.get(r1.id)
        assert updated is not None
        assert updated.last_run_at > 0
        assert updated.last_result == "done"
        assert updated.last_run_id.startswith("task:")

        # 2. Run now
        r2 = session.schedules.add_phrase("Run now routine", "daily at 23:59", kind="task", instruction="remember that coffee is ready", now=now)
        ok = await session.run_routine_now(r2.id)
        assert ok is True
        updated2 = session.schedules.get(r2.id)
        assert updated2 is not None
        assert updated2.last_result == "done"

        # 3. Sensitive action (send_email) inside a routine still requires confirmation (never auto-approves)
        events.clear()
        approval_prompts: list[str] = []

        async def deny_approval(what: str) -> bool:
            approval_prompts.append(what)
            return False

        session.toolbelt = ToolBelt(ToolSettings(email_address="me@example.com", email_password="pw"))
        session.memory_store.remember("contact: Alice <alice@example.com>", source="user", confidence=1.0)
        session.request_tool_approval = deny_approval  # type: ignore[method-assign]
        r3 = session.schedules.add_phrase(
            "Send email routine",
            "daily at 09:00",
            kind="task",
            instruction="send email to alice@example.com subject Hello body Hi Alice",
            now=now,
        )
        await session.run_routine_now(r3.id)
        # Either blocked by target allow-list or prompted for approval — never auto-approved or sent!
        assert any(
            kind == "say"
            and ("did not approve" in payload.get("text", "").lower() or "not sent" in payload.get("text", "").lower())
            for kind, payload in events
        )

    asyncio.run(run())


def test_routines_cli_parity(tmp_path, monkeypatch, capsys):
    monkeypatch.setenv("VOXCLICK_DATA_DIR", str(tmp_path))

    assert cli.main(["routines", "add", "Standup", "check calendar today", "daily at 09:30", "--json"]) == 0
    added = json.loads(capsys.readouterr().out)
    rid = added["id"]

    assert cli.main(["routines", "list", "--json"]) == 0
    rows = json.loads(capsys.readouterr().out)
    assert len(rows) == 1 and rows[0]["id"] == rid

    assert cli.main(["routines", "pause", str(rid), "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["paused"] is True

    assert cli.main(["routines", "resume", str(rid), "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["paused"] is False

    assert cli.main(["routines", "edit", str(rid), "--title", "Daily Standup", "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["text"] == "Daily Standup"

    assert cli.main(["routines", "delete", str(rid), "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["deleted"] == rid
