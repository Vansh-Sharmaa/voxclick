"""Safety, privacy and protocol contracts for learned Guide walkthroughs.

Pins the invariants around the window-title guard and Guide replay:

- saved walkthroughs replay only Guide verbs, all or nothing;
- acting commands are never captured into saved steps;
- sensitive tasks or steps are never auto-learned or remembered;
- browser walkthroughs are guarded by a redacted, sanitized tab title and
  fall back live on a mismatch or missing title;
- ``frontmost_window_title`` is optional on the wire, redacted and target
  scoped in the brain, and never shown to the planner;
- Guide pointing results report verified/guess metadata in timing extras.
"""

from __future__ import annotations

import asyncio
import json

import pytest

import brain_host
from test_elements import FIELD, RESULT, SEARCH, SEND, client, payload, table
from test_guide import guide_brain
from test_guide_walkthroughs import _guide_turn, _replay_brain
from test_protocol_spec import DEFS, envelope, errors
from test_server import send

from voxclick.brain.loop import RunResult
from voxclick.commands import GUIDE_VERBS
from voxclick.config import Config, load_config
from voxclick.guide_walkthroughs import (
    GuideWalkthroughs,
    clean_title,
    is_browser,
    process_name,
    replay,
    steps_from_brain,
)
from voxclick.providers.fake import FakeProvider
from voxclick.server.session import Session
from voxclick.skills import has_sensitive_actions


@pytest.fixture(autouse=True)
def _mac_brain(monkeypatch):
    brain_host.as_brain_host(monkeypatch, "macos")


# ------------------------------------------------------------------ verbs
def test_replay_accepts_only_guide_verbs_and_refuses_whole_walkthrough(tmp_path):
    store = GuideWalkthroughs(tmp_path)
    # A poisoned file with one valid showing step followed by an acting step:
    # nothing from the walkthrough runs, and the entry counts a miss.
    entry = store.record(
        "do the thing",
        "Notes",
        [{"line": 'say "First."'}, {"line": "press #1"}],
    )
    assert entry is not None
    brain, rec, provider = _replay_brain(table(FIELD, SEARCH, seq=17))
    assert asyncio.run(replay(brain, entry, store)) is None
    assert rec.seen == [] and provider.calls == []
    assert store.get(entry["key"])["misses"] == 1

    # Every acting verb is rejected in a saved file, even if someone hand-edits
    # guide-walkthroughs.json after the fact.
    for line in ("click #1", "click 5 5", "press #1", 'type "hello"', "open Notes", "scroll down"):
        poisoned = store.record(f"ask {line}", "Notes", [{"line": line}])
        b, r, p = _replay_brain(table(FIELD, SEARCH, seq=17))
        assert asyncio.run(replay(b, poisoned, store)) is None, line
        assert r.seen == [] and p.calls == [], line


def test_acting_commands_are_never_captured_into_saved_steps():
    brain, rec = guide_brain(
        'click 10 10\npress return\nsay "Use the search box."\npoint 100 18 "Go"\n',
        elements=table(FIELD, SEARCH),
    )
    result = asyncio.run(brain.run("where do I search"))
    assert result.status == "done"
    assert rec.seen == ['say "Use the search box."', 'point #2 "Go"']
    steps = steps_from_brain(brain)
    assert steps == [
        {"line": 'say "Use the search box."'},
        {"line": 'point #2 "Go"', "target": {"role": "button", "name": "Search"}},
    ]
    for step in steps:
        assert not any(word in step["line"].lower() for word in ("click", "press", "type ", "open ", "scroll"))
    # The showing-only invariant is what the wire sink and replay both enforce.
    assert "click" not in GUIDE_VERBS and "press" not in GUIDE_VERBS


