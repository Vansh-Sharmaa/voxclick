from __future__ import annotations

from voxclick.memory import MemoryStore
from voxclick.reflection import (
    Lesson,
    clear_lessons,
    is_correction,
    lessons_hint,
    list_lessons,
    record_correction,
    record_failure,
    store_lesson,
)


def test_correction_regex_gate_english_and_hinglish():
    assert is_correction("That's wrong, click the other button") is True
    assert is_correction("no, I said open Notepad") is True
    assert is_correction("ye nahi, galat hai") is True
    assert is_correction("nahi doosra wala") is True
    assert is_correction("open Chrome and search weather") is False


def test_lesson_storage_retrieval_dedup_and_cap(tmp_path):
    store = MemoryStore(tmp_path / "memory.db")
    try:
        # Low confidence rejected
        assert store_lesson(store, Lesson(app="Chrome", trigger="x", fix="y", confidence=0.2)) is None

        lid1 = record_correction(store, "ye nahi galat button hai", app="Chrome", last_action="click Save")
        assert lid1 is not None
        # Duplicate reinforces instead of adding new row
        lid2 = record_correction(store, "ye nahi galat button hai", app="Chrome", last_action="click Save")
        assert lid2 == lid1

        record_failure(store, app="Code", action="click Run", error="not found", repeat_count=2)

        chrome_lessons = list_lessons(store, app="Chrome")
        assert len(chrome_lessons) == 1
        assert "Chrome" in lessons_hint(store, app="Chrome")

        # Cap enforcement
        for i in range(6):
            store_lesson(store, Lesson(app="App", trigger=f"t{i}", fix=f"f{i}", confidence=0.7), max_lessons=4)
        assert len(list_lessons(store, limit=20)) <= 4

        cleared = clear_lessons(store)
        assert cleared > 0
        assert list_lessons(store) == []
    finally:
        store.close()
