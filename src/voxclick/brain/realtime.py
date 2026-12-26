"""Real-time execution policies for the agent loop.

Kept separate from the planner's decision logic so each policy can be tested
and tuned on its own:

1. ``RiskBatcher`` coalesces the risk assessments for lines streamed in one
   turn into ONE decider request sharing ONE observation (one screenshot upload
   instead of N), while keeping the exact rules of ``SafetyGate.assess``.
2. ``ActionPolicy`` / ``execute_with_policy`` give every action a bounded
   timeout and bounded retries, restricted to idempotent verbs so a retry can
   never duplicate a click, key press, type, open or send.
3. ``FreshnessPolicy`` / ``pick_fresh_frame`` reuse an already-fresh frame
   instead of unconditionally waiting for a new capture, and bound the wait
   when the frame is stale.
4. ``LoopObserver`` emits structured stage events (observe / plan / gate /
   act / retry / recover / replan / done) so the loop is explicit and
   observable in telemetry and the CLI without changing the wire protocol.
"""

from __future__ import annotations

import asyncio
import time
from collections import OrderedDict
from dataclasses import dataclass
from typing import Any, Awaitable, Callable, Iterable, Sequence

from ..clock import SessionClock
from ..commands import Command
from ..safety.gate import SafetyGate, Verdict
from ..types import Frame

# How long to wait for more streamed lines before sending the batched risk
# question. Lines of one planner turn normally arrive within a few ms of each
# other, so 25 ms captures most of a turn's lines without delaying the first
# action by a full response time.
DEFAULT_COALESCE_S = 0.025
MAX_BATCH = 8
CACHE_LIMIT = 64

# Only verbs whose repetition cannot change the outcome may be retried. A
# `click`, `type`, `press`, `open`, `drag`, `hold` or `release` has no safe
# automatic retry: the client may have applied it before the ack was lost.
IDEMPOTENT_VERBS = frozenset({"move", "scroll", "wait", "inspect"})

# Errors that mean "the command probably never ran" rather than "the command
# was refused". Everything else (deny, bad_command, approval, guide_mode,
# dry_run_only) is a real refusal and stops the turn.
RETRYABLE_ERRORS = (
    "timeout",
    "timed out",
    "no acknowledgement",
    "stale_target",
    "connection",
    "reset",
    "transport",
    "busy",
)


@dataclass(frozen=True)
class ActionPolicy:
    timeout_s: float = 8.0
    max_attempts: int = 2
    backoff_s: float = 0.12
    max_backoff_s: float = 0.6


@dataclass
class ActionOutcome:
    """Structured result of one action (all attempts included)."""

    result: Any
    attempts: int = 1
    elapsed_ms: float = 0.0
    error: str | None = None
    timed_out: bool = False
    # "replan": the observation changed; "recover": try a different way on the
    # next planner turn; "stop": fail closed; "" = success.
    recovery: str = ""


@dataclass(frozen=True)
class FreshnessPolicy:
    max_age_s: float = 1.5
    wait_s: float = 0.6


@dataclass
class LoopObserver:
    """Emit observable agent-loop stages without coupling the brain to a UI."""

    on_event: Callable[[str, dict[str, Any]], Awaitable[Any] | Any] | None = None
    on_log: Callable[[str, dict[str, Any]], Any] | None = None
    clock: SessionClock | None = None

    async def stage(self, stage: str, **fields: Any) -> None:
        """Emit one loop stage. Never log raw command text: a typed line may
        contain private words (see tests/test_task_note_ack.py)."""
        t = self.clock.now() if self.clock is not None else time.monotonic()
        data = {"stage": stage, "t": round(t, 3), **fields}
        if self.on_log is not None:
            try:
                self.on_log("agent_loop", **data)
            except Exception:
                pass
        if self.on_event is not None:
            try:
                res = self.on_event(stage, data)
                if asyncio.iscoroutine(res):
                    await res
            except Exception:
                # Observability must never break task execution.
                pass


def is_retryable_error(error: str | None) -> bool:
    if not error:
        return False
    low = error.lower()
    return any(token in low for token in RETRYABLE_ERRORS)


def recovery_for(error: str | None) -> str:
    if not error:
        return ""
    if "stale_target" in error:
        return "replan"
    if is_retryable_error(error):
        return "recover"
    return "stop"


