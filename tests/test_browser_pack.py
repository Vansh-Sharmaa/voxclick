from __future__ import annotations

import asyncio
import base64
import json
from dataclasses import dataclass

import httpx
import pytest

from voxclick.agent.events import EventEmitter
from voxclick.autonomous_job import run_autonomous_job
from voxclick.blackout import is_network_tool
from voxclick.config import Config
from voxclick.result_protocol import waiting as pending_wait
from voxclick.tools import ToolBelt, ToolSettings, ToolUnavailable
from voxclick.tools.browser_pack import BrowserTools, browser_specs, wait_for_user
from voxclick.tools.pipeline import build_pipeline
from voxclick.tools.registry import ToolRegistry


def _run(coro):
    return asyncio.run(coro)


def _fake_bridge():
    calls: list[dict] = []
    state = {"reads": 0, "tables": True}

    def handler(request: httpx.Request) -> httpx.Response:
        assert str(request.url) == "http://127.0.0.1:62223/action"
        assert request.headers.get("authorization") == "Bearer test-token"
        body = json.loads(request.content.decode("utf-8"))
        calls.append(body)
        action = body["action"]
        params = body.get("params", {})
        if action == "list_tabs":
            result = [
                {"id": 1, "title": "Example Home", "url": "https://example.com/", "active": True, "status": "complete"},
                {"id": 2, "title": "Docs", "url": "https://example.com/docs", "active": False, "status": "complete"},
            ]
        elif action == "read_page":
            state["reads"] += 1
            text = "Loading" if state["reads"] == 1 else "Ready now"
            result = {
                "title": "Example",
                "url": "https://example.com/",
                "text": text,
                "truncated": False,
                "interactive": [{"tag": "input", "selector": "#q", "text": ""}],
            }
        elif action == "open_tab":
            result = {"id": 7, "url": params.get("url"), "title": "New"}
        elif action == "navigate":
            result = {"navigated": True, "id": params.get("tabId"), "url": params.get("url")}
        elif action == "click_selector":
            result = {"clicked": True, "selector": params.get("selector")}
        elif action == "type_selector":
            result = {"typed": True, "selector": params.get("selector"), "length": len(params.get("text", ""))}
        elif action == "select_option":
            result = {"selected": True, "selector": params.get("selector"), "value": params.get("value")}
        elif action == "scroll":
            result = {"scrolled": True, "direction": params.get("direction")}
        elif action == "extract":
            if params.get("mode") == "probe":
                result = {"exists": params.get("selector") == "#ready", "selector": params.get("selector")}
            else:
                result = {
                    "title": "Example",
                    "url": "https://example.com/",
                    "mode": params.get("mode"),
                    "tables": [{"caption": "Prices", "headers": ["A", "B"], "rows": [["1", "2"]]}],
                }
        elif action == "screenshot":
            payload = base64.b64encode(b"\x89PNG\r\n\x1a\nfake").decode("ascii")
            result = {"dataUrl": "data:image/png;base64," + payload, "tabId": 1, "url": "https://example.com/", "title": "Example"}
        else:
            return httpx.Response(400, json={"ok": False, "error": f"unsupported action: {action}"})
        return httpx.Response(200, json={"ok": True, "result": result})

    return httpx.MockTransport(handler), calls


def _tools(tmp_path):
    transport, calls = _fake_bridge()
    tools = BrowserTools(tmp_path, host="127.0.0.1", port=62223, token="test-token", transport=transport, timeout=5)
    return tools, calls


def test_tabs_and_read_use_loopback_bridge_with_bearer_token(tmp_path):
    tools, calls = _tools(tmp_path)
    tabs = _run(tools.tabs())
    assert tabs["count"] == 2 and tabs["active"]["id"] == 1
    filtered = _run(tools.tabs("docs"))
    assert [t["id"] for t in filtered["tabs"]] == [2]
    page = _run(tools.read(tab_id=1, max_length=500))
    assert page["title"] == "Example"
    assert calls[0] == {"action": "list_tabs", "params": {}}
    assert calls[-1]["action"] == "read_page"
    assert calls[-1]["params"] == {"maxLength": 500, "tabId": 1}


