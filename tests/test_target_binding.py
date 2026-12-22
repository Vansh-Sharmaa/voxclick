"""Approval binding and stale-frame fencing.

An approval is for one observation, one scene revision and one exact target
rectangle. A command the brain sends carries the same fence so the client can
refuse it on a different observation; and if the target moves or its pixels
change while the user is deciding, the approved line never reaches the client.
"""

import asyncio
from io import BytesIO

from PIL import Image

from brain_host import as_brain_host
from test_elements import FIELD, RESULT, SEARCH, SEND, payload
from test_server import ack, client, frame, send, until

from voxclick.commands import parse_line
from voxclick.safety.gate import SafetyGate, Verdict
from voxclick.server.dispatch import binding_stale
from voxclick.types import Frame


def _jpeg(image):
    buf = BytesIO()
    image.save(buf, "JPEG", quality=95)
    return buf.getvalue()


def _frame(seq, image, display=7):
    return Frame(_jpeg(image), image.width, image.height, float(seq), seq=seq, meta={"display": display})


def _confirm_all(monkeypatch):
    async def confirm(self, cmd, frame=None, context="", under="", targets=(), held=()):
        return Verdict("confirm", "risk 0.90 >= 0.6", 0.9, 0, "test")

    monkeypatch.setattr(SafetyGate, "assess", confirm)


def test_confirm_request_carries_observation_scene_and_target_rect(monkeypatch):
    as_brain_host(monkeypatch, "macos")
    _confirm_all(monkeypatch)

    async def run():
        async with client("background", platform="macos") as (ws, s):
            work = asyncio.create_task(s.call("act", lines=["click 4 6"]))
            q = await until(ws, "confirm.request")
            newest = s.ring.newest()
            assert q["observation_id"] == "obs-17"
            assert q["scene_revision"] == newest.scene_revision > 0
            assert q["target"] == dict(x=4, y=6, display=7)
            assert q["target_rect"] == dict(x=4, y=6, w=1, h=1)
            await send(ws, "confirm.reply", confirm_id=q["confirm_id"], approved=True)
            c = (await until(ws, "computer.commands"))["cmds"][0]
            assert c["observation_id"] == "obs-17"
            assert c["scene_revision"] == newest.scene_revision
            await ack(ws, c)
            assert await work == ["click 4 6 (ok)"]

    asyncio.run(run())


def test_approved_click_is_refused_when_the_target_region_changed(monkeypatch):
    as_brain_host(monkeypatch, "macos")
    _confirm_all(monkeypatch)

    async def run():
        async with client("background", platform="macos") as (ws, s):
            work = asyncio.create_task(s.call("act", lines=["click 4 6"]))
            q = await until(ws, "confirm.request")
            # The screen changes at the approved target while the prompt is up.
            await ws.send(frame(18, "red"))
            await asyncio.sleep(0.05)
            assert s.ring.newest().seq == 18
            await send(ws, "confirm.reply", confirm_id=q["confirm_id"], approved=True)
            result = await asyncio.wait_for(work, 2)
            assert result and "stale_target" in result[0]
            assert not s.acted
            assert s.sent_cmd_id != q["cmd_id"]

    asyncio.run(run())


def test_approved_element_is_refused_when_the_element_moved(monkeypatch):
    as_brain_host(monkeypatch, "macos")
    _confirm_all(monkeypatch)

    async def run():
        async with client("background", target_app="FixtureApp", platform="macos") as (ws, s):
            await send(ws, "ax.elements", **payload(FIELD, SEARCH, SEND, RESULT))
            await asyncio.sleep(0.05)
            work = asyncio.create_task(s.call("act", lines=["press #3"]))
            q = await until(ws, "confirm.request")
            assert q["observation_id"] == "obs-17"
            assert q["target_rect"] == dict(x=4, y=60, w=30, h=16)
            assert q["target_label"] == 'button "Send"'
            # The same element number now points at a different rectangle/label.
            moved = dict(SEND, x=40, title="Send now", id="send-now")
            await send(ws, "ax.elements", **payload(FIELD, SEARCH, moved, RESULT, table="t2"))
            await ws.send(frame(18))
            await asyncio.sleep(0.05)
            await send(ws, "confirm.reply", confirm_id=q["confirm_id"], approved=True)
            result = await asyncio.wait_for(work, 2)
            assert result and "stale_target" in result[0]
            assert not s.acted
            assert s.sent_cmd_id != q["cmd_id"]

    asyncio.run(run())


def test_binding_stale_is_bound_to_the_exact_rect_not_the_whole_frame():
    cmd = parse_line("click 4 6")
    white = Image.new("RGB", (128, 96), "white")
    moved_elsewhere = white.copy()
    moved_elsewhere.paste((220, 20, 20), (100, 70, 116, 86))
    changed_target = white.copy()
    changed_target.paste((220, 20, 20), (4, 6, 8, 10))
    f17 = _frame(17, white)
    f17.scene_revision = 4
    binding = {
        "cmd_id": "c_1",
        "observation_id": "obs-17",
        "scene_revision": 4,
        "target": dict(x=4, y=6, display=7),
        "target_rect": dict(x=4, y=6, w=1, h=1),
        "target_label": "button \"Send\"",
    }
    assert not binding_stale(cmd, f17, _frame(18, moved_elsewhere), binding)
    assert binding_stale(cmd, f17, _frame(18, changed_target), binding)
    assert binding_stale(cmd, f17, _frame(18, white, display=2), binding)


def test_binding_stale_checks_observation_scene_target_and_rect():
    cmd = parse_line("click 4 6")
    image = Image.new("RGB", (128, 96), "white")
    f17 = _frame(17, image)
    f17.scene_revision = 4
    base = {
        "cmd_id": "c_1",
        "observation_id": "obs-17",
        "scene_revision": 4,
        "target": dict(x=4, y=6, display=7),
        "target_rect": dict(x=4, y=6, w=1, h=1),
    }
    assert not binding_stale(cmd, f17, f17, base)
    assert binding_stale(cmd, f17, f17, dict(base, observation_id="obs-16"))
    assert binding_stale(cmd, f17, f17, dict(base, scene_revision=5))
    assert binding_stale(cmd, f17, f17, dict(base, target=dict(x=5, y=6, display=7)))
    assert binding_stale(cmd, f17, f17, dict(base, target_rect=dict(x=4, y=6, w=2, h=1)))
    assert binding_stale(cmd, f17, f17, dict(base, target=dict(x=4, y=6, display=8)))
    # An older "latest" frame cannot validate a newer plan.
    older = _frame(16, image)
    older.scene_revision = 4
    assert binding_stale(cmd, f17, older, base)
