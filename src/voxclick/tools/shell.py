"""Sandboxed shell tool: one-shot commands plus bounded background jobs.

Rules enforced here, never by the model:

- the working folder must stay inside the workspace root;
- the safety gate's dangerous-shell deny rules apply (``DENY_TEXT`` and the
  Windows list), so ``rm -rf``, ``sudo``, remote scripts piped to a shell and
  power commands are refused before a process starts;
- the environment is copied without secret-looking variables (KEYS, TOKENS,
  PASSWORDS);
- every command has a timeout and its output is capped;
- background jobs are tracked with an id and can be read or stopped.

Writing to disk or changing state still needs the user's approval: the tool
registry marks ``shell`` and ``shell_stop`` as mutating and the pipeline asks.
"""

from __future__ import annotations

import asyncio
import os
import re
import subprocess
import time
from contextlib import suppress
from pathlib import Path
from typing import Any

from ..safety.gate import DENY_TEXT, WINDOWS_DENY_TEXT, normalize_for_deny
from . import ToolUnavailable
from .registry import ToolContext, ToolSpec

_ENV_SECRET = re.compile(r"(?:KEY|TOKEN|SECRET|PASSWORD|PASSWD|CREDENTIAL|AUTH|COOKIE)", re.I)
_POWER_CMD = re.compile(r"^\s*(?:shutdown|reboot|halt|poweroff)\b|\b(?:shutdown|reboot)\s+(?:/[a-z]|-[a-z])", re.I)


class ShellTool:
    def __init__(
        self,
        root: str | os.PathLike | None = None,
        *,
        timeout_s: float = 60.0,
        bg_timeout_s: float = 1800.0,
        max_output: int = 8000,
        max_jobs: int = 8,
    ) -> None:
        base = root if root is not None else (os.environ.get("VOXCLICK_WORKSPACE") or os.getcwd())
        self.root = Path(base).expanduser().resolve()
        self.timeout_s = float(timeout_s)
        self.bg_timeout_s = float(bg_timeout_s)
        self.max_output = int(max_output)
        self.max_jobs = int(max_jobs)
        self._jobs: dict[str, asyncio.Task[dict[str, Any]]] = {}
        self._out: dict[str, dict[str, Any]] = {}
        self._counter = 0

    def _env(self) -> dict[str, str]:
        return {k: v for k, v in os.environ.items() if not _ENV_SECRET.search(k)}

    def _cwd(self, cwd: str = "") -> Path:
        path = (self.root / (cwd or ".")).expanduser().resolve()
        if not path.is_relative_to(self.root):
            raise PermissionError("Refused: the working folder is outside the workspace.")
        if not path.is_dir():
            raise ToolUnavailable(f"Not a folder: {cwd or '.'}")
        return path

    @staticmethod
    def check(command: str) -> None:
        text = str(command or "").strip()
        if not text:
            raise ToolUnavailable("A shell command is required.")
        if DENY_TEXT.search(normalize_for_deny(text)) or (os.name == "nt" and WINDOWS_DENY_TEXT.search(text)):
            raise PermissionError("Refused: dangerous shell command.")
        if _POWER_CMD.search(text):
            raise PermissionError("Refused: power command.")

    async def _kill(self, proc: asyncio.subprocess.Process) -> None:
        with suppress(ProcessLookupError, OSError):
            proc.kill()
        with suppress(Exception):
            async with asyncio.timeout(3):
                await proc.wait()

    async def _run(self, command: str, work: Path, timeout: float) -> dict[str, Any]:
        proc = await asyncio.create_subprocess_shell(
            command,
            cwd=str(work),
            stdin=asyncio.subprocess.DEVNULL,
            stdout=asyncio.subprocess.PIPE,
            stderr=asyncio.subprocess.PIPE,
            env=self._env(),
            creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
        )
        out, err = b"", b""
        timed_out = False
        try:
            async with asyncio.timeout(timeout):
                out, err = await proc.communicate()
        except asyncio.CancelledError:
            await self._kill(proc)
            raise
        except (TimeoutError, asyncio.TimeoutError):
            timed_out = True
            await self._kill(proc)
            with suppress(Exception):
                async with asyncio.timeout(2):
                    out, err = await proc.communicate()
        text_out = (out or b"").decode("utf-8", errors="replace")
        text_err = (err or b"").decode("utf-8", errors="replace")
        truncated = len(text_out) > self.max_output or len(text_err) > self.max_output
        return {
            "exit_code": proc.returncode,
            "stdout": text_out[: self.max_output],
            "stderr": text_err[: self.max_output],
            "truncated": truncated,
            "timed_out": timed_out,
            "cwd": str(work),
        }

    async def run(self, command: str, *, cwd: str = "", timeout_s: float | None = None) -> dict[str, Any]:
        self.check(command)
        work = self._cwd(cwd)
        timeout = self.timeout_s if timeout_s is None else max(0.1, min(float(timeout_s), 600.0))
        return await self._run(command, work, timeout)

    def start(self, command: str, *, cwd: str = "") -> dict[str, Any]:
        self.check(command)
        work = self._cwd(cwd)
        self._prune()
        if len(self._jobs) >= self.max_jobs:
            raise ToolUnavailable(f"Too many shell jobs ({self.max_jobs}); stop one first.")
        self._counter += 1
        job_id = f"job-{self._counter}"
        self._out[job_id] = {"job": job_id, "status": "running", "command": command[:200], "started": round(time.time(), 2)}

        async def runner() -> dict[str, Any]:
            try:
                res = await self._run(command, work, self.bg_timeout_s)
                entry = {"job": job_id, "status": "done", **res}
            except Exception as exc:
                entry = {
                    "job": job_id,
                    "status": "error",
                    "error": str(exc)[:300],
                    "exit_code": None,
                    "stdout": "",
                    "stderr": "",
                }
            self._out[job_id] = entry
            return entry

        self._jobs[job_id] = asyncio.create_task(runner())
        return {"job": job_id, "status": "running"}

    def _prune(self) -> None:
        if len(self._jobs) < self.max_jobs:
            return
        for job_id, task in list(self._jobs.items()):
            if task.done():
                self._jobs.pop(job_id, None)
                self._out.pop(job_id, None)
                if len(self._jobs) < self.max_jobs:
                    return

    def output(self, job: str) -> dict[str, Any]:
        job_id = str(job or "").strip()
        entry = self._out.get(job_id)
        if entry is None:
            raise ToolUnavailable(f"No shell job {job_id!r}.")
        return dict(entry)

    def list(self) -> list[dict[str, Any]]:
        return [dict(v) for v in self._out.values()]

    async def stop(self, job: str) -> dict[str, Any]:
        job_id = str(job or "").strip()
        task = self._jobs.get(job_id)
        if task is None:
            raise ToolUnavailable(f"No shell job {job_id!r}.")
        if not task.done():
            task.cancel()
            with suppress(BaseException):
                await task
        entry = dict(self._out.get(job_id) or {"job": job_id, "status": "stopped"})
        entry["status"] = "stopped"
        self._out[job_id] = entry
        return entry

    async def aclose(self) -> None:
        for task in list(self._jobs.values()):
            if not task.done():
                task.cancel()
        for task in list(self._jobs.values()):
            with suppress(BaseException):
                await task
        self._jobs.clear()


