"""Provider-native tool calling with a text-protocol fallback.

The brain's provider contract streams text. This module builds a richer turn
abstraction for the agent loop: the model can either stream text or request
tool calls natively (OpenAI Chat Completions, OpenAI Responses, Anthropic
Messages, Google Gemini), and every other provider falls back to the
``tool <name> {json}`` text protocol.
"""

from __future__ import annotations

import json
import re
from dataclasses import dataclass, field
from typing import Any, Callable, Sequence

from ..providers._http import sse_json
from ..providers.anthropic import API_VERSION, AnthropicProvider
from ..providers.base import ProviderError
from ..providers.gemini import GeminiProvider
from ..providers.openai_compatible import OpenAICompatibleProvider
from ..providers.openai_responses import OpenAIResponses
from ..redact import redact_provider_text
from ..types import Message, ToolSpec

__all__ = [
    "ToolCall",
    "LLMMessage",
    "ModelTurn",
    "complete_turn",
    "message_to_dict",
    "message_from_dict",
    "render_transcript",
]

_TOOL_LINE_RE = re.compile(
    r"^[ \t]*(?:tool|call)\s+([A-Za-z0-9_.:-]+)\s*(\{.*\})?[ \t]*$", re.MULTILINE
)
_FINAL_TAG_RE = re.compile(r"<ANSWER>|<WAIT_FOR>", re.IGNORECASE)


@dataclass
class ToolCall:
    id: str
    name: str
    arguments: dict[str, Any] = field(default_factory=dict)
    thought_signature: str = ""


@dataclass
class LLMMessage:
    role: str  # system | user | assistant | tool
    content: str = ""
    tool_calls: list[ToolCall] = field(default_factory=list)
    tool_call_id: str = ""
    name: str = ""


@dataclass
class ModelTurn:
    text: str = ""
    tool_calls: list[ToolCall] = field(default_factory=list)
    input_tokens: int | None = None
    output_tokens: int | None = None
    native: bool = False


def message_to_dict(message: LLMMessage) -> dict[str, Any]:
    return {
        "role": message.role,
        "content": message.content,
        "tool_call_id": message.tool_call_id,
        "name": message.name,
        "tool_calls": [
            {
                "id": tc.id,
                "name": tc.name,
                "arguments": tc.arguments,
                "thought_signature": tc.thought_signature,
            }
            for tc in message.tool_calls
        ],
    }


def message_from_dict(data: dict[str, Any]) -> LLMMessage:
    raw_calls = data.get("tool_calls") or []
    calls: list[ToolCall] = []
    if isinstance(raw_calls, list):
        for item in raw_calls:
            if not isinstance(item, dict):
                continue
            calls.append(
                ToolCall(
                    id=str(item.get("id") or ""),
                    name=str(item.get("name") or ""),
                    arguments=item.get("arguments") if isinstance(item.get("arguments"), dict) else {},
                    thought_signature=str(item.get("thought_signature") or ""),
                )
            )
    return LLMMessage(
        role=str(data.get("role") or "user"),
        content=str(data.get("content") or ""),
        tool_calls=calls,
        tool_call_id=str(data.get("tool_call_id") or ""),
        name=str(data.get("name") or ""),
    )


def _parse_arguments(raw: Any) -> dict[str, Any]:
    if isinstance(raw, dict):
        return raw
    if not isinstance(raw, str) or not raw.strip():
        return {}
    try:
        parsed = json.loads(raw)
    except ValueError:
        return {}
    return parsed if isinstance(parsed, dict) else {}


def _arguments_json(arguments: dict[str, Any]) -> str:
    return json.dumps(arguments or {}, ensure_ascii=False, default=str)


def _emit_delta(callback: Callable[[str], Any] | None, text: str) -> None:
    if callback is None or not text:
        return
    try:
        callback(text)
    except Exception:
        pass


