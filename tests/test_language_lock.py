"""Two-way language lock (brain/lang.py): script detection, re-read decision,
reply-language check and language pinning for STT."""

import array
import asyncio
import math

from freefall.audio import VoicePipeline, write_wav
from freefall.audio.sources import wav_chunks
from freefall.audio.stt import transcribe_pinned
from freefall.brain.lang import (
    LanguageLock,
    allowed,
    conform,
    detect,
    needs_reread,
    primary,
    reply_ok,
)
from freefall.config import Config

RATE = 16000


def tone(seconds, amp=8000, freq=220):
    n = int(RATE * seconds)
    return array.array("h", (int(amp * math.sin(2 * math.pi * freq * i / RATE)) for i in range(n))).tobytes()


def silence(seconds):
    return b"\x00\x00" * int(RATE * seconds)


def test_detect_script():
    assert detect("नमस्ते दुनिया") == "hi-IN"
    assert detect("నమస్తే") == "te-IN"
    assert detect("வணக்கம்") == "ta-IN"
    assert detect("hello, open Gmail") == "en-IN"
    assert detect("") == "en-IN"


def test_allowed_and_primary_from_config():
    cfg = Config(language="hi", stt_language="en")
    assert allowed(cfg) == ["hi-IN", "en-IN"]
    assert primary(cfg) == "hi-IN"
    assert allowed(Config()) == ["en-IN"]
    assert primary(Config()) == "en-IN"


def test_needs_reread_and_conform():
    assert needs_reread("ta-IN", ["hi-IN", "en-IN"])
    assert not needs_reread("hi-IN", ["hi-IN", "en-IN"])
    assert not needs_reread("en-IN", ["hi-IN", "en-IN"])
    assert not needs_reread("ta-IN", ["en-IN"])
    assert conform("ta-IN", ["hi-IN", "en-IN"]) == ("hi-IN", True)
    assert conform("hi-IN", ["hi-IN", "en-IN"]) == ("hi-IN", False)


def test_reply_ok():
    apps = ["hi-IN", "en-IN"]
    assert reply_ok("मैंने खोल दिया", "फाइल खोलो", apps)
    assert reply_ok("Opened it", "फाइल खोलो", apps)  # English answers always allowed
    assert reply_ok("opened it", "open the file", apps)  # romanised question
    assert not reply_ok("నేను చేశాను", "फाइल खोलो", apps)  # Telugu answer to Hindi question
    assert reply_ok("मैंने खोल दिया", "open the file", apps)  # romanised ask: model may choose


def test_language_lock_from_config():
    lock = LanguageLock.from_config(Config(language="hi"))
    assert lock.enabled
    assert lock.needs_reread("நன்றி")
    assert not reply_ok("நன்றி", "धन्यवाद", lock.scripts)
    assert not LanguageLock.from_config(Config()).enabled


def test_transcribe_pinned_restores_attribute():
    class Stt:
        language = "auto"
        calls = []

        async def transcribe(self, pcm, rate):
            self.calls.append(self.language)
            return "ok"

    stt = Stt()
    assert asyncio.run(transcribe_pinned(stt, b"\x00" * 20, RATE, "hi")) == "ok"
    assert stt.calls == ["hi"] and stt.language == "auto"
    assert asyncio.run(transcribe_pinned(stt, b"\x00" * 20, RATE, "")) is None


def test_voice_pipeline_rereads_drifted_transcript(tmp_path):
    path = tmp_path / "talk.wav"
    write_wav(path, silence(0.2) + tone(0.8) + silence(0.9), RATE)

    class DriftingSTT:
        name = "fake:drifting"
        language = "auto"
        calls = 0

        async def transcribe(self, pcm, rate):
            self.calls += 1
            return "வணக்கம்" if self.calls == 1 else "नमस्ते"

    stt = DriftingSTT()
    lock = LanguageLock.from_config(Config(language="hi"))
    finals = []
    pipe = VoicePipeline(stt, None, partial_every_s=60, language_lock=lock, on_final=finals.append)
    asyncio.run(pipe.run(wav_chunks(path, realtime=False)))
    assert stt.calls == 2
    assert stt.language == "auto"  # restored
    assert finals == ["नमस्ते"]
