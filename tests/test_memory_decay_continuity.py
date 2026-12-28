from __future__ import annotations

import time

from voxclick.memory import MemoryStore


def test_memory_decay_math_and_immunity(tmp_path):
    store = MemoryStore(tmp_path / "memory.db")
    now = time.time()
    forty_five_days_ago = now - (45.0 * 86400.0)

    # Non-immune inferred fact (confidence 0.8) -> decays to ~0.4 after 45 days
    f_inferred = store.remember("User likes dark mode", category="preference", source="session", confidence=0.8)
    # Immune user-stated fact
    f_user = store.remember("My name is Sam", category="fact", source="user", confidence=0.8)
    # Immune high-confidence fact
    f_high = store.remember("Works on Windows", category="fact", source="session", confidence=0.96)
    # Immune lesson
    f_lesson = store.remember("Verify button first", category="lesson", source="reflection", confidence=0.7)

    with store._connect() as con:
        con.execute("UPDATE facts SET updated_at = ?", (forty_five_days_ago,))

    dry = store.decay(dry_run=True, now=now)
    assert dry["decayed"] == 1
    assert dry["immune"] == 3

    res = store.decay(dry_run=False, now=now)
    assert res["decayed"] == 1

    facts = {f["id"]: f for f in store.list_facts(status="active", limit=50)}
    assert abs(facts[f_inferred["id"]]["confidence"] - 0.4) < 0.02
    assert facts[f_user["id"]]["confidence"] == 0.8
    assert facts[f_high["id"]]["confidence"] == 0.96
    assert facts[f_lesson["id"]]["confidence"] == 0.7
    store.close()


def test_entity_continuity_and_mentions(tmp_path):
    store = MemoryStore(tmp_path / "memory.db")
    e1 = store.upsert_entity(
        type="project",
        canonical_name="VoxClick",
        notes="Voice desktop agent",
        relations=[{"relation": "uses", "target": "Python"}],
    )
    assert e1["mention_count"] == 1
    e2 = store.upsert_entity(type="project", canonical_name="VoxClick")
    assert e2["mention_count"] == 2
    assert e2["last_seen"] > 0

    lines = store.continuity(limit=3)
    assert any("VoxClick" in ln for ln in lines)
    store.close()
