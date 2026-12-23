"""Reproducible local STT benchmark: NVIDIA Parakeet TDT 0.6B v3 vs Whisper.

Verifies language coverage first (Hindi/Hinglish must stay on Whisper),
records model manifest sizes, licenses, and SHA-256 hashes from
``voxclick.audio.local_speech.MODELS``, and—when ``onnx_asr`` and cached
models are present locally—measures RTF, latency, peak RSS, and accuracy
without downloading large models automatically.
"""

from __future__ import annotations

import argparse
import json
import sys
import time
import tracemalloc
import wave
from pathlib import Path

from voxclick.audio import local_speech

PARAKEET_EU_LANGUAGES = frozenset(
    {
        "bg", "hr", "cs", "da", "nl", "en", "et", "fi", "fr", "de", "el", "hu",
        "it", "lv", "lt", "mt", "pl", "pt", "ro", "sk", "sl", "es", "sv", "ru", "uk",
    }
)


def language_routing(lang: str) -> str:
    code = (lang or "").strip().lower().split("-", 1)[0]
    if code in ("hi", "hinglish", "bn", "ta", "te", "mr", "gu", "kn", "ml", "pa", "ur"):
        return "whisper"
    if code in PARAKEET_EU_LANGUAGES:
        return "parakeet-candidate"
    return "whisper"


def manifest_report() -> dict[str, dict]:
    out: dict[str, dict] = {}
    for spec in ("parakeet:v3", "whisper:small", "whisper:turbo"):
        m = local_speech.MODELS[spec]
        out[spec] = {
            "repo": m.repo,
            "revision": m.revision,
            "total_bytes": sum(v[1] for v in m.files.values()),
            "license": "CC-BY-4.0" if spec.startswith("parakeet") else "MIT/Apache-2.0",
            "files": {name: {"bytes": size, "sha256": sha} for name, (_, size, sha) in m.files.items()},
        }
    return out


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description="Benchmark Parakeet v3 vs Whisper locally (no auto-download).")
    p.add_argument("--wav-dir", type=Path, help="Optional folder of 16 kHz mono WAV files + .txt transcripts")
    p.add_argument("--json", action="store_true", help="Output JSON report")
    args = p.parse_args(argv)

    report: dict = {
        "python": sys.version.split()[0],
        "language_routing": {
            "en": language_routing("en"),
            "hi": language_routing("hi"),
            "hinglish": language_routing("hinglish"),
        },
        "manifests": manifest_report(),
        "status": "not_run",
        "reason": "",
        "results": {},
    }

    try:
        import onnx_asr  # noqa: F401
    except ImportError as exc:
        report["reason"] = (
            f"onnx_asr is not installed ({exc}); local-stt extra targets Python 3.12-3.13 "
            "and large models are not downloaded automatically."
        )
        print(json.dumps(report, indent=2) if args.json else report["reason"])
        return 0

    models_dir = local_speech.models_root()
    available = [
        spec for spec in ("parakeet:v3", "whisper:small", "whisper:turbo")
        if local_speech.installed(spec)
    ]
    if not available:
        report["reason"] = f"No cached models found in {models_dir}. Download manually before benchmarking."
        print(json.dumps(report, indent=2) if args.json else report["reason"])
        return 0

    wavs = sorted(args.wav_dir.glob("*.wav")) if args.wav_dir and args.wav_dir.is_dir() else []
    if not wavs:
        report["reason"] = "Provide --wav-dir with 16 kHz mono WAV + .txt reference pairs to measure RTF/accuracy."
        print(json.dumps(report, indent=2) if args.json else report["reason"])
        return 0

    report["status"] = "ok"
    for spec in available:
        tracemalloc.start()
        t0 = time.perf_counter()
        local_speech.preload(spec)
        load_s = time.perf_counter() - t0
        latencies: list[float] = []
        rtfs: list[float] = []
        word_errors = 0
        ref_words = 0
        for wav_path in wavs:
            with wave.open(str(wav_path), "rb") as wf:
                rate = wf.getframerate()
                pcm = wf.readframes(wf.getnframes())
                dur_s = wf.getnframes() / max(1, rate)
            t1 = time.perf_counter()
            hyp = local_speech._run(spec, pcm, rate=rate)
            dt = time.perf_counter() - t1
            latencies.append(dt)
            rtfs.append(dt / max(0.001, dur_s))
            txt_path = wav_path.with_suffix(".txt")
            if txt_path.is_file():
                ref = txt_path.read_text(encoding="utf-8").strip().lower().split()
                got = hyp.strip().lower().split()
                ref_words += len(ref)
                word_errors += sum(1 for a, b in zip(ref, got) if a != b) + abs(len(ref) - len(got))
        _, peak_bytes = tracemalloc.get_traced_memory()
        tracemalloc.stop()
        report["results"][spec] = {
            "load_s": round(load_s, 3),
            "files": len(wavs),
            "avg_latency_s": round(sum(latencies) / max(1, len(latencies)), 4),
            "avg_rtf": round(sum(rtfs) / max(1, len(rtfs)), 4),
            "peak_py_mb": round(peak_bytes / (1024 * 1024), 2),
            "wer": round(word_errors / ref_words, 4) if ref_words else None,
        }

    print(json.dumps(report, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
