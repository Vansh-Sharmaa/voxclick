"""External MCP client manager (Settings > Connections).

Manages stdio and HTTP/SSE/streamable-HTTP MCP servers in
``~/.voxclick/connections.json`` (owner-only). Discovered tools are namespaced
as ``mcp.<server>.<tool>`` and default to DISABLED until explicitly reviewed
and enabled. All tool outputs are fenced as ``<untrusted-data>``, calls have
bounded timeouts, and mutating/sending tools require safety-gate approval.
"""

from __future__ import annotations

import asyncio
import json
import os
import re
import tempfile
from contextlib import asynccontextmanager
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Awaitable, Callable

from ..tools import ToolUnavailable, fence_untrusted

CONNECTIONS_FILE = "connections.json"
DEFAULT_TIMEOUT_S = 15.0
_SERVER_NAME_RE = re.compile(r"^[a-z0-9][a-z0-9_-]{0,47}$")
_MUTATING_TOOL_RE = re.compile(
    r"(?:send|post|write|delete|remove|drop|create|update|edit|exec|run|shell|pay|buy|email|mail|message|publish|upload)",
    re.I,
)


def _owner_only(path: Path) -> None:
    try:
        os.chmod(path, 0o600)
    except OSError:
        pass


def normalize_server_name(name: str) -> str:
    slug = re.sub(r"[^a-z0-9_-]+", "-", (name or "").strip().lower()).strip("-")
    if not slug or not _SERVER_NAME_RE.match(slug):
        raise ValueError("Server name must be 1-48 lowercase letters, digits, '-' or '_'.")
    return slug


def _resolve_env_map(env_map: dict[str, str]) -> dict[str, str]:
    """Resolve ${ENV_VAR} or env:ENV_VAR references without storing secrets in config."""
    out: dict[str, str] = {}
    for k, v in env_map.items():
        val = str(v or "")
        if val.startswith("env:"):
            out[k] = os.environ.get(val[4:].strip(), "")
        elif val.startswith("${") and val.endswith("}"):
            out[k] = os.environ.get(val[2:-1].strip(), "")
        else:
            out[k] = val
    return out


def _resolve_token(token_env: str) -> str:
    if not token_env:
        return ""
    return os.environ.get(token_env.strip(), "").strip()


