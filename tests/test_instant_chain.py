"""P0-5: chained instant commands split into zero-model command lines."""

from __future__ import annotations

import asyncio

from freefall import instant
from freefall.providers.local import LocalProvider


def test_split_on_and_each_clause_starts_with_a_verb():
    assert instant.split_clauses("open Brave and open GitHub") == [
        "open Brave",
        "open GitHub",
    ]


def test_split_on_comma_and_then():
    assert instant.split_clauses("open Brave, then open GitHub") == [
        "open Brave",
        "open GitHub",
    ]


def test_split_two_indifferent_clauses():
    assert instant.split_clauses("scroll down and next tab") == [
        "scroll down",
        "next tab",
    ]


def test_and_inside_quoted_text_does_not_split():
    assert instant.split_clauses('type "hello and world"') is None


def test_apostrophe_is_not_a_quote():
    assert instant.split_clauses("type don't and open Brave") == [
        "type don't",
        "open Brave",
    ]


def test_non_verb_after_connector_stays_on_the_planner():
    assert instant.split_clauses("open Brave and then dark mode") is None
    assert instant.split_clauses("type hello and world") is None


def test_single_command_is_not_a_chain():
    assert instant.split_clauses("open Brave") is None
    assert instant.match_chain("open Brave") is None


def test_match_chain_returns_one_intent_per_clause():
    intents = instant.match_chain("open Brave and open GitHub")
    assert intents is not None
    assert [i.kind for i in intents] == ["open", "open"]
    assert [i.text for i in intents] == ["Brave", "GitHub"]


def test_match_chain_rejects_a_clause_the_instant_grammar_cannot_match():
    assert instant.match_chain("open Brave and turn on dark mode") is None


def test_plan_chain_emits_all_lines_in_spoken_order():
    intents = instant.match_chain("open Brave and press cmd+t")
    assert intents is not None
    lines = instant.plan_chain(intents, 1280, 720)
    assert lines == ['open "Brave"', "press cmd+t"]


def test_local_provider_uses_the_chain_without_a_model():
    provider = LocalProvider()
    lines = provider.lines("open Brave and open GitHub")
    assert lines is not None
    assert lines == ['open "Brave"', 'open "GitHub"']


def test_local_provider_falls_back_when_a_clause_needs_a_model():
    provider = LocalProvider()
    lines = provider.lines("open Brave and turn on dark mode")
    assert lines is None


# S1-1: mixed / partial clause routing -------------------------------------

def test_partial_chain_returns_matched_prefix_and_planner_remainder():
    matched, remainder = instant.match_chain_partial("open Brave and summarize my screen")
    assert [i.kind for i in matched] == ["open"]
    assert [i.text for i in matched] == ["Brave"]
    assert remainder == "summarize my screen"


def test_partial_chain_handles_connector_before_unmatched_clause():
    matched, remainder = instant.match_chain_partial("open Brave and turn on dark mode")
    assert [i.text for i in matched] == ["Brave"]
    assert remainder == "turn on dark mode"


def test_partial_chain_none_when_nothing_in_front_is_instant():
    assert instant.match_chain_partial("summarize my screen and open Brave") is None
    assert instant.match_chain_partial("open Brave") is None


def test_type_first_chain_stays_on_the_planner():
    # "type" is greedy: the connector may be part of the dictated text.
    assert instant.match_chain("type hello and open Brave") is None
    assert instant.match_chain_partial("type hello and open Brave") is None
    assert instant.match("type hello and open Brave") is None


def test_open_then_type_is_still_a_safe_chain():
    intents = instant.match_chain("open Brave and type hello")
    assert intents is not None
    assert [i.kind for i in intents] == ["open", "type"]
    assert instant.plan_chain(intents, 1280, 720) == ['open "Brave"', 'type "hello"']


# S1-3: the session's own routing of a mixed sentence ----------------------

def _session(tmp_path):
    from freefall.config import Config
    from freefall.server.session import Session

    return Session(Config(provider="fake", decider="fake", data_dir=str(tmp_path)))


