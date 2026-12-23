"""WebSocket sessions and an owner-only local control channel.

POSIX uses a unix socket in ~/.voxclick (0700). Windows has no asyncio unix
server, so there the control channel is a loopback TCP port; its port and a
random per-run token go to ~/.voxclick/control-<port>.json, protected by the
user profile's ACLs, and every request must carry that token.
"""

import asyncio
import hmac
import json
import logging
import os
import secrets
import struct
import sys
import tempfile
from pathlib import Path

from websockets.asyncio.server import serve as listen
from websockets.datastructures import Headers
from websockets.exceptions import ConnectionClosed, InvalidMessage, InvalidUpgrade
from websockets.http11 import Response

from .dispatch import DryRunOnly, MissingKey
from .session import Session


def socket_path(port):
    from ..identity import data_dir

    directory = data_dir()
    if sys.platform == "win32":
        directory.mkdir(parents=True, exist_ok=True)
        return directory / f"control-{port}.json"
    directory.mkdir(mode=0o700, exist_ok=True)
    info = directory.stat()
    if info.st_uid == os.getuid() and info.st_mode & 0o077 and not info.st_mode & 0o022:
        # Made earlier under the default umask: others could read it but never
        # write to it, so nothing can have been planted and tightening is safe.
        directory.chmod(0o700)
        info = directory.stat()
    if info.st_uid != os.getuid() or info.st_mode & 0o077:
        raise PermissionError("~/.voxclick must be private (0700)")
    return directory / f"control-{port}.sock"


class Hub:
    def __init__(self, cfg, *, host="127.0.0.1", port=0):
        self.cfg = cfg
        self.sessions = set()
        from .phone import PhoneHub

        self.phone = PhoneHub(
            getattr(cfg, "data_dir", "") or None,
            token=getattr(cfg, "phone_token", ""),
            host=host,
            port=port,
            lan_port=getattr(cfg, "phone_port", 0) or 0,
        )
        self.phone.session_getter = self._phone_session

    def _phone_session(self):
        if len(self.sessions) == 1:
            return next(iter(self.sessions))
        return None

    async def websocket(self, ws):
        if ws.request.path.startswith("/phone/session"):
            await self.phone.websocket(ws)
            return
        if ws.request.path != "/v1/session":
            await ws.close(1008, "expected /v1/session")
            return
        s = Session(self.cfg, ws)
        try:
            async with asyncio.timeout(10):
                raw = await ws.recv()
            if not isinstance(raw, str):
                raise ValueError
            first = json.loads(raw)
            if not isinstance(first["data"], dict):
                raise ValueError
            if first["type"] != "session.create":
                raise ValueError
            await s.create(first["data"])
            self.sessions.add(s)
            async for msg in ws:
                try:
                    await s.receive(msg)
                except DryRunOnly as exc:
                    await s.emit("error", code="dry_run_only", message=str(exc))
                except MissingKey as exc:
                    await s.emit("error", code="missing_key", message=str(exc))
                except (
                    ValueError,
                    TypeError,
                    KeyError,
                    AttributeError,
                    RecursionError,
                    OverflowError,
                    SyntaxError,
                    struct.error,
                    OSError,
                ):
                    await s.emit(
                        "error",
                        code="bad_event",
                        message="Invalid event or busy session",
                    )
        except (ValueError, TypeError, KeyError, IndexError, RecursionError, TimeoutError):
            await ws.close(1008, "invalid session.create or missing consent")
        except ConnectionClosed:
            pass
        finally:
            self.sessions.discard(s)
            await s.close()

    async def control(self, reader, writer, *, token=None):
        try:
            async with asyncio.timeout(5):
                line = await reader.readline()
            req = json.loads(line)
            if token is not None:  # Windows loopback port: anyone local can connect
                presented = req.pop("token", None) if isinstance(req, dict) else None
                if not isinstance(presented, str) or not hmac.compare_digest(presented, token):
                    raise ValueError("unauthorized")
            if isinstance(req, dict) and req.get("op") == "ping":
                result = {"value": {"app": "voxclick", "pid": os.getpid()}}
            elif not self.sessions:
                result = {"offline": True}
            elif len(self.sessions) > 1:
                raise ValueError("connect only one app for MCP control")
            else:
                result = {"value": await next(iter(self.sessions)).call(**req)}
        except ValueError as exc:
            result = {"error": str(exc)}
        except Exception:
            result = {"error": "control request failed"}
        try:
            writer.write(json.dumps(result).encode() + b"\n")
            await writer.drain()
        finally:
            writer.close()


class _WindowsControl:
    """Loopback control server plus its endpoint file, removed on exit."""

    def __init__(self, server, path):
        self.server = server
        self.path = path

    async def __aenter__(self):
        return self

    async def __aexit__(self, *exc):
        self.path.unlink(missing_ok=True)
        self.server.close()
        await self.server.wait_closed()
        return False


