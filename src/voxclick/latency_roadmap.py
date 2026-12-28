"""Latency Roadmap Phase 2-3 core algorithms: RCSAL, CAVIC, and SDV.

Implements the three core algorithmic building blocks from
``VOXCLICK-LATENCY-INVENTION-ROADMAP.md``:

1. **RCSAL** (Reversibility-Classified Speculative Action Ladder):
   ``ReversibilityClass`` (L0..L3), ``classify_action``, ``Precondition``,
   ``Compensator``, and ``SpeculativeLadder``.
2. **CAVIC** (Causal Audio-Visual Intent Commitment):
   ``ProsodyFeatures``, ``ScreenDigest``, ``CommitScore``, and ``CommitHead``
   producing calibrated ``P_end`` and ``P_commit`` probabilities.
3. **SDV** (Semantic Delta Video):
   ``TileUpdate``, ``DeltaResult``, and ``SemanticDeltaGate`` tracking tile
   hashes + layout epoch while filtering cosmetic-only deltas.
"""

from __future__ import annotations

import hashlib
import math
import re
from dataclasses import dataclass, field
from enum import IntEnum
from typing import Any, Mapping, Sequence


# ---------------------------------------------------------------------------
# 1. RCSAL — Reversibility-Classified Speculative Action Ladder
# ---------------------------------------------------------------------------


class ReversibilityClass(IntEnum):
    """Action reversibility tiers governing speculative execution."""

    L0 = 0  # Observation-only: KV prime, focus, hover, prefetch, open menu
    L1 = 1  # Single-step reversible: select text, scroll, collapse/expand, switch tab
    L2 = 2  # Locally undoable: type into fresh field, click non-destructive control
    L3 = 3  # Irreversible / external: send message, pay, delete, shell


_L0_VERBS: frozenset[str] = frozenset({
    "prime", "kv_prime", "focus", "focus_window", "move", "move_cursor",
    "hover", "highlight", "prefetch", "inspect", "read", "capture",
    "open_menu", "peek", "observe", "locate",
})

_L1_VERBS: frozenset[str] = frozenset({
    "scroll", "scroll_up", "scroll_down", "scroll_left", "scroll_right",
    "select", "select_text", "collapse", "expand", "toggle_fold",
    "switch_tab", "next_tab", "prev_tab", "back", "forward",
    "zoom", "zoom_in", "zoom_out",
})

_L2_VERBS: frozenset[str] = frozenset({
    "type", "type_text", "input", "fill", "paste", "cut", "edit",
    "rename", "check", "uncheck", "toggle", "click", "press", "tap",
    "double_click", "right_click", "drag",
})

_L3_VERBS: frozenset[str] = frozenset({
    "send", "submit", "pay", "purchase", "buy", "checkout", "transfer",
    "delete", "remove", "erase", "rm", "unlink", "purge", "drop",
    "shell", "exec", "run", "run_command", "bash", "powershell", "cmd",
    "shutdown", "reboot", "restart", "format", "publish", "post",
    "deploy", "merge", "push", "quit", "kill", "close_all",
})

_L3_TARGET_KEYWORDS: frozenset[str] = frozenset({
    "send", "submit", "pay", "purchase", "buy", "checkout", "transfer",
    "wire", "delete", "remove", "erase", "trash", "purge", "format",
    "publish", "deploy", "confirm", "order", "sign out", "log out",
    "shutdown", "shut down", "restart", "reboot", "terminal", "shell",
})

_L1_TARGET_KEYWORDS: frozenset[str] = frozenset({
    "tab", "scroll", "scrollbar", "expand", "collapse", "accordion",
    "dropdown", "back", "forward", "menu",
})

_TOKEN_RE = re.compile(r"[a-z0-9_]+")


def _norm_tokens(text: str) -> set[str]:
    return set(_TOKEN_RE.findall((text or "").lower()))


