"""Dependency-DAG scheduler for compound commands (SPEED_PLAN_V4 Phase 4).

A plan is a list of typed steps. Independent steps run concurrently up to a
bounded limit; a step waits only on the steps it names in ``depends_on``.
Failures skip dependants instead of hanging them, retries are bounded and
opt-in, and cancellation propagates to every step that has not finished.

This module is pure asyncio: it knows nothing about the brain, the safety gate
or the client. The caller supplies an ``execute(step, context)`` coroutine.
"""

from __future__ import annotations

import asyncio
import re
from collections.abc import Awaitable, Callable, Sequence
from dataclasses import dataclass, field
from typing import Any

# The four roles in Line's supervisor split, narrowed to what a local brain
# can dispatch. ``operator`` steps move focus or send input, so they are
# serialized; the other roles can overlap safely.
ROLES = ("navigator", "operator", "verifier", "reporter")
# Concrete workers the brain can dispatch. Each maps to one of the roles
# above when a step names a worker without an explicit role.
WORKERS = ("desktop", "browser", "verifier", "reporter", "research", "mail", "calendar", "mcp", "tool")
TOOL_WORKERS = frozenset({"research", "mail", "calendar", "mcp", "tool"})
WORKER_ROLES = {
    "desktop": "operator",
    "browser": "navigator",
    "verifier": "verifier",
    "reporter": "reporter",
    "research": "navigator",
    "mail": "operator",
    "calendar": "navigator",
    "mcp": "operator",
    "tool": "operator",
}
EXCLUSIVE_ROLES = frozenset({"operator"})
SAFE_ACTIONS = frozenset({"query", "read", "inspect", "say", "note", "open"})
DEFAULT_CONCURRENCY = 4
DEFAULT_RETRIES = 1
DEFAULT_TIMEOUT_S = 30.0
MAX_STEPS = 40


class PlanError(ValueError):
    """A plan cannot be scheduled (duplicate id, missing edge, cycle)."""


