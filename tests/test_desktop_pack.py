from __future__ import annotations

import asyncio
from pathlib import Path

import pytest
from PIL import Image

from voxclick.tools import ToolUnavailable
from voxclick.tools.desktop_pack import DesktopTools, desktop_specs


def _run(coro):
    return asyncio.run(coro)


class _FakeBackend:
    def __init__(self):
        self.events = []

    def post(self, event):
        self.events.append(event)


class _FakeFrame:
    jpeg = b"\xff\xd8\xff\xe0fake-jpeg"
    width = 640
    height = 480


def _tools(tmp_path, **overrides):
    backend = overrides.pop("backend", _FakeBackend())
    opened = overrides.pop("opened", [])
    notified = overrides.pop("notified", [])
    focused = overrides.pop("focused", [])
    clip = {"text": overrides.pop("clipboard_text", "clip")}
    defaults = dict(
        backend=backend,
        screen_grab=lambda: (Image.new("RGB", (64, 48), (10, 20, 30)), {"left": 0, "top": 0, "width": 64, "height": 48}),
        clipboard_get=lambda: clip["text"],
        clipboard_set=lambda text: clip.__setitem__("text", text),
        window_lister=lambda: [
            {"hwnd": 10, "title": "Notepad - notes.txt", "class": "Notepad", "pid": 1, "rect": [0, 0, 800, 600], "minimized": False, "foreground": True},
            {"hwnd": 11, "title": "Chrome - Example", "class": "Chrome_WidgetWin_1", "pid": 2, "rect": [0, 0, 1200, 800], "minimized": False, "foreground": False},
        ],
        focus_window=lambda hwnd: focused.append(hwnd) or "Focused Window",
        opener=lambda target: opened.append(target),
        notifier=lambda title, message: notified.append((title, message)),
        webcam_grab=lambda index, width=960, mirror=True: _FakeFrame(),
    )
    defaults.update(overrides)
    tools = DesktopTools(tmp_path, **defaults)
    return tools, backend, clip, opened, notified, focused


def test_desktop_screenshot_writes_workspace_files_and_artifacts(tmp_path):
    tools, _, _, _, _, _ = _tools(tmp_path)
    res = _run(tools.screenshot())
    assert res["path"] == "tmp/desktop-screenshot.jpg"
    assert (tmp_path / "tmp" / "desktop-screenshot.jpg").is_file()
    assert res["width"] == 64 and res["height"] == 48
    assert res["artifacts"] == []
    png = _run(tools.screenshot(path="output/shot.png"))
    assert png["path"] == "output/shot.png"
    assert png["artifacts"] == ["output/shot.png"]
    assert (tmp_path / "output" / "shot.png").read_bytes().startswith(b"\x89PNG")
    with pytest.raises(PermissionError):
        _run(tools.screenshot(path="../escape.png"))


def test_click_move_drag_emit_expected_events(tmp_path):
    tools, backend, _, _, _, _ = _tools(tmp_path)
    click = tools.click(100, 200, clicks=2, button="right")
    assert click == {"ok": True, "action": "click", "x": 100.0, "y": 200.0, "button": "right", "clicks": 2}
    kinds = [e.kind for e in backend.events]
    assert kinds[0] == "mouse_move"
    assert kinds.count("mouse_down") == 2 and kinds.count("mouse_up") == 2
    assert all(e.button == "right" for e in backend.events if e.kind in ("mouse_down", "mouse_up"))
    backend.events.clear()
    tools.move(5, 6)
    assert [(e.kind, e.x, e.y) for e in backend.events] == [("mouse_move", 5.0, 6.0)]
    backend.events.clear()
    drag = tools.drag(0, 0, 30, 40, duration_ms=90)
    assert drag["from"] == [0.0, 0.0] and drag["to"] == [30.0, 40.0]
    drag_kinds = [e.kind for e in backend.events]
    assert drag_kinds[0] == "mouse_move" and "mouse_down" in drag_kinds and drag_kinds[-1] == "mouse_up"
    with pytest.raises(ToolUnavailable):
        tools.click("bad", 1)
    with pytest.raises(ToolUnavailable):
        tools.click(1, 2, button="thumb")


def test_scroll_type_and_hotkey(tmp_path):
    tools, backend, _, _, _, _ = _tools(tmp_path)
    down = tools.scroll(direction="down", amount=5, x=10, y=20)
    assert down["lines"] == 5
    ev = backend.events[-1]
    assert ev.kind == "scroll" and ev.dy == -5 and ev.dx == 0 and (ev.x, ev.y) == (10.0, 20.0)
    tools.scroll(direction="right", amount=2)
    assert backend.events[-1].dx == -2
    with pytest.raises(ToolUnavailable):
        tools.scroll(selector="#x")
    backend.events.clear()
    tools.type_text("héllo")
    assert backend.events[0].kind == "unicode" and backend.events[0].text == "héllo"
    backend.events.clear()
    res = tools.hotkey("ctrl+s")
    assert res["keys"] == ["control", "s"]
    assert [(e.kind, e.key) for e in backend.events] == [
        ("key_down", "control"),
        ("key_down", "s"),
        ("key_up", "s"),
        ("key_up", "control"),
    ]
    with pytest.raises(ToolUnavailable):
        tools.hotkey("ctrl+definitelynotakey")