def test_a_mixed_sentence_runs_its_prefix_and_keeps_only_the_tail(tmp_path):
    s = _session(tmp_path)
    try:
        intents, remainder = s.match_instant("open Brave and summarize my screen")
        assert [i.kind for i in intents] == ["open"] and remainder == "summarize my screen"
    finally:
        asyncio.run(s.close())


def test_a_search_tail_stays_one_planner_task(tmp_path):
    # Not "open Safari" then a second request: the tail is the browser task.
    s = _session(tmp_path)
    try:
        assert s.match_instant("open Safari and search for kites") == (None, "")
        assert s.match_instant("open Safari and play Despacito") == (None, "")
        # An instant tail is a real chain, not a planner remainder.
        assert [i.kind for i in s.match_instant("open Safari and type hello")[0]] == ["open", "type"]
    finally:
        asyncio.run(s.close())


def test_the_planner_is_handed_the_tail_not_the_whole_sentence(tmp_path):
    s = _session(tmp_path)
    handed = []
    s._start_planner = lambda text, **kw: handed.append(text)
    try:
        assert asyncio.run(
            s.continue_with_remainder("summarize my screen", provider="openrouter:test")
        ) is True
    finally:
        asyncio.run(s.close())
    assert handed == ["summarize my screen"]


def test_a_mixed_sentence_is_dropped_for_a_private_target_app(tmp_path):
    s = _session(tmp_path)
    s.target_app, s.capture_mode = "Safari", "app"
    try:
        assert s.match_instant("open Brave and summarize my screen") == (None, "")
    finally:
        asyncio.run(s.close())


# S1-2: spoken numbers, calculator, reminders ------------------------------

def test_spoken_numbers_convert_to_digits():
    from freefall.brain import numbers

    assert numbers.numbers_to_digits("thirty five") == "35"
    assert numbers.numbers_to_digits("one hundred and twenty") == "120"
    assert numbers.numbers_to_digits("two thousand twenty six") == "2026"
    assert numbers.numbers_to_digits("five point five") == "5.5"
    assert numbers.numbers_to_digits("open notepad") == "open notepad"


def test_spoken_arithmetic_is_parsed_safely():
    from freefall.brain import numbers

    assert numbers.parse_arithmetic("thirty five times forty four") == ("35*44", "1540")
    assert numbers.parse_arithmetic("30 plus 44") == ("30+44", "74")
    assert numbers.parse_arithmetic("what is 12 divided by 4 on the calculator") == ("12/4", "3")
    assert numbers.parse_arithmetic("__import__('os').system('echo hi')") is None
    assert numbers.parse_arithmetic("10 divided by 0") is None


def test_calculator_chain_runs_without_a_model():
    intents = instant.match_chain("open the calculator and do thirty five times forty four")
    assert intents is not None
    assert [i.kind for i in intents] == ["open", "calculate"]
    assert intents[1].text == "35*44"
    assert intents[1].answer == "1540"
    assert instant.plan_chain(intents, 1280, 720) == [
        'open "calculator"',
        'type "35*44="',
        'say "1540"',
    ]


def test_plain_calculate_opens_the_calculator():
    intent = instant.match("do thirty five times forty four")
    assert intent is not None and intent.kind == "calculate"
    assert instant.plan(intent, 1280, 720) == [
        'open "Calculator"',
        'type "35*44="',
        'say "1540"',
    ]


def test_spoken_reminder_matches_without_a_model():
    intent = instant.match("remind me in five minutes to stretch")
    assert intent is not None and intent.kind == "remind"
    assert intent.text == "stretch"
    assert intent.when == "in 5 minutes"
    to_first = instant.match("remind me to stretch at six pm")
    assert to_first is not None and to_first.kind == "remind"
    assert to_first.text == "stretch" and to_first.when == "at 6 pm"


def test_reminder_time_does_not_match_non_time_words():
    assert instant.match("remind me in the morning to stretch") is None