def _tool_schemas(tools: Sequence[ToolSpec]) -> list[dict[str, Any]]:
    schemas: list[dict[str, Any]] = []
    for tool in tools:
        schemas.append(
            {
                "name": tool.name,
                "description": tool.description,
                "parameters": tool.parameters or {"type": "object", "properties": {}},
            }
        )
    return schemas


_GEMINI_DROPPED_SCHEMA_KEYS = frozenset(
    {
        "additionalProperties",
        "$schema",
        "$id",
        "$defs",
        "definitions",
        "$ref",
        "strict",
        "default",
        "examples",
        "const",
        "allOf",
        "oneOf",
        "not",
    }
)


def _gemini_schema(schema: Any) -> dict[str, Any]:
    """Reduce a JSON Schema to the OpenAPI subset Gemini function calls accept."""
    if not isinstance(schema, dict):
        return {"type": "string"}
    out: dict[str, Any] = {}
    for key, value in schema.items():
        if key in _GEMINI_DROPPED_SCHEMA_KEYS:
            continue
        if key == "properties" and isinstance(value, dict):
            out["properties"] = {
                str(name): _gemini_schema(prop) for name, prop in value.items()
            }
        elif key == "items":
            if isinstance(value, dict):
                out["items"] = _gemini_schema(value)
            elif isinstance(value, list) and value:
                out["items"] = _gemini_schema(value[0])
        elif key == "required":
            if isinstance(value, list):
                names = [str(v) for v in value if str(v)]
                if names:
                    out["required"] = names
        elif key == "anyOf" and isinstance(value, list):
            variants = [_gemini_schema(v) for v in value if isinstance(v, dict)]
            if variants:
                out["anyOf"] = variants
        else:
            out[key] = value
    kind = out.get("type")
    if isinstance(kind, list):
        non_null = [str(v) for v in kind if str(v).lower() != "null"]
        if len(non_null) != len(kind):
            out["nullable"] = True
        if non_null:
            out["type"] = non_null[0]
        else:
            out.pop("type", None)
    if out.get("type") == "object" and "properties" not in out:
        out["properties"] = {}
    if out.get("type") == "array" and "items" not in out:
        out["items"] = {"type": "object"}
    return out


def _gemini_tool_schemas(tools: Sequence[ToolSpec]) -> list[dict[str, Any]]:
    schemas: list[dict[str, Any]] = []
    for tool in tools:
        parameters = _gemini_schema(tool.parameters or {"type": "object", "properties": {}})
        if parameters.get("type") != "object":
            parameters = {"type": "object", "properties": {}}
        schemas.append(
            {
                "name": tool.name,
                "description": tool.description,
                "parameters": parameters,
            }
        )
    return schemas


def render_transcript(messages: Sequence[LLMMessage]) -> str:
    blocks: list[str] = []
    for message in messages:
        if message.role == "assistant":
            lines: list[str] = []
            if message.content.strip():
                lines.append(message.content.strip())
            for tc in message.tool_calls:
                lines.append(f"tool {tc.name} {_arguments_json(tc.arguments)}")
            blocks.append("Assistant:\n" + ("\n".join(lines) if lines else ""))
        elif message.role == "tool":
            blocks.append(f"[{message.name} result]\n{message.content}")
        elif message.role == "system":
            continue
        else:
            blocks.append(f"User:\n{message.content}")
    return "\n\n".join(blocks)


def _parse_text_tool_calls(text: str) -> list[ToolCall]:
    if _FINAL_TAG_RE.search(text or ""):
        return []
    calls: list[ToolCall] = []
    for match in _TOOL_LINE_RE.finditer(text or ""):
        name = match.group(1).strip()
        if not name:
            continue
        args = _parse_arguments(match.group(2) or "{}")
        calls.append(ToolCall(id=f"call_txt_{len(calls) + 1}", name=name, arguments=args))
    return calls


def _serialize_tool_specs(tools: Sequence[ToolSpec]) -> list[ToolSpec]:
    return [
        ToolSpec(
            name=t.name,
            description=t.description,
            parameters=t.parameters or {"type": "object", "properties": {}},
        )
        for t in tools
    ]


