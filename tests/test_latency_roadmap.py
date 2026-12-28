"""Unit tests for VoxClick Latency Roadmap Phase 2-3 core algorithms."""

from __future__ import annotations

import pytest

from voxclick.latency_roadmap import (
    CommitHead,
    Precondition,
    ProsodyFeatures,
    ReversibilityClass,
    ScreenDigest,
    SemanticDeltaGate,
    SpeculativeLadder,
    TileUpdate,
    classify_action,
)


# ---------------------------------------------------------------------------
# 1. RCSAL tests
# ---------------------------------------------------------------------------


def test_classify_action_tiers():
    # L0 observation-only
    assert classify_action("prime", "planner") == ReversibilityClass.L0
    assert classify_action("hover", "Send button") == ReversibilityClass.L0
    assert classify_action("focus", "Chrome") == ReversibilityClass.L0
    assert classify_action("prefetch", "UIA tree") == ReversibilityClass.L0

    # L1 single-step reversible
    assert classify_action("scroll", "page") == ReversibilityClass.L1
    assert classify_action("scroll_down", "inbox") == ReversibilityClass.L1
    assert classify_action("switch_tab", "Settings") == ReversibilityClass.L1
    assert classify_action("expand", "Details") == ReversibilityClass.L1
    assert classify_action("click", "Next Tab") == ReversibilityClass.L1

    # L2 locally undoable
    assert classify_action("type", "search box") == ReversibilityClass.L2
    assert classify_action("click", "Filter button") == ReversibilityClass.L2

    # L3 irreversible / external + fail-safe unknown
    assert classify_action("send", "email") == ReversibilityClass.L3
    assert classify_action("delete", "file.txt") == ReversibilityClass.L3
    assert classify_action("click", "Send Message") == ReversibilityClass.L3
    assert classify_action("click", "Confirm Order") == ReversibilityClass.L3
    assert classify_action("shell", "rm -rf") == ReversibilityClass.L3
    assert classify_action("mystery_verb", "anything") == ReversibilityClass.L3
    assert classify_action("", "anything") == ReversibilityClass.L3


def test_speculative_ladder_gating():
    ladder = SpeculativeLadder(theta_prime=0.55, theta_act=0.80, theta_strong=0.95)

    # L0: allowed at theta_prime
    assert not ladder.can_speculate(ReversibilityClass.L0, 0.54)
    assert ladder.can_speculate(ReversibilityClass.L0, 0.55)

    # L1: allowed at theta_act when precondition + compensator hold
    assert not ladder.can_speculate(ReversibilityClass.L1, 0.79)
    assert ladder.can_speculate(ReversibilityClass.L1, 0.80)
    assert not ladder.can_speculate(ReversibilityClass.L1, 0.90, precondition_ok=False)
    assert not ladder.can_speculate(ReversibilityClass.L1, 0.90, has_compensator=False)

    # L2: disabled by default, enabled only with allow_l2_speculation + theta_strong
    assert not ladder.can_speculate(ReversibilityClass.L2, 0.99)
    l2_ladder = SpeculativeLadder(allow_l2_speculation=True)
    assert not l2_ladder.can_speculate(ReversibilityClass.L2, 0.94)
    assert l2_ladder.can_speculate(ReversibilityClass.L2, 0.95)

    # L3: never speculated even at p_commit == 1.0
    assert not ladder.can_speculate(ReversibilityClass.L3, 1.0)
    assert not l2_ladder.can_speculate(ReversibilityClass.L3, 1.0)


