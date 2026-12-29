"""Browser capability pack over the existing Chrome extension loopback bridge.

Every tool goes through the local ``BrowserBridge`` HTTP server
(``127.0.0.1`` only, bearer token) which forwards actions over Chrome Native
Messaging to ``clients/chrome-extension``. Page content is returned as
untrusted data; mutating page actions stay behind ``ToolPipeline`` approval.
"""

from __future__ import annotations

import asyncio
import base64
import re
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any
from urllib.parse import urlsplit

import httpx

from .. import browser_bridge
from . import ToolUnavailable
from .registry import ToolSpec

_DEFAULT_PORT = browser_bridge.DEFAULT_PORT
_DEFAULT_HOST = browser_bridge.DEFAULT_HOST
_MAX_SCREENSHOT_BYTES = 24 * 1024 * 1024


def _sanitize_filename(value: str) -> str:
    name = re.sub(r"[^A-Za-z0-9._ -]+", "_", str(value or "").strip()).strip(" .")
    return name[:100] or "browser-screenshot.png"


def _opt_int(value: Any) -> int | None:
    if value is None or value == "":
        return None
    try:
        return int(value)
    except (TypeError, ValueError):
        return None


class BrowserTools:
    def __init__(
        self,
        root: Any,
        *,
        host: str = _DEFAULT_HOST,
        port: int = _DEFAULT_PORT,
        token: str | None = None,
        data_dir: Any = None,
        transport: Any = None,
        timeout: float = 25.0,
    ) -> None:
        self.root = Path(root).expanduser().resolve()
        self.root.mkdir(parents=True, exist_ok=True)
        if not browser_bridge.is_loopback_host(host):
            raise ValueError(f"browser bridge host must be loopback, got {host!r}")
        self.host = host
        self.port = int(port)
        self._token = token
        self._data_dir = data_dir
        self.transport = transport
        self.timeout = float(timeout)

    @property
    def token(self) -> str:
        if self._token:
            return self._token
        self._token = browser_bridge.load_or_create_token(self._data_dir)
        return self._token

    @property
    def action_url(self) -> str:
        return f"http://{self.host}:{self.port}/action"

    def _client(self) -> httpx.AsyncClient:
        kwargs: dict[str, Any] = {
            "timeout": self.timeout,
            "trust_env": False,
            "headers": {"Authorization": f"Bearer {self.token}"},
        }
        if self.transport is not None:
            kwargs["transport"] = self.transport
        return httpx.AsyncClient(**kwargs)

    async def action(self, action: str, params: dict[str, Any] | None = None) -> Any:
        payload = {"action": action, "params": params or {}}
        try:
            async with self._client() as client:
                response = await client.post(self.action_url, json=payload)
        except httpx.HTTPError as exc:
            raise ToolUnavailable(
                "Could not reach the VoxClick browser bridge. Start VoxClick's browser "
                f"bridge and connect the Chrome extension ({exc})."
            ) from exc
        if response.status_code == 503:
            raise ToolUnavailable(
                "Chrome extension is not connected to the VoxClick browser bridge. "
                "Open Chrome with the VoxClick extension installed."
            )
        if response.status_code >= 400:
            detail = ""
            try:
                body = response.json()
                if isinstance(body, dict):
                    detail = str(body.get("error") or "")
            except ValueError:
                detail = response.text[:200]
            raise ToolUnavailable(
                f"Browser bridge rejected {action} (HTTP {response.status_code}): {detail or 'error'}"
            )
        try:
            body = response.json()
        except ValueError as exc:
            raise ToolUnavailable(f"Browser bridge returned invalid JSON for {action}.") from exc
        if not isinstance(body, dict):
            raise ToolUnavailable(f"Browser bridge returned an unexpected reply for {action}.")
        if not body.get("ok"):
            raise ToolUnavailable(str(body.get("error") or f"Browser action {action} failed."))
        return body.get("result")

    async def tabs(self, query: str = "") -> dict[str, Any]:
        tabs = await self.action("list_tabs")
        items = tabs if isinstance(tabs, list) else []
        clean = str(query or "").strip().lower()
        if clean:
            items = [
                t
                for t in items
                if clean in str(t.get("title", "")).lower() or clean in str(t.get("url", "")).lower()
            ]
        active = next((t for t in items if t.get("active")), None)
        return {"tabs": items, "count": len(items), "active": active}

    async def read(self, tab_id: Any = None, max_length: Any = 8000) -> dict[str, Any]:
        limit = max(200, min(int(max_length or 8000), 40000))
        params: dict[str, Any] = {"maxLength": limit}
        if _opt_int(tab_id) is not None:
            params["tabId"] = _opt_int(tab_id)
        result = await self.action("read_page", params)
        if not isinstance(result, dict):
            return {"page": result}
        return result

    async def navigate(self, url: Any, *, tab_id: Any = None, new_tab: Any = False) -> dict[str, Any]:
        target = str(url or "").strip()
        parts = urlsplit(target)
        if parts.scheme not in ("http", "https") or not parts.hostname:
            raise ToolUnavailable("browser_navigate needs an http(s) URL with a hostname.")
        tid = _opt_int(tab_id)
        if tid is None or bool(new_tab):
            params: dict[str, Any] = {"url": target, "active": True}
            result = await self.action("open_tab", params)
        else:
            result = await self.action("navigate", {"tabId": tid, "url": target})
        return {"ok": True, "navigated": True, "url": target, "result": result}

    async def click(self, selector: Any, tab_id: Any = None) -> dict[str, Any]:
        sel = str(selector or "").strip()
        if not sel:
            raise ToolUnavailable("browser_click requires a CSS selector.")
        params: dict[str, Any] = {"selector": sel}
        if _opt_int(tab_id) is not None:
            params["tabId"] = _opt_int(tab_id)
        result = await self.action("click_selector", params)
        return {"ok": True, "action": "click", "result": result}

    async def type_text(
        self,
        selector: Any,
        text: Any,
        *,
        tab_id: Any = None,
        clear: Any = True,
        submit: Any = False,
    ) -> dict[str, Any]:
        sel = str(selector or "").strip()
        if not sel:
            raise ToolUnavailable("browser_type requires a CSS selector.")
        params: dict[str, Any] = {
            "selector": sel,
            "text": "" if text is None else str(text),
            "clear": bool(clear),
            "submit": bool(submit),
        }
        if _opt_int(tab_id) is not None:
            params["tabId"] = _opt_int(tab_id)
        result = await self.action("type_selector", params)
        return {"ok": True, "action": "type", "result": result}

    async def select(self, selector: Any, value: Any, tab_id: Any = None) -> dict[str, Any]:
        sel = str(selector or "").strip()
        if not sel:
            raise ToolUnavailable("browser_select requires a CSS selector.")
        params: dict[str, Any] = {"selector": sel, "value": "" if value is None else str(value)}
        if _opt_int(tab_id) is not None:
            params["tabId"] = _opt_int(tab_id)
        result = await self.action("select_option", params)
        return {"ok": True, "action": "select", "result": result}

    async def fill_form(
        self,
        fields: Any,
        *,
        tab_id: Any = None,
        submit_selector: Any = "",
        submit: Any = False,
    ) -> dict[str, Any]:
        if not isinstance(fields, list) or not fields:
            raise ToolUnavailable("browser_fill_form requires fields: [{selector, value}].")
        filled: list[dict[str, Any]] = []
        for index, field in enumerate(fields):
            if not isinstance(field, dict):
                raise ToolUnavailable(f"Field {index} must be an object with selector and value.")
            selector = str(field.get("selector") or "").strip()
            if not selector:
                raise ToolUnavailable(f"Field {index} is missing a selector.")
            kind = str(field.get("type") or "text").strip().lower()
            if kind in ("select", "dropdown", "option"):
                step = await self.select(selector, field.get("value", ""), tab_id)
            elif kind in ("check", "checkbox", "radio"):
                if bool(field.get("value", True)):
                    step = await self.click(selector, tab_id)
            else:
                step = await self.type_text(
                    selector,
                    field.get("value", ""),
                    tab_id=tab_id,
                    clear=field.get("clear", True),
                    submit=field.get("submit", False),
                )
            filled.append({"selector": selector, "ok": True, "result": step.get("result")})
        submitted = False
        target_submit = str(submit_selector or "").strip()
        if target_submit:
            await self.click(target_submit, tab_id)
            submitted = True
        elif bool(submit) and filled:
            last_selector = str(fields[-1].get("selector") or "")
            await self.type_text(last_selector, "", tab_id=tab_id, clear=False, submit=True)
            submitted = True
        return {"ok": True, "action": "fill_form", "filled": filled, "submitted": submitted}

    async def scroll(
        self,
        *,
        direction: str = "down",
        amount: Any = 600,
        selector: str = "",
        tab_id: Any = None,
    ) -> dict[str, Any]:
        params: dict[str, Any] = {"direction": str(direction or "down").lower(), "amount": int(amount or 600)}
        if str(selector or "").strip():
            params["selector"] = str(selector).strip()
        if _opt_int(tab_id) is not None:
            params["tabId"] = _opt_int(tab_id)
        result = await self.action("scroll", params)
        return {"ok": True, "action": "scroll", "result": result}

    async def extract(
        self,
        *,
        mode: str = "all",
        selector: str = "",
        max_items: Any = 80,
        max_length: Any = 12000,
        tab_id: Any = None,
    ) -> dict[str, Any]:
        allowed = {"all", "text", "links", "headings", "tables", "forms", "meta", "images"}
        chosen = str(mode or "all").strip().lower()
        if chosen not in allowed:
            raise ToolUnavailable(f"browser_extract mode must be one of: {', '.join(sorted(allowed))}.")
        params: dict[str, Any] = {
            "mode": chosen,
            "maxItems": max(1, min(int(max_items or 80), 300)),
            "maxLength": max(200, min(int(max_length or 12000), 40000)),
        }
        if str(selector or "").strip():
            params["selector"] = str(selector).strip()
        if _opt_int(tab_id) is not None:
            params["tabId"] = _opt_int(tab_id)
        result = await self.action("extract", params)
        return result if isinstance(result, dict) else {"extract": result}

    async def screenshot(self, *, path: str = "", tab_id: Any = None) -> dict[str, Any]:
        params: dict[str, Any] = {"format": "png"}
        if _opt_int(tab_id) is not None:
            params["tabId"] = _opt_int(tab_id)
        result = await self.action("screenshot", params)
        data_url = ""
        if isinstance(result, dict):
            data_url = str(result.get("dataUrl") or result.get("data_url") or "")
        match = re.match(r"^data:image/(?:png|jpeg|jpg);base64,(.+)$", data_url, re.S)
        if not match:
            raise ToolUnavailable("Browser screenshot did not return a PNG data URL.")
        try:
            raw = base64.b64decode(match.group(1), validate=True)
        except (ValueError, TypeError) as exc:
            raise ToolUnavailable("Browser screenshot data was not valid base64.") from exc
        if len(raw) > _MAX_SCREENSHOT_BYTES:
            raise ToolUnavailable("Browser screenshot exceeded the 24 MB size limit.")
        rel = self._write_bytes(raw, path, "tmp/browser-screenshot.png")
        return {
            "ok": True,
            "path": rel,
            "bytes": len(raw),
            "artifacts": [rel] if rel.startswith("output/") else [],
            "tab": {
                "id": result.get("tabId") if isinstance(result, dict) else None,
                "url": result.get("url") if isinstance(result, dict) else "",
                "title": result.get("title") if isinstance(result, dict) else "",
            },
            "message": f"Saved browser screenshot to {rel} ({len(raw)} bytes).",
        }

    def _write_bytes(self, data: bytes, path: str, default_rel: str) -> str:
        raw = str(path or "").strip().replace("\\", "/")
        if not raw:
            raw = default_rel
        elif raw.endswith("/") or raw in (".", "tmp", "output"):
            raw = raw.rstrip("/") + "/" + Path(default_rel).name
        elif "/" not in raw and not raw.startswith("."):
            raw = "tmp/" + _sanitize_filename(raw)
        candidate = Path(raw).expanduser()
        target = (candidate if candidate.is_absolute() else self.root / candidate).resolve()
        if not target.is_relative_to(self.root):
            raise PermissionError("Refused: screenshot path is outside the workspace.")
        if target.exists() and target.is_dir():
            target = target / Path(default_rel).name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        return target.relative_to(self.root).as_posix()

    async def wait_for(
        self,
        *,
        condition: str = "load",
        value: str = "",
        timeout_s: Any = 15,
        poll_s: Any = 0.5,
        tab_id: Any = None,
    ) -> dict[str, Any]:
        kind = str(condition or "load").strip().lower()
        if kind not in ("load", "selector", "text", "url"):
            raise ToolUnavailable("browser_wait condition must be load, selector, text or url.")
        needle = str(value or "").strip()
        if kind in ("selector", "text", "url") and not needle:
            raise ToolUnavailable(f"browser_wait condition '{kind}' requires a non-empty value.")
        timeout = max(0.05, min(float(timeout_s or 15), 60.0))
        poll = max(0.01, min(float(poll_s or 0.5), 5.0))
        tid = _opt_int(tab_id)
        deadline = time.monotonic() + timeout
        attempts = 0
        last: Any = None
        while True:
            attempts += 1
            try:
                matched, last = await self._wait_probe(kind, needle, tid)
            except ToolUnavailable:
                if attempts > 1 and time.monotonic() >= deadline:
                    raise
                matched, last = False, last
            if matched:
                return {"ok": True, "matched": True, "condition": kind, "value": needle, "attempts": attempts, "observed": last}
            if time.monotonic() >= deadline:
                raise ToolUnavailable(
                    f"Timed out after {timeout:.1f}s waiting for {kind}"
                    + (f" {needle!r}" if needle else "")
                    + f" (attempts={attempts})."
                )
            await asyncio.sleep(poll)

    async def _wait_probe(self, kind: str, needle: str, tab_id: int | None) -> tuple[bool, Any]:
        if kind == "selector":
            params: dict[str, Any] = {"mode": "probe", "selector": needle}
            if tab_id is not None:
                params["tabId"] = tab_id
            probe = await self.action("extract", params)
            exists = bool(isinstance(probe, dict) and probe.get("exists"))
            return exists, probe
        if kind == "load":
            tabs = await self.action("list_tabs")
            items = tabs if isinstance(tabs, list) else []
            candidates = [t for t in items if tab_id is None or t.get("id") == tab_id]
            target = next((t for t in candidates if t.get("active")), candidates[0] if candidates else None)
            matched = bool(target and str(target.get("status", "")).lower() == "complete")
            return matched, target
        params = {"maxLength": 20000}
        if tab_id is not None:
            params["tabId"] = tab_id
        page = await self.action("read_page", params)
        if not isinstance(page, dict):
            return False, page
        if kind == "text":
            return needle.lower() in str(page.get("text") or "").lower(), {
                "url": page.get("url"),
                "title": page.get("title"),
            }
        url = str(page.get("url") or "")
        return needle.lower() in url.lower(), {"url": url, "title": page.get("title")}