async def complete_turn(
    provider: Any,
    system: str,
    messages: Sequence[LLMMessage],
    *,
    tools: Sequence[ToolSpec] = (),
    on_delta: Callable[[str], Any] | None = None,
    max_tokens: int = 1200,
) -> ModelTurn:
    """Run one model turn, preferring provider-native tool calling."""
    if isinstance(provider, GeminiProvider):
        return await _gemini_turn(provider, system, messages, tools, on_delta, max_tokens)
    if isinstance(provider, AnthropicProvider):
        return await _anthropic_turn(provider, system, messages, tools, on_delta, max_tokens)
    if isinstance(provider, OpenAIResponses):
        return await _responses_turn(provider, system, messages, tools, on_delta, max_tokens)
    if isinstance(provider, OpenAICompatibleProvider):
        return await _openai_compatible_turn(provider, system, messages, tools, on_delta, max_tokens)
    return await _text_fallback_turn(provider, system, messages, tools, on_delta, max_tokens)


# --------------------------------------------------------------- OpenAI chat
def _openai_messages(system: str, messages: Sequence[LLMMessage]) -> list[dict[str, Any]]:
    out: list[dict[str, Any]] = []
    if system:
        out.append({"role": "system", "content": system})
    for m in messages:
        if m.role == "assistant" and m.tool_calls:
            out.append(
                {
                    "role": "assistant",
                    "content": m.content or None,
                    "tool_calls": [
                        {
                            "id": tc.id,
                            "type": "function",
                            "function": {"name": tc.name, "arguments": _arguments_json(tc.arguments)},
                        }
                        for tc in m.tool_calls
                    ],
                }
            )
        elif m.role == "tool":
            out.append(
                {
                    "role": "tool",
                    "tool_call_id": m.tool_call_id,
                    "name": m.name,
                    "content": m.content,
                }
            )
        elif m.role == "assistant":
            out.append({"role": "assistant", "content": m.content or ""})
        elif m.role == "user":
            out.append({"role": "user", "content": m.content})
    return out


async def _openai_compatible_turn(
    provider: OpenAICompatibleProvider,
    system: str,
    messages: Sequence[LLMMessage],
    tools: Sequence[ToolSpec],
    on_delta: Callable[[str], Any] | None,
    max_tokens: int,
) -> ModelTurn:
    if not provider.base_url:
        raise ProviderError(f"no base URL for {getattr(provider, 'vendor', 'provider')}")
    payload = provider.payload([Message(role="user", content="")], [], max_tokens)
    payload["messages"] = _openai_messages(system, messages)
    if tools:
        payload["tools"] = [
            {"type": "function", "function": schema} for schema in _tool_schemas(tools)
        ]
        payload["tool_choice"] = "auto"
    else:
        payload.pop("tools", None)

    text_parts: list[str] = []
    tool_slots: dict[int, dict[str, str]] = {}
    input_tokens: int | None = None
    output_tokens: int | None = None
    async for ev in sse_json(
        f"{provider.base_url}/chat/completions",
        headers=provider.headers(),
        payload=payload,
        base_url=provider.base_url,
    ):
        if "error" in ev:
            err = ev["error"]
            msg = err.get("message", "") if isinstance(err, dict) else str(err)
            raise ProviderError(
                f"{getattr(provider, 'vendor', 'provider')} error: {redact_provider_text(msg)[:200]}"
            )
        for choice in ev.get("choices") or []:
            delta = choice.get("delta") or {}
            text = delta.get("content")
            if isinstance(text, str) and text:
                text_parts.append(text)
                _emit_delta(on_delta, text)
            for raw_call in delta.get("tool_calls") or []:
                index = int(raw_call.get("index", len(tool_slots)))
                slot = tool_slots.setdefault(index, {"id": "", "name": "", "arguments": ""})
                if raw_call.get("id"):
                    slot["id"] = str(raw_call["id"])
                fn = raw_call.get("function") or {}
                if fn.get("name"):
                    slot["name"] += str(fn["name"])
                if fn.get("arguments"):
                    slot["arguments"] += str(fn["arguments"])
        usage = ev.get("usage")
        if isinstance(usage, dict):
            input_tokens = usage.get("prompt_tokens")
            output_tokens = usage.get("completion_tokens")

    calls: list[ToolCall] = []
    for index in sorted(tool_slots):
        slot = tool_slots[index]
        if not slot["name"]:
            continue
        calls.append(
            ToolCall(
                id=slot["id"] or f"call_{index}",
                name=slot["name"],
                arguments=_parse_arguments(slot["arguments"]),
            )
        )
    return ModelTurn(
        text="".join(text_parts),
        tool_calls=calls,
        input_tokens=input_tokens,
        output_tokens=output_tokens,
        native=True,
    )