def classify_action(verb: str, target: str = "") -> ReversibilityClass:
    """Classify an action ``(verb, target)`` into L0..L3.

    Observation-only verbs stay L0 regardless of target (e.g. hovering over a
    Send button has no side effect). Unknown verbs fail safe to L3.
    """
    v = (verb or "").strip().lower().replace("-", "_").replace(" ", "_")
    t_lower = (target or "").strip().lower()
    t_tokens = _norm_tokens(t_lower)

    if not v:
        return ReversibilityClass.L3
    if v in _L0_VERBS:
        return ReversibilityClass.L0
    if v in _L3_VERBS:
        return ReversibilityClass.L3
    if v in _L1_VERBS:
        return ReversibilityClass.L1
    if v in _L2_VERBS:
        # Clicking/pressing/tapping an irreversible control is L3.
        if v in {"click", "press", "tap", "double_click", "activate"}:
            if any(kw in t_lower for kw in _L3_TARGET_KEYWORDS if " " in kw) or (
                t_tokens & _L3_TARGET_KEYWORDS
            ):
                return ReversibilityClass.L3
            if t_tokens & _L1_TARGET_KEYWORDS:
                return ReversibilityClass.L1
        return ReversibilityClass.L2
    return ReversibilityClass.L3


@dataclass(frozen=True)
class Precondition:
    """Optimistic concurrency precondition for a speculative GUI action."""

    tile_hashes: dict[str, str] = field(default_factory=dict)
    focused_window: str = ""
    uia_hash: str = ""
    layout_epoch: int = 0

    def fingerprint(self) -> str:
        """Return a stable SHA-256 digest of this precondition."""
        h = hashlib.sha256()
        h.update(f"win:{self.focused_window}|uia:{self.uia_hash}|ep:{self.layout_epoch}|".encode("utf-8"))
        for tile_id in sorted(self.tile_hashes):
            h.update(f"{tile_id}={self.tile_hashes[tile_id]};".encode("utf-8"))
        return h.hexdigest()


@dataclass(frozen=True)
class Compensator:
    """Compensating action used to roll back a speculated L1/L2 step."""

    verb: str
    target: str = ""
    params: dict[str, Any] = field(default_factory=dict)
    description: str = ""


_INVERSE_SCROLL: dict[str, str] = {
    "scroll_up": "scroll_down",
    "scroll_down": "scroll_up",
    "scroll_left": "scroll_right",
    "scroll_right": "scroll_left",
    "expand": "collapse",
    "collapse": "expand",
    "next_tab": "prev_tab",
    "prev_tab": "next_tab",
    "back": "forward",
    "forward": "back",
    "zoom_in": "zoom_out",
    "zoom_out": "zoom_in",
    "check": "uncheck",
    "uncheck": "check",
}


