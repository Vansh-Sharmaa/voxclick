"""VoxClick identity: folders and environment use the VoxClick name."""

from voxclick import config, identity


def _home(tmp_path, monkeypatch):
    monkeypatch.setenv("HOME", str(tmp_path))
    monkeypatch.setenv("USERPROFILE", str(tmp_path))
    return tmp_path


def test_data_dir_uses_voxclick_folder(tmp_path, monkeypatch):
    home = _home(tmp_path, monkeypatch)
    assert identity.data_dir() == home / ".voxclick"


def test_config_dir_uses_voxclick_folder(tmp_path, monkeypatch):
    home = _home(tmp_path, monkeypatch)
    assert identity.config_dir() == home / ".config" / "voxclick"


def test_env_reads_voxclick_prefix(monkeypatch):
    monkeypatch.setenv("VOXCLICK_TEST_KEY", "current")
    assert identity.env("TEST_KEY") == "current"
    monkeypatch.delenv("VOXCLICK_TEST_KEY")
    assert identity.env("TEST_KEY", "fallback") == "fallback"


def test_config_env_prefix(monkeypatch, tmp_path):
    monkeypatch.setattr(config, "CONFIG_PATHS", [tmp_path / "absent.toml"])
    monkeypatch.delenv("VOXCLICK_MAX_TURNS", raising=False)
    monkeypatch.setenv("VOXCLICK_MAX_TURNS", "11")
    assert config.load_config().max_turns == 11


def test_default_data_dir_is_voxclick(tmp_path, monkeypatch):
    home = _home(tmp_path, monkeypatch)
    assert config._default_data_dir() == str(home / ".voxclick")
