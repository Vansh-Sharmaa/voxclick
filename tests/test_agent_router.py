from __future__ import annotations

import asyncio

from voxclick.agent.router import route_request, route_request_sync
from voxclick.config import Config


class _ScriptedProvider:
    def __init__(self, text: str) -> None:
        self.text = text
        self.calls: list[list] = []

    async def stream(self, messages, *, images=(), tools=(), max_tokens=800):
        self.calls.append(list(messages))
        for idx in range(0, len(self.text), 24):
            yield self.text[idx : idx + 24]


class _BrokenProvider:
    async def stream(self, messages, *, images=(), tools=(), max_tokens=800):
        raise RuntimeError("model offline")
        yield ""  # pragma: no cover - makes this an async generator


def test_router_uses_model_json_decision():
    provider = _ScriptedProvider(
        '```json\n'
        '{"intent": "research_job", "autonomy": "auto", "tools_needed": ["web_search"], '
        '"title": "AI chip research", "goal": "Research the AI chip market", '
        '"reason": "needs multiple sources", "confidence": 0.92}\n'
        '```'
    )
    decision = asyncio.run(route_request("look into the AI chip market", provider=provider))
    assert decision.intent == "research_job"
    assert decision.execution == "job"
    assert decision.source == "model"
    assert decision.title == "AI chip research"
    assert decision.goal == "Research the AI chip market"
    assert decision.autonomy == "auto"
    assert decision.tools_needed == ["web_search"]
    assert decision.confidence == 0.92
    assert provider.calls


def test_router_normalizes_intent_alias_and_json_prose():
    provider = _ScriptedProvider(
        'Sure! {"intent": "write", "title": "Quarterly deck", "goal": "Build Q3 slides", "confidence": 0.8}'
    )
    decision = asyncio.run(route_request("make me a quarterly deck", provider=provider))
    assert decision.intent == "write_job"
    assert decision.execution == "job"
    assert decision.goal == "Build Q3 slides"


def test_router_unknown_intent_falls_back_to_chat():
    provider = _ScriptedProvider('{"intent": "teleport", "title": "x"}')
    decision = asyncio.run(route_request("hello there", provider=provider))
    assert decision.execution == "chat"
    assert decision.intent == "answer"
    assert decision.source == "fallback"
    assert "unknown intent" in decision.reason


def test_router_provider_failure_falls_back_to_chat():
    decision = asyncio.run(route_request("hello there", provider=_BrokenProvider()))
    assert decision.execution == "chat"
    assert decision.source == "fallback"
    assert "router model failed" in decision.reason
    assert decision.goal == "hello there"


def test_router_missing_provider_falls_back_without_raising():
    cfg = Config(provider="not-a-vendor:model")
    decision = asyncio.run(route_request("hello there", cfg=cfg))
    assert decision.execution == "chat"
    assert decision.source == "fallback"
    assert "provider unavailable" in decision.reason


def test_router_explicit_job_prefix_wins_without_model_call():
    provider = _ScriptedProvider('{"intent": "answer"}')
    decision = asyncio.run(route_request("/job build a csv export", provider=provider))
    assert decision.intent == "job"
    assert decision.execution == "job"
    assert decision.source == "explicit"
    assert decision.goal == "build a csv export"
    assert not provider.calls


def test_router_sync_wrapper():
    provider = _ScriptedProvider('{"intent": "desktop_action", "goal": "click Save", "confidence": 0.7}')
    decision = route_request_sync("click save", provider=provider)
    assert decision.intent == "desktop_action"
    assert decision.execution == "desktop"
