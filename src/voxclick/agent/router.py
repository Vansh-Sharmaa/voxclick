"""Model router: one cheap structured model call decides how a prompt runs.

The router replaces keyword/regex heuristics. It asks the configured model
for a strict JSON decision describing the request's intent, autonomy and
needed capabilities, and falls back to a safe conversational route when no
model is reachable. Explicit ``/job`` prefixes always route to a job.
"""

from __future__ import annotations

import asyncio
import json
from dataclasses import asdict, dataclass, field
from typing import Any, Sequence

from ..config import Config
from ..types import Message

__all__ = [
    "RouteDecision",
    "route_request",
    "route_request_sync",
    "CANONICAL_INTENTS",
    "EXECUTION_BY_INTENT",
]

CANONICAL_INTENTS = (
    "answer",
    "quick_tool",
    "desktop_action",
    "code_task",
    "research_job",
    "write_job",
    "schedule",
)

EXECUTION_BY_INTENT: dict[str, str] = {
    "answer": "chat",
    "quick_tool": "chat",
    "desktop_action": "desktop",
    "code_task": "job",
    "research_job": "job",
    "write_job": "job",
    "schedule": "chat",
    "job": "job",
    "chat": "chat",
    "desktop": "desktop",
}

_INTENT_ALIASES = {
    "question": "answer",
    "conversation": "answer",
    "chat": "answer",
    "reply": "answer",
    "tool": "quick_tool",
    "single_tool": "quick_tool",
    "weather": "quick_tool",
    "search": "quick_tool",
    "desktop": "desktop_action",
    "screen": "desktop_action",
    "gui": "desktop_action",
    "computer_use": "desktop_action",
    "code": "code_task",
    "coding": "code_task",
    "script": "code_task",
    "build": "code_task",
    "research": "research_job",
    "research_job": "research_job",
    "investigate": "research_job",
    "report": "write_job",
    "write": "write_job",
    "document": "write_job",
    "artifact": "write_job",
    "write_job": "write_job",
    "reminder": "schedule",
    "scheduled": "schedule",
    "job": "job",
}

DEFAULT_CAPABILITIES: tuple[str, ...] = (
    "conversation and questions",
    "desktop screen reading, clicking, typing and app control",
    "web search and fetching pages",
    "shell commands, scripts and local file editing in a durable job workspace",
    "reading PDF, DOCX, XLSX, CSV and text attachments",
    "generating deliverables (documents, spreadsheets, reports, code) in output/",
    "local reminders and scheduled routines",
)

ROUTER_SYSTEM_PROMPT = """You are VoxClick's request router. Classify the user's request into one intent.

Intents:
- answer: conversation, explanation or knowledge question with no tools or artifacts.
- quick_tool: one quick tool lookup (weather, calendar, email list, single search) that answers inline.
- desktop_action: operate the user's screen or apps (click, type, open apps, navigate UI).
- code_task: write, edit, run or debug code or scripts in a workspace.
- research_job: multi-step research that needs web search/fetching and synthesis.
- write_job: create deliverables such as reports, spreadsheets, documents or file exports.
- schedule: create or manage reminders or scheduled routines.

Available capabilities:
{capabilities}

Reply with ONLY one JSON object, no markdown or prose:
{{"intent": "one of the intents", "autonomy": "none|ask|auto", "tools_needed": ["tool names or capabilities"], "title": "short 3-8 word title", "goal": "the standalone task to execute", "reason": "one short sentence", "confidence": 0.0}}

Use "answer" when you are unsure."""


@dataclass
class RouteDecision:
    intent: str
    execution: str
    confidence: float = 0.0
    title: str = ""
    goal: str = ""
    autonomy: str = "none"
    tools_needed: list[str] = field(default_factory=list)
    reason: str = ""
    source: str = "model"  # model | fallback | explicit

    def to_dict(self) -> dict[str, Any]:
        return asdict(self)


def _default_title(text: str, limit: int = 80) -> str:
    clean = " ".join((text or "").split())
    return clean if len(clean) <= limit else clean[: limit - 1].rstrip() + "…"


def _normalize_intent(raw: Any) -> str | None:
    if not isinstance(raw, str):
        return None
    key = raw.strip().lower().replace("-", "_").replace(" ", "_")
    if key in CANONICAL_INTENTS:
        return key
    return _INTENT_ALIASES.get(key)


def _extract_json(raw: str) -> dict[str, Any] | None:
    text = (raw or "").strip()
    if not text:
        return None
    if "```" in text:
        # prefer fenced block content if present
        pieces = text.split("```")
        for piece in pieces[1:]:
            candidate = piece.strip()
            if candidate.lower().startswith("json"):
                candidate = candidate[4:].strip()
            if candidate.startswith("{"):
                text = candidate
                break
    try:
        data = json.loads(text)
        if isinstance(data, dict):
            return data
    except ValueError:
        pass
    decoder = json.JSONDecoder()
    for idx, ch in enumerate(text):
        if ch != "{":
            continue
        try:
            data, _ = decoder.raw_decode(text[idx:])
        except ValueError:
            continue
        if isinstance(data, dict):
            return data
    return None


