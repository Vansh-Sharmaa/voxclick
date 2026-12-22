"""A correction from the GUI's run history (Session.call("memory_correct")).

The user flags a run and says what should have happened instead. It becomes a
lasting preference fact in the same MemoryStore the planner reads, through the
same control channel as Today and Quality, and it never touches the screen.
"""

from __future__ import annotations

import asyncio
import json

import pytest

from voxclick.config import Config
from voxclick.server.session import Session


class FakeWS:
    def __init__(self):
        self.events = []

    async def send(self, raw):
        self.events.append(json.loads(raw))


def make_session(tmp_path):
    cfg = Config(
        provider="fake",
        decider="fake",
        stt="fake:search",
        data_dir=str(tmp_path / "data"),
        runs_dir=str(tmp_path / "runs"),
    )
    return Session(cfg, FakeWS())


def test_a_correction_is_saved_as_a_preference_fact(tmp_path):
    s = make_session(tmp_path)
    try:
        out = asyncio.run(s.call("memory_correct", text="When I say 'the boss', I mean Priya, not my manager."))
        assert out["saved"]
        rows = s.memory_store.list_facts()
        assert any("Priya" in row["content"] for row in rows)
    finally:
        asyncio.run(s.close())


def test_an_empty_correction_is_refused(tmp_path):
    s = make_session(tmp_path)
    try:
        with pytest.raises(ValueError, match="needs text"):
            asyncio.run(s.call("memory_correct", text="   "))
    finally:
        asyncio.run(s.close())
