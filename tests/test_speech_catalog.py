"""User speech-model catalog: extra pinned models, strict validation, CLI listing."""

from __future__ import annotations

import json
from pathlib import Path

import pytest

from voxclick.audio import local_speech
from voxclick.cli import main


@pytest.fixture
def catalog_root(monkeypatch, tmp_path):
    root = tmp_path / "models"
    root.mkdir()
    monkeypatch.setenv("VOXCLICK_MODELS_DIR", str(root))
    monkeypatch.setattr(local_speech, "python_supported", lambda: True)
    monkeypatch.setattr(local_speech, "runtime_available", lambda: True)
    yield root
    local_speech.load_custom_models(root / "missing.json")


def valid_entry(**overrides):
    entry = {
        "folder": "whisper-base-custom",
        "repo": "org/whisper-base-onnx",
        "revision": "a" * 40,
        "kind": "whisper",
        "variant": "quantized",
        "languages": ["en", "hi"],
        "files": {
            "config.json": {"remote": "config.json", "size": 10, "sha256": "b" * 64},
            "model.onnx": {"remote": "onnx/model.onnx", "size": 5000, "sha256": "c" * 64},
        },
    }
    entry.update(overrides)
    return entry


def write_catalog(root: Path, models: dict) -> None:
    (root / local_speech.CATALOG_FILE).write_text(json.dumps({"models": models}), encoding="utf-8")


def test_custom_catalog_model_is_listed_and_usable(catalog_root, capsys):
    write_catalog(catalog_root, {"whisper:base-custom": valid_entry()})
    local_speech.ensure_catalog()
    assert local_speech.is_local("whisper:base-custom")
    assert local_speech.model_dir("whisper:base-custom").name == "whisper-base-custom"
    catalog = {item["spec"]: item for item in local_speech.catalog()}
    assert catalog["whisper:base-custom"]["builtin"] is False
    assert catalog["whisper:base-custom"]["languages"] == ["en", "hi"]
    assert catalog["parakeet:v3"]["builtin"] is True

    assert main(["speech-model", "catalog", "--json"]) == 0
    payload = json.loads(capsys.readouterr().out)
    assert any(m["spec"] == "whisper:base-custom" for m in payload["models"])


def test_custom_catalog_rejects_unsafe_or_unpinned_entries(catalog_root):
    bad_entries = [
        ("whisper:bad-rev", valid_entry(revision="abc123")),
        ("whisper:bad-folder", valid_entry(folder="../escape")),
        ("whisper:bad-remote", valid_entry(files={"x.onnx": {"remote": "../x.onnx", "size": 1, "sha256": "a" * 64}})),
        ("whisper:bad-hash", valid_entry(files={"x.onnx": {"remote": "x.onnx", "size": 1, "sha256": "abc"}})),
        ("whisper:bad-size", valid_entry(files={"x.onnx": {"remote": "x.onnx", "size": 0, "sha256": "a" * 64}})),
        ("parakeet:v3", valid_entry()),  # cannot replace a built-in
        ("whisper:dupe-folder", valid_entry(folder="whisper-small-quantized")),
    ]
    for spec, entry in bad_entries:
        write_catalog(catalog_root, {spec: entry})
        with pytest.raises(local_speech.LocalSpeechError):
            local_speech.load_custom_models(catalog_root / local_speech.CATALOG_FILE)
        assert spec not in local_speech.MODELS or spec in local_speech._BUILTIN_SPECS


def test_bad_catalog_is_reported_by_the_command(catalog_root, capsys):
    write_catalog(catalog_root, {"parakeet:v3": valid_entry()})
    assert main(["speech-model", "status"]) == 1
    out = capsys.readouterr().out
    assert out.startswith("error ") and "cannot replace built-in" in out
