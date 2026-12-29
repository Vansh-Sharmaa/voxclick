"""Tests for the Buddy / OpenUltron-inspired feature batch."""

from __future__ import annotations

import asyncio
import json
import wave
from pathlib import Path

import numpy as np
import pytest

from voxclick import action_guard, explain3d, instant, pc_care, webcam, whats_new, windows_settings
from voxclick.audio.voice_id import VoiceId, embed_pcm
from voxclick.documents import DocumentError, read
from voxclick.readahead import prime_stream
from voxclick.redact import sensitive_redact


# --------------------------------------------------------------- action guards
def test_action_policy_refuses_unrequested_risky_combos():
    assert action_guard.ActionPolicy.check("alt+f4", "summarize this page").action == "refuse"
    assert action_guard.ActionPolicy.check("ctrl+w", "close this tab").action == "run"
    assert action_guard.ActionPolicy.check("shift+forwarddelete", "delete the file").action == "run"
    assert action_guard.ActionPolicy.check("ctrl+c", "copy that").action == "run"


def test_action_gate_one_step_then_look():
    gate = action_guard.ActionGate()
    acts = [{"type": "click", "x": 10, "y": 10}, {"type": "press", "key": "ctrl+c"}]
    kept, decision = gate.filter(acts, "click the button")
    assert len(kept) == 1 and decision.action == "stop_and_look"


def test_document_guard_reply_interpreter_and_job_plan():
    assert not action_guard.DocumentGuard.may_write(
        "make a new document", is_from_before=True, opened_by_assistant=False
    )[0]
    assert action_guard.DocumentGuard.may_write(
        "edit this document", is_from_before=True, opened_by_assistant=False
    )[0]
    assert action_guard.ReplyInterpreter.actions_from([{"x": 5, "y": 6}], "click there", True) == [
        {"type": "click", "button": "left", "x": 5, "y": 6}
    ]
    assert action_guard.ReplyInterpreter.actions_from([{"x": 5, "y": 6}], "I can't see it", True) == []
    plan = action_guard.JobPlan.parse("make folder | open it | rename it")
    assert plan is not None and plan.now == "make folder"
    assert "[x] make folder" in (plan.complete(), plan.render())[1]
    assert plan.now == "open it"


# --------------------------------------------------------------- redaction
def test_sensitive_redact_scrubs_secrets():
    s = sensitive_redact("card 4111 1111 1111 1111 otp: 982311 password=abc123")
    assert "4111" not in s and "982311" not in s and "abc123" not in s
    assert "[redacted-card]" in s and "[redacted-otp]" in s and "[redacted-password]" in s


# ------------------------------------------------- settings deep links & instant
def test_windows_settings_lookup_is_narrow():
    assert windows_settings.is_settings_lookup("where do I turn on Night Shift?")
    assert "nightlight" in windows_settings.resolve("where do I turn on Night Shift?")[1]
    assert not windows_settings.is_settings_lookup("open System Settings")
    assert not windows_settings.is_settings_lookup("open settings and turn on dark mode")


def test_instant_system_commands_and_localized():
    assert instant.match("volume up") == instant.Intent("press", keys=("volumeup",))
    assert instant.match("mute") == instant.Intent("press", keys=("mute",))
    assert instant.match("next track") == instant.Intent("press", keys=("medianext",))
    assert instant.match("आवाज़ बढ़ाओ") == instant.Intent("press", keys=("volumeup",))
    assert instant.match("sube el volumen") == instant.Intent("press", keys=("volumeup",))
    assert instant.match("where do I turn on Night Shift?") == instant.Intent("open", text="ms-settings:display-nightlight")
    assert instant.match("close the window") is None  # stays on the guarded model path


# --------------------------------------------------------------- readAhead
def test_readahead_priming_uses_max_tokens_one():
    seen = {}

    class FakeProvider:
        async def stream(self, messages, *, images=(), max_tokens=800):
            seen["max_tokens"] = max_tokens
            seen["messages"] = len(messages)
            yield " "

    result = asyncio.run(prime_stream(FakeProvider()))
    assert result.ok and seen == {"max_tokens": 1, "messages": 2}