def test_bridge_rejects_non_loopback_and_maps_connection_errors(tmp_path):
    with pytest.raises(ValueError):
        BrowserTools(tmp_path, host="10.0.0.5")
    transport = httpx.MockTransport(lambda _r: httpx.Response(503, json={"ok": False, "error": "Chrome extension is not connected"}))
    tools = BrowserTools(tmp_path, token="t", transport=transport)
    with pytest.raises(ToolUnavailable) as exc:
        _run(tools.tabs())
    assert "extension is not connected" in str(exc.value).lower()


def test_navigation_and_page_actions(tmp_path):
    tools, calls = _tools(tmp_path)
    with pytest.raises(ToolUnavailable):
        _run(tools.navigate("javascript:alert(1)"))
    with pytest.raises(ToolUnavailable):
        _run(tools.navigate("file:///C:/secret.txt"))
    opened = _run(tools.navigate("https://example.com/docs"))
    assert opened["navigated"] and opened["url"] == "https://example.com/docs"
    assert calls[-1]["action"] == "open_tab"
    existing = _run(tools.navigate("https://example.com/other", tab_id=3, new_tab=False))
    assert existing["ok"]
    assert calls[-1] == {"action": "navigate", "params": {"tabId": 3, "url": "https://example.com/other"}}
    _run(tools.click("#go", tab_id=1))
    assert calls[-1]["action"] == "click_selector" and calls[-1]["params"]["selector"] == "#go"
    _run(tools.type_text("#q", "hello", submit=True, clear=True))
    assert calls[-1]["params"] == {"selector": "#q", "text": "hello", "clear": True, "submit": True}
    _run(tools.select("#pick", "b"))
    assert calls[-1]["action"] == "select_option" and calls[-1]["params"]["value"] == "b"
    _run(tools.scroll(direction="bottom", amount=900))
    assert calls[-1]["action"] == "scroll" and calls[-1]["params"]["direction"] == "bottom"


def test_fill_form_handles_text_select_checkbox_and_submit(tmp_path):
    tools, calls = _tools(tmp_path)
    res = _run(
        tools.fill_form(
            [
                {"selector": "#email", "value": "a@b.c"},
                {"selector": "#country", "value": "IN", "type": "select"},
                {"selector": "#tos", "value": True, "type": "checkbox"},
            ],
            submit_selector="#submit",
        )
    )
    assert res["submitted"] is True
    assert len(res["filled"]) == 3
    actions = [c["action"] for c in calls]
    assert actions == ["type_selector", "select_option", "click_selector", "click_selector"]
    assert calls[-1]["params"]["selector"] == "#submit"
    with pytest.raises(ToolUnavailable):
        _run(tools.fill_form([]))


def test_extract_and_wait_for_conditions(tmp_path):
    tools, calls = _tools(tmp_path)
    data = _run(tools.extract(mode="tables", max_items=5))
    assert data["tables"][0]["caption"] == "Prices"
    assert calls[-1] == {"action": "extract", "params": {"mode": "tables", "maxItems": 5, "maxLength": 12000}}

    selector_wait = _run(tools.wait_for(condition="selector", value="#ready", timeout_s=1, poll_s=0.01))
    assert selector_wait["matched"] is True and selector_wait["condition"] == "selector"

    text_wait = _run(tools.wait_for(condition="text", value="ready", timeout_s=1, poll_s=0.01))
    assert text_wait["matched"] is True
    assert text_wait["attempts"] >= 1

    with pytest.raises(ToolUnavailable) as exc:
        _run(tools.wait_for(condition="selector", value="#never", timeout_s=0.06, poll_s=0.01))
    assert "Timed out" in str(exc.value)


def test_browser_screenshot_saved_inside_workspace(tmp_path):
    tools, _ = _tools(tmp_path)
    res = _run(tools.screenshot(path="output/page.png"))
    assert res["path"] == "output/page.png"
    assert res["artifacts"] == ["output/page.png"]
    assert (tmp_path / "output" / "page.png").read_bytes().startswith(b"\x89PNG")
    default = _run(tools.screenshot())
    assert default["path"] == "tmp/browser-screenshot.png"
    assert default["artifacts"] == []
    with pytest.raises(PermissionError):
        _run(tools.screenshot(path="../escape.png"))


