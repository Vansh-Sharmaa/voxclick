"""Tool registry: tools the model can choose by name and JSON arguments.

A tool is a :class:`ToolSpec` with a name, a plain description, a JSON-schema
for its arguments and an async handler ``handler(args, context)``. The registry
lists the model-visible specs, parses a model's tool call
(``tool <name> {json}`` or one JSON object) and returns the handler.

The regex matcher in ``tools.match_requests`` stays as a fast lane for simple
sentences; this registry is the general path.
"""

from __future__ import annotations

import json
import re
from dataclasses import dataclass, field
from typing import Any, Callable


@dataclass(frozen=True)
class ToolSpec:
    name: str
    description: str
    parameters: dict[str, Any]
    handler: Callable[[dict[str, Any], "ToolContext"], Any]
    mutating: bool = False
    source: str = "builtin"
    # The output is data from outside (web, mail, files, command output):
    # callers fence it as <untrusted-data> before a model reads it.
    untrusted: bool = False
    # Agent-runtime metadata: low/medium/high risk, whether it is safe to
    # execute concurrently with other tools in one model turn, and an optional
    # per-tool timeout override.
    risk: str = "low"
    parallel_safe: bool = True
    timeout_s: float | None = None


@dataclass
class ToolContext:
    approved: bool = False
    dry_run: bool = False
    now: float | None = None
    extra: dict[str, Any] = field(default_factory=dict)


@dataclass(frozen=True)
class ToolCall:
    tool: str
    arguments: dict[str, Any] = field(default_factory=dict)
    raw: str = ""


class ToolRegistry:
    def __init__(self) -> None:
        self._tools: dict[str, ToolSpec] = {}

    def register(self, spec: ToolSpec, *, replace: bool = False) -> ToolSpec:
        if not spec.name or not re.match(r"^[A-Za-z0-9_.:-]+$", spec.name):
            raise ValueError(f"invalid tool name {spec.name!r}")
        if spec.name in self._tools and not replace:
            raise ValueError(f"tool {spec.name!r} is already registered")
        self._tools[spec.name] = spec
        return spec

    def unregister(self, name: str) -> bool:
        return self._tools.pop(name, None) is not None

    def get(self, name: str) -> ToolSpec | None:
        return self._tools.get(name)

    def names(self) -> tuple[str, ...]:
        return tuple(self._tools)

    def specs(self) -> list[dict[str, Any]]:
        """Model-visible function schemas (OpenAI tools format)."""
        return [
            {
                "type": "function",
                "function": {
                    "name": spec.name,
                    "description": spec.description,
                    "parameters": spec.parameters,
                },
            }
            for spec in self._tools.values()
        ]

    def prompt_hint(self, *, limit: int = 40, max_desc: int = 80) -> str:
        if not self._tools:
            return ""
        lines = [
            "Named tools you can call (use a plan step with worker 'tool' and instruction "
            "`tool <name> {json args}`; side effects marked ask still need the user's yes):"
        ]
        compact = len(self._tools) > 12
        for spec in list(self._tools.values())[:limit]:
            params = ", ".join((spec.parameters.get("properties") or {}).keys())
            note = " (asks first)" if spec.mutating else ""
            desc = " ".join(spec.description.split())
            if compact and len(desc) > max_desc:
                desc = desc[: max_desc - 1].rstrip() + "…"
            lines.append(f"- {spec.name}({params}){note}: {desc}")
        if len(self._tools) > limit:
            lines.append(f"- ... and {len(self._tools) - limit} more")
        return "\n".join(lines)


def parse_tool_call(text: str) -> ToolCall | None:
    """Parse a model tool call, or return None when the text is not one.

    Formats accepted: ``tool <name> {json}``, ``call <name> {json}`` and one
    JSON object ``{"tool": "...", "arguments": {...}}`` (also ``name``/``args``).
    """
    raw = (text or "").strip()
    if not raw:
        return None
    if raw.startswith("{"):
        try:
            data = json.loads(raw)
        except ValueError:
            return None
        if isinstance(data, dict):
            name = data.get("tool") or data.get("name")
            args = data.get("arguments", data.get("args", {}))
            if isinstance(name, str) and isinstance(args, dict):
                return ToolCall(name.strip(), dict(args), raw)
        return None
    m = re.match(r"^(?:tool|call)\s+([A-Za-z0-9_.:-]+)(?:\s+(.*))?$", raw, re.S)
    if not m:
        return None
    name, rest = m.group(1), (m.group(2) or "").strip()
    if not rest:
        return ToolCall(name, {}, raw)
    try:
        args = json.loads(rest)
    except ValueError:
        return None
    if not isinstance(args, dict):
        return None
    return ToolCall(name, args, raw)