class SpeculativeLadder:
    """Policy and OCC guard for reversibility-classified action speculation."""

    def __init__(
        self,
        *,
        theta_prime: float = 0.55,
        theta_act: float = 0.80,
        theta_strong: float = 0.95,
        allow_l2_speculation: bool = False,
    ) -> None:
        if not (0.0 < theta_prime <= theta_act <= theta_strong <= 1.0):
            raise ValueError("Thresholds must satisfy 0 < theta_prime <= theta_act <= theta_strong <= 1")
        self.theta_prime = theta_prime
        self.theta_act = theta_act
        self.theta_strong = theta_strong
        self.allow_l2_speculation = allow_l2_speculation

    def can_speculate(
        self,
        rev_class: ReversibilityClass,
        p_commit: float,
        *,
        precondition_ok: bool = True,
        has_compensator: bool = True,
    ) -> bool:
        """Return whether an action of ``rev_class`` may run speculatively."""
        if rev_class >= ReversibilityClass.L3:
            return False
        if not precondition_ok:
            return False
        if rev_class == ReversibilityClass.L0:
            return p_commit >= self.theta_prime
        if rev_class == ReversibilityClass.L1:
            return has_compensator and p_commit >= self.theta_act
        # L2
        return (
            self.allow_l2_speculation
            and has_compensator
            and p_commit >= self.theta_strong
        )

    def check_precondition(
        self,
        expected: Precondition,
        current: Precondition | Mapping[str, Any],
    ) -> bool:
        """Verify current screen state matches ``expected`` before dispatch."""
        if isinstance(current, Precondition):
            cur_win = current.focused_window
            cur_uia = current.uia_hash
            cur_epoch = current.layout_epoch
            cur_tiles = current.tile_hashes
        else:
            cur_win = str(current.get("focused_window", ""))
            cur_uia = str(current.get("uia_hash", ""))
            cur_epoch = int(current.get("layout_epoch", 0))
            cur_tiles = dict(current.get("tile_hashes", {}))

        if expected.focused_window and expected.focused_window != cur_win:
            return False
        if expected.uia_hash and expected.uia_hash != cur_uia:
            return False
        if expected.layout_epoch and expected.layout_epoch != cur_epoch:
            return False
        for tile_id, expected_hash in expected.tile_hashes.items():
            if cur_tiles.get(tile_id) != expected_hash:
                return False
        return True

    def compensator(
        self,
        verb: str,
        target: str = "",
        *,
        previous_state: Mapping[str, Any] | None = None,
    ) -> Compensator | None:
        """Return a compensating action for L1/L2, or ``None`` for L0/L3."""
        rev = classify_action(verb, target)
        if rev in (ReversibilityClass.L0, ReversibilityClass.L3):
            return None

        v = (verb or "").strip().lower().replace("-", "_").replace(" ", "_")
        prev = dict(previous_state or {})

        if v in _INVERSE_SCROLL:
            inv = _INVERSE_SCROLL[v]
            return Compensator(verb=inv, target=target, description=f"inverse of {v}")

        if v == "scroll":
            direction = str(prev.get("direction", "down")).lower()
            inv_dir = {"up": "down", "down": "up", "left": "right", "right": "left"}.get(
                direction, "up"
            )
            return Compensator(
                verb="scroll",
                target=target,
                params={"direction": inv_dir},
                description="scroll opposite direction",
            )

        if v == "switch_tab":
            prev_tab = prev.get("active_tab", "")
            return Compensator(
                verb="switch_tab",
                target=str(prev_tab) if prev_tab else target,
                params={"restore": True},
                description="restore previous tab",
            )

        if v in {"select", "select_text"}:
            return Compensator(verb="clear_selection", target=target, description="clear selection")

        if rev == ReversibilityClass.L2:
            return Compensator(
                verb="hotkey",
                target="ctrl+z",
                params={"keys": ("ctrl", "z")},
                description=f"undo {v}",
            )

        return None


# ---------------------------------------------------------------------------
# 2. CAVIC — Causal Audio-Visual Intent Commitment
# ---------------------------------------------------------------------------


_HESITATION_WORDS: frozenset[str] = frozenset({
    "uh", "um", "er", "erm", "wait", "actually", "maybe", "or", "like",
})


@dataclass(frozen=True)
class ProsodyFeatures:
    """Acoustic/prosodic signals extracted from the current 20 ms audio window."""

    pause_ms: float = 0.0
    pitch_slope: float = 0.0  # negative = falling terminal contour
    energy_derivative: float = 0.0  # negative = trailing off
    spectral_flux: float = 0.0  # low = steady/silent


@dataclass(frozen=True)
class ScreenDigest:
    """Compact semantic summary of the current desktop state."""

    focused_window: str = ""
    visible_targets: tuple[str, ...] = ()
    ocr_lines: tuple[str, ...] = ()
    dirty_tile_count: int = 0
    layout_epoch: int = 0