def test_wait_for_user_shape_and_validation():
    res = wait_for_user("Sign the lease", reason="Needs your signature", url="https://sign.example/lease")
    assert res["waiting"]["step"] == "Sign the lease"
    assert res["waiting"]["page"] == "https://sign.example/lease"
    with pytest.raises(ToolUnavailable):
        wait_for_user("   ")
    with pytest.raises(ToolUnavailable):
        wait_for_user("x", url="ftp://bad")


def test_blackout_blocks_browser_prefix_but_not_wait_for_user(monkeypatch):
    monkeypatch.setenv("VOXCLICK_BLACKOUT", "1")
    assert is_network_tool("browser_read") is True
    assert is_network_tool("browser_screenshot") is True
    assert is_network_tool("browser_wait") is True
    assert is_network_tool("wait_for_user") is False
    assert is_network_tool("desktop_screenshot") is False


def test_build_pipeline_registers_browser_and_desktop_packs(tmp_path):
    pipe = build_pipeline(None, root=str(tmp_path))
    names = set(pipe.registry.names())
    assert {"browser_tabs", "browser_read", "browser_navigate", "browser_click", "browser_type",
            "browser_fill_form", "browser_extract", "browser_screenshot", "browser_wait",
            "wait_for_user", "desktop_screenshot", "desktop_click", "desktop_type",
            "desktop_hotkey", "desktop_clipboard_get", "desktop_windows", "desktop_launch",
            "desktop_open_settings", "webcam_snapshot"} <= names
    assert pipe.registry.get("browser_click").mutating is True
    assert pipe.registry.get("browser_read").untrusted is True
    _run(pipe.aclose())


@dataclass
class _Reply:
    text: str


class _WaitThenDoneProvider:
    def __init__(self):
        self.turn = 0

    async def complete(self, _system: str, _prompt: str) -> _Reply:
        self.turn += 1
        if self.turn == 1:
            return _Reply(
                'tool wait_for_user {"question": "Sign in to the portal", "reason": "Login required", '
                '"url": "https://portal.example/login"}'
            )
        return _Reply("<ANSWER>Logged in and finished.</ANSWER>")


def test_loop_waits_for_user_and_can_resume(tmp_path):
    cfg = Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))
    emitter = EventEmitter()
    res = _run(
        run_autonomous_job(
            "portal task",
            cfg=cfg,
            provider=_WaitThenDoneProvider(),
            belt=ToolBelt(ToolSettings()),
            emitter=emitter,
            max_turns=4,
        )
    )
    assert res["status"] == "waiting"
    assert res["waiting"]["step"] == "Sign in to the portal"
    assert res["waiting"]["page"] == "https://portal.example/login"
    from pathlib import Path

    ws_dir = Path(res["workspace"])
    assert (ws_dir / "waiting.json").is_file()
    assert pending_wait(type("W", (), {"root": ws_dir, "status": "waiting"})()) is not None
    job_events = emitter.of_type("job")
    assert job_events[-1]["status"] == "waiting"
    assert emitter.of_type("done")[-1]["status"] == "waiting"

    from voxclick.job_workspace import JobWorkspace

    ws = JobWorkspace.open(cfg.data_dir, res["job_id"])
    assert ws is not None
    class _DoneProvider:
        async def complete(self, _system: str, _prompt: str) -> _Reply:
            return _Reply("<ANSWER>Logged in and finished.</ANSWER>")

    resumed = _run(
        run_autonomous_job(
            "",
            cfg=cfg,
            provider=_DoneProvider(),
            belt=ToolBelt(ToolSettings()),
            resume_job_id=res["job_id"],
        )
    )
    # The resumed conversation continues with a fresh provider turn; the pending wait is cleared.
    assert pending_wait(ws) is None
    assert resumed["status"] == "completed"


def test_browser_specs_only_register_expected_tools(tmp_path):
    tools, _ = _tools(tmp_path)
    names = {spec.name for spec in browser_specs(tools)}
    assert "wait_for_user" in names and "browser_extract" in names and "browser_screenshot" in names
    registry = ToolRegistry()
    for spec in browser_specs(tools):
        registry.register(spec)
    assert "browser_extract" in registry.names()