def belt_specs(belt: Any) -> list[ToolSpec]:
    """Wrap the built-in research/mail/calendar belt as named tools."""
    from . import ToolRequest

    async def request(tool: str, args: dict[str, Any], **kw: Any) -> str:
        req = ToolRequest(tool, query=str(args.get("query") or ""), source=str(args.get("query") or ""), **kw)
        return await belt.execute_request(req, strict=True)

    async def web_search(args: dict[str, Any], ctx: ToolContext) -> str:
        q = " ".join(str(args.get("query") or "").split())
        if not q:
            raise _unavailable("Tell me what to search for.")
        n = args.get("max_results") or args.get("count") or 5
        try:
            return await request("search", {"query": q}, count=int(n))
        except TypeError:
            return await request("search", {"query": q})

    async def news(args: dict[str, Any], ctx: ToolContext) -> str:
        return await request("news", {"query": str(args.get("topic") or args.get("query") or "")})

    async def fetch_url(args: dict[str, Any], ctx: ToolContext) -> str:
        url = str(args.get("url") or args.get("query") or "").strip()
        if not url:
            raise _unavailable("A URL is required.")
        return await request("read", {"query": url})

    async def weather(args: dict[str, Any], ctx: ToolContext) -> str:
        return await request("weather", {"query": str(args.get("location") or args.get("query") or "")})

    async def youtube_latest(args: dict[str, Any], ctx: ToolContext) -> str:
        return await request("youtube", {"query": str(args.get("channel") or args.get("query") or "")})

    async def list_emails(args: dict[str, Any], ctx: ToolContext) -> str:
        count = int(args.get("count") or 5)
        folder = "sent" if str(args.get("folder") or "inbox").lower() == "sent" else "inbox"
        req = ToolRequest("email", query="latest", count=max(1, min(count, 20)), folder=folder)
        return await belt.execute_request(req, strict=True)

    async def calendar_events(args: dict[str, Any], ctx: ToolContext) -> str:
        period = str(args.get("period") or "today").lower().replace(" ", "-")
        req = ToolRequest("calendar", query=period, period=period)
        return await belt.execute_request(req, strict=True)

    async def send_email(args: dict[str, Any], ctx: ToolContext) -> str:
        to = args.get("to")
        recipients = [to] if isinstance(to, str) else [str(x) for x in (to or [])]
        result = await belt.send_email(
            recipients,
            str(args.get("subject") or ""),
            str(args.get("body") or ""),
            approved=bool(ctx.approved),
        )
        accepted = result.get("accepted") or []
        refused = result.get("refused") or []
        if not accepted:
            raise _unavailable("The mail server did not accept the message.")
        text = f"Email sent to {', '.join(accepted)} with subject “{args.get('subject') or ''}”."
        if refused:
            text += f" Refused: {', '.join(refused)}."
        return text

    return [
        ToolSpec("web_search", "Search the web and return cited results.", _obj({"query": {"type": "string"}, "max_results": {"type": "integer"}}, ["query"]), web_search, source="plugin:research", untrusted=True),
        ToolSpec("news", "Get the latest news about a topic.", _obj({"topic": {"type": "string"}}), news, source="plugin:research", untrusted=True),
        ToolSpec("fetch_url", "Open a web page and return its readable text.", _obj({"url": {"type": "string"}}, ["url"]), fetch_url, source="plugin:research", untrusted=True),
        ToolSpec("weather", "Get the current weather for a place.", _obj({"location": {"type": "string"}}), weather, source="plugin:research", untrusted=True),
        ToolSpec("youtube_latest", "Get the latest video from a YouTube channel.", _obj({"channel": {"type": "string"}}, ["channel"]), youtube_latest, source="plugin:research", untrusted=True),
        ToolSpec("list_emails", "Read the latest emails from the inbox or the sent folder.", _obj({"count": {"type": "integer"}, "folder": {"type": "string"}}), list_emails, source="plugin:mail", untrusted=True),
        ToolSpec("send_email", "Send an email (asks the user first).", _obj({"to": {"type": "string"}, "subject": {"type": "string"}, "body": {"type": "string"}}, ["to", "subject", "body"]), send_email, mutating=True, source="plugin:mail"),
        ToolSpec("calendar_events", "Read calendar events for today, tomorrow or this week.", _obj({"period": {"type": "string"}}), calendar_events, source="plugin:calendar", untrusted=True),
    ]


def mcp_specs(manager: Any) -> list[ToolSpec]:
    """Expose enabled MCP tools from other servers as named model tools."""
    specs: list[ToolSpec] = []
    for item in manager.enabled_tools():
        name = str(item.get("namespaced") or "")
        server = str(item.get("server") or "")
        tool = str(item.get("tool") or "")
        if not name:
            continue

        def make(server: str = server, tool: str = tool, name: str = name, mutating: bool = bool(item.get("mutating"))):
            async def handler(args: dict[str, Any], ctx: ToolContext) -> str:
                if ctx.dry_run:
                    return f"[dry-run] skipped MCP tool {name}"
                return await manager.call_tool(name, args or {}, approve=lambda _what: True)

            return handler

        specs.append(
            ToolSpec(
                name,
                str(item.get("description") or f"MCP tool {tool} from server {server}"),
                {"type": "object", "properties": {}, "additionalProperties": True},
                make(mutating=bool(item.get("mutating"))),
                mutating=bool(item.get("mutating")),
                source="mcp",
                untrusted=True,
            )
        )
    return specs


def _obj(props: dict[str, Any], required: list[str] | None = None) -> dict[str, Any]:
    return {"type": "object", "properties": props, "required": required or [], "additionalProperties": False}


def _unavailable(message: str) -> Exception:
    from . import ToolUnavailable

    return ToolUnavailable(message)
