"""Saved workflows: named, parameterized sequences of command lines shared
across the brain server, the CLI and the apps (src/freefall/workflows.py)."""

import asyncio
import json

import pytest

from freefall.act.executor import Executor
from freefall.act.quartz import DryRunBackend
from freefall.brain import Brain, BrainConfig
from freefall.capture.ring import FrameRing
from freefall.clock import SessionClock
from freefall.decide.fake import FakeDecider
from freefall.providers.fake import FakeProvider
from freefall.safety.gate import SafetyGate
from freefall.safety.killswitch import KillSwitch
from freefall.types import DisplayGeometry, Frame
from freefall.workflows import (
    WorkflowError,
    WorkflowStore,
    expand_body,
    parse_command,
    split_steps,
)

DISPLAY = DisplayGeometry(1, 0, 0, 1512, 982, 2.0)


def test_store_round_trip(tmp_path):
    store = WorkflowStore(tmp_path)
    assert store.list() == []
    key = store.save("Search", 'press cmd+l; type "{{arg}}"; press return')
    assert key == "search"
    assert store.list() == [("search", 'press cmd+l; type "{{arg}}"; press return')]
    assert store.get("SEARCH") == 'press cmd+l; type "{{arg}}"; press return'
    assert store.expand("search", "coffee") == ["press cmd+l", 'type "coffee"', "press return"]
    assert store.delete("search") is True
    assert store.delete("search") is False
    assert store.list() == []


def test_store_rejects_bad_names_and_steps(tmp_path):
    store = WorkflowStore(tmp_path)
    with pytest.raises(WorkflowError):
        store.save("", "click 1 1")
    with pytest.raises(WorkflowError):
        store.save("bad:name", "click 1 1")
    with pytest.raises(WorkflowError):
        store.save("empty", "   ")
    with pytest.raises(WorkflowError):
        store.save("bad step", "not a real command")
    with pytest.raises(WorkflowError):
        store.save("too many", "; ".join(["click 1 1"] * 25))


def test_expand_requires_argument_when_placeholder_present(tmp_path):
    store = WorkflowStore(tmp_path)
    store.save("search", 'type "{{arg}}"')
    with pytest.raises(WorkflowError):
        store.expand("search")
    with pytest.raises(WorkflowError):
        store.expand("missing", "x")
    assert store.expand("search", "hi there") == ['type "hi there"']


def test_split_steps_handles_semicolons_and_newlines():
    assert split_steps("click 1 1; move 2 2\n type \"x\"") == ["click 1 1", "move 2 2", 'type "x"']
    assert expand_body("press #2") == ["press #2"]  # element steps need the turn's table


@pytest.mark.parametrize(
    "text, expected",
    [
        ('save workflow search: press cmd+l; type "{{arg}}"; press return', ("save", "search", 'press cmd+l; type "{{arg}}"; press return')),
        ("run workflow search with best coffee", ("run", "search", "best coffee")),
        ("run workflow search", ("run", "search", "")),
        ("delete workflow search", ("delete", "search", "")),
        ("list workflows", ("list", "", "")),
        ("show workflows", ("list", "", "")),
    ],
)
def test_parse_command(text, expected):
    assert parse_command(text) == expected


def test_parse_command_leaves_normal_requests_alone():
    assert parse_command("open the workflow app") is None
    assert parse_command("save workflow") is None
    assert parse_command("run workflow search with a\nb") is None


def test_cli_workflow_subcommands(tmp_path, monkeypatch, capsys):
    from freefall.cli import main

    monkeypatch.setenv("FREEFALL_DATA_DIR", str(tmp_path))
    monkeypatch.delenv("FREEFALL_APPROVAL_MODE", raising=False)
    assert main(["workflow", "save", "search", 'press cmd+l; type "{{arg}}"']) == 0
    assert "saved" in capsys.readouterr().out
    assert main(["workflow", "list", "--json"]) == 0
    data = json.loads(capsys.readouterr().out)
    assert data["workflows"][0]["name"] == "search"
    assert main(["workflow", "run", "search", "--arg", "cats"]) == 0
    assert capsys.readouterr().out.splitlines() == ["press cmd+l", 'type "cats"']
    assert main(["workflow", "delete", "search"]) == 0
    assert capsys.readouterr().out.strip() == 'workflow "search" deleted'
    assert main(["workflow", "delete", "search"]) == 1


def _brain(decider=None):
    clock = SessionClock()
    ring = FrameRing()
    ring.push(Frame(b"\xff\xd8jpeg", 1280, 831, clock.now(), display=DISPLAY))
    backend = DryRunBackend()
    ks = KillSwitch()
    decider = decider or FakeDecider({"risk": 0, "step_done": 0.9})
    brain = Brain(
        provider=FakeProvider(script='done "ok"\n'),
        decider=decider,
        ring=ring,
        executor=Executor(backend, clock, ks),
        gate=SafetyGate(decider, platform="macos"),
        clock=clock,
        killswitch=ks,
        config=BrainConfig(max_turns=3),
        printer=lambda msg: None,
    )
    return brain, backend, decider


def test_brain_run_lines_executes_without_a_model(monkeypatch):
    from brain_host import as_brain_host

    as_brain_host(monkeypatch, "macos")
    brain, backend, decider = _brain()
    result = asyncio.run(brain.run_lines(["click 10 10", "move 20 20"], title="Workflow: demo"))
    assert result.status == "done" and result.commands == 2
    assert [e.kind for e in backend.posted].count("mouse_down") == 1
    assert not decider.calls or all(c["questions"] != [] for c in decider.calls)


def test_brain_run_lines_stops_on_a_denied_line(monkeypatch):
    from brain_host import as_brain_host

    as_brain_host(monkeypatch, "macos")
    brain, backend, _ = _brain()
    result = asyncio.run(brain.run_lines(['type "rm -rf /"', "click 10 10"]))
    assert result.status in ("error", "stopped") and result.commands == 1
    assert not any(e.kind == "unicode" for e in backend.posted)
    assert [e.kind for e in backend.posted].count("mouse_down") == 0