# --------------------------------------------------------------- sensitive
def test_has_sensitive_actions_gates_auto_learn_and_remember(tmp_path):
    assert has_sensitive_actions("reset my password", [])
    assert has_sensitive_actions("where is my key", ['say "Enter the token."'])
    assert has_sensitive_actions("where is the page", ['say "Use the API key field."'])
    assert not has_sensitive_actions("where do I search", ['say "Type your search."'])

    cfg = load_config(overrides={"data_dir": str(tmp_path / "data")})
    session = Session(cfg)

    class Task:
        def __init__(self, title):
            self.title = title

    class BC:
        guide = True
        dry_run = False

    class Brain:
        cfg = BC()

    session.target_app = "FixtureApp"
    session.learn_skills_auto = True
    session.learn_walkthrough(Task("where do I search"), Brain(), RunResult("done"), [{"line": 'say "Use the box."'}])
    assert session.walkthroughs.list()[0]["task"] == "where do I search"

    session.learn_walkthrough(Task("reset my password"), Brain(), RunResult("done"), [{"line": 'say "Open Settings."'}])
    session.learn_walkthrough(
        Task("where is the secret menu"), Brain(), RunResult("done"), [{"line": 'say "Type the password."'}]
    )
    assert [e["task"] for e in session.walkthroughs.list()] == ["where do I search"]

    events: list[tuple[str, dict]] = []

    class _FakeWs:
        async def send(self, raw: str):
            msg = json.loads(raw)
            events.append((msg["type"], msg.get("data", {})))

    remember_cfg = load_config(overrides={"data_dir": str(tmp_path / "remember")})

    async def run():
        s = Session(remember_cfg, _FakeWs())
        s.target_app = "FixtureApp"
        s.last_run_info = {
            "task": "reset my password",
            "lines": [],
            "ok": True,
            "dry_run": False,
            "sensitive": True,
            "guide": True,
            "walkthrough": [{"line": 'say "Open Settings."'}],
            "walkthrough_app": "FixtureApp",
            "replay": False,
        }
        await s._remember_last_run("remember how to do this", user=True)
        says = [d.get("text", "") for k, d in events if k == "say"]
        assert any("password" in text and "will not save" in text for text in says)
        assert s.walkthroughs.list() == []

    asyncio.run(run())


# --------------------------------------------------------- title sanitizing
def test_clean_title_redacts_collapses_and_caps():
    dirty = "  Inbox   -  Gmail   sk-abcdefgh12345678  "
    assert clean_title(dirty) == "Inbox - Gmail [redacted]"
    assert clean_title(" \t\n ") == ""
    assert clean_title(None) == ""
    assert clean_title(7) == ""
    assert len(clean_title("a" * 2000)) == 512


def test_browser_process_detection_and_title_guard(tmp_path):
    assert is_browser("chrome")
    assert is_browser(r"C:\Program Files\Google\Chrome\Application\chrome.exe")
    assert is_browser("Microsoft Edge")
    assert is_browser("firefox.exe")
    assert not is_browser("FixtureApp")
    assert process_name(r"C:\Program Files\Google\Chrome\Application\chrome.exe") == "chrome"

    store = GuideWalkthroughs(tmp_path)
    steps = [{"line": 'say "Type your search in the box at the top."'}]
    entry = store.record(
        "where do I search",
        "Google Chrome",
        steps,
        title="  Inbox (3) - Gmail   sk-abcdefgh12345678  ",
    )
    assert entry is not None
    assert entry["title"] == "Inbox (3) - Gmail [redacted]"
    assert store.list()[0]["title"] == "Inbox (3) - Gmail [redacted]"

    # Exact ask plus a compatible tab title matches; the redacted suffix is
    # harmless because the stored and live title tokens still overlap.
    found = store.find("Google Chrome", "where do I search", title="Inbox - Gmail - Google Chrome")
    assert found is not None and found["key"] == entry["key"]

    # A different page must not replay this walkthrough, and a mismatch must
    # not count as a miss: the live Guide answers normally.
    assert store.find("Google Chrome", "where do I search", title="GitHub - Pull requests") is None
    assert store.get(entry["key"])["misses"] == 0

    # Missing live title or a saved browser entry without a title falls back
    # safely to live rather than replaying unguarded.
    assert store.find("Google Chrome", "where do I search", title=None) is None
    assert store.find("Google Chrome", "where do I search", title="   ") is None
    untitled = store.record("where do I click", "chrome", steps)
    assert untitled["title"] == ""
    assert store.find("chrome", "where do I click", title="Inbox - Gmail") is None

    # Updating a browser walkthrough without a fresh title keeps the guard.
    updated = store.record(
        "where do I search",
        "Google Chrome",
        [{"line": 'say "Updated."'}],
    )
    assert updated["title"] == "Inbox (3) - Gmail [redacted]"

    # Non-browser apps ignore titles and never persist one.
    plain = store.record("where do I search", "FixtureApp", steps, title="Fixture - Notes")
    assert plain["title"] == ""
    assert store.find("FixtureApp", "where do I search", title="something else") is not None
    assert store.find("FixtureApp", "where do I search", title=None) is not None