# ----------------------------------------------------------------- Anthropic
def _anthropic_messages(messages: Sequence[LLMMessage]) -> list[dict[str, Any]]:
    convo: list[dict[str, Any]] = []

    def push(role: str, blocks: list[dict[str, Any]]) -> None:
        if not blocks:
            return
        if convo and convo[-1]["role"] == role:
            convo[-1]["content"].extend(blocks)
        else:
            convo.append({"role": role, "content": list(blocks)})

    for m in messages:
        if m.role == "assistant":
            blocks: list[dict[str, Any]] = []
            if m.content.strip():
                blocks.append({"type": "text", "text": m.content})
            for tc in m.tool_calls:
                blocks.append(
                    {
                        "type": "tool_use",
                        "id": tc.id,
                        "name": tc.name,
                        "input": tc.arguments or {},
                    }
                )
            push("assistant", blocks)
        elif m.role == "tool":
            push(
                "user",
                [
                    {
                        "type": "tool_result",
                        "tool_use_id": m.tool_call_id,
                        "content": m.content,
                    }
                ],
            )
        elif m.role == "user":
            push("user", [{"type": "text", "text": m.content}])
    return convo


async def _anthropic_turn(
    provider: AnthropicProvider,
    system: str,
    messages: Sequence[LLMMessage],
    tools: Sequence[ToolSpec],
    on_delta: Callable[[str], Any] | None,
    max_tokens: int,
) -> ModelTurn:
    if not provider._key:
        raise ProviderError("no Anthropic API key (set ANTHROPIC_API_KEY)")
    payload: dict[str, Any] = {
        "model": provider.model,
        "max_tokens": max_tokens,
        "messages": _anthropic_messages(messages),
        "stream": True,
    }
    if system:
        payload["system"] = system
    if tools:
        payload["tools"] = [
            {
                "name": schema["name"],
                "description": schema["description"],
                "input_schema": schema["parameters"],
            }
            for schema in _tool_schemas(tools)
        ]
    headers = {
        "x-api-key": provider._key,
        "anthropic-version": API_VERSION,
        "content-type": "application/json",
    }
    text_parts: list[str] = []
    tool_slots: dict[int, dict[str, str]] = {}
    input_tokens: int | None = None
    output_tokens: int | None = None
    async for ev in sse_json(
        f"{provider.base_url}/messages",
        headers=headers,
        payload=payload,
        base_url=provider.base_url,
    ):
        kind = ev.get("type")
        if kind == "content_block_start":
            index = int(ev.get("index", len(tool_slots)))
            block = ev.get("content_block") or {}
            if block.get("type") == "tool_use":
                tool_slots[index] = {
                    "id": str(block.get("id") or f"call_{index}"),
                    "name": str(block.get("name") or ""),
                    "arguments": "",
                }
            elif block.get("type") == "text" and block.get("text"):
                text_parts.append(str(block["text"]))
                _emit_delta(on_delta, str(block["text"]))
        elif kind == "content_block_delta":
            delta = ev.get("delta") or {}
            if delta.get("type") == "text_delta":
                text = delta.get("text")
                if isinstance(text, str) and text:
                    text_parts.append(text)
                    _emit_delta(on_delta, text)
            elif delta.get("type") == "input_json_delta":
                index = int(ev.get("index", 0))
                slot = tool_slots.setdefault(index, {"id": f"call_{index}", "name": "", "arguments": ""})
                slot["arguments"] += str(delta.get("partial_json") or "")
        elif kind == "message_start":
            usage = (ev.get("message") or {}).get("usage") or {}
            input_tokens = usage.get("input_tokens")
        elif kind == "message_delta":
            usage = ev.get("usage") or {}
            output_tokens = usage.get("output_tokens")
        elif kind == "error":
            raise ProviderError(f"Anthropic error: {(ev.get('error') or {}).get('type', 'unknown')}")
        elif kind == "message_stop":
            break

    calls: list[ToolCall] = []
    for index in sorted(tool_slots):
        slot = tool_slots[index]
        if not slot["name"]:
            continue
        calls.append(
            ToolCall(
                id=slot["id"] or f"call_{index}",
                name=slot["name"],
                arguments=_parse_arguments(slot["arguments"]),
            )
        )
    return ModelTurn(
        text="".join(text_parts),
        tool_calls=calls,
        input_tokens=input_tokens,
        output_tokens=output_tokens,
        native=True,
    )


