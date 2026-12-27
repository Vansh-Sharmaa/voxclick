"""Hardware-aware local LLM/VLM model picker and auto-managed llama-server
runtime (Vulkan GPU via ggml-vulkan.dll with CPU fallback).
"""

from __future__ import annotations

import json
import os
import platform
import shutil
import subprocess
import urllib.request
from contextlib import suppress
from dataclasses import dataclass
from pathlib import Path
from typing import Any


@dataclass(frozen=True)
class LocalModelSpec:
    id: str
    name: str
    hf_repo: str
    filename: str
    min_ram_gb: float
    min_vram_gb: float
    vision: bool = False
    size_mb: int = 0


RECOMMENDED_MODELS: tuple[LocalModelSpec, ...] = (
    LocalModelSpec(
        id="qwen3.5-0.8b-q4",
        name="Qwen 3.5 0.8B (Fast, CPU/4GB+ RAM)",
        hf_repo="Qwen/Qwen3.5-0.8B-GGUF",
        filename="Qwen3.5-0.8B-Q4_K_M.gguf",
        min_ram_gb=4.0,
        min_vram_gb=0.0,
        vision=False,
        size_mb=550,
    ),
    LocalModelSpec(
        id="qwen3.5-2b-q4",
        name="Qwen 3.5 2B (Balanced, 8GB+ RAM / 2GB+ VRAM)",
        hf_repo="Qwen/Qwen3.5-2B-GGUF",
        filename="Qwen3.5-2B-Q4_K_M.gguf",
        min_ram_gb=8.0,
        min_vram_gb=2.0,
        vision=False,
        size_mb=1350,
    ),
    LocalModelSpec(
        id="qwen3.5-4b-q4",
        name="Qwen 3.5 4B (High Quality, 16GB+ RAM / 4GB+ VRAM)",
        hf_repo="Qwen/Qwen3.5-4B-GGUF",
        filename="Qwen3.5-4B-Q4_K_M.gguf",
        min_ram_gb=16.0,
        min_vram_gb=4.0,
        vision=False,
        size_mb=2700,
    ),
)


@dataclass(frozen=True)
class HardwareProfile:
    ram_gb: float
    gpu_name: str
    vram_gb: float
    vulkan_available: bool


def detect_hardware(llama_dir: Path | None = None) -> HardwareProfile:
    """Detect system RAM, primary GPU, VRAM, and Vulkan support without CUDA dependency."""
    ram_gb = 8.0
    try:
        if platform.system() == "Windows":
            import ctypes

            class MEMORYSTATUSEX(ctypes.Structure):
                _fields_ = [
                    ("dwLength", ctypes.c_ulong),
                    ("dwMemoryLoad", ctypes.c_ulong),
                    ("ullTotalPhys", ctypes.c_ulonglong),
                    ("ullAvailPhys", ctypes.c_ulonglong),
                    ("ullTotalPageFile", ctypes.c_ulonglong),
                    ("ullAvailPageFile", ctypes.c_ulonglong),
                    ("ullTotalVirtual", ctypes.c_ulonglong),
                    ("ullAvailVirtual", ctypes.c_ulonglong),
                    ("ullAvailExtendedVirtual", ctypes.c_ulonglong),
                ]

            stat = MEMORYSTATUSEX(dwLength=ctypes.sizeof(MEMORYSTATUSEX))
            if ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(stat)):
                ram_gb = round(stat.ullTotalPhys / (1024**3), 1)
    except Exception:
        pass

    gpu_name = "CPU"
    vram_gb = 0.0
    if platform.system() == "Windows":
        try:
            ps = (
                "Get-CimInstance Win32_VideoController | "
                "Select-Object -First 1 Name,AdapterRAM | ConvertTo-Json -Compress"
            )
            res = subprocess.run(
                ["powershell", "-NoProfile", "-Command", ps],
                capture_output=True,
                text=True,
                timeout=4,
            )
            if res.returncode == 0 and res.stdout.strip():
                info = json.loads(res.stdout.strip())
                gpu_name = str(info.get("Name") or "CPU")
                raw_ram = info.get("AdapterRAM") or 0
                if isinstance(raw_ram, (int, float)) and raw_ram > 0:
                    vram_gb = round(raw_ram / (1024**3), 1)
        except Exception:
            pass

    vulkan_dll = (llama_dir / "ggml-vulkan.dll").is_file() if llama_dir else False
    return HardwareProfile(
        ram_gb=ram_gb,
        gpu_name=gpu_name,
        vram_gb=vram_gb,
        vulkan_available=vulkan_dll or ("NVIDIA" in gpu_name.upper() or "AMD" in gpu_name.upper() or "RADEON" in gpu_name.upper() or "INTEL" in gpu_name.upper()),
    )