# --------------------------------------------------------------- wire/protocol
def test_protocol_frontmost_window_title_is_optional_and_bounded():
    state = DEFS["ClientState"]
    props = state["properties"]
    assert "frontmost_window_title" not in state["required"]
    assert props["frontmost_window_title"]["type"] == ["string", "null"]
    assert props["frontmost_window_title"]["maxLength"] == 512

    legacy = {"held": [], "frontmost_app": "chrome", "pointer": {"x": 10, "y": 10}}
    assert not errors(envelope("client.state", legacy))
    assert not errors(envelope("client.state", dict(legacy, frontmost_window_title=None)))
    assert not errors(envelope("client.state", dict(legacy, frontmost_window_title="Inbox - Gmail")))
    assert errors(envelope("client.state", dict(legacy, frontmost_window_title="x" * 513)))
    assert errors(envelope("client.state", dict(legacy, frontmost_window_title=7)))
    # The example payloads in the spec still validate without the new field.
    for example in state.get("examples", []):
        assert not errors(envelope("client.state", example))


def test_client_state_title_is_validated_redacted_scoped_and_cleared(tmp_path):
    cfg = Config(provider="fake", decider="fake", stt="fake:search", data_dir=str(tmp_path / "data"))

    async def run():
        s = Session(cfg)
        s.target_app = "chrome"
        s.mode = "guide"

        bad = {"held": [], "pointer": {"x": 1, "y": 1}, "frontmost_app": "chrome", "frontmost_window_title": 7}
        with pytest.raises(ValueError):
            await s.receive(json.dumps({"type": "client.state", "data": bad}))

        await s.receive(
            json.dumps(
                {
                    "type": "client.state",
                    "data": {
                        "held": [],
                        "pointer": {"x": 1, "y": 1},
                        "frontmost_app": "chrome",
                        "frontmost_window_title": "  Inbox   -  Gmail  sk-abcdefgh12345678 ",
                    },
                }
            )
        )
        assert s.state["frontmost_window_title"] == "Inbox - Gmail [redacted]"
        assert s._walkthrough_title() == "Inbox - Gmail [redacted]"

        # A state report for another app drops the title (and any previous one).
        s.target_app = "Notes"
        await s.receive(
            json.dumps(
                {
                    "type": "client.state",
                    "data": {
                        "held": [],
                        "pointer": {"x": 1, "y": 1},
                        "frontmost_app": "chrome",
                        "frontmost_window_title": "Inbox - Gmail",
                    },
                }
            )
        )
        assert "frontmost_window_title" not in s.state

        # Matching by executable name keeps the title.
        s.target_app = r"C:\Program Files\Google\Chrome\Application\chrome.exe"
        await s.receive(
            json.dumps(
                {
                    "type": "client.state",
                    "data": {
                        "held": [],
                        "pointer": {"x": 1, "y": 1},
                        "frontmost_app": "chrome",
                        "frontmost_window_title": "Inbox - Gmail",
                    },
                }
            )
        )
        assert s.state["frontmost_window_title"] == "Inbox - Gmail"

        # The planner state hint never carries the title.
        b = s.brain(planning=True)
        hints = "\n".join(b.hints)
        assert "Inbox - Gmail" not in hints
        assert '"frontmost_app": "chrome"' in hints

        # A later state without a title clears the stale title.
        await s.receive(
            json.dumps(
                {
                    "type": "client.state",
                    "data": {
                        "held": [],
                        "pointer": {"x": 1, "y": 1},
                        "frontmost_app": "chrome",
                    },
                }
            )
        )
        assert "frontmost_window_title" not in s.state

    asyncio.run(run())


