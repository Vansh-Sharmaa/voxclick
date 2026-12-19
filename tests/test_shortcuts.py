"""Sprint 2: learned whole-sentence shortcuts (src/freefall/shortcuts.py)."""

from __future__ import annotations

import json

from freefall.cli import main
from freefall.shortcuts import ShortcutStore, normalize_sentence


def test_learns_template_from_sentence_shape_and_expands(tmp_path):
    store = ShortcutStore(tmp_path)
    entry = store.learn(
        "play arijit singh on youtube",
        [
            "press ctrl+l",
            'type "https://www.youtube.com/results?search_query=arijit+singh"',
            "press return",
        ],
    )
    assert entry and entry["template"] == "play {q} on youtube"
    assert entry["lines"][1].startswith('type "https://www.youtube.com/results?search_query={q:url}"')
    lines = store.lines_for("Play Kishore Kumar on YouTube!")
    assert lines == [
        "press ctrl+l",
        'type "https://www.youtube.com/results?search_query=kishore+kumar"',
        "press return",
    ]


def test_template_match_is_whole_sentence_only(tmp_path):
    store = ShortcutStore(tmp_path)
    store.learn("search best coffee", ['type "best coffee"', "press return"])
    assert store.lines_for("search best coffee") == ['type "best coffee"', "press return"]
    # Extra words are not a partial template match.
    assert store.lines_for("please search best coffee near me tomorrow") is None
    assert store.lines_for("search") is None


def test_exact_repeat_is_learned_and_uses_count(tmp_path):
    store = ShortcutStore(tmp_path)
    lines = ["click 10 10", "click 20 20"]
    store.learn("check my dashboard", lines)
    assert store.lines_for("check my dashboard") == lines
    assert store.lines_for("Check my dashboard.") == lines
    entries = store.list()
    assert entries[0]["template"] == normalize_sentence("check my dashboard")
    assert entries[0]["uses"] == 3
    assert store.delete("check my dashboard") is True
    assert store.delete("check my dashboard") is False
    assert store.lines_for("check my dashboard") is None


def test_store_persists_and_handles_bad_file(tmp_path):
    store = ShortcutStore(tmp_path)
    store.learn("open youtube", ['open "YouTube"'])
    again = ShortcutStore(tmp_path)
    assert again.lines_for("open youtube") == ['open "YouTube"']
    store.path.write_text("not json", encoding="utf-8")
    assert again.load() == []


def test_cli_lists_and_deletes_learned_shortcuts(tmp_path, capsys):
    store = ShortcutStore(tmp_path)
    store.learn(
        "play arijit singh on youtube",
        ["press ctrl+l", 'type "https://www.youtube.com/results?search_query=arijit+singh"'],
    )
    cfg = tmp_path / "config.toml"
    cfg.write_text(f'data_dir = "{tmp_path.as_posix()}"\n', encoding="utf-8")

    assert main(["shortcuts", "--config", str(cfg), "list", "--json"]) == 0
    data = json.loads(capsys.readouterr().out)
    assert data["shortcuts"][0]["template"] == "play {q} on youtube"
    assert data["shortcuts"][0]["uses"] == 1

    assert main(["shortcuts", "--config", str(cfg), "delete", "play {q} on youtube"]) == 0
    assert store.lines_for("play kishore kumar on youtube") is None
    assert main(["shortcuts", "--config", str(cfg), "delete", "missing sentence"]) == 1
