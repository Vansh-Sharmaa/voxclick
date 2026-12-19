"""P1-1: dependency-DAG scheduler with bounded parallelism and role agents."""

from __future__ import annotations

import asyncio

import pytest

from freefall.tasks.scheduler import (
    ROLES,
    AgentContext,
    PlanError,
    RoleAgents,
    Scheduler,
    Step,
    WorkerRegistry,
    build_plan,
)


def run(coro):
    return asyncio.run(coro)


def test_roles_are_the_four_supervisor_roles():
    assert ROLES == ("navigator", "operator", "verifier", "reporter")


def test_build_plan_rejects_bad_plans():
    with pytest.raises(PlanError):
        build_plan([])
    with pytest.raises(PlanError):
        build_plan([{"id": "a", "action": "open"}, {"id": "a", "action": "open"}])
    with pytest.raises(PlanError):
        build_plan([{"id": "a", "action": "open", "depends_on": ["ghost"]}])
    with pytest.raises(PlanError):
        build_plan([
            {"id": "a", "action": "open", "depends_on": ["b"]},
            {"id": "b", "action": "open", "depends_on": ["a"]},
        ])


def test_step_from_dict_accepts_camel_case_dependencies():
    step = Step.from_dict({"id": "a", "action": "open", "dependsOn": ["b"], "role": "bogus"})
    assert step.depends_on == ("b",)
    assert step.role == "operator"


def test_dependency_order_is_respected():
    seen: list[str] = []

    async def execute(step, context):
        seen.append(step.id)
        return step.id

    plan = [
        {"id": "c", "action": "press", "depends_on": ["b"]},
        {"id": "a", "action": "open"},
        {"id": "b", "action": "type", "depends_on": ["a"]},
    ]
    report = run(Scheduler().run(plan, execute))
    assert report.ok
    assert seen.index("a") < seen.index("b") < seen.index("c")


def test_independent_steps_run_concurrently():
    active = 0
    peak = 0

    async def execute(step, context):
        nonlocal active, peak
        active += 1
        peak = max(peak, active)
        await asyncio.sleep(0.02)
        active -= 1
        return step.id

    plan = [{"id": str(i), "action": "open", "role": "navigator"} for i in range(4)]
    report = run(Scheduler(concurrency=4).run(plan, execute))
    assert report.ok
    assert peak == 4


def test_semaphore_bounds_parallelism():
    active = 0
    peak = 0

    async def execute(step, context):
        nonlocal active, peak
        active += 1
        peak = max(peak, active)
        await asyncio.sleep(0.01)
        active -= 1
        return step.id

    plan = [{"id": str(i), "action": "open", "role": "navigator"} for i in range(8)]
    report = run(Scheduler(concurrency=2).run(plan, execute))
    assert report.ok
    assert peak == 2


def test_failure_skips_dependants_instead_of_hanging():
    calls: list[str] = []

    async def execute(step, context):
        calls.append(step.id)
        if step.id == "a":
            raise RuntimeError("boom")
        return step.id

    plan = [
        {"id": "a", "action": "click"},
        {"id": "b", "action": "type", "depends_on": ["a"]},
    ]
    report = run(Scheduler().run(plan, execute))
    assert not report.ok
    assert report.results["a"].error == "boom"
    assert report.results["b"].skipped
    assert calls == ["a"]


def test_bounded_retry_only_for_retryable_steps():
    attempts: dict[str, int] = {}

    async def execute(step, context):
        attempts[step.id] = attempts.get(step.id, 0) + 1
        if attempts[step.id] < 2:
            raise RuntimeError("transient")
        return step.id

    plan = [
        {"id": "safe", "action": "inspect", "retryable": True},
        {"id": "effect", "action": "click", "retryable": False},
    ]
    report = run(Scheduler(retries=2).run(plan, execute))
    assert report.results["safe"].ok
    assert report.results["safe"].attempts == 2
    assert not report.results["effect"].ok
    assert report.results["effect"].attempts == 1


