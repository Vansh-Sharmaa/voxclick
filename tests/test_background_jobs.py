"""Sprint 2: background task lane, voice approvals and shortcut integration."""

from __future__ import annotations

import asyncio

from test_server import client, send, until

from voxclick.providers.fake import FakeProvider
from voxclick.server.session import parse_confirm_reply, split_background
from voxclick.shortcuts import ShortcutStore


def test_split_background_prefix():
    assert split_background("in the background summarize this page") == "summarize this page"
    assert split_background("Please do this in the background: open YouTube") == "open YouTube"
    assert split_background("please in the background open YouTube") == "open YouTube"
    assert split_background("summarize this") == ""


def test_parse_confirm_reply():
    for word in ("yes", "Yes!", "allow", "haan", "ji", "yes please", "go ahead", "do it", "please do"):
        assert parse_confirm_reply(word) is True
    for word in ("no", "nope", "deny", "nahi", "cancel", "no thanks", "never mind", "stop it"):
        assert parse_confirm_reply(word) is False
    assert parse_confirm_reply("yes but wait what is this") is None


def test_background_task_runs_and_instant_command_runs_alongside(monkeypatch, tmp_path):
    started = asyncio.Event()
    release = asyncio.Event()

    class Planner(FakeProvider):
        async def stream(self, *a, **kw):
            started.set()
            await release.wait()
            yield 'done "background finished"'

    monkeypatch.setattr("voxclick.server.session.get_provider", lambda *_: Planner())

    async def run():
        async with client(confirmations=False) as (ws, s):
            s.shortcuts = ShortcutStore(tmp_path)
            bg = await s.start("in the background summarize the screen", user=True)
            assert bg["background"] is True and bg["state"] == "running"
            await started.wait()
            assert s.job is None and s.current is None
            assert not s.turn_busy()
            # A quick instant command starts while the background planner waits.
            inst = await s.start("scroll down", user=True)
            assert inst["task_id"] != bg["task_id"]
            assert s.current == inst["task_id"]
            event = await until(ws, "computer.commands")
            cmd = event["cmds"][0]
            await send(
                ws,
                "computer.command.results",
                results=[dict(cmd_id=cmd["cmd_id"], at=1, ok=True, error="")],
            )
            await until(ws, "task.updated", task_id=inst["task_id"], state="done")
            assert s.tasks.get(bg["task_id"]).status == "running"
            assert bg["task_id"] in s.background_tasks
            # Per-job cancel ends only the background task.
            await send(ws, "task.cancel", task_id=bg["task_id"])
            await until(ws, "task.updated", task_id=bg["task_id"], state="stopped")
            assert bg["task_id"] not in s.background_tasks
            assert s.tasks.get(inst["task_id"]).status == "done"
            release.set()

    asyncio.run(run())


def test_background_completion_announces_and_stores_background_flag(monkeypatch, tmp_path):
    class QuietPlanner(FakeProvider):
        async def stream(self, *a, **kw):
            yield 'done "summarized"'

    monkeypatch.setattr("voxclick.server.session.get_provider", lambda *_: QuietPlanner())

    async def run():
        async with client(confirmations=False) as (ws, s):
            s.shortcuts = ShortcutStore(tmp_path)
            bg = await s.start("in the background check my email", user=True)
            event = await until(ws, "computer.commands")
            await send(
                ws,
                "computer.command.results",
                results=[dict(cmd_id=event["cmds"][0]["cmd_id"], at=1, ok=True, error="")],
            )
            done = await until(ws, "task.updated", task_id=bg["task_id"], state="done")
            assert done["background"] is True
            say = await until(ws, "say")
            assert "Background task finished" in say["text"]
            assert bg["task_id"] not in s.background_tasks

    asyncio.run(run())