def wait_for_user(
    question: Any,
    *,
    reason: str = "",
    url: str = "",
    done_when_url_contains: str = "",
) -> dict[str, Any]:
    clean = " ".join(str(question or "").split())
    if not clean:
        raise ToolUnavailable("wait_for_user requires a clear question or step for the user.")
    wait: dict[str, Any] = {
        "step": clean,
        "kind": "user",
        "asked_at": datetime.now(timezone.utc).isoformat(timespec="seconds"),
    }
    if reason:
        wait["reason"] = " ".join(str(reason).split())[:400]
    if url:
        parts = urlsplit(str(url).strip())
        if parts.scheme not in ("http", "https") or not parts.hostname:
            raise ToolUnavailable("wait_for_user url must be http(s).")
        wait["page"] = str(url).strip()
    if done_when_url_contains:
        wait["done_when_url_contains"] = str(done_when_url_contains).strip()[:200]
    return {
        "ok": True,
        "waiting": wait,
        "status": "waiting",
        "message": f"Waiting for user: {clean}",
    }


def browser_specs(tools: BrowserTools) -> list[ToolSpec]:
    def _tid(a: dict[str, Any]) -> Any:
        return a.get("tab_id")

    return [
        ToolSpec(
            name="browser_tabs",
            description="List open Chrome tabs (id, title, url, active, status), optionally filtered by query.",
            parameters={
                "type": "object",
                "properties": {"query": {"type": "string", "description": "Filter tabs by title or URL substring."}},
            },
            handler=lambda a, _c: tools.tabs(query=a.get("query", "")),
            source="plugin:browser",
            untrusted=True,
            risk="low",
            parallel_safe=True,
        ),
        ToolSpec(
            name="browser_read",
            description="Read the active (or selected) Chrome tab: title, URL, visible text and interactive elements with CSS selectors.",
            parameters={
                "type": "object",
                "properties": {
                    "tab_id": {"type": "integer", "description": "Chrome tab id from browser_tabs."},
                    "max_length": {"type": "integer", "description": "Max characters of page text (200-40000)."},
                },
            },
            handler=lambda a, _c: tools.read(_tid(a), max_length=a.get("max_length", 8000)),
            source="plugin:browser",
            untrusted=True,
            risk="low",
            parallel_safe=True,
        ),
        ToolSpec(
            name="browser_navigate",
            description="Open an http(s) URL in a new Chrome tab (default) or navigate an existing tab by tab_id.",
            parameters={
                "type": "object",
                "properties": {
                    "url": {"type": "string"},
                    "tab_id": {"type": "integer"},
                    "new_tab": {"type": "boolean", "description": "Open in a new tab (default true when no tab_id)."},
                },
                "required": ["url"],
            },
            handler=lambda a, _c: tools.navigate(a.get("url", ""), tab_id=_tid(a), new_tab=a.get("new_tab", a.get("tab_id") is None)),
            mutating=True,
            source="plugin:browser",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="browser_click",
            description="Click an element in the Chrome tab by CSS selector (scrolls into view and focuses first).",
            parameters={
                "type": "object",
                "properties": {
                    "selector": {"type": "string"},
                    "tab_id": {"type": "integer"},
                },
                "required": ["selector"],
            },
            handler=lambda a, _c: tools.click(a.get("selector", ""), tab_id=_tid(a)),
            mutating=True,
            source="plugin:browser",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="browser_type",
            description="Type text into an input/textarea/contenteditable matched by CSS selector; optionally clear first and submit the form.",
            parameters={
                "type": "object",
                "properties": {
                    "selector": {"type": "string"},
                    "text": {"type": "string"},
                    "tab_id": {"type": "integer"},
                    "clear": {"type": "boolean"},
                    "submit": {"type": "boolean"},
                },
                "required": ["selector", "text"],
            },
            handler=lambda a, _c: tools.type_text(
                a.get("selector", ""),
                a.get("text", ""),
                tab_id=_tid(a),
                clear=a.get("clear", True),
                submit=a.get("submit", False),
            ),
            mutating=True,
            source="plugin:browser",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="browser_select",
            description="Choose an option in a <select> element matched by CSS selector.",
            parameters={
                "type": "object",
                "properties": {
                    "selector": {"type": "string"},
                    "value": {"type": "string"},
                    "tab_id": {"type": "integer"},
                },
                "required": ["selector", "value"],
            },
            handler=lambda a, _c: tools.select(a.get("selector", ""), a.get("value", ""), tab_id=_tid(a)),
            mutating=True,
            source="plugin:browser",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="browser_fill_form",
            description="Fill multiple form fields in order (text/select/checkbox) and optionally submit.",
            parameters={
                "type": "object",
                "properties": {
                    "fields": {
                        "type": "array",
                        "description": "Fields to fill: [{selector, value, type?: text|select|checkbox, clear?: true, submit?: false}].",
                        "items": {"type": "object"},
                    },
                    "tab_id": {"type": "integer"},
                    "submit_selector": {"type": "string", "description": "Optional CSS selector for the submit button."},
                    "submit": {"type": "boolean", "description": "Press Enter in the last field to submit."},
                },
                "required": ["fields"],
            },
            handler=lambda a, _c: tools.fill_form(
                a.get("fields"),
                tab_id=_tid(a),
                submit_selector=a.get("submit_selector", ""),
                submit=a.get("submit", False),
            ),
            mutating=True,
            source="plugin:browser",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="browser_scroll",
            description="Scroll the page or a scrollable element up/down/left/right/top/bottom.",
            parameters={
                "type": "object",
                "properties": {
                    "direction": {"type": "string", "description": "up|down|left|right|top|bottom."},
                    "amount": {"type": "integer", "description": "Pixels to scroll (default 600)."},
                    "selector": {"type": "string", "description": "Optional scrollable element selector."},
                    "tab_id": {"type": "integer"},
                },
            },
            handler=lambda a, _c: tools.scroll(
                direction=a.get("direction", "down"),
                amount=a.get("amount", 600),
                selector=a.get("selector", ""),
                tab_id=_tid(a),
            ),
            mutating=True,
            source="plugin:browser",
            risk="low",
            parallel_safe=False,
        ),
        ToolSpec(
            name="browser_extract",
            description="Extract structured data from the Chrome tab: tables, links, headings, forms, images, meta or all.",
            parameters={
                "type": "object",
                "properties": {
                    "mode": {"type": "string", "description": "all|text|links|headings|tables|forms|images|meta."},
                    "selector": {"type": "string", "description": "Optional container selector to scope extraction."},
                    "max_items": {"type": "integer"},
                    "max_length": {"type": "integer"},
                    "tab_id": {"type": "integer"},
                },
            },
            handler=lambda a, _c: tools.extract(
                mode=a.get("mode", "all"),
                selector=a.get("selector", ""),
                max_items=a.get("max_items", 80),
                max_length=a.get("max_length", 12000),
                tab_id=_tid(a),
            ),
            source="plugin:browser",
            untrusted=True,
            risk="low",
            parallel_safe=True,
        ),
        ToolSpec(
            name="browser_screenshot",
            description="Capture a PNG screenshot of the visible Chrome tab and save it inside the workspace.",
            parameters={
                "type": "object",
                "properties": {
                    "path": {"type": "string", "description": "Workspace path (default tmp/browser-screenshot.png; use output/... for deliverables)."},
                    "tab_id": {"type": "integer"},
                },
            },
            handler=lambda a, _c: tools.screenshot(path=a.get("path", ""), tab_id=_tid(a)),
            mutating=True,
            source="plugin:browser",
            risk="low",
            parallel_safe=False,
        ),
        ToolSpec(
            name="browser_wait",
            description="Wait until a Chrome tab finishes loading, a selector appears, text appears, or the URL contains a value.",
            parameters={
                "type": "object",
                "properties": {
                    "condition": {"type": "string", "description": "load|selector|text|url."},
                    "value": {"type": "string", "description": "Selector / text / URL substring to wait for."},
                    "timeout_s": {"type": "number", "description": "Max seconds (default 15)."},
                    "poll_s": {"type": "number", "description": "Poll interval seconds (default 0.5)."},
                    "tab_id": {"type": "integer"},
                },
                "required": ["condition"],
            },
            handler=lambda a, _c: tools.wait_for(
                condition=a.get("condition", "load"),
                value=a.get("value", ""),
                timeout_s=a.get("timeout_s", 15),
                poll_s=a.get("poll_s", 0.5),
                tab_id=_tid(a),
            ),
            source="plugin:browser",
            untrusted=True,
            risk="low",
            parallel_safe=True,
        ),
        ToolSpec(
            name="wait_for_user",
            description=(
                "Pause the job when human input is required (login, OTP, signature, approval). "
                "State the exact step the user must complete; optional url and done_when_url_contains."
            ),
            parameters={
                "type": "object",
                "properties": {
                    "question": {"type": "string", "description": "What the user needs to do."},
                    "reason": {"type": "string", "description": "Brief context why the job is waiting."},
                    "url": {"type": "string", "description": "Optional http(s) page the user should complete."},
                    "done_when_url_contains": {"type": "string", "description": "Optional URL fragment that resolves the wait."},
                },
                "required": ["question"],
            },
            handler=lambda a, _c: wait_for_user(
                a.get("question", ""),
                reason=a.get("reason", ""),
                url=a.get("url", ""),
                done_when_url_contains=a.get("done_when_url_contains", ""),
            ),
            source="plugin:browser",
            risk="low",
            parallel_safe=False,
        ),
    ]