async def execute_with_policy(
    execute: Callable[[], Awaitable[Any]],
    cmd: Command,
    policy: ActionPolicy | None = None,
    *,
    observer: LoopObserver | None = None,
    timing: Any = None,
) -> ActionOutcome:
    """Run an action with a bounded timeout and bounded retries.

    Retries are allowed only for idempotent verbs and transport-like errors;
    a mutating action is attempted exactly once. `execute` must return an
    object with an ``.error`` attribute (``ExecResult``).
    """
    p = policy or ActionPolicy()
    can_retry = cmd.verb in IDEMPOTENT_VERBS
    attempts_allowed = max(1, min(p.max_attempts, 2 if can_retry else 1))
    t0 = time.perf_counter()
    last: Any = None
    timed_out = False
    for attempt in range(1, attempts_allowed + 1):
        try:
            async with asyncio.timeout(p.timeout_s):
                last = await execute()
            error = getattr(last, "error", None)
        except TimeoutError:
            timed_out = True
            error = f"action timeout after {p.timeout_s:g}s"
            last = None
        if not error:
            return ActionOutcome(
                result=last,
                attempts=attempt,
                elapsed_ms=(time.perf_counter() - t0) * 1000,
            )
        can_retry_now = (
            can_retry and attempt < attempts_allowed and is_retryable_error(str(error))
        )
        if can_retry_now:
            if observer is not None:
                await observer.stage(
                    "retry",
                    verb=cmd.verb,
                    attempt=attempt,
                    error=str(error)[:200],
                    next_in_s=min(p.backoff_s * 2 ** (attempt - 1), p.max_backoff_s),
                )
            if timing is not None:
                timing.extra.setdefault("retries", []).append(str(error)[:120])
            await asyncio.sleep(min(p.backoff_s * 2 ** (attempt - 1), p.max_backoff_s))
            continue
        break
    error_s = str(error) if error else "no result"
    return ActionOutcome(
        result=last,
        attempts=attempt,
        elapsed_ms=(time.perf_counter() - t0) * 1000,
        error=error_s,
        timed_out=timed_out,
        recovery=recovery_for(error_s),
    )


async def pick_fresh_frame(
    ring: Any,
    clock: SessionClock,
    *,
    fresh_after: float | None = None,
    policy: FreshnessPolicy | None = None,
) -> Frame | None:
    """Return the newest frame that satisfies `fresh_after`, waiting only when
    the ring has none yet. Unlike an unconditional wait_for a new frame, a
    frame captured 200 ms ago is good enough to start model inference on, so
    the planner overlaps with capture instead of idling behind it."""
    p = policy or FreshnessPolicy()
    now = clock.now()
    newest = ring.newest()
    if newest is not None and (fresh_after is None or newest.t > fresh_after):
        if now - newest.t <= p.max_age_s:
            return newest
    found = await ring.wait_for(
        lambda f: (fresh_after is None or f.t > fresh_after) and clock.now() - f.t <= p.max_age_s,
        p.wait_s,
    )
    return found or ring.newest()


@dataclass
class _RiskItem:
    cmd: Command
    frame: Frame | None
    context: str
    under: str
    targets: Sequence[dict]
    held: frozenset[str]
    allow_fast: bool
    what: str
    action: str
    key: tuple[str, str, str, tuple[str, ...]]
    future: asyncio.Future[Verdict]


