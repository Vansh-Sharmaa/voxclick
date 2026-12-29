"""Tests for the lesson-driven 3D explainer (explain how X works)."""

from __future__ import annotations

import asyncio
import json
import urllib.request

from voxclick import explain3d
from voxclick.config import Config
from voxclick.explain_lesson import (
    ExplainIntent,
    LessonBook,
    LessonControl,
    LessonFollowUp,
    LessonParser,
    TutorPrompt,
    lesson_book,
    vocabulary,
)
from voxclick.lesson_runner import LessonRunner
from voxclick.server.session import Session

# ---- intent, control, follow-up -------------------------------------------

YES = [
    "how does an electric motor work?",
    "how does a fridge keep things cold?",
    "why does the sky turn blue?",
    "explain gravity",
    "teach me how a transistor works",
    "what is DNA?",
    "what is a cell?",
    "show me how a circuit works in 3d",
    "visualize how a gearbox works",
    "take apart a mechanical watch",
    "animate how a camera lens focuses light",
    "hey can you explain how a battery works please",
]
NO = [
    "how do I turn on dark mode?",
    "open Notepad and type hello",
    "click the Save button",
    "what is the capital of France?",
    "what is 12 times 4?",
    "what is on my screen?",
    "explain this window",
    "show me the settings app",
    "why is this error showing on my screen?",
    "what is the weather today?",
]


def test_explain_intent_separates_concepts_from_desktop_tasks():
    for phrase in YES:
        assert ExplainIntent.matches(phrase), phrase
    for phrase in NO:
        assert not ExplainIntent.matches(phrase), phrase


def test_lesson_controls():
    cases = {
        "pause": "pause",
        "wait a moment": "pause",
        "go on": "resume",
        "start over": "restart",
        "go back": "back",
        "slow down": "slower",
        "speak faster": "faster",
        "close it": "close",
        "that's enough": "close",
    }
    for phrase, want in cases.items():
        assert LessonControl.match(phrase) == want, phrase
    assert LessonControl.match("open notepad and type pause") is None


def test_lesson_parser_splits_streamed_stage_and_speech():
    script = (
        "TITLE Electric motor\n"
        "ADD magnet north pole=N at=-2,0\n"
        "A motor starts with two magnets.\n"
        "ADD loop coil at=0,0\n"
        "SET coil spin=0.3\n"
        "Current makes the loop turn.\n"
    )
    parser = LessonParser()
    pieces = []
    for i in range(0, len(script), 7):
        pieces += parser.append(script[i : i + 7])
    pieces += parser.flush()
    beats = LessonParser.beats(script)
    assert len(beats) == 2
    assert beats[0].lines == ("TITLE Electric motor", "ADD magnet north pole=N at=-2,0")
    assert beats[0].say == "A motor starts with two magnets."
    assert beats[1].lines == ("ADD loop coil at=0,0", "SET coil spin=0.3")
    assert beats[1].say == "Current makes the loop turn."
    assert any(p.kind == "stage" for p in pieces)


def test_parser_stops_when_model_repeats_stage_lines():
    parser = LessonParser()
    spam = "".join("ADD ball b1 at=0,0\n" for _ in range(40))
    pieces = parser.append(spam) + parser.flush()
    assert parser.is_stuck
    assert all(p.kind != "stage" for p in pieces)


def test_spoken_strips_markdown_and_tags():
    assert LessonParser.spoken("**- [TITLE] One short sentence.**") == "One short sentence."


def test_worked_lesson_book_and_follow_up():
    book = lesson_book()
    assert len(book.lessons) >= 10
    hit = book.lesson_for("how does an electric motor work?")
    assert hit is not None and "motor" in hit.question.lower()
    beats = LessonParser.beats(hit.script)
    assert len(beats) >= 5
    assert all(b.say and b.lines for b in beats)
    assert len(book.examples_for("how does a toaster work?")) >= 1
    vocab = vocabulary(beats, hit.question)
    assert LessonFollowUp.is_about("make it spin faster", vocab)
    assert not LessonFollowUp.is_about("open Notepad", vocab)
    assert not LessonFollowUp.is_about("how do I change my screen brightness?", vocab)


def test_tutor_prompt_describes_only_stage_kinds():
    p = TutorPrompt.SYSTEM
    for must in ("TITLE", "ADD", "SET", "REMOVE", "LOOK", "SWAP", "CLEAR", "circuit", "gear", "flow"):
        assert must in p
    assert "model id of=" not in p  # we do not promise real GLTF models


# ---- loopback lesson server -----------------------------------------------


