"""Machine-readable diagnostics: `doctor --json` and `bench --json`."""

import json
from unittest.mock import AsyncMock

import pytest

from freefall import cli
from freefall.config import Config


@pytest.fixture
def doctor(monkeypatch, capsys):
    cfg = Config(provider="gemini:selected", decider="local", key_envs={"gemini": ["TEST_GEMINI_KEY"]})
    monkeypatch.setenv("TEST_GEMINI_KEY", "fixture")
    monkeypatch.setattr(cli, "_config_from_args", lambda args: cfg)
    monkeypatch.setattr(cli, "_perm_checks", lambda: [("Screen capture", "ok", "fine")])
    monkeypatch.setattr(cli, "_local_servers", AsyncMock(return_value=[("ollama", "not running")]))
    monkeypatch.setattr(cli, "_port_open", lambda *args: True)
    monkeypatch.setattr(cli, "app_selection", lambda: (None, None))
    monkeypatch.setattr(cli, "agent_accounts_check", lambda detect=None: [])
    monkeypatch.setattr(cli, "doctor_fixes", lambda *a, **k: [])
    monkeypatch.setattr(cli, "doctor_notes", lambda cfg: ["a note"])
    for check in ("pointer_check", "voice_check", "chatgpt_plan_check"):
        monkeypatch.setattr(cli, check, lambda cfg: ("ok", None))
    from freefall.capture import displays

    monkeypatch.setattr(displays, "list_displays", lambda: [])
    monkeypatch.setattr(displays, "cursor_position", lambda: (0, 0))

    def run(*args):
        assert cli.main(["doctor", "--json", *args]) == 0
        return json.loads(capsys.readouterr().out)

    return run


def test_doctor_json_is_a_complete_report(doctor):
    report = doctor()
    assert report["version"]
    assert report["platform"]
    assert report["ok"] is True
    assert report["permissions"] == [{"name": "Screen capture", "status": "ok", "detail": "fine"}]
    assert report["keys"]["gemini"]["present"] is True
    assert report["keys"]["gemini"]["source"] == "TEST_GEMINI_KEY"
    assert report["local_servers"] == {"ollama": "not running"}
    assert report["configured"]["provider"] == "gemini:selected"
    assert report["brain"] == {"host": "127.0.0.1", "port": 8765, "running": True}
    assert report["notes"] == ["a note"]
    assert report["fixes"] == []


def test_doctor_json_marks_failures(doctor, monkeypatch):
    monkeypatch.setattr(cli, "doctor_fixes", lambda *a, **k: ["Set a key"])
    report = doctor()
    assert report["ok"] is False and report["fixes"] == ["Set a key"]


def test_doctor_json_ping_results(doctor, monkeypatch):
    async def ping(spec, cfg):
        return (False, "unauthorized")

    monkeypatch.setattr(cli, "_ping", ping)
    report = doctor("--ping", "--ping-spec", "gemini:selected")
    assert report["ping"] == [{"spec": "gemini:selected", "ok": False, "message": "unauthorized"}]


def test_doctor_text_output_is_unchanged(doctor, capsys):
    # Without --json the human report still prints.
    assert cli.main(["doctor"]) == 0
    out = capsys.readouterr().out
    assert "freefall" in out and "Permissions" in out and "To fix" not in out


def test_bench_capture_json(monkeypatch, capsys):
    class FakeImage:
        width, height = 640, 400

    class FakeBackend:
        name = "fake"

        def grab(self, display, max_edge):
            return FakeImage()

    from freefall.capture import backends, displays, gate

    monkeypatch.setattr(cli, "_config_from_args", lambda args: Config())
    monkeypatch.setattr(displays, "pick_display", lambda d: object())
    monkeypatch.setattr(backends, "make_backend", lambda *a, **k: FakeBackend())
    monkeypatch.setattr(gate, "encode_jpeg", lambda img, q: b"x" * 1000)

    assert cli.main(["bench", "--json", "-n", "3"]) == 0
    report = json.loads(capsys.readouterr().out)
    assert report["kind"] == "capture"
    assert report["backend"] == "fake"
    assert report["width"] == 640 and report["height"] == 400
    assert report["runs"] == 3
    assert set(report["grab_ms"]) == {"min", "median", "max"}
    assert report["jpeg_bytes"]["median"] == 1000
    assert report["provider"] == []


def test_bench_json_accepts_a_path_for_live(monkeypatch, tmp_path):
    seen = {}

    async def fake_live(args, cfg):
        seen["json"] = args.json
        return 0

    from freefall import bench_live

    monkeypatch.setattr(bench_live, "bench_live", fake_live)
    monkeypatch.setattr(cli, "_config_from_args", lambda args: Config())
    monkeypatch.setattr(cli.sys, "platform", "darwin")
    assert cli.main(["bench", "live", "--json", str(tmp_path / "out.json")]) == 0
    assert seen["json"] == str(tmp_path / "out.json")
