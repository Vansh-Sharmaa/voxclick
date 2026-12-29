"""Web capability pack: bounded crawling and file downloads.

Both tools validate every URL (including each redirect hop) through the same
SSRF guard as the rest of the toolbelt, cap response sizes, and confine
downloads to the workspace. Downloaded content is returned as untrusted data.
"""

from __future__ import annotations

import re
from collections import deque
from html.parser import HTMLParser
from pathlib import Path
from typing import Any
from urllib.parse import unquote, urljoin, urlsplit, urlunsplit

import httpx

from . import ToolUnavailable, safe_url
from .registry import ToolSpec

_DEFAULT_UA = "VoxClick/1.0 (+desktop assistant)"
_SKIP_EXTENSIONS = (
    ".pdf", ".zip", ".rar", ".7z", ".tar", ".gz", ".exe", ".msi", ".dmg",
    ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".ico", ".mp3", ".mp4",
    ".wav", ".avi", ".mov", ".woff", ".woff2", ".ttf", ".eot",
)


class _PageParser(HTMLParser):
    def __init__(self) -> None:
        super().__init__(convert_charrefs=True)
        self.title_parts: list[str] = []
        self.text_parts: list[str] = []
        self.links: list[str] = []
        self.description = ""
        self._skip = 0
        self._in_title = False

    def handle_starttag(self, tag: str, attrs: list[tuple[str, str | None]]) -> None:
        name = tag.lower()
        if name in ("script", "style", "noscript", "template", "svg"):
            self._skip += 1
            return
        if name == "title":
            self._in_title = True
            return
        if self._skip:
            return
        attr = {k.lower(): (v or "") for k, v in attrs}
        if name in ("a", "area") and attr.get("href"):
            self.links.append(attr["href"])
        elif name == "link" and attr.get("href") and "canonical" in attr.get("rel", "").lower():
            self.links.append(attr["href"])
        elif name == "meta" and attr.get("name", "").lower() == "description":
            self.description = attr.get("content", "")

    def handle_endtag(self, tag: str) -> None:
        name = tag.lower()
        if name in ("script", "style", "noscript", "template", "svg") and self._skip:
            self._skip -= 1
        elif name == "title":
            self._in_title = False

    def handle_data(self, data: str) -> None:
        if self._skip:
            return
        text = data.strip()
        if not text:
            return
        if self._in_title:
            self.title_parts.append(text)
        else:
            self.text_parts.append(text)


def _normalize_url(base: str, href: str) -> str:
    absolute = urljoin(base, href.strip())
    parts = urlsplit(absolute)
    if parts.scheme not in ("http", "https") or not parts.hostname:
        return ""
    path = parts.path or "/"
    if path.lower().endswith(_SKIP_EXTENSIONS):
        return ""
    return urlunsplit((parts.scheme, parts.netloc, path, parts.query, ""))


def _host_key(url: str) -> str:
    host = (urlsplit(url).hostname or "").lower()
    return host[4:] if host.startswith("www.") else host


def _sanitize_filename(value: str) -> str:
    name = unquote(str(value or "")).strip().replace("\\", "/").split("/")[-1]
    name = re.sub(r"[^A-Za-z0-9._ -]+", "_", name).strip(" .")
    return name[:120] or "download.bin"


