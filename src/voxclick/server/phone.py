"""Phone companion hub (S4-1): the brain's LAN endpoint for the paired Android app.

The brain's listener already speaks WebSocket for the desktop app. The phone
uses the same port for two things:

- plain HTTP GET routes with query parameters (`/phone/health`, `/phone/pair`,
  `/phone/poll`, `/phone/result`, `/phone/outcome`, `/phone/command`,
  `/phone/history`, `/phone/messages`, `/phone/request`) — used by the phone
  when it is not holding a WebSocket open, and by the PC to read a command's
  outcome. GET only: the websockets server rejects POST before routing
  reaches us;
- a WebSocket at `/phone/session` the app holds open to receive commands
  immediately and report results without polling.

Everything except `/phone/health` needs the pairing token, in the
`token` query parameter or in `X-VoxClick-Token` / `Authorization: Bearer`.
The comparison is constant-time and a missing or wrong token is a bare 401.
The token lives in `<data_dir>/phone.json` (owner-only, generated on first
use) unless config or `VOXCLICK_PHONE_TOKEN` sets it.

A command from the PC (`open_app`, `open_url`, `share`, `notify`, `command`)
is queued for the phone and its result comes back through `/phone/result` or
a `phone.result` WebSocket message, resolving whoever is waiting on it so the
PC can say "opened" or report the phone's error.

A request typed or spoken on the phone goes through the brain's own
`Session.start` as a user turn, so it lands in `turns.jsonl` and the task list
exactly like a desktop request. Sensitive actions (anything that sends, buys,
deletes, messages or shares) are never queued from the PC without
`confirm=True`; the phone itself also asks before it shares.
"""

from __future__ import annotations

import asyncio
import hmac
import json
import os
import re
import secrets
import socket
import sys
import time
import uuid
from pathlib import Path
from typing import Any
from urllib.parse import parse_qs, urlsplit

from websockets.datastructures import Headers
from websockets.exceptions import ConnectionClosed
from websockets.http11 import Response

STATE_FILE = "phone.json"
ACTIONS = ("open_app", "open_url", "share", "notify", "command")
SENSITIVE = re.compile(
    r"\b(?:send|share|forward|message|whatsapp|sms|text|email|mail|call|dial|pay|buy|order|purchase|checkout|"
    r"delete|remove|transfer|book|tweet|post|reply|publish)\b",
    re.I,
)
# A voice command that reaches the phone from the PC is the user's own
# request, but these are asked on the PC before they leave it (they touch
# other people or money). `confirm=True` is the explicit yes.
COMMAND_TTL_S = 10 * 60
RESULT_TTL_S = 10 * 60
HISTORY_MAX = 100
LOOPBACK = {"127.0.0.1", "localhost", "::1"}


def lan_ip() -> str:
    """The address this machine has on the LAN (no packet is sent)."""
    try:
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            sock.connect(("10.255.255.255", 1))
            return sock.getsockname()[0]
        finally:
            sock.close()
    except OSError:
        return "127.0.0.1"


def pair_url(base: str, token: str, name: str = "") -> str:
    """What the QR code holds: the brain's LAN address and the token."""
    url = base.rstrip("/") + "/phone/pair?token=" + token
    return url + "&name=" + name if name else url


def is_sensitive(text: str) -> bool:
    return bool(SENSITIVE.search(text or ""))


def _safe(name: str) -> bool:
    """A short printable name from the phone (model or label), never a path."""
    return isinstance(name, str) and 1 <= len(name) <= 64 and all(32 <= ord(c) < 127 for c in name)


