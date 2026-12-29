"""Chrome Native Messaging host and loopback HTTP bridge for VoxClick."""

from __future__ import annotations

import hmac
import ipaddress
import json
import os
import secrets
import struct
import sys
import threading
import urllib.error
import urllib.request
import uuid
from dataclasses import dataclass, field
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any, BinaryIO

from . import identity

NATIVE_HOST_NAME = "com.voxclick.browser"
DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 62223
MAX_HOST_TO_BROWSER_BYTES = 1024 * 1024
MAX_BROWSER_TO_HOST_BYTES = 64 * 1024 * 1024
SUPPORTED_ACTIONS = (
    "list_tabs",
    "open_tab",
    "focus_tab",
    "navigate",
    "read_page",
    "click_selector",
    "type_selector",
    "select_option",
    "scroll",
    "extract",
    "screenshot",
    "ping",
)


def is_loopback_host(host: str) -> bool:
    """Return True if host resolves to a loopback literal or localhost."""
    cleaned = (host or "").strip().lower()
    if cleaned in {"localhost", "127.0.0.1", "::1"} or cleaned.endswith(".localhost"):
        return True
    try:
        return ipaddress.ip_address(cleaned).is_loopback
    except ValueError:
        return False


def _read_exact(stream: BinaryIO, size: int) -> bytes:
    chunks: list[bytes] = []
    remaining = size
    while remaining > 0:
        chunk = stream.read(remaining)
        if not chunk:
            break
        chunks.append(chunk)
        remaining -= len(chunk)
    return b"".join(chunks)


