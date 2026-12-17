"""Local Live backend: a realtime-style session with no cloud model.

Audio is transcribed on this machine (on-device speech model or the local
Whisper server) when an utterance ends, and the newest frame goes to a local
vision provider (Ollama, LM Studio, vLLM or `local`). Its reply lines become
`act` tool calls, so they pass the same safety gate as any other Live action.
Frames, audio and replies never leave the machine.
"""

from __future__ import annotations

import asyncio
from typing import AsyncIterator, Sequence

from ..audio.stt import make_stt, voice_stays_local
from ..commands import Command, parse_line
from ..config import split_spec
from ..providers import get_provider
from ..types import Frame, Message, ToolSpec
from .agent import voiced
from .base import LiveEvent, Usage, resample_pcm16

LOCAL_PLANNER_VENDORS = frozenset({"ollama", "lmstudio", "vllm", "openai-compatible", "local", "local-only", "offline"})
CLOUD_VENDORS = frozenset(
    {
        "openai",
        "openai-responses",
        "openai-realtime",
        "anthropic",
        "claude",
        "gemini",
        "google",
        "gemini-live",
        "openrouter",
        "deepseek",
        "vercel",
        "chatgpt",
        "codex",
        "qwen",
        "qwen-omni",
        "dashscope",
    }
)
DEFAULT_LOCAL_PLANNER = "ollama:qwen2.5vl"
SAMPLE_RATE = 16_000
PLAN_SYSTEM = (
    "You are VoxClick in local Live mode. You see the user's screen and hear a short request. "
    "Reply with VoxClick command lines only, one per line, and no prose. Examples: "
    'click X Y, click @"the Save button", type "text", press cmd+f, scroll 640 400 0 360, '
    'say "short reply", done "summary".'
)


def planner_spec(model: str, config) -> str:
    """The local provider spec this backend plans with. Never a cloud vendor."""
    model = (model or "").strip()
    if model:
        vendor = split_spec(model)[0].lower()
        if vendor in LOCAL_PLANNER_VENDORS:
            return model
        if vendor in CLOUD_VENDORS:
            raise ValueError(f"local Live needs a local model, not cloud vendor {vendor!r}")
        # A bare Ollama name or tag ("qwen2.5vl", "qwen2.5vl:7b"): Ollama.
        return "ollama:" + model
    vendor = split_spec(config.provider)[0].lower()
    if vendor in LOCAL_PLANNER_VENDORS:
        return config.provider
    return DEFAULT_LOCAL_PLANNER