class PhoneHub:
    """Queued PC -> phone commands, phone -> PC requests and recent history."""

    def __init__(
        self,
        data_dir: str | Path | None,
        *,
        token: str = "",
        name: str = "",
        host: str = "127.0.0.1",
        port: int = 0,
        lan_port: int = 0,
    ) -> None:
        self.data_dir = Path(data_dir) if data_dir else None
        self._token = token.strip()
        self._name = name or socket.gethostname()
        self.host = host
        self.port = int(port or 0)
        # The LAN listener the phone reaches (0 = Wi-Fi off, loopback only).
        self.lan_port = int(lan_port or 0)
        self.path = (self.data_dir / STATE_FILE) if self.data_dir is not None else None
        self.commands: dict[str, dict[str, Any]] = {}
        self.results: dict[str, dict[str, Any]] = {}
        self.history: list[dict[str, Any]] = []
        self.pending: dict[str, tuple[asyncio.Future, asyncio.AbstractEventLoop]] = {}
        self.phones: set[str] = set()  # names of phones holding a WebSocket open
        self.session_getter = None  # callable() -> current Session | None
        self.last_seen: dict[str, float] = {}

    # ---------------------------------------------------------------- token
    @property
    def token(self) -> str:
        if self._token:
            return self._token
        if self.path is not None:
            try:
                data = json.loads(self.path.read_text(encoding="utf-8"))
                found = data.get("token") if isinstance(data, dict) else None
                if isinstance(found, str) and len(found) >= 16:
                    self._token = found
                    return self._token
            except (OSError, ValueError):
                pass
            self._token = secrets.token_urlsafe(24)
            self._save()
        else:
            self._token = secrets.token_urlsafe(24)
        return self._token

    def _save(self) -> None:
        if self.path is None:
            return
        try:
            self.path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
            fd = os.open(self.path, os.O_CREAT | os.O_WRONLY | os.O_TRUNC, 0o600)
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump({"token": self._token, "name": self._name}, fh)
            if sys.platform != "win32":
                os.chmod(self.path, 0o600)
        except OSError:
            pass  # still usable for this run: the token is in memory

    def rotate_token(self) -> str:
        """Forget the paired phone(s): a new token, as if never paired."""
        self._token = secrets.token_urlsafe(24)
        self.phones.clear()
        self._save()
        return self._token

    def authorized(self, headers, query: dict[str, list[str]] | None = None) -> bool:
        given = headers.get("X-VoxClick-Token") or headers.get("x-voxclick-token") or ""
        if not given:
            auth = headers.get("Authorization") or headers.get("authorization") or ""
            if auth.lower().startswith("bearer "):
                given = auth[7:].strip()
        if not given and query:
            given = (query.get("token") or [""])[0]
        if not isinstance(given, str) or not given:
            return False
        return hmac.compare_digest(given.encode("utf-8"), self.token.encode("utf-8"))

    # ------------------------------------------------------------ addresses
    def base_url(self) -> str:
        """The address the phone should use. With Wi-Fi on that is the LAN
        listener; without it this is the loopback listener's own address,
        which only this machine can reach (tests, same-machine checks)."""
        if self.lan_port:
            return f"http://{lan_ip()}:{self.lan_port}"
        host = self.host
        if host in LOOPBACK or host in ("0.0.0.0", "::"):
            host = lan_ip()
        return f"http://{host}:{self.port}"

    def pair_payload(self) -> dict[str, Any]:
        url = pair_url(self.base_url(), self.token, self._name)
        return {
            "base": self.base_url(),
            "token": self.token,
            "name": self._name,
            "url": url,
            "reachable": bool(self.lan_port),
            "qr": qr_matrix(url),
        }

    # ----------------------------------------------------------- PC -> phone
    def online(self) -> bool:
        now = time.time()
        return bool(self.phones) or any(now - t < 45 for t in self.last_seen.values())

    def queue_command(
        self, action: str, target: str = "", *, raw: str = "", confirm: bool = False, by: str = "pc"
    ) -> dict[str, Any]:
        """Queue a command for the phone. Returns the command record."""
        if action not in ACTIONS:
            raise ValueError(f"unknown action {action!r}")
        target = " ".join(str(target or "").split())[:300]
        if not target:
            raise ValueError("empty target")
        if is_sensitive(f"{action} {target}") and not confirm:
            raise PermissionError("needs confirmation on the PC before it is sent to the phone")
        command = {
            "id": "ph_" + uuid.uuid4().hex[:16],
            "action": action,
            "target": target,
            "raw": (raw or target)[:300],
            "by": by,
            "created": time.time(),
            "status": "queued",
            "result": None,
            "error": "",
            "finished": None,
        }
        self.commands[command["id"]] = command
        self._trim()
        return command

    def poll(self, phone: str) -> list[dict[str, Any]]:
        """Commands waiting for the phone; each is handed out once and marked
        delivered. A command the phone never answers is not re-delivered on
        its own: the phone's own offline queue asks again when it reconnects."""
        now = time.time()
        if _safe(phone):
            self.last_seen[phone] = now
        out = []
        for cmd in self.commands.values():
            if cmd["status"] == "queued" and now - cmd["created"] < COMMAND_TTL_S:
                cmd["status"] = "delivered"
                cmd["delivered"] = now
                out.append(dict(id=cmd["id"], action=cmd["action"], target=cmd["target"], raw=cmd["raw"]))
        return out

    def deliver_result(self, msg: dict[str, Any]) -> dict[str, Any] | None:
        """Record the phone's report for a command; resolves anyone waiting
        on it. Returns the updated command (or None for an unknown id)."""
        cid = msg.get("id")
        cmd = self.commands.get(cid) if isinstance(cid, str) else None
        if cmd is None:
            return None
        ok = msg.get("ok") is True
        error = str(msg.get("error") or "")[:300]
        detail = str(msg.get("detail") or msg.get("result") or "")[:300]
        cmd.update(status="done" if ok else "failed", result=detail if ok else "", error=error, finished=time.time())
        self.results[cid] = dict(ok=ok, error=error, detail=detail, id=cid, finished=cmd["finished"])
        waiter = self.pending.pop(cid, None)
        if waiter is not None:
            fut, loop = waiter
            try:
                loop.call_soon_threadsafe(lambda f=fut, v=dict(self.results[cid]): f.done() or f.set_result(v))
            except RuntimeError:
                pass
        self._trim()
        return cmd

    def wait_result(self, command_id: str, timeout: float = 12.0) -> dict[str, Any] | None:
        """Block until the phone answers `command_id` or the timeout passes."""
        if command_id in self.results:
            return self.results[command_id]
        deadline = time.monotonic() + max(0.0, timeout)
        while time.monotonic() < deadline:
            if command_id in self.results:
                return self.results[command_id]
            time.sleep(0.05)
        cmd = self.commands.get(command_id)
        return None if cmd is None else dict(ok=False, error=cmd["error"] or "the phone did not answer", id=command_id)

    def create_future(self, command_id: str, loop: asyncio.AbstractEventLoop) -> asyncio.Future:
        fut = loop.create_future()
        self.pending[command_id] = (fut, loop)
        return fut

    def describe(self, command_id: str) -> dict[str, Any] | None:
        cmd = self.commands.get(command_id)
        if cmd is None:
            return None
        return dict(
            id=cmd["id"],
            status=cmd["status"],
            ok=cmd["status"] == "done",
            error=cmd["error"],
            result=cmd["result"],
        )

    # ----------------------------------------------------------- phone -> PC
    def add_history(self, entry: dict[str, Any]) -> dict[str, Any]:
        row = dict(
            id="h_" + uuid.uuid4().hex[:12],
            **{"from": "phone"},
            text=str(entry.get("text") or "")[:500],
            route=str(entry.get("route") or "phone")[:40],
            status=str(entry.get("status") or "queued")[:20],
            reply=str(entry.get("reply") or "")[:600],
            error=str(entry.get("error") or "")[:300],
            t=float(entry.get("t") or time.time()),
        )
        self.history.append(row)
        del self.history[:-HISTORY_MAX]
        return row

    def history_rows(self, limit: int = 20) -> list[dict[str, Any]]:
        return [dict(r) for r in self.history[-max(1, limit) :]][::-1]

    def update_history(self, entry_id: str, **fields: Any) -> None:
        for row in self.history:
            if row["id"] == entry_id:
                row.update({k: v for k, v in fields.items() if v is not None})
                return

    def _trim(self) -> None:
        now = time.time()
        for key in list(self.commands):
            cmd = self.commands[key]
            age = now - (cmd.get("finished") or cmd.get("created") or now)
            if age > RESULT_TTL_S:
                self.commands.pop(key, None)
        for key in list(self.results):
            if now - (self.results[key].get("finished") or now) > RESULT_TTL_S:
                self.results.pop(key, None)

    # ------------------------------------------------------------ HTTP side
    def http(self, connection, request) -> Response | None:
        """`process_request` for the brain's listener: a Response for `/phone/*`
        HTTP GET routes, None for WebSocket upgrades (the `/phone/session`
        upgrade and every other path) so the handlers run."""
        path = urlsplit(request.path)
        if path.path == "/phone/session":
            return None
        if not path.path.startswith("/phone/"):
            return None
        if getattr(request, "method", "GET") != "GET":
            return self._json(405, {"ok": False, "error": "method not allowed"})
        return self._http_route(path.path, parse_qs(path.query), request.headers)

    def _json(self, status: int, body: dict[str, Any], *, headers: dict[str, str] | None = None) -> Response:
        all_headers = {"Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store"}
        if headers:
            all_headers.update(headers)
        return Response(status, _reason(status), Headers(all_headers), json.dumps(body).encode("utf-8"))

    def _http_route(self, route: str, query: dict[str, list[str]], headers) -> Response:
        if route == "/phone/health":
            return self._json(200, {"ok": True, "name": self._name, "version": 1})
        if not self.authorized(headers, query):
            return self._json(401, {"ok": False, "error": "unauthorized"})
        try:
            return self._route(route, query)
        except ValueError as exc:
            return self._json(400, {"ok": False, "error": str(exc)[:200]})
        except Exception:
            return self._json(500, {"ok": False, "error": "internal error"})

    def _q(self, query: dict[str, list[str]], name: str, default: str = "") -> str:
        return (query.get(name) or [default])[0] or default

    def _route(self, route: str, query: dict[str, list[str]]) -> Response:
        if route == "/phone/pair":
            return self._json(200, self.pair_payload())
        if route == "/phone/poll":
            phone = self._q(query, "phone", "phone")
            return self._json(200, {"ok": True, "commands": self.poll(phone)})
        if route == "/phone/result":
            cmd = self.deliver_result(
                {
                    "id": self._q(query, "id"),
                    "ok": self._q(query, "ok").lower() in ("1", "true", "yes"),
                    "error": self._q(query, "error"),
                    "detail": self._q(query, "detail"),
                }
            )
            if cmd is None:
                return self._json(404, {"ok": False, "error": "unknown command"})
            return self._json(200, {"ok": True, "id": cmd["id"], "status": cmd["status"]})
        if route == "/phone/command":
            try:
                cmd = self.queue_command(
                    self._q(query, "action"),
                    self._q(query, "target"),
                    raw=self._q(query, "raw"),
                    confirm=self._q(query, "confirm").lower() in ("1", "true", "yes"),
                    by=self._q(query, "by", "pc"),
                )
            except PermissionError as exc:
                return self._json(403, {"ok": False, "error": str(exc), "needs_confirmation": True})
            except ValueError as exc:
                return self._json(400, {"ok": False, "error": str(exc)})
            return self._json(200, {"ok": True, "id": cmd["id"], "status": cmd["status"]})
        if route == "/phone/outcome":
            cmd = self.describe(self._q(query, "id"))
            if cmd is None:
                return self._json(404, {"ok": False, "error": "unknown command"})
            return self._json(200, {"ok": True, **cmd})
        if route == "/phone/history":
            try:
                limit = max(1, min(100, int(self._q(query, "limit", "20"))))
            except ValueError:
                limit = 20
            return self._json(200, {"ok": True, "history": self.history_rows(limit)})
        if route == "/phone/messages":
            return self._json(
                200, {"ok": True, "online": self.online(), "last_seen": max(self.last_seen.values(), default=0)}
            )
        if route == "/phone/request":
            text = self._q(query, "text").strip()
            if not text:
                raise ValueError("empty request")
            return self._json(200, {"ok": True, "id": self.accept_request(text)})
        return self._json(404, {"ok": False, "error": "not found"})

    def accept_request(self, text: str) -> str:
        """A request typed on the phone: history row first, then the brain's
        own user turn on the current app session (when one is connected)."""
        row = self.add_history({"text": text, "route": "phone", "status": "queued"})
        session = self.session_getter() if self.session_getter else None
        if session is None:
            self.update_history(row["id"], status="offline", error="the PC brain is not connected to an app")
            return row["id"]
        try:
            loop = asyncio.get_running_loop()
        except RuntimeError:
            self.update_history(row["id"], status="offline", error="no running loop")
            return row["id"]
        loop.create_task(self._run_request(session, row, text))
        return row["id"]

    async def _run_request(self, session, row: dict[str, Any], text: str) -> None:
        try:
            self.update_history(row["id"], status="running")
            await session.start(text, user=True)
            job = getattr(session, "job", None)
            if job is not None and job is not asyncio.current_task():
                await job
            current = getattr(session, "current", None)
            notes = session.tasks.notes(current, 1) if current else []
            reply = " ".join(notes) if notes else ""
            self.update_history(row["id"], status="done", reply=reply)
        except Exception as exc:
            self.update_history(row["id"], status="error", error=f"{type(exc).__name__}: {exc}"[:300])

    # ------------------------------------------------------------ WebSocket
    async def websocket(self, ws) -> None:
        """`/phone/session`: pair with `phone.pair`, then receive commands as
        `phone.command` messages and report them with `phone.result`. Closing
        the socket does not lose queued commands: they stay in `poll`."""
        path = urlsplit(ws.request.path)
        if path.path != "/phone/session":
            await ws.close(1008, "expected /phone/session")
            return
        query = parse_qs(path.query)
        if not self.authorized(ws.request.headers, query):
            await ws.close(1008, "unauthorized")
            return
        phone = "phone"
        self.phones.add(phone)
        try:
            async for raw in ws:
                try:
                    msg = json.loads(raw)
                except (TypeError, ValueError):
                    await ws.send(json.dumps({"type": "phone.error", "error": "invalid json"}))
                    continue
                if not isinstance(msg, dict):
                    continue
                kind = msg.get("type")
                if kind == "phone.pair":
                    if _safe(str(msg.get("name") or "")):
                        self.phones.discard(phone)
                        phone = str(msg["name"])
                        self.phones.add(phone)
                    await ws.send(
                        json.dumps({"type": "phone.paired", "name": self._name, "history": self.history_rows(10)})
                    )
                elif kind == "phone.result":
                    cmd = self.deliver_result(msg)
                    if cmd is not None:
                        await ws.send(json.dumps({"type": "phone.result.ack", "id": cmd["id"], "status": cmd["status"]}))
                elif kind == "phone.poll":
                    await ws.send(json.dumps({"type": "phone.commands", "commands": self.poll(phone)}))
                elif kind == "phone.request":
                    text = str(msg.get("text") or "").strip()
                    if text:
                        await ws.send(json.dumps({"type": "phone.request.ack", "id": self.accept_request(text)}))
                elif kind == "phone.ping":
                    await ws.send(json.dumps({"type": "phone.pong", "online": True}))
        except ConnectionClosed:
            pass
        finally:
            self.phones.discard(phone)


def _reason(status: int) -> str:
    return {
        200: "OK",
        400: "Bad Request",
        401: "Unauthorized",
        403: "Forbidden",
        404: "Not Found",
        405: "Method Not Allowed",
        500: "Internal Server Error",
    }.get(status, "OK" if status < 400 else "Error")


# A tiny QR encoder would be hundreds of lines; the phone scans the pairing
# URL from the PC screen, which the Windows app renders from a real QR library.
# For the CLI/JSON the URL is always present, and `qr` is only filled by an
# optional dependency when it is installed.
def qr_matrix(text: str) -> list[list[int]] | None:
    try:
        import qrcode  # type: ignore
    except Exception:
        return None
    try:
        img = qrcode.make(text)
        get = img.get_image()
        box = get.getbbox()
        if not box:
            return None
        rows = []
        for y in range(0, get.height, 8):
            row = []
            for x in range(0, get.width, 8):
                row.append(1 if get.getpixel((x, y)) == 0 else 0)
            rows.append(row)
        return rows
    except Exception:
        return None
