"""Tests for unified Skills, learn-from-run, and URL skill installation."""

from __future__ import annotations

import asyncio
import json

import httpx
import pytest

from voxclick import cli
from voxclick.brain.loop import RunResult
from voxclick.config import load_config
from voxclick.server.session import Session
from voxclick.skills import SkillError, SkillStore, fetch_skill, normalize_skill_url, parse_skill_payload
from voxclick.workflows import WorkflowStore


def test_url_normalization_and_ssrf_block():
    raw = normalize_skill_url("https://github.com/octocat/skills/blob/main/demo/SKILL.md")
    assert raw == "https://raw.githubusercontent.com/octocat/skills/main/demo/SKILL.md"

    with pytest.raises(SkillError):
        fetch_skill("http://127.0.0.1:8080/SKILL.md")


def test_mocked_url_fetch_preview_confirm_and_remove(tmp_path):
    skill_md = """---
name: Open Search
description: Open a new tab and type query
---
```
press ctrl+t
type "hello"
```
"""

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, text=skill_md)

    client = httpx.Client(transport=httpx.MockTransport(handler))
    preview = fetch_skill("https://example.com/SKILL.md", client=client)
    assert preview["name"] == "open search"
    assert preview["steps"] == ["press ctrl+t", 'type "hello"']

    store = SkillStore(tmp_path)
    with pytest.raises(SkillError):
        store.install(preview, confirmed=False)
    assert store.list() == []

    saved = store.install(preview, confirmed=True)
    assert saved.name == "open search"
    assert len(store.list()) == 1
    assert store.remove("open search") is True
    assert store.list() == []


def test_parse_skill_rejects_invalid_commands_and_oversize():
    with pytest.raises(SkillError):
        parse_skill_payload("x" * (70 * 1024))
    with pytest.raises(SkillError):
        parse_skill_payload("---\nname: Bad\n---\n```\nrm -rf /\n```")


def test_remember_how_to_do_this_refuses_failed_dry_run_and_sensitive(tmp_path):
    async def run():
        cfg = load_config(overrides={"data_dir": str(tmp_path)})
        events: list[tuple[str, dict]] = []

        class _FakeWs:
            async def send(self, raw: str):
                msg = json.loads(raw)
                events.append((msg["type"], msg.get("data", {})))

        session = Session(cfg, _FakeWs())
        await session.create({"modes": ["dry-run"], "mode": "dry-run", "displays": [{"id": 0}]})

        # 1. No run yet
        await session.start("remember how to do this", user=True)
        assert any("no completed run" in p.get("text", "").lower() for k, p in events if k == "say")

        # 2. Failed run
        events.clear()
        session.last_run_info = {"task": "open app", "lines": ['open "Notes"'], "ok": False, "dry_run": False, "sensitive": False}
        await session.start("remember how to do this as open notes", user=True)
        assert any("did not succeed" in p.get("text", "").lower() for k, p in events if k == "say")

        # 3. Dry-run
        events.clear()
        session.last_run_info = {"task": "open app", "lines": ['open "Notes"'], "ok": True, "dry_run": True, "sensitive": False}
        await session.start("remember how to do this as open notes", user=True)
        assert any("dry-run" in p.get("text", "").lower() for k, p in events if k == "say")

        # 4. Sensitive / credential action
        events.clear()
        session.last_run_info = {"task": "enter password", "lines": ['type "my_password"'], "ok": True, "dry_run": False, "sensitive": True}
        await session.start("remember how to do this as login", user=True)
        assert any("credential" in p.get("text", "").lower() or "password" in p.get("text", "").lower() for k, p in events if k == "say")

        # 5. Successful live non-sensitive run saves to WorkflowStore
        events.clear()
        session.last_run_info = {"task": "open notes", "lines": ['open "Notes"'], "ok": True, "dry_run": False, "sensitive": False}
        await session.start("remember how to do this as open notes", user=True)
        assert any("saved skill" in p.get("text", "").lower() for k, p in events if k == "say")
        wf = WorkflowStore(tmp_path)
        assert wf.get("open notes") == 'open "Notes"'

    asyncio.run(run())


def test_learn_skills_auto_toggle(tmp_path):
    cfg = load_config(overrides={"data_dir": str(tmp_path)})
    assert cfg.learn_skills_auto is False

    session = Session(cfg)
    assert session.learn_skills_auto is False

    class _DummyTask:
        title = "play jazz on youtube"

    class _DummyBrainCfg:
        guide = False
        dry_run = False

    class _DummyBrain:
        cfg = _DummyBrainCfg()

    session._learnable_lines = lambda _b: ['open "YouTube"', 'type "jazz"']  # type: ignore[method-assign]

    # Off by default -> nothing learned
    session.learn_shortcut(_DummyTask(), _DummyBrain(), RunResult("done"))
    assert session.shortcuts.list() == []

    # Toggle on -> learns non-sensitive run
    session.learn_skills_auto = True
    session.learn_shortcut(_DummyTask(), _DummyBrain(), RunResult("done"))
    assert len(session.shortcuts.list()) == 1

    # Toggle off -> stops immediately
    session.learn_skills_auto = False
    session._learnable_lines = lambda _b: ['open "Notes"']  # type: ignore[method-assign]

    class _DummyTask2:
        title = "open notes"

    session.learn_shortcut(_DummyTask2(), _DummyBrain(), RunResult("done"))
    assert len(session.shortcuts.list()) == 1

    # Sensitive run never learned even when toggle is ON
    session.learn_skills_auto = True
    session._learnable_lines = lambda _b: ['type "secret_api_key"']  # type: ignore[method-assign]

    class _DummyTask3:
        title = "paste my api key"

    session.learn_shortcut(_DummyTask3(), _DummyBrain(), RunResult("done"))
    assert len(session.shortcuts.list()) == 1


def test_skills_cli_install_preview_and_remove(tmp_path, monkeypatch, capsys):
    monkeypatch.setenv("VOXCLICK_DATA_DIR", str(tmp_path))
    monkeypatch.setattr(
        "voxclick.skills.fetch_skill",
        lambda url: {"name": "quick note", "description": "Open Notepad", "steps": ['open "Notepad"'], "source_url": url},
    )

    # Preview does not install
    assert cli.main(["skills", "install", "https://example.com/SKILL.md", "--preview", "--json"]) == 0
    out = json.loads(capsys.readouterr().out)
    assert out["installed"] is False

    # Install with --yes
    assert cli.main(["skills", "install", "https://example.com/SKILL.md", "--yes", "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["installed"] is True

    # List & remove
    assert cli.main(["skills", "list", "--json"]) == 0
    listed = json.loads(capsys.readouterr().out)
    assert len(listed["installed"]) == 1

    assert cli.main(["skills", "remove", "quick note", "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["removed"] == "quick note"


def test_fetch_skill_url_rejects_oversized_stream():
    import pytest
    from contextlib import contextmanager
    from voxclick.skills import MAX_SKILL_BYTES, SkillError, fetch_skill

    class _FakeResp:
        status_code = 200
        headers = {}

        def raise_for_status(self):
            return None

        def iter_bytes(self):
            yield b"a" * (MAX_SKILL_BYTES + 10)

    class _FakeClient:
        @contextmanager
        def stream(self, method, url):
            yield _FakeResp()

    with pytest.raises(SkillError, match="exceeds"):
        fetch_skill("https://example.com/SKILL.md", client=_FakeClient())