# -------------------------------------------------------------------- Gemini
def _gemini_contents(messages: Sequence[LLMMessage]) -> list[dict[str, Any]]:
    contents: list[dict[str, Any]] = []

    def push(role: str, parts: list[dict[str, Any]]) -> None:
        if not parts:
            return
        if contents and contents[-1]["role"] == role:
            contents[-1]["parts"].extend(parts)
        else:
            contents.append({"role": role, "parts": list(parts)})

    for m in messages:
        if m.role == "assistant":
            parts: list[dict[str, Any]] = []
            if m.content.strip():
                parts.append({"text": m.content})
            for tc in m.tool_calls:
                part: dict[str, Any] = {"functionCall": {"name": tc.name, "args": tc.arguments or {}}}
                if tc.thought_signature:
                    part["thoughtSignature"] = tc.thought_signature
                parts.append(part)
            push("model", parts)
        elif m.role == "tool":
            push(
                "user",
                [
                    {
                        "functionResponse": {
                            "name": m.name,
                            "response": {"output": m.content},
                        }
                    }
                ],
            )
        elif m.role == "user":
            push("user", [{"text": m.content}])
    return contents


async def _gemini_turn(
    provider: GeminiProvider,
    system: str,
    messages: Sequence[LLMMessage],
    tools: Sequence[ToolSpec],
    on_delta: Callable[[str], Any] | None,
    max_tokens: int,
) -> ModelTurn:
    if not provider._key:
        raise ProviderError("no Gemini API key (set GEMINI_API_KEY)")
    url = f"{provider.base_url}/models/{provider.model}:streamGenerateContent?alt=sse"
    headers = {"x-goog-api-key": provider._key, "content-type": "application/json"}
    payload: dict[str, Any] = {
        "contents": _gemini_contents(messages),
        "generationConfig": {"maxOutputTokens": max_tokens, "temperature": 0.2},
    }
    if provider.thinking:
        payload["generationConfig"]["thinkingConfig"] = dict(provider.thinking)
    if system:
        payload["systemInstruction"] = {"parts": [{"text": system}]}
    if tools:
        payload["tools"] = [{"functionDeclarations": _gemini_tool_schemas(tools)}]

    retried = False
    while True:
        yielded = False
        text_parts: list[str] = []
        calls: list[ToolCall] = []
        input_tokens: int | None = None
        output_tokens: int | None = None
        pending_signature = ""
        try:
            async for ev in sse_json(url, headers=headers, payload=payload, base_url=provider.base_url):
                if "error" in ev:
                    err = ev["error"] if isinstance(ev["error"], dict) else {}
                    status = err.get("status", "unknown")
                    detail = redact_provider_text(str(err.get("message") or ""))[:200]
                    raise ProviderError(f"Gemini error: {status}" + (f": {detail}" if detail else ""))
                for cand in ev.get("candidates") or []:
                    for part in (cand.get("content") or {}).get("parts") or []:
                        part_signature = str(
                            part.get("thoughtSignature") or part.get("thought_signature") or ""
                        )
                        text = part.get("text")
                        if text and not part.get("thought"):
                            text_parts.append(text)
                            yielded = yielded or bool(text.strip())
                            _emit_delta(on_delta, text)
                        call = part.get("functionCall")
                        if isinstance(call, dict) and call.get("name"):
                            calls.append(
                                ToolCall(
                                    id=f"call_g_{len(calls) + 1}",
                                    name=str(call["name"]),
                                    arguments=call.get("args") if isinstance(call.get("args"), dict) else {},
                                    thought_signature=part_signature or pending_signature,
                                )
                            )
                            pending_signature = ""
                        elif part_signature:
                            pending_signature = part_signature
                usage = ev.get("usageMetadata")
                if isinstance(usage, dict):
                    input_tokens = usage.get("promptTokenCount")
                    output_tokens = usage.get("candidatesTokenCount")
            return ModelTurn(
                text="".join(text_parts),
                tool_calls=calls,
                input_tokens=input_tokens,
                output_tokens=output_tokens,
                native=True,
            )
        except ProviderError as exc:
            config = payload.get("generationConfig") or {}
            if not yielded and not retried and str(exc).startswith("HTTP 400 from ") and config.pop("thinkingConfig", None) is not None:
                retried = True
                provider.thinking = None
                if not yielded:
                    # drop text already streamed on the failed attempt
                    text_parts.clear()
                    calls.clear()
                continue
            raise


