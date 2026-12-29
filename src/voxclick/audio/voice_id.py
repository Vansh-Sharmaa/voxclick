"""Local speaker verification (OpenUltron Voice ID idea, offline & lightweight).

Enrolls three short spoken phrases and stores only a 52-dimensional spectral
voiceprint vector (mean + standard deviation of 26 log filterbank energies),
never the raw audio. Verification compares a live PCM16 utterance against the
stored vector with cosine similarity. Everything runs locally with NumPy; no
model download, no cloud call, no audio persisted to disk.
"""

from __future__ import annotations

import json
import os
from datetime import datetime, timezone
from pathlib import Path

import numpy as np

SAMPLE_RATE = 16000
FRAME_MS = 25
HOP_MS = 10
BANDS = 26
DEFAULT_THRESHOLD = 0.82
MIN_SPEECH_S = 0.35


class VoiceIdError(ValueError):
    """Bad audio or enrollment state."""


def store_path() -> Path:
    base = os.environ.get("LOCALAPPDATA") or str(Path.home() / ".voxclick")
    return Path(base) / "VoxClick" / "voiceprint.json"


def _filterbank(n_fft: int, sr: int = SAMPLE_RATE, bands: int = BANDS) -> np.ndarray:
    """Triangular filters spaced on a Mel-like scale up to 7.5 kHz."""
    def hz_to_mel(hz: float) -> float:
        return 2595.0 * np.log10(1.0 + hz / 700.0)

    def mel_to_hz(mel: float) -> float:
        return 700.0 * (10.0 ** (mel / 2595.0) - 1.0)

    lo, hi = hz_to_mel(80.0), hz_to_mel(min(7600.0, sr / 2))
    points = np.linspace(lo, hi, bands + 2)
    freqs = mel_to_hz(points)
    bins = np.floor(freqs / (sr / n_fft)).astype(int)
    fb = np.zeros((bands, n_fft // 2 + 1), dtype=np.float32)
    for i in range(bands):
        l, c, r = bins[i], bins[i + 1], bins[i + 2]
        if c <= l:
            c = l + 1
        if r <= c:
            r = c + 1
        for k in range(l, min(c, fb.shape[1])):
            fb[i, k] = (k - l) / (c - l)
        for k in range(c, min(r, fb.shape[1])):
            fb[i, k] = (r - k) / (r - c)
    return fb


_FB = _filterbank(512)
_HAMM = np.hamming(400).astype(np.float32)


def embed_pcm(pcm: bytes | np.ndarray, *, sr: int = SAMPLE_RATE) -> np.ndarray:
    """52-dim L2-normalised voice vector from mono PCM16 bytes."""
    if isinstance(pcm, (bytes, bytearray)):
        if len(pcm) % 2:
            raise VoiceIdError("PCM16 audio must have an even byte length")
        x = np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768.0
    else:
        x = np.asarray(pcm, dtype=np.float32)
        if np.max(np.abs(x)) > 1.5:
            x = x / 32768.0
    if x.size < int(MIN_SPEECH_S * sr):
        raise VoiceIdError("speak a little longer to enroll or verify")
    if sr != SAMPLE_RATE:
        # Simple integer-ratio resample for 8k/16k/44.1k/48k sources.
        new_len = max(1, round(x.size * SAMPLE_RATE / sr))
        x = np.interp(np.linspace(0, x.size - 1, new_len), np.arange(x.size), x).astype(np.float32)
    # Pre-emphasis to flatten spectral tilt and emphasise formants.
    x = np.diff(x, prepend=x[:1])
    n, hop = 400, 160
    if x.size < n:
        x = np.pad(x, (0, n - x.size))
    frames = np.lib.stride_tricks.sliding_window_view(x, n)[::hop]
    energy = np.sqrt(np.mean(frames * frames, axis=1) + 1e-12)
    voiced = frames[energy >= max(float(np.percentile(energy, 45)), 0.002)]
    if voiced.size == 0:
        raise VoiceIdError("no speech detected in the audio")
    spec = np.abs(np.fft.rfft(voiced * _HAMM, n=512, axis=1))
    log_fb = np.log(np.maximum(spec @ _FB.T, 1e-6))
    vec = np.concatenate([log_fb.mean(axis=0), log_fb.std(axis=0)]).astype(np.float32)
    norm = float(np.linalg.norm(vec))
    return vec / max(norm, 1e-8)


def cosine(a: np.ndarray, b: np.ndarray) -> float:
    denom = float(np.linalg.norm(a) * np.linalg.norm(b))
    return float(np.dot(a, b) / denom) if denom > 1e-8 else 0.0


class VoiceId:
    """Enroll and verify the primary speaker, storing only the vector."""

    def __init__(self, path: Path | None = None, *, threshold: float = DEFAULT_THRESHOLD) -> None:
        self.path = Path(path) if path else store_path()
        self.threshold = threshold

    def load(self) -> dict | None:
        if not self.path.is_file():
            return None
        try:
            data = json.loads(self.path.read_text(encoding="utf-8"))
            vec = np.asarray(data.get("vector") or [], dtype=np.float32)
            if vec.size != BANDS * 2 or not np.all(np.isfinite(vec)):
                return None
            return {"vector": vec, "samples": int(data.get("samples", 3)), "updated": data.get("updated", "")}
        except (OSError, ValueError):
            return None

    def status(self) -> dict:
        data = self.load()
        return {"enrolled": data is not None, "samples": data["samples"] if data else 0, "threshold": self.threshold}

    def reset(self) -> None:
        try:
            self.path.unlink()
        except FileNotFoundError:
            pass

    def enroll(self, samples: list[bytes | np.ndarray], *, sr: int = SAMPLE_RATE) -> dict:
        if len(samples) < 3:
            raise VoiceIdError("enroll with at least three short spoken samples")
        vecs = [embed_pcm(s, sr=sr) for s in samples]
        mean = np.mean(np.stack(vecs), axis=0).astype(np.float32)
        mean /= max(float(np.linalg.norm(mean)), 1e-8)
        self.path.parent.mkdir(parents=True, exist_ok=True)
        payload = {
            "version": 1,
            "samples": len(vecs),
            "updated": datetime.now(timezone.utc).isoformat(),
            "vector": [round(float(v), 6) for v in mean],
        }
        self.path.write_text(json.dumps(payload), encoding="utf-8")
        return {"enrolled": True, "samples": len(vecs), "threshold": self.threshold}

    def verify(self, pcm: bytes | np.ndarray, *, sr: int = SAMPLE_RATE) -> dict:
        data = self.load()
        if data is None:
            return {"status": "not_enrolled", "score": 0.0, "accepted": False}
        score = cosine(embed_pcm(pcm, sr=sr), data["vector"])
        return {
            "status": "verified" if score >= self.threshold else "unknown_speaker",
            "score": round(score, 4),
            "accepted": score >= self.threshold,
            "threshold": self.threshold,
        }
