"""A key saved in the GUI applies to the running brain (Session.call("set_key")).

The GUI tests the key, stores it in Windows Credential Manager, then hands it
to the running brain over the local control channel so the next task uses it
with no restart. Only a known key env var is accepted, and the value is never
echoed back.
"""

from __future__ import annotations

import asyncio
import json
import os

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


def test_a_known_key_is_applied_to_the_running_brain(tmp_path, monkeypatch):
    monkeypatch.delenv("OPENROUTER_API_KEY", raising=False)
    s = make_session(tmp_path)
    try:
        out = asyncio.run(s.call("set_key", env="OPENROUTER_API_KEY", value="sk-test-123"))
        assert out == {"env": "OPENROUTER_API_KEY", "applied": True}
        assert os.environ["OPENROUTER_API_KEY"] == "sk-test-123"
        assert s.cfg.api_key("openrouter") == "sk-test-123"
    finally:
        asyncio.run(s.close())


def test_the_value_is_never_echoed_back(tmp_path, monkeypatch):
    monkeypatch.delenv("OPENAI_API_KEY", raising=False)
    s = make_session(tmp_path)
    try:
        out = asyncio.run(s.call("set_key", env="OPENAI_API_KEY", value="sk-secret-value"))
        assert "sk-secret-value" not in json.dumps(out)
    finally:
        asyncio.run(s.close())


def test_an_unknown_env_name_is_refused(tmp_path):
    s = make_session(tmp_path)
    try:
        with pytest.raises(ValueError, match="unknown key name"):
            asyncio.run(s.call("set_key", env="PATH", value="x"))
    finally:
        asyncio.run(s.close())


def test_a_blank_key_is_refused(tmp_path):
    s = make_session(tmp_path)
    try:
        with pytest.raises(ValueError, match="needs a value"):
            asyncio.run(s.call("set_key", env="OPENROUTER_API_KEY", value="   "))
    finally:
        asyncio.run(s.close())


def test_opencode_key_can_be_applied_to_the_running_brain(tmp_path, monkeypatch):
    monkeypatch.delenv("OPENCODE_API_KEY", raising=False)
    s = make_session(tmp_path)
    try:
        out = asyncio.run(s.call("set_key", env="OPENCODE_API_KEY", value="oc-test-123"))
        assert out == {"env": "OPENCODE_API_KEY", "applied": True}
        assert s.cfg.api_key("opencode") == "oc-test-123"
        assert s.cfg.api_key("opencode-zen") == "oc-test-123"
    finally:
        asyncio.run(s.close())


def test_set_provider_applies_a_base_url_to_the_running_brain(tmp_path, monkeypatch):
    monkeypatch.setenv("VOXCLICK_OPENCODE_BASE_URL", "https://old.example/v1")
    monkeypatch.setenv("OPENCODE_API_KEY", "oc-test-123")
    s = make_session(tmp_path)
    try:
        out = asyncio.run(s.call("set_provider", provider="opencode:mimo-v2.6-flash-free", base_url="https://new.example/v1/"))
        assert out["applied"] is True and out["provider"] == "opencode:mimo-v2.6-flash-free"
        assert os.environ["VOXCLICK_OPENCODE_BASE_URL"] == "https://new.example/v1"
        assert s.cfg.provider == "opencode:mimo-v2.6-flash-free"
        assert s.cfg.base_url("opencode") == "https://new.example/v1"
        with pytest.raises(ValueError, match="http"):
            asyncio.run(s.call("set_provider", provider="opencode:mimo-v2.6-flash-free", base_url="file:///tmp/x"))
    finally:
        asyncio.run(s.close())


def test_set_provider_with_empty_base_url_clears_custom_override(tmp_path, monkeypatch):
    monkeypatch.setenv("VOXCLICK_OPENCODE_BASE_URL", "https://custom.example/v1")
    monkeypatch.setenv("OPENCODE_API_KEY", "oc-test-123")
    from voxclick import provider_catalog

    s = make_session(tmp_path)
    try:
        out = asyncio.run(s.call("set_provider", provider="opencode:mimo-v2.6-flash-free", base_url=""))
        assert out == {"provider": "opencode:mimo-v2.6-flash-free", "base_url": "", "applied": True}
        assert "VOXCLICK_OPENCODE_BASE_URL" not in os.environ
        assert s.cfg.base_url("opencode") == provider_catalog.provider("opencode")["base_url"]
    finally:
        asyncio.run(s.close())
