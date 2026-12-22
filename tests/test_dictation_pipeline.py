"""Per-app dictation Output pipeline."""

from __future__ import annotations

import pytest

from voxclick.config import Config
from voxclick.dictation import Dictation, OutputPipeline


def test_app_profile_merges_default_and_persists(tmp_path):
    pipeline = OutputPipeline(tmp_path)
    pipeline.set("", {"replacements": [["voxclick", "VoxClick"]], "strip_trailing_period": True})
    pipeline.set("Slack", {"suffix": " :wave:", "replacements": [["team", "Team"]]})

    reopened = OutputPipeline(tmp_path)
    assert reopened.apply("Tell the voxclick team.", "slack") == "Tell the VoxClick Team :wave:"
    assert reopened.apply("Tell the voxclick team.", "mail") == "Tell the VoxClick team"
    assert reopened.get("Slack")["suffix"] == " :wave:"
    assert reopened.remove("slack") is True
    assert reopened.remove("slack") is False
    assert reopened.apply("x.", "slack") == "x"


def test_pipeline_rejects_bad_rules(tmp_path):
    pipeline = OutputPipeline(tmp_path)
    with pytest.raises(ValueError):
        pipeline.set("mail", {"replacements": [["", "x"]]})
    with pytest.raises(ValueError):
        pipeline.set("mail", {"replacements": "not-a-list"})
    with pytest.raises(ValueError):
        pipeline.set("mail", {"prefix": "x" * 600})


def test_dictation_accept_applies_the_app_pipeline_to_history(tmp_path):
    cfg = Config(data_dir=str(tmp_path))
    pipeline = OutputPipeline(tmp_path)
    pipeline.set("Editor", {"replacements": [["new line", "\n"]], "strip_trailing_period": True})
    pipeline.set("Chat", {"suffix": "!"})
    d = Dictation(cfg, stt=object(), pipeline=pipeline)

    import asyncio

    assert asyncio.run(d.accept("first line new line second.", app="Editor")) == "first line \n second"
    assert asyncio.run(d.accept("hello there.", app="Chat")) == "hello there.!"
    assert d.history.entries()[-1]["text"] == "hello there.!"
