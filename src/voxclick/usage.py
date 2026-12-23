"""Local-only token usage and cost tracking using pricing.json.

Records per-turn input/output tokens and estimated cost in ``usage.jsonl``
under the VoxClick data directory. Unknown model prices are stored as
``None`` and displayed as ``"unknown"`` (never ``0``). No API keys, prompts,
or frame pixels are ever written here.
"""

from __future__ import annotations

import json
import os
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from . import pricing

USAGE_FILE = "usage.jsonl"
MAX_RECORDS = 5000


def _owner_only(path: Path) -> None:
    try:
        os.chmod(path, 0o600)
    except OSError:
        pass


def estimate_cost(model: str, input_tokens: int, output_tokens: int) -> float | None:
    """Estimate USD cost for a model, or None when the model has no price in pricing.json."""
    if not model:
        return None
    usage = {"in_text": max(0, int(input_tokens)), "out_text": max(0, int(output_tokens))}
    direct = pricing.cost(usage, model)
    if direct is not None:
        return direct
    if ":" in model:
        _, bare = model.split(":", 1)
        return pricing.cost(usage, bare)
    return None


def format_cost(cost_usd: float | None, *, has_unknown: bool = False) -> str:
    """Format a cost estimate; unknown prices always render as 'unknown', never '$0.00'."""
    if cost_usd is None:
        return "unknown"
    text = f"${cost_usd:.4f}" if cost_usd < 0.01 and cost_usd > 0 else f"${cost_usd:.2f}"
    return f"{text} (+ unknown)" if has_unknown else text


@dataclass(frozen=True)
class UsageRecord:
    t: float
    session: str
    vendor: str
    model: str
    input_tokens: int
    output_tokens: int
    cost_usd: float | None

    def as_dict(self) -> dict[str, Any]:
        return {
            "t": round(self.t, 3),
            "session": self.session,
            "vendor": self.vendor,
            "model": self.model,
            "input_tokens": self.input_tokens,
            "output_tokens": self.output_tokens,
            "cost_usd": round(self.cost_usd, 8) if self.cost_usd is not None else None,
            "known_price": self.cost_usd is not None,
        }


class UsageStore:
    """Append-only local token usage and cost store."""

    def __init__(self, data_dir: str | Path, *, max_records: int = MAX_RECORDS) -> None:
        self.path = Path(data_dir) / USAGE_FILE
        self.max_records = max(1, max_records)
        self.path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        if self.path.exists():
            self._trim()

    def _trim(self) -> None:
        try:
            lines = self.path.read_text(encoding="utf-8", errors="replace").splitlines()
            if len(lines) <= self.max_records:
                return
            self.path.write_text("\n".join(lines[-self.max_records :]) + "\n", encoding="utf-8")
            _owner_only(self.path)
        except OSError:
            pass

    def record(
        self,
        *,
        provider: str,
        model: str = "",
        input_tokens: int | None = None,
        output_tokens: int | None = None,
        session: str = "",
        ts: float | None = None,
    ) -> UsageRecord | None:
        """Persist one turn's token usage if at least one count is available."""
        if input_tokens is None and output_tokens is None:
            return None
        in_tok = max(0, int(input_tokens or 0))
        out_tok = max(0, int(output_tokens or 0))
        vendor = provider.split(":", 1)[0].strip().lower() if provider else "unknown"
        resolved_model = model or (provider.split(":", 1)[1].strip() if ":" in provider else provider)
        cost_usd = estimate_cost(resolved_model, in_tok, out_tok)
        if cost_usd is None and provider:
            cost_usd = estimate_cost(provider, in_tok, out_tok)
        rec = UsageRecord(
            t=ts if ts is not None else time.time(),
            session=session,
            vendor=vendor or "unknown",
            model=resolved_model or "unknown",
            input_tokens=in_tok,
            output_tokens=out_tok,
            cost_usd=cost_usd,
        )
        try:
            fd = os.open(self.path, os.O_CREAT | os.O_APPEND | os.O_WRONLY, 0o600)
            with os.fdopen(fd, "a", encoding="utf-8") as fh:
                fh.write(json.dumps(rec.as_dict(), ensure_ascii=False) + "\n")
        except OSError:
            pass
        return rec

    def records(self, *, session: str | None = None) -> list[dict[str, Any]]:
        try:
            lines = self.path.read_text(encoding="utf-8", errors="replace").splitlines()
        except OSError:
            return []
        out: list[dict[str, Any]] = []
        for line in lines:
            if not line.strip():
                continue
            try:
                row = json.loads(line)
            except json.JSONDecodeError:
                continue
            if not isinstance(row, dict):
                continue
            if session and row.get("session") != session:
                continue
            out.append(row)
        return out

    def clear(self) -> None:
        try:
            if self.path.exists():
                self.path.unlink()
        except OSError:
            pass

    @staticmethod
    def _aggregate(rows: list[dict[str, Any]]) -> dict[str, Any]:
        in_tok = 0
        out_tok = 0
        known_cost = 0.0
        has_known = False
        has_unknown = False
        for row in rows:
            in_tok += int(row.get("input_tokens") or 0)
            out_tok += int(row.get("output_tokens") or 0)
            c = row.get("cost_usd")
            if isinstance(c, (int, float)):
                known_cost += float(c)
                has_known = True
            else:
                has_unknown = True
        total_cost: float | None = known_cost if has_known else None
        return {
            "turns": len(rows),
            "input_tokens": in_tok,
            "output_tokens": out_tok,
            "total_tokens": in_tok + out_tok,
            "cost_usd": round(total_cost, 6) if total_cost is not None else None,
            "has_unknown": has_unknown,
            "cost_display": format_cost(total_cost, has_unknown=has_unknown),
        }

    def summary(self, *, session: str | None = None) -> dict[str, Any]:
        all_rows = self.records()
        session_rows = [r for r in all_rows if session and r.get("session") == session] if session else []
        by_vendor: dict[str, list[dict[str, Any]]] = {}
        for row in all_rows:
            v = str(row.get("vendor") or "unknown")
            by_vendor.setdefault(v, []).append(row)
        return {
            "total": self._aggregate(all_rows),
            "session": self._aggregate(session_rows) if session else None,
            "by_provider": {v: self._aggregate(rows) for v, rows in sorted(by_vendor.items())},
        }
