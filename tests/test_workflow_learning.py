"""Workflow learning and named-input templates (OpenSky 0.9.8+ port).

Covers:
  workflow_learning.py   learn/review/cancel commands and WorkflowLesson
  workflows.py           JSON-list save, named inputs, control-by-name steps
  brain/loop.py          control-by-name steps resolved against the table
  server/session.py      learn -> do steps -> review -> save flow
"""

from __future__ import annotations

import asyncio
import json
from types import SimpleNamespace

import pytest

from voxclick.workflow_learning import WorkflowLesson, learning_command
from voxclick.workflows import (
    WorkflowError,
    WorkflowStore,
    expand_body,
    named_step,
    parse_command,
    validate_step,
)


# ------------------------------------------------------------ learning grammar
@pytest.mark.parametrize(
    "text, expected",
    [
        ("learn workflow find-text", {"action": "learn", "name": "find-text"}),
        ("Learn workflow find text", {"action": "learn", "name": "find-text"}),
        ("voxclick, learn workflow find-text.", {"action": "learn", "name": "find-text"}),
        ("review workflow", {"action": "review"}),
        ("cancel workflow", {"action": "cancel"}),
        ("learn workflow", {"action": "invalid"}),
        ("learn workflow 123", {"action": "invalid"}),
        ("review workflows", {"action": "invalid"}),
        ("cancel workflows", {"action": "invalid"}),
    ],
)
def test_learning_command(text, expected):
    assert learning_command(text) == expected


def test_learning_command_leaves_normal_requests_alone():
    assert learning_command("open the workflow app") is None
    assert learning_command("learn how to swim") is None
    assert learning_command("") is None
    # A workflow name longer than the name limit is reserved but invalid.
    assert learning_command("learn workflow " + "a" * 60) == {"action": "invalid"}


# ---------------------------------------------------------------- lesson rules
def test_lesson_templates_inputs_as_named_placeholders():
    lesson = WorkflowLesson("find-text")
    lesson.add(
        [
            "press cmd+f",
            'type "ferry tickets"',
            "click Search",
            'type "train times" into Search',
            'open "Chrome"',
            "wait 500",
            'type "again"',
        ]
    )
    assert not lesson.failed
    assert lesson.lines == [
        "press cmd+f",
        "type {{text}}",
        "click {{control}}",
        "type {{text2}} into {{control2}}",
        'open "Chrome"',
        "wait 500",
        "type {{text3}}",
    ]
    draft = lesson.draft()
    assert draft is not None and draft.startswith("save workflow find-text [")
    # The draft is a valid save command for the normal workflow store.
    assert parse_command(draft) == ("save", "find-text", draft.split("find-text ", 1)[1])


def test_lesson_discards_the_whole_draft_on_an_unsupported_step():
    for bad in [
        "click 120 400",  # coordinates are never remembered
        "scroll 10 10 0 360",
        "press cmd+q",  # not a navigation key
        "double 10 10",
        "move 5 5",
        "say hello",
    ]:
        lesson = WorkflowLesson("x")
        lesson.add(['type "hello"'])
        lesson.add([bad])
        assert lesson.failed and lesson.lines == [], bad
        assert lesson.draft() is None


def test_lesson_ignores_a_wait_only_draft_and_caps_at_eight_steps():
    only_wait = WorkflowLesson("x")
    only_wait.add(["wait 500"])
    assert only_wait.draft() is None

    lesson = WorkflowLesson("x")
    lesson.add(['type "a"'] * 8)
    assert not lesson.failed and len(lesson.lines) == 8
    lesson.add(['type "b"'])
    assert lesson.failed and lesson.draft() is None


# ------------------------------------------------------ named-input workflows
def test_json_list_save_and_named_inputs_round_trip(tmp_path):
    store = WorkflowStore(tmp_path)
    body = '["press cmd+f", "type \\"{{text}}\\"", "press return"]'
    assert parse_command(f"save workflow find-text {body}") == ("save", "find-text", body)
    assert store.save("find-text", body) == "find-text"
    assert store.get("find-text") == 'press cmd+f; type "{{text}}"; press return'
    assert store.expand("find-text", "ferry tickets") == ["press cmd+f", 'type "ferry tickets"', "press return"]


def test_multiple_inputs_need_a_json_object(tmp_path):
    store = WorkflowStore(tmp_path)
    store.save("go", 'type "{{text}}" into {{control}}; press return')
    with pytest.raises(WorkflowError) as exc:
        store.expand("go", "only one")
    assert "text, control" in str(exc.value)
    with pytest.raises(WorkflowError):
        store.expand("go", '{"text": "hi"}')
    with pytest.raises(WorkflowError):
        store.expand("go", '{"text": "hi", "control": "Search", "extra": "x"}')
    with pytest.raises(WorkflowError):
        store.expand("go", '{"text": "hi", "control": "12 34"}')  # not a control name
    assert store.expand("go", '{"text": "hi", "control": "Search"}') == [
        'type "hi" into Search',
        "press return",
    ]