# ------------------------------------------------------------ OpenAI Responses
def _responses_input(system: str, messages: Sequence[LLMMessage]) -> list[dict[str, Any]]:
    items: list[dict[str, Any]] = []
    if system:
        items.append({"role": "system", "content": system})
    for m in messages:
        if m.role == "assistant":
            if m.content.strip():
                items.append({"role": "assistant", "content": m.content})
            for tc in m.tool_calls:
                items.append(
                    {
                        "type": "function_call",
                        "call_id": tc.id,
                        "name": tc.name,
                        "arguments": _arguments_json(tc.arguments),
                    }
                )
        elif m.role == "tool":
            items.append(
                {
                    "type": "function_call_output",
                    "call_id": m.tool_call_id,
                    "output": m.content,
                }
            )
        elif m.role == "user":
            items.append({"role": "user", "content": m.content})
    return items


async def _responses_turn(
    provider: OpenAIResponses,
    system: str,
    messages: Sequence[LLMMessage],
    tools: Sequence[ToolSpec],
    on_delta: Callable[[str], Any] | None,
    max_tokens: int,
) -> ModelTurn:
    import os

    key = provider.api_key or os.environ.get("OPENAI_API_KEY")
    if not key:
        raise ProviderError("no OpenAI API key (set OPENAI_API_KEY)")
    body: dict[str, Any] = {
        "model": provider.model,
        "input": _responses_input(system, messages),
        "stream": True,
        "store": False,
        "max_output_tokens": max_tokens,
    }
    if tools:
        body["tools"] = [{"type": "function", **schema} for schema in _tool_schemas(tools)]
    headers = {"Authorization": f"Bearer {key}", "content-type": "application/json"}
    text_parts: list[str] = []
    slots: dict[str, dict[str, str]] = {}
    order: list[str] = []
    input_tokens: int | None = None
    output_tokens: int | None = None

    def slot_for(item_id: str, call_id: str = "", name: str = "") -> dict[str, str]:
        key_id = item_id or call_id or f"call_{len(slots)}"
        slot = slots.get(key_id)
        if slot is None:
            slot = {"id": key_id, "call_id": call_id, "name": name, "arguments": ""}
            slots[key_id] = slot
            order.append(key_id)
        else:
            if call_id:
                slot["call_id"] = call_id
            if name:
                slot["name"] = name
        return slot

    async for ev in sse_json(
        f"{provider.base_url}/responses", headers=headers, payload=body, base_url=provider.base_url
    ):
        kind = ev.get("type")
        if kind == "response.output_text.delta":
            delta = ev.get("delta")
            if isinstance(delta, str) and delta:
                text_parts.append(delta)
                _emit_delta(on_delta, delta)
        elif kind == "response.output_item.added":
            item = ev.get("item") or {}
            if item.get("type") == "function_call":
                slot = slot_for(
                    str(item.get("id") or ev.get("output_index") or ""),
                    str(item.get("call_id") or ""),
                    str(item.get("name") or ""),
                )
                if isinstance(item.get("arguments"), str):
                    slot["arguments"] = item["arguments"]
        elif kind == "response.function_call_arguments.delta":
            slot = slot_for(str(ev.get("item_id") or ""), str(ev.get("call_id") or ""))
            delta = ev.get("delta")
            if isinstance(delta, str):
                slot["arguments"] += delta
        elif kind == "response.function_call_arguments.done":
            slot = slot_for(str(ev.get("item_id") or ""), str(ev.get("call_id") or ""))
            arguments = ev.get("arguments")
            if isinstance(arguments, str) and arguments:
                slot["arguments"] = arguments
        elif kind == "response.output_item.done":
            item = ev.get("item") or {}
            if item.get("type") == "function_call":
                slot = slot_for(
                    str(item.get("id") or ev.get("output_index") or ""),
                    str(item.get("call_id") or ""),
                    str(item.get("name") or ""),
                )
                if isinstance(item.get("arguments"), str) and item["arguments"]:
                    slot["arguments"] = item["arguments"]
        elif kind == "response.completed":
            usage = (ev.get("response") or {}).get("usage") or {}
            input_tokens = usage.get("input_tokens")
            output_tokens = usage.get("output_tokens")
            break
        elif kind in ("error", "response.failed", "response.incomplete", "response.refusal.done"):
            raise ProviderError(f"OpenAI Responses: {kind}")

    calls: list[ToolCall] = []
    for key_id in order:
        slot = slots[key_id]
        if not slot["name"]:
            continue
        calls.append(
            ToolCall(
                id=slot["call_id"] or slot["id"] or key_id,
                name=slot["name"],
                arguments=_parse_arguments(slot["arguments"]),
            )
        )
    return ModelTurn(
        text="".join(text_parts),
        tool_calls=calls,
        input_tokens=input_tokens,
        output_tokens=output_tokens,
        native=True,
    )