async def _start_windows_control(hub, path):
    token = secrets.token_hex(32)
    server = await asyncio.start_server(lambda r, w: hub.control(r, w, token=token), "127.0.0.1", 0, limit=256 << 10)
    path = Path(path)
    tmp = None
    try:
        fd, name = tempfile.mkstemp(dir=str(path.parent), prefix=path.name + ".", suffix=".tmp")
        tmp = Path(name)
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            fh.write(json.dumps({"port": server.sockets[0].getsockname()[1], "token": token, "pid": os.getpid()}))
        os.replace(tmp, path)
    except BaseException:
        if tmp is not None:
            tmp.unlink(missing_ok=True)
        server.close()
        await server.wait_closed()
        raise
    return _WindowsControl(server, path)


class _ProbeFilter(logging.Filter):
    """Drop websockets' "opening handshake failed" traceback when the peer was
    only checking the port: the macOS app connects and closes to see whether a
    brain is listening, and plain HTTP clients send `Connection: close`. Any
    other handshake failure keeps its traceback."""

    def filter(self, record: logging.LogRecord) -> bool:
        if record.getMessage() != "opening handshake failed" or not record.exc_info:
            return True
        exc = record.exc_info[1]
        probe = isinstance(exc, InvalidUpgrade) or (
            isinstance(exc, InvalidMessage) and isinstance(exc.__cause__, EOFError)
        )
        return not probe


def ws_logger() -> logging.Logger:
    log = logging.getLogger("voxclick.server.ws")
    if not any(isinstance(f, _ProbeFilter) for f in log.filters):
        log.addFilter(_ProbeFilter())
    return log


async def serve(host, port, cfg):
    hub = Hub(cfg, host=host, port=port)
    path = socket_path(port)
    watchdog = _install_watchdog(cfg)
    try:
        async with listen(
            hub.websocket,
            host,
            port,
            max_size=8 << 20,
            origins=[None],
            logger=ws_logger(),
            process_request=hub.phone.http,
        ) as server:
            if not port:
                hub.phone.port = server.sockets[0].getsockname()[1]
            async with _phone_lan_listener(hub, cfg):
                if sys.platform == "win32":
                    control = await _start_windows_control(hub, path)
                else:
                    control = await asyncio.start_unix_server(hub.control, path)
                async with control:
                    await asyncio.Future()
    finally:
        if watchdog is not None:
            watchdog.stop()


class _NullListener:
    async def __aenter__(self):
        return self

    async def __aexit__(self, *exc):
        return False


def _phone_lan_listener(hub, cfg):
    """A second listener on all interfaces that serves the phone routes only.

    The app protocol (/v1/session) stays loopback-only: only `/phone/*` HTTP
    and the `/phone/session` WebSocket answer on the LAN port, both token-gated.
    Off unless phone_port (config or VOXCLICK_PHONE_PORT) is set."""
    lan_port = getattr(cfg, "phone_port", 0) or 0
    if not lan_port:
        return _NullListener()
    phone = hub.phone

    async def handler(ws):
        # hub.phone.websocket closes anything but /phone/session with 1008.
        await phone.websocket(ws)

    def only_phone_routes(connection, request):
        """The LAN listener has no app path at all: a non-phone request never
        reaches a WebSocket handler, it gets a bare 404."""
        if request.path.startswith("/phone/"):
            return phone.http(connection, request)
        upgrade = (request.headers.get("Upgrade") or "").lower()
        if upgrade == "websocket":
            return None  # the handler closes it with 1008 (not /phone/session)
        return Response(404, "Not Found", Headers({"Content-Type": "text/plain"}), b"not found")

    return listen(
        handler,
        "0.0.0.0",
        lan_port,
        max_size=1 << 20,
        origins=[None],
        logger=ws_logger(),
        process_request=only_phone_routes,
    )


def _install_watchdog(cfg):
    """A frozen loop would answer no voice, no stop and no write while the port
    still accepts connections. Dump stacks and exit so a supervisor restarts
    (src/voxclick/watchdog.py). VOXCLICK_WATCHDOG=0 (or legacy VOXCLICK_WATCHDOG) turns it off."""
    watchdog = os.environ.get("VOXCLICK_WATCHDOG") if "VOXCLICK_WATCHDOG" in os.environ else os.environ.get("VOXCLICK_WATCHDOG", "1")
    if watchdog == "0":
        return None
    data_dir = getattr(cfg, "data_dir", "")
    if not data_dir:
        return None
    try:
        from ..watchdog import install

        return install(asyncio.get_running_loop(), data_dir)
    except Exception:
        return None
