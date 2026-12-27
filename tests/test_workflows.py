"""Saved workflows: named, parameterized sequences of command lines shared
across the brain server, the CLI and the apps (src/voxclick/workflows.py)."""

import asyncio
import json

import pytest

from voxclick.act.executor import Executor
from voxclick.act.quartz import DryRunBackend
from voxclick.brain import Brain, BrainConfig
from voxclick.capture.ring import FrameRing
from voxclick.clock import SessionClock
from voxclick.decide.fake import FakeDecider
from voxclick.providers.fake import FakeProvider
from voxclick.safety.gate import SafetyGate
from voxclick.safety.killswitch import KillSwitch
from voxclick.types import DisplayGeometry, Frame
from voxclick.workflows import (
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


def test_workflow_control_steps_validate_and_parse():
    from voxclick.workflows import workflow_control, validate_step

    # accepted as valid workflow steps (harness-layer controls)
    for step in [
        "wait 500",
        "wait 2s",
        "wait for Save",
        "expect checked Send",
        "expect unchecked Send",
        "expect selected Home tab",
        "expect unselected Home tab",
        "expect expanded File menu",
        "expect collapsed File menu",
        "expect named Selected photos",
    ]:
        validate_step(step)

    assert workflow_control("wait 500") == {"kind": "wait", "ms": 500}
    assert workflow_control("wait 2s") == {"kind": "wait", "ms": 2000}
    assert workflow_control("wait for Save") == {"kind": "wait_for", "name": "Save"}
    assert workflow_control("expect checked Send") == {"kind": "expect", "state": "checked", "name": "Send"}
    assert workflow_control("expect named Selected photos") == {"kind": "expect_named", "name": "Selected photos"}
    assert workflow_control("click 1 2") is None


def test_workflow_wait_for_takes_a_state_prefix():
    from voxclick.workflows import validate_step, workflow_control

    # Parses the state word on `wait for` exactly as on `expect`.
    assert workflow_control("wait for selected Page 1") == {
        "kind": "wait_for",
        "state": "selected",
        "name": "Page 1",
    }
    assert workflow_control("wait for unchecked Send") == {
        "kind": "wait_for",
        "state": "unchecked",
        "name": "Send",
    }
    # A control whose name merely starts with a state word is still a name.
    assert workflow_control("wait for checked") == {"kind": "wait_for", "name": "checked"}
    assert workflow_control('wait for "selected Page 1"') == {
        "kind": "wait_for",
        "state": "selected",
        "name": "Page 1",
    }
    validate_step("wait for selected Page 1")
    validate_step("wait for expanded File menu")


def test_cli_workflow_subcommands(tmp_path, monkeypatch, capsys):
    from voxclick.cli import main

    monkeypatch.setenv("VOXCLICK_DATA_DIR", str(tmp_path))
    monkeypatch.delenv("VOXCLICK_APPROVAL_MODE", raising=False)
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


def _table(els, size=(1280, 831), table="t1"):
    from voxclick.elements import parse_table

    return parse_table(dict(table=table, frame_seq=1, frame=list(size), elements=els))


def _el(n, role, **kw):
    e = dict(n=n, role=role, x=10, y=10, w=80, h=20)
    e.update(kw)
    return e


def test_find_named_element_requires_a_single_match():
    from voxclick.brain.loop import _find_named_element

    one = _table([_el(1, "AXButton", title="Send"), _el(2, "AXButton", title="Cancel")])
    el, why = _find_named_element(one, "send")
    assert el is not None and why == ""
    # Two equally good matches: no target at all, with a reason (fail closed).
    two = _table([
        _el(1, "AXButton", title="Send"),
        _el(2, "AXButton", title="Send"),
    ])
    el, why = _find_named_element(two, "Send")
    assert el is None and "2 controls match" in why
    el, why = _find_named_element(one, "Delete")
    assert el is None and "no control named" in why
    el, why = _find_named_element(None, "Send")
    assert el is None and "no element table" in why


def _brain_with_elements(monkeypatch, elements):
    from brain_host import as_brain_host

    as_brain_host(monkeypatch, "macos")
    brain, backend, decider = _brain()
    brain.elements = elements
    return brain, backend


class _FlipStore:
    """An element store whose table changes after `before_flip` lookups."""

    def __init__(self, first, second, before_flip=1):
        self.first, self.second = first, second
        self.left = before_flip

    def for_frame(self, width, height):
        t = self.first if self.left > 0 else self.second
        self.left -= 1
        return t


def test_expect_is_rechecked_before_the_next_input(monkeypatch):
    from voxclick.elements import ElementStore

    checked = _table([_el(1, "AXCheckBox", title="Send", checked=True)])
    unchecked = _table([_el(1, "AXCheckBox", title="Send", checked=False)], table="t2")
    store = _FlipStore(checked, unchecked)
    brain, backend = _brain_with_elements(monkeypatch, store)
    result = asyncio.run(brain.run_lines(["expect checked Send", "click 10 10"]))
    assert result.status == "error" and result.commands == 1
    assert "before input" in result.error
    assert [e.kind for e in backend.posted].count("mouse_down") == 0


def test_expect_then_input_passes_when_the_state_holds(monkeypatch):
    checked = _table([_el(1, "AXCheckBox", title="Send", checked=True)])
    store = _FlipStore(checked, checked, before_flip=99)
    brain, backend = _brain_with_elements(monkeypatch, store)
    result = asyncio.run(brain.run_lines(["expect checked Send", "click 10 10"]))
    assert result.status == "done" and result.commands == 2
    assert [e.kind for e in backend.posted].count("mouse_down") == 1


def test_wait_for_named_control_with_state(monkeypatch):
    store = _FlipStore(
        _table([_el(1, "AXTab", title="Page 1", selected=True)]),
        _table([_el(1, "AXTab", title="Page 1", selected=True)]),
        before_flip=99,
    )
    brain, _ = _brain_with_elements(monkeypatch, store)
    result = asyncio.run(brain.run_lines(["wait for selected Page 1"]))
    assert result.status == "done" and result.commands == 1


def test_brain_run_lines_stops_on_a_denied_line(monkeypatch):
    from brain_host import as_brain_host

    as_brain_host(monkeypatch, "macos")
    brain, backend, _ = _brain()
    result = asyncio.run(brain.run_lines(['type "rm -rf /"', "click 10 10"]))
    assert result.status in ("error", "stopped") and result.commands == 1
    assert not any(e.kind == "unicode" for e in backend.posted)
    assert [e.kind for e in backend.posted].count("mouse_down") == 0


def test_workflow_cache_record_lookup_ttl_and_invalidation(tmp_path):
    from voxclick.workflows import WorkflowCache

    cache = WorkflowCache(tmp_path)
    assert cache.lookup_cached_steps("open mail") is None

    ok = cache.record_verified_steps(
        "  Open   Mail ",
        ["press cmd+space", 'type "Mail"', "press return"],
        app="Mail",
        verified_p=0.95,
    )
    assert ok is True
    assert cache.lookup_cached_steps("open mail") == ["press cmd+space", 'type "Mail"', "press return"]
    assert len(cache.list_entries()) == 1

    # Freshness window: 0s max_age_s should expire immediately or after tiny sleep
    assert cache.lookup_cached_steps("open mail", max_age_s=-1.0) is None
    assert cache.lookup_cached_steps("open mail", max_age_s=60.0) is not None

    with pytest.raises(WorkflowError):
        cache.record_verified_steps("bad task", ["not_a_real_verb foo"])

    assert cache.invalidate("open mail") is True
    assert cache.lookup_cached_steps("open mail") is None
    assert cache.invalidate("open mail") is False

    cache.record_verified_steps("task one", ["press return"])
    cache.record_verified_steps("task two", ["press escape"])
    assert cache.clear() == 2
    assert cache.list_entries() == []
