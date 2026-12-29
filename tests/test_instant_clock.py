from __future__ import annotations

from datetime import datetime

from voxclick import instant


def test_clock_and_date_are_instant_and_local():
    ts = datetime(2026, 12, 28, 16, 45).timestamp()
    t = instant.match("what time is it", now=ts)
    assert t is not None and t.kind == "clock"
    assert instant.plan(t, 0, 0) == ['say "It is 4:45 PM."']

    d = instant.match("what's today's date", now=ts)
    assert d is not None and d.kind == "clock"
    assert instant.plan(d, 0, 0) == ['say "Today is Monday, December 28, 2026."']

    day = instant.match("what day is it", now=ts)
    assert day is not None and day.answer == "Today is Monday."

    assert instant.match("what is the capital of France", now=ts) is None


def test_clock_ignores_a_monotonic_session_clock():
    # The session passes its monotonic clock (~seconds since start) as `now`.
    t = instant.match("what time is it", now=12.5)
    assert t is not None and t.kind == "clock"
    assert "1970" not in t.answer and "AM" in t.answer or "PM" in t.answer
    assert t.answer.startswith("It is ")
    d = instant.match("what's today's date", now=12.5)
    assert d is not None and d.answer.startswith("Today is ") and "1970" not in d.answer


def test_clock_covers_natural_date_and_day_phrasings():
    ts = datetime(2026, 12, 28, 16, 45).timestamp()
    for phrase in ("What's today?", "what is today", "which day is today", "what's the day?"):
        intent = instant.match(phrase, now=ts)
        assert intent is not None and intent.answer == "Today is Monday.", phrase
    for phrase in ("what's the date today?", "which date is it", "today's date please"):
        intent = instant.match(phrase, now=ts)
        assert intent is not None and intent.answer == "Today is Monday, December 28, 2026.", phrase
    for phrase in (
        "what's the date tomorrow",
        "what did you do yesterday",
        "what is 17 times 23",
        "remind me about my birthday next year 2027",
    ):
        assert instant.match(phrase, now=ts) is None, phrase
