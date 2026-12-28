from __future__ import annotations

import asyncio

from voxclick.action_guard import WorkspaceConfinement
from voxclick.tasks.scheduler import Scheduler, Step


def test_workspace_confinement_refuses_outside(tmp_path):
    ws = tmp_path / "ws"
    ws.mkdir()
    outside = tmp_path / "secret.txt"
    assert WorkspaceConfinement.check(str(ws / "ok.txt"), str(ws)).action == "run"
    assert WorkspaceConfinement.check(str(outside), str(ws)).action == "refuse"
    # Disabled when workspace_root is empty
    assert WorkspaceConfinement.check(str(outside), "").action == "run"


def test_scheduler_confinement_and_post_step_verification(tmp_path):
    ws = tmp_path / "ws"
    ws.mkdir()
    sched = Scheduler(workspace_root=str(ws))

    # 1. Missing file after write -> fails and skips dependent
    async def exec_missing(step: Step, _ctx):
        return {"ok": True}

    steps = [
        {"id": "w", "action": "write_file", "target": str(ws / "missing.txt")},
        {"id": "after", "action": "say", "depends_on": ["w"]},
    ]
    rep = asyncio.run(sched.run(steps, exec_missing))
    assert rep.results["w"].ok is False
    assert "post-step verification failed" in rep.results["w"].error
    assert rep.results["after"].skipped is True

    # 2. Existing file after write -> succeeds
    async def exec_real(step: Step, _ctx):
        (ws / "real.txt").write_text("hello", encoding="utf-8")
        return {"ok": True}

    rep2 = asyncio.run(sched.run([{"id": "w", "action": "write_file", "target": str(ws / "real.txt")}], exec_real))
    assert rep2.results["w"].ok is True

    # 3. Outside workspace_root -> refused
    rep3 = asyncio.run(
        sched.run([{"id": "w", "action": "write_file", "target": str(tmp_path / "escape.txt")}], exec_real)
    )
    assert rep3.results["w"].ok is False
    assert "outside workspace_root" in rep3.results["w"].error
