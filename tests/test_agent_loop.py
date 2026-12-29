from __future__ import annotations

import asyncio
import json
from dataclasses import dataclass

from voxclick.agent import llm
from voxclick.agent.events import EventEmitter
from voxclick.agent.loop import LoopGuard
from voxclick.autonomous_job import run_autonomous_job
from voxclick.config import Config
from voxclick.providers.openai_compatible import OpenAICompatibleProvider
from voxclick.tools import ToolBelt, ToolSettings


@dataclass
class _FakeReply:
    text: str


class _ScriptedTextProvider:
    def __init__(self) -> None:
        self.turn = 0

    async def complete(self, _system: str, prompt: str) -> _FakeReply:
        self.turn += 1
        if self.turn == 1:
            return _FakeReply('tool write_file {"path": "output/notes.txt", "content": "hello"}')
        assert "output/notes.txt" in prompt
        return _FakeReply(
            "<ANSWER>\nWrote notes.txt.\n</ANSWER>\n"
            '<ARTIFACTS>\n["output/notes.txt"]\n</ARTIFACTS>\n'
            '<NEXT_ACTIONS>\n["Open output/notes.txt"]\n</NEXT_ACTIONS>'
        )


def test_loop_emits_lifecycle_events_and_streams_tokens(tmp_path):
    cfg = Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))
    emitter = EventEmitter()
    tokens: list[str] = []
    res = asyncio.run(
        run_autonomous_job(
            "make notes",
            cfg=cfg,
            provider=_ScriptedTextProvider(),
            belt=ToolBelt(ToolSettings()),
            emitter=emitter,
            on_delta=tokens.append,
        )
    )

    assert res["status"] == "completed"
    assert res["artifacts"][0].endswith("notes.txt")
    assert (tmp_path / "data" / "jobs").is_dir()

    types = [event["type"] for event in emitter.events]
    assert types[0] == "job"
    assert "phase" in types
    assert "tool" in types
    assert "model" in types
    assert types[-3:] == ["result", "job", "done"]
    success = [e for e in emitter.events if e["type"] == "tool" and e["status"] == "success"]
    assert len(success) == 1
    assert success[0]["name"] == "write_file"
    assert "notes.txt" in success[0]["summary"]
    assert tokens
    assert emitter.last("result")["answer"] == "Wrote notes.txt."
    assert emitter.last("model")["input_tokens"] == 0


class _FakeOpenAI(OpenAICompatibleProvider):
    def __init__(self) -> None:
        super().__init__("fake-model", "test-key", "https://api.example.test/v1", vendor="openai-test")


def test_native_openai_compatible_tool_calling_loop(tmp_path, monkeypatch):
    payloads: list[dict] = []

    async def fake_sse(url, *, headers, payload, timing=None, base_url=""):
        payloads.append(payload)
        if len(payloads) == 1:
            yield {"choices": [{"delta": {"content": "Working. "}}]}
            yield {
                "choices": [
                    {
                        "delta": {
                            "tool_calls": [
                                {
                                    "index": 0,
                                    "id": "call_1",
                                    "function": {
                                        "name": "write_file",
                                        "arguments": json.dumps(
                                            {"path": "output/native.txt", "content": "native"}
                                        ),
                                    },
                                }
                            ]
                        }
                    }
                ]
            }
            yield {"usage": {"prompt_tokens": 11, "completion_tokens": 7}}
        else:
            yield {
                "choices": [
                    {
                        "delta": {
                            "content": "<ANSWER>Native done.</ANSWER>"
                            '<ARTIFACTS>["output/native.txt"]</ARTIFACTS>'
                        }
                    }
                ]
            }
            yield {"usage": {"prompt_tokens": 13, "completion_tokens": 5}}

    monkeypatch.setattr(llm, "sse_json", fake_sse)

    cfg = Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))
    emitter = EventEmitter()
    tokens: list[str] = []
    res = asyncio.run(
        run_autonomous_job(
            "write native output",
            cfg=cfg,
            provider=_FakeOpenAI(),
            belt=ToolBelt(ToolSettings()),
            emitter=emitter,
            on_delta=tokens.append,
        )
    )

    assert res["status"] == "completed"
    assert "Native done." in res["answer"]
    assert res["artifacts"][0].endswith("native.txt")
    assert "Working. " in tokens
    assert res["usage"] == {"input_tokens": 24, "output_tokens": 12}

    assert len(payloads) == 2
    assert payloads[0]["tools"]
    second_messages = payloads[1]["messages"]
    tool_messages = [m for m in second_messages if m.get("role") == "tool"]
    assert tool_messages and tool_messages[0]["tool_call_id"] == "call_1"
    assert "write_file" in tool_messages[0]["content"]
    assistant_calls = [m for m in second_messages if m.get("tool_calls")]
    assert assistant_calls and assistant_calls[0]["tool_calls"][0]["function"]["name"] == "write_file"


