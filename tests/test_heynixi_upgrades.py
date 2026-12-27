"""Tests for HeyNixi/OpenSky-inspired upgrades: TargetWindowLock, llama_local, and support bundle."""

import asyncio
import zipfile
from pathlib import Path

import pytest

from voxclick.config import Config
from voxclick.dictation import DictationError, TargetWindowLock, paste_text
from voxclick.privacy_center import export_support_bundle
from voxclick.providers.llama_local import HardwareProfile, LlamaServerManager, recommend_model


def test_target_window_lock_fail_closed(tmp_path):
    cfg = Config(data_dir=str(tmp_path))
    lock = TargetWindowLock(hwnd=12345, title="Notepad")
    assert lock.verify(12345) is True
    assert lock.verify(99999) is False

    class SwitchedLock(TargetWindowLock):
        def verify(self, current_hwnd=None) -> bool:
            return False

    with pytest.raises(DictationError, match="target window changed"):
        asyncio.run(paste_text(cfg, "hello", live=True, expected_lock=SwitchedLock(12345, "Notepad")))


def test_recommend_model_tiers():
    low = HardwareProfile(ram_gb=4.0, gpu_name="CPU", vram_gb=0.0, vulkan_available=False)
    mid = HardwareProfile(ram_gb=16.0, gpu_name="Radeon RX", vram_gb=4.0, vulkan_available=True)
    assert recommend_model(low).id == "qwen3.5-0.8b-q4"
    assert recommend_model(mid).id == "qwen3.5-4b-q4"


def test_llama_server_build_command_vulkan_and_cpu(tmp_path):
    rt = tmp_path / "llama"
    rt.mkdir()
    exe = rt / ("llama-server.exe" if __import__("platform").system() == "Windows" else "llama-server")
    exe.write_bytes(b"")
    model = tmp_path / "model.gguf"
    model.write_bytes(b"")

    mgr = LlamaServerManager(tmp_path, runtime_dir=rt, port=8099)
    cpu_cmd = mgr.build_command(model)
    assert cpu_cmd[cpu_cmd.index("--n-gpu-layers") + 1] == "0"

    (rt / "ggml-vulkan.dll").write_bytes(b"")
    gpu_cmd = mgr.build_command(model)
    assert gpu_cmd[gpu_cmd.index("--n-gpu-layers") + 1] == "-1"


def test_export_support_bundle_redacts_secrets(tmp_path):
    data_dir = tmp_path / "data"
    logs_dir = data_dir / "logs"
    logs_dir.mkdir(parents=True)
    (logs_dir / "voxclick.log").write_text("auth Bearer sk-secret-1234567890abcdef failed\n", encoding="utf-8")

    cfg = Config(data_dir=str(data_dir))
    zip_path = export_support_bundle(cfg, tmp_path / "support.zip")
    assert zip_path.is_file()
    with zipfile.ZipFile(zip_path) as zf:
        names = set(zf.namelist())
        assert {"privacy_report.json", "system_info.json", "logs_redacted.txt"} <= names
        log_text = zf.read("logs_redacted.txt").decode("utf-8")
        assert "sk-secret-1234567890abcdef" not in log_text


def test_llama_local_provider_registry():
    from voxclick.providers import get_provider

    p = get_provider("llama-local:qwen3.5-2b-q4")
    assert p.model == "qwen3.5-2b-q4"
    assert p.base_url.endswith("/v1")
    p_default = get_provider("llama-local:")
    assert p_default.model
