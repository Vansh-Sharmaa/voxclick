"""Runs one live 3D lesson: prompt -> streamed beats -> spoken stage beats.

A lesson is a sequence of :class:`LessonBeat` objects. Each beat has silent
stage lines and one short spoken sentence. :class:`explain3d` holds the stage
state on the loopback server; this runner decides *when* a beat becomes visible
(right as its sentence starts being spoken) and emits ``explain3d.beat`` to the
client so the GUI speaks it.

Worked lessons (:mod:`explain_lesson`.lesson_book) play immediately with zero
model call. Other questions stream a lesson written by the configured provider
while the first sentences are already being spoken.
"""

from __future__ import annotations

import asyncio
import time
from collections.abc import Awaitable, Callable
from contextlib import suppress

from . import explain3d
from .explain_lesson import (
    LessonBeat,
    LessonParser,
    TutorPrompt,
    describe_beats,
    lesson_book,
    vocabulary,
)
from .providers import get_provider
from .redact import error_text
from .types import Message

MAX_TOKENS = 1000
STREAM_TIMEOUT_S = 45.0
MAX_BEATS = 14


def reading_seconds(say: str, speed: float) -> float:
    """Time to speak one short sentence; keeps stage and voice in step."""
    words = max(1, len((say or "").split()))
    return max(1.1, min(5.5, 0.75 + words / 2.7)) / max(0.5, speed)


def infer_title(question: str, beats: list[LessonBeat]) -> str:
    for beat in beats:
        for line in beat.lines:
            if line.upper().startswith("TITLE "):
                return line[6:].strip()[:80]
    words = [w for w in question.replace("?", " ").split() if len(w) > 2][:6]
    return " ".join(words).title()[:80] or "3D Lesson"