def recommend_model(hw: HardwareProfile) -> LocalModelSpec:
    """Pick the best local model tier for the detected hardware."""
    for spec in reversed(RECOMMENDED_MODELS):
        if hw.ram_gb >= spec.min_ram_gb and (not hw.vulkan_available or hw.vram_gb >= spec.min_vram_gb or hw.ram_gb >= spec.min_ram_gb + 4):
            return spec
    return RECOMMENDED_MODELS[0]


class LlamaServerManager:
    """Auto-manages a local llama-server.exe process (Vulkan GPU + CPU fallback)."""

    def __init__(self, models_dir: Path, runtime_dir: Path | None = None, port: int = 8089):
        self.models_dir = Path(models_dir)
        self.runtime_dir = Path(runtime_dir) if runtime_dir else self._discover_runtime_dir()
        self.port = int(port)
        self._proc: subprocess.Popen[bytes] | None = None

    @staticmethod
    def _discover_runtime_dir() -> Path:
        env = os.environ.get("VOXCLICK_LLAMA_DIR", "").strip()
        if env:
            return Path(env)
        exe = shutil.which("llama-server")
        if exe:
            return Path(exe).parent
        return Path.home() / ".voxclick" / "runtime" / "llama"

    def server_executable(self) -> Path | None:
        exe = self.runtime_dir / ("llama-server.exe" if platform.system() == "Windows" else "llama-server")
        return exe if exe.is_file() else None

    def endpoint_url(self) -> str:
        return f"http://127.0.0.1:{self.port}/v1"

    def model_path(self, spec: LocalModelSpec) -> Path:
        return self.models_dir / spec.filename

    def download_model(self, spec: LocalModelSpec, *, timeout_s: float = 120.0) -> Path:
        self.models_dir.mkdir(parents=True, exist_ok=True)
        dest = self.model_path(spec)
        if dest.is_file() and dest.stat().st_size > 0:
            return dest
        url = f"https://huggingface.co/{spec.hf_repo}/resolve/main/{spec.filename}"
        tmp = dest.with_suffix(".part")
        with urllib.request.urlopen(url, timeout=timeout_s) as resp, open(tmp, "wb") as out:
            shutil.copyfileobj(resp, out)
        os.replace(tmp, dest)
        return dest

    def build_command(self, model_file: Path, *, gpu_layers: int = -1, ctx_size: int = 4096) -> list[str]:
        exe = self.server_executable()
        if exe is None:
            raise FileNotFoundError(f"llama-server not found in {self.runtime_dir}")
        has_vulkan = (self.runtime_dir / "ggml-vulkan.dll").is_file()
        ngl = str(gpu_layers if has_vulkan else 0)
        return [
            str(exe),
            "--model",
            str(model_file),
            "--host",
            "127.0.0.1",
            "--port",
            str(self.port),
            "--ctx-size",
            str(ctx_size),
            "--n-gpu-layers",
            ngl,
        ]

    def start(self, model_file: Path, *, gpu_layers: int = -1, ctx_size: int = 4096) -> subprocess.Popen[bytes]:
        if self._proc and self._proc.poll() is None:
            return self._proc
        cmd = self.build_command(model_file, gpu_layers=gpu_layers, ctx_size=ctx_size)
        self._proc = subprocess.Popen(
            cmd,
            cwd=str(self.runtime_dir),
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        return self._proc

    def stop(self) -> None:
        if self._proc and self._proc.poll() is None:
            self._proc.terminate()
            try:
                self._proc.wait(timeout=3)
            except Exception:
                self._proc.kill()
                with suppress(Exception):
                    self._proc.wait(timeout=2)
        self._proc = None


def create(model: str, config: Any) -> Any:
    """Create an OpenAI-compatible provider targeting the local llama-server endpoint."""
    from .openai_compatible import OpenAICompatibleProvider

    chosen = (model or "").strip() or recommend_model(detect_hardware()).id
    base = ""
    if config is not None and hasattr(config, "base_url"):
        base = config.base_url("llama-local") or ""
    if not base:
        data_dir = Path(getattr(config, "data_dir", "") or (Path.home() / ".voxclick"))
        base = LlamaServerManager(data_dir / "models").endpoint_url()
    return OpenAICompatibleProvider(chosen, api_key="local", base_url=base, vendor="llama-local")
