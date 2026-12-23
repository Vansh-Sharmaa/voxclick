#!/usr/bin/env python3
"""Local OpenAI-compatible Whisper server for VoxClick voice input.

Listens on 127.0.0.1:8178 (the address VoxClick's whisper-local client
already uses) and transcribes uploaded WAV audio with faster-whisper on the
CPU. Audio never leaves this machine.
"""
from __future__ import annotations

import argparse
import io
import json
import os
import sys
import tempfile
import threading
import time
import wave
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

_MODEL = None
_MODEL_ARGS = None
_ONNX_SPEC = None
_IS_ONNX = False
_DEFAULT_LANGUAGE = os.environ.get("VOXCLICK_WHISPER_LANGUAGE", "en")
_TRANSCRIBE_LOCK = threading.Lock()

# Pinned ONNX models run through onnx-asr (Python 3.12/3.13). Each file is
# verified by size and SHA-256 before it appears under its final name.
_ONNX_MODELS = {
    "parakeet:v3": {
        "folder": "parakeet-tdt-0.6b-v3-int8",
        "repo": "istupakov/parakeet-tdt-0.6b-v3-onnx",
        "revision": "96a516af41686ac16739edcdf3f3292d8cab5789",
        "kind": "nemo-conformer-tdt",
        "variant": "int8",
        "languages": (),
        "files": {
            "config.json": (
                "config.json",
                97,
                "666903c76b9798caf2c210afd4f6cd60b08a8dbf9800ec8d7a3bc0d2148ac466",
            ),
            "vocab.txt": (
                "vocab.txt",
                93939,
                "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d",
            ),
            "decoder_joint-model.int8.onnx": (
                "decoder_joint-model.int8.onnx",
                18202004,
                "eea7483ee3d1a30375daedc8ed83e3960c91b098812127a0d99d1c8977667a70",
            ),
            "encoder-model.int8.onnx": (
                "encoder-model.int8.onnx",
                652183999,
                "6139d2fa7e1b086097b277c7149725edbab89cc7c7ae64b23c741be4055aff09",
            ),
        },
    },
    "canary:180m-flash": {
        "folder": "canary-180m-flash-int8",
        "repo": "istupakov/canary-180m-flash-onnx",
        "revision": "e720c42e46dbcc81e368874252ae18b9db930303",
        "kind": "nemo-conformer-aed",
        "variant": "int8",
        "languages": ("en", "de", "es", "fr"),
        "files": {
            "config.json": (
                "config.json",
                68,
                "f90ace8e35326dcd47c7330b230644fa0835083ed1e89e2f59aa08ba10d74f54",
            ),
            "vocab.txt": (
                "vocab.txt",
                53555,
                "2dae6fc7815f9640645e0c765522b278ee0cef49b482d91f6913e334628d3e77",
            ),
            "decoder-model.int8.onnx": (
                "decoder-model.int8.onnx",
                79520211,
                "9dd9c447872088c912e916d73751f9621a54085d5bc46788454fe904db51a914",
            ),
            "encoder-model.int8.onnx": (
                "encoder-model.int8.onnx",
                133710896,
                "996d1c89e6cbc891a7c88bf410884c178ffa474f7b13084522ac74a5e144cc81",
            ),
        },
    },
}


def is_onnx_model(model_name: str) -> bool:
    return (model_name or "").strip().lower() in _ONNX_MODELS


def onnx_model_spec(model_name: str) -> dict:
    key = (model_name or "").strip().lower()
    if key not in _ONNX_MODELS:
        raise ValueError(f"unknown on-device speech model {model_name!r}")
    return _ONNX_MODELS[key]