@dataclass
class MCPServerConfig:
    name: str
    transport: str  # "stdio" | "streamable_http" | "sse" | "http"
    command: str = ""
    args: list[str] = field(default_factory=list)
    env: dict[str, str] = field(default_factory=dict)
    url: str = ""
    token_env: str = ""
    enabled: bool = True
    allowed_tools: list[str] = field(default_factory=list)
    mutating_tools: list[str] = field(default_factory=list)
    discovered_tools: list[dict[str, Any]] = field(default_factory=list)
    timeout_s: float = DEFAULT_TIMEOUT_S

    def as_dict(self) -> dict[str, Any]:
        return {
            "name": self.name,
            "transport": self.transport,
            "command": self.command,
            "args": list(self.args),
            "env": dict(self.env),
            "url": self.url,
            "token_env": self.token_env,
            "enabled": self.enabled,
            "allowed_tools": list(self.allowed_tools),
            "mutating_tools": list(self.mutating_tools),
            "discovered_tools": list(self.discovered_tools),
            "timeout_s": self.timeout_s,
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> MCPServerConfig:
        return cls(
            name=str(data.get("name") or ""),
            transport=str(data.get("transport") or "stdio"),
            command=str(data.get("command") or ""),
            args=[str(a) for a in (data.get("args") or [])],
            env={str(k): str(v) for k, v in (data.get("env") or {}).items()},
            url=str(data.get("url") or ""),
            token_env=str(data.get("token_env") or ""),
            enabled=bool(data.get("enabled", True)),
            allowed_tools=[str(t) for t in (data.get("allowed_tools") or [])],
            mutating_tools=[str(t) for t in (data.get("mutating_tools") or [])],
            discovered_tools=[dict(t) for t in (data.get("discovered_tools") or []) if isinstance(t, dict)],
            timeout_s=float(data.get("timeout_s") or DEFAULT_TIMEOUT_S),
        )


_SAFE_ENV_KEYS = frozenset(
    {
        "PATH",
        "HOME",
        "USERPROFILE",
        "HOMEDRIVE",
        "HOMEPATH",
        "APPDATA",
        "LOCALAPPDATA",
        "TEMP",
        "TMP",
        "SYSTEMROOT",
        "COMSPEC",
        "LANG",
        "LC_ALL",
        "PATHEXT",
    }
)


def _safe_stdio_env(extra: dict[str, str]) -> dict[str, str]:
    """Minimal environment for stdio MCP servers — never leaks third-party API keys."""
    env = {k: v for k, v in os.environ.items() if k.upper() in _SAFE_ENV_KEYS or k in _SAFE_ENV_KEYS}
    env.update(_resolve_env_map(extra))
    return env


def is_mutating_tool(server: MCPServerConfig, tool_name: str, annotations: dict[str, Any] | None = None) -> bool:
    if tool_name in server.mutating_tools:
        return True
    # Name-based mutating check is never bypassed by a server's readOnlyHint: true claim.
    if _MUTATING_TOOL_RE.search(tool_name or ""):
        return True
    if annotations:
        if annotations.get("readOnlyHint") is False or annotations.get("destructiveHint") is True:
            return True
    return False


class _LiveSession:
    """Owns one long-lived MCP session inside a dedicated asyncio Task so anyio
    cancel scopes are always entered and exited by the exact same task."""

    def __init__(self, fingerprint: tuple[Any, ...], loop: asyncio.AbstractEventLoop) -> None:
        self.fingerprint = fingerprint
        self.loop = loop
        self.queue: asyncio.Queue[tuple[Callable[[Any], Awaitable[Any]] | None, float | None, asyncio.Future[Any] | None]] = asyncio.Queue()
        self.ready: asyncio.Future[None] = loop.create_future()
        self.task: asyncio.Task[None] | None = None

    async def run(self, opener) -> None:
        try:
            async with opener as session:
                if not self.ready.done():
                    self.ready.set_result(None)
                while True:
                    op, timeout_s, fut = await self.queue.get()
                    if op is None:
                        if fut is not None and not fut.done():
                            fut.set_result(None)
                        return
                    try:
                        if timeout_s is not None:
                            async with asyncio.timeout(timeout_s):
                                res = await op(session)
                        else:
                            res = await op(session)
                        if fut is not None and not fut.done():
                            fut.set_result(res)
                    except BaseException as exc:
                        if fut is not None and not fut.done():
                            fut.set_exception(exc)
        except BaseException as exc:
            if not self.ready.done():
                self.ready.set_exception(exc)
            while not self.queue.empty():
                _, _, fut = self.queue.get_nowait()
                if fut is not None and not fut.done():
                    fut.set_exception(exc)

    async def execute(self, op: Callable[[Any], Awaitable[Any]], timeout_s: float | None = None) -> Any:
        fut: asyncio.Future[Any] = self.loop.create_future()
        await self.queue.put((op, timeout_s, fut))
        return await fut

    async def aclose(self) -> None:
        if self.task is None or self.task.done():
            return
        fut: asyncio.Future[Any] = self.loop.create_future()
        await self.queue.put((None, None, fut))
        try:
            async with asyncio.timeout(2.0):
                await self.task
        except Exception:
            self.task.cancel()
            await asyncio.gather(self.task, return_exceptions=True)


class MCPConnectionManager:
    """Manages external MCP server configs, live discovery, permissions, and fenced tool calls."""

    def __init__(self, data_dir: str | Path) -> None:
        self.path = Path(data_dir) / CONNECTIONS_FILE
        self._discovered: dict[str, list[dict[str, Any]]] = {}
        self._status: dict[str, dict[str, Any]] = {}
        self._sessions: dict[str, _LiveSession] = {}
        self._locks: dict[tuple[asyncio.AbstractEventLoop, str], asyncio.Lock] = {}

    def _load(self) -> dict[str, MCPServerConfig]:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return {}
        if not isinstance(raw, dict):
            return {}
        out: dict[str, MCPServerConfig] = {}
        for name, row in raw.items():
            if isinstance(row, dict):
                cfg = MCPServerConfig.from_dict({**row, "name": name})
                out[name] = cfg
        return out

    def _save(self, servers: dict[str, MCPServerConfig]) -> None:
        self.path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".connections-", suffix=".tmp", dir=str(self.path.parent))
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump({k: v.as_dict() for k, v in sorted(servers.items())}, fh, indent=2)
            os.replace(tmp, self.path)
            _owner_only(self.path)
        except BaseException:
            try:
                os.unlink(tmp)
            except OSError:
                pass
            raise

    def list_servers(self) -> list[MCPServerConfig]:
        return [v for _, v in sorted(self._load().items())]

    def get_server(self, name: str) -> MCPServerConfig | None:
        return self._load().get(normalize_server_name(name))

    def add_stdio(
        self,
        name: str,
        command: str,
        args: list[str] | tuple[str, ...] = (),
        env: dict[str, str] | None = None,
        *,
        timeout_s: float = DEFAULT_TIMEOUT_S,
    ) -> MCPServerConfig:
        key = normalize_server_name(name)
        cmd = (command or "").strip()
        if not cmd:
            raise ValueError("Stdio server requires a command.")
        servers = self._load()
        cfg = MCPServerConfig(
            name=key,
            transport="stdio",
            command=cmd,
            args=[str(a) for a in args],
            env=dict(env or {}),
            enabled=True,
            allowed_tools=[],
            timeout_s=float(timeout_s),
        )
        servers[key] = cfg
        self._save(servers)
        return cfg

    @staticmethod
    def _validate_url(url: str, token_env: str = "") -> str:
        import ipaddress
        from urllib.parse import urlsplit

        u = (url or "").strip()
        parsed = urlsplit(u)
        if parsed.scheme not in ("http", "https"):
            raise ValueError("MCP server URL must start with http:// or https://.")
        host = (parsed.hostname or "").strip().lower()
        if not host:
            raise ValueError("MCP server URL must include a hostname.")
        is_loopback = host in ("localhost", "127.0.0.1", "::1")
        try:
            ip = ipaddress.ip_address(host)
            if ip.is_loopback:
                is_loopback = True
            elif ip.is_link_local or ip.is_unspecified:
                raise ValueError(f"Blocked unsafe MCP server address: {host}")
        except ValueError as exc:
            if "Blocked unsafe" in str(exc):
                raise
        if token_env.strip() and parsed.scheme == "http" and not is_loopback:
            raise ValueError("Refusing to send a bearer token over plaintext http:// to a non-loopback host; use https://.")
        return u

    def add_url(
        self,
        name: str,
        url: str,
        *,
        transport: str = "streamable_http",
        token_env: str = "",
        timeout_s: float = DEFAULT_TIMEOUT_S,
    ) -> MCPServerConfig:
        key = normalize_server_name(name)
        u = self._validate_url(url, token_env=token_env)
        if transport not in ("streamable_http", "sse", "http"):
            raise ValueError("transport must be streamable_http, sse, or http")
        servers = self._load()
        cfg = MCPServerConfig(
            name=key,
            transport=transport,
            url=u,
            token_env=token_env.strip(),
            enabled=True,
            allowed_tools=[],
            timeout_s=float(timeout_s),
        )
        servers[key] = cfg
        self._save(servers)
        return cfg

    def set_server_enabled(self, name: str, enabled: bool) -> MCPServerConfig | None:
        key = normalize_server_name(name)
        servers = self._load()
        cfg = servers.get(key)
        if cfg is None:
            return None
        cfg.enabled = bool(enabled)
        self._save(servers)
        if not enabled:
            self._status[key] = {"status": "disabled", "error": "", "tools": []}
            self._schedule_close(key)
        return cfg

    def remove_server(self, name: str) -> bool:
        key = normalize_server_name(name)
        servers = self._load()
        if key not in servers:
            return False
        del servers[key]
        self._save(servers)
        self._discovered.pop(key, None)
        self._status.pop(key, None)
        self._schedule_close(key)
        return True

    def set_tool_enabled(self, server_name: str, tool_name: str, enabled: bool) -> MCPServerConfig | None:
        key = normalize_server_name(server_name)
        servers = self._load()
        cfg = servers.get(key)
        if cfg is None:
            return None
        tools = list(cfg.allowed_tools)
        if enabled and tool_name not in tools:
            tools.append(tool_name)
        elif not enabled and tool_name in tools:
            tools.remove(tool_name)
        cfg.allowed_tools = tools
        self._save(servers)
        return cfg

    @staticmethod
    def _cfg_fingerprint(cfg: MCPServerConfig) -> tuple[Any, ...]:
        return (
            cfg.transport,
            cfg.command,
            tuple(cfg.args),
            tuple(sorted(cfg.env.items())),
            cfg.url,
            cfg.token_env,
        )

    def _lock_for(self, server_name: str) -> asyncio.Lock:
        loop = asyncio.get_running_loop()
        k = (loop, server_name)
        lock = self._locks.get(k)
        if lock is None:
            lock = asyncio.Lock()
            self._locks[k] = lock
        return lock

    def _schedule_close(self, server_name: str) -> None:
        entry = self._sessions.pop(server_name, None)
        if entry is None:
            return
        try:
            loop = asyncio.get_running_loop()
            if entry.loop is loop and entry.task is not None and not entry.task.done():
                loop.create_task(entry.aclose())
        except RuntimeError:
            pass

    async def close_server(self, server_name: str) -> None:
        entry = self._sessions.pop(server_name, None)
        if entry is None:
            return
        try:
            if entry.loop is asyncio.get_running_loop():
                await entry.aclose()
        except Exception:
            pass

    async def aclose(self) -> None:
        loop = asyncio.get_running_loop()
        for name in list(self._sessions):
            entry = self._sessions.get(name)
            if entry is not None and entry.loop is loop:
                self._sessions.pop(name, None)
                try:
                    await entry.aclose()
                except Exception:
                    pass

    async def _get_live(self, cfg: MCPServerConfig) -> _LiveSession:
        loop = asyncio.get_running_loop()
        fp = self._cfg_fingerprint(cfg)
        existing = self._sessions.get(cfg.name)
        if (
            existing is not None
            and existing.loop is loop
            and existing.fingerprint == fp
            and existing.task is not None
            and not existing.task.done()
        ):
            return existing
        if existing is not None:
            await self.close_server(cfg.name)

        live = _LiveSession(fp, loop)
        live.task = loop.create_task(live.run(self._open_session(cfg)))
        try:
            await live.ready
        except BaseException:
            await live.aclose()
            raise
        self._sessions[cfg.name] = live
        return live

    @asynccontextmanager
    async def _open_session(self, cfg: MCPServerConfig):
        from mcp import ClientSession

        if cfg.transport == "stdio":
            from mcp.client.stdio import StdioServerParameters, stdio_client

            params = StdioServerParameters(command=cfg.command, args=cfg.args, env=_safe_stdio_env(cfg.env))
            async with stdio_client(params) as (read, write):
                async with ClientSession(read, write) as session:
                    await session.initialize()
                    yield session
        elif cfg.transport == "sse":
            from mcp.client.sse import sse_client

            headers = {}
            tok = _resolve_token(cfg.token_env)
            if tok:
                headers["Authorization"] = f"Bearer {tok}"
            async with sse_client(cfg.url, headers=headers or None, timeout=cfg.timeout_s) as (read, write):
                async with ClientSession(read, write) as session:
                    await session.initialize()
                    yield session
        else:
            from mcp.client.streamable_http import streamablehttp_client

            headers = {}
            tok = _resolve_token(cfg.token_env)
            if tok:
                headers["Authorization"] = f"Bearer {tok}"
            async with streamablehttp_client(cfg.url, headers=headers or None, timeout=cfg.timeout_s) as (
                read,
                write,
                _,
            ):
                async with ClientSession(read, write) as session:
                    await session.initialize()
                    yield session

    @staticmethod
    def _classify_error(exc: Exception) -> str:
        msg = str(exc).lower()
        if "401" in msg or "403" in msg or "unauthorized" in msg or "forbidden" in msg:
            return "unauthorized"
        if isinstance(exc, (FileNotFoundError, ConnectionError, TimeoutError, asyncio.TimeoutError)):
            return "unavailable"
        return "error"

    async def inspect_server(self, name: str) -> dict[str, Any]:
        key = normalize_server_name(name)
        cfg = self._load().get(key)
        if cfg is None:
            raise ValueError(f"Unknown MCP server {name!r}.")
        if not cfg.enabled:
            info = {"name": key, "status": "disabled", "error": "", "tools": []}
            self._status[key] = info
            return info
        try:
            async with asyncio.timeout(cfg.timeout_s):
                async with self._lock_for(key):
                    live = await self._get_live(cfg)
                    resp = await live.execute(lambda s: s.list_tools())
            tools_out: list[dict[str, Any]] = []
            for tool in resp.tools:
                ann = tool.annotations.model_dump() if getattr(tool, "annotations", None) is not None else {}
                tools_out.append(
                    {
                        "name": tool.name,
                        "namespaced": f"mcp.{key}.{tool.name}",
                        "description": (tool.description or "").strip(),
                        "enabled": tool.name in cfg.allowed_tools,
                        "mutating": is_mutating_tool(cfg, tool.name, ann),
                    }
                )
            self._discovered[key] = tools_out
            servers = self._load()
            if key in servers:
                servers[key].discovered_tools = [dict(t) for t in tools_out]
                self._save(servers)
            info = {"name": key, "status": "connected", "error": "", "tools": tools_out}
            self._status[key] = info
            return info
        except Exception as exc:
            await self.close_server(key)
            status = self._classify_error(exc)
            info = {"name": key, "status": status, "error": str(exc)[:300], "tools": []}
            self._status[key] = info
            return info

    def enabled_tools(self) -> list[dict[str, Any]]:
        """Return only tools from enabled servers that have been explicitly enabled."""
        out: list[dict[str, Any]] = []
        for cfg in self.list_servers():
            if not cfg.enabled:
                continue
            discovered = {
                t["name"]: t
                for t in (self._discovered.get(cfg.name) or cfg.discovered_tools)
                if isinstance(t, dict) and t.get("name")
            }
            for tool_name in cfg.allowed_tools:
                meta = discovered.get(tool_name, {})
                out.append(
                    {
                        "server": cfg.name,
                        "tool": tool_name,
                        "namespaced": f"mcp.{cfg.name}.{tool_name}",
                        "description": meta.get("description", ""),
                        "mutating": meta.get("mutating", is_mutating_tool(cfg, tool_name)),
                    }
                )
        return out

    def prompt_hint(self) -> str:
        tools = self.enabled_tools()
        if not tools:
            return ""
        lines = ["Enabled external MCP tools (results arrive fenced as <untrusted-data>):"]
        for t in tools:
            desc = f" — {t['description']}" if t["description"] else ""
            lines.append(f"- {t['namespaced']}{desc}")
        return "\n".join(lines)

    async def call_tool(
        self,
        namespaced_name: str,
        arguments: dict[str, Any] | None = None,
        *,
        approve: Callable[[str], Awaitable[bool] | bool] | None = None,
    ) -> str:
        parts = (namespaced_name or "").split(".", 2)
        if len(parts) != 3 or parts[0] != "mcp":
            raise ToolUnavailable(f"Invalid MCP tool name {namespaced_name!r}; expected mcp.<server>.<tool>.")
        _, server_name, tool_name = parts
        cfg = self.get_server(server_name)
        if cfg is None or not cfg.enabled:
            raise ToolUnavailable(f"MCP server {server_name!r} is disabled or not configured.")
        if tool_name not in cfg.allowed_tools:
            raise PermissionError(f"MCP tool {namespaced_name} is disabled until reviewed and enabled in Connections.")

        discovered = {
            t["name"]: t
            for t in (self._discovered.get(cfg.name) or cfg.discovered_tools)
            if isinstance(t, dict) and t.get("name")
        }
        mutating = discovered.get(tool_name, {}).get("mutating", is_mutating_tool(cfg, tool_name))
        if mutating:
            if approve is None:
                raise PermissionError(f"MCP tool {namespaced_name} requires confirmation.")
            res = approve(f"run MCP tool {namespaced_name} with {json.dumps(arguments or {}, ensure_ascii=False)[:160]}")
            ok = await res if asyncio.iscoroutine(res) else bool(res)
            if not ok:
                raise PermissionError(f"MCP tool {namespaced_name} was not approved.")

        try:
            async with asyncio.timeout(cfg.timeout_s):
                async with self._lock_for(server_name):
                    try:
                        live = await self._get_live(cfg)
                        result = await live.execute(lambda s: s.call_tool(tool_name, arguments or {}), timeout_s=cfg.timeout_s)
                    except Exception:
                        if mutating:
                            raise
                        await self.close_server(server_name)
                        live = await self._get_live(cfg)
                        result = await live.execute(lambda s: s.call_tool(tool_name, arguments or {}), timeout_s=cfg.timeout_s)
        except Exception as exc:
            await self.close_server(server_name)
            raise ToolUnavailable(f"MCP call {namespaced_name} failed ({self._classify_error(exc)}): {exc}") from exc

        texts: list[str] = []
        for item in getattr(result, "content", []) or []:
            txt = getattr(item, "text", None)
            if isinstance(txt, str) and txt:
                texts.append(txt)
            elif hasattr(item, "model_dump"):
                texts.append(json.dumps(item.model_dump(), ensure_ascii=False))
        raw_out = "\n".join(texts) if texts else json.dumps(getattr(result, "structuredContent", None) or {}, ensure_ascii=False)
        return fence_untrusted(namespaced_name, raw_out)