def test_learned_shortcut_runs_before_the_model(monkeypatch, tmp_path):
    monkeypatch.setattr(
        "voxclick.server.session.get_provider",
        lambda *_: (_ for _ in ()).throw(AssertionError("model must not be called")),
    )

    async def run():
        async with client(confirmations=False) as (ws, s):
            s.shortcuts = ShortcutStore(tmp_path)
            s.shortcuts.learn("play arijit singh on youtube", ['type "arijit singh"', "press return"])
            calls = []

            def fake_local(text, lines, mode=None, decider=None, user=False):
                calls.append((text, lines))
                return {"title": text, "task_id": 99, "state": "active", "notes": [], "origin": "user"}

            monkeypatch.setattr(s, "start_local", fake_local)
            result = await s.start("play kishore kumar on youtube", user=True)
            assert result["title"] == "play kishore kumar on youtube"
            assert calls and calls[0][1] == ['type "kishore kumar"', "press return"]

    asyncio.run(run())


def test_typed_yes_or_no_answers_pending_approval(monkeypatch, tmp_path):
    async def run():
        async with client(confirmations=False) as (ws, s):
            s.shortcuts = ShortcutStore(tmp_path)
            s.active_confirm = {"id": "typed1", "summary": "send the message"}
            s.pending["typed1"] = asyncio.get_running_loop().create_future()
            await send(ws, "input.text.append", text="yes")
            await until(ws, "say", text="Approved.")
            assert s.pending["typed1"].result() is True
            assert s.active_confirm is None

            s.active_confirm = {"id": "typed2", "summary": "delete files"}
            s.pending["typed2"] = asyncio.get_running_loop().create_future()
            await send(ws, "input.text.append", text="no")
            await until(ws, "say", text="Cancelled.")
            assert s.pending["typed2"].result() is False

    asyncio.run(run())


def test_voice_yes_resolves_pending_approval(monkeypatch, tmp_path):
    class STT:
        text = "yes"

        async def transcribe(self, pcm, rate):
            return self.text

    stt = STT()
    monkeypatch.setattr("voxclick.server.session.make_stt", lambda *a, **k: stt)

    async def run():
        async with client() as (ws, s):
            s.shortcuts = ShortcutStore(tmp_path)
            s.pending["cid"] = asyncio.get_running_loop().create_future()
            s.active_confirm = {"id": "cid", "summary": "press delete"}
            await s.listen(b"\x00\x10\x00\xf0" * 40)
            assert s.pending["cid"].result() is True
            assert s.active_confirm is None
            await until(ws, "say", text="Approved.")
            # A spoken "no" rejects the next approval.
            s.pending["cid2"] = asyncio.get_running_loop().create_future()
            s.active_confirm = {"id": "cid2", "summary": "press delete"}
            stt.text = "no"
            await s.listen(b"\x00\x10\x00\xf0" * 40)
            assert s.pending["cid2"].result() is False
            await until(ws, "say", text="Cancelled.")

    asyncio.run(run())


def test_approval_timeout_cancels_and_says_so(tmp_path):
    from voxclick.commands import parse_line
    from voxclick.config import Config
    from voxclick.decide.fake import FakeDecider
    from voxclick.server.dispatch import WireGate
    from voxclick.server.session import Session

    async def run():
        s = Session(Config(provider="fake", decider="fake", stt="fake:search"))
        s.shortcuts = ShortcutStore(tmp_path)
        said = []

        async def fake_emit(kind, **data):
            if kind == "say":
                said.append(data["text"])

        async def fake_request(key, kind, timeout, **data):
            assert s.active_confirm and s.active_confirm["id"] == key
            return None

        s.emit = fake_emit
        s.label = lambda value: asyncio.sleep(0)
        s.request = fake_request
        s.cmd_id = "c_1"
        gate = WireGate(s, FakeDecider({"risk": 0.99}))
        cmd = parse_line('type "x"')

        class Verdict:
            reason = ""

        ok = await gate.ask(cmd, Verdict())
        assert ok is False
        assert s.active_confirm is None
        assert any("cancelled" in line.lower() for line in said)

    asyncio.run(run())
