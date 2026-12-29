"""One execution pipeline for every tool: check, run, log.

Every named tool (and every MCP call exposed as a tool) goes through
:meth:`ToolPipeline.execute`:

1. **Pre-execute check.** A mutating tool (send, write, shell, MCP write) is
   refused when the user says no. With confirmations on, the pipeline asks
   through the session's approval callback, the same one the safety gate uses.
   In dry-run or plan mode nothing runs: the call is recorded as "would run".
2. **Execute** with a bounded timeout.
3. **Post-execute log.** One append-only entry goes to the session log.
   Output from outside (web, mail, files, commands) is fenced as
   ``<untrusted-data>``.

The regex matcher stays as a fast lane: :meth:`execute_text` runs simple
sentences through ``match_requests`` first, then falls back to a model tool
call.
"""

from __future__ import annotations

import asyncio
import inspect
import json
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Callable

from ..redact import redact
from . import ToolUnavailable, fence_untrusted, match_requests
from .registry import ToolContext, ToolRegistry, ToolSpec, belt_specs, mcp_specs, parse_tool_call


@dataclass
class ToolResult:
    tool: str
    ok: bool
    output: str = ""
    data: Any = None
    error: str = ""
    dry_run: bool = False
    elapsed_ms: float = 0.0


def _clip(value: Any, limit: int = 400) -> str:
    text = value if isinstance(value, str) else json.dumps(value, ensure_ascii=False, default=str)
    return text if len(text) <= limit else text[: limit - 1] + "…"


class ToolPipeline:
    def __init__(
        self,
        registry: ToolRegistry,
        *,
        log: Any = None,
        approve: Callable[[str], Any] | None = None,
        dry_run: bool = False,
        dry_run_fn: Callable[[], bool] | None = None,
        confirmations: bool = True,
        timeout_s: float = 60.0,
    ) -> None:
        self.registry = registry
        self.log = log
        self.approve = approve
        self.dry_run = bool(dry_run)
        self.dry_run_fn = dry_run_fn
        self.confirmations = bool(confirmations)
        self.timeout_s = float(timeout_s)
        self.subagents: Any = None
        self.closers: list[Any] = []

    async def aclose(self) -> None:
        for closer in self.closers:
            close = getattr(closer, "aclose", None)
            if close is None:
                continue
            try:
                await close()
            except Exception:
                pass
        self.closers.clear()

    # -------------------------------------------------------------- helpers
    def _log(self, kind: str, **fields: Any) -> None:
        if self.log is None:
            return
        try:
            self.log.append(kind, **fields)
        except Exception:
            pass

    def _is_dry(self) -> bool:
        if self.dry_run_fn is not None:
            try:
                return bool(self.dry_run_fn())
            except Exception:
                pass
        return self.dry_run

    async def _ask(self, summary: str) -> bool:
        if self.approve is None:
            return False
        try:
            res = self.approve(summary)
            if inspect.isawaitable(res):
                res = await res
        except Exception:
            return False
        return res is True

    @staticmethod
    def _render(spec: ToolSpec, value: Any) -> str:
        if isinstance(value, str):
            text = value
        elif value is None:
            text = ""
        else:
            try:
                text = json.dumps(value, ensure_ascii=False, default=str)
            except (TypeError, ValueError):
                text = str(value)
        # Scrub secrets, cards, OTPs and passwords from EVERY tool result
        # before it can reach a cloud model or the action log.
        from ..redact import sensitive_redact
        text = sensitive_redact(text)
        if spec.untrusted and "<untrusted-data" not in text:
            text = fence_untrusted(spec.name, text)
        return text

    # -------------------------------------------------------------- execute
    async def execute(
        self,
        name: str,
        arguments: dict[str, Any] | None = None,
        *,
        approved: bool = False,
        timeout_s: float | None = None,
        source: str = "",
    ) -> ToolResult:
        from ..blackout import block_reason, is_tool_blocked

        if is_tool_blocked(name):
            reason = block_reason(name)
            self._log("tool_blocked_blackout", tool=name, source=source)
            raise PermissionError(reason)
        spec = self.registry.get(name)
        if spec is None:
            raise ToolUnavailable(f"Unknown tool {name!r}.")
        args = dict(arguments or {})
        started = time.monotonic()
        if spec.mutating:
            if self._is_dry():
                preview = f"[dry-run] would call {name} with {_clip(args)}"
                self._log("tool_dry_run", tool=name, arguments=redact(_clip(args)), source=source)
                return ToolResult(name, True, output=preview, dry_run=True)
            if not approved:
                if not self.confirmations:
                    approved = True
                else:
                    summary = f"run {name} with {_clip(args)}"
                    approved = await self._ask(summary)
                    if not approved:
                        self._log("tool_denied", tool=name, source=source)
                        raise PermissionError(f"{name} was not approved.")
        ctx = ToolContext(approved=approved, dry_run=self._is_dry())
        timeout = float(timeout_s if timeout_s is not None else self.timeout_s)
        try:
            async with asyncio.timeout(timeout):
                value = spec.handler(args, ctx)
                if inspect.isawaitable(value):
                    value = await value
        except PermissionError:
            self._log("tool_denied", tool=name, source=source)
            raise
        except ToolUnavailable as exc:
            self._log("tool_call", tool=name, ok=False, error=str(exc)[:300], source=source)
            raise
        except TimeoutError:
            exc = ToolUnavailable(f"{name} timed out after {timeout:.0f}s.")
            self._log("tool_call", tool=name, ok=False, error=str(exc), source=source)
            raise exc from None
        except Exception as exc:
            err = ToolUnavailable(f"{name} failed ({type(exc).__name__}): {exc}")
            self._log("tool_call", tool=name, ok=False, error=str(err)[:300], source=source)
            raise err from exc
        elapsed = round((time.monotonic() - started) * 1000.0, 1)
        text = self._render(spec, value)
        self._log(
            "tool_call",
            tool=name,
            ok=True,
            ms=elapsed,
            source=source,
            arguments=redact(_clip(args)),
        )
        return ToolResult(name, True, output=text, data=value, elapsed_ms=elapsed)

    async def execute_text(
        self,
        text: str,
        *,
        belt: Any = None,
        default_location: str = "",
    ) -> ToolResult:
        """Run a model-written tool request.

        The regex fast lane goes first when ``belt`` is given (simple sentences
        keep working without a model tool call), then a ``tool <name> {json}``
        call through the pipeline.
        """
        raw = (text or "").strip()
        if not raw:
            raise ToolUnavailable("Empty tool call.")
        if belt is not None:
            try:
                requests = match_requests(raw, default_location=default_location)
            except Exception:
                requests = None
            if requests:
                from ..blackout import block_reason, is_tool_blocked

                started = time.monotonic()
                parts: list[str] = []
                for req in requests:
                    if is_tool_blocked(req.tool):
                        self._log("tool_blocked_blackout", tool=req.tool, source="fast_lane")
                        raise PermissionError(block_reason(req.tool))
                    parts.append(await belt.execute_request(req, strict=True))
                out = "\n\n".join(parts)
                elapsed = round((time.monotonic() - started) * 1000.0, 1)
                names = ",".join(r.tool for r in requests)
                self._log("tool_fast_lane", tools=names, ok=True, ms=elapsed)
                return ToolResult(names, True, output=out, elapsed_ms=elapsed)
        call = parse_tool_call(raw)
        if call is None:
            raise ToolUnavailable(
                "Not a tool call. Use `tool <name> {json args}` with one of the listed tools."
            )
        return await self.execute(call.tool, call.arguments)


