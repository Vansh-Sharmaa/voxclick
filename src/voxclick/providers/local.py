"""Local-only provider: plans with the instant grammar and local element
commands in code. No key, no network, no model call."""

from __future__ import annotations

from typing import AsyncIterator, Sequence

from .. import instant, local_mode
from ..platforms import resolve_platform
from .base import Frame, Message, StreamTiming, ToolSpec

LOCAL_MESSAGE = (
    'say "Local mode handles instant commands (scroll, click, type, open, press) and '
    'click <element> when a target app is shared. Pick a model for anything else."\n'
    'done "local mode: needs a model"\n'
)


def _task_from(messages: Sequence[Message]) -> str:
    for message in reversed(messages):
        if message.role != "user":
            continue
        for line in message.content.splitlines():
            for prefix in ("Task: ", "User asks: "):
                if line.startswith(prefix):
                    return line[len(prefix) :].strip()
    return ""


class LocalProvider:
    supports_images = False
    supports_audio_in = False

    def __init__(self, model: str = "", config=None):
        self.model = model or "local"
        self.name = "local"
        self.config = config
        self.timing = StreamTiming()
        self.calls: list[dict] = []

    def lines(self, task: str, frame: Frame | None = None) -> list[str] | None:
        if not task:
            return None
        platform = resolve_platform(None)
        intents = instant.match_chain(task, platform=platform)
        if intents is None:
            intent = instant.match(task, platform=platform)
            intents = [intent] if intent is not None else None
        if intents is not None:
            width, height = (frame.width, frame.height) if frame is not None else (1280, 720)
            try:
                return instant.plan_chain(intents, width, height, None)
            except instant.InstantError:
                return None
        return local_mode.plan_local(task, None)

    async def stream(
        self,
        messages: Sequence[Message],
        *,
        images: Sequence[Frame] = (),
        tools: Sequence[ToolSpec] = (),
        max_tokens: int = 800,
    ) -> AsyncIterator[str]:
        self.timing = StreamTiming()
        self.timing.mark_headers()
        task = _task_from(messages)
        frame = images[0] if images else None
        self.calls.append({"task": task, "images": len(images)})
        lines = self.lines(task, frame)
        if lines is None:
            text = LOCAL_MESSAGE
        else:
            text = "\n".join(lines) + '\ndone "local mode"\n'
        self.timing.mark_token()
        yield text
        self.timing.mark_done()


def create(model: str, config) -> LocalProvider:
    return LocalProvider(model, config)