# ------------------------------------------------------------------ e2e guide
def test_browser_walkthrough_replays_only_for_matching_tab_title(monkeypatch, tmp_path):
    store = GuideWalkthroughs(tmp_path / "data")
    store.record(
        "where do I search",
        "chrome",
        [
            {"line": 'say "Type your search in the box at the top."'},
            {"line": 'point #1 "Search here"', "target": {"role": "textfield", "name": "Search"}},
        ],
        title="Inbox - Gmail",
    )
    live = FakeProvider(script=['say "Live answer."\npoint 30 20 "Search here"\n'])
    monkeypatch.setattr("voxclick.server.session.get_provider", lambda *_: live)

    async def run():
        async with client(mode="guide", target="chrome", decider="fake") as (ws, s):
            await send(ws, "ax.elements", **payload(FIELD, SEARCH, SEND, RESULT, seq=17))
            await send(
                ws,
                "client.state",
                held=[],
                frontmost_app="chrome",
                frontmost_window_title="GitHub - Pull requests",
                pointer={"x": 10, "y": 10},
            )
            await asyncio.sleep(0.05)
            cmds = await _guide_turn(ws, "where do I search", 2, "Live answer.")
            assert len(live.calls) == 1
            assert [c["line"] for c in cmds] == ['say "Live answer."', 'point #1 "Search here"']
            entry = s.walkthroughs.list()[0]
            assert entry["misses"] == 0 and entry["runs"] == 1  # mismatch fell back live

            await send(
                ws,
                "client.state",
                held=[],
                frontmost_app="chrome",
                frontmost_window_title="Inbox (1) - Gmail - Chrome",
                pointer={"x": 10, "y": 10},
            )
            await asyncio.sleep(0.05)
            cmds = await _guide_turn(ws, "where do I search", 2, "Type your search in the box at the top.")
            assert len(live.calls) == 1  # replay did not call the model
            assert [c["line"] for c in cmds] == [
                'say "Type your search in the box at the top."',
                'point #1 "Search here"',
            ]
            entry = s.walkthroughs.list()[0]
            assert entry["misses"] == 0 and entry["runs"] == 2

    asyncio.run(run())


# -------------------------------------------------------------- guide pointing
def test_guide_point_timing_reports_verified_and_guess_metadata():
    t = table(FIELD, SEARCH, dict(n=5, role="AXGroup", title="Toolbar", x=0, y=0, w=128, h=40))
    brain, rec = guide_brain('point 100 18 "Go"\npoint 60 70\n', elements=t)
    result = asyncio.run(brain.run("where is the button"))
    assert result.status == "done"
    assert rec.seen == ['point #2 "Go"', "point 60 70"]
    by_raw = {timing.command: timing.extra for timing in brain.timings}
    snapped = by_raw['point 100 18 "Go"']
    assert snapped["element_line"] == 'point #2 "Go"'
    assert snapped["verified"] is True and snapped["confidence"] == 1.0
    guessed = by_raw["point 60 70"]
    assert guessed["verified"] is False and guessed["confidence"] == 0.5