class WebTools:
    def __init__(
        self,
        root: Any,
        *,
        allow_private_urls: bool = False,
        transport: Any = None,
        max_download_bytes: int = 10 * 1024 * 1024,
    ) -> None:
        self.root = Path(root).expanduser().resolve()
        self.root.mkdir(parents=True, exist_ok=True)
        self.allow_private_urls = bool(allow_private_urls)
        self.transport = transport
        self.max_download_bytes = int(max_download_bytes)
        self.user_agent = _DEFAULT_UA

    def _validate(self, url: str) -> str:
        return safe_url(url, allow_private=self.allow_private_urls, resolve=not self.allow_private_urls)

    def _client(self, timeout: float) -> httpx.AsyncClient:
        kwargs: dict[str, Any] = {
            "timeout": timeout,
            "follow_redirects": False,
            "headers": {"User-Agent": self.user_agent},
        }
        if self.transport is not None:
            kwargs["transport"] = self.transport
        return httpx.AsyncClient(**kwargs)

    async def _get(
        self, url: str, *, timeout: float = 20.0, max_bytes: int | None = None
    ) -> dict[str, Any]:
        current = self._validate(url)
        limit = max(1, int(max_bytes if max_bytes is not None else self.max_download_bytes))
        try:
            async with self._client(timeout) as client:
                for _ in range(6):
                    async with client.stream("GET", current) as response:
                        if response.status_code in (301, 302, 303, 307, 308):
                            location = response.headers.get("location")
                            if not location:
                                raise ToolUnavailable("Redirect response is missing a Location header.")
                            current = self._validate(urljoin(current, location))
                            continue
                        if response.status_code >= 400:
                            raise ToolUnavailable(
                                f"Request failed with HTTP {response.status_code} for {current}."
                            )
                        chunks: list[bytes] = []
                        total = 0
                        truncated = False
                        async for chunk in response.aiter_bytes():
                            if not chunk:
                                continue
                            remaining = limit - total
                            if len(chunk) > remaining:
                                chunks.append(chunk[:remaining])
                                total += remaining
                                truncated = True
                                break
                            chunks.append(chunk)
                            total += len(chunk)
                        return {
                            "url": current,
                            "status": response.status_code,
                            "content_type": response.headers.get("content-type", ""),
                            "headers": {k.lower(): v for k, v in response.headers.items()},
                            "content": b"".join(chunks),
                            "bytes": total,
                            "truncated": truncated,
                        }
        except httpx.HTTPError as exc:
            raise ToolUnavailable(f"Could not reach {current}: {exc}") from exc
        raise ToolUnavailable(f"Too many redirects while fetching {url}.")

    async def crawl(
        self,
        url: Any,
        *,
        depth: Any = 1,
        max_pages: Any = 5,
        same_domain: Any = True,
    ) -> dict[str, Any]:
        start = self._validate(str(url or "").strip())
        max_depth = max(0, min(int(depth or 0), 2))
        page_cap = max(1, min(int(max_pages or 5), 20))
        start_host = _host_key(start)
        queue: deque[tuple[str, int]] = deque([(start, 0)])
        visited: set[str] = set()
        pages: list[dict[str, Any]] = []
        truncated = False

        while queue:
            current, level = queue.popleft()
            if current in visited:
                continue
            if len(pages) >= page_cap:
                truncated = True
                break
            visited.add(current)
            try:
                fetched = await self._get(current, timeout=20.0, max_bytes=1_000_000)
            except (ToolUnavailable, PermissionError) as exc:
                pages.append({"url": current, "error": str(exc)[:200]})
                continue
            content_type = fetched.get("content_type", "").lower()
            if content_type and not any(t in content_type for t in ("html", "text", "xml")):
                pages.append({"url": current, "content_type": content_type, "skipped": True})
                continue
            text_raw = fetched["content"].decode("utf-8", errors="replace")
            parser = _PageParser()
            try:
                parser.feed(text_raw)
            except Exception:
                pass
            link_urls = []
            seen_links: set[str] = set()
            for href in parser.links:
                normalized = _normalize_url(current, href)
                if not normalized or normalized in seen_links:
                    continue
                if same_domain and _host_key(normalized) != start_host:
                    continue
                seen_links.add(normalized)
                link_urls.append(normalized)
            page_text = " ".join(" ".join(parser.text_parts).split())
            pages.append(
                {
                    "url": current,
                    "title": " ".join(parser.title_parts).strip()[:200],
                    "description": parser.description[:300],
                    "text": page_text[:1500],
                    "truncated": bool(fetched.get("truncated")) or len(page_text) > 1500,
                    "links": link_urls[:50],
                }
            )
            if level < max_depth:
                for link in link_urls:
                    if link not in visited:
                        queue.append((link, level + 1))
        return {
            "start": start,
            "depth": max_depth,
            "same_domain": bool(same_domain),
            "pages": pages,
            "pages_fetched": len(pages),
            "truncated": truncated or bool(queue),
        }

    async def download_file(
        self,
        url: Any,
        *,
        path: Any = "",
        filename: Any = "",
        max_bytes: Any = None,
    ) -> dict[str, Any]:
        target_url = self._validate(str(url or "").strip())
        requested = str(path or "").strip()
        dir_hint = False
        explicit_base: Path | None = None
        if requested:
            raw = requested.replace("\\", "/")
            dir_hint = raw.endswith("/") or raw in (".", "tmp", "output")
            candidate = Path(raw.rstrip("/") if dir_hint else raw).expanduser()
            explicit_base = (candidate if candidate.is_absolute() else self.root / candidate).resolve()
            if not explicit_base.is_relative_to(self.root):
                raise PermissionError("Refused: download path is outside the workspace.")
        cap = self.max_download_bytes if max_bytes is None else max(1, int(max_bytes))
        cap = min(cap, self.max_download_bytes)
        fetched = await self._get(target_url, timeout=30.0, max_bytes=cap)
        if fetched.get("truncated"):
            raise ToolUnavailable(f"Download exceeded the {cap} byte limit.")
        disposition = fetched["headers"].get("content-disposition", "")
        name = ""
        match = re.search(r"filename\*?=(?:UTF-8''|\"?)([^\";]+)", disposition, re.I)
        if match:
            name = match.group(1).strip()
        if str(filename or "").strip():
            name = str(filename).strip()
        if not name:
            name = urlsplit(fetched["url"]).path.rsplit("/", 1)[-1] or "download.bin"
        name = _sanitize_filename(name)
        if explicit_base is not None:
            target = (explicit_base / name).resolve() if dir_hint else explicit_base
        else:
            target = (self.root / "tmp" / name).resolve()
        if not target.is_relative_to(self.root):
            raise PermissionError("Refused: download path is outside the workspace.")
        if target.exists() and target.is_dir():
            target = (target / name).resolve()
        if not target.suffix:
            guessed = fetched["headers"].get("content-type", "").split(";")[0].strip().lower()
            ext_map = {
                "application/pdf": ".pdf",
                "text/csv": ".csv",
                "application/json": ".json",
                "image/png": ".png",
                "image/jpeg": ".jpg",
                "application/zip": ".zip",
            }
            target = target.with_suffix(ext_map.get(guessed, ".bin"))
        target.parent.mkdir(parents=True, exist_ok=True)
        data = fetched["content"]
        target.write_bytes(data)
        rel = target.resolve().relative_to(self.root).as_posix()
        return {
            "ok": True,
            "url": fetched["url"],
            "path": rel,
            "bytes": len(data),
            "content_type": fetched.get("content_type", ""),
            "artifacts": [rel] if rel.startswith("output/") else [],
            "message": f"Downloaded {rel} ({len(data)} bytes).",
        }