def read_native_message(stream: BinaryIO) -> dict[str, Any] | None:
    """Read one Chrome Native Messaging frame (4-byte uint32 LE length + UTF-8 JSON).

    Returns None on clean EOF. Raises ValueError on malformed framing or JSON.
    """
    header = _read_exact(stream, 4)
    if not header:
        return None
    if len(header) < 4:
        raise ValueError("truncated native message header")

    (length,) = struct.unpack("<I", header)
    if length == 0:
        raise ValueError("empty native message payload")
    if length > MAX_BROWSER_TO_HOST_BYTES:
        raise ValueError(f"native message too large: {length} bytes")

    payload = _read_exact(stream, length)
    if len(payload) < length:
        raise ValueError(f"truncated native message payload: expected {length}, got {len(payload)}")

    try:
        decoded = json.loads(payload.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise ValueError(f"invalid native message JSON: {exc}") from exc

    if not isinstance(decoded, dict):
        raise ValueError("native message must be a JSON object")
    return decoded


def write_native_message(stream: BinaryIO, message: dict[str, Any]) -> None:
    """Write one Chrome Native Messaging frame (4-byte uint32 LE length + UTF-8 JSON)."""
    if not isinstance(message, dict):
        raise TypeError("native message must be a dict")
    payload = json.dumps(message, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    if len(payload) > MAX_HOST_TO_BROWSER_BYTES:
        raise ValueError(f"native message exceeds 1 MiB host limit: {len(payload)} bytes")
    stream.write(struct.pack("<I", len(payload)) + payload)
    stream.flush()


def token_path(data_dir: str | Path | None = None) -> Path:
    base = Path(data_dir) if data_dir is not None else identity.data_dir()
    return base / "browser-bridge-token"


def load_or_create_token(data_dir: str | Path | None = None) -> str:
    """Load the persisted bearer token or generate a new one."""
    path = token_path(data_dir)
    if path.exists():
        existing = path.read_text(encoding="utf-8").strip()
        if existing:
            return existing
    path.parent.mkdir(parents=True, exist_ok=True)
    token = secrets.token_urlsafe(32)
    path.write_text(token, encoding="utf-8")
    if os.name != "nt":
        try:
            os.chmod(path, 0o600)
        except OSError:
            pass
    return token


def _normalize_extension_id(extension_id: str) -> str:
    cleaned = (extension_id or "").strip()
    if cleaned.startswith("chrome-extension://"):
        cleaned = cleaned[len("chrome-extension://") :]
    cleaned = cleaned.strip("/")
    if not cleaned:
        raise ValueError("extension_id must not be empty")
    return cleaned


def native_host_manifest(extension_id: str, host_path: str | Path) -> dict[str, Any]:
    """Build the Chrome Native Messaging host manifest dictionary."""
    clean_id = _normalize_extension_id(extension_id)
    host_str = str(host_path or "").strip()
    if not host_str:
        raise ValueError("host_path must not be empty")
    return {
        "name": NATIVE_HOST_NAME,
        "description": "VoxClick Chrome Browser Bridge Native Messaging Host",
        "path": host_str,
        "type": "stdio",
        "allowed_origins": [f"chrome-extension://{clean_id}/"],
    }


def default_manifest_path(data_dir: str | Path | None = None) -> Path:
    """Return the platform-appropriate default path for the native host manifest."""
    if sys.platform == "win32":
        base = Path(data_dir) if data_dir is not None else identity.data_dir()
        return base / f"{NATIVE_HOST_NAME}.json"
    if sys.platform == "darwin":
        return (
            Path.home()
            / "Library"
            / "Application Support"
            / "Google"
            / "Chrome"
            / "NativeMessagingHosts"
            / f"{NATIVE_HOST_NAME}.json"
        )
    return (
        Path.home()
        / ".config"
        / "google-chrome"
        / "NativeMessagingHosts"
        / f"{NATIVE_HOST_NAME}.json"
    )


def _register_windows_native_host(manifest_file: Path) -> None:
    import winreg

    key_path = rf"Software\Google\Chrome\NativeMessagingHosts\{NATIVE_HOST_NAME}"
    with winreg.CreateKeyEx(winreg.HKEY_CURRENT_USER, key_path, 0, winreg.KEY_SET_VALUE) as key:
        winreg.SetValueEx(key, "", 0, winreg.REG_SZ, str(manifest_file.resolve()))


def install_native_host_manifest(
    extension_id: str,
    host_path: str | Path,
    *,
    manifest_path: str | Path | None = None,
    data_dir: str | Path | None = None,
    register_windows_registry: bool = True,
) -> Path:
    """Write the Native Messaging manifest JSON and register it on Windows HKCU."""
    target = Path(manifest_path) if manifest_path is not None else default_manifest_path(data_dir)
    target.parent.mkdir(parents=True, exist_ok=True)
    manifest = native_host_manifest(extension_id, host_path)
    target.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    if sys.platform == "win32" and register_windows_registry:
        _register_windows_native_host(target)
    return target


@dataclass
class _PendingCall:
    event: threading.Event = field(default_factory=threading.Event)
    response: dict[str, Any] | None = None


class _BridgeHTTPServer(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True

    def __init__(self, server_address: tuple[str, int], handler_cls: type[BaseHTTPRequestHandler], bridge: "BrowserBridge"):
        self.bridge = bridge
        super().__init__(server_address, handler_cls)


class _BridgeRequestHandler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, format: str, *args: Any) -> None:  # noqa: A002
        return

    def _send_json(self, status: int, payload: dict[str, Any]) -> None:
        body = json.dumps(payload, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def _authorized(self) -> bool:
        auth = self.headers.get("Authorization", "")
        prefix = "Bearer "
        if not auth.startswith(prefix):
            return False
        provided = auth[len(prefix) :].strip()
        expected = self.server.bridge.token  # type: ignore[attr-defined]
        return bool(provided) and hmac.compare_digest(provided, expected)

    def do_GET(self) -> None:  # noqa: N802
        if not self._authorized():
            self._send_json(HTTPStatus.UNAUTHORIZED, {"ok": False, "error": "unauthorized"})
            return
        path = self.path.split("?", 1)[0]
        if path in {"/status", "/health"}:
            bridge: BrowserBridge = self.server.bridge  # type: ignore[attr-defined]
            self._send_json(
                HTTPStatus.OK,
                {
                    "ok": True,
                    "connected": bridge.connected,
                    "host": bridge.host,
                    "port": bridge.port,
                    "actions": list(SUPPORTED_ACTIONS),
                },
            )
            return
        self._send_json(HTTPStatus.NOT_FOUND, {"ok": False, "error": "not found"})

    def do_POST(self) -> None:  # noqa: N802
        if not self._authorized():
            self._send_json(HTTPStatus.UNAUTHORIZED, {"ok": False, "error": "unauthorized"})
            return
        path = self.path.split("?", 1)[0]
        if path != "/action":
            self._send_json(HTTPStatus.NOT_FOUND, {"ok": False, "error": "not found"})
            return

        try:
            length = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            self._send_json(HTTPStatus.BAD_REQUEST, {"ok": False, "error": "invalid Content-Length"})
            return
        if length <= 0 or length > MAX_HOST_TO_BROWSER_BYTES:
            self._send_json(HTTPStatus.BAD_REQUEST, {"ok": False, "error": "invalid request body size"})
            return

        raw = self.rfile.read(length)
        try:
            req = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError):
            self._send_json(HTTPStatus.BAD_REQUEST, {"ok": False, "error": "invalid JSON"})
            return

        if not isinstance(req, dict):
            self._send_json(HTTPStatus.BAD_REQUEST, {"ok": False, "error": "body must be a JSON object"})
            return

        action = str(req.get("action") or "").strip()
        if action not in SUPPORTED_ACTIONS:
            self._send_json(
                HTTPStatus.BAD_REQUEST,
                {"ok": False, "error": f"unsupported action: {action or '<empty>'}"},
            )
            return

        params = req.get("params")
        if params is None:
            params = {}
        if not isinstance(params, dict):
            self._send_json(HTTPStatus.BAD_REQUEST, {"ok": False, "error": "params must be an object"})
            return

        timeout = req.get("timeout")
        bridge: BrowserBridge = self.server.bridge  # type: ignore[attr-defined]
        try:
            reply = bridge.dispatch_action(
                action,
                params,
                timeout=float(timeout) if timeout is not None else None,
            )
        except ConnectionError as exc:
            self._send_json(HTTPStatus.SERVICE_UNAVAILABLE, {"ok": False, "error": str(exc)})
            return
        except TimeoutError as exc:
            self._send_json(HTTPStatus.GATEWAY_TIMEOUT, {"ok": False, "error": str(exc)})
            return
        except ValueError as exc:
            self._send_json(HTTPStatus.BAD_REQUEST, {"ok": False, "error": str(exc)})
            return

        self._send_json(HTTPStatus.OK, reply)


class BrowserBridge:
    """Loopback HTTP server bridging requests to Chrome Native Messaging stdio."""

    def __init__(
        self,
        *,
        host: str = DEFAULT_HOST,
        port: int = DEFAULT_PORT,
        token: str | None = None,
        data_dir: str | Path | None = None,
        in_stream: BinaryIO | None = None,
        out_stream: BinaryIO | None = None,
        action_timeout: float = 15.0,
    ) -> None:
        if not is_loopback_host(host):
            raise ValueError(f"browser bridge must bind to loopback, got {host!r}")
        self.host = host
        self.port = int(port)
        self.token = token if token is not None else load_or_create_token(data_dir)
        self.in_stream = in_stream
        self.out_stream = out_stream
        self.action_timeout = float(action_timeout)

        self._lock = threading.Lock()
        self._write_lock = threading.Lock()
        self._pending: dict[str, _PendingCall] = {}
        self._connected = out_stream is not None
        self._server: _BridgeHTTPServer | None = None
        self._http_thread: threading.Thread | None = None
        self._reader_thread: threading.Thread | None = None

    @property
    def connected(self) -> bool:
        with self._lock:
            return self._connected and self.out_stream is not None

    @property
    def base_url(self) -> str:
        return f"http://{self.host}:{self.port}"

    def start(self) -> None:
        if self._server is not None:
            return
        self._server = _BridgeHTTPServer((self.host, self.port), _BridgeRequestHandler, self)
        self.port = int(self._server.server_address[1])
        self._http_thread = threading.Thread(
            target=self._server.serve_forever,
            name="voxclick-browser-bridge-http",
            daemon=True,
        )
        self._http_thread.start()

        if self.in_stream is not None:
            self._reader_thread = threading.Thread(
                target=self.pump_native_input,
                args=(self.in_stream,),
                name="voxclick-browser-bridge-stdio",
                daemon=True,
            )
            self._reader_thread.start()

    def stop(self) -> None:
        self._mark_disconnected("bridge stopped")
        if self._server is not None:
            self._server.shutdown()
            self._server.server_close()
            self._server = None
        if self._http_thread is not None:
            self._http_thread.join(timeout=2.0)
            self._http_thread = None

    def wait_for_disconnect(self, timeout: float | None = None) -> bool:
        if self._reader_thread is None:
            return True
        self._reader_thread.join(timeout=timeout)
        return not self._reader_thread.is_alive()

    def _mark_disconnected(self, reason: str) -> None:
        with self._lock:
            self._connected = False
            pending = list(self._pending.values())
            self._pending.clear()
        for call in pending:
            call.response = {"ok": False, "error": reason}
            call.event.set()

    def handle_native_reply(self, message: dict[str, Any]) -> None:
        req_id = message.get("id")
        if not isinstance(req_id, str):
            return
        with self._lock:
            call = self._pending.pop(req_id, None)
        if call is not None:
            call.response = message
            call.event.set()

    def pump_native_input(self, stream: BinaryIO) -> None:
        try:
            while True:
                msg = read_native_message(stream)
                if msg is None:
                    break
                self.handle_native_reply(msg)
        except Exception as exc:
            self._mark_disconnected(f"native stream error: {exc}")
            return
        self._mark_disconnected("native stream closed")

    def dispatch_action(
        self,
        action: str,
        params: dict[str, Any] | None = None,
        *,
        timeout: float | None = None,
    ) -> dict[str, Any]:
        if action not in SUPPORTED_ACTIONS:
            raise ValueError(f"unsupported action: {action}")
        if not self.connected or self.out_stream is None:
            raise ConnectionError("Chrome extension is not connected")

        req_id = uuid.uuid4().hex
        call = _PendingCall()
        with self._lock:
            self._pending[req_id] = call

        try:
            with self._write_lock:
                write_native_message(
                    self.out_stream,
                    {"id": req_id, "action": action, "params": params or {}},
                )
        except Exception as exc:
            with self._lock:
                self._pending.pop(req_id, None)
            self._mark_disconnected(f"native write failed: {exc}")
            raise ConnectionError(f"native write failed: {exc}") from exc

        wait_s = self.action_timeout if timeout is None else max(0.1, float(timeout))
        if not call.event.wait(wait_s):
            with self._lock:
                self._pending.pop(req_id, None)
            raise TimeoutError(f"timed out waiting for extension reply to {action}")

        return call.response or {"ok": False, "error": "empty extension reply"}


def query_bridge_status(
    *,
    host: str = DEFAULT_HOST,
    port: int = DEFAULT_PORT,
    token: str | None = None,
    data_dir: str | Path | None = None,
    timeout: float = 2.0,
) -> dict[str, Any]:
    """Query a running BrowserBridge HTTP server's /status endpoint."""
    if not is_loopback_host(host):
        raise ValueError(f"browser bridge host must be loopback, got {host!r}")
    resolved_token = token if token is not None else load_or_create_token(data_dir)
    url = f"http://{host}:{int(port)}/status"
    req = urllib.request.Request(
        url,
        headers={"Authorization": f"Bearer {resolved_token}"},
        method="GET",
    )
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            body = json.loads(resp.read().decode("utf-8"))
            if isinstance(body, dict):
                body.setdefault("running", True)
                return body
            return {"ok": False, "running": False, "error": "invalid status payload"}
    except urllib.error.HTTPError as exc:
        return {"ok": False, "running": True, "http_status": exc.code, "error": f"HTTP {exc.code}"}
    except Exception as exc:
        return {"ok": False, "running": False, "error": str(exc)}


def run_native_host(
    *,
    host: str = DEFAULT_HOST,
    port: int = DEFAULT_PORT,
    token: str | None = None,
    data_dir: str | Path | None = None,
    in_stream: BinaryIO | None = None,
    out_stream: BinaryIO | None = None,
) -> int:
    """Run the Native Messaging host + loopback HTTP bridge until stdin closes."""
    bridge = BrowserBridge(
        host=host,
        port=port,
        token=token,
        data_dir=data_dir,
        in_stream=in_stream or sys.stdin.buffer,
        out_stream=out_stream or sys.stdout.buffer,
    )
    bridge.start()
    try:
        bridge.wait_for_disconnect()
    finally:
        bridge.stop()
    return 0
