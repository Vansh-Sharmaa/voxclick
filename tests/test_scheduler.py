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