def download_onnx_model(model_name: str, model_root: Path) -> Path:
    import hashlib
    import urllib.request

    spec = onnx_model_spec(model_name)
    folder = model_root / spec["folder"]
    folder.mkdir(parents=True, exist_ok=True)
    for saved, (remote, size, sha) in spec["files"].items():
        target = folder / saved
        if target.is_file() and target.stat().st_size == size:
            continue
        url = f"https://huggingface.co/{spec['repo']}/resolve/{spec['revision']}/{remote}"
        print(f"downloading {saved} ({size / 1048576:.1f} MB)", flush=True)
        part = target.with_name(target.name + ".part")
        if part.is_file() and part.stat().st_size >= size:
            part.unlink()
        resuming = part.is_file() and part.stat().st_size > 0
        if resuming:
            print(f"resuming {saved} at {part.stat().st_size / 1048576:.1f} MB", flush=True)
        headers = {"User-Agent": "VoxClick-LocalSpeech/1.0"}
        if resuming:
            headers["Range"] = f"bytes={part.stat().st_size}-"
        digest = hashlib.sha256()
        got = 0
        try:
            request = urllib.request.Request(url, headers=headers)
            with urllib.request.urlopen(request, timeout=60) as resp:
                append = resuming and getattr(resp, "status", 200) == 206
                if append:
                    with open(part, "rb") as existing:
                        while chunk := existing.read(1 << 20):
                            digest.update(chunk)
                            got += len(chunk)
                    mode = "ab"
                else:
                    mode = "wb"
                with open(part, mode) as out:
                    while True:
                        chunk = resp.read(1 << 20)
                        if not chunk:
                            break
                        got += len(chunk)
                        if got > size:
                            raise ValueError(f"{saved} is larger than expected")
                        out.write(chunk)
                        digest.update(chunk)
        except Exception:
            part.unlink(missing_ok=True)
            raise
        if got != size or digest.hexdigest() != sha:
            part.unlink(missing_ok=True)
            raise ValueError(f"{saved} failed size/hash verification")
        part.replace(target)
        print(f"saved {saved}", flush=True)
    return folder


def parse_multipart(content_type: str, body: bytes) -> dict[str, tuple[str | None, bytes]]:
    if "boundary=" not in content_type:
        return {}
    boundary = content_type.split("boundary=", 1)[1].strip().strip('"')
    boundary = boundary.split(";", 1)[0].strip()
    delimiter = b"--" + boundary.encode("utf-8")
    fields: dict[str, tuple[str | None, bytes]] = {}
    for part in body.split(delimiter)[1:]:
        if part.startswith(b"--"):
            continue
        if part.startswith(b"\r\n"):
            part = part[2:]
        if part.endswith(b"\r\n"):
            part = part[:-2]
        header_blob, separator, data = part.partition(b"\r\n\r\n")
        if not separator:
            continue
        headers = header_blob.decode("utf-8", "replace")
        name = None
        filename = None
        for line in headers.split("\r\n"):
            if not line.lower().startswith("content-disposition:"):
                continue
            for item in line.split(";")[1:]:
                key, _, value = item.strip().partition("=")
                value = value.strip().strip('"')
                if key.lower() == "name":
                    name = value
                elif key.lower() == "filename":
                    filename = value
        if name:
            fields[name] = (filename, data)
    return fields


def decode_wav_bytes(raw: bytes):
    """Decode PCM WAV bytes to 16 kHz mono float32 without PyAV."""
    try:
        import numpy as np

        with wave.open(io.BytesIO(raw), "rb") as reader:
            if reader.getcomptype() != "NONE":
                return None
            channels = reader.getnchannels()
            width = reader.getsampwidth()
            rate = reader.getframerate()
            frames = reader.readframes(reader.getnframes())
        if not frames or channels < 1 or rate <= 0:
            return np.zeros(0, dtype=np.float32)
        if width == 2:
            audio = np.frombuffer(frames, dtype="<i2").astype(np.float32) / 32768.0
        elif width == 1:
            audio = (np.frombuffer(frames, dtype=np.uint8).astype(np.float32) - 128.0) / 128.0
        elif width == 4:
            audio = np.frombuffer(frames, dtype="<i4").astype(np.float32) / 2147483648.0
        else:
            return None
        if channels > 1:
            audio = audio.reshape(-1, channels).mean(axis=1)
        if rate != 16000 and len(audio) > 1:
            duration = len(audio) / float(rate)
            target_len = int(round(duration * 16000))
            old_x = np.linspace(0.0, duration, num=len(audio), endpoint=False)
            new_x = np.linspace(0.0, duration, num=target_len, endpoint=False)
            audio = np.interp(new_x, old_x, audio).astype(np.float32)
        return audio.astype(np.float32)
    except Exception:
        return None


