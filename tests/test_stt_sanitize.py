"""Speech-to-text hygiene: noise tags and recognizer hallucinations must never
start a task (audio/utterance.sanitize_transcript)."""

import array
import asyncio
import math

from freefall.audio import VoicePipeline
from freefall.audio.utterance import (
    clean_transcript,
    echoes_hints,
    implausible,
    sanitize_transcript,
)
from freefall.audio.sources import resample, wav_chunks
from freefall.audio import write_wav

RATE = 16000


def tone(seconds, amp=8000, freq=220):
    n = int(RATE * seconds)
    return array.array("h", (int(amp * math.sin(2 * math.pi * freq * i / RATE)) for i in range(n))).tobytes()


def silence(seconds):
    return b"\x00\x00" * int(RATE * seconds)


def test_clean_transcript_still_drops_noise_tags():
    assert clean_transcript("[BLANK_AUDIO]") == ""
    assert clean_transcript("Open the notes. [BLANK_AUDIO]") == "Open the notes."


def test_implausible_needs_a_short_clip_and_many_words():
    assert implausible("one two three four five six seven eight nine ten", 0.5)
    assert not implausible("hello", 0.05)  # short exclamation is fine
    assert not implausible("one two three four five six seven eight nine ten", 10.0)
    assert not implausible("", 0.1)
    assert not implausible("one two three four five six seven eight nine ten", 0)


def test_echoes_hints_needs_majority_and_several_distinct_terms():
    hints = ["Gmail", "YouTube", "Calculator", "Maps"]
    assert echoes_hints("Gmail YouTube Calculator Maps Gmail YouTube", hints)
    assert echoes_hints("Gmail and YouTube and Maps and Calculator", hints)
    assert not echoes_hints("open Gmail please", hints)  # one name in real speech
    assert not echoes_hints("Gmail YouTube", hints)  # too short
    assert not echoes_hints("hello there how are you", hints)
    assert not echoes_hints("Gmail YouTube Calculator Maps", ["a"])


def test_sanitize_reports_why_a_transcript_was_dropped():
    long = "one two three four five six seven eight nine ten eleven twelve"
    assert sanitize_transcript(long, pcm=b"\x00" * 200, rate=RATE).reason == "implausible"
    assert sanitize_transcript("Gmail YouTube Calculator Maps Gmail", hints=[
        "Gmail", "YouTube", "Calculator", "Maps"
    ]).reason == "hint_echo"
    assert sanitize_transcript("[BLANK_AUDIO]").reason == "empty"
    good = sanitize_transcript("open the notes and type hello", pcm=b"\x00" * 200000, rate=RATE)
    assert good.text == "open the notes and type hello" and good.reason == ""


def test_voice_pipeline_drops_hallucinated_final(tmp_path):
    """A long transcript from a short recording is discarded, not planned."""
    path = tmp_path / "talk.wav"
    write_wav(path, silence(0.2) + tone(0.5) + silence(0.9), RATE)

    class HallucinatingSTT:
        name = "fake:hallucinating"

        async def transcribe(self, pcm, rate):
            return "one two three four five six seven eight nine ten eleven twelve"

    intents, finals = [], []
    pipe = VoicePipeline(
        HallucinatingSTT(),
        None,
        partial_every_s=60,
        on_intent=intents.append,
        on_final=finals.append,
    )
    events = asyncio.run(pipe.run(wav_chunks(path, realtime=False)))
    assert intents == [] and finals == []
    assert not [e for e in events if e.kind in ("final", "intent")]


def test_voice_pipeline_keeps_real_speech(tmp_path):
    path = tmp_path / "talk.wav"
    write_wav(path, silence(0.2) + tone(0.8) + silence(0.9), RATE)

    class RealSTT:
        name = "fake:real"

        async def transcribe(self, pcm, rate):
            return "open the notes and type hello"

    finals = []
    pipe = VoicePipeline(RealSTT(), None, partial_every_s=60, on_final=finals.append)
    asyncio.run(pipe.run(wav_chunks(path, realtime=False)))
    assert finals == ["open the notes and type hello"]
