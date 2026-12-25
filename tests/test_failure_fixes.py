"""Regression tests for app-wide failure fixes."""

from __future__ import annotations

import json

from voxclick.dictation import TargetWindowLock, apply_spoken_repairs
from voxclick.tools import ToolRequest, match_requests


def test_email_matcher_does_not_hijack_draft_or_compound_chat():
    assert match_requests("write an email to my boss and show it to me") is None
    assert match_requests("draft a message to my team about the release and check it for typos") is None
    assert match_requests("check my calendar and email") is None
    assert match_requests("show my emails and send one to Bob") is None
    # A time of day is not a mail count.
    m = match_requests("check messages from 10am")
    assert m is None or m[0].count == 5


def test_email_matcher_keeps_real_inbox_and_sent_requests():
    assert match_requests("summarize my last 5 emails") == [
        ToolRequest("email", query="latest", count=5, source="summarize my last 5 emails")
    ]
    assert match_requests("show my last 5 sent emails")[0].folder == "sent"
    assert match_requests("check the latest mail I sent someone on Gmail")[0].folder == "sent"
    assert match_requests("gmail se latest mail mene kisi ko di check kr")[0].folder == "sent"
    assert match_requests("read my latest email")[0].folder == "inbox"
    assert ToolRequest("email", query="latest", count=3, folder="sent").as_dict()["folder"] == "sent"


def test_target_window_lock_fails_closed_without_a_window():
    assert TargetWindowLock(hwnd=0, title="").verify() is False
    assert TargetWindowLock(hwnd=12345, title="Notepad").verify(current_hwnd=12345) is True
    assert TargetWindowLock(hwnd=12345, title="Notepad").verify(current_hwnd=99999) is False


def test_spoken_repair_boundary_keeps_domains_whole():
    text = "email example.com. Scratch that, send it to bob"
    out = apply_spoken_repairs(text)
    # The sentence-final dot stays with the clause that is kept, so the domain
    # is not cut to "email example".
    assert out == "email example.com. send it to bob"


def test_cli_skills_run_unknown_is_a_clean_error(tmp_path, capsys):
    from voxclick.cli import main

    cfg = tmp_path / "config.toml"
    # TOML has no backslash escapes outside a few of them: a Windows path
    # must be written with forward slashes or escaped `\\`.
    cfg.write_text(f'data_dir = "{(tmp_path / "data").as_posix()}"\n', encoding="utf-8")
    code = main(["skills", "run", "nosuchskill", "--config", str(cfg)])
    assert code == 1
    err = capsys.readouterr().err
    assert "not found" in err and "Traceback" not in err


def test_cli_activity_parent_flags_survive_subcommand(tmp_path, capsys):
    from voxclick.activity import ActivityStore
    from voxclick.cli import main
    from voxclick.config import Config

    cfg = tmp_path / "config.toml"
    cfg.write_text(f'data_dir = "{(tmp_path / "data").as_posix()}"\n', encoding="utf-8")
    store = ActivityStore(Config(cfg).data_dir)
    store.append("task", "failed", "some failed task")
    store.append("routine", "done", "some ok routine")
    code = main(["activity", "--kind", "task", "--failed", "--json", "list", "--config", str(cfg)])
    assert code == 0
    rows = json.loads(capsys.readouterr().out.strip())
    assert len(rows) == 1 and rows[0]["kind"] == "task" and rows[0]["status"] == "failed"
