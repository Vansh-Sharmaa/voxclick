from __future__ import annotations

from datetime import datetime

from voxclick.schedules import parse_schedule


def test_interval_schedules_parse_to_cron():
    now = datetime(2026, 6, 15, 10, 10, 0).timestamp()

    res_min = parse_schedule("every 30 minutes", now=now)
    assert res_min is not None
    due_min, repeat_min = res_min
    assert repeat_min == "cron */30 * * * *"
    assert due_min > now

    res_15 = parse_schedule("every 15 min", now=now)
    assert res_15 is not None
    assert res_15[1] == "cron */15 * * * *"

    res_hr = parse_schedule("every hour", now=now)
    assert res_hr is not None
    assert res_hr[1] == "cron 10 * * * *"

    res_2hr = parse_schedule("every 2 hours", now=now)
    assert res_2hr is not None
    assert res_2hr[1] == "cron 10 */2 * * *"

    # Existing behavior preserved
    res_daily = parse_schedule("every day at 8", now=now)
    assert res_daily is not None
    assert res_daily[1] == "daily"
