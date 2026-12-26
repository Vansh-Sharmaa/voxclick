"""P1-1 integration: the brain runs typed plans through the scheduler."""

from __future__ import annotations

import asyncio
import json

from voxclick.act.ax import AXElement
from voxclick.act.executor import Executor
from voxclick.act.quartz import DryRunBackend
from voxclick.brain import Brain, BrainConfig
from voxclick.brain.prompt import system_prompt
from voxclick.capture.ring import FrameRing
from voxclick.clock import SessionClock
from voxclick.commands import Command, Rejected, parse_line
from voxclick.decide.fake import FakeDecider
from voxclick.providers.fake import FakeProvider
from voxclick.safety.gate import SafetyGate
from voxclick.safety.killswitch import KillSwitch
from voxclick.types import DisplayGeometry, Frame

DISPLAY = DisplayGeometry(1, 0, 0, 1512, 982, 2.0)


def make(script, **cfg):
    clock = SessionClock()
    ring = FrameRing()
    ring.push(Frame(b"\xff\xd8jpeg", 1280, 831, clock.now(), display=DISPLAY))
    backend = DryRunBackend()
    ks = KillSwitch()
    provider = FakeProvider(script=script, chunk=5)
    decider = FakeDecider({"risk": 0, "step_done": 0.9})
    brain = Brain(
        provider=provider,
        decider=decider,
        ring=ring,
        executor=Executor(backend, clock, ks),
        gate=SafetyGate(decider),
        clock=clock,
        killswitch=ks,
        config=BrainConfig(**{"max_turns": 3, "verify_done": False, **cfg}),
        printer=lambda msg: None,
    )
    brain.ax_chain = lambda x, y: [AXElement("AXWindow", "Editor")]
    return brain, backend


def test_plan_line_parses_a_json_array():
    steps = [{"id": "a", "action": "open", "line": 'open "Brave"', "role": "navigator"}]
    cmd = parse_line("plan " + json.dumps(steps))
    assert isinstance(cmd, Command)
    assert cmd.verb == "plan"
    assert cmd.args["steps"] == steps


def test_plan_line_rejects_bad_json():
    assert isinstance(parse_line("plan not json"), Rejected)


def test_dependent_plan_steps_run_in_order():
    steps = [
        {"id": "first", "action": "press", "line": "press a", "role": "operator"},
        {"id": "second", "action": "press", "line": "press b", "role": "operator", "depends_on": ["first"]},
    ]
    brain, backend = make("plan " + json.dumps(steps) + '\ndone "ok"\n')
    result = asyncio.run(brain.run("press two keys"))
    assert result.status == "done"
    keys = [e.key for e in backend.posted if e.kind == "key_down"]
    assert keys == ["a", "b"]
    assert any("2 step(s)" in c for c in brain.confirmed)


def test_plan_refuses_a_step_without_a_line():
    steps = [{"id": "a", "action": "open"}]
    brain, backend = make("plan " + json.dumps(steps) + '\ndone "ok"\n')
    asyncio.run(brain.run("bad plan"))
    assert not backend.posted
    assert any("no command line" in f for f in brain.feedback)


def test_plan_refuses_a_dependency_cycle():
    steps = [
        {"id": "a", "action": "press", "line": "press a", "depends_on": ["b"]},
        {"id": "b", "action": "press", "line": "press b", "depends_on": ["a"]},
    ]
    brain, backend = make("plan " + json.dumps(steps) + '\ndone "ok"\n')
    asyncio.run(brain.run("cyclic plan"))
    assert not backend.posted
    assert any("cycle" in f for f in brain.feedback)


def test_prompt_hint_is_opt_in():
    assert "Typed plans" not in system_prompt()
    assert "Typed plans" in system_prompt(plans=True)


def test_worker_roles_and_instruction_render_dependency_results():
    steps = [
        {"id": "find", "action": "say", "line": 'say "top trending repo"', "worker": "browser"},
        {
            "id": "tell",
            "action": "say",
            "worker": "reporter",
            "depends_on": ["find"],
            "instruction": "Tell me: {find}",
        },
    ]
    brain, backend = make("plan " + json.dumps(steps) + '\ndone "ok"\n')
    result = asyncio.run(brain.run("find the top repo and tell me"))
    assert result.status == "done"
    assert "top trending repo" in brain.said
    assert "Tell me: top trending repo" in brain.said


def test_reporter_without_instruction_summarizes_only_completed_steps():
    steps = [
        {"id": "ok", "action": "say", "line": 'say "found it"', "worker": "desktop"},
        {"id": "bad", "action": "open", "line": "not a command", "worker": "desktop"},
        {"id": "report", "action": "say", "worker": "reporter", "depends_on": ["ok", "bad"]},
    ]
    brain, backend = make("plan " + json.dumps(steps) + '\ndone "ok"\n')
    asyncio.run(brain.run("run two things"))
    # The reporter depends on failed `bad`, so it is skipped and never invents
    # a result for it.
    assert not any("bad" in s for s in brain.said)


