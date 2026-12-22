"""Monthly and cron schedule repeats."""

from __future__ import annotations

from datetime import datetime

from voxclick.schedules import ScheduleStore, next_cron, parse_cron, parse_schedule

NOW = 1_800_000_000.0  # 2027-01-15 08:00 UTC


def test_monthly_phrase_rolls_to_the_next_month():
    due, repeat = parse_schedule("every month on 20 at 9", NOW)
    assert repeat == "monthly"
    got = datetime.fromtimestamp(due)
    assert got.day == 20 and got.hour == 9


def test_monthly_handles_short_months_without_skipping():
    jan31 = datetime(2027, 1, 31, 9, 0).timestamp()
    from voxclick.schedules import _next_repeat_due

    feb = _next_repeat_due(jan31, "monthly", jan31 + 1, 31)
    assert datetime.fromtimestamp(feb).day == 28  # February 2027
    mar = _next_repeat_due(feb, "monthly", feb + 1, 31)
    assert datetime.fromtimestamp(mar).day == 31  # anchored day restored


def test_cron_parse_and_next_weekday():
    assert parse_cron("0 9 * * 1-5") is not None
    assert parse_cron("bad") is None
    assert parse_cron("99 9 * * *") is None
    # 2027-01-15 is a Friday; next weekday 09:00 is Monday 2027-01-18.
    due = next_cron("0 9 * * 1-5", datetime(2027, 1, 15, 10, 0).timestamp())
    got = datetime.fromtimestamp(due)
    assert got.isoformat() == "2027-01-18T09:00:00"


def test_cron_phrase_and_store_advance():
    due, repeat = parse_schedule("cron 30 7 1 * *", NOW)
    assert repeat == "cron 30 7 1 * *"
    got = datetime.fromtimestamp(due)
    assert got.day == 1 and got.hour == 7 and got.minute == 30
    import tempfile
    from pathlib import Path

    with tempfile.TemporaryDirectory() as tmp:
        s = ScheduleStore(Path(tmp) / "schedules.json")
        item = s.add("Month close", due, repeat=repeat, now=NOW)
        claimed = s.claim_due(due + 1)
        assert claimed and claimed[0][0].id == item.id
        rolled = s.list()[0]
        assert rolled.due_at > due + 1
        nxt = datetime.fromtimestamp(rolled.due_at)
        assert nxt.month == 3 and nxt.day == 1 and nxt.hour == 7 and nxt.minute == 30


def test_store_rejects_unknown_cron_repeat():
    from pathlib import Path
    import tempfile

    with tempfile.TemporaryDirectory() as tmp:
        store = ScheduleStore(Path(tmp) / "schedules.json")
        try:
            store.add("x", NOW + 10, repeat="cron nope")
            raise AssertionError("bad cron repeat must be rejected")
        except ValueError:
            pass