def test_clipboard_windows_and_focus(tmp_path):
    tools, _, clip, _, _, focused = _tools(tmp_path, clipboard_text="hello")
    assert tools.clipboard_get() == {"ok": True, "text": "hello", "length": 5}
    assert tools.clipboard_set("world")["length"] == 5
    assert clip["text"] == "world"
    listed = tools.windows()
    assert listed["count"] == 2
    filtered = tools.windows("chrome")
    assert filtered["count"] == 1 and filtered["windows"][0]["hwnd"] == 11
    focused_res = tools.focus(title="Chrome")
    assert focused_res["hwnd"] == 11
    assert focused == [11]
    direct = tools.focus(hwnd=10)
    assert direct["hwnd"] == 10 and focused == [11, 10]
    with pytest.raises(ToolUnavailable):
        tools.focus(title="missing-window")
    with pytest.raises(ToolUnavailable):
        tools.focus()


def test_launch_validates_urls_and_paths(tmp_path):
    tools, _, _, opened, _, _ = _tools(tmp_path)
    site = tools.launch("example.com/docs")
    assert site["target"] == "https://example.com/docs"
    assert opened[-1] == "https://example.com/docs"
    tools.launch("https://example.com/a?b=1")
    assert opened[-1] == "https://example.com/a?b=1"
    with pytest.raises(ToolUnavailable):
        tools.launch("javascript:alert(1)")
    with pytest.raises(ToolUnavailable):
        tools.launch("definitely-not-a-real-file-xyz")
    local = tmp_path / "note.txt"
    local.write_text("hi", encoding="utf-8")
    launched = tools.launch(str(local))
    assert Path(launched["target"]) == local.resolve()
    assert opened[-1] == str(local.resolve())
    with pytest.raises(ToolUnavailable):
        tools.launch("   ")


def test_settings_media_volume_and_notify(tmp_path):
    tools, backend, _, opened, notified, _ = _tools(tmp_path)
    setting = tools.open_settings("Bluetooth")
    assert setting["uri"] == "ms-settings:bluetooth"
    assert opened[-1] == "ms-settings:bluetooth"
    with pytest.raises(ToolUnavailable):
        tools.open_settings("quantum flux capacitor")
    backend.events.clear()
    tools.media("play_pause")
    assert [(e.kind, e.key) for e in backend.events] == [("key_down", "mediaplaypause"), ("key_up", "mediaplaypause")]
    backend.events.clear()
    vol = tools.volume(action="up", steps=3)
    assert vol["steps"] == 3
    assert [e.key for e in backend.events if e.kind == "key_down"] == ["volumeup"] * 3
    backend.events.clear()
    tools.volume(action="mute")
    assert [e.key for e in backend.events if e.kind == "key_down"] == ["mute"]
    with pytest.raises(ToolUnavailable):
        tools.media("rewind")
    res = _run(tools.notify("VoxClick", "Job finished"))
    assert res["ok"] and notified == [("VoxClick", "Job finished")]
    with pytest.raises(ToolUnavailable):
        _run(tools.notify("", ""))


def test_webcam_snapshot_writes_jpeg(tmp_path):
    tools, _, _, _, _, _ = _tools(tmp_path)
    res = _run(tools.webcam_snapshot(path="output/self.jpg"))
    assert res["path"] == "output/self.jpg"
    assert res["artifacts"] == ["output/self.jpg"]
    assert (tmp_path / "output" / "self.jpg").read_bytes().startswith(b"\xff\xd8")
    assert res["width"] == 640 and res["height"] == 480


def test_desktop_specs_and_missing_windows_runtime(tmp_path, monkeypatch):
    tools, _, _, _, _, _ = _tools(tmp_path)
    specs = {spec.name: spec for spec in desktop_specs(tools)}
    assert specs["desktop_click"].mutating is True
    assert specs["desktop_screenshot"].source == "plugin:desktop"
    assert specs["desktop_windows"].untrusted is True

    monkeypatch.setattr("voxclick.tools.desktop_pack.sys.platform", "darwin")
    mac_tools, _, _, _, _, _ = _tools(tmp_path, backend=None)
    with pytest.raises(ToolUnavailable) as exc:
        _run(mac_tools.screenshot())
    assert "only available on Windows" in str(exc.value)
    with pytest.raises(ToolUnavailable):
        mac_tools.click(1, 2)
