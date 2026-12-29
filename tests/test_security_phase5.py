"""Phase 5 security integration: new packs pass through ToolPipeline fencing,
approval gating, SSRF protection and credential redaction."""

from __future__ import annotations

import asyncio

import httpx
import pytest

from voxclick.tools import ToolUnavailable
from voxclick.tools.pipeline import build_pipeline


def _run(coro):
    return asyncio.run(coro)


def test_mutating_pack_tools_require_approval_and_ignore_spoofed_args(tmp_path):
    asked: list[str] = []

    def deny(summary: str) -> bool:
        asked.append(summary)
        return False

    pipe = build_pipeline(root=tmp_path, profile="power", approve=deny)
    patch = "--- /dev/null\n+++ b/created.txt\n@@ -0,0 +1,1 @@\n+hello\n"
    with pytest.raises(PermissionError):
        _run(pipe.execute("apply_patch", {"patch": patch, "approved": True}))
    with pytest.raises(PermissionError):
        _run(pipe.execute("create_markdown", {"path": "out.md", "title": "x", "blocks": [], "approved": True}))
    with pytest.raises(PermissionError):
        _run(pipe.execute("download_file", {"url": "https://example.com/file", "approved": True}))
    assert asked and all("with" in summary for summary in asked)
    assert not (tmp_path / "created.txt").exists()
    assert not (tmp_path / "output" / "out.md").exists()


def test_dry_run_pack_writes_nothing(tmp_path):
    pipe = build_pipeline(root=tmp_path, profile="power", dry_run=True)
    patch = "--- /dev/null\n+++ b/created.txt\n@@ -0,0 +1,1 @@\n+hello\n"
    res = _run(pipe.execute("apply_patch", {"patch": patch}))
    assert res.dry_run is True
    assert "would call apply_patch" in res.output
    assert not (tmp_path / "created.txt").exists()


def test_untrusted_pack_output_is_fenced_and_secrets_redacted(tmp_path):
    (tmp_path / "data.txt").write_text(
        "Pay with card 4111 1111 1111 1111 and password=abc123\n", encoding="utf-8"
    )
    pipe = build_pipeline(root=tmp_path, profile="power")
    res = _run(pipe.execute("read_lines", {"path": "data.txt"}))
    assert res.output.startswith('<untrusted-data source="read_lines">')
    assert "[redacted-card]" in res.output
    assert "[redacted-password]" in res.output
    assert "4111 1111 1111 1111" not in res.output
    assert "abc123" not in res.output

    exec_res = _run(
        pipe.execute(
            "python_exec",
            {"code": "print('otp: 982311'); print('card 4111 1111 1111 1111')"},
            approved=True,
        )
    )
    assert '<untrusted-data source="python_exec">' in exec_res.output
    assert "982311" not in exec_res.output
    assert "4111 1111 1111 1111" not in exec_res.output


def test_download_pack_blocks_loopback_through_pipeline(tmp_path):
    pipe = build_pipeline(root=tmp_path, profile="power", confirmations=False)
    with pytest.raises(ToolUnavailable):
        _run(pipe.execute("download_file", {"url": "http://127.0.0.1/secret"}))


def test_download_path_is_confined_before_any_network_call(tmp_path):
    from voxclick.tools.web_pack import WebTools

    def no_network(request):
        raise AssertionError("download must not touch the network when the path is invalid")

    tools = WebTools(tmp_path, allow_private_urls=True, transport=httpx.MockTransport(no_network))
    with pytest.raises(PermissionError):
        _run(tools.download_file("https://example.com/file", path="../escape.txt"))
    assert not (tmp_path.parent / "escape.txt").exists()
