"""A read-only quality page over the fixed-corpus evals (S4-4).

`quality()` runs the same suites `voxclick evals` runs and returns one shape
the CLI and the GUI's Quality panel both print. Nothing is graded twice in
different ways: the suites, their floors and the overall pass rate come from
`evals.py`, so a number on this page is the number CI gates on.
"""

from __future__ import annotations

from typing import Any

from . import evals


def quality() -> dict[str, Any]:
    """Every suite's pass rate, its floor and whether the floor holds."""
    results = evals.run()
    suites = [
        {
            "name": result.name,
            "passed": result.passed,
            "total": result.total,
            "rate": round(result.rate, 4),
            "floor": evals.FLOORS.get(result.name, 0.0),
            "ok": result.rate >= evals.FLOORS.get(result.name, 0.0),
            "failures": list(result.failures),
        }
        for result in results
    ]
    total = sum(result.total for result in results)
    passed = sum(result.passed for result in results)
    return {
        "overall": round(0.0 if total == 0 else passed / total, 4),
        "passed": passed,
        "total": total,
        "ok": evals.passes(results),
        "suites": suites,
    }


def format_lines(view: dict[str, Any]) -> list[str]:
    """Human lines for `voxclick quality` (the JSON op keeps the raw shape)."""
    lines = [
        f"{'overall':10} {view['passed']:3}/{view['total']:<3} {view['overall']:6.1%}"
        f"  {'ok' if view['ok'] else 'BELOW FLOOR'}"
    ]
    for suite in view.get("suites") or []:
        floor = f" (floor {suite['floor']:.0%})" if suite.get("floor") else ""
        mark = "" if suite.get("ok") else "  ✗"
        lines.append(
            f"{suite['name']:10} {suite['passed']:3}/{suite['total']:<3} {suite['rate']:6.1%}{floor}{mark}"
        )
        for name in suite.get("failures") or []:
            lines.append(f"  failed: {name}")
    return lines
