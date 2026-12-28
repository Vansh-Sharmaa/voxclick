from __future__ import annotations

from voxclick.compaction import compact_history, estimate_tokens


def test_compaction_preserves_identifiers_and_recent_turns():
    uuid_val = "123e4567-e89b-12d3-a456-426614174000"
    win_path = r"D:\freefall\VoxClick\src\voxclick\blackout.py"
    url_val = "https://example.com/docs/v1"
    ip_val = "192.168.1.42:8080"
    sha_val = "a1b2c3d4e5f60718293a4b5c6d7e8f90"

    history = [
        (f"Read {win_path} and check {url_val}", f"Verified {uuid_val}", True),
        (f"Ping {ip_val} with hash {sha_val}", "Reachable " + ("x" * 300), True),
        ("Step 3", "Done " + ("y" * 300), True),
        ("Step 4", "Done " + ("z" * 300), True),
        ("Latest question", "Latest answer", True),
    ]
    out = compact_history(history, token_budget=100, keep_recent=2, max_summary_chars=600)
    assert "Earlier summary:" in out
    assert win_path in out
    assert url_val in out
    assert uuid_val in out
    assert ip_val in out
    assert sha_val in out
    assert "Latest question" in out
    assert estimate_tokens("abcd" * 10) == 10