def build_pipeline(
    belt: Any = None,
    *,
    shell: Any = None,
    files: Any = None,
    mcp: Any = None,
    log: Any = None,
    approve: Callable[[str], Any] | None = None,
    dry_run: bool = False,
    dry_run_fn: Callable[[], bool] | None = None,
    confirmations: bool = True,
    root: Any = None,
    profile: str = "power",
    timeout_s: float = 60.0,
) -> ToolPipeline:
    """Build the standard registry, plugins and pipeline.

    ``profile="core"`` installs the research/mail/calendar tools only.
    ``profile="power"`` also installs shell, files and subagents.
    Enabled MCP servers' tools are always added, whatever the profile.
    """
    from .files import FileTools, file_specs
    from .plugins import PluginManager
    from .shell import ShellTool, shell_specs
    from .subagents import SubagentManager, subagent_specs

    registry = ToolRegistry()
    pipe = ToolPipeline(
        registry,
        log=log,
        approve=approve,
        dry_run=dry_run,
        dry_run_fn=dry_run_fn,
        confirmations=confirmations,
        timeout_s=timeout_s,
    )
    plugins = PluginManager(registry)
    if belt is not None:
        by_source: dict[str, list[ToolSpec]] = {}
        for spec in belt_specs(belt):
            group = spec.source.split(":", 1)[-1]
            by_source.setdefault(group, []).append(spec)
        for group, label in (
            ("research", "web search, fetch, news, weather and YouTube tools"),
            ("mail", "read the inbox or sent mail and send email (asks first)"),
            ("calendar", "read calendar events from the iCal feed"),
        ):
            if group in by_source:
                plugins.add(group, label, by_source[group])

    want_power = profile in ("power", "full")
    if want_power:
        shell = shell if shell is not None else ShellTool(root)
        files = files if files is not None else FileTools(root)
    if shell is not None:
        plugins.add("shell", "run shell commands and manage background jobs", lambda: shell_specs(shell))
    if files is not None:
        plugins.add("files", "read, list, write and edit files inside the workspace", lambda: file_specs(files))
    if want_power:
        manager = SubagentManager(pipe, timeout_s=max(60.0, timeout_s * 3))
        plugins.add("subagents", "start, read and stop background tool workers", lambda: subagent_specs(manager))
        pipe.subagents = manager
        pipe.closers.append(manager)
        from .extra_tools import extra_specs

        for spec in extra_specs():
            registry.register(spec, replace=True)

        import os as _os

        from .artifacts import ArtifactTools, artifact_specs
        from .browser_pack import BrowserTools, browser_specs
        from .code_pack import CodePack, code_specs
        from .desktop_pack import DesktopTools, desktop_specs
        from .web_pack import WebTools, web_specs

        code_root = (
            getattr(files, "root", None)
            or getattr(shell, "root", None)
            or (Path(root).expanduser().resolve() if root else Path(_os.getcwd()).resolve())
        )
        pack_code = CodePack(code_root, shell=shell)
        for spec in code_specs(pack_code):
            registry.register(spec, replace=True)
        pack_artifacts = ArtifactTools(code_root)
        for spec in artifact_specs(pack_artifacts):
            registry.register(spec, replace=True)
        pack_web = WebTools(
            code_root,
            allow_private_urls=bool(getattr(belt, "allow_private_urls", False)),
            transport=getattr(belt, "transport", None),
        )
        for spec in web_specs(pack_web):
            registry.register(spec, replace=True)
        pack_browser = BrowserTools(code_root)
        for spec in browser_specs(pack_browser):
            registry.register(spec, replace=True)
        pack_desktop = DesktopTools(code_root)
        for spec in desktop_specs(pack_desktop):
            registry.register(spec, replace=True)

        async def _tool_search(args: dict[str, Any], _ctx: ToolContext) -> dict[str, Any]:
            query = str(args.get("query") or "").strip().lower()
            terms = [t for t in query.split() if t]
            limit = max(1, min(int(args.get("limit") or 12), 50))
            scored: list[tuple[int, ToolSpec]] = []
            for name in registry.names():
                spec = registry.get(name)
                if spec is None or spec.name == "tool_search":
                    continue
                haystack = (spec.name + " " + spec.description).lower()
                if not terms:
                    score = 1
                else:
                    score = sum(1 for term in terms if term in haystack)
                    if spec.name.lower() in query:
                        score += 3
                if score:
                    scored.append((score, spec))
            scored.sort(key=lambda pair: (-pair[0], pair[1].name))
            tools = [
                {
                    "name": spec.name,
                    "description": spec.description,
                    "mutating": spec.mutating,
                    "parameters": list((spec.parameters.get("properties") or {}).keys()),
                }
                for _, spec in scored[:limit]
            ]
            return {"query": query, "tools": tools, "total": len(scored)}

        registry.register(
            ToolSpec(
                name="tool_search",
                description="Search the available tool registry by keyword to discover the right tool and its arguments.",
                parameters={
                    "type": "object",
                    "properties": {
                        "query": {"type": "string", "description": "Keywords such as 'pdf', 'git', 'spreadsheet', 'download'."},
                        "limit": {"type": "integer", "description": "Maximum tools to return."},
                    },
                    "required": ["query"],
                },
                handler=_tool_search,
                source="builtin",
                parallel_safe=True,
            ),
            replace=True,
        )

    # Register local RAG `docs_ask` tool (local-only, never uploads) when tools are enabled.
    if want_power or any(x is not None for x in (belt, shell, files, mcp)):
        async def _docs_ask_handler(args: dict[str, Any], _ctx: ToolContext) -> str:
            from ..config import _default_data_dir
            from ..rag import LocalRAGStore

            q = str(args.get("question") or args.get("query") or "").strip()
            if not q:
                return "Provide a question to search local documents."
            store = LocalRAGStore(Path(_default_data_dir()) / "rag.db")
            return store.ask(q)["answer"]

        registry.register(
            ToolSpec(
                name="docs_ask",
                description="Search locally ingested documents (RAG) without network access.",
                parameters={
                    "type": "object",
                    "properties": {"question": {"type": "string"}},
                    "required": ["question"],
                },
                handler=_docs_ask_handler,
                mutating=False,
                source="rag",
                untrusted=True,
            ),
            replace=True,
        )
    if shell is not None:
        pipe.closers.append(shell)
    chosen = "power" if want_power else "core"
    for name in plugins.profiles.get(chosen, ()):
        if name in plugins.available():
            plugins.install(name)
    if mcp is not None:
        for spec in mcp_specs(mcp):
            registry.register(spec, replace=True)
    # User-authored single-file plugins (Torvis-inspired kit): approval-pinned,
    # off by default, hash-checked on load. Built-in and MCP tool names win.
    from .user_plugins import UserPluginManager, user_plugin_specs

    user_plugins = UserPluginManager(reserved_names=set(registry.names()))
    for spec in user_plugin_specs(user_plugins):
        registry.register(spec, replace=False)
    pipe.user_plugins = user_plugins
    return pipe
