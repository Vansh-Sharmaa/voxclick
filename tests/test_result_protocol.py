"""Tests for structured agent output: result cards, checkpoints and WAIT_FOR."""

from __future__ import annotations

import json

import pytest

from voxclick.job_workspace import JobWorkspace
from voxclick.result_protocol import (
    parse_output,
    record_checkpoint,
    record_output,
    record_plan,
    resume_check,
    waiting,
)


SAMPLE = """The Flexispot E7 at $499 is the pick, shipping in 2 days.

## How they compare
| Store | Price |
|---|---|
| ✓ Flexispot | $499 |

<ANSWER>{"outcome": "The Flexispot E7 at $499 is the pick.", "numbers": [{"value": "$499", "label": "price"}], "list": [{"text": "Flexispot E7", "detail": "$499"}], "note": "Check stock before noon."}</ANSWER>
<ARTIFACTS>
- C:\\out\\report.pdf
- C:\\out\\grid.xlsx
</ARTIFACTS>
<NEXT_ACTIONS>
- Email support about the warranty
- Compare with the E7 Pro
</NEXT_ACTIONS>
<LEARNED>
- Shopping: receipts live in the Bills label
</LEARNED>
"""

WAIT_SAMPLE = """I need you to sign the lease before I can continue.

<ANSWER>{"outcome": "Waiting for you to sign the lease."}</ANSWER>
<WAIT_FOR>{"step": "Sign the lease", "page": "https://example.com/lease", "done_when_url_contains": "/signing/complete"}</WAIT_FOR>
"""


def test_parse_output_splits_report_and_all_blocks():
    parsed = parse_output(SAMPLE)
    assert parsed.has_blocks
    assert parsed.report.startswith("The Flexispot E7 at $499 is the pick")
    assert "<ANSWER>" not in parsed.report
    assert parsed.answer["outcome"] == "The Flexispot E7 at $499 is the pick."
    assert parsed.artifacts == ["C:\\out\\report.pdf", "C:\\out\\grid.xlsx"]
    assert parsed.next_actions == ["Email support about the warranty", "Compare with the E7 Pro"]
    assert parsed.learned == ["Shopping: receipts live in the Bills label"]
    assert parsed.wait_for is None
    assert parsed.warnings == []


def test_parse_output_reports_malformed_and_unknown_blocks():
    parsed = parse_output("<ANSWER>{not json</ANSWER>\nprose")
    assert parsed.answer is None
    assert any("<ANSWER>" in w for w in parsed.warnings)

    unknown = parse_output('<ANSWER>{"outcome":"x","bogus":1}</ANSWER>')
    assert unknown.answer["outcome"] == "x"
    assert any("bogus" in w for w in unknown.warnings)


def test_parse_output_handles_duplicate_blocks():
    parsed = parse_output("<ANSWER>{\"outcome\":\"first\"}</ANSWER><ANSWER>{\"outcome\":\"second\"}</ANSWER>")
    assert parsed.answer["outcome"] == "first"
    assert any("duplicate" in w for w in parsed.warnings)


def test_result_card_normalises_fields_and_falls_back_to_report():
    parsed = parse_output(SAMPLE)
    card = parsed.result_card(title="Shopping")
    assert card["title"] == "Shopping"
    assert card["outcome"] == "The Flexispot E7 at $499 is the pick."
    assert card["numbers"][0]["value"] == "$499"
    assert card["list"][0]["text"] == "Flexispot E7"
    assert card["note"] == "Check stock before noon."
    assert card["artifacts"] == ["C:\\out\\report.pdf", "C:\\out\\grid.xlsx"]
    assert card["next_actions"][0] == "Email support about the warranty"

    # No ANSWER block: outcome falls back to the first prose line.
    bare = parse_output("Just a plain sentence.\nNo blocks here.")
    card2 = bare.result_card()
    assert card2["outcome"] == "Just a plain sentence."
    assert "numbers" not in card2


def test_result_card_wait_for_sets_waiting_and_prefills_outcome():
    parsed = parse_output(WAIT_SAMPLE)
    card = parsed.result_card()
    assert card["waiting"] is True
    assert card["wait_for"]["done_when_url_contains"] == "/signing/complete"
    assert card["outcome"] == "Waiting for you to sign the lease."


