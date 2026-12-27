"""Voice pipeline: audio chunks -> VAD -> partial + final STT ->
`addressed_to_agent` decision -> utterance callbacks.

Acting before the utterance ends: while speech is ongoing we transcribe the
audio so far every `partial_every_s`. As soon as a partial is judged
addressed to the agent with p >= `act_threshold`, `on_intent(partial)` fires
and the brain can start. The final transcript is delivered later through
`on_final` so the brain can correct course.
"""

from __future__ import annotations

import asyncio
import re
import time
from dataclasses import dataclass, field
from typing import Any, AsyncIterator, Awaitable, Callable

from ..config import audio_defaults
from ..decide import base as dq
from ..decide.base import Decider
from .early import EarlyTranscriber
from .stt import STT, transcribe_pinned
from .utterance import sanitize_transcript
from .wake import strip_wake
from .vad import EnergyVAD

INTENT_COMPLETE = dq.Question(
    name="intent_complete",
    kind="predicate",
    instructions=(
        "This is a partial live transcript; the speaker may still be talking. Does it "
        "already contain a complete, actionable request (what to do and on what), so an "
        "assistant could start acting now without waiting for the rest?"
    ),
)


@dataclass
class VoiceEvent:
    kind: str  # partial | intent | final | ignored | stt_error
    text: str
    t: float  # seconds since pipeline start
    probability: float | None = None
    stt_ms: float = 0.0
    decide_ms: float = 0.0


class TranscriptionFailed(RuntimeError):
    """Speech was heard but could not be transcribed: not the same as silence
    or speech meant for someone else (public issue #166)."""


class VoiceDecisionFailed(RuntimeError):
    """The decider could not judge a final transcript and no request was accepted."""


def stt_failure_reason(exc: BaseException) -> str:
    """A short reason for a failed transcription: a status code or the kind of
    failure, never the provider's response text."""
    import httpx

    if isinstance(exc, httpx.TimeoutException):
        return "timed out"
    if isinstance(exc, httpx.ConnectError):
        return "no server answered"
    if isinstance(exc, httpx.TransportError):
        return "network error"
    text = str(exc)
    if m := re.search(r"\bHTTP (\d{3})\b", text):
        return f"HTTP {m.group(1)}"
    if "no API key" in text:
        return "no API key"
    return type(exc).__name__


# configs/audio.json (via config.py): the pipeline and the VAD read one table.
_AUDIO = audio_defaults()

# Exception class names that mean "the decider could not be reached", not
# "the decider answered". Checked by name so audio/ imports no HTTP client.