def test_typed_values_are_quoted_and_cannot_inject_commands(tmp_path):
    store = WorkflowStore(tmp_path)
    store.save("t", 'type "{{text}}"')
    assert store.expand("t", 'say "hi"') == ['type "say \\"hi\\""']
    with pytest.raises(WorkflowError):
        store.expand("t", "line one\nline two")


def test_named_steps_validate_and_reject_stray_placeholders():
    for step in [
        "click Search",
        'click "Search"',
        "click {{control}}",
        'type "{{text}}"',
        "type {{text}}",
        'type "ferry tickets" into Search',
        'type "{{text}}" into {{control}}',
    ]:
        validate_step(step)
    assert named_step("click Search") == {"kind": "click", "name": "Search"}
    assert named_step("click 10 20") is None
    assert named_step("click #3") is None
    # A plain typed sentence that happens to contain "into" stays a plain type.
    assert named_step('type "go into settings"') is None
    assert named_step("type go into settings") == {"kind": "type", "text": "go", "name": "settings"}
    with pytest.raises(WorkflowError, match="separate input"):
        validate_step('type "Hello {{name}}"')
    with pytest.raises(WorkflowError, match="separate input"):
        validate_step("click Search {{control}}")


def test_bare_text_into_a_named_control_expands_and_resolves(tmp_path, monkeypatch):
    store = WorkflowStore(tmp_path)
    store.save("find", "type ferry tickets into {{control}}")
    assert store.expand("find", "Search") == ["type ferry tickets into Search"]

    table = _table([_el(1, "AXTextField", title="Search")])
    brain, executor = _brain_with_table(monkeypatch, table)
    result = asyncio.run(brain.run_lines(["type ferry tickets into Search"]))
    assert result.status == "done" and result.commands == 1
    assert [(c.verb, c.args["el"], c.args.get("text")) for c in executor.seen] == [
        ("el_type", 1, "ferry tickets")
    ]


def test_legacy_arg_placeholder_still_works():
    assert expand_body('type "{{arg}}"', "coffee") == ['type "coffee"']
    assert expand_body("press #2") == ["press #2"]


# ------------------------------------------------- named steps in the runner
def _table(els, size=(1280, 831), table="t1"):
    from voxclick.elements import parse_table

    return parse_table(dict(table=table, frame_seq=1, frame=list(size), elements=els))


def _el(n, role, **kw):
    e = dict(n=n, role=role, x=10, y=10, w=80, h=20)
    e.update(kw)
    return e


class _ElementExecutor:
    """Executor stand-in that records element commands (the real Executor
    refuses them: only a client that sent the table may act on its ids)."""

    def __init__(self, inner):
        self.inner = inner
        self.seen = []

    def __getattr__(self, name):
        return getattr(self.inner, name)

    async def execute(self, cmd, frame):
        from voxclick.act.executor import ExecResult

        if cmd.verb in {"el_press", "el_type", "el_focus"}:
            self.seen.append(cmd)
            res = ExecResult(cmd)
            res.posted_t = self.inner.clock.now()
            return res
        return await self.inner.execute(cmd, frame)


def _brain_with_table(monkeypatch, table):
    from brain_host import as_brain_host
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

    as_brain_host(monkeypatch, "macos")
    clock = SessionClock()
    ring = FrameRing()
    ring.push(Frame(b"\xff\xd8jpeg", 1280, 831, clock.now(), display=DisplayGeometry(1, 0, 0, 1512, 982, 2.0)))
    backend = DryRunBackend()
    ks = KillSwitch()
    executor = _ElementExecutor(Executor(backend, clock, ks))
    brain = Brain(
        provider=FakeProvider(script='done "ok"\n'),
        decider=FakeDecider({"risk": 0, "step_done": 0.9}),
        ring=ring,
        executor=executor,
        gate=SafetyGate(FakeDecider({"risk": 0}), platform="macos"),
        clock=clock,
        killswitch=ks,
        config=BrainConfig(max_turns=3),
        printer=lambda msg: None,
    )
    brain.elements = SimpleNamespace(for_frame=lambda width, height: table, latest=table)
    return brain, executor


def test_run_lines_clicks_a_named_control(monkeypatch):
    table = _table([_el(1, "AXButton", title="Search"), _el(2, "AXButton", title="Cancel")])
    brain, executor = _brain_with_table(monkeypatch, table)
    result = asyncio.run(brain.run_lines(["click Search"]))
    assert result.status == "done" and result.commands == 1
    assert [(c.verb, c.args["el"]) for c in executor.seen] == [("el_press", 1)]


def test_run_lines_types_into_a_named_control(monkeypatch):
    table = _table([_el(1, "AXTextField", title="Search"), _el(2, "AXButton", title="Cancel")])
    brain, executor = _brain_with_table(monkeypatch, table)
    result = asyncio.run(brain.run_lines(['type "ferry tickets" into Search']))
    assert result.status == "done" and result.commands == 1
    assert [(c.verb, c.args["el"], c.args.get("text")) for c in executor.seen] == [
        ("el_type", 1, "ferry tickets")
    ]


