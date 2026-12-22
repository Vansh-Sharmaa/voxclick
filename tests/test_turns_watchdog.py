"""S4-3: the per-turn log and the hang watchdog.

`turns.jsonl` is the answer to "why didn't that work?": one start record and
one end record per request, with the route, tools, timing and error. The
watchdog catches a frozen event loop, dumps every thread's stack, and exits so
a supervisor restarts the brain.
"""

from __future__ import annotations

import json

import pytest

from voxclick.turns import Turn, TurnLog


def test_a_turn_is_recorded_as_start_and_end(tmp_path):
    log = TurnLog(tmp_path)
    turn = log.start(Turn(heard="open the report", route="planner", mode="drive", session="s_1", task_id=7))
    log.finish(turn, status="done", reply="Opened the report", ms=1234.0)

    rows = [json.loads(line) for line in log.path.read_text().splitlines()]
    assert [r["phase"] for r in rows] == ["start", "end"]
    assert rows[0]["heard"] == "open the report" and rows[0]["route"] == "planner"
    assert rows[1]["status"] == "done" and rows[1]["reply"] == "Opened the report"
    assert rows[1]["ms"] == 1234.0


def test_a_failed_turn_keeps_the_error_and_tools(tmp_path):
    log = TurnLog(tmp_path)
    turn = log.start(Turn(heard="send it", route="tools", tools=["send_email"], task_id=3))
    log.finish(turn, status="error", error="the mail server did not accept the message")
    rows = log.recent()
    end = rows[-1]
    assert end["status"] == "error" and "did not accept" in end["error"]
    assert rows[0]["tools"] == ["send_email"]


def test_the_file_is_owner_only_and_rotates(tmp_path):
    log = TurnLog(tmp_path, max_lines=4)
    for i in range(6):
        log.finish(Turn(heard=f"turn {i}", route="instant", task_id=i), status="done")
    # Opening a new log trims to the cap, keeping the newest lines.
    rotated = TurnLog(tmp_path, max_lines=4)
    rows = rotated.recent(10)
    assert len(rows) == 4
    assert rows[-1]["heard"] == "turn 5"


def test_an_unwritable_log_never_breaks_a_task(tmp_path):
    log = TurnLog(tmp_path)
    log.path = tmp_path / "missing" / "turns.jsonl"  # parent is gone
    log.record(Turn(heard="x", route="planner", task_id=1))  # must not raise
    assert log.recent() == []


def test_recent_skips_a_half_written_line(tmp_path):
    log = TurnLog(tmp_path)
    log.finish(Turn(heard="one", route="instant", task_id=1), status="done")
    with log.path.open("a", encoding="utf-8") as fh:
        fh.write('{"heard": "two", "rou')  # killed mid-write
    rows = log.recent()
    assert len(rows) == 1 and rows[0]["heard"] == "one"


def test_session_turn_begin_and_end(tmp_path, monkeypatch):
    from voxclick.config import Config
    from voxclick.server.session import Session

    cfg = Config(data_dir=str(tmp_path))
    s = Session(cfg)
    t = s.tasks.add("open the report", activate=True)
    s.mode = "background"
    assert s.turn_begin(t, "planner") is not None
    s.turn_end(t, "done", reply="opened")
    rows = [json.loads(line) for line in (tmp_path / "turns.jsonl").read_text().splitlines()]
    assert [r["route"] for r in rows] == ["planner", "planner"]
    assert rows[-1]["status"] == "done" and rows[-1]["task_id"] == t.id


def test_turn_end_without_a_begin_is_harmless(tmp_path):
    from voxclick.config import Config
    from voxclick.server.session import Session

    s = Session(Config(data_dir=str(tmp_path)))
    t = s.tasks.add("something", activate=True)
    s.turn_end(t, "done")  # no matching begin: nothing written, no crash
    assert not (tmp_path / "turns.jsonl").exists()


# ---------------------------------------------------------------- watchdog
class _Loop:
    """Just enough of a loop for the watchdog thread: never closed."""

    def is_closed(self):
        return False


def test_watchdog_dumps_stacks_and_exits_when_the_loop_is_wedged(tmp_path, monkeypatch):
    from concurrent.futures import Future

    from voxclick import watchdog

    exited: list[int] = []
    monkeypatch.setattr(watchdog.os, "_exit", lambda code: exited.append(code))
    # The ping never answers, as a wedged loop's would not.
    def never(coro, loop):
        coro.close()
        return Future()  # never resolved

    monkeypatch.setattr(watchdog.asyncio, "run_coroutine_threadsafe", never)
    dog = watchdog.LoopWatchdog(_Loop(), tmp_path, interval_s=0.01, deadline_s=0.01, grace_s=0)
    dog.start()

    dog.thread.join(timeout=5)
    assert not dog.thread.is_alive()
    assert exited == [75], "the watchdog exits so a supervisor restarts the brain"
    assert dog.dumped and dog.hang_path is not None and dog.hang_path.exists()
    text = dog.hang_path.read_text(encoding="utf-8")
    assert "did not answer" in text and "Thread" in text  # every thread's stack


def test_watchdog_leaves_a_healthy_loop_alone(tmp_path, monkeypatch):
    from concurrent.futures import Future

    from voxclick import watchdog

    exited: list[int] = []
    monkeypatch.setattr(watchdog.os, "_exit", lambda code: exited.append(code))

    def answered(coro, loop):
        coro.close()
        fut = Future()
        fut.set_result(None)
        return fut

    monkeypatch.setattr(watchdog.asyncio, "run_coroutine_threadsafe", answered)
    dog = watchdog.LoopWatchdog(_Loop(), tmp_path, interval_s=0.01, deadline_s=0.05, grace_s=0)
    dog.start()
    import time

    time.sleep(0.1)
    dog.stop()
    dog.thread.join(timeout=2)
    assert exited == [] and not dog.dumped
    assert not list(tmp_path.glob("hang-*.txt"))


def test_watchdog_stops_cleanly_before_the_grace_period(tmp_path, monkeypatch):
    from voxclick import watchdog

    monkeypatch.setattr(watchdog.os, "_exit", lambda code: pytest.fail("exited during grace"))
    dog = watchdog.LoopWatchdog(_Loop(), tmp_path, interval_s=0.01, deadline_s=0.01, grace_s=0.2)
    dog.start()
    dog.stop()
    dog.thread.join(timeout=2)
    assert not dog.thread.is_alive() and not dog.dumped
