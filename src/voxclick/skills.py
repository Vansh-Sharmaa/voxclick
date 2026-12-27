"""Installable skills and learn-from-run helpers.

Skills unify saved workflows, learned shortcuts, and URL-installed SKILL.md /
workflow definitions. Installed and learned steps always run through the normal
LineParser and SafetyGate; nothing is executed at install time.
"""

from __future__ import annotations

import json
import os
import re
import tempfile
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Any
from urllib.parse import urlsplit

import httpx

from .tools import ToolUnavailable, safe_url
from .workflows import MAX_STEPS, WorkflowError, normalize_name, split_steps, validate_step

MAX_SKILL_BYTES = 64 * 1024
MAX_SKILLS = 200
_SENSITIVE_PATTERNS = re.compile(
    r"(?:password|passcode|otp|secret|token|api[\s_-]?key|credential|ssh[\s_-]?key|private[\s_-]?key|credit[\s_-]?card|cvv|\bpin\b)",
    re.I,
)


class SkillError(ValueError):
    """A skill could not be fetched, parsed, or saved."""


def normalize_skill_url(url: str) -> str:
    """Validate http(s) URL (SSRF-safe) and convert GitHub blob URLs to raw."""
    validated = safe_url(url, allow_private=False, resolve=True)
    parts = urlsplit(validated)
    if parts.hostname in ("github.com", "www.github.com"):
        segments = [s for s in parts.path.split("/") if s]
        # /owner/repo/blob/branch/path/to/SKILL.md -> raw.githubusercontent.com/owner/repo/branch/path/to/SKILL.md
        if len(segments) >= 5 and segments[2] == "blob":
            owner, repo, _, branch, *rest = segments
            return f"https://raw.githubusercontent.com/{owner}/{repo}/{branch}/{'/'.join(rest)}"
    return validated


def parse_skill_payload(raw_text: str, *, source_url: str = "") -> dict[str, Any]:
    """Parse a SKILL.md or JSON workflow definition without executing anything."""
    if not raw_text or len(raw_text.encode("utf-8", errors="ignore")) > MAX_SKILL_BYTES:
        raise SkillError(f"Skill file is empty or exceeds {MAX_SKILL_BYTES // 1024} KB limit.")

    stripped = raw_text.strip()
    if stripped.startswith("{"):
        try:
            data = json.loads(stripped)
        except json.JSONDecodeError as exc:
            raise SkillError(f"Invalid JSON skill: {exc}") from exc
        if not isinstance(data, dict):
            raise SkillError("JSON skill must be an object.")
        name = normalize_name(str(data.get("name") or ""))
        description = " ".join(str(data.get("description") or "").split())[:300]
        raw_steps = data.get("steps")
        if isinstance(raw_steps, str):
            steps = split_steps(raw_steps)
        elif isinstance(raw_steps, list):
            steps = [str(s).strip() for s in raw_steps if str(s).strip()]
        else:
            raise SkillError("JSON skill must include 'steps'.")
    else:
        name = ""
        description = ""
        body = stripped
        if stripped.startswith("---"):
            parts = stripped.split("---", 2)
            if len(parts) >= 3:
                fm, body = parts[1], parts[2]
                for line in fm.splitlines():
                    if ":" not in line:
                        continue
                    k, _, v = line.partition(":")
                    key = k.strip().lower()
                    val = v.strip().strip('"\'')
                    if key == "name" and val:
                        name = val
                    elif key == "description" and val:
                        description = val[:300]
        if not name:
            for line in body.splitlines():
                m = re.match(r"^#\s+(.+)$", line.strip())
                if m:
                    name = m.group(1).strip()
                    break
        name = normalize_name(name or "imported-skill")

        steps: list[str] = []
        in_code = False
        for line in body.splitlines():
            s = line.strip()
            if s.startswith("```"):
                in_code = not in_code
                continue
            if in_code and s and not s.startswith("#"):
                steps.append(s)
            elif not in_code and re.match(r"^(?:[-*]|\d+\.)\s+", s):
                item = re.sub(r"^(?:[-*]|\d+\.)\s+", "", s).strip().strip("`")
                if item:
                    steps.append(item)
        if not steps:
            raise SkillError("SKILL.md must contain at least one command step (in a code block or list).")

    if len(steps) > MAX_STEPS:
        raise SkillError(f"A skill can have at most {MAX_STEPS} steps (got {len(steps)}).")
    for step in steps:
        try:
            validate_step(step)
        except WorkflowError as exc:
            raise SkillError(str(exc)) from exc

    return {
        "name": name,
        "description": description or f"Imported skill ({len(steps)} step(s))",
        "steps": steps,
        "source_url": source_url,
    }


