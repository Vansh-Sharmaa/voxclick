from __future__ import annotations

import pytest

from voxclick.brain.prompt import system_prompt
from voxclick.config import ConfigError, load_config
from voxclick.tools.user_plugins import UserPluginManager, create_plugin_draft, read_plugin_meta


def test_voice_style_presets_validation_and_prompt(tmp_path):
    cfg_file = tmp_path / "c.toml"
    cfg_file.write_text("", encoding="utf-8")
    for style in ("", "conversation", "operator", "calm", "witty", "nixi"):
        cfg = load_config(path=cfg_file, overrides={"voice_profile": style})
        assert cfg.voice_profile == style

    with pytest.raises(ConfigError):
        load_config(path=cfg_file, overrides={"voice_profile": "invalid_style"})

    prompt_op = system_prompt("screen", voice_profile="operator")
    assert "Style (operator)" in prompt_op
    prompt_nixi = system_prompt("screen", voice_profile="nixi")
    assert "Style (nixi)" in prompt_nixi


def test_safe_plugin_draft_not_auto_enabled(tmp_path):
    draft = create_plugin_draft(tmp_path, "disk_check", "Check free disk space")
    assert draft.is_file()
    assert draft.parent.name == "drafts"
    meta = read_plugin_meta(draft)
    assert meta["name"] == "disk_check"
    assert "NotImplementedError" in draft.read_text(encoding="utf-8")

    # Manager should not auto-enable drafts
    mgr = UserPluginManager(directory=tmp_path)
    assert mgr.status() == []

    # Reserved tool name rejected
    with pytest.raises(ValueError, match="reserved"):
        create_plugin_draft(tmp_path, "web_search", "Override search")
