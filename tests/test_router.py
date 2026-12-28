from __future__ import annotations

from voxclick.router import SmartRouter, TIER_CLARIFY, TIER_COMPLEX, TIER_MEDIUM, TIER_SIMPLE


def test_smart_router_tiers_and_three_strike_cap():
    router = SmartRouter(max_clarify=3)

    d_simple = router.classify("What is the capital of Japan?")
    assert d_simple.tier == TIER_SIMPLE
    assert d_simple.text_only is True

    d_medium = router.classify("Click the Submit button")
    assert d_medium.tier == TIER_MEDIUM
    assert d_medium.text_only is False

    d_complex = router.classify("Open Chrome and then search for flights")
    assert d_complex.tier == TIER_COMPLEX
    assert d_complex.text_only is False

    # 3-strike clarify cap
    assert router.classify("do it", topic_key="t1").tier == TIER_CLARIFY
    assert router.classify("fix it", topic_key="t1").tier == TIER_CLARIFY
    assert router.classify("help", topic_key="t1").tier == TIER_CLARIFY
    d_esc = router.classify("do it", topic_key="t1")
    assert d_esc.tier == TIER_COMPLEX
    assert d_esc.escalated is True
