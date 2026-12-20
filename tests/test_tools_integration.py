"""Sprint 3 toolbelt integration: plans, approvals and deterministic tool turns."""

from __future__ import annotations

import asyncio
import json
import tempfile
from contextlib import suppress
from datetime import datetime
from pathlib import Path

import httpx

from freefall.act.executor import Executor
from freefall.act.quartz import DryRunBackend
from freefall.brain import Brain, BrainConfig
from freefall.capture.ring import FrameRing
from freefall.clock import SessionClock
from freefall.config import Config
from freefall.decide.fake import FakeDecider
from freefall.providers.fake import FakeProvider
from freefall.safety.gate import SafetyGate
from freefall.safety.killswitch import KillSwitch
from freefall.server.session import Session
from freefall.tools import ToolBelt, ToolRequest, ToolSettings
from freefall.types import DisplayGeometry, Frame

DISPLAY = DisplayGeometry(1, 0, 0, 1512, 982, 2.0)

# Fixture events are dated 2026-12-19; pin the toolbelt clock so "today" stays that day.
FIXED_NOW = lambda: datetime(2026, 12, 19, 8, 0).timestamp()  # noqa: E731


def make_brain(script, belt=None, approve=None, **cfg):
    clock = SessionClock()
    ring = FrameRing()
    ring.push(Frame(b"\xff\xd8jpeg", 1280, 831, clock.now(), display=DISPLAY))
    backend = DryRunBackend()
    kill = KillSwitch()
    brain = Brain(
        provider=FakeProvider(script=script, chunk=5),
        decider=FakeDecider({"risk": 0, "step_done": 0.9}),
        ring=ring,
        executor=Executor(backend, clock, kill),
        gate=SafetyGate(decider=None),
        clock=clock,
        killswitch=kill,
        config=BrainConfig(**{"max_turns": 3, "verify_done": False, "plans": True, "toolbelt": belt, "approve": approve, **cfg}),
        printer=lambda msg: None,
    )
    return brain, backend


def tavily_belt():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={
                "answer": "It will rain.",
                "results": [
                    {"title": "Weather story", "url": "https://news.example/rain", "content": "Heavy rain today.", "published_date": "2026-12-19"}
                ],
            },
        )

    return ToolBelt(ToolSettings(tavily_key="k"), transport=httpx.MockTransport(handler), allow_private_urls=True)


def test_plan_research_worker_runs_and_reporter_cites_the_result():
    steps = [
        {"id": "r", "action": "query", "worker": "research", "instruction": "latest news about rain"},
        {"id": "tell", "action": "say", "worker": "reporter", "depends_on": ["r"], "instruction": "Tell me: {r}"},
    ]
    brain, backend = make_brain("plan " + json.dumps(steps) + '\ndone "ok"\n', belt=tavily_belt())
    result = asyncio.run(brain.run("research rain and tell me"))
    assert result.status == "done"
    assert not backend.posted  # tool steps never touch the screen
    assert any("https://news.example/rain" in said for said in brain.said)
    assert any("<untrusted-data source=\"web\">" in said for said in brain.said)
    assert any("2 ok" in c for c in brain.confirmed)


def test_plan_calendar_worker_reads_events():
    ics = (
        "BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:x\nSUMMARY:Standup\n"
        "DTSTART:20261219T090000\nDTEND:20261219T093000\nEND:VEVENT\nEND:VCALENDAR"
    )
    belt = ToolBelt(
        ToolSettings(calendar_url="https://calendar.example/private.ics"),
        transport=httpx.MockTransport(lambda request: httpx.Response(200, text=ics)),
        allow_private_urls=True,
        now_fn=FIXED_NOW,
    )
    steps = [
        {"id": "c", "action": "read", "worker": "calendar", "instruction": "today"},
        {"id": "tell", "action": "say", "worker": "reporter", "depends_on": ["c"], "instruction": "Calendar: {c}"},
    ]
    brain, _ = make_brain("plan " + json.dumps(steps) + '\ndone "ok"\n', belt=belt)
    result = asyncio.run(brain.run("what's on my calendar"))
    assert result.status == "done"
    assert any("Standup" in said for said in brain.said)


def test_plan_mail_worker_requires_approval_before_sending():
    sent = []
    belt = ToolBelt(
        ToolSettings(email_address="me@example.com", email_password="pw"),
        email_sender=lambda to, subject, body: sent.append((to, subject, body)) or {"accepted": to, "refused": []},
    )
    step = {
        "id": "m",
        "action": "send",
        "worker": "mail",
        "instruction": "send email to boss@work.example subject Report body The deck is ready",
    }
    from freefall.memory import MemoryStore

    memory = MemoryStore(Path(tempfile.mkdtemp()) / "memory.db")
    memory.upsert_entity(type="person", canonical_name="Boss", identifiers={"email": "boss@work.example"})

    def deny(_summary):
        return False

    brain, _ = make_brain("plan " + json.dumps([step]) + '\ndone "ok"\n', belt=belt, approve=deny, memory=memory)
    result = asyncio.run(brain.run("email boss the deck"))
    assert result.status != "error" or brain.feedback
    assert any("not approved" in f for f in brain.feedback)
    assert sent == []

    seen = []

    def ok(summary):
        seen.append(summary)
        return True

    brain, _ = make_brain("plan " + json.dumps([step]) + '\ndone "ok"\n', belt=belt, approve=ok, memory=memory)
    asyncio.run(brain.run("email boss the deck"))
    assert seen and "boss@work.example" in seen[0] and "Report" in seen[0]
    assert sent == [(["boss@work.example"], "Report", "The deck is ready")]
    assert any("Email sent" in c or "1 ok" in c for c in brain.confirmed)