class _RepeatingProvider:
    def __init__(self) -> None:
        self.turn = 0

    async def complete(self, _system: str, _prompt: str) -> _FakeReply:
        self.turn += 1
        return _FakeReply('tool list_files {"path": "."}')


def test_loop_guard_stops_repeated_identical_tool_calls(tmp_path):
    cfg = Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))
    emitter = EventEmitter()
    res = asyncio.run(
        run_autonomous_job(
            "loop forever",
            cfg=cfg,
            provider=_RepeatingProvider(),
            belt=ToolBelt(ToolSettings()),
            emitter=emitter,
            max_turns=5,
        )
    )

    success = [e for e in emitter.events if e["type"] == "tool" and e["status"] == "success"]
    errors = [e for e in emitter.events if e["type"] == "tool" and e["status"] == "error"]
    assert len(success) == 3
    assert errors and "LoopGuard" in errors[0]["error"]
    assert "maximum steps" in res["answer"].lower()


def test_loop_guard_unit():
    guard = LoopGuard(max_repeats=2)
    assert guard.check("x", {"a": 1}) is None
    assert guard.check("x", {"a": 1}) is None
    assert "LoopGuard" in (guard.check("x", {"a": 1}) or "")
    assert guard.check("x", {"a": 2}) is None


class _SteeringProvider:
    def __init__(self, jobs_dir) -> None:
        self.jobs_dir = jobs_dir
        self.turn = 0
        self.seen_prompt = ""

    async def complete(self, _system: str, prompt: str) -> _FakeReply:
        self.turn += 1
        if self.turn == 1:
            job_dir = next(p for p in self.jobs_dir.iterdir() if p.is_dir())
            clicky = job_dir / ".clicky"
            clicky.mkdir(exist_ok=True)
            (clicky / "steer.jsonl").write_text(
                json.dumps({"text": "Use bullet points in the report", "job_id": "x"}) + "\n",
                encoding="utf-8",
            )
            return _FakeReply('tool write_file {"path": "output/notes.txt", "content": "hello"}')
        self.seen_prompt = prompt
        return _FakeReply(
            "<ANSWER>\nSteered.\n</ANSWER>\n"
            '<ARTIFACTS>\n["output/notes.txt"]\n</ARTIFACTS>'
        )


def test_loop_injects_mid_run_steering_notes(tmp_path):
    cfg = Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))
    jobs_dir = tmp_path / "data" / "jobs"
    jobs_dir.mkdir(parents=True, exist_ok=True)
    provider = _SteeringProvider(jobs_dir)
    emitter = EventEmitter()
    res = asyncio.run(
        run_autonomous_job(
            "write notes",
            cfg=cfg,
            provider=provider,
            belt=ToolBelt(ToolSettings()),
            emitter=emitter,
        )
    )

    assert res["status"] == "completed"
    assert provider.turn == 2
    assert "Use bullet points in the report" in provider.seen_prompt
    assert any(e["type"] == "phase" and "steer" in str(e.get("phase", "")).lower() for e in emitter.events)
    job_dir = next(p for p in jobs_dir.iterdir() if p.is_dir())
    assert not (job_dir / ".clicky" / "steer.jsonl").exists()
