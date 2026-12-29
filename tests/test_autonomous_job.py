from __future__ import annotations

import asyncio
from dataclasses import dataclass

from voxclick.autonomous_job import run_autonomous_job
from voxclick.config import Config
from voxclick.tools import ToolBelt, ToolSettings


@dataclass
class _FakeReply:
    text: str


class _ScriptedJobProvider:
    def __init__(self) -> None:
        self.turn = 0

    async def complete(self, _system: str, prompt: str) -> _FakeReply:
        self.turn += 1
        if self.turn == 1:
            assert "Vansh_Resume.txt" in prompt
            return _FakeReply(
                'tool write_file {"path": "output/jobs.csv", "content": "Company,Role\\nAcme,AI Intern\\n"}'
            )
        assert "jobs.csv" in prompt
        return _FakeReply(
            "<ANSWER>\nCreated jobs.csv with 1 matching role from your attached resume.\n</ANSWER>\n"
            '<ARTIFACTS>\n["output/jobs.csv"]\n</ARTIFACTS>\n'
            '<NEXT_ACTIONS>\n["Open output/jobs.csv"]\n</NEXT_ACTIONS>'
        )


def test_autonomous_job_creates_deliverable_from_attachment(tmp_path):
    resume = tmp_path / "Vansh_Resume.txt"
    resume.write_text("Skills: Python, FastAPI, Multi-Agent Systems", encoding="utf-8")

    cfg = Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))
    belt = ToolBelt(ToolSettings())
    res = asyncio.run(
        run_autonomous_job(
            "Find matching jobs and make a CSV",
            cfg=cfg,
            attachments=[str(resume)],
            provider=_ScriptedJobProvider(),
            belt=belt,
        )
    )

    assert "Created jobs.csv" in res["answer"]
    assert res["status"] == "completed"
    assert len(res["artifacts"]) == 1
    assert res["artifacts"][0].endswith("jobs.csv")
    assert res["next_actions"] == ["Open output/jobs.csv"]
    assert (tmp_path / "data" / "jobs" / "WORK.md").is_file()


class _ParallelAndWaitProvider:
    def __init__(self) -> None:
        self.turn = 0

    async def complete(self, _system: str, prompt: str) -> _FakeReply:
        self.turn += 1
        if self.turn == 1:
            return _FakeReply(
                'tool write_file {"path": "tmp/a.txt", "content": "one"}\n'
                'tool write_file {"path": "output/b.txt", "content": "two"}'
            )
        assert "[write_file result]" in prompt
        return _FakeReply(
            "<ANSWER>\nNeed your login to continue.\n</ANSWER>\n"
            '<WAIT_FOR>{"reason": "sign_in", "url": "https://example.com/login"}</WAIT_FOR>'
        )


def test_autonomous_job_parallel_tools_and_wait_for(tmp_path):
    cfg = Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))
    res = asyncio.run(
        run_autonomous_job(
            "Parallel tools and wait",
            cfg=cfg,
            provider=_ParallelAndWaitProvider(),
            belt=ToolBelt(ToolSettings()),
        )
    )
    assert res["status"] == "waiting"
    assert res["waiting"]["reason"] == "sign_in"
    assert any(a.endswith("b.txt") for a in res["artifacts"])
