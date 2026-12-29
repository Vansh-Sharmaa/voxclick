from __future__ import annotations

import asyncio
import json

from voxclick.agent import llm
from voxclick.agent.events import EventEmitter
from voxclick.autonomous_job import run_autonomous_job
from voxclick.config import Config
from voxclick.providers.anthropic import AnthropicProvider
from voxclick.providers.gemini import GeminiProvider
from voxclick.providers.openai_responses import OpenAIResponses
from voxclick.tools import ToolBelt, ToolSettings


def _cfg(tmp_path):
    return Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))


def test_anthropic_native_tool_use_loop(tmp_path, monkeypatch):
    payloads: list[dict] = []

    async def fake_sse(url, *, headers, payload, timing=None, base_url=""):
        payloads.append(payload)
        if len(payloads) == 1:
            yield {"type": "message_start", "message": {"usage": {"input_tokens": 9}}}
            yield {
                "type": "content_block_start",
                "index": 0,
                "content_block": {"type": "tool_use", "id": "toolu_1", "name": "write_file"},
            }
            yield {
                "type": "content_block_delta",
                "index": 0,
                "delta": {"type": "input_json_delta", "partial_json": '{"path": "output/anth.txt", '},
            }
            yield {
                "type": "content_block_delta",
                "index": 0,
                "delta": {"type": "input_json_delta", "partial_json": '"content": "from anthropic"}'},
            }
            yield {"type": "message_delta", "usage": {"output_tokens": 6}}
            yield {"type": "message_stop"}
        else:
            yield {
                "type": "content_block_delta",
                "index": 0,
                "delta": {
                    "type": "text_delta",
                    "text": "<ANSWER>Anthropic done.</ANSWER>"
                    '<ARTIFACTS>["output/anth.txt"]</ARTIFACTS>',
                },
            }
            yield {"type": "message_stop"}

    monkeypatch.setattr(llm, "sse_json", fake_sse)
    provider = AnthropicProvider("claude-test", "test-key", "https://api.example.test/v1")
    emitter = EventEmitter()
    res = asyncio.run(
        run_autonomous_job(
            "anthropic tool test",
            cfg=_cfg(tmp_path),
            provider=provider,
            belt=ToolBelt(ToolSettings()),
            emitter=emitter,
        )
    )

    assert res["answer"] == "Anthropic done."
    assert res["artifacts"][0].endswith("anth.txt")
    assert res["usage"] == {"input_tokens": 9, "output_tokens": 6}
    assert payloads[0]["tools"][0]["input_schema"]
    second = payloads[1]["messages"]
    tool_results = [
        block
        for msg in second
        if isinstance(msg.get("content"), list)
        for block in msg["content"]
        if block.get("type") == "tool_result"
    ]
    assert tool_results and tool_results[0]["tool_use_id"] == "toolu_1"
    assert "write_file" in tool_results[0]["content"]


def test_gemini_native_function_call_loop(tmp_path, monkeypatch):
    payloads: list[dict] = []

    async def fake_sse(url, *, headers, payload, timing=None, base_url=""):
        payloads.append(payload)
        if len(payloads) == 1:
            yield {
                "candidates": [
                    {
                        "content": {
                            "parts": [
                                {"text": "thinking", "thought": True},
                                {
                                    "functionCall": {
                                        "name": "write_file",
                                        "args": {"path": "output/gem.txt", "content": "from gemini"},
                                    },
                                    "thoughtSignature": "sig-123",
                                },
                            ]
                        }
                    }
                ],
                "usageMetadata": {"promptTokenCount": 8, "candidatesTokenCount": 4},
            }
        else:
            yield {
                "candidates": [
                    {
                        "content": {
                            "parts": [
                                {
                                    "text": "<ANSWER>Gemini done.</ANSWER>"
                                    '<ARTIFACTS>["output/gem.txt"]</ARTIFACTS>'
                                }
                            ]
                        }
                    }
                ],
                "usageMetadata": {"promptTokenCount": 7, "candidatesTokenCount": 3},
            }

    monkeypatch.setattr(llm, "sse_json", fake_sse)
    provider = GeminiProvider("gemini-2.5-flash-test", "test-key", "https://gemini.example.test/v1beta")
    res = asyncio.run(
        run_autonomous_job(
            "gemini tool test",
            cfg=_cfg(tmp_path),
            provider=provider,
            belt=ToolBelt(ToolSettings()),
        )
    )

    assert res["answer"] == "Gemini done."
    assert res["artifacts"][0].endswith("gem.txt")
    assert res["usage"] == {"input_tokens": 15, "output_tokens": 7}
    assert payloads[0]["tools"][0]["functionDeclarations"][0]["name"]
    second_contents = payloads[1]["contents"]
    responses = [
        part["functionResponse"]
        for content in second_contents
        for part in content.get("parts", [])
        if "functionResponse" in part
    ]
    assert responses and responses[0]["name"] == "write_file"
    model_calls = [
        part
        for content in second_contents
        if content.get("role") == "model"
        for part in content.get("parts", [])
        if "functionCall" in part
    ]
    assert model_calls and model_calls[0]["thoughtSignature"] == "sig-123"


