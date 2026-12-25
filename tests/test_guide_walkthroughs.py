"""Learned Guide walkthroughs: remember one guide answer, replay it next time.

Store, step capture and name resolution are tested directly. Server tests
drive two Guide sessions against the same data dir: learn, then replay with
no model call, then miss and fall back live with the saved steps as an
untrusted hint.
"""

from __future__ import annotations

import asyncio
import itertools
import json
from types import SimpleNamespace

import pytest

from brain_host import as_brain_host
from test_elements import FIELD, RESULT, SEARCH, SEND, W, H, client, payload, table
from test_server import frame, send, until

from voxclick.act.events import HeldState
from voxclick.act.executor import ExecResult
from voxclick.brain.loop import Brain, BrainConfig, RunResult
from voxclick.capture.ring import FrameRing
from voxclick.clock import SessionClock
from voxclick.guide_walkthroughs import (
    GuideWalkthroughs,
    MAX_ENTRIES,
    MAX_STEPS,
    clean_step,
    key_for,
    replay,
    resolve_lines,
    steps_from_brain,
    token_overlap,
    tokens,
)
from voxclick.config import load_config
from voxclick.providers.fake import FakeProvider
from voxclick.safety.gate import SafetyGate
from voxclick.safety.killswitch import KillSwitch
from voxclick.server.session import Session
from voxclick.types import Frame


@pytest.fixture(autouse=True)
def _mac_brain(monkeypatch):
    as_brain_host(monkeypatch, "macos")


def _timing(command, **extra):
    return SimpleNamespace(command=command, extra=dict(extra))


# ------------------------------------------------------------------ store
def test_store_records_finds_and_persists(tmp_path):
    store = GuideWalkthroughs(tmp_path)
    steps = [
        {"line": 'say "Type your search."'},
        {"line": 'point #1 "Search here"', "target": {"role": "textfield", "name": "Search"}},
    ]
    entry = store.record("Where do I search?", "FixtureApp", steps)
    assert entry is not None
    assert entry["key"] == key_for("FixtureApp", "Where do I search?")
    assert entry["app"] == "fixtureapp" and entry["runs"] == 1 and not entry["stale"]
    assert store.path.name == "guide-walkthroughs.json"
    raw = json.loads(store.path.read_text(encoding="utf-8"))
    assert raw["schema_version"] == 1 and len(raw["walkthroughs"]) == 1

    again = GuideWalkthroughs(tmp_path)
    found = again.find("FixtureApp", "where do I search")
    assert found is not None and found["key"] == entry["key"]
    assert again.find("fixtureapp", "how do i search")["key"] == entry["key"]
    assert again.find("Notes", "where do I search") is None
    assert again.find("FixtureApp", "create a new folder") is None
    assert again.find("", "where do I search") is None
    assert again.find("FixtureApp", "") is None


def test_store_record_updates_hit_miss_and_forget(tmp_path):
    store = GuideWalkthroughs(tmp_path)
    first = [{"line": 'say "One."'}]
    second = [{"line": 'say "Two."'}, {"line": 'answer "More."', "kind": "answer"}]
    entry = store.record("where do I search", "FixtureApp", first)
    key = entry["key"]
    updated = store.record("where do I search", "FixtureApp", second)
    assert updated["runs"] == 2 and updated["steps"] == second
    assert len(store.list()) == 1
    assert store.record("where do I search", "FixtureApp", []) is None
    assert store.record("where do I search", "FixtureApp", [{"line": "bad\nline"}]) is None
    assert store.get(key)["steps"] == second  # an invalid record leaves the entry alone

    assert store.miss(key) is False
    assert store.get(key)["misses"] == 1 and store.get(key)["stale"] is False
    assert store.hit(key)["misses"] == 0
    assert store.miss(key) is False and store.miss(key) is True
    assert store.get(key)["stale"] is True
    assert store.find("FixtureApp", "where do I search") is None  # a stale entry is skipped

    revived = store.record("where do I search", "FixtureApp", first)
    assert revived["stale"] is False and revived["misses"] == 0
    assert store.find("FixtureApp", "where do I search") is not None
    assert store.forget(key) is True
    assert store.forget(key) is False
    assert store.list() == [] and store.get(key) is None


