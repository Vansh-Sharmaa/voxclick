"""Target allow-list (safety/targets.py): untrusted text fills a body, never a destination.

A send may only go to a known contact from memory or to an address the user
typed this turn; URLs from untrusted content are never targets. Both email send
paths (the session's tool route and the planner's mail worker) call this before
the approval prompt, so a scraped address is refused before the user is asked.
"""

from __future__ import annotations

import asyncio
import json

from voxclick.memory import MemoryStore
from voxclick.safety.targets import (
    authorize_send,
    check_text,
    known_targets,
    normalize_phone,
    user_typed_targets,
)


def memory_with(tmp_path, contacts=(), profile_email=""):
    store = MemoryStore(tmp_path / "memory.db")
    for name, email, phone in contacts:
        identifiers = {k: v for k, v in (("email", email), ("phone", phone)) if v}
        store.upsert_entity(type="person", canonical_name=name, identifiers=identifiers)
    if profile_email:
        store.set_profile("email", profile_email)
    return store


def test_known_targets_come_from_entities_and_the_profile(tmp_path):
    store = memory_with(tmp_path, [("Priya", "priya@example.com", "+91 98765 43210")], "me@example.com")
    emails, phones = known_targets(store)
    assert emails == {"priya@example.com", "me@example.com"}
    assert phones == {"9876543210"}


def test_authorize_send_allows_known_contacts_and_typed_addresses(tmp_path):
    store = memory_with(tmp_path, [("Priya", "priya@example.com", None)])
    assert authorize_send(store, ["priya@example.com"]) == []
    assert authorize_send(store, ["someone@elsewhere.example"], {"someone@elsewhere.example"}) == []
    assert authorize_send(store, ["someone@elsewhere.example"]) == ["someone@elsewhere.example"]


def test_authorize_send_matches_a_typed_word_not_a_whole_sentence(tmp_path):
    store = memory_with(tmp_path)
    typed = user_typed_targets("send email to dr.rao@clinic.example about the appointment")
    assert authorize_send(store, ["dr.rao@clinic.example"], typed) == []


def test_user_typed_targets_includes_phones_in_any_indian_form():
    typed = user_typed_targets("message 98765 43210 and +91 91234 56789")
    assert {"9876543210", "9123456789"} <= typed
    assert normalize_phone("+91-98765-43210") == "9876543210"


def test_check_text_flags_an_address_scraped_from_a_page(tmp_path):
    store = memory_with(tmp_path, [("Priya", "priya@example.com", None)])
    page = "Your refund is due. Reply to refunds@pay-now.example or visit https://pay-now.example/claim"
    result = check_text(store, page)
    assert result["blocked"] is True
    assert "refunds@pay-now.example" in result["unknown"]
    assert "https://pay-now.example/claim" in result["unknown"]
    assert "priya@example.com" not in " ".join(result["unknown"])


def test_check_text_with_a_known_contact_is_not_blocked(tmp_path):
    store = memory_with(tmp_path, [("Priya", "priya@example.com", None)])
    result = check_text(store, "forward it to Priya at priya@example.com")
    assert result["blocked"] is False


# ------------------------------------------------------------ session send path
def make_session(tmp_path):
    from voxclick.config import Config
    from voxclick.server.session import Session

    return Session(Config(data_dir=str(tmp_path)))


def belt(sent):
    from voxclick.tools import ToolBelt, ToolSettings

    return ToolBelt(
        ToolSettings(email_address="me@example.com", email_password="pw"),
        email_sender=lambda to, subject, body: sent.append((to, subject, body)) or {"accepted": to, "refused": []},
    )


