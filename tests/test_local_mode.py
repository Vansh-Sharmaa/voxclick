"""Local-only mode: zero-key, zero-network commands planned in code."""

import asyncio

import pytest

from brain_host import as_brain_host
from test_instant import NoNetwork, ack, client, send, until

from voxclick import local_mode
from voxclick.commands import Command, parse_line
from voxclick.elements import ElementTable
from voxclick.providers import get_provider
from voxclick.providers.local import LocalProvider
from voxclick.types import Message


def make_table():
    return ElementTable(
        "t1",
        5,
        1000,
        800,
        {
            1: {"role": "AXButton", "x": 10, "y": 20, "w": 100, "h": 40, "title": "Save"},
            2: {"role": "AXButton", "x": 200, "y": 20, "w": 100, "h": 40, "title": "Cancel"},
            3: {"role": "AXTextField", "x": 10, "y": 100, "w": 300, "h": 30, "title": "Name"},
            4: {"role": "AXButton", "x": 500, "y": 500, "w": 10, "h": 10, "title": "Save as"},
        },
    )


def test_is_local_accepts_vendor_aliases():
    assert local_mode.is_local("local")
    assert local_mode.is_local("local-only")
    assert local_mode.is_local("offline")
    assert not local_mode.is_local("ollama:qwen")
    assert not local_mode.is_local("")


def test_find_element_exact_beats_prefix_and_skips_disabled():
    table = make_table()
    hit = local_mode.find_element(table, "save")
    assert hit is not None and hit[0] == 1
    hit = local_mode.find_element(table, "save as")
    assert hit is not None and hit[0] == 4
    hit = local_mode.find_element(table, "cancel")
    assert hit is not None and hit[0] == 2
    table.elements[2]["enabled"] = False
    assert local_mode.find_element(table, "cancel") is None


def test_find_element_tie_is_ambiguous():
    table = ElementTable(
        "t",
        1,
        100,
        100,
        {
            1: {"role": "AXButton", "x": 0, "y": 0, "w": 10, "h": 10, "title": "Open"},
            2: {"role": "AXButton", "x": 20, "y": 0, "w": 10, "h": 10, "title": "Open"},
        },
    )
    assert local_mode.find_element(table, "open") is None


@pytest.mark.parametrize(
    "text, expected",
    [
        ("click Save", "press #1"),
        ("press Cancel", "press #2"),
        ("tap Save as", "press #4"),
        ("double click Cancel", "double 250 40"),
        ("right click Cancel", "click 250 40 right"),
        ('type "hello world" into Name', 'type #3 "hello world"'),
        ("type hello into Name", 'type #3 "hello"'),
    ],
)
def test_plan_local_element_commands_parse_as_valid_lines(text, expected):
    table = make_table()
    lines = local_mode.plan_local(text, table)
    assert lines == [expected]
    cmd = parse_line(lines[0], width=1000, height=800, elements=table)
    assert isinstance(cmd, Command), cmd


def test_show_numbers_labels_actionable_elements_and_hide_clears():
    table = make_table()
    lines = local_mode.plan_local("show numbers", table)
    assert lines is not None and len(lines) == 4
    assert lines[0] == 'label 60 40 "1"'
    for line in lines:
        assert isinstance(parse_line(line, width=1000, height=800), Command)
    assert local_mode.plan_local("hide numbers", table) == ["clear"]
    assert local_mode.plan_local("clear numbers", table) == ["clear"]


def test_unknown_or_table_less_requests_return_none():
    table = make_table()
    assert local_mode.plan_local("write a summary of this page", table) is None
    assert local_mode.plan_local("show numbers", None) is None
    assert local_mode.plan_local("click Save", None) is None


def test_local_provider_is_registered_and_plans_instant_commands():
    provider = get_provider("local")
    assert isinstance(provider, LocalProvider)
    assert provider.supports_images is False

    async def collect(task):
        out = []
        async for chunk in provider.stream([Message("system", "x"), Message("user", f"Task: {task}\nframes")]):
            out.append(chunk)
        return "".join(out)

    text = asyncio.run(collect("scroll down"))
    assert text.startswith("scroll ") and 'done "local mode"' in text
    text = asyncio.run(collect("what is on my screen?"))
    assert "say " in text and "Pick a model" in text


def test_session_local_mode_runs_instant_and_refuses_model_tasks(monkeypatch):
    as_brain_host(monkeypatch, "macos")
    NoNetwork(monkeypatch)

    async def run():
        async with client("background", provider="local") as (ws, s):
            assert s.cfg.provider == "local"
            await send(ws, "client.state", held=[], frontmost_app="Safari")
            await send(ws, "input.text.append", text="scroll down")
            started = await until(ws, "computer.safety.started")
            finished = await until(ws, "computer.safety.finished", cmd_id=started["cmd_id"])
            assert finished["outcome"] == "allow"
            c = (await until(ws, "computer.commands"))["cmds"][0]
            assert c["line"].startswith("scroll ")
            await ack(ws, c)
            assert (await until(ws, "task.updated", state="done"))["title"] == "scroll down"

            await send(ws, "input.text.append", text="summarize this article")
            assert (await until(ws, "task.updated", state="done"))["title"] == "summarize this article"
            err = await until(ws, "error", code="local")
            assert "Local mode has no model" in err["message"]
            await asyncio.wait_for(s.job, 1)

    asyncio.run(run())
