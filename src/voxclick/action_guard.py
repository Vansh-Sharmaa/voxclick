"""Code-level action guards (inspired by Buddy's CompanionCore + OpenUltron Pilot).

Prompt rules are not enough: small models guess whole recipes from one
screenshot ("click, Alt+F4, type ..."). These pure functions are a backstop
that runs on every planned action batch, independent of the model:

* :class:`ActionGate` — allows one real step, then forces a fresh screenshot.
* :class:`ActionPolicy` — refuses risky Windows shortcuts unless the user's
  own words asked for that effect.
* :class:`DocumentGuard` — blocks typing into a pre-existing document unless
  the user asked to edit it.
* :class:`ReplyInterpreter` — when a model explains instead of acting, turns
  its pointing directive into a click.
* :class:`JobPlan` — an in-flight checklist so a finished step is never
  started twice.
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field
from typing import Iterable

# Combos that quit, close, delete or lock. Only allowed when the user's own
# request mentions the effect (never the model's reasoning or a UI label).
RISKY_COMBOS: tuple[tuple[tuple[str, ...], str, str, tuple[str, ...]], ...] = (
    (("alt", "f4"), "quit an app or close a window", "close", ("close", "quit", "exit", "dismiss")),
    (("ctrl", "w"), "close a tab", "close", ("close", "quit", "tab")),
    (("ctrl", "shift", "w"), "close all tabs or the window", "close", ("close", "quit")),
    (("ctrl", "q"), "quit an app", "quit", ("quit", "close", "exit")),
    (("shift", "delete"), "permanently delete a file", "delete", ("delete", "remove", "erase")),
    (("ctrl", "delete"), "delete the next word", "delete", ("delete", "erase", "remove")),
    (("win", "l"), "lock the screen", "lock", ("lock", "sign out")),
    (("alt", "ctrl", "delete"), "open the security screen", "lock", ("lock", "sign out", "restart")),
    (("ctrl", "shift", "esc"), "open Task Manager", "task manager", ("task manager", "process", "kill")),
)

# Safe navigation/editing shortcuts a model may press on its own.
SAFE_COMBOS: frozenset[str] = frozenset({
    "return", "enter", "tab", "shift+tab", "escape", "up", "down", "left", "right",
    "pageup", "pagedown", "home", "end", "ctrl+c", "ctrl+v", "ctrl+x", "ctrl+a",
    "ctrl+z", "ctrl+shift+z", "ctrl+f", "ctrl+n", "ctrl+t", "ctrl+s", "ctrl+l", "ctrl+r",
})

# Keys that act on whatever is selected; only safe inside a text field.
TEXT_ONLY_COMBOS: frozenset[str] = frozenset({
    "delete", "backspace", "space", "ctrl+backspace", "ctrl+delete",
})

CANT_PHRASES: tuple[str, ...] = (
    "can't", "cannot", "can not", "don't see", "do not see", "isn't visible",
    "not visible", "couldn't", "unable", "doesn't seem", "no such", "isn't on screen",
)

WRITE_WORDS: frozenset[str] = frozenset({
    "write", "type", "edit", "change", "replace", "update", "fill", "save", "append",
    "insert", "put", "compose", "draft", "rename", "modify", "add",
})
NEW_DOC_WORDS: frozenset[str] = frozenset({
    "new", "create", "make", "fresh", "blank", "untitled", "another",
})


def normalize_combo(raw: str) -> tuple[str, ...]:
    """Return a canonical lowercase modifier tuple for a key combo."""
    parts = [p.strip().lower() for p in re.split(r"[+ _-]", raw or "") if p.strip()]
    aliases = {"cmd": "win", "command": "win", "meta": "win", "super": "win",
               "control": "ctrl", "option": "alt", "opt": "alt", "esc": "escape",
               "forwarddelete": "delete", "del": "delete", "return": "enter"}
    mods = [aliases.get(p, p) for p in parts]
    return tuple(sorted(set(mods)))


def words(text: str) -> set[str]:
    return set(re.findall(r"[a-z]+", (text or "").lower()))


@dataclass(frozen=True)
class GateDecision:
    action: str  # "run" | "stop_and_look" | "refuse"
    reason: str = ""


class ActionPolicy:
    """Refuse risky shortcuts unless the user's own words asked for them."""

    @staticmethod
    def check(combo: str, goal: str) -> GateDecision:
        keys = normalize_combo(combo)
        goal_words = words(goal)
        for mods, what, _kind, allowed in RISKY_COMBOS:
            if keys == tuple(sorted(mods)):
                if goal_words.intersection(allowed):
                    return GateDecision("run", "explicitly requested")
                return GateDecision("refuse", f"refused {what}: your request did not ask for it")
        return GateDecision("run")


