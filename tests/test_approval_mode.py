"""Approval presets: smart (default), every, never.

- smart: the existing behaviour, ask only before risky actions.
- every: ask before every action that changes something (click, type, press,
  drag, open, hold/release mouse), without spending a decider call.
- never: no prompts (like confirmations off); deny rules and quit/close
  shortcuts still apply.
"""

import asyncio

import pytest

from brain_host import as_brain_host
from freefall.cli import build_parser
from freefall.commands import parse_line
from freefall.config import ConfigError, load_config
from freefall.decide.fake import FakeDecider
from freefall.safety.gate import SafetyGate


@pytest.fixture(autouse=True)
def _mac(monkeypatch):
    as_brain_host(monkeypatch, "macos")


def _verdict(cmd, *, approval="smart", risk=0, confirmations=True, live=False):
    decider = FakeDecider({"risk": risk})
    gate = SafetyGate(
        decider,
        platform="macos",
        approval_mode=approval,
        confirmations=confirmations,
        live=live,
        confirm=lambda c, v: _true(),
    )
    return asyncio.run(gate.check(parse_line(cmd))), decider


async def _true():
    return True


def test_smart_default_allows_a_low_risk_click():
    v, _ = _verdict("click 10 10", approval="smart", risk=0)
    assert v.action == "allow"


@pytest.mark.parametrize(
    "cmd",
    ["click 10 10", 'type "hello"', "press return", "drag 1 1 2 2", 'open "Notes"', "hold mouse", "release mouse"],
)
def test_every_asks_before_actions_without_calling_the_decider(cmd):
    v, decider = _verdict(cmd, approval="every", risk=0)
    assert v.action == "confirm"
    assert v.reason == "approval mode: ask for every action"
    assert not decider.calls


@pytest.mark.parametrize("cmd", ["move 10 10", "scroll 10 10 0 -120", "wait 10", 'say "hi"', 'done "ok"'])
def test_every_still_allows_reads_and_waits(cmd):
    v, decider = _verdict(cmd, approval="every", risk=0)
    assert v.action == "allow"
    assert not decider.calls


def test_every_keeps_deny_rules():
    v, _ = _verdict('type "rm -rf /"', approval="every")
    assert v.action == "deny"


def test_every_asks_for_quit_shortcuts_too():
    v, decider = _verdict("press cmd+q", approval="every")
    assert v.action == "confirm"
    assert not decider.calls


def test_every_in_live_mode_goes_through_the_confirm_callback():
    called = []

    async def confirm(cmd, verdict):
        called.append(verdict.reason)
        return True

    gate = SafetyGate(
        FakeDecider({"risk": 0}), platform="macos", approval_mode="every", live=True, confirm=confirm
    )
    v = asyncio.run(gate.check(parse_line("click 10 10")))
    assert v.action == "allow" and "confirmed by user" in v.reason
    assert called == ["approval mode: ask for every action"]


def test_never_allows_high_risk_actions_without_asking():
    v, _ = _verdict("click 10 10", approval="never", risk=1.0)
    assert v.action == "allow"


def test_never_still_denies_dangerous_text_and_quit_shortcuts():
    v, _ = _verdict('type "rm -rf /"', approval="never")
    assert v.action == "deny"
    v, _ = _verdict("press cmd+q", approval="never", risk=0)
    assert v.action == "confirm" and v.reason.startswith("quits or closes:")


def test_unknown_approval_mode_falls_back_to_smart():
    gate = SafetyGate(FakeDecider({"risk": 0}), platform="macos", approval_mode="bogus")
    assert gate.approval_mode == "smart"


def test_config_reads_and_validates_approval_mode(tmp_path, monkeypatch):
    monkeypatch.setenv("FREEFALL_APPROVAL_MODE", "every")
    assert load_config(None).approval_mode == "every"
    monkeypatch.setenv("FREEFALL_APPROVAL_MODE", "sometimes")
    with pytest.raises(ConfigError):
        load_config(None)
    monkeypatch.delenv("FREEFALL_APPROVAL_MODE")
    assert load_config(None).approval_mode == "smart"
    p = tmp_path / "config.toml"
    p.write_text('approval_mode = "never"\n', encoding="utf-8")
    assert load_config(p).approval_mode == "never"


def test_working_directory_config_may_not_weaken_approval_mode(monkeypatch, tmp_path):
    from freefall.config import CWD_CONFIG_UNTRUSTED

    assert "approval_mode" in CWD_CONFIG_UNTRUSTED


def test_cli_accepts_the_approval_flag():
    args = build_parser().parse_args(["run", "--text", "hi", "--approval", "every"])
    assert args.approval == "every"
    args = build_parser().parse_args(["serve", "--approval", "never"])
    assert args.approval == "never"
    with pytest.raises(SystemExit):
        build_parser().parse_args(["run", "--approval", "sometimes"])