def test_cancellation_propagates_to_queued_steps():
    async def scenario():
        cancel = asyncio.Event()
        started = asyncio.Event()

        async def execute(step, context):
            if step.id == "a":
                started.set()
                await asyncio.sleep(10)
            return step.id

        plan = [
            {"id": "a", "action": "open", "role": "navigator"},
            {"id": "b", "action": "open", "role": "navigator", "depends_on": ["a"]},
        ]
        task = asyncio.create_task(Scheduler().run(plan, execute, cancel=cancel))
        await started.wait()
        cancel.set()
        return await task

    report = run(scenario())
    assert report.cancelled
    assert not report.ok
    assert report.results["b"].skipped


def test_role_agents_route_by_role_with_shared_context():
    handled: list[str] = []

    async def navigate(step, context):
        handled.append(f"nav:{step.id}")
        context.shared[step.id] = "done"
        return "nav"

    async def operate(step, context):
        handled.append(f"op:{step.id}")
        return "op"

    agents = RoleAgents(AgentContext(task="open two apps"))
    agents.register("navigator", navigate)
    agents.register("operator", operate)
    report = run(Scheduler().run(
        [{"id": "a", "action": "open", "role": "navigator"}, {"id": "b", "action": "click", "role": "operator"}],
        agents,
    ))
    assert report.ok
    assert sorted(handled) == ["nav:a", "op:b"]
    assert agents.context.shared == {"a": "done"}


def test_operator_steps_are_serialized():
    active = 0
    peak = 0

    async def execute(step, context):
        nonlocal active, peak
        active += 1
        peak = max(peak, active)
        await asyncio.sleep(0.01)
        active -= 1
        return step.id

    plan = [{"id": str(i), "action": "click", "role": "operator"} for i in range(3)]
    report = run(Scheduler(concurrency=4).run(plan, execute))
    assert report.ok
    assert peak == 1


def test_step_worker_maps_role_and_keeps_instruction():
    step = Step.from_dict(
        {"id": "b", "action": "say", "worker": "reporter", "instruction": "found {a}", "depends_on": ["a"]}
    )
    assert step.worker == "reporter" and step.role == "reporter"
    assert step.instruction == "found {a}"
    assert Step.from_dict({"id": "x", "action": "open", "worker": "desktop"}).role == "operator"
    assert step.as_dict()["worker"] == "reporter"


def test_scheduler_injects_dependency_outputs_and_renders_placeholders():
    seen = {}

    async def execute(step, context):
        seen[step.id] = dict(context.inputs_for(step))
        if step.id == "a":
            return "top repo: freefall"
        return context.render(step.instruction or step.line, step)

    steps = [
        {"id": "a", "action": "inspect", "worker": "browser"},
        {"id": "b", "action": "say", "worker": "reporter", "depends_on": ["a"], "instruction": "say {a}"},
    ]
    report = asyncio.run(Scheduler().run(steps, execute))
    assert report.ok
    assert seen["b"] == {"a": "top repo: freefall"}
    assert report.results["b"].value == "say top repo: freefall"
    assert seen["a"] == {}


def test_worker_registry_routes_and_shares_context():
    calls = []

    async def handler(step, context):
        calls.append(step.worker)
        return context.shared.get("seed")

    ctx = AgentContext(task="demo")
    ctx.shared["seed"] = "ok"
    workers = WorkerRegistry(ctx, default=handler)
    workers.register("reporter", handler)
    report = asyncio.run(
        Scheduler().run(
            [
                {"id": "a", "action": "say", "worker": "reporter"},
                {"id": "b", "action": "open", "worker": "desktop"},
            ],
            workers,
        )
    )
    assert report.ok and sorted(calls) == ["desktop", "reporter"]
    assert all(r.value == "ok" for r in report.results.values())