class WorkspaceConfinement:
    """Refuse file write/delete/move targets outside ``workspace_root`` when configured."""

    @staticmethod
    def check(path: str, workspace_root: str = "") -> GateDecision:
        root_str = str(workspace_root or "").strip()
        if not root_str:
            return GateDecision("run")
        raw = str(path or "").strip()
        if not raw:
            return GateDecision("refuse", "refused: empty file path")
        from pathlib import Path

        root = Path(root_str).expanduser().resolve()
        p = Path(raw).expanduser()
        target = (p if p.is_absolute() else root / p).resolve()
        if not target.is_relative_to(root):
            return GateDecision("refuse", f"refused: '{raw}' is outside workspace_root '{root}'")
        return GateDecision("run")


class ActionGate:
    """Let one real step through a guessed batch, then look at the screen again."""

    def __init__(self, max_steps_per_batch: int = 1) -> None:
        self.max_steps_per_batch = max(1, max_steps_per_batch)

    def filter(self, actions: Iterable[dict], goal: str, *, in_text_field: bool = False) -> tuple[list[dict], GateDecision]:
        out: list[dict] = []
        for act in actions:
            if not isinstance(act, dict):
                continue
            verb = str(act.get("type") or act.get("verb") or "").lower()
            if verb in ("press", "hotkey", "key"):
                combo = str(act.get("key") or act.get("combo") or "")
                norm = normalize_combo(combo)
                if len(norm) > 1:
                    verdict = ActionPolicy.check(combo, goal)
                    if verdict.action != "run":
                        return out, verdict
                elif norm and norm[0] in TEXT_ONLY_COMBOS and not in_text_field:
                    return out, GateDecision("refuse", f"{combo} only edits a selected item; no text field is focused")
            out.append(act)
            if len(out) >= self.max_steps_per_batch:
                return out, GateDecision("stop_and_look", "one step executed; capture a fresh screen before continuing")
        return out, GateDecision("run")


class DocumentGuard:
    """Don't type into a document that existed before this job unless asked."""

    @staticmethod
    def may_write(goal: str, *, is_from_before: bool, opened_by_assistant: bool) -> tuple[bool, str]:
        if not is_from_before:
            return True, ""
        gw = words(goal)
        if gw.intersection(NEW_DOC_WORDS) and not gw.intersection(WRITE_WORDS - NEW_DOC_WORDS):
            return False, "asked for a new document, not editing the open one"
        if opened_by_assistant and not gw.intersection(WRITE_WORDS):
            return False, "assistant opened this document and the request did not ask to edit it"
        return True, ""


class ReplyInterpreter:
    """Turn a model's point directive into a click when the user wanted action."""

    @staticmethod
    def actions_from(points: Iterable[dict], spoken_text: str, user_wants_action: bool) -> list[dict]:
        if not user_wants_action:
            return []
        low = (spoken_text or "").lower()
        if any(p in low for p in CANT_PHRASES):
            return []
        out: list[dict] = []
        for point in points:
            if not isinstance(point, dict):
                continue
            act = {"type": "click", "button": "left"}
            if "element" in point:
                act["element"] = point["element"]
            elif "x" in point and "y" in point:
                act["x"] = point["x"]
                act["y"] = point["y"]
            else:
                continue
            if "label" in point:
                act["label"] = point["label"]
            out.append(act)
        return out


@dataclass
class JobPlan:
    """In-flight checklist: `make folder | open it | rename it`."""

    parts: list[str]
    done: int = 0
    steps_here: int = 0

    @classmethod
    def parse(cls, text: str) -> JobPlan | None:
        parts = [
            re.sub(r"^\s*(?:\d+[.)]|[-•*])\s*", "", p).strip()
            for p in re.split(r"[|\n]", text or "")
        ]
        parts = [p for p in parts if p]
        if not (2 <= len(parts) <= 12):
            return None
        return cls(parts)

    @property
    def now(self) -> str | None:
        return None if self.is_finished else self.parts[self.done]

    @property
    def is_finished(self) -> bool:
        return self.done >= len(self.parts)

    def complete(self) -> bool:
        if self.is_finished:
            return False
        self.done += 1
        self.steps_here = 0
        return True

    def tick(self) -> None:
        self.steps_here += 1

    def render(self) -> str:
        return " | ".join(
            ("[x] " if i < self.done else ("[>] " if i == self.done else "[ ] ")) + p
            for i, p in enumerate(self.parts)
        )