class LessonRunner:
    """One active lesson per WebSocket session."""

    def __init__(
        self,
        emit: Callable[..., Awaitable[None]],
        cfg,
        *,
        provider_factory=get_provider,
    ) -> None:
        self.emit = emit
        self._cfg = cfg
        self._provider_factory = provider_factory
        self._task: asyncio.Task | None = None
        self._token: str | None = None
        self._beats: list[LessonBeat] = []
        self._title = ""
        self._speed = 1.0
        self._paused = False
        self._generation = 0

    @property
    def token(self) -> str | None:
        return self._token

    @property
    def beats(self) -> list[LessonBeat]:
        return list(self._beats)

    @property
    def title(self) -> str:
        return self._title

    @property
    def state(self):
        return explain3d.get_state(self._token) if self._token else None

    def is_open(self) -> bool:
        return bool(self._token) and explain3d.get_state(self._token) is not None

    async def _cancel(self) -> None:
        self._generation += 1
        task, self._task = self._task, None
        if task is not None and not task.done():
            task.cancel()
            with suppress(asyncio.CancelledError, Exception):
                await task

    async def stop(self, *, close: bool = False) -> None:
        await self._cancel()
        if close:
            explain3d.close_lesson(self._token)
            self._token = None
            self._beats = []
            self._title = ""
            self._paused = False
            self._speed = 1.0

    async def _open(self, token: str, title: str, *, replace: bool, url: str | None = None) -> None:
        if not replace:
            return  # the same lesson window is already open
        target_url = url or explain3d.lesson_url(token)
        await self.emit(
            "explain3d.open",
            url=target_url,
            model="lesson",
            title=title,
            token=token,
            mode="lesson",
            replace=replace,
        )

    async def _speak_beat(self, index: int, beat: LessonBeat, token: str, *, action: str = "teach") -> bool:
        """Reveal one beat on the stage and let the GUI speak its sentence."""
        explain3d.show_beat(index, token)
        await self.emit(
            "explain3d.beat",
            index=index,
            say=beat.say,
            title=self._title,
            total=len(self._beats),
            action=action,
            speed=self._speed,
            token=token,
        )
        try:
            await asyncio.sleep(reading_seconds(beat.say, self._speed))
        except asyncio.CancelledError:
            return False
        return True

    async def teach(
        self,
        question: str,
        *,
        follow_up: bool = False,
        provider=None,
        user_text: str = "",
    ) -> dict:
        """Start a new lesson, or modify the one already on the stage."""
        existing = self.state if follow_up and self.is_open() else None
        await self._cancel()
        if existing is not None:
            token = existing.token
            self._token = token
            self._beats = [
                LessonBeat(tuple(b["lines"]), b["say"]) for b in explain3d.state_dict(existing)["beats"]
            ]
            self._title = existing.title
            replace = False
        else:
            token = explain3d.new_lesson()
            self._token = token
            self._beats = []
            self._title = ""
            replace = True
        self._paused = False

        book = lesson_book()
        worked = None if follow_up else book.lesson_for(question)
        if worked is not None:
            beats = LessonParser.beats(worked.script)
            self._title = worked.question
            self._beats = beats[:MAX_BEATS]
            self._title = infer_title(question, self._beats)
            explain3d.set_title(self._title, token)
            for beat in self._beats:
                explain3d.append_beat(beat.lines, beat.say, token)
            await self._open(token, self._title, replace=replace)
            self._task = asyncio.create_task(self._play(self._beats, token))
            return {"title": f"3D: {self._title}", "state": "done", "notes": [], "task_id": 0}

        if follow_up and existing is not None:
            prompt = TutorPrompt.follow_up(
                user_text or question,
                self._title,
                describe_beats(self._beats),
                (self._beats[-1].say if self._beats else ""),
            )
        else:
            prompt = TutorPrompt.question(question, book.examples_for(question))

        # Announce the stage before the first token arrives: the window opens
        # while the model is still thinking, just as the model writes it.
        if not self._title:
            self._title = infer_title(question, [])
            explain3d.set_title(self._title, token)

        from .explain3d_hybrid import MODE_MANIM, MODE_THREEJS, choose_stage_mode

        route = choose_stage_mode(question, cfg=self._cfg, has_worked_lesson=False)
        if not follow_up and route.mode == MODE_MANIM:
            await self._open(token, self._title, replace=replace, url=explain3d.manim_url(token))
            self._task = asyncio.create_task(
                self._run_manim(question, prompt, token, provider=provider)
            )
            return {"title": f"3D: {self._title}", "state": "done", "notes": [], "task_id": 0}

        if not follow_up and route.mode == MODE_THREEJS:
            await self._open(token, self._title, replace=replace, url=explain3d.threejs_url(token))
            self._task = asyncio.create_task(
                self._run_threejs(question, prompt, token, provider=provider)
            )
            return {"title": f"3D: {self._title}", "state": "done", "notes": [], "task_id": 0}

        await self._open(token, self._title, replace=replace)
        self._task = asyncio.create_task(self._stream(prompt, token, provider=provider))
        return {"title": f"3D: {self._title}", "state": "done", "notes": [], "task_id": 0}

    async def _run_manim(self, question: str, fallback_prompt: str, token: str, *, provider=None) -> None:
        """Generate and render a Manim MP4 (with cache + 1-retry fix); fall back cleanly on error."""
        from pathlib import Path

        from .explain3d_hybrid import (
            MANIM_SYSTEM_PROMPT,
            get_cached_manim_video,
            manim_available,
            parse_manim_response,
            render_manim_video,
            store_cached_manim_video,
        )

        cache_dir = Path(getattr(self._cfg, "runs_dir", "runs")) / "manim" / "cache"
        try:
            cached = get_cached_manim_video(question, cache_dir)
            if cached is not None:
                self._title = cached["title"] or self._title
                explain3d.set_manim_status(
                    "ready",
                    video_path=cached["video_path"],
                    title=self._title,
                    say=cached["say"],
                    token=token,
                )
                if cached["say"]:
                    await self.emit(
                        "explain3d.beat",
                        index=0,
                        say=cached["say"],
                        title=self._title,
                        total=1,
                        action="teach",
                        speed=self._speed,
                        token=token,
                    )
                return

            if not manim_available():
                raise RuntimeError("Manim is not installed")
            explain3d.set_manim_status(
                "rendering",
                say="Rendering Manim animation — this may take a little time (15–60s)…",
                token=token,
            )
            model = provider or self._provider_factory(self._cfg.provider, self._cfg)
            chunks: list[str] = []
            async with asyncio.timeout(30.0):
                stream = model.stream(
                    [Message("system", MANIM_SYSTEM_PROMPT), Message("user", question)],
                    max_tokens=1600,
                )
                async for delta in stream:
                    chunks.append(str(delta))
            parsed = parse_manim_response("".join(chunks))
            if parsed is None:
                raise ValueError("Invalid Manim output")

            out_dir = Path(getattr(self._cfg, "runs_dir", "runs")) / "manim" / token
            try:
                video_path = await asyncio.to_thread(render_manim_video, parsed["code"], out_dir)
            except Exception as render_exc:
                # 1-retry self-healing loop: feed stderr back to the LLM once to patch the scene.
                err_tail = "\n".join(str(render_exc).splitlines()[-15:])
                fix_chunks: list[str] = []
                async with asyncio.timeout(25.0):
                    fix_stream = model.stream(
                        [
                            Message("system", MANIM_SYSTEM_PROMPT),
                            Message(
                                "user",
                                f"Fix this Manim code for '{question}'. Error:\n{err_tail}\n\nCode:\n{parsed['code']}",
                            ),
                        ],
                        max_tokens=1600,
                    )
                    async for delta in fix_stream:
                        fix_chunks.append(str(delta))
                repaired = parse_manim_response("".join(fix_chunks))
                if repaired is None:
                    raise render_exc
                parsed = repaired
                video_path = await asyncio.to_thread(render_manim_video, parsed["code"], out_dir)

            self._title = parsed["title"] or self._title
            cached_mp4 = store_cached_manim_video(
                question,
                video_path,
                cache_dir,
                title=self._title,
                say=parsed["say"],
            )
            explain3d.set_manim_status(
                "ready",
                video_path=str(cached_mp4),
                title=self._title,
                say=parsed["say"],
                token=token,
            )
            if parsed["say"]:
                await self.emit(
                    "explain3d.beat",
                    index=0,
                    say=parsed["say"],
                    title=self._title,
                    total=1,
                    action="teach",
                    speed=self._speed,
                    token=token,
                )
            return
        except asyncio.CancelledError:
            return
        except Exception:
            pass

        explain3d.set_manim_status("fallback", token=token)
        await self.emit(
            "explain3d.open",
            url=explain3d.lesson_url(token),
            model="lesson",
            title=self._title,
            token=token,
            mode="lesson",
            replace=True,
        )
        await self._stream(fallback_prompt, token, provider=provider)

    async def _run_threejs(self, question: str, fallback_prompt: str, token: str, *, provider=None) -> None:
        """Try LLM-generated Three.js scene; fall back cleanly to fast stage on any error."""
        from .explain3d_hybrid import THREEJS_SYSTEM_PROMPT, parse_threejs_response

        try:
            model = provider or self._provider_factory(self._cfg.provider, self._cfg)
            chunks: list[str] = []
            async with asyncio.timeout(20.0):
                stream = model.stream(
                    [Message("system", THREEJS_SYSTEM_PROMPT), Message("user", question)],
                    max_tokens=1400,
                )
                async for delta in stream:
                    chunks.append(str(delta))
            parsed = parse_threejs_response("".join(chunks))
            if parsed is not None:
                self._title = parsed["title"] or self._title
                explain3d.set_threejs_code(
                    parsed["code"],
                    title=self._title,
                    say=parsed["say"],
                    token=token,
                )
                if parsed["say"]:
                    await self.emit(
                        "explain3d.beat",
                        index=0,
                        say=parsed["say"],
                        title=self._title,
                        total=1,
                        action="teach",
                        speed=self._speed,
                        token=token,
                    )
                return
        except asyncio.CancelledError:
            return
        except Exception:
            pass

        # Glitch-free fallback: redirect to fast pre-loaded stage and stream normally.
        await self.emit(
            "explain3d.open",
            url=explain3d.lesson_url(token),
            model="lesson",
            title=self._title,
            token=token,
            mode="lesson",
            replace=True,
        )
        await self._stream(fallback_prompt, token, provider=provider)

    async def _play(self, beats: list[LessonBeat], token: str, start: int = 0) -> None:
        try:
            for i in range(start, len(beats)):
                explain3d.show_beat(i, token)
                await self.emit(
                    "explain3d.beat",
                    index=i,
                    say=beats[i].say,
                    title=self._title,
                    total=len(beats),
                    action="teach",
                    speed=self._speed,
                    token=token,
                )
                await asyncio.sleep(reading_seconds(beats[i].say, self._speed))
            await self.emit(
                "explain3d.beat",
                index=max(0, len(beats) - 1),
                say="",
                title=self._title,
                total=len(beats),
                action="done",
                speed=self._speed,
                token=token,
            )
        except asyncio.CancelledError:
            return

    async def _stream(self, prompt: str, token: str, *, provider=None) -> None:
        """Stream stage lines + sentences, speaking each beat as it is written."""
        queue: asyncio.Queue[LessonBeat] = asyncio.Queue()
        parser = LessonParser()
        pending: list[str] = []
        t0 = time.monotonic()

        async def produce() -> None:
            nonlocal pending
            try:
                model = provider or self._provider_factory(self._cfg.provider, self._cfg)
                async with asyncio.timeout(STREAM_TIMEOUT_S):
                    stream = model.stream(
                        [Message("system", TutorPrompt.SYSTEM), Message("user", prompt)],
                        max_tokens=MAX_TOKENS,
                    )
                    async for delta in stream:
                        for piece in parser.append(str(delta)):
                            if piece.kind == "stage":
                                pending.append(piece.text)
                            elif piece.kind == "say" and len(self._beats) < MAX_BEATS:
                                beat = LessonBeat(tuple(pending), piece.text)
                                pending = []
                                idx = explain3d.append_beat(beat.lines, beat.say, token)
                                if idx >= 0:
                                    self._beats.append(beat)
                                    if not self._title and beat.lines:
                                        for line in beat.lines:
                                            if line.upper().startswith("TITLE "):
                                                self._title = line[6:].strip()[:80]
                                                explain3d.set_title(self._title, token)
                                    await queue.put(beat)
                        if parser.is_stuck:
                            break
                    for piece in parser.flush():
                        if piece.kind == "stage":
                            pending.append(piece.text)
                        elif piece.kind == "say" and len(self._beats) < MAX_BEATS:
                            beat = LessonBeat(tuple(pending), piece.text)
                            pending = []
                            idx = explain3d.append_beat(beat.lines, beat.say, token)
                            if idx >= 0:
                                self._beats.append(beat)
                                await queue.put(beat)
            except asyncio.CancelledError:
                raise
            except Exception as exc:  # noqa: BLE001 - report cleanly to the user
                if not self._beats:
                    await self.emit(
                        "say",
                        text=f"Could not build the 3D lesson right now ({error_text(exc)}).",
                    )
            finally:
                await queue.put(None)  # sentinel

        producer = asyncio.create_task(produce())
        try:
            i = explain3d.get_state(token).applied if explain3d.get_state(token) else 0
            while True:
                beat = await queue.get()
                if beat is None:
                    break
                # Skip any beats already revealed by a follow-up on the same lesson.
                if i < len(self._beats):
                    ok = await self._speak_beat(i, beat, token)
                    i += 1
                    if not ok:
                        break
            else:
                pass
            if not self._paused and self._beats:
                await self.emit(
                    "explain3d.beat",
                    index=max(0, i - 1),
                    say="",
                    title=self._title,
                    total=len(self._beats),
                    action="done",
                    speed=self._speed,
                    token=token,
                )
        except asyncio.CancelledError:
            return
        finally:
            if not producer.done():
                producer.cancel()
                with suppress(Exception):
                    await producer

    async def control(self, action: str) -> dict:
        """Apply pause/resume/back/restart/slower/faster/close."""
        action = (action or "").strip().lower()
        if not self.is_open() and action != "close":
            return {"action": action, "error": "no lesson"}
        echo = explain3d.control(action, self._token)
        token = self._token
        beats = list(self._beats)
        gen = self._generation
        if action in ("close", "pause", "restart", "back"):
            await self._cancel()
        if action == "close":
            await self.stop(close=True)
            await self.emit(
                "explain3d.beat", index=0, say="", title="", total=0,
                action="close", speed=self._speed, token=token or "",
            )
            return echo
        if action == "pause":
            self._paused = True
            await self.emit(
                "explain3d.beat", index=echo["index"], say="", title=self._title,
                total=len(beats), action="pause", speed=self._speed, token=token or "",
            )
            return echo
        if action == "resume":
            self._paused = False
            applied = explain3d.get_state(token).applied if token else 0
            from_idx = max(0, min(applied, len(beats)))
            if from_idx > 0:
                # Re-say the sentence whose stage is currently showing, then go on.
                from_idx -= 1
            self._task = asyncio.create_task(self._play(beats, token, from_idx))
            return echo
        if action == "restart":
            self._paused = False
            if beats:
                self._task = asyncio.create_task(self._play(beats, token, 0))
            return echo
        if action == "back":
            self._paused = False
            idx = echo["index"]
            if 0 <= idx < len(beats):
                self._task = asyncio.create_task(self._play(beats, token, idx))
            return echo
        if action in ("slower", "faster"):
            self._speed = float(echo["speed"])
            explain3d.get_state(token).speed = self._speed if token else 1.0
            await self.emit(
                "explain3d.beat", index=echo["index"], say="", title=self._title,
                total=len(beats), action="pace", speed=self._speed, token=token or "",
            )
        return echo