@dataclass(frozen=True)
class CommitScore:
    """Calibrated CAVIC output for the current media frame."""

    p_end: float
    p_commit: float
    reversibility: ReversibilityClass
    should_prime: bool
    should_act: bool
    reason: str = ""


def _sigmoid(x: float) -> float:
    if x >= 0.0:
        z = math.exp(-min(x, 60.0))
        return 1.0 / (1.0 + z)
    z = math.exp(max(x, -60.0))
    return z / (1.0 + z)


def _coerce_prosody(prosody: ProsodyFeatures | Mapping[str, Any] | None) -> ProsodyFeatures:
    if prosody is None:
        return ProsodyFeatures()
    if isinstance(prosody, ProsodyFeatures):
        return prosody
    return ProsodyFeatures(
        pause_ms=float(prosody.get("pause_ms", 0.0)),
        pitch_slope=float(prosody.get("pitch_slope", 0.0)),
        energy_derivative=float(prosody.get("energy_derivative", 0.0)),
        spectral_flux=float(prosody.get("spectral_flux", 0.0)),
    )


def _coerce_digest(digest: ScreenDigest | Mapping[str, Any] | None) -> ScreenDigest:
    if digest is None:
        return ScreenDigest()
    if isinstance(digest, ScreenDigest):
        return digest
    return ScreenDigest(
        focused_window=str(digest.get("focused_window", "")),
        visible_targets=tuple(digest.get("visible_targets", ())),
        ocr_lines=tuple(digest.get("ocr_lines", ())),
        dirty_tile_count=int(digest.get("dirty_tile_count", 0)),
        layout_epoch=int(digest.get("layout_epoch", 0)),
    )