def test_speculative_ladder_precondition_and_fingerprint():
    ladder = SpeculativeLadder()
    expected = Precondition(
        tile_hashes={"t1": "abc", "t2": "def"},
        focused_window="Notepad",
        uia_hash="uia-1",
        layout_epoch=2,
    )
    same = Precondition(
        tile_hashes={"t1": "abc", "t2": "def", "t3": "extra"},
        focused_window="Notepad",
        uia_hash="uia-1",
        layout_epoch=2,
    )
    assert ladder.check_precondition(expected, same)
    assert expected.fingerprint() == Precondition(
        tile_hashes={"t2": "def", "t1": "abc"},
        focused_window="Notepad",
        uia_hash="uia-1",
        layout_epoch=2,
    ).fingerprint()

    # Stale tile, wrong window, or wrong epoch fails OCC check
    assert not ladder.check_precondition(
        expected,
        {"tile_hashes": {"t1": "changed", "t2": "def"}, "focused_window": "Notepad", "uia_hash": "uia-1", "layout_epoch": 2},
    )
    assert not ladder.check_precondition(
        expected,
        Precondition(tile_hashes={"t1": "abc", "t2": "def"}, focused_window="Chrome", uia_hash="uia-1", layout_epoch=2),
    )
    assert not ladder.check_precondition(
        expected,
        Precondition(tile_hashes={"t1": "abc", "t2": "def"}, focused_window="Notepad", uia_hash="uia-1", layout_epoch=3),
    )


def test_speculative_ladder_compensators():
    ladder = SpeculativeLadder()

    # L0 needs no compensator; L3 has no safe compensator
    assert ladder.compensator("hover", "Send") is None
    assert ladder.compensator("delete", "file.txt") is None
    assert ladder.compensator("click", "Pay Now") is None

    # L1 inverse actions
    c_scroll = ladder.compensator("scroll", "feed", previous_state={"direction": "down"})
    assert c_scroll is not None
    assert c_scroll.verb == "scroll"
    assert c_scroll.params["direction"] == "up"

    c_expand = ladder.compensator("expand", "Sidebar")
    assert c_expand is not None and c_expand.verb == "collapse"

    c_tab = ladder.compensator("switch_tab", "New", previous_state={"active_tab": "Inbox"})
    assert c_tab is not None and c_tab.target == "Inbox"

    # L2 undo compensator
    c_type = ladder.compensator("type", "search box")
    assert c_type is not None and c_type.verb == "hotkey" and c_type.target == "ctrl+z"


# ---------------------------------------------------------------------------
# 2. CAVIC tests
# ---------------------------------------------------------------------------


def test_commit_head_probabilities_and_thresholds():
    head = CommitHead(theta_prime=0.55, theta_act=0.80)
    digest = ScreenDigest(
        focused_window="Inbox - Mail",
        visible_targets=("Archive", "Reply", "Scroll"),
        ocr_lines=("Unread messages",),
        dirty_tile_count=0,
    )

    # Mid-utterance, no pause, hesitation -> low P_end and P_commit
    mid = head.score(
        "scroll um",
        digest,
        ProsodyFeatures(pause_ms=0.0, pitch_slope=0.4, energy_derivative=0.3, spectral_flux=2.0),
        candidate_action=("scroll_down", "Inbox"),
    )
    assert 0.0 < mid.p_end < 0.5
    assert 0.0 < mid.p_commit < head.theta_prime
    assert not mid.should_prime
    assert not mid.should_act

    # Strong pause + falling pitch + screen-aligned L1 action -> should_prime and should_act
    ready_l1 = head.score(
        "scroll down inbox.",
        digest,
        ProsodyFeatures(pause_ms=350.0, pitch_slope=-0.8, energy_derivative=-0.6, spectral_flux=0.1),
        candidate_action=("scroll_down", "Inbox"),
    )
    assert ready_l1.p_end > 0.8
    assert ready_l1.p_commit >= head.theta_act
    assert ready_l1.reversibility == ReversibilityClass.L1
    assert ready_l1.should_prime
    assert ready_l1.should_act


