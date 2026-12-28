from __future__ import annotations

from datetime import date, timedelta

from voxclick.briefing import generate_briefing
from voxclick.config import Config
from voxclick.diary import DiaryStore
from voxclick.today import format_lines, snapshot


def test_diary_and_today_yesterday_excerpt(tmp_path):
    store = DiaryStore(tmp_path)
    yday = date.today() - timedelta(days=1)
    store.append("Fixed voice latency bug", "Switched to local parakeet.", kind="session", day=yday)
    store.append("Started blackout mode", kind="session")

    assert len(store.recent(5)) == 2
    assert "Fixed voice latency bug" in store.yesterday_excerpt()

    cfg = Config(data_dir=str(tmp_path), runs_dir=str(tmp_path / "runs"))
    snap = snapshot(cfg)
    assert "Fixed voice latency bug" in snap["yesterday"]
    lines = format_lines(snap)
    assert any(ln.startswith("yesterday:") for ln in lines)


def test_briefing_offline_graceful(tmp_path, monkeypatch):
    monkeypatch.setenv("VOXCLICK_BLACKOUT", "1")
    cfg = Config(data_dir=str(tmp_path), runs_dir=str(tmp_path / "runs"))
    res = generate_briefing(cfg)
    assert res["offline"] is True
    assert "Blackout" in res["text"]
