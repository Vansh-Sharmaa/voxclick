"""Indic ITN (brain/numbers.py): Hindi/Telugu numerals, lakh/crore, fractions, money, dates.

The instant path parses these before any model call, so they cost about a
millisecond: "dedh lakh rupees" is ₹1,50,000 and "kal at 6" is tomorrow or
yesterday depending on tense.
"""

from __future__ import annotations

import pytest

from freefall.brain import numbers


@pytest.mark.parametrize(
    "text, expected",
    [
        ("ek", "1"),
        ("do", "2"),
        ("ek sau pandrah", "115"),
        ("pachas", "50"),
        ("oka", "1"),
        ("rendu", "2"),
        ("padhi", "10"),
        ("dedh lakh", "150000"),
        ("dhai crore", "25000000"),
        ("saadhe teen crore", "35000000"),
        ("one hundred and five", "105"),  # English scoring is unchanged
    ],
)
def test_indian_numerals_become_digits(text, expected):
    assert numbers.numbers_to_digits(text) == expected


@pytest.mark.parametrize(
    "text, expected",
    [
        ("five hundred rupees", "₹500"),
        ("dedh lakh rupees", "₹1,50,000"),
        ("sava lakh rupees", "₹1,25,000"),
        ("saadhe teen crore rupees", "₹3,50,00,000"),
        ("teen sau rupees", "₹300"),
        ("one lakh twenty thousand rupees", "₹1,20,000"),
        ("dedh lakh", "dedh lakh"),  # no currency word: not money
    ],
)
def test_money_uses_indian_grouping(text, expected):
    assert numbers.money_to_digits(text) == expected


def test_inr_groups_like_indian_digits():
    assert numbers.inr(150000) == "₹1,50,000"
    assert numbers.inr(1250500.5) == "₹12,50,500.5"
    assert numbers.inr(500) == "₹500"


@pytest.mark.parametrize(
    "text, expected",
    [
        ("day after tomorrow at 6", "in 2 days at 6"),
        ("parso at 9 30", "in 2 days at 9:30"),
        ("kal at 6", "tomorrow at 6"),
        ("kal i sent the report", "yesterday i sent the report"),
    ],
)
def test_normalize_when_reads_indian_day_words(text, expected):
    assert numbers.normalize_when(text) == expected


@pytest.mark.parametrize(
    "text, expected",
    [
        ("thirty five into forty four", ("35*44", "1540")),
        ("dedh lakh plus fifty thousand", ("150000+50000", "200000")),
    ],
)
def test_arithmetic_understands_indian_forms(text, expected):
    assert numbers.parse_arithmetic(text) == expected


def test_a_reminder_with_money_reads_back_the_amount():
    from freefall import instant

    intent = instant.match("remind me to pay dedh lakh rupees tomorrow at 6")
    assert intent is not None and intent.kind == "remind"
    assert intent.text == "pay ₹1,50,000"
    assert intent.when == "tomorrow at 6"


def test_a_reminder_understands_parso():
    from freefall import instant

    intent = instant.match("remind me to call amma parso at 9 30")
    assert intent is not None and intent.when == "in 2 days at 9:30"