def test_commit_head_never_acts_on_l2_or_l3():
    head = CommitHead(theta_prime=0.55, theta_act=0.80)
    digest = ScreenDigest(
        focused_window="Compose",
        visible_targets=("Send", "Subject"),
        dirty_tile_count=0,
    )
    prosody = ProsodyFeatures(pause_ms=500.0, pitch_slope=-1.0, energy_derivative=-0.8, spectral_flux=0.0)

    l3_score = head.score(
        "click send.",
        digest,
        prosody,
        candidate_action=("click", "Send"),
    )
    assert l3_score.reversibility == ReversibilityClass.L3
    assert l3_score.p_commit >= head.theta_act
    assert l3_score.should_prime
    assert not l3_score.should_act

    l2_score = head.score(
        "type hello in subject.",
        digest,
        prosody,
        candidate_action=("type", "Subject"),
    )
    assert l2_score.reversibility == ReversibilityClass.L2
    assert l2_score.p_commit >= head.theta_act
    assert l2_score.should_prime
    assert not l2_score.should_act


def test_commit_head_invalid_config():
    with pytest.raises(ValueError):
        CommitHead(theta_prime=0.9, theta_act=0.8)
    with pytest.raises(ValueError):
        CommitHead(temperature=0.0)


# ---------------------------------------------------------------------------
# 3. SDV tests
# ---------------------------------------------------------------------------


def test_semantic_delta_gate_filters_cosmetic_and_tracks_epochs():
    gate = SemanticDeltaGate(min_pixel_delta=2.0, epoch_reset_ratio=0.5)

    # Initial frame establishes baseline tiles
    r1 = gate.process(
        [
            TileUpdate("t1", "h1", semantic_kind="button"),
            TileUpdate("t2", "h2", semantic_kind="text"),
            TileUpdate("t3", "h3", semantic_kind="input"),
            TileUpdate("t4", "h4", semantic_kind="dialog"),
            TileUpdate("caret", "c1", semantic_kind="caret"),
        ],
        window_id="Editor",
    )
    assert r1.should_emit
    assert r1.layout_epoch == 0
    assert len(r1.changed_tiles) == 4
    assert r1.filtered_cosmetic_count == 1

    # Blinking caret + video + sub-threshold jitter only -> suppressed!
    r2 = gate.process(
        [
            TileUpdate("t1", "h1", semantic_kind="button"),
            TileUpdate("caret", "c2", semantic_kind="caret"),
            TileUpdate("vid", "v1", semantic_kind="video"),
            TileUpdate("jit", "j1", semantic_kind="unknown", pixel_delta=0.5),
        ],
        window_id="Editor",
    )
    assert not r2.should_emit
    assert len(r2.changed_tiles) == 0
    assert r2.filtered_cosmetic_count == 3
    assert r2.unchanged_count == 1

    # Cosmetic kind with actual OCR/UIA text_diff is NOT suppressed
    r3 = gate.process(
        [TileUpdate("vid", "v2", semantic_kind="video", text_diff="Play -> Pause")],
        window_id="Editor",
    )
    assert r3.should_emit
    assert len(r3.changed_tiles) == 1

    # Window switch bumps layout_epoch
    r4 = gate.process([TileUpdate("t1", "h1", semantic_kind="button")], window_id="Browser")
    assert r4.epoch_changed
    assert r4.layout_epoch == 1
    assert r4.should_emit


def test_semantic_delta_gate_major_layout_churn_bumps_epoch():
    gate = SemanticDeltaGate(epoch_reset_ratio=0.5)
    gate.process(
        [
            {"tile_id": "a", "content_hash": "1", "semantic_kind": "text"},
            {"tile_id": "b", "content_hash": "1", "semantic_kind": "text"},
            {"tile_id": "c", "content_hash": "1", "semantic_kind": "text"},
            {"tile_id": "d", "content_hash": "1", "semantic_kind": "text"},
        ],
        window_id="App",
    )
    # 2 of 4 tiles changed (50%) -> bumps layout_epoch
    res = gate.process(
        [
            {"tile_id": "a", "content_hash": "2", "semantic_kind": "text"},
            {"tile_id": "b", "content_hash": "2", "semantic_kind": "text"},
        ],
        window_id="App",
    )
    assert res.epoch_changed
    assert res.layout_epoch == 1