class LocalLiveBackend:
    local = True
    max_fps = 0.5
    audio_rate = SAMPLE_RATE
    prefers_crops = False

    def __init__(
        self,
        model: str,
        config,
        *,
        stt=None,
        silence_ms: int = 400,
        think_s: float = 0.0,
        provider=None,
    ):
        self.model = model or "local"
        self.name = f"local:{self.model}"
        self.config = config
        self.spec = planner_spec(model, config)
        self.provider = provider or get_provider(self.spec, config)
        stt_spec = getattr(config, "stt", "")
        stt_vendor = split_spec(stt_spec)[0].lower()
        if stt is None and not voice_stays_local(config) and stt_vendor != "fake":
            raise ValueError(
                "local Live needs on-device speech-to-text (stt = whisper-local, parakeet:v3, canary:180m-flash "
                "or whisper:small/turbo) so audio stays on this PC"
            )
        self.stt = stt or make_stt(stt_spec, config)
        self.silence_s = silence_ms / 1000
        self.think_s = think_s
        self.q: asyncio.Queue[LiveEvent] = asyncio.Queue()
        self.frames_sent = 0
        self.system = ""
        self.tools: list[str] = []
        self.results: list[tuple[str, dict]] = []
        self.frame: Frame | None = None
        self._buf = bytearray()
        self._rate = SAMPLE_RATE
        self._speaking = False
        self._quiet_s = 0.0
        self._utterance = 0
        self._calls = 0
        self._tasks: set[asyncio.Task] = set()
        self._closed = False

    async def connect(self, system: str, tools: Sequence[ToolSpec]) -> None:
        self.system = system
        self.tools = [t.name for t in tools]

    def _spawn(self, coro) -> None:
        task = asyncio.create_task(coro)
        self._tasks.add(task)
        task.add_done_callback(self._tasks.discard)

    async def send_audio(self, pcm: bytes, rate: int) -> None:
        if self._closed or not pcm:
            return
        dur = len(pcm) / 2 / rate
        if voiced(pcm):
            if not self._speaking:
                self._speaking = True
                self._buf.clear()
                self._rate = SAMPLE_RATE
                await self.q.put(LiveEvent("activity", active=True))
            self._quiet_s = 0.0
            self._buf.extend(resample_pcm16(pcm, rate, SAMPLE_RATE))
            return
        if not self._speaking:
            return
        self._buf.extend(resample_pcm16(pcm, rate, SAMPLE_RATE))
        self._quiet_s += dur
        if self._quiet_s >= self.silence_s:
            self._speaking = False
            await self.q.put(LiveEvent("activity", active=False))
            audio = bytes(self._buf)
            self._buf.clear()
            self._utterance += 1
            self._spawn(self._utterance_audio(audio))

    async def _utterance_audio(self, pcm: bytes) -> None:
        try:
            text = await self.stt.transcribe(pcm, self._rate)
        except Exception as exc:
            await self.q.put(LiveEvent("error", text=f"local speech-to-text failed: {type(exc).__name__}: {exc}"[:300]))
            return
        text = (text or "").strip()
        if not text:
            return
        await self.q.put(LiveEvent("transcript_in", text=text, final=True))
        await self._plan(text)

    async def _plan(self, text: str) -> None:
        if self.think_s:
            await asyncio.sleep(self.think_s)
        system = (self.system + "\n\n" + PLAN_SYSTEM) if self.system else PLAN_SYSTEM
        messages = [Message("system", system), Message("user", f"Task: {text}")]
        chunks: list[str] = []
        try:
            async for delta in self.provider.stream(messages, images=[self.frame] if self.frame else ()):
                chunks.append(str(delta))
        except Exception as exc:
            await self.q.put(LiveEvent("error", text=f"local model failed: {type(exc).__name__}: {exc}"[:300]))
            await self.q.put(LiveEvent("turn_complete"))
            return
        raw = "".join(chunks).strip()
        width, height = (self.frame.width, self.frame.height) if self.frame else (1280, 720)
        lines: list[str] = []
        for line in raw.splitlines():
            candidate = line.strip().lstrip("-*` ").rstrip("`").strip()
            if not candidate:
                continue
            parsed = parse_line(candidate, width=width, height=height)
            if isinstance(parsed, Command):
                lines.append(candidate)
        if lines:
            self._calls += 1
            await self.q.put(
                LiveEvent("tool_call", call_id=f"local_{self._calls}", name="act", args={"lines": lines[:8]})
            )
        elif raw:
            await self.q.put(LiveEvent("transcript_out", text=raw[:400]))
        await self.q.put(LiveEvent("turn_complete"))

    async def send_frame(self, frame: Frame, note: str = "") -> bool:
        self.frame = frame
        self.frames_sent += 1
        return True

    async def send_text(self, text: str) -> None:
        await self.q.put(LiveEvent("transcript_in", text=text, final=True))
        self._spawn(self._plan(text))

    async def send_tool_result(self, call_id: str, name: str, result: dict) -> None:
        self.results.append((name, result))
        await self.q.put(LiveEvent("usage", usage=Usage()))

    async def events(self) -> AsyncIterator[LiveEvent]:
        while True:
            ev = await self.q.get()
            yield ev
            if ev.kind == "closed":
                return

    async def close(self) -> None:
        if self._closed:
            return
        self._closed = True
        for task in list(self._tasks):
            task.cancel()
        await self.q.put(LiveEvent("closed"))


def create(model: str, config, **kw) -> LocalLiveBackend:
    return LocalLiveBackend(model, config, **kw)
