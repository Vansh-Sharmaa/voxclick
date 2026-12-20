"""Vendor prices as data (pricing.json), shared by live cost estimates.

A model missing from the table costs ``None`` ("unknown"), never ``0.0``:
a made-up zero reads as free, and a wrong cost is worse than an honest gap.
Update pricing.json when a vendor changes prices; nothing here is hardcoded.
"""

from __future__ import annotations

import json
from functools import lru_cache
from pathlib import Path

_JSON = Path(__file__).with_name("pricing.json")


@lru_cache(maxsize=1)
def _data() -> dict:
    try:
        return json.loads(_JSON.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}


def updated() -> str:
    """When the table was last checked against vendor pages ("YYYY-MM-DD"), or ""."""
    return str(_data().get("updated") or "")


def prices() -> dict[str, dict[str, float]]:
    """USD per 1M tokens by model: {in_text, in_audio, in_image, out_text, out_audio}."""
    return dict(_data().get("per_million_tokens") or {})


def price(model: str) -> dict[str, float] | None:
    """The price row for a model, or None when it is not in the table."""
    return prices().get(model)


def cost(usage: dict[str, int], model: str) -> float | None:
    """USD for token counts by modality, or None when the model has no price."""
    row = price(model)
    if row is None:
        return None
    return sum(usage.get(k, 0) * v for k, v in row.items()) / 1e6


def decisions_per_m_input() -> float | None:
    """USD per 1M input tokens on the OpenAI Decisions API (output free)."""
    value = _data().get("decisions_per_m_input_usd")
    return float(value) if isinstance(value, (int, float)) else None


def stt_per_min(model: str) -> float | None:
    """USD per minute of speech-to-text for a model, or None when unknown."""
    value = stt_table().get(model)
    return float(value) if isinstance(value, (int, float)) else None


def stt_table() -> dict[str, float]:
    """USD per minute of speech-to-text by model."""
    return dict(_data().get("stt_per_min_usd") or {})
