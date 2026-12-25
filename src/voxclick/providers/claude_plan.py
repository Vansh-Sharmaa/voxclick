"""Claude subscription provider: plans through the user's own Claude Code CLI.

Mirrors ``providers/chatgpt.py``: detects an already installed and signed-in
Claude Code CLI (``claude``) and its local credential store without inventing
OAuth endpoints, never storing tokens in plaintext, and never installing or
downloading binaries. Every line yielded goes through the normal ``LineParser``,
safety gate, and mode checks.
"""

from __future__ import annotations

import asyncio
import os
import subprocess
import sys
import time
from contextlib import suppress
from pathlib import Path
from typing import Any, AsyncIterator, Sequence

from ..config import Config
from .base import Frame, Message, ProviderError, StreamTiming, ToolSpec

INSTALL_HINT = "Install Claude Code CLI and run `claude login`, or use an ANTHROPIC_API_KEY."
SIGN_IN_HINT = "Run `claude login` in your terminal to connect your Claude subscription."

_USUAL_DIRS = (
    Path.home() / ".local" / "bin",
    Path.home() / ".npm-global" / "bin",
    Path("/opt/homebrew/bin"),
    Path("/usr/local/bin"),
)
_WINDOWS_DIRS = (
    Path.home() / ".local" / "bin",
    Path(os.environ.get("LOCALAPPDATA", "")) / "Programs" / "claude" if os.environ.get("LOCALAPPDATA") else None,
    Path(os.environ.get("APPDATA", "")) / "npm" if os.environ.get("APPDATA") else None,
)


def _candidate_names() -> tuple[str, ...]:
    return ("claude.exe", "claude.cmd", "claude") if sys.platform == "win32" else ("claude",)


def _is_usable_binary(path: Path) -> bool:
    try:
        if not path.is_file():
            return False
        if sys.platform != "win32" and not os.access(path, os.X_OK):
            return False
        return True
    except OSError:
        return False


def find_claude(cfg: Config | None = None) -> Path | None:
    """Locate a trusted `claude` CLI binary without installing anything."""
    explicit = ""
    if cfg is not None:
        explicit = str(getattr(cfg, "claude_bin", "") or "").strip()
    if not explicit:
        explicit = os.environ.get("VOXCLICK_CLAUDE_BIN", "").strip()
    if explicit:
        p = Path(explicit).expanduser()
        return p if p.is_absolute() and _is_usable_binary(p) else None

    dirs: list[Path] = []
    if sys.platform == "win32":
        dirs.extend(d for d in _WINDOWS_DIRS if d is not None)
    else:
        dirs.extend(_USUAL_DIRS)
    for raw in os.environ.get("PATH", "").split(os.pathsep):
        raw = raw.strip()
        if not raw or raw in (".", "./", ".\\"):
            continue
        p = Path(raw)
        if p.is_absolute():
            dirs.append(p)

    names = _candidate_names()
    for d in dirs:
        for name in names:
            cand = d / name
            if _is_usable_binary(cand):
                return cand
    return None


def _has_local_claude_credentials() -> bool:
    """Check whether Claude Code's local credential file exists (never reads or returns tokens)."""
    candidates = [
        Path.home() / ".claude" / ".credentials.json",
        Path.home() / ".claude" / "credentials.json",
    ]
    for p in candidates:
        try:
            if p.is_file() and p.stat().st_size > 2:
                return True
        except OSError:
            continue
    return False


_STATUS_CACHE: dict[str, tuple[float, str]] = {}
_STATUS_TTL_S = 30.0


def login_status(claude_bin: Path | None, *, use_cache: bool = False) -> str:
    """Return 'connected', 'signed_out', or 'unavailable' without exposing tokens."""
    if claude_bin is None:
        return "unavailable"
    key = str(claude_bin)
    now = time.monotonic()
    if use_cache:
        cached = _STATUS_CACHE.get(key)
        if cached is not None and (now - cached[0]) < _STATUS_TTL_S:
            return cached[1]
    result = "signed_out"
    try:
        proc = subprocess.run(
            [key, "auth", "status"],
            capture_output=True,
            text=True,
            timeout=5,
            stdin=subprocess.DEVNULL,
            env=_trimmed_env(),
        )
        combined = f"{proc.stdout}\n{proc.stderr}".lower()
        if proc.returncode == 0 and (
            "logged in" in combined or "authenticated" in combined or '"loggedIn": true' in combined or '"logged_in": true' in combined
        ):
            result = "connected"
        elif "not logged in" in combined or "logged out" in combined or '"loggedIn": false' in combined:
            result = "signed_out"
        elif proc.returncode == 0 and _has_local_claude_credentials():
            result = "connected"
        else:
            result = "connected" if _has_local_claude_credentials() else "signed_out"
    except (OSError, subprocess.SubprocessError):
        result = "connected" if _has_local_claude_credentials() else "signed_out"
    _STATUS_CACHE[key] = (now, result)
    return result


