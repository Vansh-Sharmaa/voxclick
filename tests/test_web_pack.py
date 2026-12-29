from __future__ import annotations

import asyncio

import httpx
import pytest

from voxclick.blackout import NETWORK_TOOL_NAMES
from voxclick.tools import ToolUnavailable
from voxclick.tools.web_pack import WebTools


def _run(coro):
    return asyncio.run(coro)


def _transport() -> httpx.MockTransport:
    calls: list[str] = []

    def handler(request: httpx.Request) -> httpx.Response:
        url = str(request.url)
        calls.append(url)
        if url == "https://example.com/":
            return httpx.Response(
                200,
                headers={"content-type": "text/html; charset=utf-8"},
                html=(
                    "<html><head><title>Demo Home</title>"
                    "<meta name='description' content='demo site'></head>"
                    "<body><h1>Hello</h1><a href='/about'>About</a>"
                    "<a href='/missing'>Missing</a><a href='https://other.test/x'>Other</a>"
                    "<script>bad()</script></body></html>"
                ),
            )
        if url == "https://example.com/about":
            return httpx.Response(
                200,
                headers={"content-type": "text/html"},
                text="<html><head><title>About</title></head><body><p>About us</p></body></html>",
            )
        if url == "https://example.com/redir":
            return httpx.Response(302, headers={"location": "/file"})
        if url == "https://example.com/file":
            return httpx.Response(
                200,
                headers={"content-type": "text/plain", "content-disposition": 'attachment; filename="notes.txt"'},
                content=b"hello world",
            )
        if url == "https://example.com/big":
            return httpx.Response(200, content=b"0123456789")
        return httpx.Response(404, text="missing")

    return httpx.MockTransport(handler)


def test_crawl_same_domain_depth_and_text(tmp_path):
    tools = WebTools(tmp_path, allow_private_urls=True, transport=_transport())
    result = _run(tools.crawl("https://example.com/", depth=1, max_pages=5, same_domain=True))
    urls = [p["url"] for p in result["pages"]]
    assert urls[0] == "https://example.com/"
    assert "https://example.com/about" in urls
    assert "https://example.com/missing" in urls
    assert "https://other.test/x" not in urls
    home = result["pages"][0]
    assert home["title"] == "Demo Home"
    assert "Hello" in home["text"]
    assert "bad()" not in home["text"]
    assert "About us" in result["pages"][1]["text"]


def test_download_follows_redirect_and_writes_file(tmp_path):
    tools = WebTools(tmp_path, allow_private_urls=True, transport=_transport())
    res = _run(tools.download_file("https://example.com/redir"))
    assert res["path"] == "tmp/notes.txt"
    assert res["bytes"] == 11
    assert (tmp_path / "tmp" / "notes.txt").read_bytes() == b"hello world"
    assert res["artifacts"] == []

    out = _run(tools.download_file("https://example.com/file", path="output/notes.txt"))
    assert out["path"] == "output/notes.txt"
    assert out["artifacts"] == ["output/notes.txt"]


def test_download_cap_and_confinement(tmp_path):
    tools = WebTools(tmp_path, allow_private_urls=True, transport=_transport())
    with pytest.raises(ToolUnavailable) as exc:
        _run(tools.download_file("https://example.com/big", max_bytes=5))
    assert "exceeded" in str(exc.value)
    with pytest.raises(PermissionError):
        _run(tools.download_file("https://example.com/file", path="../escape.txt"))


def test_download_blocks_loopback_by_default(tmp_path):
    tools = WebTools(tmp_path)
    with pytest.raises(ToolUnavailable):
        _run(tools.download_file("http://127.0.0.1/secret"))


def test_network_tools_blocked_in_blackout_names():
    assert "crawl" in NETWORK_TOOL_NAMES
    assert "download_file" in NETWORK_TOOL_NAMES