def test_record_output_writes_events_report_memory_and_finalizes(tmp_path):
    ws = JobWorkspace.create(tmp_path, "Pick a standing desk", job_id="desk1")
    ws.append_memory("- earlier note")

    parsed = record_output(ws, SAMPLE)
    assert parsed.answer is not None

    events = ws.read_events()
    outputs = [e for e in events if e["type"] == "agent_output"]
    assert len(outputs) == 1
    assert outputs[0]["data"]["answer"]["outcome"] == "The Flexispot E7 at $499 is the pick."
    assert any(e["type"] == "finalized" for e in events)

    report = ws.report_path.read_text(encoding="utf-8")
    assert "The Flexispot E7 at $499 is the pick" in report
    assert "Flexispot" in report

    memory = ws.memory_path.read_text(encoding="utf-8")
    assert "- earlier note" in memory
    assert "Shopping: receipts live in the Bills label" in memory

    # Finalize must preserve the recorded report instead of replacing it.
    ws.finalize("completed", "done")
    report2 = ws.report_path.read_text(encoding="utf-8")
    assert "The Flexispot E7 at $499 is the pick" in report2
    assert "Finalized" in report2
    assert "[completed]" in ws.work_index_path.read_text(encoding="utf-8")


def test_wait_for_persists_and_resumes_on_matching_url(tmp_path):
    ws = JobWorkspace.create(tmp_path, "Lease signing", job_id="lease1")
    record_output(ws, WAIT_SAMPLE)

    pending = waiting(ws)
    assert pending is not None
    assert pending["step"] == "Sign the lease"
    assert (ws.root / "waiting.json").is_file()
    assert "[waiting]" in ws.work_index_path.read_text(encoding="utf-8")
    assert not any(e["type"] == "finalized" for e in ws.read_events())

    assert resume_check(ws, "https://example.com/other") is False
    assert resume_check(ws, "https://example.com/lease/signing/complete") is True
    assert waiting(ws) is None
    assert not (ws.root / "waiting.json").exists()
    assert any(e["type"] == "resumed" for e in ws.read_events())


def test_plan_and_checkpoint_steps(tmp_path):
    ws = JobWorkspace.create(tmp_path, "Research rockets", job_id="rocket1")
    records = record_plan(ws, ["Find competitors", "Compare rockets", "Make the PDF"])
    assert [(r["step"], r["status"]) for r in records] == [
        (1, "in_progress"),
        (2, "pending"),
        (3, "pending"),
    ]
    record_checkpoint(ws, 1, "Found 4 competitors", status="completed")
    steps = ws.read_steps()
    assert steps[-1]["step"] == 1
    assert steps[-1]["status"] == "completed"
    assert all(s.get("data", {}).get("plan") is True for s in steps[:3])


def test_cli_job_commands(tmp_path, capsys, monkeypatch):
    import voxclick.cli as cli
    from voxclick.config import Config

    cfg = Config(provider="fake:demo", decider="fake")
    cfg.data_dir = str(tmp_path)
    monkeypatch.setattr(cli, "_config_from_args", lambda args: cfg)

    ws = JobWorkspace.create(tmp_path, "Cli job", job_id="cli1")
    assert cli.main(["job", "list", "--json"]) == 0
    listed = json.loads(capsys.readouterr().out)
    assert [j["id"] for j in listed["jobs"]] == ["cli1"]

    msg = tmp_path / "msg.md"
    msg.write_text(SAMPLE, encoding="utf-8")
    assert cli.main(["job", "record", "cli1", "--file", str(msg), "--json"]) == 0
    recorded = json.loads(capsys.readouterr().out)
    assert recorded["answer"]["outcome"] == "The Flexispot E7 at $499 is the pick."

    assert cli.main(["job", "show", "cli1", "--json"]) == 0
    shown = json.loads(capsys.readouterr().out)
    assert shown["waiting"] is None
    assert any(e["type"] == "agent_output" for e in shown["events"])

    assert cli.main(["job", "record", "cli1", "--text", WAIT_SAMPLE, "--json"]) == 0
    capsys.readouterr()
    assert cli.main(["job", "resume", "cli1", "--url", "https://example.com/lease/signing/complete", "--json"]) == 0
    resumed = json.loads(capsys.readouterr().out)
    assert resumed["resumed"] is True
    assert waiting(ws) is None


def test_cli_job_missing_workspace_errors(tmp_path, capsys, monkeypatch):
    import voxclick.cli as cli
    from voxclick.config import Config

    cfg = Config(provider="fake:demo", decider="fake")
    cfg.data_dir = str(tmp_path)
    monkeypatch.setattr(cli, "_config_from_args", lambda args: cfg)
    assert cli.main(["job", "show", "nope"]) == 2
    assert "no workspace" in capsys.readouterr().err