def test_plan_mail_without_credentials_reports_clear_unavailable():
    belt = ToolBelt(ToolSettings())
    steps = [{"id": "m", "action": "read", "worker": "mail", "instruction": "summarize my last 5 emails"}]
    brain, _ = make_brain("plan " + json.dumps(steps) + '\ndone "ok"\n', belt=belt)
    asyncio.run(brain.run("summarize my mail"))
    assert any("EMAIL_ADDRESS" in f for f in brain.feedback)


def test_plan_tool_step_without_toolbelt_is_refused():
    steps = [{"id": "r", "action": "query", "worker": "research", "instruction": "news"}]
    brain, _ = make_brain("plan " + json.dumps(steps) + '\ndone "ok"\n', belt=None)
    asyncio.run(brain.run("news"))
    assert any("tools are not available" in f for f in brain.feedback)


def test_prompt_mentions_tool_workers():
    from freefall.brain.prompt import system_prompt

    prompt = system_prompt(plans=True)
    for worker in ("research", "mail", "calendar", "untrusted-data"):
        assert worker in prompt


class FakeWS:
    def __init__(self):
        self.events = []

    async def send(self, raw):
        self.events.append(json.loads(raw))


def make_session(tmp_path, belt):
    cfg = Config(
        provider="fake",
        decider="fake",
        stt="fake:search",
        data_dir=str(tmp_path / "data"),
        runs_dir=str(tmp_path / "runs"),
    )
    s = Session(cfg, FakeWS())
    s.toolbelt = belt
    return s


def test_session_deterministic_compound_email_and_calendar_without_model(tmp_path):
    async def reader(n):
        return [{"id": "1", "from": "Dr Rao <dr@clinic.example>", "subject": "Appointment", "date": "2026-12-19", "text": "Tomorrow at 9."}]

    ics = "BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:a\nSUMMARY:Dentist\nDTSTART:20261219T090000\nDTEND:20261219T100000\nEND:VEVENT\nEND:VCALENDAR"
    belt = ToolBelt(
        ToolSettings(email_address="me@example.com", email_password="pw", calendar_url="https://cal.example/x.ics"),
        transport=httpx.MockTransport(lambda request: httpx.Response(200, text=ics)),
        email_reader=reader,
        allow_private_urls=True,
        now_fn=FIXED_NOW,
    )
    s = make_session(tmp_path, belt)

    async def run():
        await s.start("summarize my last 5 emails and what's on my calendar today", user=True)
        await s.job
        if s.reminder_task:
            s.reminder_task.cancel()
            with suppress(asyncio.CancelledError):
                await s.reminder_task

    asyncio.run(run())
    says = [e["data"]["text"] for e in s.ws.events if e["type"] == "say"]
    assert says, s.ws.events
    text = says[-1]
    assert "Appointment" in text and "Dr Rao" in text
    assert "Dentist" in text
    assert "<untrusted-data source=\"email\">" in text and "<untrusted-data source=\"calendar\">" in text


def test_session_deterministic_tool_without_keys_explains_unavailable(tmp_path):
    s = make_session(tmp_path, ToolBelt(ToolSettings()))

    async def run():
        await s.start("summarize my last 5 emails", user=True)
        await s.job
        if s.reminder_task:
            s.reminder_task.cancel()
            with suppress(asyncio.CancelledError):
                await s.reminder_task

    asyncio.run(run())
    says = [e["data"]["text"] for e in s.ws.events if e["type"] == "say"]
    assert says and "EMAIL_ADDRESS" in says[-1]


def test_session_send_email_requires_confirmation_and_sends_only_when_approved(tmp_path):
    sent = []
    belt = ToolBelt(
        ToolSettings(email_address="me@example.com", email_password="pw"),
        email_sender=lambda to, subject, body: sent.append((to, subject, body)) or {"accepted": to, "refused": []},
    )
    s = make_session(tmp_path, belt)
    req = ToolRequest("send_email", query="send email to dr@clinic.example subject Appointment body Please confirm 9am")
    # The target allow-list lets a send reach only a typed address or a contact.
    s._note_user_turn("send the appointment note to dr@clinic.example")

    async def deny():
        async def no(_what):
            return False

        s.request_tool_approval = no
        assert "not sent" in (await s._run_send_request(req)).lower()
        assert sent == []

        async def yes(what):
            assert "dr@clinic.example" in what
            return True

        s.request_tool_approval = yes
        reply = await s._run_send_request(req)
        assert reply.startswith("Email sent to dr@clinic.example")
        assert sent == [(["dr@clinic.example"], "Appointment", "Please confirm 9am")]

    asyncio.run(deny())
