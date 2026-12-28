"""Tests for JobWorkspace, GoalStore workspace integration, lesson_bundle, and explain3d persistence."""

from __future__ import annotations

import json
import time

from voxclick import explain3d
from voxclick.brain.harness import GoalStore
from voxclick.explain_lesson import LessonBeat, LessonState
from voxclick.job_workspace import JobWorkspace, slugify
from voxclick.lesson_bundle import (
    lesson_bundle_path,
    lesson_state_from_bundle,
    list_lesson_bundles,
    load_lesson_bundle,
    save_lesson_bundle,
)


def test_job_workspace_layout_logging_and_reverse_chronological_index(tmp_path):
    ws1 = JobWorkspace.create(tmp_path, "Build quarterly report!", job_id="job1", acceptance="PDF exported")
    assert ws1.root == tmp_path / "jobs" / "build-quarterly-report-job1"
    assert ws1.output_dir.is_dir()
    assert ws1.tmp_dir.is_dir()
    assert ws1.report_path.is_file()
    assert ws1.events_path.is_file()
    assert ws1.steps_path.is_file()
    assert ws1.work_index_path.is_file()

    ws1.log_event("started", "Initialized workspace", tool="test")
    ws1.log_step(1, "Collected metrics", rows=42)
    assert len(ws1.read_events()) == 1
    assert ws1.read_events()[0]["type"] == "started"
    assert ws1.read_steps()[0]["step"] == 1
    assert ws1.read_steps()[0]["data"]["rows"] == 42

    ws2 = JobWorkspace.create(tmp_path, "Second task", job_id="job2")
    ws3 = JobWorkspace.create(tmp_path, "Third task", job_id="job3")

    work_text = (tmp_path / "jobs" / "WORK.md").read_text(encoding="utf-8")
    idx3 = work_text.index("job3")
    idx2 = work_text.index("job2")
    idx1 = work_text.index("job1")
    assert idx3 < idx2 < idx1

    # Updating ws1 must update in-place without duplicating its entry.
    ws1.finalize("completed", "Exported report.pdf")
    work_after = (tmp_path / "jobs" / "WORK.md").read_text(encoding="utf-8")
    assert work_after.count("<!-- job:job1 -->") == 1
    assert "[completed] **Build quarterly report!** (`job1`)" in work_after
    assert "Exported report.pdf" in ws1.report_path.read_text(encoding="utf-8")

    reopened = JobWorkspace.open(tmp_path, "job1")
    assert reopened is not None
    assert reopened.root == ws1.root
    assert JobWorkspace.open(tmp_path, "missing") is None


def test_slugify_edge_cases():
    assert slugify("Hello, World! 123") == "hello-world-123"
    assert slugify("   ---   ") == "job"
    assert len(slugify("a " * 40, max_len=20)) <= 20


def test_goal_store_optional_workspace_lifecycle(tmp_path):
    # Without use_workspace=True, no jobs/ directory is created by default.
    plain = GoalStore(tmp_path / "plain")
    g_plain = plain.create("Plain goal")
    plain.checkpoint(g_plain.id, "step 1")
    plain.complete(g_plain.id, "done")
    assert plain.workspace(g_plain.id) is None
    assert not (tmp_path / "plain" / "jobs").exists()

    # With use_workspace=True, lifecycle events and steps are logged to JobWorkspace.
    store = GoalStore(tmp_path / "ws", use_workspace=True)
    g1 = store.create("Draft release notes", acceptance="notes.md saved", max_steps=3)
    ws1 = store.workspace(g1.id)
    assert ws1 is not None
    assert ws1.root.is_dir()
    assert any(e["type"] == "goal_created" for e in ws1.read_events())

    store.checkpoint(g1.id, "Gathered commits")
    assert len(ws1.read_steps()) == 1
    assert ws1.read_steps()[0]["note"] == "Gathered commits"

    # Replacing active goal finalizes previous workspace as cancelled.
    g2 = store.create("Urgent hotfix", replace=True, max_steps=2)
    assert "replaced by new goal" in ws1.report_path.read_text(encoding="utf-8")
    assert "[cancelled]" in ws1.work_index_path.read_text(encoding="utf-8")

    # Exhausting step budget marks goal blocked and finalizes workspace as blocked.
    store.checkpoint(g2.id, "Attempt 1")
    blocked = store.checkpoint(g2.id, "Attempt 2")
    assert blocked.status == "blocked"
    ws2 = store.workspace(g2.id)
    assert ws2 is not None
    assert "[blocked]" in ws2.work_index_path.read_text(encoding="utf-8")

    # Reloaded GoalStore still finds existing workspace on disk.
    reloaded = GoalStore(tmp_path / "ws", use_workspace=True)
    assert reloaded.workspace(g2.id) is not None