def load_model(model_name: str, model_dir: Path, threads: int):
    global _MODEL, _MODEL_ARGS, _ONNX_SPEC, _IS_ONNX
    if _MODEL is not None and _MODEL_ARGS == model_name:
        return _MODEL
    if is_onnx_model(model_name):
        import onnx_asr
        import onnxruntime as ort

        spec = onnx_model_spec(model_name)
        folder = model_dir / spec["folder"]
        if not folder.is_dir():
            raise FileNotFoundError(f"model folder not found: {folder}")
        opts = ort.SessionOptions()
        opts.intra_op_num_threads = min(4, max(1, threads))
        opts.log_severity_level = 3
        started = time.time()
        _MODEL = onnx_asr.load_model(
            spec["kind"],
            str(folder),
            quantization=spec["variant"],
            sess_options=opts,
            providers=["CPUExecutionProvider"],
        )
        _MODEL_ARGS = model_name
        _ONNX_SPEC = spec
        _IS_ONNX = True
        print(f"local-whisper ready model={model_name} in {time.time() - started:.1f}s", flush=True)
        return _MODEL

    from faster_whisper import WhisperModel

    started = time.time()
    _MODEL = WhisperModel(
        model_name,
        device="cpu",
        compute_type="int8",
        download_root=str(model_dir),
        cpu_threads=max(1, threads),
    )
    _MODEL_ARGS = model_name
    _ONNX_SPEC = None
    _IS_ONNX = False
    print(f"local-whisper ready model={model_name} in {time.time() - started:.1f}s", flush=True)
    return _MODEL


class Handler(BaseHTTPRequestHandler):
    server_version = "VoxClickLocalWhisper/1.0"

    def log_message(self, fmt, *args):
        return

    def send_json(self, status: int, payload: dict):
        raw = json.dumps(payload).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(raw)))
        self.send_header("Connection", "close")
        self.end_headers()
        try:
            self.wfile.write(raw)
        except OSError:
            pass

    def do_GET(self):
        if self.path.startswith("/v1/models") or self.path.startswith("/models") or self.path.startswith("/health") or self.path == "/":
            self.send_json(200, {"object": "list", "data": [{"id": _MODEL_ARGS or "whisper", "object": "model"}]})
            return
        self.send_json(404, {"error": "not found"})

    def do_POST(self):
        if self.path.startswith("/v1/shutdown") or self.path == "/shutdown":
            self.send_json(200, {"ok": True})
            threading.Thread(target=self.server.shutdown, daemon=True).start()
            return
        if not (self.path.startswith("/v1/audio/transcriptions") or self.path.startswith("/audio/transcriptions")):
            self.send_json(404, {"error": "not found"})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            length = 0
        if length <= 0 or length > 64 * 1024 * 1024:
            self.send_json(400, {"error": "invalid audio body"})
            return
        body = self.rfile.read(length)
        content_type = self.headers.get("Content-Type", "")
        fields = parse_multipart(content_type, body)
        audio = fields.get("file")
        if audio is None:
            for _, value in fields.items():
                if value[1]:
                    audio = value
                    break
        if audio is None or not audio[1]:
            self.send_json(400, {"error": "missing file"})
            return

        raw_audio = audio[1]
        language = None
        if "language" in fields:
            requested = fields["language"][1].decode("utf-8", "replace").strip().lower()
            if requested and requested not in ("auto", "detect"):
                language = requested.split("-")[0]
        if language is None:
            configured = (_DEFAULT_LANGUAGE or "en").strip().lower()
            if configured and configured not in ("auto", "detect"):
                language = configured.split("-")[0]

        decoded = decode_wav_bytes(raw_audio)
        suffix = ".webm" if raw_audio[:4] == b"\x1a\x45\xdf\xa3" else ".wav"
        temp_path = None
        try:
            started = time.time()
            if decoded is not None:
                source = decoded
            else:
                with tempfile.NamedTemporaryFile(suffix=suffix, delete=False) as handle:
                    handle.write(raw_audio)
                    temp_path = handle.name
                source = temp_path
            with _TRANSCRIBE_LOCK:
                if _IS_ONNX:
                    if decoded is None:
                        raise ValueError("the onnx speech backend needs PCM WAV audio")
                    options = {}
                    if _ONNX_SPEC and _ONNX_SPEC.get("languages"):
                        allowed = _ONNX_SPEC["languages"]
                        chosen = language if language in allowed else ("en" if "en" in allowed else allowed[0])
                        options = {"language": chosen}
                    text = str(_MODEL.recognize(decoded, sample_rate=16000, **options)).strip()
                else:
                    segments, _info = _MODEL.transcribe(
                        source,
                        language=language,
                        beam_size=1,
                        best_of=1,
                        temperature=0.0,
                        vad_filter=True,
                        vad_parameters={"min_silence_duration_ms": 300},
                        condition_on_previous_text=False,
                        without_timestamps=True,
                    )
                    text = " ".join(segment.text.strip() for segment in segments if segment.text).strip()
            print(f"transcribed chars={len(text)} in {time.time() - started:.2f}s lang={language or 'auto'}", flush=True)
            self.send_json(200, {"text": text})
        except Exception as exc:  # keep the sidecar alive for the next utterance
            print(f"transcribe failed: {type(exc).__name__}: {exc}", file=sys.stderr, flush=True)
            self.send_json(500, {"error": "transcription failed"})
        finally:
            if temp_path:
                try:
                    os.unlink(temp_path)
                except OSError:
                    pass