def test_gemini_tool_schemas_strip_unsupported_json_schema_keywords():
    from voxclick.types import ToolSpec

    spec = ToolSpec(
        name="create_xlsx",
        description="Create a workbook",
        parameters={
            "$schema": "https://json-schema.org/draft/2020-12/schema",
            "type": "object",
            "additionalProperties": True,
            "properties": {
                "path": {"type": "string", "default": "output.xlsx"},
                "rows": {"type": ["array", "null"]},
                "sheets": {
                    "type": "array",
                    "items": {
                        "type": "object",
                        "additionalProperties": True,
                        "properties": {"name": {"type": "string"}},
                    },
                },
                "meta": {"type": "object", "additionalProperties": False},
            },
            "required": ["path", ""],
        },
    )
    [schema] = llm._gemini_tool_schemas([spec])
    params = schema["parameters"]
    assert params["type"] == "object"
    assert "additionalProperties" not in params
    assert "$schema" not in params
    assert "default" not in params["properties"]["path"]
    assert params["properties"]["rows"] == {"type": "array", "nullable": True, "items": {"type": "object"}}
    assert params["properties"]["sheets"]["items"]["properties"] == {"name": {"type": "string"}}
    assert params["properties"]["meta"] == {"type": "object", "properties": {}}
    assert params["required"] == ["path"]


def test_openai_responses_native_function_call_loop(tmp_path, monkeypatch):
    payloads: list[dict] = []

    async def fake_sse(url, *, headers, payload, timing=None, base_url=""):
        payloads.append(payload)
        if len(payloads) == 1:
            yield {
                "type": "response.output_item.added",
                "output_index": 0,
                "item": {
                    "type": "function_call",
                    "id": "fc_1",
                    "call_id": "call_resp_1",
                    "name": "write_file",
                    "arguments": "",
                },
            }
            yield {
                "type": "response.function_call_arguments.delta",
                "item_id": "fc_1",
                "delta": json.dumps({"path": "output/resp.txt", "content": "from responses"}),
            }
            yield {
                "type": "response.completed",
                "response": {"usage": {"input_tokens": 12, "output_tokens": 6}},
            }
        else:
            yield {"type": "response.output_text.delta", "delta": "<ANSWER>Responses done.</ANSWER>"}
            yield {
                "type": "response.output_text.delta",
                "delta": '<ARTIFACTS>["output/resp.txt"]</ARTIFACTS>',
            }
            yield {
                "type": "response.completed",
                "response": {"usage": {"input_tokens": 10, "output_tokens": 4}},
            }

    monkeypatch.setattr(llm, "sse_json", fake_sse)
    provider = OpenAIResponses("gpt-test", api_key="test-key", base_url="https://responses.example.test/v1")
    res = asyncio.run(
        run_autonomous_job(
            "responses tool test",
            cfg=_cfg(tmp_path),
            provider=provider,
            belt=ToolBelt(ToolSettings()),
        )
    )

    assert res["answer"] == "Responses done."
    assert res["artifacts"][0].endswith("resp.txt")
    assert res["usage"] == {"input_tokens": 22, "output_tokens": 10}
    assert payloads[0]["tools"][0]["type"] == "function"
    second_items = payloads[1]["input"]
    outputs = [item for item in second_items if item.get("type") == "function_call_output"]
    assert outputs and outputs[0]["call_id"] == "call_resp_1"
    assert "write_file" in outputs[0]["output"]