def fetch_skill(url: str, *, client: httpx.Client | None = None) -> dict[str, Any]:
    """Fetch and validate a skill from an http(s) URL without executing anything.

    Every redirect hop is re-validated with ``safe_url`` so an external URL
    cannot redirect into a private/loopback network address.
    """
    try:
        target = normalize_skill_url(url)
    except ToolUnavailable as exc:
        raise SkillError(str(exc)) from exc

    own_client = client is None
    http = client or httpx.Client(timeout=10.0, follow_redirects=False)
    try:
        current = target
        for _ in range(5):
            if hasattr(http, "stream"):
                with http.stream("GET", current) as resp:
                    if resp.status_code in (301, 302, 303, 307, 308):
                        loc = resp.headers.get("location", "").strip()
                        if not loc:
                            raise SkillError("Redirect response missing Location header.")
                        from urllib.parse import urljoin

                        next_url = urljoin(current, loc)
                        try:
                            current = normalize_skill_url(next_url)
                        except ToolUnavailable as exc:
                            raise SkillError(f"Blocked unsafe redirect: {exc}") from exc
                        continue
                    resp.raise_for_status()
                    cl = resp.headers.get("content-length")
                    if cl is not None:
                        try:
                            if int(cl) > MAX_SKILL_BYTES:
                                raise SkillError(f"Skill file exceeds {MAX_SKILL_BYTES // 1024} KB limit.")
                        except ValueError:
                            pass
                    chunks: list[bytes] = []
                    total = 0
                    for chunk in resp.iter_bytes():
                        total += len(chunk)
                        if total > MAX_SKILL_BYTES:
                            raise SkillError(f"Skill file exceeds {MAX_SKILL_BYTES // 1024} KB limit.")
                        chunks.append(chunk)
                    raw = b"".join(chunks).decode("utf-8", errors="replace")
                    return parse_skill_payload(raw, source_url=current)
            resp = http.get(current)
            if resp.status_code in (301, 302, 303, 307, 308):
                loc = resp.headers.get("location", "").strip()
                if not loc:
                    raise SkillError("Redirect response missing Location header.")
                from urllib.parse import urljoin

                next_url = urljoin(current, loc)
                try:
                    current = normalize_skill_url(next_url)
                except ToolUnavailable as exc:
                    raise SkillError(f"Blocked unsafe redirect: {exc}") from exc
                continue
            resp.raise_for_status()
            raw = resp.text
            if len(raw.encode("utf-8", errors="ignore")) > MAX_SKILL_BYTES:
                raise SkillError(f"Skill file exceeds {MAX_SKILL_BYTES // 1024} KB limit.")
            return parse_skill_payload(raw, source_url=current)
        raise SkillError("Too many redirects while fetching skill.")
    except SkillError:
        raise
    except httpx.HTTPError as exc:
        raise SkillError(f"Could not fetch skill: {exc}") from exc
    finally:
        if own_client:
            http.close()


def has_sensitive_actions(task: str, lines: list[str]) -> bool:
    """True when a run looks like it touched passwords, tokens, keys, or secrets."""
    if _SENSITIVE_PATTERNS.search(task or ""):
        return True
    for line in lines:
        if _SENSITIVE_PATTERNS.search(line or ""):
            return True
    return False


@dataclass(frozen=True)
class InstalledSkill:
    name: str
    description: str
    steps: list[str]
    source_url: str
    installed_at: float

    def as_dict(self) -> dict[str, Any]:
        return {
            "name": self.name,
            "description": self.description,
            "steps": list(self.steps),
            "source_url": self.source_url,
            "installed_at": self.installed_at,
        }


class SkillStore:
    """Stores URL-installed skills under the brain's data dir (skills.json)."""

    def __init__(self, data_dir: str | os.PathLike | None = None) -> None:
        from .identity import data_dir as default_data_dir

        base = Path(data_dir) if data_dir else default_data_dir()
        self.path = Path(base) / "skills.json"

    def _load_raw(self) -> dict[str, dict[str, Any]]:
        try:
            data = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return {}
        return data if isinstance(data, dict) else {}

    def _write_raw(self, data: dict[str, dict[str, Any]]) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".skills-", suffix=".tmp", dir=str(self.path.parent))
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(dict(sorted(data.items())), fh, indent=2)
            os.replace(tmp, self.path)
        except BaseException:
            try:
                os.unlink(tmp)
            except OSError:
                pass
            raise

    def list(self) -> list[InstalledSkill]:
        out: list[InstalledSkill] = []
        for name, row in sorted(self._load_raw().items()):
            if not isinstance(row, dict):
                continue
            steps = [str(s) for s in (row.get("steps") or []) if str(s).strip()]
            if not steps:
                continue
            out.append(
                InstalledSkill(
                    name=name,
                    description=str(row.get("description") or ""),
                    steps=steps,
                    source_url=str(row.get("source_url") or ""),
                    installed_at=float(row.get("installed_at") or 0.0),
                )
            )
        return out

    def get(self, name: str) -> InstalledSkill | None:
        key = normalize_name(name)
        for item in self.list():
            if item.name == key:
                return item
        return None

    def install(self, preview: dict[str, Any], *, confirmed: bool = False) -> InstalledSkill:
        if not confirmed:
            raise SkillError("Installing a skill requires explicit confirmation.")
        key = normalize_name(str(preview.get("name") or ""))
        steps = [str(s).strip() for s in (preview.get("steps") or []) if str(s).strip()]
        if not steps:
            raise SkillError("Skill has no steps.")
        for step in steps:
            validate_step(step)
        data = self._load_raw()
        if key not in data and len(data) >= MAX_SKILLS:
            raise SkillError(f"At most {MAX_SKILLS} installed skills are allowed.")
        entry = {
            "description": str(preview.get("description") or "")[:300],
            "steps": steps,
            "source_url": str(preview.get("source_url") or ""),
            "installed_at": time.time(),
        }
        data[key] = entry
        self._write_raw(data)
        return InstalledSkill(
            name=key,
            description=entry["description"],
            steps=steps,
            source_url=entry["source_url"],
            installed_at=entry["installed_at"],
        )

    def remove(self, name: str) -> bool:
        key = normalize_name(name)
        data = self._load_raw()
        if key not in data:
            return False
        del data[key]
        self._write_raw(data)
        return True