def test_lesson_server_state_and_control():
    explain3d.start_server()
    token = explain3d.new_lesson("Electric motor")
    try:
        explain3d.append_beat(["TITLE Electric motor", "ADD magnet north pole=N at=-2,0"], "Two magnets face each other.", token)
        explain3d.append_beat(["ADD loop coil at=0,0"], "A wire loop sits between them.", token)
        port = explain3d.start_server()
        with urllib.request.urlopen(f"http://127.0.0.1:{port}/api/state?token={token}", timeout=2) as r:
            state = json.loads(r.read())
        assert state["title"] == "Electric motor"
        assert len(state["beats"]) == 2
        assert state["applied"] == 0

        explain3d.show_beat(0, token)
        with urllib.request.urlopen(f"http://127.0.0.1:{port}/api/state?token={token}", timeout=2) as r:
            assert json.loads(r.read())["applied"] == 1

        echo = explain3d.control("slower", token)
        assert echo["speed"] == 0.7
        echo = explain3d.control("back", token)
        assert echo["index"] == 0
        assert echo["say"] == "Two magnets face each other."

        # /api/control from the browser queues a UI event for the GUI.
        body = json.dumps({"token": token, "action": "pause"}).encode()
        req = urllib.request.Request(
            f"http://127.0.0.1:{port}/api/control", data=body, headers={"Content-Type": "application/json"}
        )
        with urllib.request.urlopen(req, timeout=2) as r:
            assert json.loads(r.read())["paused"] is True
        events = explain3d.take_ui_events(token)
        assert any(e["action"] == "pause" for e in events)
        assert explain3d.take_ui_events(token) == []
        # GUI drains controls through /api/events without replaying them.
        req2 = urllib.request.Request(
            f"http://127.0.0.1:{port}/api/control",
            data=json.dumps({"token": token, "action": "faster"}).encode(),
            headers={"Content-Type": "application/json"},
        )
        with urllib.request.urlopen(req2, timeout=2):
            pass
        with urllib.request.urlopen(f"http://127.0.0.1:{port}/api/events?token={token}", timeout=2) as r:
            assert json.loads(r.read())["events"][0]["action"] == "faster"
        with urllib.request.urlopen(f"http://127.0.0.1:{port}/api/events?token={token}", timeout=2) as r:
            assert json.loads(r.read())["events"] == []
    finally:
        explain3d.close_lesson(token)


# ---- runner / session integration -----------------------------------------


class FakeStreamProvider:
    name = "fake:lesson"
    supports_images = False
    supports_audio_in = False

    def __init__(self, text: str):
        self.text = text

    async def stream(self, messages, *, images=(), tools=(), max_tokens=800):
        for i in range(0, len(self.text), 11):
            yield self.text[i : i + 11]


def test_lesson_runner_streams_beats_with_model_only_kinds():
    emitted = []

    async def emit(kind, **data):
        emitted.append((kind, data))

    cfg = Config(provider="fake:lesson", decider="fake", stt="fake:search")
    script = (
        "TITLE Sorting\n"
        "ADD bars values=5,2,8 id=bars\n"
        "Here are three numbers to sort.\n"
        "SET bars highlight=1,3\n"
        "Swap the tallest and shortest bars.\n"
        "SWAP bars 1 3\n"
        "SET bars done=1,2,3\n"
        "Now they are in order.\n"
    )
    runner = LessonRunner(emit, cfg, provider_factory=lambda *_: FakeStreamProvider(script))

    async def run():
        await runner.teach("how does sorting work?")
        for _ in range(160):
            if any(k == "explain3d.beat" and d.get("action") == "done" for k, d in emitted):
                break
            await asyncio.sleep(0.05)

    asyncio.run(run())
    opens = [d for k, d in emitted if k == "explain3d.open"]
    beats = [d for k, d in emitted if k == "explain3d.beat"]
    assert len(opens) == 1 and opens[0]["mode"] == "lesson"
    assert [b["say"] for b in beats if b["action"] == "teach"] == [
        "Here are three numbers to sort.",
        "Swap the tallest and shortest bars.",
        "Now they are in order.",
    ]
    assert beats[-1]["action"] == "done"
    asyncio.run(runner.stop(close=True))


class FakeWS:
    def __init__(self):
        self.text = []

    async def send(self, msg):
        if isinstance(msg, str):
            self.text.append(json.loads(msg))


def test_session_routes_explanation_to_lesson_not_planner():
    async def run():
        ws = FakeWS()
        s = Session(Config(provider="fake:demo", decider="fake", stt="fake:search"), ws)
        await s.create({"mode": "dry-run", "modes": ["dry-run"]})
        await s.start("how does electricity work?", user=False)
        await asyncio.sleep(0.1)
        kinds = [e["type"] for e in ws.text]
        assert "explain3d.open" in kinds, kinds
        assert "explain3d.beat" in kinds, kinds
        assert "computer.commands" not in kinds
        # A control goes to the lesson, not to the planner.
        await s.receive(json.dumps({
            "type": "explain3d.control", "id": "c1", "session": s.id, "ts": 1.0,
            "data": {"action": "close"},
        }))
        assert "computer.commands" not in [e["type"] for e in ws.text]
        await s.close()

    asyncio.run(run())