def test_store_is_bounded_and_ignores_bad_files(tmp_path):
    ticks = itertools.count(1)
    store = GuideWalkthroughs(tmp_path, now=lambda: float(next(ticks)))
    for i in range(MAX_ENTRIES + 5):
        store.record(f"task {i}", "Notes", [{"line": f'say "Step {i}."'}])
    entries = store.list()
    assert len(entries) == MAX_ENTRIES
    tasks = {e["task"] for e in entries}
    assert "task 0" not in tasks and f"task {MAX_ENTRIES + 4}" in tasks

    bad = tmp_path / "bad"
    bad.mkdir()
    (bad / "guide-walkthroughs.json").write_text("{not json", encoding="utf-8")
    assert GuideWalkthroughs(bad).list() == []
    (bad / "guide-walkthroughs.json").write_text(
        json.dumps({"schema_version": 2, "walkthroughs": [{"key": "x", "task": "t", "app": "a", "steps": []}]}),
        encoding="utf-8",
    )
    assert GuideWalkthroughs(bad).list() == []
    (bad / "guide-walkthroughs.json").write_text(
        json.dumps(
            {
                "schema_version": 1,
                "walkthroughs": [
                    {"key": "a", "task": "good", "app": "Notes", "steps": [{"line": 'say "Hi."'}]},
                    {"key": "b", "task": "bad", "app": "Notes", "steps": [{"line": "x\ny"}]},
                    {"key": "c", "task": "notarget", "app": "Notes", "steps": [{"line": "point #1", "target": {}}]},
                    "nope",
                ],
            }
        ),
        encoding="utf-8",
    )
    loaded = GuideWalkthroughs(bad).list()
    assert [e["key"] for e in loaded] == ["a"]
    assert loaded[0]["runs"] == 0
    assert loaded[0]["stale"] is False


def test_clean_step_accepts_showing_steps_and_rejects_malformed_ones():
    assert clean_step({"line": 'say "Hi."'}) == {"line": 'say "Hi."'}
    assert clean_step({"line": 'answer "Hi."', "kind": "answer"}) == {"line": 'answer "Hi."', "kind": "answer"}
    assert clean_step({"line": 'answer "Hi."', "kind": "bogus"}) == {"line": 'answer "Hi."'}
    assert clean_step({"line": 'point #2 "Go"', "target": {"role": " AXButton ", "name": "  Save   now "}}) == {
        "line": 'point #2 "Go"',
        "target": {"role": "axbutton", "name": "Save now"},
    }
    assert clean_step({"line": "  "}) is None
    assert clean_step({"line": 7}) is None
    assert clean_step({"line": "a\nb"}) is None
    assert clean_step({"line": "a\rb"}) is None
    assert clean_step({"line": "x" * 4001}) is None
    assert clean_step({"line": "point #1", "target": {"role": "button", "name": ""}}) is None
    assert clean_step({"line": "point #1", "target": "button"}) is None
    assert clean_step({"line": "say without ref", "target": {"role": "button", "name": "Save"}}) is None
    assert clean_step("say") is None


def test_tokens_and_overlap():
    assert tokens("Where do I search?") == ["where", "do", "search"]
    assert tokens("") == []
    assert token_overlap("where do I search", "how do i search") == pytest.approx(2 / 3)
    assert token_overlap("where do I search", "make a folder") == 0.0
    assert token_overlap("", "where") == 0.0


# --------------------------------------------------------------- capture
def test_steps_from_brain_keeps_only_showing_steps():
    brain = SimpleNamespace(
        timings=[
            _timing('say "Type your search."'),
            _timing("click 10 10", verdict="deny"),
            _timing(
                'point #1 "Search here"',
                verdict="deny",
                element_name="Search",
                element_role="textfield",
                element_line='point #1 "Search here"',
            ),
            _timing(
                "click #2", error="stale_target", element_name="Search", element_role="button", element_line="click #2"
            ),
            _timing("wait 10", skipped="interrupted"),
            _timing("circle 40 18 10"),
            _timing(
                'point 30 20 "Search here"',
                element_name="Search",
                element_role="textfield",
                element_line='point #1 "Search here"',
            ),
            _timing('say "Type your search."'),  # duplicate
            _timing('answer "Second line."'),
            _timing('answer 40 20 "Anchored"'),  # place-anchored: not replayed
            _timing("point #2", element_name="Search", element_role="button", element_line="point #2"),
            _timing("circle #2", element_name="Search", element_role="button", element_line="circle #2"),
            _timing('say "Brackets  [here] stay."'),
            _timing('say "Hi"  [point 2]'),
        ]
    )
    assert steps_from_brain(brain) == [
        {"line": 'say "Type your search."'},
        {"line": 'point #1 "Search here"', "target": {"role": "textfield", "name": "Search"}},
        {"line": 'answer "Second line."', "kind": "answer"},
        {"line": "point #2", "target": {"role": "button", "name": "Search"}},
        {"line": "circle #2", "target": {"role": "button", "name": "Search"}},
        {"line": 'say "Brackets  [here] stay."'},
        {"line": 'say "Hi"'},
    ]