def test_readahead_prime_is_prefix_locked_to_canonical_system_and_frame():
    from voxclick.readahead import canonical_system, prime_stream
    from voxclick.brain.loop import BrainConfig
    from voxclick.brain.prompt import system_prompt
    from voxclick.types import Frame

    seen = {}

    class FakeProvider:
        async def stream(self, messages, *, images=(), max_tokens=800):
            seen["system"] = messages[0].content
            seen["user"] = messages[1].content
            seen["images"] = len(images)
            seen["max_tokens"] = max_tokens
            yield " "

    cfg = BrainConfig(platform="windows", language="hi", plans=True)
    system = canonical_system(cfg)
    assert system == system_prompt(
        cfg.coordinate_space,
        pointer=True,
        elements=bool(cfg.a11y_first),
        guide=False,
        platform="windows",
        language="hi",
        app_client=False,
        draw=True,
        draw_visible=False,
        voice_profile="",
        plans=True,
        named_tools=False,
        reminders=False,
        lite_mode=False,
    )
    frame = Frame(jpeg=b"\xff\xd8\xff", width=8, height=8, t=0.0)
    result = asyncio.run(
        prime_stream(FakeProvider(), frame=frame, system=system, user="Ready.")
    )
    assert result.ok
    assert seen["system"] == system
    assert seen["user"] == "Ready."
    assert seen["images"] == 1
    assert seen["max_tokens"] == 1


# --------------------------------------------------------------- 3D stage
def test_explain3d_resolve_and_loopback_server():
    assert explain3d.resolve("show me a 3D DNA helix")["model"] == "helix"
    assert explain3d.resolve("open a torus 3d model")["model"] == "torus"
    assert explain3d.resolve("what time is it") is None
    health = explain3d.health()
    assert health["status"] == 200 and health["bytes"] > 10000
    url = explain3d.serve_url("helix", title="DNA double helix")
    assert "model=helix" in url and f"127.0.0.1:{health['port']}" in url


# --------------------------------------------------------------- webcam
def test_webcam_question_detection():
    assert webcam.is_webcam_question("can you see me on camera?")
    assert not webcam.is_webcam_question("what time is it?")
    assert webcam.health(99)["ok"] is False  # graceful failure, no crash


# --------------------------------------------------------------- voice ID
def _tone(freq: float, seconds: float = 0.7, sr: int = 16000) -> bytes:
    t = np.arange(int(sr * seconds)) / sr
    x = 0.35 * np.sin(2 * np.pi * freq * t) + 0.12 * np.sin(2 * np.pi * freq * 2.3 * t)
    return (x * 32767).astype("<i2").tobytes()


def test_voice_id_enroll_verify_and_reset(tmp_path: Path):
    mgr = VoiceId(tmp_path / "voiceprint.json")
    assert not mgr.status()["enrolled"]
    assert mgr.verify(_tone(140))["status"] == "not_enrolled"
    mgr.enroll([_tone(140), _tone(145), _tone(138)])
    assert mgr.status()["enrolled"]
    same = mgr.verify(_tone(142))
    other = mgr.verify(_tone(620))
    assert same["accepted"] and same["score"] > other["score"]
    assert (tmp_path / "voiceprint.json").read_text(encoding="utf-8").count("vector") == 1
    mgr.reset()
    assert not mgr.status()["enrolled"]


# --------------------------------------------------------------- documents
def test_document_reading_and_redaction(tmp_path: Path):
    p = tmp_path / "notes.md"
    p.write_text("# Report\ncard 4111 1111 1111 1111\npassword=hunter2\n", encoding="utf-8")
    out = read(p)
    assert out["type"] == "md" and out["items"] == 3
    assert "4111" not in out["text"] and "hunter2" not in out["text"]
    assert out["truncated"] is False
    bad = tmp_path / "blob.bin"
    bad.write_bytes(b"\x00\x01")
    with pytest.raises(DocumentError):
        read(bad)


# --------------------------------------------------------------- PC care & notes
def test_pc_care_and_whats_new():
    snap = pc_care.health()
    assert "disks" in snap and "memory" in snap and "links" in snap
    assert pc_care.diagnose("where are startup apps")["links"][0]["uri"] == "ms-settings:appsfeatures-start"
    notes = json.loads(whats_new.notes(json_ready=True))
    assert any(s["section"] == "Live 3D Lessons" for s in notes["sections"])
    assert "VOXCLICK" in whats_new.render_html()


def test_power_pipeline_registers_extra_tools():
    from voxclick.tools.pipeline import build_pipeline

    pipe = build_pipeline(None, profile="power")
    for name in ("read_document", "pc_care", "explain3d", "webcam_health"):
        assert pipe.registry.get(name) is not None


# --------------------------------------------------------------- harness wiring
def test_strict_action_policy_caps_guessed_batch_to_one_step():
    from tests.test_brain import make

    script = 'click 10 10\nclick 20 20\ndone "all done"\n'
    brain, _, backend, _ = make(script, strict_action_policy=True, max_turns=1)
    asyncio.run(brain.run("Click both buttons"))
    assert sum(e.kind == "mouse_down" for e in backend.posted) == 1


def test_non_strict_batch_still_runs_every_line():
    from tests.test_brain import make

    script = 'click 10 10\nclick 20 20\ndone "all done"\n'
    brain, _, backend, _ = make(script, max_turns=1)
    asyncio.run(brain.run("Click both buttons"))
    assert sum(e.kind == "mouse_down" for e in backend.posted) == 2