def detect_claude(cfg: Config | None = None) -> dict[str, Any]:
    """Structured status for UI/CLI without leaking credentials."""
    bin_path = find_claude(cfg)
    state = login_status(bin_path)
    if state == "connected":
        detail = f"Connected via Claude Code CLI ({bin_path}). No API key needed."
    elif state == "signed_out":
        detail = f"Claude Code CLI found at {bin_path}, but not signed in. {SIGN_IN_HINT}"
    else:
        detail = f"Unavailable: Claude Code CLI not found. {INSTALL_HINT}"
    return {
        "installed": bin_path is not None,
        "signed_in": state == "connected",
        "state": state,
        "path": str(bin_path) if bin_path else "",
        "detail": detail,
    }


def _trimmed_env() -> dict[str, str]:
    """Pass a clean environment without third-party API keys."""
    keep = {"PATH", "HOME", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP", "SYSTEMROOT", "COMSPEC", "LANG", "LC_ALL"}
    return {k: v for k, v in os.environ.items() if k.upper() in keep or k in keep}


class ClaudePlanProvider:
    """Runs the user's signed-in Claude Code CLI in single-turn print mode."""

    supports_images = False
    supports_audio_in = False

    def __init__(self, model: str = "sonnet", config: Config | None = None) -> None:
        self.model = model or "sonnet"
        self.name = f"claude-plan:{self.model}"
        self.config = config
        self.timing = StreamTiming()

    async def stream(
        self,
        messages: list[Message],
        *,
        images: Sequence[Frame] = (),
        tools: Sequence[ToolSpec] = (),
        max_tokens: int = 800,
    ) -> AsyncIterator[str]:
        bin_path = find_claude(self.config)
        if bin_path is None:
            raise ProviderError(f"Claude Code CLI not found. {INSTALL_HINT}")
        state = login_status(bin_path, use_cache=True)
        if state != "connected":
            raise ProviderError(f"Claude Code CLI is not signed in. {SIGN_IN_HINT}")

        self.timing = StreamTiming()
        system_prompt = "\n\n".join(m.content for m in messages if m.role == "system")
        user_prompt = "\n\n".join(m.content for m in messages if m.role != "system")
        argv = [str(bin_path), "-p", "--output-format", "text", "--tools", ""]
        if self.model and self.model not in ("default", "claude", "claude-plan"):
            argv.extend(["--model", self.model])
        if system_prompt:
            if len(system_prompt) <= 8000:
                argv.extend(["--system-prompt", system_prompt])
            else:
                user_prompt = f"{system_prompt}\n\n{user_prompt}" if user_prompt else system_prompt

        proc = await asyncio.create_subprocess_exec(
            *argv,
            stdin=asyncio.subprocess.PIPE,
            stdout=asyncio.subprocess.PIPE,
            stderr=asyncio.subprocess.PIPE,
            env=_trimmed_env(),
        )
        timeout_s = float(getattr(self.config, "max_seconds", 120) or 120) if self.config else 120.0
        try:
            async with asyncio.timeout(timeout_s):
                stdout_bytes, stderr_bytes = await proc.communicate(user_prompt.encode("utf-8"))
        except (TimeoutError, asyncio.CancelledError):
            with suppress(Exception):
                proc.kill()
            with suppress(Exception):
                await proc.wait()
            raise
        if proc.returncode != 0:
            err = (stderr_bytes or b"").decode("utf-8", errors="replace").strip()
            raise ProviderError(f"Claude Code CLI failed (exit {proc.returncode}): {err[:240]}")
        text = (stdout_bytes or b"").decode("utf-8", errors="replace")
        if text:
            self.timing.mark_token()
            yield text