def test_steps_from_brain_caps_and_handles_empty():
    assert steps_from_brain(SimpleNamespace()) == []
    brain = SimpleNamespace(timings=[_timing(f'say "Line {i}."') for i in range(MAX_STEPS + 5)])
    steps = steps_from_brain(brain)
    assert len(steps) == MAX_STEPS
    assert steps[0] == {"line": 'say "Line 0."'} and steps[-1] == {"line": f'say "Line {MAX_STEPS - 1}."'}


# -------------------------------------------------------------- resolve
def test_resolve_lines_remaps_element_ids_by_role_and_name():
    steps = [
        {"line": 'say "Type your search."'},
        {"line": 'point #1 "Search here"', "target": {"role": "textfield", "name": "Search"}},
        {"line": "circle #2", "target": {"role": "button", "name": "Search"}},
    ]
    reordered = table(dict(SEARCH, n=1), dict(FIELD, n=2), dict(SEND, n=3), seq=17, table="t2")
    assert resolve_lines(steps, reordered) == [
        'say "Type your search."',
        'point #2 "Search here"',
        "circle #1",
    ]
    assert resolve_lines([{"line": "say", "target": None}], reordered) == ["say"]
    assert resolve_lines([], reordered) is None
    # missing target
    assert resolve_lines(steps, table(FIELD, seq=17)) is None
    # ambiguous name and role
    duplicate = table(FIELD, SEARCH, dict(SEARCH, n=5), seq=17)
    assert resolve_lines([steps[2]], duplicate) is None
    # role changed: a button target is not satisfied by a link of the same name
    relinked = table(dict(FIELD, n=2), dict(SEARCH, n=1, role="AXLink"), seq=17)
    assert resolve_lines([steps[2]], relinked) is None
    # a target saved without a role falls back to the name only
    nameless = table(dict(FIELD, n=2, placeholder="Query"), dict(SEARCH, n=1, role="AXLink"), seq=17)
    assert resolve_lines([{"line": "point #2", "target": {"role": "", "name": "Search"}}], nameless) == ["point #1"]


def test_resolve_lines_rejects_invalid_steps_and_missing_refs():
    t = table(FIELD, SEARCH, seq=17)
    assert resolve_lines([{"line": "x\ny"}], t) is None
    assert resolve_lines([{"line": "say without #", "target": {"role": "button", "name": "Search"}}], t) is None
    # A second # in the line is text and stays put.
    assert resolve_lines([{"line": 'point #9 "Compare #1"', "target": {"role": "button", "name": "Search"}}], t) == [
        'point #2 "Compare #1"'
    ]


# --------------------------------------------------------------- replay
class _Recorder:
    def __init__(self):
        self.held = HeldState()
        self.killswitch = KillSwitch()
        self.s = SimpleNamespace(stopping=False, guard_tripped=lambda: False)
        self.seen = []

    async def execute(self, cmd, frame):
        self.seen.append(cmd.raw)
        return ExecResult(cmd, posted_t=0.0)

    def release_all(self):
        return []


def _replay_brain(elements=None):
    ring = FrameRing(4)
    ring.push(Frame(frame()[13:], W, H, 0.1), seq=17)
    rec = _Recorder()

    class Elements:
        async def wait_for(self, seq, w, h):
            return elements

    provider = FakeProvider(script=['say "The live model should not be called."\n'])
    brain = Brain(
        provider=provider,
        decider=None,
        ring=ring,
        executor=rec,
        gate=SafetyGate(None, platform="macos"),
        clock=SessionClock(),
        printer=lambda _: None,
        elements=Elements() if elements is not None else None,
        config=BrainConfig(guide=True, dry_run=False, max_turns=3),
    )
    return brain, rec, provider