def test_run_lines_fails_closed_when_the_named_control_is_missing_or_ambiguous(monkeypatch):
    table = _table([_el(1, "AXButton", title="Send"), _el(2, "AXButton", title="Send")])
    brain, executor = _brain_with_table(monkeypatch, table)
    result = asyncio.run(brain.run_lines(["click Send"]))
    assert result.status == "error" and result.commands == 0
    assert "match" in (result.error or "")
    assert executor.seen == []

    brain, executor = _brain_with_table(monkeypatch, _table([_el(1, "AXButton", title="Send")]))
    result = asyncio.run(brain.run_lines(["click Save"]))
    assert result.status == "error" and result.commands == 0
    assert "no control named" in (result.error or "")
    assert executor.seen == []


# --------------------------------------------------------- session flow
class _FakeWS:
    def __init__(self):
        self.events = []

    async def send(self, raw):
        msg = json.loads(raw)
        self.events.append((msg["type"], msg.get("data", {})))


def _session(tmp_path):
    from voxclick.config import load_config
    from voxclick.server.session import Session

    cfg = load_config(overrides={"data_dir": str(tmp_path)})
    ws = _FakeWS()
    return Session(cfg, ws), ws


def _said(ws):
    return " ".join(p.get("text", "") for k, p in ws.events if k == "say")


def test_session_learn_review_save_flow(tmp_path):
    async def run():
        s, ws = _session(tmp_path)
        await s.create({"modes": ["dry-run"], "mode": "dry-run", "displays": [{"id": 0}]})

        await s.start("learn workflow find-text", user=True)
        assert "Learning workflow" in _said(ws)

        # A malformed learning command is answered locally, never planned.
        ws.events.clear()
        await s.start("learn workflow", user=True)
        assert "Use: learn workflow" in _said(ws)

        # Steps performed while learning: a local type step, observed through
        # the same hook the run routes call.
        ws.events.clear()
        brain = SimpleNamespace(
            timings=[
                SimpleNamespace(extra={}, command='type "ferry tickets"'),
                SimpleNamespace(extra={}, command="press return"),
            ]
        )
        s._lesson_observe(brain, ok=True)
        await s.start("review workflow", user=True)
        said = _said(ws)
        assert "Draft (2 step(s))" in said
        draft = said.split("Draft (2 step(s)): ", 1)[1]
        assert draft == 'save workflow find-text ["type {{text}}", "press return"]'

        # Saving the draft through the normal path stores it and ends the lesson.
        await s.start(draft, user=True)
        assert s.lesson is None
        assert WorkflowStore(tmp_path).expand("find-text", "train times") == [
            'type "train times"',
            "press return",
        ]

    asyncio.run(run())


def test_session_lesson_records_element_steps_by_control_name(tmp_path):
    async def run():
        s, ws = _session(tmp_path)
        await s.create({"modes": ["dry-run"], "mode": "dry-run", "displays": [{"id": 0}]})
        await s.start("learn workflow click-search", user=True)
        brain = SimpleNamespace(
            timings=[
                SimpleNamespace(extra={"element_name": "Search"}, command="press #4"),
                SimpleNamespace(extra={"element_name": "Search"}, command='type #7 "ferry tickets"'),
            ]
        )
        s._lesson_observe(brain, ok=True)
        ws.events.clear()
        await s.start("review workflow", user=True)
        assert 'click {{control}}' in _said(ws)
        assert 'type {{text}} into {{control2}}' in _said(ws)

    asyncio.run(run())


def test_session_lesson_ignores_replies_and_notes(tmp_path):
    async def run():
        s, ws = _session(tmp_path)
        await s.create({"modes": ["dry-run"], "mode": "dry-run", "displays": [{"id": 0}]})
        await s.start("learn workflow quiet", user=True)
        brain = SimpleNamespace(
            timings=[
                SimpleNamespace(extra={}, command="say hello"),
                SimpleNamespace(extra={}, command='done "all set"'),
                SimpleNamespace(extra={}, command='type "hi"'),
            ]
        )
        s._lesson_observe(brain, ok=True)
        ws.events.clear()
        await s.start("review workflow", user=True)
        assert _said(ws).endswith('save workflow quiet ["type {{text}}"]')

    asyncio.run(run())


def test_session_lesson_discards_on_a_failed_step_and_on_cancel(tmp_path):
    async def run():
        s, ws = _session(tmp_path)
        await s.create({"modes": ["dry-run"], "mode": "dry-run", "displays": [{"id": 0}]})
        await s.start("learn workflow broken", user=True)
        brain = SimpleNamespace(timings=[SimpleNamespace(extra={}, command='type "x"')])
        s._lesson_observe(brain, ok=True)
        s._lesson_observe(brain, ok=False)  # a step failed or was not verified
        ws.events.clear()
        await s.start("review workflow", user=True)
        assert "discarded" in _said(ws)

        ws.events.clear()
        await s.start("learn workflow again", user=True)
        await s.start("cancel workflow", user=True)
        assert "cancelled" in _said(ws) and s.lesson is None

        ws.events.clear()
        await s.start("review workflow", user=True)
        assert "No workflow is being learned" in _said(ws)

    asyncio.run(run())
