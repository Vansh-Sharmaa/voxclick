"""Live step feed: labelled events for the client's activity timeline."""

import asyncio

from voxclick.brain.steps import MAX_STEPS, StepFeed, label_for
from voxclick.commands import parse_line
from voxclick.capture.ring import FrameRing
from voxclick.clock import SessionClock
from voxclick.types import Frame


def cmd(line):
    parsed = parse_line(line)
    assert parsed is not None and hasattr(parsed, "verb"), line
    return parsed


def test_labels_are_short_and_human_readable():
    assert label_for(cmd('open "Gmail"')) == "Open Gmail"
    assert label_for(cmd('say "Done"')) == "Say Done"
    assert label_for(cmd('type "hello there"')) == "Type hello there"
    assert label_for(cmd("press ctrl+l")) == "Press ctrl+l"
    assert label_for(cmd("click 10 20")) == "Click"
    assert label_for(cmd("click 10 20 right")) == "Right-click"
    assert label_for(cmd("scroll 10 20 0 100")) == "Scroll down"
    assert label_for(cmd("wait 1500")) == "Wait 1.5s"
    assert label_for(cmd("copy 1 2 30 40")) == "Copy to clipboard"


def test_long_text_is_truncated():
    label = label_for(cmd('say "' + "word " * 40 + '"'))
    assert len(label) <= 60
    assert label.endswith("…")


def test_feed_records_what_it_saw_and_did():
    feed = StepFeed()
    event = feed.add(cmd('open "Notepad"'), saw="Notepad window")
    assert event.saw == "Notepad window"
    assert event.did == "Open Notepad"
    tool = feed.start_label(
        "Research: latest AI news", "research", "", saw="Chrome",
        did="search latest AI news",
    )
    assert tool.saw == "Chrome"
    assert tool.did == "search latest AI news"
    feed.update(tool, did="reported results")
    assert tool.did == "reported results"
    snap = feed.snapshot()
    assert snap[0]["saw"] == "Notepad window"
    assert snap[1]["saw"] == "Chrome"
    assert snap[1]["did"] == "reported results"


def test_feed_is_bounded_and_numbered():
    feed = StepFeed(max_steps=3)
    for i in range(5):
        event = feed.add(cmd(f"click {i} {i}"), cmd_id=i)
        assert event.index == i + 1
    snap = feed.snapshot()
    assert len(snap) == 3
    assert [s["index"] for s in snap] == [3, 4, 5]
    assert snap[-1]["label"] == "Click"
    assert snap[-1]["cmd_id"] == 4
    owned = feed.add(cmd("click 1 1"), task_id=42)
    assert owned.as_dict()["task_id"] == 42
    feed.clear()
    assert feed.snapshot() == []
    assert feed.add(cmd("click 1 1")).index == 1


class FeedSession:
    """The parts of Session that WireSink.execute uses, plus emit."""

    def __init__(self):
        self.clock = SessionClock()
        self.ring = FrameRing()
        self.frame = Frame(b"\xff\xd8jpeg", 1280, 831, self.clock.now(), display=0)
        self.ring.push(self.frame)
        self.mode, self.local, self.cmd_id = "background", False, "c_1"
        self.current = type("Task", (), {"id": 42})()
        self.cfg = type("Cfg", (), {"risk_threshold": 1.0, "risk_fast_path": False})()
        self.scripted_ok = lambda mode: True
        self.emit_events = []
        self.acted = []
        self.action_times = []
        self.sent_cmd_id = None
        self.last_scroll = None

    def validate_mode(self, mode):
        pass

    async def label(self, value):
        pass

    async def emit(self, kind, **data):
        self.emit_events.append((kind, data))

    async def request(self, key, kind, timeout, **data):
        return {"ok": True, "at": self.clock.now()}


def test_wire_sink_emits_a_labelled_step_after_ack():
    from voxclick.server.dispatch import WireSink

    session = FeedSession()
    sink = WireSink(session)
    command = cmd('open "Notepad"')
    result = asyncio.run(sink.execute(command, session.frame))

    assert result.error is None
    steps = [data for kind, data in session.emit_events if kind == "step"]
    assert len(steps) == 1
    assert steps[0]["label"] == "Open Notepad"
    assert steps[0]["verb"] == "open"
    assert steps[0]["line"] == 'open "Notepad"'
    assert steps[0]["index"] == 1
    assert steps[0]["task_id"] == 42

def test_plan_step_emits_running_then_finished_lifecycle():
    from voxclick.brain.steps import STEP_CONTEXT
    from voxclick.server.dispatch import WireSink

    session = FeedSession()
    sink = WireSink(session)
    command = cmd('open "Gmail"')

    async def run():
        event = await sink.begin_plan_step(
            command, step_id="a", worker="operator", lane="operator",
            parallel=True, run_id="r1", app="Gmail",
        )
        token = STEP_CONTEXT.set({"run_id": "r1", "step_id": "a"})
        try:
            result = await sink.execute(command, session.frame)
        finally:
            STEP_CONTEXT.reset(token)
        await sink.finish_plan_step(
            event, cmd_id=session.cmd_id, status="done", duration_ms=12.5,
        )
        return result

    result = asyncio.run(run())
    assert result.error is None
    steps = [data for kind, data in session.emit_events if kind == "step"]
    assert [s["status"] for s in steps] == ["running", "done"]
    assert steps[0]["index"] == steps[1]["index"]
    assert steps[0]["step_id"] == "a"
    assert steps[0]["worker"] == "operator"
    assert steps[0]["lane"] == "operator"
    assert steps[0]["parallel"] is True
    assert steps[0]["run_id"] == "r1"
    assert steps[0]["task_id"] == 42
    assert steps[0]["app"] == "Gmail"
    assert steps[1]["cmd_id"] == session.cmd_id
    assert steps[1]["duration_ms"] == 12.5

