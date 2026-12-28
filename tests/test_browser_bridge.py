"""Tests for Chrome Native Messaging bridge, manifest installer, CLI, and extension."""

from __future__ import annotations

import io
import json
import os
import struct
import threading
import urllib.error
import urllib.request
from pathlib import Path

import pytest

from voxclick import browser_bridge as bb
from voxclick.cli import main as cli_main

REPO_ROOT = Path(__file__).resolve().parent.parent


def _http_json(
    url: str,
    *,
    method: str = "GET",
    token: str | None = None,
    body: dict | None = None,
) -> tuple[int, dict]:
    headers: dict[str, str] = {}
    if token is not None:
        headers["Authorization"] = f"Bearer {token}"
    data = None
    if body is not None:
        data = json.dumps(body).encode("utf-8")
        headers["Content-Type"] = "application/json"
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=5.0) as resp:
            return resp.status, json.loads(resp.read().decode("utf-8"))
    except urllib.error.HTTPError as exc:
        return exc.code, json.loads(exc.read().decode("utf-8"))


# ------------------------------------------------------------ native framing
def test_native_message_round_trip_unicode():
    buf = io.BytesIO()
    msg = {"id": "1", "action": "type_selector", "params": {"text": "héllo 🚀"}}
    bb.write_native_message(buf, msg)
    raw = buf.getvalue()
    (length,) = struct.unpack("<I", raw[:4])
    assert length == len(raw) - 4

    buf.seek(0)
    assert bb.read_native_message(buf) == msg
    assert bb.read_native_message(buf) is None


def test_read_native_message_rejects_malformed_frames():
    assert bb.read_native_message(io.BytesIO(b"")) is None

    with pytest.raises(ValueError, match="truncated native message header"):
        bb.read_native_message(io.BytesIO(b"\x01\x00"))

    with pytest.raises(ValueError, match="empty native message"):
        bb.read_native_message(io.BytesIO(struct.pack("<I", 0)))

    with pytest.raises(ValueError, match="too large"):
        bb.read_native_message(io.BytesIO(struct.pack("<I", bb.MAX_BROWSER_TO_HOST_BYTES + 1)))

    with pytest.raises(ValueError, match="truncated native message payload"):
        bb.read_native_message(io.BytesIO(struct.pack("<I", 10) + b"abc"))

    with pytest.raises(ValueError, match="invalid native message JSON"):
        bb.read_native_message(io.BytesIO(struct.pack("<I", 3) + b"{bad"))

    with pytest.raises(ValueError, match="JSON object"):
        bb.read_native_message(io.BytesIO(struct.pack("<I", 2) + b"[]"))


def test_write_native_message_guards():
    with pytest.raises(TypeError):
        bb.write_native_message(io.BytesIO(), ["not", "a", "dict"])  # type: ignore[arg-type]

    oversized = {"blob": "x" * bb.MAX_HOST_TO_BROWSER_BYTES}
    with pytest.raises(ValueError, match="1 MiB"):
        bb.write_native_message(io.BytesIO(), oversized)


# --------------------------------------------------------- manifest & tokens
def test_native_host_manifest_and_install(tmp_path: Path):
    manifest = bb.native_host_manifest("chrome-extension://abcdefghijklmnop/", r"C:\voxclick.exe")
    assert manifest["name"] == bb.NATIVE_HOST_NAME
    assert manifest["type"] == "stdio"
    assert manifest["path"] == r"C:\voxclick.exe"
    assert manifest["allowed_origins"] == ["chrome-extension://abcdefghijklmnop/"]

    with pytest.raises(ValueError):
        bb.native_host_manifest("", r"C:\voxclick.exe")
    with pytest.raises(ValueError):
        bb.native_host_manifest("abc", "")

    out_file = tmp_path / "hosts" / "com.voxclick.browser.json"
    installed = bb.install_native_host_manifest(
        "abcdefghijklmnop",
        r"C:\voxclick.exe",
        manifest_path=out_file,
        register_windows_registry=False,
    )
    assert installed == out_file
    loaded = json.loads(out_file.read_text(encoding="utf-8"))
    assert loaded == manifest


def test_load_or_create_token_persists(tmp_path: Path):
    t1 = bb.load_or_create_token(tmp_path)
    t2 = bb.load_or_create_token(tmp_path)
    assert len(t1) >= 20
    assert t1 == t2


def test_bridge_rejects_non_loopback():
    with pytest.raises(ValueError, match="loopback"):
        bb.BrowserBridge(host="0.0.0.0", port=0, token="secret")