@dataclass
class VoicePipeline:
    stt: STT
    decider: Decider | None
    partial_every_s: float = 1.0
    act_threshold: float = field(default_factory=lambda: float(_AUDIO["voice_act_threshold"]))
    min_words_for_intent: int = field(default_factory=lambda: int(_AUDIO["voice_min_words"]))
    # Energy VAD thresholds (audio/vad.py); the pipeline passes them through.
    vad_margin_db: float = field(default_factory=lambda: float(_AUDIO["vad_margin_db"]))
    vad_min_db: float = field(default_factory=lambda: float(_AUDIO["vad_min_db"]))
    vad_start_ms: int = field(default_factory=lambda: int(_AUDIO["vad_start_ms"]))
    vad_hangover_ms: int = field(default_factory=lambda: int(_AUDIO["vad_hangover_ms"]))
    vad_noise_escape_ms: int = field(default_factory=lambda: int(_AUDIO["vad_noise_escape_ms"]))
    vad_noise_escape_db: float = field(default_factory=lambda: float(_AUDIO["vad_noise_escape_db"]))
    vad_noise_steady_db: float = field(default_factory=lambda: float(_AUDIO["vad_noise_steady_db"]))
    vad_max_utterance_s: float = field(default_factory=lambda: float(_AUDIO["vad_max_utterance_s"]))
    # Transcribe the final in the VAD's hangover pause (audio/early.py).
    early: bool = False
    events: list[VoiceEvent] = field(default_factory=list)
    # Reasons of the final transcriptions that failed (stt_failure_reason).
    stt_failures: list[str] = field(default_factory=list)
    # Reasons (class names) of addressed-to-agent decisions that failed. A
    # failed decision drops the utterance, so this is the only evidence.
    decision_errors: list[str] = field(default_factory=list)
    # Optional stage log: one line per pipeline stage, stamped with the ms
    # since the stream opened (audio, partial, transcript, decide, intent,
    # final, stt_error, decide_error).
    trace: Callable[[str], None] | None = None
    # Vocabulary terms fed to STT; a transcript that merely echoes them is dropped.
    hints: list[str] = field(default_factory=list)
    # Optional wake phrase (comma-separated aliases); "" disables the gate.
    wake_word: str = ""
    # True when the overlay/session is already active or audio is attached to a wake trigger.
    addressed_active: bool = False
    # Voice activity enhancement: adjust VAD thresholds based on background noise
    vad_noise_adaptation: bool = True
    # Minimum confidence for intent detection
    intent_confidence: float = 0.8
    # Seconds of silence before finalizing (overrides VAD hangover)
    final_silence_ms: int | None = None
    # Optional brain.lang.LanguageLock: re-reads drifted transcripts in the
    # user's language. Duck-typed so audio/ never imports brain/ at module load.
    language_lock: Any = None
    # Offline decider used when the configured one cannot be reached. A dead
    # or unreachable endpoint made every utterance wait ~2.5 s and then vanish;
    # the offline judge answers in about a millisecond instead.
    fallback_decider: Any = None
    # Optional safe-instants predicate (e.g. scroll/page/zoom). A complete
    # short command can fire before the final transcript without waiting for
    # the four-word gate, once addressed (wake phrase or active session).
    instant_ready: Callable[[str], bool] | None = None
    instant_stable_hits: int = 2
    _fallback_active: bool = field(default=False, init=False, repr=False)
    had_final_decision_failure: bool = field(default=False, init=False)
    _start: float = field(default=0.0, init=False, repr=False)
    _fired: bool = field(default=False, init=False, repr=False)
    _instant_candidate: str = field(default="", init=False, repr=False)
    _instant_hits: int = field(default=0, init=False, repr=False)
    on_intent: Callable[[str], Awaitable[None] | None] | None = None
    on_final: Callable[[str], Awaitable[None] | None] | None = None

    def _stage(self, kind: str, detail: str = "") -> None:
        """One pipeline stage line, when a trace sink is set. Never raises:
        logging must not break a turn."""
        cb = self.trace
        if cb is None:
            return
        base = self._start or time.monotonic()  # called outside run() in tests
        try:
            cb(f"{(time.monotonic() - base) * 1000:8.1f}ms {kind} {detail}".rstrip())
        except Exception:
            pass

    async def _addressed(self, text: str, partial: bool = False) -> tuple[float | None, float]:
        """P(addressed to agent). For partials, batch `intent_complete` in the
        same call and return the smaller of the two probabilities, so we only
        act early once the request itself is already clear."""
        if self.decider is None:
            return 1.0, 0.0
        if not partial and (self.addressed_active or getattr(self, "_wake_acted", False)):
            return 1.0, 0.0
        questions = [dq.addressed_to_agent()]
        if partial:
            questions.append(INTENT_COMPLETE)
        t0 = time.perf_counter()
        try:
            p, _ = await self._ask(self.decider, questions, text)
            ms = (time.perf_counter() - t0) * 1000
            self._stage("decide", f"p={'-' if p is None else f'{p:.2f}'} ms={ms:.0f} partial={partial}")
            return p, ms
        except Exception as exc:
            # Was silent. A bare `except` here made a dead decider look like a
            # user who was not talking: every utterance was dropped with no
            # line in any log. Keep failing closed, but say why.
            ms = (time.perf_counter() - t0) * 1000
            self.decision_errors.append(type(exc).__name__)
            self._stage("decide_error", f"{type(exc).__name__} ms={ms:.0f} partial={partial}")
            # An endpoint that cannot be reached is not a user who stayed
            # quiet. Judge the same words with the offline decider instead of
            # dropping them, and keep using it for the rest of the run.
            if self._can_fall_back(exc):
                self._fallback_active = True
                self._stage("decide_fallback", f"why={type(exc).__name__}")
                try:
                    p, fms = await self._ask(self.fallback_decider, questions, text)
                except Exception as again:
                    self.decision_errors.append(type(again).__name__)
                    self._stage("decide_error", f"fallback {type(again).__name__} partial={partial}")
                    return None, ms + (time.perf_counter() - t0) * 1000
                # The turn was judged, so the failure no longer counts.
                self.decision_errors.pop()
                self._stage(
                    "decide",
                    f"p={'-' if p is None else f'{p:.2f}'} ms={fms:.0f} partial={partial} fallback=True",
                )
                return p, ms + fms
            return None, ms

    async def _ask(self, decider: Any, questions: list[Any], text: str) -> tuple[float | None, float]:
        """One decision from one decider: (probability, milliseconds)."""
        t0 = time.perf_counter()
        async with asyncio.timeout(5.0):
            answers = await decider.decide(questions, text=text)
        probs = [a.probability for a in answers if a.probability is not None]
        return (min(probs) if probs else None), (time.perf_counter() - t0) * 1000

    def _can_fall_back(self, exc: BaseException) -> bool:
        """True when the decider looked unreachable, not merely unsure."""
        if self.fallback_decider is None or self._fallback_active:
            return False
        # Only "no answer at all" errors fall back. A timeout is a slow
        # answer, and a slow answer keeps the fail-closed rule: a turn nobody
        # judged must not start a task.
        return dq.is_unreachable(exc)

    async def _emit(self, cb, text: str) -> None:
        if cb is None:
            return
        r = cb(text)
        if asyncio.iscoroutine(r):
            await r

    async def run(self, chunks: AsyncIterator[tuple[bytes, int]]) -> list[VoiceEvent]:
        start = time.monotonic()
        vad: EnergyVAD | None = None
        last_partial = 0.0
        self.had_final_decision_failure = False
        self._fired = False
        self._wake_acted = False
        pending: asyncio.Task | None = None
        pending_fired = False
        accept_partials = False
        early: EarlyTranscriber | None = None
        self._start = start

        async def partial(pcm: bytes, rate: int) -> None:
            nonlocal pending_fired
            if not accept_partials:
                return  # utterance ended or gate is closed: don't pay a wasted STT call
            t0 = time.perf_counter()
            try:
                text = sanitize_transcript(
                    await self.stt.transcribe(pcm, rate), pcm=pcm, rate=rate, hints=self.hints
                ).text
                wake = strip_wake(text, self.wake_word)
                text = wake.text if wake.acted else ""
            except Exception as exc:
                self._stage("stt_partial_error", type(exc).__name__)
                return
            if not accept_partials:
                return
            stt_ms = (time.perf_counter() - t0) * 1000
            if text:
                self._stage("partial", f"stt_ms={stt_ms:.0f} text={text!r}")
            ev = VoiceEvent("partial", text, time.monotonic() - start, stt_ms=stt_ms)
            self.events.append(ev)
            if self._fired:
                return
            is_instant = bool(self.instant_ready is not None and self.instant_ready(text))
            if is_instant:
                # A wake phrase counts as addressed (wake.matched is non-empty);
                # with no wake configured only an active session or an explicit
                # addressed_active overlay may skip the decider.
                addressed = self.addressed_active or bool(wake.matched)
                if addressed:
                    if text == self._instant_candidate:
                        self._instant_hits += 1
                    else:
                        self._instant_candidate = text
                        self._instant_hits = 1
                    if self._instant_hits >= max(1, self.instant_stable_hits):
                        self._fired = True
                        pending_fired = True
                        self.events.append(
                            VoiceEvent("intent", text, time.monotonic() - start, 1.0, stt_ms, 0.0)
                        )
                        self._stage("intent", f"p=1.00 instant=True text={text!r}")
                        await self._emit(self.on_intent, text)
                    return
                # No wake/active evidence: fall through to the decider so
                # background chatter that happens to look like a command is
                # still judged, even below the four-word gate.
            # Smart Turn: a 2+ word partial ending with terminal punctuation (.?!)
            # is likely a complete short utterance; allow it to be judged early.
            has_terminal_punct = text.rstrip().endswith((".", "?", "!"))
            word_count = len(text.split())
            if word_count < self.min_words_for_intent and not (has_terminal_punct and word_count >= 2):
                return
            p, dms = await self._addressed(text, partial=True)
            if accept_partials and p is not None and p >= self.act_threshold and not self._fired:
                self._fired = True
                pending_fired = True
                self.events.append(VoiceEvent("intent", text, time.monotonic() - start, p, stt_ms, dms))
                self._stage("intent", f"p={p:.2f} text={text!r}")
                await self._emit(self.on_intent, text)

        async def finish_utterance(pcm: bytes, rate: int) -> None:
            nonlocal pending, accept_partials, early
            # A recognizer or decider may still return a result when cancelled.
            accept_partials = False
            # Stop unpublished partials. An intent callback that already
            # started may need the final transcript before it can return.
            if pending is not None and not pending_fired:
                if pending.done():
                    await pending
                else:
                    pending.cancel()
                    await asyncio.gather(pending, return_exceptions=True)
                pending = None
            current, early = early, None
            await self._final(pcm, rate, start, current)
            self._fired = False
            self._instant_candidate = ""
            self._instant_hits = 0
        self._wake_acted = False

        try:
            async for pcm, rate in chunks:
                if vad is None:
                    self._stage("audio", f"rate={rate} chunk_bytes={len(pcm)}")
                    vad = EnergyVAD(
                        rate=rate,
                        margin_db=self.vad_margin_db,
                        min_db=self.vad_min_db,
                        start_ms=self.vad_start_ms,
                        hangover_ms=self.vad_hangover_ms,
                        noise_escape_ms=self.vad_noise_escape_ms,
                        noise_escape_db=self.vad_noise_escape_db,
                        noise_steady_db=self.vad_noise_steady_db,
                        max_utterance_s=self.vad_max_utterance_s,
                    )
                # Copy the utterance so far only when we can submit it.
                partial_due = (
                    accept_partials
                    and (pending is None or pending.done())
                    and time.monotonic() - last_partial >= self.partial_every_s
                )
                fed = False
                for ev in vad.feed(pcm, emit_speech=partial_due):
                    if ev.kind == "start":
                        if self.early:
                            # Starts from the floor the VAD has learned, so a
                            # fan heard before the request is not taken for voice.
                            early = EarlyTranscriber(self.stt, rate, noise_db=vad.noise_db)
                        fed = True  # this chunk is the VAD's pre-roll, not the pause
                        accept_partials = True
                        last_partial = time.monotonic()
                        self._fired = False
                        self._wake_acted = False
                        self._instant_candidate = ""
                        self._instant_hits = 0
                    elif ev.kind == "speech":
                        if early is not None and not fed:
                            early.feed(pcm, ev.pcm)
                            fed = True
                        last_partial = time.monotonic()
                        pending_fired = False
                        pending = asyncio.create_task(partial(ev.pcm, rate))
                    elif ev.kind == "end":
                        if early is not None and not fed:
                            early.feed(pcm, ev.pcm)
                            fed = True
                        await finish_utterance(ev.pcm, rate)
                if early is not None and not fed:
                    # No speech snapshot this chunk (none is copied between
                    # partials): the early run copies the utterance only when
                    # it starts.
                    early.feed(pcm, vad.utterance)
            if vad is not None:
                for ev in vad.flush():
                    await finish_utterance(ev.pcm, rate)
            if pending is not None:
                await pending
            return self.events
        finally:
            accept_partials = False
            if pending is not None:
                pending.cancel()
                await asyncio.gather(pending, return_exceptions=True)
            if early is not None:
                early.cancel()

    async def _final(self, pcm: bytes, rate: int, start: float, early: EarlyTranscriber | None = None) -> None:
        t0 = time.perf_counter()
        try:
            text = await early.take() if early is not None else None
            if text is None:
                text = await self.stt.transcribe(pcm, rate)
            text = sanitize_transcript(text, pcm=pcm, rate=rate, hints=self.hints).text
            wake = strip_wake(text, self.wake_word)
            if self.wake_word.strip() and wake.acted:
                self._wake_acted = True
            text = wake.text if wake.acted else ""
            if text and self.language_lock is not None and self.language_lock.needs_reread(text):
                pinned = await transcribe_pinned(self.stt, pcm, rate, self.language_lock.pin)
                if pinned:
                    again = sanitize_transcript(pinned, pcm=pcm, rate=rate, hints=self.hints).text
                    if again:
                        text = again
        except Exception as exc:
            reason = stt_failure_reason(exc)
            self.stt_failures.append(reason)
            self.events.append(VoiceEvent("stt_error", reason, time.monotonic() - start))
            self._stage("stt_error", reason)
            return
        stt_ms = (time.perf_counter() - t0) * 1000
        if not text:
            self._stage("no_words", f"stt_ms={stt_ms:.0f}")
            return
        self._stage("transcript", f"stt_ms={stt_ms:.0f} words={len(text.split())} text={text!r}")
        fired = self._fired
        p, dms = (1.0, 0.0) if fired else await self._addressed(text)
        # p is None only when a configured decider failed or gave no answer:
        # fail closed, so speech nobody judged as addressed never starts a task.
        if p is None:
            self.had_final_decision_failure = True
        kind = "final" if (p is not None and p >= 0.5) else "ignored"
        self.events.append(VoiceEvent(kind, text, time.monotonic() - start, p, stt_ms, dms))
        if kind == "final":
            if not self._fired:
                self._fired = True
                self._stage("action", f"text={text!r}")
                await self._emit(self.on_intent, text)
            await self._emit(self.on_final, text)
        else:
            # p is None (a decider failure) or too low: the words were heard
            # and then dropped. Say which, or the mic looks broken.
            self._stage("ignored", f"p={'-' if p is None else f'{p:.2f}'} text={text!r}")