def web_specs(tools: WebTools) -> list[ToolSpec]:
    return [
        ToolSpec(
            name="crawl",
            description=(
                "Fetch a starting web page and crawl same-domain links up to a depth and page limit, "
                "returning titles, cleaned text and discovered links."
            ),
            parameters={
                "type": "object",
                "properties": {
                    "url": {"type": "string"},
                    "depth": {"type": "integer", "description": "Link depth (0-2, default 1)."},
                    "max_pages": {"type": "integer", "description": "Page cap (default 5)."},
                    "same_domain": {"type": "boolean", "description": "Only follow links on the same host."},
                },
                "required": ["url"],
            },
            handler=lambda a, _c: tools.crawl(
                a.get("url", ""),
                depth=a.get("depth", 1),
                max_pages=a.get("max_pages", 5),
                same_domain=a.get("same_domain", True),
            ),
            source="plugin:web",
            untrusted=True,
            risk="low",
            parallel_safe=True,
        ),
        ToolSpec(
            name="download_file",
            description=(
                "Download a file from an http(s) URL into the workspace (default tmp/, or an explicit "
                "output/ path) with an SSRF guard and size limit."
            ),
            parameters={
                "type": "object",
                "properties": {
                    "url": {"type": "string"},
                    "path": {"type": "string", "description": "Destination file path inside the workspace."},
                    "filename": {"type": "string", "description": "Override the downloaded filename."},
                    "max_bytes": {"type": "integer"},
                },
                "required": ["url"],
            },
            handler=lambda a, _c: tools.download_file(
                a.get("url", ""),
                path=a.get("path", ""),
                filename=a.get("filename", ""),
                max_bytes=a.get("max_bytes"),
            ),
            mutating=True,
            source="plugin:web",
            untrusted=True,
            risk="medium",
            parallel_safe=False,
        ),
    ]
