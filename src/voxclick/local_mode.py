"""Local-only mode: zero-key, zero-network commands planned in code.

The instant grammar (`instant.py`) already covers scroll, click at the pointer,
tabs, zoom, open and type. This module covers the next layer, using only the
client's accessibility element table and drawing commands:

    show numbers          -> label each actionable element with its number
    hide numbers          -> clear the overlay labels
    click <name>          -> press #N (or click the element centre)
    double click <name>   -> double X Y at the element centre
    right click <name>    -> click X Y right at the element centre
    type <text> into <name> -> type #N "<text>"

Everything else returns None. The session then reports that local mode has no
model instead of calling one: nothing leaves the machine.
"""

from __future__ import annotations

import re
from typing import Any

from .commands import element_name, element_names, quote

LOCAL_VENDORS = frozenset({"local", "local-only", "offline"})

_MAX_NUMBERED = 24
_ACTIONABLE = {
    "AXButton",
    "AXCheckBox",
    "AXRadioButton",
    "AXMenuItem",
    "AXMenuButton",
    "AXPopUpButton",
    "AXLink",
    "AXTab",
    "AXTextField",
    "AXTextArea",
    "AXSearchField",
    "AXComboBox",
    "AXCell",
    "AXRow",
}

_DOUBLE = re.compile(r"^(?:double[\s-]+click|double)\s+(?:on\s+)?(.+)$", re.I)
_RIGHT = re.compile(r"^(?:right[\s-]+click|rightclick)\s+(?:on\s+)?(.+)$", re.I)
_CLICK = re.compile(r"^(?:click|press|tap|choose|select)\s+(?:on\s+|the\s+)?(.+)$", re.I)
_TYPE_INTO = re.compile(
    r'^(?:type|write)\s+(?:"([^"]+)"|\'([^\']+)\'|(.+?))\s+(?:into|in)\s+(?:the\s+)?(.+)$', re.I
)
_SHOW = re.compile(r"^show\s+(?:the\s+)?numbers?$|^number\s+(?:the\s+)?(?:elements?|screen)$", re.I)
_HIDE = re.compile(r"^(?:hide|clear)\s+(?:the\s+)?numbers?$", re.I)


def is_local(spec: str | None) -> bool:
    """True when a provider spec selects local-only mode ("local", "local-only", ...)."""
    if not spec:
        return False
    vendor = spec.split(":", 1)[0].strip().lower()
    return vendor in LOCAL_VENDORS


def _norm(text: str) -> str:
    return " ".join(text.casefold().split())


def _is_actionable(el: dict[str, Any]) -> bool:
    role = el.get("role")
    return not role or role in _ACTIONABLE


def find_element(table, query: str) -> tuple[int, dict[str, Any]] | None:
    """Best enabled element matching `query` by its visible names, or None.

    Exact name wins over prefix/suffix, then substring, then all words. An
    actionable element breaks ties; a tie that is still ambiguous returns None
    (a wrong click is worse than asking again)."""
    q = _norm(query)
    if not q or table is None:
        return None
    scored: list[tuple[int, int, int, dict[str, Any]]] = []
    for n, el in table.elements.items():
        if not isinstance(el, dict) or el.get("enabled") is False:
            continue
        names = [_norm(x) for x in [element_name(el), *element_names(el)] if isinstance(x, str) and x.strip()]
        best = 0
        for name in names:
            if not name:
                continue
            if name == q:
                best = max(best, 100)
            elif name.startswith(q) or name.endswith(q):
                best = max(best, 80)
            elif q in name:
                best = max(best, 60)
            elif all(tok in name.split() for tok in q.split()):
                best = max(best, 40)
        if best:
            scored.append((best, 1 if _is_actionable(el) else 0, n, el))
    if not scored:
        return None
    scored.sort(key=lambda row: (row[0], row[1], -row[2]), reverse=True)
    top = scored[0]
    if len(scored) > 1 and (scored[1][0], scored[1][1]) == (top[0], top[1]):
        return None
    return top[2], top[3]


def _centre(el: dict[str, Any]) -> tuple[int, int]:
    return int(el["x"] + el["w"] // 2), int(el["y"] + el["h"] // 2)


def plan_local(text: str, table=None) -> list[str] | None:
    """Command lines for a local-only request, or None when it needs a model."""
    if not isinstance(text, str):
        return None
    s = " ".join(text.strip().split())
    if not s or "\n" in s:
        return None
    if _HIDE.match(s):
        return ["clear"]
    if _SHOW.match(s):
        if table is None or not table.elements:
            return None
        numbered = [
            (n, el)
            for n, el in table.elements.items()
            if isinstance(el, dict) and el.get("enabled") is not False and _is_actionable(el)
        ]
        if not numbered:
            numbered = [(n, el) for n, el in table.elements.items() if isinstance(el, dict)]
        if not numbered:
            return None
        lines = []
        for i, (_, el) in enumerate(numbered[:_MAX_NUMBERED], 1):
            cx, cy = _centre(el)
            lines.append(f"label {cx} {cy} {quote(str(i))}")
        return lines
    m = _TYPE_INTO.match(s)
    if m:
        body = m.group(1) or m.group(2) or m.group(3) or ""
        if not body or len(body) > 2000:
            return None
        hit = find_element(table, m.group(4))
        if hit is None:
            return None
        return [f"type #{hit[0]} {quote(body)}"]
    m = _DOUBLE.match(s)
    if m:
        hit = find_element(table, m.group(1))
        if hit is None:
            return None
        cx, cy = _centre(hit[1])
        return [f"double {cx} {cy}"]
    m = _RIGHT.match(s)
    if m:
        hit = find_element(table, m.group(1))
        if hit is None:
            return None
        cx, cy = _centre(hit[1])
        return [f"click {cx} {cy} right"]
    m = _CLICK.match(s)
    if m:
        hit = find_element(table, m.group(1))
        if hit is None:
            return None
        return [f"press #{hit[0]}"]
    return None