# --------------------------------------------------------------- Text fallback
async def _text_fallback_turn(
    provider: Any,
    system: str,
    messages: Sequence[LLMMessage],
    tools: Sequence[ToolSpec],
    on_delta: Callable[[str], Any] | None,
    max_tokens: int,
) -> ModelTurn:
    transcript = render_transcript(messages)
    complete = getattr(provider, "complete", None)
    if callable(complete):
        reply_obj = await complete(system, transcript)
        text = str(getattr(reply_obj, "text", reply_obj) or "")
        _emit_delta(on_delta, text)
        return ModelTurn(text=text, tool_calls=_parse_text_tool_calls(text), native=False)

    stream = getattr(provider, "stream", None)
    if not callable(stream):
        raise ProviderError(f"provider {getattr(provider, 'name', type(provider).__name__)} cannot run tool turns")
    wire_messages = [
        Message(role="system", content=system),
        Message(role="user", content=transcript),
    ]
    chunks: list[str] = []
    async for chunk in stream(wire_messages, tools=_serialize_tool_specs(tools), max_tokens=max_tokens):
        text = str(chunk)
        chunks.append(text)
        _emit_delta(on_delta, text)
    text = "".join(chunks)
    return ModelTurn(text=text, tool_calls=_parse_text_tool_calls(text), native=False)
