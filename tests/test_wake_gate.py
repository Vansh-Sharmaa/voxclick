"""Wake-word gating: transcripts not meant for the agent never start a task."""

import array
import asyncio
import math

from voxclick.audio import VoicePipeline, write_wav
from voxclick.audio.sources import wav_chunks
from voxclick.audio.wake import WakeGate, normalize_text, parse_phrases, strip_wake
from voxclick.config import Config, load_config

RATE = 16000


def tone(seconds, amp=8000, freq=220):
    n = int(RATE * seconds)
    return array.array("h", (int(amp * math.sin(2 * math.pi * freq * i / RATE)) for i in range(n))).tobytes()


def silence(seconds):
    return b"\x00\x00" * int(RATE * seconds)


def test_parse_phrases_and_normalize():
    assert parse_phrases("") == []
    assert parse_phrases("hey voxclick, hey vox") == ["hey voxclick", "hey vox"]
    assert parse_phrases(["Hey, Vox!", "hey vox"]) == ["hey vox"]
    assert normalize_text("Héy  Vox—Click!") == "hey vox click"


def test_no_phrase_means_no_gate():
    check = strip_wake("open the notes")
    assert check.acted and check.text == "open the notes" and check.matched == ""


def test_wake_phrase_is_stripped_with_polite_lead_ins():
    check = strip_wake("Hey VoxClick, open Gmail", "voxclick")
    assert check.acted and check.text == "open gmail" and check.matched == "voxclick"
    check = strip_wake("hey vox open Gmail", "hey voxclick, hey vox")
    assert check.acted and check.text == "open gmail" and check.matched == "hey vox"
    check = strip_wake("hey voxclick open Gmail", "hey voxclick")
    assert check.acted and check.text == "open gmail"


def test_speech_without_the_wake_phrase_is_ignored():
    check = strip_wake("open Gmail", "hey voxclick")
    assert not check.acted and check.text == "open Gmail"
    check = strip_wake("please open Gmail", "hey voxclick")
    assert not check.acted
    check = strip_wake("well okay then open Gmail", "hey voxclick")
    assert not check.acted  # too many lead-in words


def test_wake_gate_object():
    gate = WakeGate("hey vox")
    assert gate.enabled
    assert gate.check("hey vox, type hello").text == "type hello"
    assert not WakeGate().enabled


def test_config_loads_wake_word(monkeypatch, tmp_path):
    monkeypatch.setenv("VOXCLICK_WAKE_WORD", "hey voxclick")
    path = tmp_path / "empty.toml"
    path.write_text("", encoding="utf-8")
    cfg = load_config(path)
    assert cfg.wake_word == "hey voxclick"


def test_voice_pipeline_gates_transcripts(tmp_path):
    path = tmp_path / "talk.wav"
    write_wav(path, silence(0.2) + tone(0.8) + silence(0.9), RATE)

    class FixedSTT:
        name = "fake:fixed"

        async def transcribe(self, pcm, rate):
            return "open Gmail"

    gated, ungated = [], []
    pipe = VoicePipeline(FixedSTT(), None, partial_every_s=60, wake_word="hey voxclick", on_final=gated.append)
    asyncio.run(pipe.run(wav_chunks(path, realtime=False)))
    assert gated == []

    pipe = VoicePipeline(FixedSTT(), None, partial_every_s=60, on_final=ungated.append)
    asyncio.run(pipe.run(wav_chunks(path, realtime=False)))
    assert ungated == ["open Gmail"]


def test_voice_pipeline_strips_wake_phrase(tmp_path):
    path = tmp_path / "talk.wav"
    write_wav(path, silence(0.2) + tone(0.8) + silence(0.9), RATE)

    class FixedSTT:
        name = "fake:fixed"

        async def transcribe(self, pcm, rate):
            return "hey VoxClick, open Gmail"

    finals = []
    pipe = VoicePipeline(FixedSTT(), None, partial_every_s=60, wake_word="hey voxclick", on_final=finals.append)
    asyncio.run(pipe.run(wav_chunks(path, realtime=False)))
    assert finals == ["open gmail"]
