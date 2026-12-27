"""Subagents: bounded background workers that run a list of tool calls.

The main agent starts a worker with an objective and the tool calls it needs.
The worker runs in the background through the same pipeline, so every step
still passes the approval check. The main agent reads the result later; it
never blocks the live turn.

Jobs are bounded (count and timeout) and can be stopped.
"""

from __future__ import annotations

import asyncio
import time
from contextlib import suppress
from dataclasses import dataclass, field
from typing import Any

from . import ToolUnavailable
from .registry import ToolContext, ToolSpec


@dataclass
class SubagentJob:
    id: str
    objective: str
    status: str = "running"  # running | done | failed | stopped
    results: list[str] = field(default_factory=list)
    error: str = ""
    created_at: float = field(default_factory=time.time)
    done_at: float | None = None
    task: Any = field(default=None, repr=False, compare=False)

    def as_dict(self) -> dict[str, Any]:
        return {
            "job": self.id,
            "objective": self.objective,
            "status": self.status,
            "results": list(self.results),
            "error": self.error,
        }


class SubagentManager:
    def __init__(self, pipeline: Any, *, max_jobs: int = 4, timeout_s: float = 180.0) -> None:
        self.pipeline = pipeline
        self.max_jobs = int(max_jobs)
        self.timeout_s = float(timeout_s)
        self._jobs: dict[str, SubagentJob] = {}
        self._counter = 0

    def _prune(self) -> None:
        done = [j for j in self._jobs.values() if j.status != "running"]
        while len(self._jobs) >= self.max_jobs and done:
            old = done.pop(0)
            self._jobs.pop(old.id, None)

    def spawn(self, objective: str, calls: list[dict[str, Any]]) -> dict[str, Any]:
        goal = " ".join(str(objective or "").split())[:200]
        if not goal:
            raise ToolUnavailable("A subagent needs an objective.")
        if not isinstance(calls, list) or not calls:
            raise ToolUnavailable("A subagent needs a list of tool calls.")
        clean: list[dict[str, Any]] = []
        for call in calls:
            if not isinstance(call, dict) or not call.get("tool"):
                raise ToolUnavailable("Each subagent call needs a tool name.")
            args = call.get("arguments") or {}
            if not isinstance(args, dict):
                raise ToolUnavailable("Subagent call arguments must be a JSON object.")
            clean.append({"tool": str(call["tool"]), "arguments": dict(args)})
        self._prune()
        running = sum(1 for j in self._jobs.values() if j.status == "running")
        if running >= self.max_jobs:
            raise ToolUnavailable(f"Too many subagents are running (limit {self.max_jobs}).")
        self._counter += 1
        job = SubagentJob(id=f"sub-{self._counter}", objective=goal)
        self._jobs[job.id] = job
        job.task = asyncio.create_task(self._run(job, clean))
        return job.as_dict()

    async def _run(self, job: SubagentJob, calls: list[dict[str, Any]]) -> None:
        try:
            async with asyncio.timeout(self.timeout_s):
                for call in calls:
                    res = await self.pipeline.execute(call["tool"], call["arguments"], source=f"subagent:{job.id}")
                    job.results.append(res.output)
            job.status = "done"
        except asyncio.CancelledError:
            job.status = "stopped"
            raise
        except Exception as exc:
            job.status = "failed"
            job.error = str(exc)[:300]
        finally:
            job.done_at = time.time()

    def status(self, job_id: str) -> dict[str, Any]:
        job = self._jobs.get(str(job_id or "").strip())
        if job is None:
            raise ToolUnavailable(f"No subagent {job_id!r}.")
        return job.as_dict()

    async def wait(self, job_id: str, *, timeout: float | None = None) -> dict[str, Any]:
        job = self._jobs.get(str(job_id or "").strip())
        if job is None:
            raise ToolUnavailable(f"No subagent {job_id!r}.")
        if job.task is not None and not job.task.done():
            wait_for = self.timeout_s if timeout is None else max(0.1, min(float(timeout), self.timeout_s))
            with suppress(TimeoutError, asyncio.TimeoutError, asyncio.CancelledError):
                async with asyncio.timeout(wait_for):
                    await asyncio.shield(job.task)
        return job.as_dict()

    def list(self) -> list[dict[str, Any]]:
        return [j.as_dict() for j in self._jobs.values()]

    async def stop(self, job_id: str) -> dict[str, Any]:
        job = self._jobs.get(str(job_id or "").strip())
        if job is None:
            raise ToolUnavailable(f"No subagent {job_id!r}.")
        if job.task is not None and not job.task.done():
            job.task.cancel()
            with suppress(BaseException):
                await job.task
        job.status = "stopped"
        return job.as_dict()

    async def aclose(self) -> None:
        for job in list(self._jobs.values()):
            if job.task is not None and not job.task.done():
                job.task.cancel()
        for job in list(self._jobs.values()):
            if job.task is not None:
                with suppress(BaseException):
                    await job.task


def subagent_specs(manager: SubagentManager) -> list[ToolSpec]:
    async def start(args: dict[str, Any], ctx: ToolContext) -> dict[str, Any]:
        return manager.spawn(str(args.get("objective") or ""), args.get("calls") or [])

    async def result(args: dict[str, Any], ctx: ToolContext) -> dict[str, Any]:
        job_id = str(args.get("job") or "")
        if args.get("wait"):
            return await manager.wait(job_id, timeout=args.get("timeout_s"))
        return manager.status(job_id)

    async def listing(args: dict[str, Any], ctx: ToolContext) -> dict[str, Any]:
        return {"jobs": manager.list()}

    async def stop(args: dict[str, Any], ctx: ToolContext) -> dict[str, Any]:
        return await manager.stop(str(args.get("job") or ""))

    return [
        ToolSpec(
            "subagent_start",
            "Start a background worker that runs a list of tool calls; returns a job id.",
            {
                "type": "object",
                "properties": {
                    "objective": {"type": "string"},
                    "calls": {
                        "type": "array",
                        "items": {
                            "type": "object",
                            "properties": {"tool": {"type": "string"}, "arguments": {"type": "object"}},
                            "required": ["tool"],
                        },
                    },
                },
                "required": ["objective", "calls"],
            },
            start,
            source="plugin:subagents",
        ),
        ToolSpec(
            "subagent_result",
            "Read a subagent's status and results (wait=true waits for it to finish).",
            {
                "type": "object",
                "properties": {"job": {"type": "string"}, "wait": {"type": "boolean"}, "timeout_s": {"type": "number"}},
                "required": ["job"],
            },
            result,
            source="plugin:subagents",
            untrusted=True,
        ),
        ToolSpec(
            "subagent_list",
            "List subagents and their status.",
            {"type": "object", "properties": {}},
            listing,
            source="plugin:subagents",
        ),
        ToolSpec(
            "subagent_stop",
            "Stop a running subagent.",
            {"type": "object", "properties": {"job": {"type": "string"}}, "required": ["job"]},
            stop,
            source="plugin:subagents",
        ),
    ]