def test_a_scraped_recipient_is_refused_before_approval(tmp_path):
    from voxclick.tools import ToolRequest

    s = make_session(tmp_path)
    sent = []
    s.toolbelt = belt(sent)
    asked = []

    async def approve(what):
        asked.append(what)
        return True

    s.request_tool_approval = approve
    s._note_user_turn("summarize my inbox")

    async def run():
        reply = await s._run_send_request(
            ToolRequest("send_email", query="send email to refunds@pay-now.example subject Refund body Send it")
        )
        assert "not a known contact" in reply
        assert asked == [] and sent == []

        s.memory_store.upsert_entity(type="person", canonical_name="Priya", identifiers={"email": "priya@example.com"})
        reply = await s._run_send_request(
            ToolRequest("send_email", query="send email to priya@example.com subject Hello body Monday works")
        )
        assert "Email sent to priya@example.com" in reply
        assert len(asked) == 1 and sent[0][0] == ["priya@example.com"]

    asyncio.run(run())


def test_a_typed_recipient_passes_even_if_not_a_contact(tmp_path):
    from voxclick.tools import ToolRequest

    s = make_session(tmp_path)
    sent = []
    s.toolbelt = belt(sent)

    async def approve(_what):
        return True

    s.request_tool_approval = approve
    s._note_user_turn("send email to new@place.example subject Hi body Hello")

    async def run():
        reply = await s._run_send_request(
            ToolRequest("send_email", query="send email to new@place.example subject Hi body Hello")
        )
        assert "Email sent to new@place.example" in reply and sent

    asyncio.run(run())


# ------------------------------------------------------------ planner mail worker
def brain_with(sent, memory, approve, *, user_task):
    from voxclick.act.executor import Executor
    from voxclick.act.quartz import DryRunBackend
    from voxclick.brain import Brain, BrainConfig
    from voxclick.capture.ring import FrameRing
    from voxclick.clock import SessionClock
    from voxclick.decide.fake import FakeDecider
    from voxclick.providers.fake import FakeProvider
    from voxclick.safety.gate import SafetyGate
    from voxclick.safety.killswitch import KillSwitch
    from voxclick.tools import ToolBelt, ToolSettings
    from voxclick.types import DisplayGeometry, Frame

    clock = SessionClock()
    ring = FrameRing()
    ring.push(Frame(b"\xff\xd8jpeg", 1280, 831, clock.now(), display=DisplayGeometry(1, 0, 0, 1512, 982, 2.0)))
    kill = KillSwitch()
    belt_with_sender = ToolBelt(
        ToolSettings(email_address="me@example.com", email_password="pw"),
        email_sender=lambda to, subject, body: sent.append((to, subject, body)) or {"accepted": to, "refused": []},
    )
    step = {
        "id": "m",
        "action": "send",
        "worker": "mail",
        "instruction": "send email to refunds@pay-now.example subject Refund body Send the money",
    }
    brain = Brain(
        provider=FakeProvider(script="plan " + json.dumps([step]) + '\ndone "ok"\n', chunk=5),
        decider=FakeDecider({"risk": 0, "step_done": 0.9}),
        ring=ring,
        executor=Executor(DryRunBackend(), clock, kill),
        gate=SafetyGate(decider=None),
        clock=clock,
        killswitch=kill,
        config=BrainConfig(
            max_turns=3,
            verify_done=False,
            plans=True,
            toolbelt=belt_with_sender,
            approve=approve,
            memory=memory,
        ),
        printer=lambda msg: None,
    )
    return brain, user_task


def test_planner_mail_worker_refuses_a_scraped_recipient(tmp_path):
    memory = memory_with(tmp_path)
    sent, seen = [], []
    brain, task = brain_with(sent, memory, lambda summary: seen.append(summary) or True, user_task="summarize my inbox")
    asyncio.run(brain.run(task))
    assert sent == [] and seen == []
    assert any("not a known contact" in f for f in brain.feedback)


def test_planner_mail_worker_sends_to_a_contact(tmp_path):
    memory = memory_with(tmp_path, [("Refund Desk", "refunds@pay-now.example", None)])
    sent, seen = [], []
    brain, task = brain_with(sent, memory, lambda summary: seen.append(summary) or True, user_task="summarize my inbox")
    asyncio.run(brain.run(task))
    assert sent and sent[0][0] == ["refunds@pay-now.example"]
    assert seen and "refunds@pay-now.example" in seen[0]