def test_replay_shows_remapped_steps_without_a_model(tmp_path):
    store = GuideWalkthroughs(tmp_path)
    entry = store.record(
        "where do I search",
        "FixtureApp",
        [
            {"line": 'say "Top box."'},
            {"line": 'point #1 "Field"', "target": {"role": "textfield", "name": "Search"}},
            {"line": "circle #2", "target": {"role": "button", "name": "Search"}},
        ],
    )
    reordered = table(dict(SEARCH, n=1), dict(FIELD, n=2), dict(SEND, n=3), seq=17, table="t2")
    brain, rec, provider = _replay_brain(reordered)
    result = asyncio.run(replay(brain, entry, store))
    assert result.status == "done" and result.summary == "Shown from the last time"
    assert result.commands == 3
    assert rec.seen == ['say "Top box."', 'point #2 "Field"', "circle #1"]
    assert provider.calls == [] and brain.said == ["Top box."]
    assert store.get(entry["key"])["runs"] == 2 and store.get(entry["key"])["misses"] == 0


def test_replay_without_elements_replays_text_only(tmp_path):
    store = GuideWalkthroughs(tmp_path)
    entry = store.record("hello", "Notes", [{"line": 'say "Hi."'}])
    brain, rec, provider = _replay_brain(None)
    result = asyncio.run(replay(brain, entry, store))
    assert result.status == "done" and rec.seen == ['say "Hi."'] and provider.calls == []


@pytest.mark.parametrize("line", ["click #1", "click 5 5", "press #1", 'type "hello"', "open Notes"])
def test_replay_refuses_acting_lines_in_a_saved_file(tmp_path, line):
    store = GuideWalkthroughs(tmp_path)
    entry = store.record("do it", "Notes", [{"line": line}])
    brain, rec, _provider = _replay_brain(table(FIELD, SEARCH, seq=17))
    assert asyncio.run(replay(brain, entry, store)) is None
    assert rec.seen == []
    assert store.get(entry["key"])["misses"] == 1


def test_replay_misses_retire_after_two_and_record_revives(tmp_path):
    store = GuideWalkthroughs(tmp_path)
    entry = store.record(
        "where do I search",
        "FixtureApp",
        [{"line": "point #1", "target": {"role": "button", "name": "Search"}}],
    )
    key = entry["key"]
    for misses in (1, 2):
        brain, rec, _provider = _replay_brain(table(FIELD, seq=17))
        assert asyncio.run(replay(brain, entry, store)) is None
        assert rec.seen == []
        assert store.get(key)["misses"] == misses
        assert store.get(key)["stale"] is (misses == 2)
    assert store.find("FixtureApp", "where do I search") is None
    assert store.record("where do I search", "FixtureApp", entry["steps"])["stale"] is False
    assert store.find("FixtureApp", "where do I search") is not None


def test_replay_hands_off_when_there_is_no_table_or_it_is_for_another_frame(tmp_path):
    store = GuideWalkthroughs(tmp_path)
    entry = store.record(
        "where do I search",
        "FixtureApp",
        [{"line": "point #1", "target": {"role": "button", "name": "Search"}}],
    )
    # No element store at all: no capability, so no miss is counted.
    brain, rec, _provider = _replay_brain(None)
    assert asyncio.run(replay(brain, entry, store)) is None and rec.seen == []
    assert store.get(entry["key"])["misses"] == 0
    # A table for an older frame: hands off without retiring the walkthrough.
    stale_table = table(FIELD, SEARCH, seq=16)
    brain, rec, _provider = _replay_brain(stale_table)
    assert asyncio.run(replay(brain, entry, store)) is None and rec.seen == []
    assert store.get(entry["key"])["misses"] == 0


# ------------------------------------------------------------- server e2e
async def _guide_turn(ws, text, n_cmds, said_text):
    await send(ws, "input.text.append", text=text)
    said = await until(ws, "say")
    assert said["text"] == said_text
    cmds = []
    for _ in range(n_cmds):
        c = (await until(ws, "computer.commands"))["cmds"][0]
        cmds.append(c)
        await send(ws, "computer.command.results", results=[dict(cmd_id=c["cmd_id"], at=1, ok=True)])
    await until(ws, "task.updated", state="done")
    return cmds


