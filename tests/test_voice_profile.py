"""Spoken-reply conversation profile: short, plain say lines that speak cleanly."""

import pytest

from freefall.brain.loop import BrainConfig
from freefall.brain.prompt import CONVERSATION_VOICE_PROMPT, system_prompt
from freefall.cli import build_parser
from freefall.config import ConfigError, load_config


def test_default_prompt_has_no_conversation_hint():
    prompt = system_prompt("pixels")
    assert CONVERSATION_VOICE_PROMPT not in prompt
    assert "Conversation voice" not in prompt


def test_conversation_profile_adds_hint_to_normal_prompt():
    prompt = system_prompt("pixels", voice_profile="conversation")
    assert CONVERSATION_VOICE_PROMPT in prompt
    assert "say" in prompt
    # The command grammar and its English command words stay untouched.
    assert 'say "short reply"' in prompt
    assert prompt.startswith("You are Freefall")


def test_conversation_profile_adds_hint_to_guide_prompt():
    prompt = system_prompt("pixels", guide=True, voice_profile="conversation")
    assert CONVERSATION_VOICE_PROMPT in prompt
    assert prompt.startswith("You are Freefall in Guide mode")


@pytest.mark.parametrize("profile", ["", "nonsense", "CONVERSATION "])
def test_unknown_profile_does_not_change_prompt(profile):
    assert system_prompt("pixels", voice_profile=profile) == system_prompt("pixels")


def test_config_defaults_and_env(tmp_path, monkeypatch):
    monkeypatch.delenv("FREEFALL_VOICE_PROFILE", raising=False)
    empty = tmp_path / "empty.toml"
    empty.write_text("", encoding="utf-8")
    assert load_config(empty).voice_profile == ""

    monkeypatch.setenv("FREEFALL_VOICE_PROFILE", "conversation")
    assert load_config(empty).voice_profile == "conversation"


def test_config_rejects_unknown_profile(tmp_path):
    bad = tmp_path / "bad.toml"
    bad.write_text('voice_profile = "poetry"\n', encoding="utf-8")
    with pytest.raises(ConfigError, match="voice_profile"):
        load_config(bad)


def test_cli_voice_profile_flag(tmp_path):
    cfg_path = tmp_path / "empty.toml"
    cfg_path.write_text("", encoding="utf-8")
    parser = build_parser()

    args = parser.parse_args(["serve", "--config", str(cfg_path), "--voice-profile", "conversation"])
    from freefall.cli import _config_from_args

    assert _config_from_args(args).voice_profile == "conversation"

    args = parser.parse_args(["run", "--config", str(cfg_path)])
    assert _config_from_args(args).voice_profile == ""


def test_brain_config_carries_profile():
    assert BrainConfig().voice_profile == ""
    assert BrainConfig(voice_profile="conversation").voice_profile == "conversation"