def _decision_from_data(data: dict[str, Any], text: str) -> RouteDecision | None:
    intent = _normalize_intent(data.get("intent"))
    if intent is None:
        return None
    goal = str(data.get("goal") or "").strip() or text
    title = str(data.get("title") or "").strip() or _default_title(goal)
    confidence = data.get("confidence", 0.7)
    try:
        confidence = max(0.0, min(1.0, float(confidence)))
    except (TypeError, ValueError):
        confidence = 0.7
    tools_raw = data.get("tools_needed") or []
    if isinstance(tools_raw, str):
        tools = [tools_raw] if tools_raw.strip() else []
    elif isinstance(tools_raw, (list, tuple)):
        tools = [str(t).strip() for t in tools_raw if str(t).strip()]
    else:
        tools = []
    autonomy = str(data.get("autonomy") or "none").strip().lower()
    if autonomy not in ("none", "ask", "auto"):
        autonomy = "none"
    return RouteDecision(
        intent=intent,
        execution=EXECUTION_BY_INTENT.get(intent, "chat"),
        confidence=confidence,
        title=title,
        goal=goal,
        autonomy=autonomy,
        tools_needed=tools,
        reason=str(data.get("reason") or "").strip(),
        source="model",
    )


def _explicit_route(text: str) -> RouteDecision | None:
    stripped = text.lstrip()
    lowered = stripped.lower()
    goal = ""
    if lowered.startswith("/job "):
        goal = stripped[5:].strip()
    elif lowered.startswith("job:"):
        goal = stripped[4:].strip()
    if not goal:
        return None
    return RouteDecision(
        intent="job",
        execution="job",
        confidence=1.0,
        title=_default_title(goal),
        goal=goal,
        autonomy="auto",
        reason="explicit job request",
        source="explicit",
    )


def _fallback(text: str, reason: str) -> RouteDecision:
    return RouteDecision(
        intent="answer",
        execution="chat",
        confidence=0.0,
        title=_default_title(text),
        goal=text,
        autonomy="none",
        reason=reason,
        source="fallback",
    )


def _provider_candidates(cfg: Config, provider: Any) -> list[Any]:
    if provider is not None:
        return [provider]
    from .model_router import instantiate_candidates

    candidates, error = instantiate_candidates(cfg, "route")
    if not candidates:
        return [error]
    return candidates


def _resolve_provider(cfg: Config, provider: Any) -> tuple[Any | None, str]:
    if provider is not None:
        return provider, ""
    from .model_router import resolve_provider

    active, _spec, _tier, error = resolve_provider(cfg, "route")
    return active, error


async def route_request(
    text: str,
    *,
    cfg: Config | None = None,
    provider: Any = None,
    capabilities: Sequence[str] | None = None,
    timeout_s: float = 8.0,
) -> RouteDecision:
    """Route ``text`` with one model call; never raises."""
    clean = " ".join((text or "").split())
    if not clean:
        return _fallback("", "empty prompt")
    explicit = _explicit_route(clean)
    if explicit is not None:
        return explicit

    config = cfg or Config()
    provider_items = _provider_candidates(config, provider)
    if not provider_items:
        return _fallback(clean, "model router unavailable")
    if isinstance(provider_items[0], str) and len(provider_items) == 1:
        return _fallback(clean, provider_items[0])

    caps = list(capabilities) if capabilities else list(DEFAULT_CAPABILITIES)
    system = ROUTER_SYSTEM_PROMPT.format(capabilities="\n".join(f"- {c}" for c in caps))
    messages = [Message(role="system", content=system), Message(role="user", content=clean)]

    last_error = ""
    for item in provider_items:
        active_provider = item["provider"] if isinstance(item, dict) else item
        chunks: list[str] = []

        async def _collect(active=active_provider, sink=chunks) -> None:
            stream = active.stream(messages, max_tokens=220)
            async for chunk in stream:
                sink.append(str(chunk))

        try:
            async with asyncio.timeout(timeout_s):
                await _collect()
        except Exception as exc:
            last_error = f"{type(exc).__name__}: {exc}"
            continue
        raw = "".join(chunks).strip()
        data = _extract_json(raw)
        if data is None:
            last_error = "router returned no JSON decision"
            continue
        decision = _decision_from_data(data, clean)
        if decision is None:
            return _fallback(clean, "router returned an unknown intent")
        return decision

    return _fallback(clean, f"router model failed: {last_error}")


def route_request_sync(
    text: str,
    *,
    cfg: Config | None = None,
    provider: Any = None,
    capabilities: Sequence[str] | None = None,
    timeout_s: float = 8.0,
) -> RouteDecision:
    return asyncio.run(
        route_request(
            text,
            cfg=cfg,
            provider=provider,
            capabilities=capabilities,
            timeout_s=timeout_s,
        )
    )