class RiskBatcher:
    """Coalesce risk decisions for lines streamed in one planner turn.

    ``submit`` returns a Future[Verdict] and a flag saying whether a decider
    question was queued. Lines the deterministic rules can settle (deny,
    fast path, approval_mode=every, need for no risk check) resolve immediately
    with zero decider calls. Queued lines share one ``assess_batch`` call
    (one HTTP request, one screenshot upload) once the coalescing window
    elapses or ``flush`` is called.
    """

    def __init__(
        self,
        gate: SafetyGate,
        *,
        coalesce_s: float = DEFAULT_COALESCE_S,
        max_batch: int = MAX_BATCH,
    ) -> None:
        self.gate = gate
        self.coalesce_s = coalesce_s
        self.max_batch = max_batch
        self._pending: list[_RiskItem] = []
        self._timer: asyncio.Task | None = None
        self._flushing: asyncio.Task | None = None
        self._cache: OrderedDict[tuple[str, str, str, tuple[str, ...]], Verdict] = OrderedDict()
        self.decider_calls = 0
        self.questions_batched = 0
        self.cache_hits = 0

    def submit(
        self,
        cmd: Command,
        *,
        frame: Frame | None = None,
        context: str = "",
        under: str = "",
        targets: Sequence[dict] = (),
        held: Iterable[str] = (),
        allow_fast: bool = True,
    ) -> tuple[asyncio.Future[Verdict], bool]:
        loop = asyncio.get_running_loop()
        fut: asyncio.Future[Verdict] = loop.create_future()
        held_frozen = frozenset(held)
        verdict = self.gate.pre_assess(cmd, held_frozen, allow_fast)
        if verdict is not None:
            fut.set_result(verdict)
            return fut, False

        what = self.gate._describe(cmd, under, targets)
        target = f"\nTarget element (untrusted app text): {what}" if what else ""
        action = f"Proposed action: {cmd.raw}{target}"
        obs = frame.observation_id if frame is not None else ""
        key = (obs, cmd.raw, what, tuple(sorted(held_frozen)))
        cached = self._cache.get(key)
        if cached is not None:
            self._cache.move_to_end(key)
            self.cache_hits += 1
            fut.set_result(cached)
            return fut, False

        item = _RiskItem(
            cmd=cmd,
            frame=frame,
            context=context,
            under=under,
            targets=tuple(targets),
            held=held_frozen,
            allow_fast=allow_fast,
            what=what,
            action=action,
            key=key,
            future=fut,
        )
        self._pending.append(item)
        if len(self._pending) >= self.max_batch:
            self._schedule(0.0)
        elif self._timer is None:
            self._schedule(self.coalesce_s)
        return fut, True

    def _schedule(self, delay: float) -> None:
        if self._timer is not None and not self._timer.done():
            self._timer.cancel()
        if delay <= 0:
            self._timer = asyncio.create_task(self.flush())
        else:
            self._timer = asyncio.create_task(self._flush_after(delay))

    async def _flush_after(self, delay: float) -> None:
        await asyncio.sleep(delay)
        await self.flush()

    async def flush(self) -> None:
        """Send all queued risk questions in one request. Idempotent.

        A caller may arrive while the coalescing timer's flush is already
        awaiting the decider (the normal case when the stream ends right after
        risky lines). Cancel only the *pending* timer, never an in-flight
        flush: cancelling it would drop the resolved verdicts and leave the
        dispatcher waiting on futures that never complete.
        """
        if (
            self._timer is not None
            and self._timer is not asyncio.current_task()
            and self._timer is not self._flushing
            and not self._timer.done()
        ):
            self._timer.cancel()
        if self._flushing is not None and self._flushing is not asyncio.current_task() and not self._flushing.done():
            await asyncio.shield(self._flushing)
        while self._pending:
            items = self._pending
            self._pending = []
            self._flushing = asyncio.current_task()
            try:
                await self._send(items)
            finally:
                self._flushing = None

    async def _send(self, items: list[_RiskItem]) -> None:
        first_frame = items[0].frame
        context = items[0].context
        batch_items = [
            {
                "cmd": it.cmd,
                "under": it.under,
                "targets": it.targets,
                "held": it.held,
                "allow_fast": it.allow_fast,
            }
            for it in items
        ]
        try:
            verdicts = await self.gate.assess_batch(batch_items, frame=first_frame, context=context)
            self.decider_calls += 1
            self.questions_batched += len(items)
        except Exception:
            # Fail closed: ask the user for every unresolved action.
            verdicts = [Verdict("confirm", "batch risk decision failed") for _ in items]
        for it, verdict in zip(items, verdicts):
            self._cache[it.key] = verdict
            if not it.future.done():
                it.future.set_result(verdict)
        while len(self._cache) > CACHE_LIMIT:
            self._cache.popitem(last=False)

    def cancel(self) -> None:
        """Cancel the timer and any unresolved futures (on stream error)."""
        if self._timer is not None and not self._timer.done():
            self._timer.cancel()
        if self._flushing is not None and self._flushing is not asyncio.current_task() and not self._flushing.done():
            self._flushing.cancel()
        for it in self._pending:
            if not it.future.done():
                it.future.cancel()
        self._pending = []