def test_lesson_bundle_save_load_and_list(tmp_path):
    state = LessonState(
        token="motor-01",
        title="Electric motor",
        beats=[
            LessonBeat(("TITLE Electric motor", "ADD magnet north at=-2,0"), "Two magnets face each other."),
            LessonBeat(("ADD loop coil at=0,0",), "Current spins the coil."),
        ],
        applied=1,
        speed=1.3,
        paused=False,
        revision=3,
        threejs_code="console.log('ok');",
        threejs_say="Interactive motor",
    )
    saved_path = save_lesson_bundle(tmp_path, state)
    assert saved_path == tmp_path / "lessons" / "motor-01" / "lesson.json"
    assert saved_path.is_file()

    loaded = load_lesson_bundle(tmp_path, "motor-01")
    assert loaded is not None
    assert loaded["title"] == "Electric motor"
    assert len(loaded["beats"]) == 2
    assert loaded["speed"] == 1.3

    reconstructed = lesson_state_from_bundle(loaded)
    assert reconstructed.token == "motor-01"
    assert reconstructed.beats[0].lines == ("TITLE Electric motor", "ADD magnet north at=-2,0")
    assert reconstructed.beats[1].say == "Current spins the coil."

    # Save a second newer lesson from a dict and verify newest-first listing.
    time.sleep(0.02)
    save_lesson_bundle(
        tmp_path,
        {"title": "Solar system", "beats": [{"lines": ["ADD sphere sun"], "say": "The sun."}]},
        lesson_id="orrery-02",
    )
    # Corrupt directory should be skipped gracefully.
    bad_dir = tmp_path / "lessons" / "broken"
    bad_dir.mkdir(parents=True, exist_ok=True)
    (bad_dir / "lesson.json").write_text("{not-json", encoding="utf-8")

    items = list_lesson_bundles(tmp_path)
    assert [item["id"] for item in items] == ["orrery-02", "motor-01"]
    assert items[0]["beats_count"] == 1
    assert items[1]["beats_count"] == 2
    assert load_lesson_bundle(tmp_path, "does-not-exist") is None
    assert load_lesson_bundle(tmp_path, "broken") is None
    assert lesson_bundle_path(tmp_path, "../escape").parent.parent == tmp_path / "lessons"


def test_explain3d_optional_persistence_round_trip(tmp_path):
    token = explain3d.new_lesson("Heat engine", data_dir=tmp_path)
    try:
        idx0 = explain3d.append_beat(["TITLE Heat engine", "ADD box cylinder"], "Heat enters the cylinder.")
        assert idx0 == 0
        explain3d.append_beat(["SET cylinder spin=0.5"], "The piston moves.")
        explain3d.show_beat(0, token)
        explain3d.close_lesson(token)

        bundle_file = tmp_path / "lessons" / token / "lesson.json"
        assert bundle_file.is_file()
        raw = json.loads(bundle_file.read_text(encoding="utf-8"))
        assert raw["title"] == "Heat engine"
        assert len(raw["beats"]) == 2
        assert raw["applied"] == 1
        assert raw["paused"] is True

        # Load into a fresh lesson slot and verify state is restored.
        restored_token = explain3d.load_lesson(token, tmp_path)
        assert restored_token == token
        restored = explain3d.get_state(token)
        assert restored is not None
        assert restored.title == "Heat engine"
        assert len(restored.beats) == 2
        assert restored.applied == 1
    finally:
        explain3d.set_lesson_data_dir(None)
        explain3d.close_lesson(token)
