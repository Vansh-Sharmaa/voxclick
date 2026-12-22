"""Phonetic contact names (brain/names.py): "and kit" -> "Ankit".

The recognizer writes Indian names as it hears them; repair runs before the
planner sees the transcript, but only when the sentence asks to contact
someone, so "open the kit app" is never rewritten.
"""

from __future__ import annotations

from voxclick.brain.names import NameMatcher, correct_transcript, hint_terms, phon


class FakeMemory:
    def __init__(self, people):
        self.people = people

    def list_entities(self, kind):
        return [p for p in self.people if kind == "person"]


def memory_with(*people):
    return FakeMemory(
        [{"canonical_name": name, "aliases": list(aliases)} for name, aliases in people]
    )


MEMORY = memory_with(
    ("Ankit", ["anky"]),
    ("Priya", ["priyaa"]),
    ("Rajesh", []),
    ("Suresh", []),
    ("Aditi", ["aaditi"]),
)


def test_phon_folds_vowel_spelling_and_doubles():
    assert phon("Ankit") == "nkt"
    assert phon("and kit") == "ndkt"
    assert phon("Priyaa") == "pry"
    assert phon("Raaj") == phon("Raj") == "rj"
    assert phon("") == ""


def test_contact_span_is_repaired():
    text, hits = correct_transcript(MEMORY, "message and kit that I am late")
    assert "Ankit" in text
    assert hits and hits[0]["name"] == "Ankit"


def test_two_word_span_wins_over_prefix():
    text, hits = correct_transcript(MEMORY, "call and kit now")
    assert text.startswith("call Ankit")
    assert hits == [
        {"heard": "and kit", "name": "Ankit", "ambiguous": False, "candidates": ["Ankit"]}
    ]


def test_no_contact_verb_leaves_text_alone():
    for text in ("open the kit app", "the and kit folder", "show kit"):
        assert correct_transcript(MEMORY, text)[0] == text


def test_canonical_name_is_not_rewritten():
    text, hits = correct_transcript(MEMORY, "email Ankit the notes")
    assert text == "email Ankit the notes"
    assert hits == []


def test_stopword_span_is_not_a_name():
    text, _ = correct_transcript(MEMORY, "message me about the demo")
    assert text == "message me about the demo"


def test_clipped_sound_matches_the_tail_of_a_name():
    text, hits = correct_transcript(MEMORY, "send it to kit")
    assert "Ankit" in text
    assert hits[0]["heard"] == "kit"


def test_ambiguous_sound_is_flagged():
    matcher = NameMatcher.from_memory(memory_with(("Kiran", []), ("Karan", [])))
    _, hits = matcher.correct("call kirn")
    assert hits and hits[0]["name"] == "Karan"
    assert hits[0]["ambiguous"] is True


def test_missing_memory_is_a_no_op():
    assert correct_transcript(None, "message and kit")[0] == "message and kit"
    assert NameMatcher.from_memory(None).correct("call and kit")[1] == []


def test_hint_terms_only_for_contact_verbs():
    hints = hint_terms(MEMORY, "message and kit")
    assert "Ankit" in hints and "Priya" in hints
    assert hint_terms(MEMORY, "open the browser") == []


def test_session_repairs_the_transcript_it_plans(tmp_path):
    import asyncio
    from unittest.mock import AsyncMock

    from voxclick.config import Config
    from voxclick.memory import MemoryStore
    from voxclick.server.session import Session

    store = MemoryStore(tmp_path / "memory.db")
    store.upsert_entity(type="person", canonical_name="Ankit")
    s = Session(Config(provider="fake:script", decider="fake", stt="fake:message and kit", data_dir=str(tmp_path)))
    s.memory_store = store
    s.emit = AsyncMock()
    s.start = AsyncMock()

    async def run():
        try:
            await s.listen(b"\x00\x30" * 96000)
        finally:
            await s.close()
            store.close()

    asyncio.run(run())
    s.start.assert_awaited_once()
    assert s.start.await_args.args[0] == "message Ankit"


def test_session_never_explodes_on_a_bad_memory_store():
    class Broken:
        def list_entities(self, kind):
            raise RuntimeError("db is gone")

    from voxclick.brain.names import NameMatcher

    assert NameMatcher.from_memory(Broken()).correct("call and kit")[1] == []


def test_indic_native_scripts_share_latin_sound_keys():
    from voxclick.brain.names import latinize

    assert latinize("अंकित") == "ankit"
    assert phon("Ankit") == "nkt"
    for native in (
        "अंकित",  # Devanagari
        "অঙ্কিত",  # Bengali
        "ਅੰਕਿਤ",  # Gurmukhi
        "અંકિત",  # Gujarati
        "ଅଙ୍କିତ",  # Odia
        "அங்கித்",  # Tamil
        "అంకిత్",  # Telugu
        "ಅಂಕಿತ",  # Kannada
        "അങ്കിത്",  # Malayalam
    ):
        assert phon(native) == "nkt", native


def test_native_script_transcript_is_repaired_to_canonical_contact():
    text, hits = correct_transcript(MEMORY, "message अंकत today")
    assert text == "message Ankit today"
    assert hits[0]["heard"] == "अंकत"
    assert hits[0]["name"] == "Ankit"


def test_ambiguous_hits_name_every_candidate():
    matcher = NameMatcher.from_memory(memory_with(("Kiran", []), ("Karan", [])))
    _, hits = matcher.correct("call kirn")
    assert hits[0]["ambiguous"] is True
    assert hits[0]["candidates"] == ["Karan", "Kiran"]
    from voxclick.brain.names import ambiguity_hint

    hint = ambiguity_hint(hits)
    assert "Karan" in hint and "Kiran" in hint and "Ask the user" in hint
    assert ambiguity_hint([]) == ""


def test_session_remembers_an_ambiguous_contact_for_the_planner(tmp_path):
    import asyncio
    from unittest.mock import AsyncMock

    from voxclick.config import Config
    from voxclick.memory import MemoryStore
    from voxclick.server.session import Session

    store = MemoryStore(tmp_path / "memory.db")
    store.upsert_entity(type="person", canonical_name="Kiran")
    store.upsert_entity(type="person", canonical_name="Karan")
    s = Session(Config(provider="fake:script", decider="fake", stt="fake:call kirn", data_dir=str(tmp_path)))
    s.memory_store = store
    s.emit = AsyncMock()
    s.start = AsyncMock()

    async def run():
        try:
            await s.listen(b"\x00\x30" * 96000)
        finally:
            await s.close()
            store.close()

    asyncio.run(run())
    assert s.ambiguous_names and s.ambiguous_names[0]["name"] == "Karan"
    assert s.ambiguous_names[0]["candidates"] == ["Karan", "Kiran"]