def format_shell(out: dict[str, Any]) -> str:
    if out.get("status") == "running":
        return f"job {out.get('job')} is still running"
    lines = []
    if "job" in out:
        lines.append(f"job: {out['job']}")
    if out.get("error"):
        lines.append(f"error: {out['error']}")
    else:
        lines.append(f"exit code: {out.get('exit_code')}")
        if out.get("timed_out"):
            lines.append("timed out: yes")
    stdout = str(out.get("stdout") or "").rstrip()
    stderr = str(out.get("stderr") or "").rstrip()
    if stdout:
        lines.append("stdout:\n" + stdout)
    if stderr:
        lines.append("stderr:\n" + stderr)
    if out.get("truncated"):
        lines.append("(output was truncated)")
    return "\n".join(lines)


def _specs(shell: ShellTool) -> list[ToolSpec]:
    async def run(args: dict[str, Any], ctx: ToolContext) -> str:
        if args.get("background"):
            return format_shell(shell.start(str(args.get("command") or ""), cwd=str(args.get("cwd") or "")))
        return format_shell(
            await shell.run(
                str(args.get("command") or ""),
                cwd=str(args.get("cwd") or ""),
                timeout_s=args.get("timeout_s"),
            )
        )

    async def output(args: dict[str, Any], ctx: ToolContext) -> str:
        return format_shell(shell.output(str(args.get("job") or "")))

    async def stop(args: dict[str, Any], ctx: ToolContext) -> str:
        return format_shell(await shell.stop(str(args.get("job") or "")))

    async def listing(args: dict[str, Any], ctx: ToolContext) -> str:
        jobs = shell.list()
        if not jobs:
            return "No shell jobs."
        return "\n".join(f"{j.get('job')}: {j.get('status')} — {j.get('command', '')}" for j in jobs)

    return [
        ToolSpec(
            "shell",
            "Run a shell command in the workspace folder. Use background=true for long commands.",
            {
                "type": "object",
                "properties": {
                    "command": {"type": "string"},
                    "cwd": {"type": "string"},
                    "timeout_s": {"type": "number"},
                    "background": {"type": "boolean"},
                },
                "required": ["command"],
            },
            run,
            mutating=True,
            source="plugin:shell",
            untrusted=True,
        ),
        ToolSpec(
            "shell_output",
            "Read the status and output of a background shell job.",
            {"type": "object", "properties": {"job": {"type": "string"}}, "required": ["job"]},
            output,
            untrusted=True,
        ),
        ToolSpec(
            "shell_stop",
            "Stop a background shell job.",
            {"type": "object", "properties": {"job": {"type": "string"}}, "required": ["job"]},
            stop,
            mutating=True,
        ),
        ToolSpec(
            "shell_list",
            "List background shell jobs.",
            {"type": "object", "properties": {}},
            listing,
        ),
    ]


def shell_specs(shell: ShellTool) -> list[ToolSpec]:
    return _specs(shell)
