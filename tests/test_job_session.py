from __future__ import annotations

from voxclick.agent.events import EventEmitter
from voxclick.agent.llm import LLMMessage, ToolCall
from voxclick.config import Config
from voxclick.job_session import JobSession, load_checkpoint
from voxclick.job_workspace import JobWorkspace


def test_job_session_events_steps_and_checkpoint_round_trip(tmp_path):
    cfg = Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))
    ws = JobWorkspace.create(cfg.data_dir, "Session round trip")
    emitter = EventEmitter()
    session = JobSession(ws, emitter=emitter, max_steps=5)

    session.start("Session round trip", attachments=["a.txt"])
    session.plan(["Gather data", "Write report"])
    session.begin_step(1, "Step 1")
    session.tool_event("call_1", "list_files", "running", summary="list_files .", args={"path": "."})
    session.tool_event("call_1", "list_files", "success", summary="list_files .", result="tmp/", duration=12)

    messages = [
        LLMMessage(role="user", content="hello"),
        LLMMessage(
            role="assistant",
            content="",
            tool_calls=[ToolCall(id="call_1", name="list_files", arguments={"path": "."})],
        ),
        LLMMessage(role="tool", content="[list_files result]\ntmp/", tool_call_id="call_1", name="list_files"),
    ]
    path = session.checkpoint(messages)
    assert path.is_file()
    assert path.parent.name == ".clicky"

    loaded = load_checkpoint(ws)
    assert loaded is not None
    assert loaded["step"] == 1
    assert loaded["job_id"] == ws.job_id
    assert loaded["messages"][1]["tool_calls"][0]["name"] == "list_files"

    restored = session.load_messages()
    assert restored == messages

    types = [event["type"] for event in emitter.events]
    assert types[0] == "job"
    assert "plan" in types
    assert "tool" in types
    tool_events = [e for e in emitter.events if e["type"] == "tool"]
    assert tool_events[0]["status"] == "running"
    assert tool_events[1]["status"] == "success"
    assert tool_events[1]["duration"] == 12

    session.finish({"job_id": ws.job_id, "title": ws.objective, "status": "completed", "answer": "done", "artifacts": []})
    assert emitter.last("done")["status"] == "completed"
    assert emitter.last("result")["answer"] == "done"

    durable = ws.read_events()
    kinds = [entry["type"] for entry in durable]
    assert "job_started" in kinds
    assert "plan" in kinds
    assert "tool_ok" in kinds


def test_job_session_waiting_and_failure_states(tmp_path):
    cfg = Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))
    ws = JobWorkspace.create(cfg.data_dir, "Waiting job")
    emitter = EventEmitter()
    session = JobSession(ws, emitter=emitter)
    session.start()
    session.finish(
        {"job_id": ws.job_id, "status": "waiting", "answer": "Need login", "artifacts": []},
        waiting={"reason": "sign_in"},
    )
    assert emitter.last("done")["status"] == "waiting"
    assert emitter.last("job")["status"] == "waiting"

    failing = JobSession(ws, emitter=emitter)
    failing.fail("boom")
    assert emitter.last("done")["status"] == "failed"
    assert emitter.last("error")["message"] == "boom"
    assert any(entry["type"] == "job_failed" for entry in ws.read_events())