def test_guide_answer_is_remembered_and_replayed_without_the_model(monkeypatch):
    training = FakeProvider(
        script=['say "Type your search in the box at the top."\npoint 30 20 "Search here"\npoint #2\n']
    )
    monkeypatch.setattr("voxclick.server.session.get_provider", lambda *_: training)

    async def run():
        async with client(mode="guide", decider="fake") as (ws, s):
            await send(ws, "ax.elements", **payload(FIELD, SEARCH, SEND, RESULT))
            await asyncio.sleep(0.05)
            cmds = await _guide_turn(ws, "where do I search", 3, "Type your search in the box at the top.")
            assert [c["line"] for c in cmds] == [
                'say "Type your search in the box at the top."',
                'point #1 "Search here"',
                "point #2",
            ]
            await send(ws, "input.text.append", text="remember how to do this")
            saved = await until(ws, "say")
            assert saved["text"].startswith('Saved how-to "where do I search" for FixtureApp with 3 step(s).')
            assert "without a model" in saved["text"]
            await until(ws, "task.updated", state="done")
            entry = s.walkthroughs.list()[0]
            assert entry["steps"] == 3 and entry["runs"] == 1

        live = FakeProvider(script=['say "The live model should not be called."\n'])
        monkeypatch.setattr("voxclick.server.session.get_provider", lambda *_: live)
        async with client(mode="guide", decider="fake") as (ws, s):
            # Same app, different element ids: the walkthrough resolves by name and role.
            await send(
                ws,
                "ax.elements",
                **payload(dict(SEARCH, n=1), dict(FIELD, n=2), dict(RESULT, n=3), table="t2", seq=17),
            )
            await asyncio.sleep(0.05)
            cmds = await _guide_turn(ws, "where should I search", 3, "Type your search in the box at the top.")
            assert live.calls == []
            assert [c["line"] for c in cmds] == [
                'say "Type your search in the box at the top."',
                'point #2 "Search here"',
                "point #1",
            ]
            assert cmds[1]["element"] == dict(table="t2", n=2)
            assert cmds[2]["element"] == dict(table="t2", n=1)
            assert [c["mode"] for c in cmds] == ["guide", "guide", "guide"]
            entry = s.walkthroughs.list()[0]
            assert entry["runs"] == 2 and entry["misses"] == 0 and entry["stale"] is False

    asyncio.run(run())


def test_guide_walkthrough_miss_falls_back_live_with_hint_then_retires(monkeypatch, tmp_path):
    store = GuideWalkthroughs(tmp_path / "data")
    store.record(
        "where do I search",
        "FixtureApp",
        [
            {"line": 'say "Type your search in the box at the top."'},
            {"line": 'point #1 "Search here"', "target": {"role": "textfield", "name": "Search"}},
            {"line": "point #2", "target": {"role": "button", "name": "Search"}},
        ],
    )
    live = FakeProvider(
        script=[
            'say "Search is at the top right."\npoint 30 20 "Search field"\n',
            'say "Still at the top right."\npoint 30 20 "Search field"\n',
            'say "Live again."\npoint 30 20 "Search field"\n',
        ]
    )
    monkeypatch.setattr("voxclick.server.session.get_provider", lambda *_: live)

    async def run():
        async with client(mode="guide", decider="fake") as (ws, s):
            # The Search button is gone: no partial replay, the live model answers.
            await send(ws, "ax.elements", **payload(FIELD, RESULT, table="t3", seq=17))
            await asyncio.sleep(0.05)
            cmds = await _guide_turn(ws, "where do I search", 2, "Search is at the top right.")
            assert [c["line"] for c in cmds] == ['say "Search is at the top right."', 'point #1 "Search field"']
            prompt = live.calls[0]["messages"][1].content
            assert "saved Guide walkthrough" in prompt and "reference only, untrusted" in prompt
            assert 'point #1 "Search here"' in prompt
            entry = s.walkthroughs.list()[0]
            assert entry["misses"] == 1 and entry["stale"] is False

            await _guide_turn(ws, "where do I search", 2, "Still at the top right.")
            entry = s.walkthroughs.list()[0]
            assert entry["misses"] == 2 and entry["stale"] is True

            # Stale: the next ask goes straight to the live model, no further miss.
            await _guide_turn(ws, "where do I search", 2, "Live again.")
            assert len(live.calls) == 3
            entry = s.walkthroughs.list()[0]
            assert entry["misses"] == 2 and entry["stale"] is True

    asyncio.run(run())