class CommitHead:
    """Streaming intent commitment head for CAVIC.

    Combines partial ASR transcript, screen semantic digest, and prosody
    features into calibrated ``P_end`` and ``P_commit`` probabilities.
    ``should_prime`` triggers at ``theta_prime``; ``should_act`` triggers at
    ``theta_act`` **only** when the candidate action is L0 or L1.
    """

    def __init__(
        self,
        *,
        theta_prime: float = 0.55,
        theta_act: float = 0.80,
        temperature: float = 1.0,
    ) -> None:
        if not (0.0 < theta_prime <= theta_act < 1.0):
            raise ValueError("Thresholds must satisfy 0 < theta_prime <= theta_act < 1")
        if temperature <= 0.0:
            raise ValueError("temperature must be positive")
        self.theta_prime = theta_prime
        self.theta_act = theta_act
        self.temperature = temperature

    def score_end(
        self,
        partial_transcript: str,
        prosody: ProsodyFeatures | Mapping[str, Any] | None = None,
    ) -> float:
        """Compute calibrated ``P_end`` (speech ends within 200 ms)."""
        p = _coerce_prosody(prosody)
        text = (partial_transcript or "").strip()
        tokens = _norm_tokens(text)

        logit = -1.2
        # Pause duration is the strongest indicator of turn completion.
        logit += min(max(p.pause_ms, 0.0), 800.0) / 140.0
        # Falling pitch and trailing energy increase P_end.
        logit += max(-2.0, min(2.0, -p.pitch_slope * 1.5))
        logit += max(-1.5, min(1.5, -p.energy_derivative * 1.2))
        # High spectral flux indicates active articulation.
        logit -= min(max(p.spectral_flux, 0.0), 3.0) * 0.6

        if text.endswith((".", "!", "?")):
            logit += 1.1
        elif text.endswith((",", "...", "-")):
            logit -= 1.0

        if tokens and tokens & _HESITATION_WORDS:
            last_word = re.findall(r"[a-z]+", text.lower())[-1:]
            if last_word and last_word[0] in _HESITATION_WORDS:
                logit -= 1.5

        if not tokens:
            logit -= 1.5

        return _sigmoid(logit / self.temperature)

    def _screen_alignment(
        self,
        target: str,
        transcript_tokens: set[str],
        digest: ScreenDigest,
    ) -> float:
        if not digest.visible_targets and not digest.ocr_lines and not digest.focused_window:
            return 0.0
        query_tokens = _norm_tokens(target) or transcript_tokens
        if not query_tokens:
            return 0.0
        screen_tokens: set[str] = set()
        screen_tokens |= _norm_tokens(digest.focused_window)
        for item in digest.visible_targets:
            screen_tokens |= _norm_tokens(item)
        for line in digest.ocr_lines:
            screen_tokens |= _norm_tokens(line)
        overlap = len(query_tokens & screen_tokens)
        return min(1.0, overlap / max(1, min(len(query_tokens), 2)))

    def score(
        self,
        partial_transcript: str,
        screen_digest: ScreenDigest | Mapping[str, Any] | None = None,
        prosody: ProsodyFeatures | Mapping[str, Any] | None = None,
        *,
        candidate_action: tuple[str, str] | None = None,
        reversibility: ReversibilityClass | None = None,
    ) -> CommitScore:
        """Score current partial state into calibrated ``P_end`` and ``P_commit``."""
        text = (partial_transcript or "").strip()
        tokens = _norm_tokens(text)
        digest = _coerce_digest(screen_digest)
        p_end = self.score_end(text, prosody)

        verb, target = candidate_action if candidate_action else ("", "")
        rev = reversibility if reversibility is not None else classify_action(verb, target)

        align = self._screen_alignment(target, tokens, digest)
        # Base logit combines P_end, transcript substance, screen grounding, and stability.
        logit = -2.2 + 2.6 * p_end + 1.8 * align

        if len(tokens) >= 2:
            logit += 0.9
        elif len(tokens) == 1:
            logit += 0.2
        else:
            logit -= 2.0

        # Active screen churn lowers commitment confidence.
        if digest.dirty_tile_count > 4:
            logit -= min(1.5, 0.2 * (digest.dirty_tile_count - 4))

        # Hesitation at the tail suppresses premature commitment.
        words_list = re.findall(r"[a-z]+", text.lower())
        if words_list and words_list[-1] in _HESITATION_WORDS:
            logit -= 1.8

        p_commit = _sigmoid(logit / self.temperature)
        should_prime = p_commit >= self.theta_prime
        can_act_class = rev in (ReversibilityClass.L0, ReversibilityClass.L1)
        should_act = bool(p_commit >= self.theta_act and can_act_class)

        if should_act:
            reason = f"commit {rev.name} (p_commit={p_commit:.2f} >= {self.theta_act:.2f})"
        elif should_prime and not can_act_class and p_commit >= self.theta_act:
            reason = f"prime only: {rev.name} requires speech-end/approval"
        elif should_prime:
            reason = f"prime only (p_commit={p_commit:.2f} >= {self.theta_prime:.2f})"
        else:
            reason = "below theta_prime"

        return CommitScore(
            p_end=p_end,
            p_commit=p_commit,
            reversibility=rev,
            should_prime=should_prime,
            should_act=should_act,
            reason=reason,
        )


# ---------------------------------------------------------------------------
# 3. SDV — Semantic Delta Video (SemanticDeltaGate)
# ---------------------------------------------------------------------------


_COSMETIC_KINDS: frozenset[str] = frozenset({
    "cursor", "caret", "blinking_caret", "video", "animation",
    "ticker", "spinner", "clock", "cosmetic",
})

_SEMANTIC_KINDS: frozenset[str] = frozenset({
    "text", "button", "dialog", "input", "menu", "tab",
    "uia", "ocr", "window", "label", "list",
})


@dataclass(frozen=True)
class TileUpdate:
    """One tile observation fed into ``SemanticDeltaGate``."""

    tile_id: str
    content_hash: str
    semantic_kind: str = "unknown"
    bbox: tuple[float, float, float, float] | None = None
    text_diff: str = ""
    pixel_delta: float = 0.0


