"""Multi-request rewriting (brain/multi.py + Session.start_compound).

A compound sentence is rewritten as one request per line by the cheap model,
then each part re-enters Session.start, so the route, the safety gate and
approvals apply to every part exactly as if it had been spoken alone.
"""

from __future__ import annotations

import asyncio
from unittest.mock import AsyncMock

from voxclick.brain.multi import looks_compound, parse_split, split_prompt


def test_compound_sentences_are_detected():
    assert looks_compound("open YouTube and open GitHub")
    assert looks_compound("open YouTube, open GitHub and calculator")
    assert looks_compound("scroll down then summarize the page")
    assert looks_compound("what's the weather and open my calendar")


def test_single_requests_are_not_split():
    assert not looks_compound("open the report")
    assert not looks_compound("send an email to priya")
    assert not looks_compound("rock and roll")  # one clause, nothing opens a request
    assert not looks_compound("search for cats and dogs")
    assert not looks_compound("check my calendar for today and tomorrow")
    assert not looks_compound("")


def test_bare_continue_clause_does_not_make_a_compound():
    assert not looks_compound("make a note and a coffee")


def test_list_items_stay_with_the_previous_request():
    assert not looks_compound("order a pizza and a large coffee")


def test_parse_split_accepts_numbered_bulleted_and_bare_lines():
    reply = "1. open YouTube\n2. open GitHub\n- open calculator\n\n"
    assert parse_split(reply) == ["open YouTube", "open GitHub", "open calculator"]
    assert parse_split('"open Brave"\n\nopen GitHub') == ["open Brave", "open GitHub"]
    assert parse_split("open Brave") == ["open Brave"]


def test_split_prompt_forbids_answering_or_running():
    prompt = split_prompt("open youtube and calculate 35 times 44")
    assert "Do not answer it, run it" in prompt
    assert "open youtube and calculate 35 times 44" in prompt


class _Provider:
    def __init__(self, reply):
        self.reply = reply

    async def stream(self, messages, *, max_tokens=0):
        yield self.reply


def _session(tmp_path, reply):
    from voxclick.config import Config
    from voxclick.server.session import Session

    s = Session(Config(provider="fake:script", decider="fake", data_dir=str(tmp_path)))
    s.emit = AsyncMock()
    s.label = AsyncMock()
    s.brain = lambda *a, **k: type(
        "B", (), {"cfg": type("C", (), {"provider": _Provider(reply)})()}
    )()
    return s


def test_a_compound_sentence_is_rewritten_into_its_parts(tmp_path):
    parts = asyncio.run(_session(tmp_path, "open YouTube\nopen GitHub\n")._compound_parts("open YouTube and open GitHub"))
    assert parts == ["open YouTube", "open GitHub"]


def test_a_single_request_is_left_to_the_planner(tmp_path):
    assert asyncio.run(_session(tmp_path, "open the report")._compound_parts("open the report")) is None
    assert asyncio.run(_session(tmp_path, "open the report")._compound_parts("open YouTube and open GitHub")) is None


def test_a_provider_that_fails_falls_back_to_the_planner(tmp_path):
    class Broken:
        async def stream(self, messages, *, max_tokens=0):
            raise RuntimeError("network down")
            yield ""  # pragma: no cover

    s = _session(tmp_path, "")
    s.brain = lambda *a, **k: type("B", (), {"cfg": type("C", (), {"provider": Broken()})()})()
    assert asyncio.run(s._compound_parts("open YouTube and open GitHub")) is None


def test_compound_sentence_runs_each_part_through_start(tmp_path):
    from voxclick.config import Config
    from voxclick.server.session import Session

    s = Session(Config(provider="fake:script", decider="fake", data_dir=str(tmp_path)))
    s.emit = AsyncMock()
    s.label = AsyncMock()
    s.start = AsyncMock()
    parts = ["open YouTube", "open GitHub"]
    task = s.tasks.add("open YouTube and open GitHub", activate=True)
    asyncio.run(s.run_compound(task, "open YouTube and open GitHub", parts))
    assert [c.args[0] for c in s.start.await_args_list] == parts