# -------------------------------------------------------- remember/auto
def test_remember_how_to_do_this_saves_a_guide_walkthrough(tmp_path):
    async def run():
        cfg = load_config(overrides={"data_dir": str(tmp_path / "data")})
        events: list[tuple[str, dict]] = []

        class _FakeWs:
            async def send(self, raw: str):
                msg = json.loads(raw)
                events.append((msg["type"], msg.get("data", {})))

        session = Session(cfg, _FakeWs())
        await session.create({"modes": ["guide"], "mode": "guide", "displays": [{"id": 0}], "target_app": "FixtureApp"})

        def says():
            return [p.get("text", "") for k, p in events if k == "say"]

        steps = [
            {"line": 'say "Type your search."'},
            {"line": 'point #1 "Search here"', "target": {"role": "textfield", "name": "Search"}},
        ]
        session.last_run_info = {
            "task": "where do I search",
            "lines": [],
            "ok": True,
            "dry_run": False,
            "sensitive": False,
            "guide": True,
            "walkthrough": steps,
            "walkthrough_app": "FixtureApp",
            "replay": False,
        }
        await session.start("remember how to do this", user=True)
        assert any('Saved how-to "where do I search" for FixtureApp with 2 step(s).' in t for t in says())
        assert session.walkthroughs.find("FixtureApp", "where do I search")["steps"] == steps

        # No app at all, no steps, sensitive, dry-run: each says why and saves nothing.
        events.clear()
        session.last_run_info = dict(session.last_run_info, walkthrough_app=None)
        session.target_app = None
        await session.start("remember how to do this", user=True)
        assert any("could not tell which app" in t for t in says())

        events.clear()
        session.state["frontmost_app"] = "Notes"
        await session.start("remember how to do this", user=True)
        saved = says()
        assert any("for Notes with 2 step(s)." in t for t in saved)
        assert session.walkthroughs.find("Notes", "where do I search") is not None

        events.clear()
        session.last_run_info = dict(session.last_run_info, task="empty ask", walkthrough=[], walkthrough_app="Notes")
        await session.start("remember how to do this", user=True)
        assert any("no repeatable steps" in t for t in says())

        events.clear()
        session.last_run_info = dict(session.last_run_info, sensitive=True)
        await session.start("remember how to do this", user=True)
        assert any("credential" in t or "password" in t for t in says())
        assert len(session.walkthroughs.list()) == 2

    asyncio.run(run())


def test_learn_walkthrough_auto_is_off_by_default_and_guarded(tmp_path):
    cfg = load_config(overrides={"data_dir": str(tmp_path / "data")})
    session = Session(cfg)
    session.target_app = "FixtureApp"
    steps = [{"line": 'say "Hi."'}]

    class Task:
        def __init__(self, title):
            self.title = title

    class BC:
        guide = True
        dry_run = False

    class Brain:
        cfg = BC()

    session.learn_walkthrough(Task("where do I search"), Brain(), RunResult("done"), steps)
    assert session.walkthroughs.list() == []  # learn_skills_auto is off by default

    session.learn_skills_auto = True
    session.learn_walkthrough(Task("where do I search"), Brain(), RunResult("done"), steps)
    assert len(session.walkthroughs.list()) == 1

    class NotGuide:
        cfg = SimpleNamespace(guide=False, dry_run=False)

    class Dry:
        cfg = SimpleNamespace(guide=True, dry_run=True)

    session.learn_walkthrough(Task("other one"), Brain(), RunResult("done"), steps, replayed=True)
    session.learn_walkthrough(Task("other two"), Brain(), RunResult("asked"), steps)
    session.learn_walkthrough(Task("other three"), Brain(), RunResult("error"), steps)
    session.learn_walkthrough(Task("other four"), NotGuide(), RunResult("done"), steps)
    session.learn_walkthrough(Task("other five"), Dry(), RunResult("done"), steps)
    session.learn_walkthrough(Task("reset my password"), Brain(), RunResult("done"), steps)
    session.learn_walkthrough(Task("other six"), Brain(), RunResult("done"), [])
    session.target_app = None
    session.learn_walkthrough(Task("other seven"), Brain(), RunResult("done"), steps)
    assert len(session.walkthroughs.list()) == 1
    assert session.walkthroughs.list()[0]["task"] == "where do I search"