# ------------------------------------------------------- HTTP <-> stdio bridge
def test_http_bridge_auth_and_actions(tmp_path: Path):
    # Pipes: bridge writes requests to host_out_w -> fake_ext reads host_out_r
    #        fake_ext writes replies to host_in_w -> bridge reads host_in_r
    host_out_r_fd, host_out_w_fd = os.pipe()
    host_in_r_fd, host_in_w_fd = os.pipe()
    host_out_r = os.fdopen(host_out_r_fd, "rb", buffering=0)
    host_out_w = os.fdopen(host_out_w_fd, "wb", buffering=0)
    host_in_r = os.fdopen(host_in_r_fd, "rb", buffering=0)
    host_in_w = os.fdopen(host_in_w_fd, "wb", buffering=0)

    seen_actions: list[str] = []

    def fake_extension():
        try:
            while True:
                req = bb.read_native_message(host_out_r)
                if req is None:
                    break
                seen_actions.append(req["action"])
                bb.write_native_message(
                    host_in_w,
                    {
                        "id": req["id"],
                        "ok": True,
                        "result": {"echoAction": req["action"], "params": req["params"]},
                    },
                )
        finally:
            host_out_r.close()
            host_in_w.close()

    ext_thread = threading.Thread(target=fake_extension, daemon=True)
    ext_thread.start()

    bridge = bb.BrowserBridge(
        host="127.0.0.1",
        port=0,
        token="test-token-123",
        data_dir=tmp_path,
        in_stream=host_in_r,
        out_stream=host_out_w,
        action_timeout=3.0,
    )
    bridge.start()
    try:
        # Unauthenticated / wrong token rejected with 401
        code, body = _http_json(f"{bridge.base_url}/status")
        assert code == 401
        assert body["ok"] is False

        code, _ = _http_json(f"{bridge.base_url}/status", token="wrong-token")
        assert code == 401

        # Authenticated status
        code, status = _http_json(f"{bridge.base_url}/status", token="test-token-123")
        assert code == 200
        assert status["ok"] is True
        assert status["connected"] is True

        # Dispatch all 5 browser actions
        for action, params in [
            ("list_tabs", {}),
            ("read_page", {"tabId": 7, "maxLength": 1000}),
            ("click_selector", {"selector": "#submit"}),
            ("type_selector", {"selector": "#q", "text": "voxclick"}),
            ("scroll", {"direction": "down", "amount": 300}),
        ]:
            code, resp = _http_json(
                f"{bridge.base_url}/action",
                method="POST",
                token="test-token-123",
                body={"action": action, "params": params},
            )
            assert code == 200
            assert resp["ok"] is True
            assert resp["result"]["echoAction"] == action
            assert resp["result"]["params"] == params

        # Invalid action -> 400
        code, err = _http_json(
            f"{bridge.base_url}/action",
            method="POST",
            token="test-token-123",
            body={"action": "eval_js"},
        )
        assert code == 400
        assert err["ok"] is False

        assert seen_actions == [
            "list_tabs",
            "read_page",
            "click_selector",
            "type_selector",
            "scroll",
        ]
    finally:
        bridge.stop()
        host_out_w.close()
        host_in_r.close()
        ext_thread.join(timeout=2.0)


def test_http_bridge_disconnected_and_timeout(tmp_path: Path):
    # Disconnected bridge -> 503
    disconnected = bb.BrowserBridge(host="127.0.0.1", port=0, token="tok", data_dir=tmp_path)
    disconnected.start()
    try:
        code, body = _http_json(
            f"{disconnected.base_url}/action",
            method="POST",
            token="tok",
            body={"action": "list_tabs"},
        )
        assert code == 503
        assert body["ok"] is False
    finally:
        disconnected.stop()

    # Connected out_stream that never replies -> 504 timeout
    sink = io.BytesIO()
    slow = bb.BrowserBridge(
        host="127.0.0.1",
        port=0,
        token="tok",
        data_dir=tmp_path,
        out_stream=sink,
        action_timeout=0.15,
    )
    slow.start()
    try:
        code, body = _http_json(
            f"{slow.base_url}/action",
            method="POST",
            token="tok",
            body={"action": "list_tabs", "timeout": 0.15},
        )
        assert code == 504
        assert "timed out" in body["error"]
    finally:
        slow.stop()


# --------------------------------------------------------------- CLI & files
def test_cli_browser_bridge_manifest_and_status(tmp_path: Path, capsys):
    out_manifest = tmp_path / "com.voxclick.browser.json"
    rc = cli_main(
        [
            "browser-bridge",
            "manifest",
            "--extension-id",
            "testid1234",
            "--host-path",
            "C:\\voxclick.exe",
            "--output",
            str(out_manifest),
            "--install",
            "--no-registry",
            "--json",
        ]
    )
    assert rc == 0
    captured = json.loads(capsys.readouterr().out)
    assert captured["installed"] == str(out_manifest)
    assert out_manifest.exists()

    bridge = bb.BrowserBridge(host="127.0.0.1", port=0, token="cli-tok", data_dir=tmp_path)
    bridge.start()
    try:
        rc = cli_main(
            [
                "browser-bridge",
                "status",
                "--port",
                str(bridge.port),
                "--token",
                "cli-tok",
                "--json",
            ]
        )
        assert rc == 0
        status = json.loads(capsys.readouterr().out)
        assert status["ok"] is True
        assert status["port"] == bridge.port
    finally:
        bridge.stop()

    # After stop, status reports unavailable (exit 1)
    rc = cli_main(
        [
            "browser-bridge",
            "status",
            "--port",
            str(bridge.port),
            "--token",
            "cli-tok",
            "--json",
        ]
    )
    assert rc == 1
    down = json.loads(capsys.readouterr().out)
    assert down["running"] is False


def test_chrome_extension_files_valid():
    ext_dir = REPO_ROOT / "clients" / "chrome-extension"
    manifest = json.loads((ext_dir / "manifest.json").read_text(encoding="utf-8"))
    assert manifest["manifest_version"] == 3
    assert "nativeMessaging" in manifest["permissions"]
    assert manifest["background"]["service_worker"] == "background.js"

    bg = (ext_dir / "background.js").read_text(encoding="utf-8")
    content = (ext_dir / "content.js").read_text(encoding="utf-8")
    assert bb.NATIVE_HOST_NAME in bg
    for action in ("list_tabs", "read_page", "click_selector", "type_selector", "scroll"):
        assert action in bg
    for action in ("read_page", "click_selector", "type_selector", "scroll"):
        assert action in content