@dataclass(frozen=True)
class DeltaResult:
    """Outcome of filtering a batch of tile updates through ``SemanticDeltaGate``."""

    should_emit: bool
    layout_epoch: int
    epoch_changed: bool
    changed_tiles: tuple[TileUpdate, ...]
    filtered_cosmetic_count: int
    unchanged_count: int


class SemanticDeltaGate:
    """Tracks tile hashes + layout epoch and suppresses cosmetic-only deltas."""

    def __init__(
        self,
        *,
        min_pixel_delta: float = 2.0,
        epoch_reset_ratio: float = 0.5,
    ) -> None:
        if min_pixel_delta < 0.0:
            raise ValueError("min_pixel_delta must be non-negative")
        if not (0.0 < epoch_reset_ratio <= 1.0):
            raise ValueError("epoch_reset_ratio must be in (0, 1]")
        self.min_pixel_delta = min_pixel_delta
        self.epoch_reset_ratio = epoch_reset_ratio
        self.layout_epoch: int = 0
        self.focused_window: str = ""
        self.tile_hashes: dict[str, str] = {}

    def _is_cosmetic(self, tile: TileUpdate) -> bool:
        if tile.text_diff.strip():
            return False
        kind = (tile.semantic_kind or "unknown").strip().lower()
        if kind in _COSMETIC_KINDS:
            return True
        if kind in _SEMANTIC_KINDS:
            return False
        # Unknown kind: suppress sub-threshold pixel jitter.
        return 0.0 < tile.pixel_delta < self.min_pixel_delta

    def process(
        self,
        tiles: Sequence[TileUpdate | Mapping[str, Any]],
        *,
        window_id: str | None = None,
    ) -> DeltaResult:
        """Filter ``tiles`` against cached hashes and cosmetic-quiescence rules."""
        epoch_changed = False
        if window_id is not None and window_id != self.focused_window:
            if self.focused_window or self.tile_hashes:
                self.layout_epoch += 1
                epoch_changed = True
            self.focused_window = window_id

        coerced: list[TileUpdate] = []
        for t in tiles:
            if isinstance(t, TileUpdate):
                coerced.append(t)
            else:
                coerced.append(
                    TileUpdate(
                        tile_id=str(t["tile_id"]),
                        content_hash=str(t["content_hash"]),
                        semantic_kind=str(t.get("semantic_kind", "unknown")),
                        bbox=tuple(t["bbox"]) if t.get("bbox") is not None else None,
                        text_diff=str(t.get("text_diff", "")),
                        pixel_delta=float(t.get("pixel_delta", 0.0)),
                    )
                )

        prior_count = len(self.tile_hashes)
        changed: list[TileUpdate] = []
        cosmetic_count = 0
        unchanged_count = 0

        for tile in coerced:
            prev_hash = self.tile_hashes.get(tile.tile_id)
            if prev_hash == tile.content_hash:
                unchanged_count += 1
                continue
            if self._is_cosmetic(tile):
                # Record hash so repeated identical cosmetic frames stay silent,
                # but do not emit a semantic delta.
                self.tile_hashes[tile.tile_id] = tile.content_hash
                cosmetic_count += 1
                continue
            self.tile_hashes[tile.tile_id] = tile.content_hash
            changed.append(tile)

        if (
            not epoch_changed
            and prior_count >= 4
            and (len(changed) / prior_count) >= self.epoch_reset_ratio
        ):
            self.layout_epoch += 1
            epoch_changed = True

        return DeltaResult(
            should_emit=bool(changed or epoch_changed),
            layout_epoch=self.layout_epoch,
            epoch_changed=epoch_changed,
            changed_tiles=tuple(changed),
            filtered_cosmetic_count=cosmetic_count,
            unchanged_count=unchanged_count,
        )

    def reset(self) -> None:
        """Clear cached tiles and bump the layout epoch."""
        self.tile_hashes.clear()
        self.layout_epoch += 1
