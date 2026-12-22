"""Meeting capture: transcripts, searchable history, speakers and notes."""

from __future__ import annotations

import asyncio

from voxclick.meetings import MeetingError, MeetingStore, transcribe_meeting

NOW = 1_800_000_000.0


def test_meeting_transcript_notes_speakers_and_persistence(tmp_path):
    store = MeetingStore(tmp_path / "meetings.json")
    meeting = store.create("Weekly sync", started_at=NOW, speakers=["Asha"])
    mid = meeting["id"]
    store.append_segment(mid, "Let's ship the release on Friday.", start=0, end=4, speaker="Asha")
    store.append_segment(mid, "I will finish the installer.", start=4, end=8, speaker="Dev")
    note = store.add_note(mid, "Asha owns the release notes.", author="me")
    store.rename_speaker(mid, "Dev", "Rohan")
    store.add_tag(mid, "release")
    store.end(mid, NOW + 600)

    reopened = MeetingStore(tmp_path / "meetings.json")
    saved = reopened.get(mid)
    assert saved["title"] == "Weekly sync"
    assert saved["speakers"] == ["Asha", "Rohan"]
    assert saved["segments"][1]["speaker"] == "Rohan"
    assert saved["tags"] == ["release"]
    assert saved["notes"][0]["id"] == note["id"]
    assert saved["ended_at"] == NOW + 600


def test_meeting_search_covers_transcript_notes_and_speakers(tmp_path):
    store = MeetingStore(tmp_path / "meetings.json")
    one = store.create("Design review", started_at=NOW, speakers=["Priya"])
    store.append_segment(one["id"], "Use the blue palette for onboarding.", start=0, end=3)
    store.add_note(one["id"], "Follow up with Priya about icons.")
    two = store.create("Budget", started_at=NOW + 60)
    store.append_segment(two["id"], "The cloud invoice is due.", start=0, end=2)

    assert [m["id"] for m in store.list(query="palette")] == [one["id"]]
    assert [m["id"] for m in store.list(query="priya")] == [one["id"]]
    assert [m["id"] for m in store.list(query="invoice")] == [two["id"]]
    hits = store.search("priya icons")
    assert len(hits) == 1 and hits[0]["meeting"] == one["id"]
    assert any(m["kind"] == "note" for m in hits[0]["matches"])
    assert store.search("") == []


def test_meeting_notes_can_be_updated_and_deleted(tmp_path):
    store = MeetingStore(tmp_path / "meetings.json")
    mid = store.create("Standup")["id"]
    note = store.add_note(mid, "first draft")
    store.update_note(mid, note["id"], "final note")
    assert store.get(mid)["notes"][0]["text"] == "final note"
    assert store.delete_note(mid, note["id"]) is True
    assert store.delete_note(mid, note["id"]) is False
    assert store.get(mid)["notes"] == []


def test_meeting_markdown_export_contains_timestamps_speakers_and_notes(tmp_path):
    store = MeetingStore(tmp_path / "meetings.json")
    mid = store.create("Interview", started_at=NOW, speakers=["Asha"])["id"]
    store.append_segment(mid, "Tell me about your work.", start=65, end=70, speaker="Asha")
    store.add_note(mid, "Strong systems answers.", author="me")
    text = store.export_markdown(mid)
    assert "# Interview" in text
    assert "**[01:05] Asha:** Tell me about your work." in text
    assert "Strong systems answers." in text


def test_meeting_validation_and_delete(tmp_path):
    store = MeetingStore(tmp_path / "meetings.json")
    mid = store.create("Notes")["id"]
    try:
        store.append_segment(mid, "   ", start=0)
        raise AssertionError("blank segment must fail")
    except MeetingError:
        pass
    try:
        store.append_segment(mid, "x", start=5, end=2)
        raise AssertionError("negative duration must fail")
    except MeetingError:
        pass
    assert store.delete(mid) is True
    assert store.get(mid) is None
    assert store.delete(mid) is False


class FakeSTT:
    def __init__(self, texts):
        self.texts = list(texts)
        self.calls = []

    async def transcribe(self, pcm: bytes, rate: int) -> str:
        self.calls.append((len(pcm), rate))
        return self.texts.pop(0) if self.texts else ""


def test_long_transcription_splits_audio_into_timestamped_segments(tmp_path):
    store = MeetingStore(tmp_path / "meetings.json")
    mid = store.create("Long call", started_at=NOW)["id"]
    rate = 10  # 20 bytes per second, so 1 second chunks are 20 bytes
    pcm = b"\x00\x00" * (rate * 5)  # 5 seconds
    stt = FakeSTT(["Hello there.", "  ", "Goodbye now."])
    added = asyncio.run(transcribe_meeting(store, mid, stt, pcm, rate, chunk_seconds=1.0, speaker="Asha"))
    assert stt.calls == [(20, rate)] * 5
    assert [seg["text"] for seg in added] == ["Hello there.", "Goodbye now."]
    assert added[0]["start"] == 0.0 and added[0]["end"] == 1.0
    assert added[1]["start"] == 2.0 and added[1]["end"] == 3.0
    assert all(seg["speaker"] == "Asha" for seg in added)
    assert store.get(mid)["ended_at"] is not None


def test_long_transcription_failure_names_the_window(tmp_path):
    store = MeetingStore(tmp_path / "meetings.json")
    mid = store.create("Broken")["id"]

    class BrokenSTT:
        async def transcribe(self, pcm: bytes, rate: int) -> str:
            raise RuntimeError("boom")

    try:
        asyncio.run(transcribe_meeting(store, mid, BrokenSTT(), b"\x00\x00" * 20, 10, chunk_seconds=1.0))
        raise AssertionError("STT failure must surface")
    except MeetingError as exc:
        assert "00:00" in str(exc) and "boom" in str(exc)