def main() -> int:
    parser = argparse.ArgumentParser(description="Local Whisper transcription server")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8178)
    parser.add_argument("--model", default=os.environ.get("VOXCLICK_WHISPER_MODEL_NAME", "small"))
    parser.add_argument("--model-dir", default=os.environ.get("VOXCLICK_WHISPER_MODEL_DIR", ""))
    parser.add_argument("--threads", type=int, default=max(1, min(8, (os.cpu_count() or 4))))
    parser.add_argument("--download-only", action="store_true")
    args = parser.parse_args()

    model_dir = Path(args.model_dir) if args.model_dir else Path.home() / ".cache" / "voxclick-whisper"
    model_dir.mkdir(parents=True, exist_ok=True)
    os.environ.setdefault("HF_HUB_DISABLE_TELEMETRY", "1")
    if args.download_only:
        if is_onnx_model(args.model):
            print(f"downloading onnx speech model={args.model} dir={model_dir}", flush=True)
            try:
                path = download_onnx_model(args.model, model_dir)
                print(f"downloaded onnx speech model={args.model} to {path}", flush=True)
                return 0
            except Exception as exc:
                print(f"model download failed: {type(exc).__name__}: {exc}", file=sys.stderr, flush=True)
                return 1
        print(f"downloading local-whisper model={args.model} dir={model_dir}", flush=True)
        try:
            from faster_whisper.utils import download_model

            path = download_model(args.model, cache_dir=str(model_dir))
            print(f"downloaded local-whisper model={args.model} to {path}", flush=True)
            return 0
        except Exception as exc:
            print(f"model download failed: {type(exc).__name__}: {exc}", file=sys.stderr, flush=True)
            return 1

    print(f"loading local-whisper model={args.model} dir={model_dir}", flush=True)
    try:
        load_model(args.model, model_dir, args.threads)
    except Exception as exc:
        print(f"model load failed: {type(exc).__name__}: {exc}", file=sys.stderr, flush=True)
        return 1

    server = ThreadingHTTPServer((args.host, args.port), Handler)
    print(f"local-whisper listening http://{args.host}:{args.port}", flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
