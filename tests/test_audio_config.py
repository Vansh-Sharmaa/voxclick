"""configs/audio.json is the one table for VAD and early-intent defaults.

The values used to be literals in config.py, audio/vad.py and audio/voice.py.
They now live in configs/audio.json, and every reader (Config(), EnergyVAD,
VoicePipeline) must agree with the file, while a TOML file, VOXCLICK_* env
var or override still wins over it.
"""

from __future__ import annotations

import json
from pathlib import Path

import pytest

from voxclick import config as config_mod
from voxclick.audio.vad import EnergyVAD
from voxclick.audio.voice import VoicePipeline
from voxclick.config import Config, ConfigError, load_config

AUDIO_FILE = Path(__file__).resolve().parents[1] / "configs" / "audio.json"

# The eleven parameters moved out of config.py (Task A1).
AUDIO_KEYS = (
    "voice_act_threshold",
    "voice_min_words",
    "vad_margin_db",
    "vad_min_db",
    "vad_start_ms",
    "vad_hangover_ms",
    "vad_noise_escape_ms",
    "vad_noise_escape_db",
    "vad_noise_steady_db",
    "vad_max_utterance_s",
    "stt_early",
)


def test_the_file_holds_every_audio_parameter():
    data = json.loads(AUDIO_FILE.read_text(encoding="utf-8"))
    assert set(AUDIO_KEYS) <= set(data), sorted(set(AUDIO_KEYS) - set(data))


def test_config_defaults_come_from_the_file():
    data = json.loads(AUDIO_FILE.read_text(encoding="utf-8"))
    cfg = Config()
    for key in AUDIO_KEYS:
        assert getattr(cfg, key) == data[key], key


def test_vad_and_voice_pipeline_read_the_same_table():
    cfg = Config()
    vad = EnergyVAD()
    assert vad.margin_db == cfg.vad_margin_db
    assert vad.min_db == cfg.vad_min_db
    assert vad.start_ms == cfg.vad_start_ms
    assert vad.hangover_ms == cfg.vad_hangover_ms
    assert vad.noise_escape_ms == cfg.vad_noise_escape_ms
    assert vad.noise_escape_db == cfg.vad_noise_escape_db
    assert vad.noise_steady_db == cfg.vad_noise_steady_db
    assert vad.max_utterance_s == cfg.vad_max_utterance_s

    pipe = VoicePipeline(stt=None, decider=None)  # type: ignore[arg-type]
    assert pipe.act_threshold == cfg.voice_act_threshold
    assert pipe.min_words_for_intent == cfg.voice_min_words
    assert pipe.vad_margin_db == cfg.vad_margin_db
    assert pipe.vad_hangover_ms == cfg.vad_hangover_ms


def test_a_config_file_still_wins_over_audio_json(tmp_path):
    toml = tmp_path / "config.toml"
    toml.write_text('vad_hangover_ms = 250\nstt_early = "off"\n', encoding="utf-8")
    cfg = load_config(toml)
    assert cfg.vad_hangover_ms == 250
    assert cfg.stt_early == "off"


def test_an_env_var_still_wins_over_audio_json(monkeypatch):
    monkeypatch.setenv("VOXCLICK_VAD_MARGIN_DB", "9.5")
    assert load_config(overrides={}).vad_margin_db == 9.5


def test_an_unknown_stt_early_in_the_file_is_a_config_error(tmp_path, monkeypatch):
    bad = tmp_path / "audio.json"
    bad.write_text(json.dumps({"stt_early": "sometimes"}), encoding="utf-8")
    monkeypatch.setattr(config_mod, "AUDIO_CONFIG_FILE", bad)
    monkeypatch.setattr(config_mod, "_AUDIO_CONFIG", None)
    try:
        with pytest.raises(ConfigError, match="stt_early must be auto, on or off"):
            load_config(overrides={})
    finally:
        monkeypatch.setattr(config_mod, "_AUDIO_CONFIG", None)
