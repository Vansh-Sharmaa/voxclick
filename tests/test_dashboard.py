"""The read-only dashboard (P2 #9): one loopback page over data the brain
already keeps. Nothing on it writes: every route answers GET, the page only
reads /views.json, and the panels are the same shapes `voxclick today`,
`voxclick turns` and `voxclick quality` print.
"""

from __future__ import annotations

import json
import threading
import urllib.error
import urllib.request

import pytest

from voxclick import dashboard


def _cfg(tmp_path):
    class Cfg:
        data_dir = str(tmp_path / "data")
        runs_dir = str(tmp_path / "runs")

    return Cfg()


@pytest.fixture(autouse=True)
def _cold_quality_cache():
    dashboard._quality_cache = None
    yield
    dashboard._quality_cache = None


_FAKE_QUALITY = {"overall": 1.0, "passed": 1, "total": 1, "ok": True, "suites": []}


@pytest.fixture
def page(tmp_path, monkeypatch):
    # The evals build SafetyGates; the page only needs their shape here.
    monkeypatch.setattr(dashboard.quality_module, "quality", lambda: dict(_FAKE_QUALITY))
    cfg = _cfg(tmp_path)
    server = dashboard.make_server(cfg)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    base = f"http://127.0.0.1:{server.server_address[1]}"
    try:
        yield cfg, base
    finally:
        server.shutdown()
        server.server_close()


def _get(url):
    try:
        with urllib.request.urlopen(url, timeout=10) as reply:
            return reply.status, reply.headers.get("Content-Type", ""), reply.read()
    except urllib.error.HTTPError as exc:
        return exc.code, exc.headers.get("Content-Type", ""), exc.read()


def _event_file(cfg, rows):
    import pathlib

    runs = pathlib.Path(cfg.runs_dir)
    runs.mkdir(parents=True, exist_ok=True)
    path = runs / "20260101-000000-abc123.jsonl"
    path.write_text("\n".join(json.dumps(row) for row in rows) + "\n", encoding="utf-8")
    return path


# the page ------------------------------------------------------------------

def test_the_root_page_shows_every_panel(page):
    _, base = page
    status, kind, body = _get(base + "/")
    assert status == 200 and kind.startswith("text/html")
    text = body.decode()
    for panel in ("Due", "Commitments", "Approvals", "Turns", "Quality", "Performance"):
        assert panel in text
    # The page acts on nothing: no script fetches anything.
    assert "fetch(" not in text


def test_views_json_is_the_same_shape_the_cli_prints(page):
    _, base = page
    status, kind, body = _get(base + "/views.json")
    assert status == 200 and kind.startswith("application/json")
    view = json.loads(body)
    assert set(view) == {"now", "due", "commitments", "recovery", "turns", "approvals", "quality", "performance"}
    assert view["due"] == [] and view["turns"] == []
    assert set(view["quality"]) == {"overall", "passed", "total", "ok", "suites"}
    perf = view["performance"]
    assert set(perf) == {"ok", "metrics"}
    assert {m["key"] for m in perf["metrics"]} == {
        "startup", "ui_paint", "first_token", "turn_latency", "tool_latency", "job_completion",
    }


def test_any_other_path_is_404(page):
    _, base = page
    status, _, body = _get(base + "/nope")
    assert status == 404 and b"not found" in body


def test_post_is_refused(page):
    _, base = page
    request = urllib.request.Request(base + "/views.json", data=b"{}", method="POST")
    with pytest.raises(urllib.error.HTTPError) as caught:
        urllib.request.urlopen(request, timeout=10)
    assert caught.value.code == 501


# approvals ----------------------------------------------------------------

def test_approvals_read_only_the_decision_events(tmp_path):
    cfg = _cfg(tmp_path)
    _event_file(
        cfg,
        [
            {"t": 1.0, "type": "step", "line": "click 1 2"},
            {"t": 2.0, "type": "approval_decision", "summary": "open Brave", "cmd": "open Brave", "approved": True},
            {"t": 3.0, "type": "approval_decision", "summary": "press cmd+q", "cmd": "press cmd+q", "approved": False},
            {"t": 4.0, "type": "approval_decision", "summary": "type hello", "cmd": "type hello", "approved": None},
        ],
    )
    rows = dashboard.approvals(cfg)
    assert [row["summary"] for row in rows] == ["type hello", "press cmd+q", "open Brave"]
    assert rows[0]["approved"] is None and rows[1]["approved"] is False


def test_a_torn_run_log_does_not_hide_the_rest(tmp_path):
    cfg = _cfg(tmp_path)
    path = _event_file(
        cfg,
        [{"t": 2.0, "type": "approval_decision", "summary": "open", "approved": True}],
    )
    path.write_text(path.read_text(encoding="utf-8") + '{"t": 3.0, "type": "approv', encoding="utf-8")
    rows = dashboard.approvals(cfg)
    assert [row["summary"] for row in rows] == ["open"]


# quality cache ------------------------------------------------------------

def test_quality_is_reread_only_after_the_ttl(monkeypatch):
    calls = []

    def fake_quality():
        calls.append(1)
        return {"overall": 1.0, "passed": 1, "total": 1, "ok": True, "suites": []}

    monkeypatch.setattr(dashboard.quality_module, "quality", fake_quality)
    assert dashboard.quality(now=100.0)["ok"] is True
    assert dashboard.quality(now=100.0 + dashboard.QUALITY_TTL_S - 1)["ok"] is True
    assert len(calls) == 1
    dashboard.quality(now=100.0 + dashboard.QUALITY_TTL_S + 1)
    assert len(calls) == 2


# publication --------------------------------------------------------------

def test_the_address_is_published_owner_only_in_the_data_dir(tmp_path):
    cfg = _cfg(tmp_path)
    server = dashboard.make_server(cfg)
    try:
        path = dashboard.publish(server, cfg)
        assert path == dashboard.discovery_file(cfg, server.server_address[1])
        assert path.parent == __import__("pathlib").Path(cfg.data_dir)
        info = json.loads(path.read_text(encoding="utf-8"))
        assert info["url"].startswith("http://127.0.0.1:")
        assert info["pid"] > 0
    finally:
        server.server_close()
