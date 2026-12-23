"""Dictation mode: vocabulary, history, transcript post-processing and paste."""

import asyncio
from datetime import datetime, timedelta, timezone

import pytest

from voxclick import cli
from voxclick.audio.stt import FakeSTT
from voxclick.config import Config
from voxclick.dictation import (
    Dictation,
    DictationError,
    DictationHistory,
    Vocabulary,
    apply_spoken_repairs,
    apply_vocabulary,
    paste_text,
    preserve_protected_tokens,
    vocabulary_prompt,
)


def test_vocabulary_roundtrip(tmp_path):
    vocab = Vocabulary(tmp_path)
    assert vocab.list() == []
    vocab.add("VoxClick", "Dehradun", "voxclick")
    assert vocab.list() == ["VoxClick", "Dehradun"]
    assert vocab.remove("dehradun") is True
    assert vocab.list() == ["VoxClick"]
    assert vocab.remove("missing") is False
    vocab.clear()
    assert vocab.list() == []


def test_vocabulary_rejects_bad_terms(tmp_path):
    vocab = Vocabulary(tmp_path)
    with pytest.raises(ValueError):
        vocab.add("x" * 81)
    with pytest.raises(ValueError):
        vocab.add("bad\nterm")


def test_apply_vocabulary_fixes_casing_and_spacing():
    terms = ["VoxClick", "Dehradun"]
    assert apply_vocabulary("open vox click and voxclick now", terms) == "open VoxClick and VoxClick now"
    assert apply_vocabulary("i live in DEHRADUN", terms) == "i live in Dehradun"
    assert apply_vocabulary("hello there", terms) == "hello there"


def test_vocabulary_prompt_lists_terms():
    assert vocabulary_prompt([]) == ""
    prompt = vocabulary_prompt(["VoxClick", "Dehradun"])
    assert "VoxClick" in prompt and "Dehradun" in prompt


def test_history_retention_and_search(tmp_path):
    hist = DictationHistory(tmp_path, retention_days=7)
    now = datetime.now(timezone.utc)
    hist.append("old note about cats", at=now - timedelta(days=10))
    hist.append("hello voxclick", app="Notepad", at=now - timedelta(days=1))
    hist.append("meeting at noon", app="Slack", at=now)
    texts = [i["text"] for i in hist.entries(now=now)]
    assert texts == ["hello voxclick", "meeting at noon"]
    assert [i["text"] for i in hist.entries(query="slack", now=now)] == ["meeting at noon"]
    assert hist.last() == "meeting at noon"
    assert hist.entries(query="vox", now=now)[0]["app"] == "Notepad"
    hist.clear()
    assert hist.last() is None


def test_dictation_transcribes_applies_vocabulary_and_stores_history(tmp_path):
    cfg = Config(stt="fake:hello vox click", data_dir=str(tmp_path))
    Vocabulary(tmp_path).add("VoxClick")
    stt = FakeSTT("hello vox click")
    dictation = Dictation(cfg, stt=stt)
    pcm = b"\x00\x00" * (16000 * 2)  # 2 s -> all three words
    text = asyncio.run(dictation.transcribe(pcm, 16000, app="Notepad"))
    assert text == "hello VoxClick"
    assert stt.vocabulary and "VoxClick" in stt.vocabulary
    assert DictationHistory(tmp_path).last() == "hello VoxClick"


def test_dictation_accept_and_cleanup(tmp_path, monkeypatch):
    cfg = Config(stt="fake:x", data_dir=str(tmp_path), provider="fake:clean")
    dictation = Dictation(cfg, stt=FakeSTT("x"))
    assert asyncio.run(dictation.accept("plain words")) == "plain words"

    class CleanProvider:
        name = "fake:clean"

        async def stream(self, messages, *, images=(), tools=(), max_tokens=800):
            assert "dictated text" in messages[0].content
            yield "Plain words."

    monkeypatch.setattr("voxclick.providers.get_provider", lambda spec, config=None: CleanProvider())
    assert asyncio.run(dictation.accept("plain words", cleanup=True)) == "Plain words."
    assert DictationHistory(tmp_path).last() == "Plain words."


def test_empty_dictation_is_an_error(tmp_path):
    cfg = Config(stt="fake:x", data_dir=str(tmp_path))
    dictation = Dictation(cfg, stt=FakeSTT("x"))
    with pytest.raises(DictationError):
        asyncio.run(dictation.accept("   "))


def test_paste_text_dry_run_posts_events(tmp_path):
    cfg = Config(data_dir=str(tmp_path))
    asyncio.run(paste_text(cfg, "hello there", live=False))


def test_cli_vocabulary_and_dictate(tmp_path, monkeypatch, capsys):
    monkeypatch.setenv("VOXCLICK_DATA_DIR", str(tmp_path))
    assert cli.main(["vocabulary", "add", "VoxClick", "Dehradun"]) == 0
    capsys.readouterr()
    assert cli.main(["vocabulary", "list", "--json"]) == 0
    assert capsys.readouterr().out.strip().startswith("[")
    assert cli.main(["vocabulary", "remove", "Dehradun"]) == 0
    capsys.readouterr()
    assert cli.main(["vocabulary", "list", "--json"]) == 0
    import json

    assert json.loads(capsys.readouterr().out) == ["VoxClick"]

    assert cli.main(["dictate", "open vox click", "--json"]) == 0
    out = json.loads(capsys.readouterr().out)
    assert out == {"text": "open VoxClick", "pasted": False}

    assert cli.main(["dictate", "--history", "--json"]) == 0
    items = json.loads(capsys.readouterr().out)
    assert items[-1]["text"] == "open VoxClick"

    assert cli.main(["dictate", "--last", "--json"]) == 0
    assert json.loads(capsys.readouterr().out)["text"] == "open VoxClick"

    assert cli.main(["dictate", "--clear-history"]) == 0
    capsys.readouterr()
    assert cli.main(["dictate", "--last"]) != 0


def test_apply_spoken_repairs():
    assert apply_spoken_repairs("Meet me at 5, scratch that, 6 pm") == "6 pm"
    assert apply_spoken_repairs("Hey team, meet me at 5, scratch that, 6 pm") == "Hey team, 6 pm"
    assert apply_spoken_repairs("Send it to Bob, no, I mean Alice") == "Alice"
    assert apply_spoken_repairs("Book for Tuesday; make that Wednesday") == "Wednesday"
    assert apply_spoken_repairs("I actually like this") == "I actually like this"


def test_preserve_protected_tokens():
    src = "Email sam@example.com about https://voxclick.dev/docs and 42 items"
    assert preserve_protected_tokens(src, "Email sam@example.com about https://voxclick.dev/docs and 42 items.") == "Email sam@example.com about https://voxclick.dev/docs and 42 items."
    assert preserve_protected_tokens(src, "Email Sam about the docs and items.") == src
    assert preserve_protected_tokens(src, "") == src