def test_tool_worker_runs_a_named_tool_through_the_pipeline():
    from voxclick.tools.pipeline import ToolPipeline
    from voxclick.tools.registry import ToolRegistry, ToolSpec
    from voxclick.tools.session_log import SessionLog

    async def echo(args, ctx):
        return "echo: " + str(args.get("text"))

    reg = ToolRegistry()
    reg.register(
        ToolSpec(
            "echo",
            "Echo text.",
            {"type": "object", "properties": {"text": {"type": "string"}}},
            echo,
            untrusted=True,
        )
    )
    log = SessionLog()
    pipe = ToolPipeline(reg, log=log)
    steps = [
        {"id": "look", "action": "say", "worker": "tool", "instruction": 'tool echo {"text": "hi"}'},
        {"id": "tell", "action": "say", "worker": "reporter", "depends_on": ["look"]},
    ]
    brain, backend = make(
        "plan " + json.dumps(steps) + '\ndone "ok"\n',
        plans=True,
        named_tools=True,
        tool_pipeline=pipe,
        session_log=log,
    )
    assert "Named tools" in "\n".join(brain.hints)
    result = asyncio.run(brain.run("echo hi"))
    assert result.status == "done"
    assert any("echo: hi" in s for s in brain.said)
    assert [e["kind"] for e in log.entries()] == ["task_start", "tool_call", "run_done"]
    assert log.entries("run_done")[0]["status"] == "done"


def test_prompt_documents_worker_instruction_and_placeholders():
    prompt = system_prompt(plans=True)
    assert "worker" in prompt and "instruction" in prompt and "{id}" in prompt
    assert "completed results" in prompt


def test_named_tools_prompt_hint_is_opt_in():
    assert 'worker "tool"' not in system_prompt()
    plans_only = system_prompt(plans=True)
    assert 'worker "tool"' not in plans_only and "Named tools:" not in plans_only
    # Without plans the tool-worker hint has no grammar to sit in.
    assert "Named tools:" not in system_prompt(named_tools=True)
    opted = system_prompt(plans=True, named_tools=True)
    assert "Named tools:" in opted and 'worker "tool"' in opted
    assert "tool <name> {json args}" in opted
    # The plans prompt is the same byte for byte with the switch off.
    assert system_prompt(plans=True, named_tools=False) == plans_only


def test_named_tools_switch_defaults_off_and_is_cwd_untrusted(monkeypatch):
    from voxclick.config import CWD_CONFIG_UNTRUSTED, Config, load_config

    assert Config().named_tools is False
    assert "named_tools" in CWD_CONFIG_UNTRUSTED
    monkeypatch.setenv("VOXCLICK_NAMED_TOOLS", "1")
    assert load_config().named_tools is True


def test_live_tool_plan_step_runs_shell_and_file_tools_through_approval(tmp_path):
    from voxclick.tools.files import FileTools
    from voxclick.tools.pipeline import build_pipeline
    from voxclick.tools.session_log import SessionLog
    from voxclick.tools.shell import ShellTool

    asked = []

    async def approve(what):
        asked.append(what)
        return True

    log = SessionLog()
    pipe = build_pipeline(
        None,
        shell=ShellTool(tmp_path),
        files=FileTools(tmp_path),
        log=log,
        approve=approve,
        dry_run=False,
        confirmations=True,
        profile="power",
    )
    steps = [
        {"id": "sh", "action": "say", "worker": "tool", "instruction": 'tool shell {"command": "echo live-ok"}'},
        {
            "id": "wr",
            "action": "say",
            "worker": "tool",
            "instruction": 'tool write_file {"path": "live.txt", "content": "hello from tool"}',
            "depends_on": ["sh"],
        },
        {
            "id": "rd",
            "action": "say",
            "worker": "tool",
            "instruction": 'tool read_file {"path": "live.txt"}',
            "depends_on": ["wr"],
        },
        {"id": "tell", "action": "say", "worker": "reporter", "depends_on": ["sh", "wr", "rd"]},
    ]
    brain, backend = make(
        "plan " + json.dumps(steps) + '\ndone "ok"\n',
        plans=True,
        named_tools=True,
        tool_pipeline=pipe,
        session_log=log,
        dry_run=False,
    )
    assert "Named tools you can call" in "\n".join(brain.hints)
    result = asyncio.run(brain.run("check the folder with shell and a file"))
    assert result.status == "done"
    assert (tmp_path / "live.txt").read_text(encoding="utf-8") == "hello from tool"
    assert len(asked) == 2
    assert "shell" in asked[0] and "write_file" in asked[1]
    said = "\n".join(brain.said)
    assert "live-ok" in said and "hello from tool" in said
    calls = log.entries("tool_call")
    assert [(e["tool"], e["ok"]) for e in calls] == [("shell", True), ("write_file", True), ("read_file", True)]
    assert log.entries("run_done")[0]["status"] == "done"
    assert not backend.posted


def test_live_tool_plan_step_refuses_when_user_says_no(tmp_path):
    from voxclick.tools.files import FileTools
    from voxclick.tools.pipeline import build_pipeline
    from voxclick.tools.shell import ShellTool

    asked = []

    async def approve(what):
        asked.append(what)
        return False

    pipe = build_pipeline(
        None,
        shell=ShellTool(tmp_path),
        files=FileTools(tmp_path),
        approve=approve,
        dry_run=False,
        confirmations=True,
        profile="power",
    )
    steps = [
        {
            "id": "wr",
            "action": "say",
            "worker": "tool",
            "instruction": 'tool write_file {"path": "blocked.txt", "content": "no"}',
        },
        {"id": "tell", "action": "say", "worker": "reporter", "depends_on": ["wr"]},
    ]
    brain, _ = make(
        "plan " + json.dumps(steps) + '\ndone "ok"\n',
        plans=True,
        named_tools=True,
        tool_pipeline=pipe,
        dry_run=False,
    )
    asyncio.run(brain.run("write a file"))
    assert not (tmp_path / "blocked.txt").exists()
    assert len(asked) == 1 and "write_file" in asked[0]
    assert any("was not approved" in f for f in brain.feedback)