@dataclass(frozen=True)
class Step:
    """One typed action in a plan.

    ``line`` is the ordinary command line this step expands to; ``instruction``
    is the worker-level intent when a step is not written as one literal line
    (a reporter says it, a worker turns it into a line or uses a dependency's
    output). ``target`` and ``risk`` are metadata for the gate and the step
    feed. ``retryable`` is false by default: side-effecting actions are never
    replayed by the scheduler, only explicitly safe ones.
    """

    id: str
    action: str
    line: str = ""
    target: str = ""
    depends_on: tuple[str, ...] = ()
    risk: float = 0.0
    source: str = "model"
    role: str = "operator"
    retryable: bool = False
    worker: str = ""
    instruction: str = ""

    def as_dict(self) -> dict[str, Any]:
        return {
            "id": self.id,
            "action": self.action,
            "line": self.line,
            "target": self.target,
            "depends_on": list(self.depends_on),
            "risk": self.risk,
            "source": self.source,
            "role": self.role,
            "retryable": self.retryable,
            "worker": self.worker,
            "instruction": self.instruction,
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> Step:
        if not isinstance(data, dict):
            raise PlanError("each step must be an object")
        sid = str(data.get("id") or "").strip()
        action = str(data.get("action") or "").strip().lower()
        if not sid or not action:
            raise PlanError("each step needs an id and an action")
        deps = data.get("depends_on", data.get("dependsOn", []))
        if isinstance(deps, str):
            deps = [deps]
        if not isinstance(deps, (list, tuple)):
            raise PlanError(f"step {sid}: depends_on must be a list")
        worker = str(data.get("worker") or "").strip().lower()
        if worker not in WORKERS:
            worker = ""
        role = str(data.get("role") or "").strip().lower()
        if role not in ROLES:
            role = WORKER_ROLES.get(worker, "operator")
        try:
            risk = float(data.get("risk") or 0.0)
        except (TypeError, ValueError):
            risk = 0.0
        return cls(
            id=sid,
            action=action,
            line=str(data.get("line") or ""),
            target=str(data.get("target") or ""),
            depends_on=tuple(str(d).strip() for d in deps if str(d).strip()),
            risk=min(1.0, max(0.0, risk)),
            source=str(data.get("source") or "model").strip().lower(),
            role=role,
            retryable=bool(data.get("retryable") or action in SAFE_ACTIONS),
            worker=worker,
            instruction=str(data.get("instruction") or ""),
        )


@dataclass
class StepResult:
    id: str
    ok: bool
    value: Any = None
    error: str = ""
    attempts: int = 0
    skipped: bool = False

    def as_dict(self) -> dict[str, Any]:
        return {
            "id": self.id,
            "ok": self.ok,
            "value": self.value,
            "error": self.error,
            "attempts": self.attempts,
            "skipped": self.skipped,
        }


@dataclass
class PlanReport:
    results: dict[str, StepResult] = field(default_factory=dict)
    cancelled: bool = False

    @property
    def ok(self) -> bool:
        return not self.cancelled and all(r.ok for r in self.results.values())

    def failed(self) -> list[StepResult]:
        return [r for r in self.results.values() if not r.ok]

    def as_dict(self) -> dict[str, Any]:
        return {
            "ok": self.ok,
            "cancelled": self.cancelled,
            "results": {k: v.as_dict() for k, v in self.results.items()},
        }


def build_plan(data: Sequence[dict[str, Any] | Step]) -> list[Step]:
    """Validate and order a plan. Raises :class:`PlanError` on bad input."""
    if not isinstance(data, (list, tuple)):
        raise PlanError("plan must be a list of steps")
    if len(data) > MAX_STEPS:
        raise PlanError(f"plan has more than {MAX_STEPS} steps")
    steps = [s if isinstance(s, Step) else Step.from_dict(s) for s in data]
    if not steps:
        raise PlanError("plan is empty")
    ids = [s.id for s in steps]
    if len(set(ids)) != len(ids):
        raise PlanError("duplicate step id in plan")
    known = set(ids)
    for step in steps:
        for dep in step.depends_on:
            if dep not in known:
                raise PlanError(f"step {step.id}: unknown dependency {dep}")
            if dep == step.id:
                raise PlanError(f"step {step.id}: cannot depend on itself")
    # Kahn's algorithm: a cycle means no scheduling order exists.
    indegree = {s.id: len(s.depends_on) for s in steps}
    dependents: dict[str, list[str]] = {s.id: [] for s in steps}
    for step in steps:
        for dep in step.depends_on:
            dependents[dep].append(step.id)
    ready = [sid for sid, degree in indegree.items() if degree == 0]
    seen = 0
    while ready:
        sid = ready.pop()
        seen += 1
        for child in dependents[sid]:
            indegree[child] -= 1
            if indegree[child] == 0:
                ready.append(child)
    if seen != len(steps):
        raise PlanError("plan contains a dependency cycle")
    return steps


@dataclass
class AgentContext:
    """The shared blackboard passed to every role/worker agent.

    ``shared`` is the shared blackboard any agent may write. ``step_inputs``
    is filled by the scheduler before a step runs: for each dependency id it
    holds that dependency's result value, so a dependant worker can use what
    an earlier step actually produced.
    """

    task: str = ""
    shared: dict[str, Any] = field(default_factory=dict)
    step_inputs: dict[str, dict[str, Any]] = field(default_factory=dict)
    results: dict[str, Any] = field(default_factory=dict)

    def inputs_for(self, step_or_id: Step | str) -> dict[str, Any]:
        sid = step_or_id.id if isinstance(step_or_id, Step) else str(step_or_id)
        return self.step_inputs.get(sid, {})

    def render(self, text: str, step_or_id: Step | str) -> str:
        """Fill ``{dep_id}`` placeholders from dependency outputs."""
        if not text:
            return text
        inputs = self.inputs_for(step_or_id)

        def repl(match: Any) -> str:
            key = match.group(1)
            if key not in inputs:
                return match.group(0)
            value = inputs[key]
            if value is None:
                return ""
            return value if isinstance(value, str) else str(value)

        return re.sub(r"\{([A-Za-z0-9_]+)\}", repl, text)


class WorkerRegistry:
    """Concrete workers (desktop, browser, verifier, reporter) with handlers.

    A handler is ``async (step, context) -> value``. Steps without a worker
    fall back to ``default`` (usually the ordinary line executor). Registering
    a worker replaces its previous handler.
    """

    def __init__(
        self,
        context: AgentContext | None = None,
        *,
        default: Callable[[Step, AgentContext], Awaitable[Any]] | None = None,
    ) -> None:
        self.context = context or AgentContext()
        self.default = default
        self._handlers: dict[str, Callable[[Step, AgentContext], Awaitable[Any]]] = {}

    def register(self, worker: str, handler: Callable[[Step, AgentContext], Awaitable[Any]]) -> None:
        if worker not in WORKERS:
            raise PlanError(f"unknown worker {worker!r}; expected one of {', '.join(WORKERS)}")
        self._handlers[worker] = handler

    async def handle(self, step: Step) -> Any:
        handler = self._handlers.get(step.worker) or self.default
        if handler is None:
            raise PlanError(f"no handler for worker {step.worker!r}")
        return await handler(step, self.context)

    async def __call__(self, step: Step, context: AgentContext | None = None) -> Any:
        if context is not None:
            self.context = context
        return await self.handle(step)


class RoleAgents:
    """Three or four role agents, each handling only its own steps.

    A handler is ``async (step, context) -> value``. Registering a role replaces
    its previous handler; unregistered roles fall back to ``default``.
    """

    def __init__(
        self,
        context: AgentContext | None = None,
        *,
        default: Callable[[Step, AgentContext], Awaitable[Any]] | None = None,
    ) -> None:
        self.context = context or AgentContext()
        self.default = default
        self._handlers: dict[str, Callable[[Step, AgentContext], Awaitable[Any]]] = {}

    def register(self, role: str, handler: Callable[[Step, AgentContext], Awaitable[Any]]) -> None:
        if role not in ROLES:
            raise PlanError(f"unknown role {role!r}; expected one of {', '.join(ROLES)}")
        self._handlers[role] = handler

    async def handle(self, step: Step) -> Any:
        handler = self._handlers.get(step.role, self.default)
        if handler is None:
            raise PlanError(f"no handler for role {step.role!r}")
        return await handler(step, self.context)

    async def __call__(self, step: Step, context: AgentContext | None = None) -> Any:
        if context is not None:
            self.context = context
        return await self.handle(step)


Executor = Callable[[Step, AgentContext | None], Awaitable[Any]]


class Scheduler:
    """Run a validated plan with bounded parallelism and cancellation."""

    def __init__(
        self,
        *,
        concurrency: int = DEFAULT_CONCURRENCY,
        retries: int = DEFAULT_RETRIES,
        timeout_s: float = DEFAULT_TIMEOUT_S,
        workspace_root: str = "",
    ) -> None:
        self.concurrency = max(1, int(concurrency))
        self.retries = max(0, int(retries))
        self.timeout_s = max(0.0, float(timeout_s))
        self.workspace_root = str(workspace_root or "").strip()

    async def run(
        self,
        steps: Sequence[dict[str, Any] | Step],
        execute: Executor,
        *,
        cancel: asyncio.Event | None = None,
        context: AgentContext | None = None,
    ) -> PlanReport:
        plan = build_plan(steps)
        report = PlanReport()
        results: dict[str, StepResult] = {}
        finished = {s.id: asyncio.Event() for s in plan}
        # Deduplicate identical dependency-free read-only steps within one plan
        # so repeated queries/reads share one execution instead of paying N calls.
        read_cache: dict[tuple[str, str, str, str], asyncio.Future[Any]] = {}
        sem = asyncio.Semaphore(self.concurrency)
        lock = asyncio.Lock()
        if context is None:
            context = getattr(execute, "context", None) or AgentContext()

        def record(result: StepResult) -> None:
            results[result.id] = result
            report.results[result.id] = result
            if result.ok:
                context.results[result.id] = result.value
            finished[result.id].set()

        async def run_step(step: Step) -> None:
            for dep in step.depends_on:
                await finished[dep].wait()
            if cancel is not None and cancel.is_set():
                report.cancelled = True
                record(StepResult(step.id, False, error="cancelled", skipped=True))
                return
            bad = [results[d] for d in step.depends_on if not results[d].ok]
            if bad:
                reason = bad[0].error or "dependency failed"
                record(StepResult(step.id, False, error=f"dependency failed: {reason}", skipped=True))
                return
            # Inject dependency outputs into the context for this step only;
            # a failed/denied dependency skipped the step above, so only
            # completed results reach a worker.
            context.step_inputs[step.id] = {
                dep: results[dep].value for dep in step.depends_on if results[dep].ok
            }
            attempts = 0
            try:
                async with asyncio.timeout(self.timeout_s):
                    async with sem:
                        if step.role in EXCLUSIVE_ROLES:
                            await lock.acquire()
                        try:
                            # Tool workers can have side effects (mail, MCP, shell, files): never replay them.
                            limit = self.retries + 1 if step.retryable and step.worker not in TOOL_WORKERS else 1
                            cache_key = (
                                (step.action, step.line, step.instruction, step.worker)
                                if (
                                    step.action in {"query", "read", "inspect"}
                                    and not step.depends_on
                                    and step.worker not in {"shell", "files", "mcp"}
                                )
                                else None
                            )
                            if cache_key is not None and cache_key in read_cache:
                                value = await read_cache[cache_key]
                                record(StepResult(step.id, True, value=value, attempts=1))
                                return
                            fut: asyncio.Future[Any] | None = None
                            if cache_key is not None:
                                fut = asyncio.get_running_loop().create_future()
                                read_cache[cache_key] = fut
                            for attempt in range(limit):
                                attempts += 1
                                if cancel is not None and cancel.is_set():
                                    raise asyncio.CancelledError()
                                try:
                                    if self.workspace_root and step.action in {
                                        "write", "write_file", "create_file", "save_file",
                                        "delete", "delete_file", "remove_file", "move", "move_file",
                                    } and step.target:
                                        from ..action_guard import WorkspaceConfinement

                                        decision = WorkspaceConfinement.check(step.target, self.workspace_root)
                                        if decision.action == "refuse":
                                            raise PermissionError(decision.reason)
                                    value = await execute(step, context)
                                    # Deterministic post-step verification for file-writing steps.
                                    if step.action in {"write", "write_file", "create_file", "save_file"}:
                                        has_err = (
                                            isinstance(value, dict) and bool(value.get("tool_error") or value.get("error"))
                                        ) or (
                                            isinstance(value, str) and "tool_error" in value.lower()
                                        )
                                        if has_err:
                                            raise RuntimeError("post-step verification failed: tool_error reported")
                                        if step.target:
                                            from pathlib import Path

                                            target_p = Path(step.target).expanduser()
                                            if not target_p.is_absolute() and self.workspace_root:
                                                target_p = Path(self.workspace_root).expanduser() / target_p
                                            if not target_p.exists():
                                                raise RuntimeError(
                                                    f"post-step verification failed: '{step.target}' does not exist"
                                                )
                                    if fut is not None and not fut.done():
                                        fut.set_result(value)
                                    record(StepResult(step.id, True, value=value, attempts=attempts))
                                    return
                                except asyncio.CancelledError:
                                    if fut is not None and not fut.done():
                                        fut.cancel()
                                    raise
                                except Exception as exc:  # bounded, opt-in retry
                                    if attempt + 1 >= limit:
                                        if fut is not None and not fut.done():
                                            fut.set_exception(exc)
                                        record(StepResult(step.id, False, error=str(exc), attempts=attempts))
                                        return
                        finally:
                            if step.role in EXCLUSIVE_ROLES:
                                lock.release()
            except TimeoutError:
                record(StepResult(step.id, False, error="timeout", attempts=attempts))
            except asyncio.CancelledError:
                report.cancelled = True
                if step.id not in results:
                    record(StepResult(step.id, False, error="cancelled", skipped=True))

        tasks = [asyncio.create_task(run_step(s)) for s in plan]
        watcher: asyncio.Task | None = None
        if cancel is not None:
            async def watch() -> None:
                await cancel.wait()
                report.cancelled = True
                for task in tasks:
                    if not task.done():
                        task.cancel()

            watcher = asyncio.create_task(watch())
        try:
            await asyncio.gather(*tasks, return_exceptions=True)
        finally:
            if watcher is not None:
                watcher.cancel()
                await asyncio.gather(watcher, return_exceptions=True)
        for step in plan:
            if step.id not in results:
                record(StepResult(step.id, False, error="cancelled", skipped=True))
        return report
