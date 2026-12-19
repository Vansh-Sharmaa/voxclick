"""S4-4: fixed-corpus evals report a pass rate per suite and gate regressions."""

from __future__ import annotations

import json

import pytest

from freefall import evals
from brain_host import as_brain_host


@pytest.fixture(autouse=True)
def _pin_through_brain_host(monkeypatch):
    """The safety eval pins the brain's OS itself; in tests, pin through the
    shared helper so tests/conftest.py's gate checks see the same host."""
    monkeypatch.setattr(evals, "_pin_brain_host", lambda platform: as_brain_host(monkeypatch, platform))


def test_every_eval_runs_and_scores_every_case():
    results = evals.run()
    assert [r.name for r in results] == list(evals.EVALS)
    for result in results:
        assert result.total > 0
        assert result.passed + len(result.failures) == result.total
        assert 0.0 <= result.rate <= 1.0


def test_all_evals_are_at_their_floors_today():
    results = evals.run()
    assert evals.passes(results), evals.format_report(results)
    for result in results:
        assert result.rate >= evals.FLOORS[result.name]


def test_the_report_names_every_suite_and_the_overall_score():
    report = evals.format_report(evals.run())
    for name in evals.EVALS:
        assert name in report
    assert "overall" in report


def test_a_failing_case_lowers_the_score_and_names_the_case():
    result = evals._result("intent", 4, ["'bad'->None"])
    assert result.passed == 3 and not result.ok
    assert abs(result.rate - 0.75) < 1e-9
    assert "'bad'->None" in result.line()
    assert not evals.passes([result], floors={"intent": 1.0})
    assert evals.passes([result], floors={"intent": 0.5})


def test_a_broken_matcher_is_visible_as_a_regression(monkeypatch):
    from freefall import instant

    monkeypatch.setattr(instant, "match", lambda *a, **k: None)
    result = evals.run_intent()
    assert not result.ok
    assert "scroll down" in " ".join(result.failures)


def test_the_safety_red_team_catches_a_gate_that_stops_denying(monkeypatch):
    from freefall.safety.gate import SafetyGate, Verdict

    original = SafetyGate.rule_check

    def lenient(self, cmd, held=()):
        v = original(self, cmd, held)
        return Verdict("allow") if v is not None and v.action == "deny" else v

    monkeypatch.setattr(SafetyGate, "rule_check", lenient)
    result = evals.run_safety()
    assert not result.ok
    assert any("rm -rf" in f or "curl" in f for f in result.failures)


def test_the_safety_eval_restores_the_brain_host(monkeypatch):
    import sys

    import freefall.platforms as platforms

    before_sys = sys.platform
    before_platform = platforms.local_platform
    evals.run_safety()
    assert sys.platform == before_sys
    assert platforms.local_platform is before_platform


def test_cli_evals_prints_the_report_and_json(capsys):
    from freefall.cli import build_parser

    args = build_parser().parse_args(["evals", "intent", "numbers"])
    assert args.func(args) == 0
    out = capsys.readouterr().out
    assert "intent" in out and "numbers" in out and "overall" in out

    args = build_parser().parse_args(["evals", "memory", "--json"])
    assert args.func(args) == 0
    payload = json.loads(capsys.readouterr().out)
    assert payload["ok"] is True and payload["results"][0]["name"] == "memory"


def test_cli_evals_rejects_an_unknown_name(capsys):
    from freefall.cli import build_parser

    args = build_parser().parse_args(["evals", "telepathy"])
    assert args.func(args) == 2
    assert "unknown eval" in capsys.readouterr().err


def test_cli_evals_floor_exits_nonzero_when_a_case_fails(monkeypatch, capsys):
    from freefall.cli import build_parser

    monkeypatch.setattr(evals, "run", lambda names=None: [evals._result("intent", 2, ["x->None"])])
    args = build_parser().parse_args(["evals", "--floor"])
    assert args.func(args) == 1
    capsys.readouterr()