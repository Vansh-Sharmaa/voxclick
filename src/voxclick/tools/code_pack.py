"""Code capability pack: search, patch, git, execution and test tools.

Every path is confined to the workspace root. Tools never invoke a shell for
filesystem or git operations (argument vectors only, filtered environment) and
``apply_patch`` validates all hunks before writing anything so a bad diff cannot
leave a half-applied tree.
"""

from __future__ import annotations

import asyncio
import fnmatch
import os
import re
import shlex
import shutil
import sys
import tempfile
import uuid
from pathlib import Path
from typing import Any

from . import ToolUnavailable
from .registry import ToolContext, ToolSpec
from .shell import ShellTool

IGNORED_DIRS = frozenset({
    ".git",
    "node_modules",
    ".venv",
    "venv",
    "__pycache__",
    ".pytest_cache",
    ".mypy_cache",
    ".ruff_cache",
    ".next",
    "dist",
    "build",
    ".idea",
    ".vscode",
})
_SECRET_ENV = re.compile(
    r"(KEY|TOKEN|SECRET|PASSWORD|PASSWD|CREDENTIAL|COOKIE|AUTH|SESSION|PRIVATE|OPENAI|ANTHROPIC|GEMINI|TAVILY|SMTP|IMAP)",
    re.I,
)
_MAX_READ_BYTES = 2_000_000
_MAX_OUTPUT = 16_000


def _rel(root: Path, path: Path) -> str:
    try:
        return path.resolve().relative_to(root).as_posix()
    except ValueError:
        return str(path)


def _clip(text: str, limit: int = _MAX_OUTPUT) -> str:
    if len(text) <= limit:
        return text
    return text[: limit - 1] + "…"


def _decode(data: bytes) -> str:
    return data.decode("utf-8", errors="replace")


class _Scope:
    def __init__(self, root: Any) -> None:
        self.root = Path(root or os.getcwd()).expanduser().resolve()
        self.root.mkdir(parents=True, exist_ok=True)

    def path(self, raw: Any, *, default: str = ".", must_exist: bool = False) -> Path:
        value = str(raw or default).strip() or default
        candidate = Path(value).expanduser()
        target = (candidate if candidate.is_absolute() else self.root / candidate).resolve()
        if not target.is_relative_to(self.root):
            raise PermissionError("Refused: path is outside the workspace.")
        if must_exist and not target.exists():
            raise ToolUnavailable(f"No such path: {value}")
        return target

    def relative(self, path: Path) -> str:
        return _rel(self.root, path)


def _parse_unified_patch(patch: str) -> list[dict[str, Any]]:
    text = str(patch or "").replace("\r\n", "\n").replace("\r", "\n")
    if not text.strip():
        raise ToolUnavailable("apply_patch: patch is empty.")
    lines = text.split("\n")
    files: list[dict[str, Any]] = []
    i = 0
    while i < len(lines):
        line = lines[i]
        if line.startswith("diff --git "):
            i += 1
            continue
        if not line.startswith("--- "):
            i += 1
            continue
        old = line[4:].split("\t")[0].strip()
        if i + 1 >= len(lines) or not lines[i + 1].startswith("+++ "):
            raise ToolUnavailable("apply_patch: malformed diff (missing +++ header).")
        new = lines[i + 1][4:].split("\t")[0].strip()
        i += 2
        hunks: list[dict[str, Any]] = []
        while i < len(lines):
            current = lines[i]
            if current.startswith("--- ") or current.startswith("diff --git "):
                break
            if not current.startswith("@@ "):
                if current.startswith("\\ No newline"):
                    i += 1
                    continue
                if current.strip() == "":
                    i += 1
                    continue
                raise ToolUnavailable(f"apply_patch: unexpected line outside hunk: {current[:80]!r}")
            match = re.match(r"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@", current)
            if not match:
                raise ToolUnavailable(f"apply_patch: malformed hunk header: {current[:80]!r}")
            hunk = {
                "old_start": int(match.group(1)),
                "old_count": int(match.group(2) or 1),
                "new_start": int(match.group(3)),
                "new_count": int(match.group(4) or 1),
                "lines": [],
            }
            i += 1
            while i < len(lines):
                body = lines[i]
                if body.startswith("@@ ") or body.startswith("--- ") or body.startswith("diff --git "):
                    break
                if body.startswith("\\ No newline"):
                    i += 1
                    continue
                if body == "":
                    break
                prefix, rest = body[0], body[1:]
                if prefix not in (" ", "+", "-"):
                    raise ToolUnavailable(f"apply_patch: invalid hunk line: {body[:80]!r}")
                hunk["lines"].append((prefix, rest))
                i += 1
            hunks.append(hunk)
        if not hunks:
            raise ToolUnavailable("apply_patch: diff has no hunks.")
        files.append({"old": old, "new": new, "hunks": hunks})
    if not files:
        raise ToolUnavailable("apply_patch: no file sections found in patch.")
    return files


def _strip_diff_prefix(path: str) -> str:
    if path in ("/dev/null", ""):
        return path
    for prefix in ("a/", "b/"):
        if path.startswith(prefix):
            return path[len(prefix):]
    return path


def _apply_hunks(original: str, hunks: list[dict[str, Any]]) -> str:
    lines = original.splitlines()
    result: list[str] = []
    cursor = 0
    for hunk in hunks:
        target_index = max(0, int(hunk["old_start"]) - 1)
        if target_index < cursor:
            target_index = cursor
        if target_index > len(lines):
            raise ToolUnavailable("apply_patch: hunk starts past the end of the file.")
        result.extend(lines[cursor:target_index])
        idx = target_index
        for op, text in hunk["lines"]:
            if op == " ":
                if idx >= len(lines) or lines[idx] != text:
                    raise ToolUnavailable(
                        f"apply_patch: context mismatch at line {idx + 1}: expected {text!r}."
                    )
                result.append(lines[idx])
                idx += 1
            elif op == "-":
                if idx >= len(lines) or lines[idx] != text:
                    raise ToolUnavailable(
                        f"apply_patch: delete mismatch at line {idx + 1}: expected {text!r}."
                    )
                idx += 1
            elif op == "+":
                result.append(text)
        cursor = idx
    result.extend(lines[cursor:])
    joined = "\n".join(result)
    if joined:
        joined += "\n"
    return joined


class CodePack:
    def __init__(self, root: Any, *, shell: ShellTool | None = None) -> None:
        self.scope = _Scope(root)
        self.root = self.scope.root
        self.shell = shell if shell is not None else ShellTool(self.root)
        self._sessions: dict[str, dict[str, str]] = {}

    # --------------------------------------------------------------- search
    def _inside(self, path: Path) -> bool:
        try:
            return path.resolve().is_relative_to(self.root)
        except OSError:
            return False

    def _ignored(self, path: Path) -> bool:
        try:
            rel = path.relative_to(self.root)
        except ValueError:
            return True
        return any(part in IGNORED_DIRS for part in rel.parts)

    def glob(self, pattern: Any = "*", *, path: Any = ".", max_results: Any = 200) -> dict[str, Any]:
        base = self.scope.path(path)
        if not base.is_dir():
            raise ToolUnavailable(f"Not a directory: {path}")
        pat = str(pattern or "*").strip() or "*"
        pat_path = Path(pat)
        if pat_path.is_absolute() or ".." in pat_path.parts:
            raise PermissionError("Refused: glob pattern escapes the workspace.")
        limit = max(1, min(int(max_results or 200), 1000))
        matches: list[dict[str, Any]] = []
        truncated = False
        explicit = set(pat_path.parts)
        try:
            candidates = sorted(base.glob(pat), key=lambda p: p.as_posix())
        except (ValueError, NotImplementedError, OSError) as exc:
            raise ToolUnavailable(f"Invalid glob pattern: {exc}") from exc
        for item in candidates:
            if not self._inside(item):
                continue
            if any(part in IGNORED_DIRS and part not in explicit for part in item.relative_to(self.root).parts):
                continue
            if len(matches) >= limit:
                truncated = True
                break
            matches.append({
                "path": self.scope.relative(item),
                "type": "dir" if item.is_dir() else "file",
                "bytes": item.stat().st_size if item.is_file() else 0,
            })
        return {"base": self.scope.relative(base), "pattern": pat, "matches": matches, "truncated": truncated}

    def grep(
        self,
        pattern: Any,
        *,
        path: Any = ".",
        include: Any = None,
        exclude: Any = None,
        context: Any = 0,
        max_results: Any = 100,
        regex: Any = True,
        case_sensitive: Any = True,
    ) -> dict[str, Any]:
        needle = str(pattern or "")
        if not needle:
            raise ToolUnavailable("grep: pattern is required.")
        base = self.scope.path(path)
        flags = 0 if case_sensitive else re.IGNORECASE
        if regex:
            try:
                rx = re.compile(needle, flags)
            except re.error as exc:
                raise ToolUnavailable(f"grep: invalid regular expression: {exc}") from exc
        else:
            rx = re.compile(re.escape(needle), flags)
        includes = [p.strip() for p in str(include or "").split(",") if p.strip()]
        excludes = [p.strip() for p in str(exclude or "").split(",") if p.strip()]
        ctx = max(0, min(int(context or 0), 10))
        limit = max(1, min(int(max_results or 100), 500))

        def matches_filters(name: str, rel: str) -> bool:
            if includes and not any(fnmatch.fnmatch(name, p) or fnmatch.fnmatch(rel, p) for p in includes):
                return False
            if excludes and any(fnmatch.fnmatch(name, p) or fnmatch.fnmatch(rel, p) for p in excludes):
                return False
            return True

        if base.is_file():
            files = [base]
        else:
            files = []
            for dirpath, dirnames, filenames in os.walk(base):
                dirnames[:] = sorted(d for d in dirnames if d not in IGNORED_DIRS)
                for filename in sorted(filenames):
                    files.append(Path(dirpath) / filename)
        matches: list[dict[str, Any]] = []
        scanned = 0
        truncated = False
        for file in files:
            if len(matches) >= limit:
                truncated = True
                break
            if not self._inside(file):
                continue
            rel = self.scope.relative(file)
            if not matches_filters(file.name, rel):
                continue
            try:
                if file.stat().st_size > _MAX_READ_BYTES:
                    continue
                raw = file.read_bytes()
            except OSError:
                continue
            if b"\x00" in raw[:4096]:
                continue
            scanned += 1
            lines = _decode(raw).splitlines()
            for index, line in enumerate(lines):
                if not rx.search(line):
                    continue
                entry: dict[str, Any] = {
                    "path": rel,
                    "line": index + 1,
                    "text": _clip(line, 320),
                }
                if ctx:
                    lo = max(0, index - ctx)
                    hi = min(len(lines), index + ctx + 1)
                    entry["context"] = [{"line": n + 1, "text": _clip(lines[n], 240)} for n in range(lo, hi)]
                matches.append(entry)
                if len(matches) >= limit:
                    truncated = True
                    break
        return {"matches": matches, "files_scanned": scanned, "truncated": truncated}

    def tree(self, path: Any = ".", *, max_depth: Any = 3, max_entries: Any = 200) -> dict[str, Any]:
        base = self.scope.path(path)
        if not base.is_dir():
            raise ToolUnavailable(f"Not a directory: {path}")
        depth_limit = max(1, min(int(max_depth or 3), 8))
        entry_limit = max(1, min(int(max_entries or 200), 2000))
        lines = [self.scope.relative(base) or "."]
        count = 0
        truncated = False

        def walk(directory: Path, prefix: str, depth: int) -> None:
            nonlocal count, truncated
            if depth > depth_limit or truncated:
                return
            try:
                children = sorted(
                    (c for c in directory.iterdir() if c.name not in IGNORED_DIRS),
                    key=lambda c: (c.is_file(), c.name.lower()),
                )
            except OSError:
                return
            for idx, child in enumerate(children):
                if not self._inside(child):
                    continue
                if count >= entry_limit:
                    truncated = True
                    return
                last = idx == len(children) - 1
                connector = "└── " if last else "├── "
                suffix = "/" if child.is_dir() else ""
                lines.append(prefix + connector + child.name + suffix)
                count += 1
                if child.is_dir():
                    walk(child, prefix + ("    " if last else "│   "), depth + 1)
                    if truncated:
                        return

        walk(base, "", 1)
        text = "\n".join(lines)
        if truncated:
            text += "\n… (truncated)"
        return {"root": self.scope.relative(base) or ".", "entries": count, "text": text, "truncated": truncated}

    def read_lines(self, path: Any, *, start: Any = 1, limit: Any = 120) -> dict[str, Any]:
        target = self.scope.path(path, must_exist=True)
        if target.is_dir():
            raise ToolUnavailable(f"Not a file: {path}")
        raw = target.read_bytes()
        if b"\x00" in raw[:4096]:
            raise ToolUnavailable(f"{path} looks like a binary file.")
        lines = _decode(raw[:_MAX_READ_BYTES]).splitlines()
        first = max(1, int(start or 1))
        count = max(1, min(int(limit or 120), 500))
        chunk = lines[first - 1:first - 1 + count]
        numbered = [f"{first + i:>5}| {line}" for i, line in enumerate(chunk)]
        end = first - 1 + len(chunk)
        return {
            "path": self.scope.relative(target),
            "start": first,
            "end": end,
            "total_lines": len(lines),
            "text": "\n".join(numbered),
            "truncated": end < len(lines),
        }

    # ---------------------------------------------------------------- patch
    def apply_patch(self, patch: Any) -> dict[str, Any]:
        sections = _parse_unified_patch(str(patch or ""))
        planned: list[tuple[Path, str, str | None, bool]] = []
        seen: set[Path] = set()
        summary: list[dict[str, Any]] = []
        for section in sections:
            old_name = _strip_diff_prefix(section["old"])
            new_name = _strip_diff_prefix(section["new"])
            target_name = new_name if new_name != "/dev/null" else old_name
            if not target_name or target_name == "/dev/null":
                raise ToolUnavailable("apply_patch: invalid file path in diff.")
            target = self.scope.path(target_name)
            if target in seen:
                raise ToolUnavailable(f"apply_patch: duplicate section for {target_name}.")
            seen.add(target)
            deleting = new_name == "/dev/null"
            creating = old_name == "/dev/null"
            exists = target.exists()
            if target.exists() and target.is_dir():
                raise ToolUnavailable(f"apply_patch: {target_name} is a directory.")
            if deleting:
                if not exists:
                    raise ToolUnavailable(f"apply_patch: cannot delete missing file {target_name}.")
                original = target.read_text(encoding="utf-8", errors="replace") if target.is_file() else ""
                _apply_hunks(original, section["hunks"])
                planned.append((target, self.scope.relative(target), None, True))
                summary.append({"path": self.scope.relative(target), "action": "delete"})
                continue
            if creating and exists:
                raise ToolUnavailable(f"apply_patch: file already exists: {target_name}.")
            if not creating and not exists:
                raise ToolUnavailable(f"apply_patch: file does not exist: {target_name}.")
            original = target.read_text(encoding="utf-8", errors="replace") if exists else ""
            updated = _apply_hunks(original, section["hunks"])
            action = "create" if creating or not exists else "update"
            planned.append((target, updated, action, False))
            summary.append({"path": self.scope.relative(target), "action": action})
        for target, content, _action, deleting in planned:
            if deleting:
                try:
                    target.unlink()
                except OSError as exc:
                    raise ToolUnavailable(f"apply_patch: could not delete {self.scope.relative(target)}: {exc}") from exc
            else:
                assert content is not None
                target.parent.mkdir(parents=True, exist_ok=True)
                fd, temp_name = tempfile.mkstemp(prefix=".voxpatch-", dir=str(target.parent))
                try:
                    with os.fdopen(fd, "w", encoding="utf-8", newline="") as handle:
                        handle.write(content)
                    os.replace(temp_name, target)
                except OSError as exc:
                    try:
                        os.unlink(temp_name)
                    except OSError:
                        pass
                    raise ToolUnavailable(f"apply_patch: could not write {self.scope.relative(target)}: {exc}") from exc
        return {"files": summary, "changed": len(summary)}

    # ------------------------------------------------------------------ git
    async def _run_process(
        self,
        argv: list[str],
        *,
        cwd: Path,
        timeout: float = 30.0,
        max_output: int = _MAX_OUTPUT,
    ) -> dict[str, Any]:
        env = {k: v for k, v in os.environ.items() if not _SECRET_ENV.search(k)}
        env.setdefault("GIT_TERMINAL_PROMPT", "0")
        kwargs: dict[str, Any] = {}
        if os.name == "nt":
            kwargs["creationflags"] = getattr(asyncio.subprocess, "CREATE_NO_WINDOW", 0)
        proc = await asyncio.create_subprocess_exec(
            *argv,
            cwd=str(cwd),
            stdin=asyncio.subprocess.DEVNULL,
            stdout=asyncio.subprocess.PIPE,
            stderr=asyncio.subprocess.PIPE,
            env=env,
            **kwargs,
        )
        timed_out = False
        try:
            async with asyncio.timeout(max(0.5, float(timeout))):
                out, err = await proc.communicate()
        except TimeoutError:
            timed_out = True
            try:
                proc.kill()
            except ProcessLookupError:
                pass
            out, err = await proc.communicate()
        return {
            "exit_code": proc.returncode if proc.returncode is not None else -1,
            "stdout": _clip(_decode(out), max_output),
            "stderr": _clip(_decode(err), max_output),
            "timed_out": timed_out,
        }

    async def _git(self, *args: str, timeout: float = 30.0, ok_codes: tuple[int, ...] = (0,)) -> dict[str, Any]:
        git = shutil.which("git")
        if not git:
            raise ToolUnavailable("git is not installed or not on PATH.")
        res = await self._run_process([git, *args], cwd=self.root, timeout=timeout)
        if res["timed_out"]:
            raise ToolUnavailable(f"git {args[0] if args else ''} timed out.")
        if res["exit_code"] not in ok_codes:
            detail = (res["stderr"] or res["stdout"]).strip() or f"exit code {res['exit_code']}"
            raise ToolUnavailable(f"git {' '.join(args[:2])} failed: {_clip(detail, 400)}")
        return res

    async def git_status(self) -> dict[str, Any]:
        res = await self._git("status", "--short", "--branch")
        out = res["stdout"].rstrip()
        return {"output": out or "(clean)", "exit_code": res["exit_code"]}

    async def git_diff(
        self, *, ref: Any = "", path: Any = "", staged: Any = False
    ) -> dict[str, Any]:
        args = ["diff", "--no-color"]
        if staged:
            args.append("--staged")
        ref_text = str(ref or "").strip()
        if ref_text:
            if ref_text.startswith("-") or any(ch in ref_text for ch in ("\x00", "\n", "\r")):
                raise ToolUnavailable("git_diff: `ref` must be a commit, branch or range, not an option.")
            args.append(ref_text)
        if str(path or "").strip():
            args.extend(["--", self.scope.relative(self.scope.path(path))])
        res = await self._git(*args)
        return {"output": res["stdout"] or "(no changes)", "truncated": len(res["stdout"]) >= _MAX_OUTPUT}

    async def git_log(self, *, count: Any = 10, path: Any = "") -> dict[str, Any]:
        limit = max(1, min(int(count or 10), 50))
        args = ["log", "--oneline", "-n", str(limit)]
        if str(path or "").strip():
            args.extend(["--", self.scope.relative(self.scope.path(path))])
        res = await self._git(*args, ok_codes=(0, 128))
        if res["exit_code"] == 128:
            return {"output": "(no commits yet)", "exit_code": 0}
        return {"output": res["stdout"].rstrip() or "(no commits yet)"}

    async def git_branch(self) -> dict[str, Any]:
        res = await self._git("branch", "--all", "--verbose")
        return {"output": res["stdout"].rstrip() or "(no branches)"}

    async def git_commit(self, message: Any, *, paths: Any = None) -> dict[str, Any]:
        msg = str(message or "").strip()
        if not msg:
            raise ToolUnavailable("git_commit: message is required.")
        path_list: list[str] = []
        if isinstance(paths, str):
            path_list = [p.strip() for p in paths.split(",") if p.strip()]
        elif isinstance(paths, list):
            path_list = [str(p).strip() for p in paths if str(p).strip()]
        if path_list:
            rel_paths = [self.scope.relative(self.scope.path(p)) for p in path_list]
            await self._git("add", "--", *rel_paths)
        else:
            await self._git("add", "-A")
        res = await self._git("commit", "-m", msg, ok_codes=(0, 1))
        if res["exit_code"] == 1 and "nothing to commit" in (res["stdout"] + res["stderr"]).lower():
            return {"output": "Nothing to commit.", "committed": False}
        if res["exit_code"] != 0:
            detail = (res["stderr"] or res["stdout"]).strip()
            raise ToolUnavailable(f"git commit failed: {_clip(detail, 400)}")
        return {"output": res["stdout"].rstrip(), "committed": True}

    async def git_checkout(self, target: Any) -> dict[str, Any]:
        name = str(target or "").strip()
        if not name or name.startswith("-") or name in (".", ".."):
            raise ToolUnavailable("git_checkout: provide a branch or commit name.")
        res = await self._git("checkout", name)
        return {"output": (res["stderr"] or res["stdout"]).rstrip() or f"Checked out {name}"}

    async def git_stash(self, action: Any = "list", *, message: Any = "") -> dict[str, Any]:
        act = str(action or "list").strip().lower()
        if act == "list":
            res = await self._git("stash", "list")
            return {"output": res["stdout"].rstrip() or "(no stashes)"}
        if act in ("push", "save"):
            args = ["stash", "push"]
            msg = str(message or "").strip()
            if msg:
                args.extend(["-m", msg])
            res = await self._git(*args)
            return {"output": res["stdout"].rstrip() or "(no changes to stash)"}
        if act in ("pop", "apply"):
            res = await self._git("stash", act)
            return {"output": (res["stdout"] or res["stderr"]).rstrip() or f"stash {act} done"}
        raise ToolUnavailable("git_stash: action must be list, push, pop or apply.")

    # ------------------------------------------------------------- execution
    async def _exec_script(
        self,
        code: Any,
        *,
        path: Any = "",
        args: Any = None,
        cwd: Any = "",
        timeout: Any = 60,
        interpreter: str,
        suffix: str,
        no_bytecode: bool = False,
    ) -> dict[str, Any]:
        workdir = self.scope.path(cwd or ".")
        if not workdir.is_dir():
            raise ToolUnavailable(f"Working directory does not exist: {cwd}")
        argv_extra: list[str] = []
        if isinstance(args, list):
            argv_extra = [str(a) for a in args]
        elif isinstance(args, str) and args.strip():
            argv_extra = shlex.split(args, posix=False)
        script_path: Path | None = None
        cleanup = False
        if str(path or "").strip():
            target = self.scope.path(path, must_exist=True)
            if target.is_dir():
                raise ToolUnavailable(f"Not a script file: {path}")
            script_path = target
        elif str(code or "").strip():
            tmp_dir = self.root / "tmp"
            if not tmp_dir.is_dir():
                tmp_dir = self.root / ".voxclick-tmp"
            tmp_dir.mkdir(parents=True, exist_ok=True)
            interp_stem = re.sub(r"[^A-Za-z0-9_.-]+", "_", Path(interpreter).stem) or "script"
            script_path = tmp_dir / f"{interp_stem}_{uuid.uuid4().hex[:10]}{suffix}"
            script_path.write_text(str(code), encoding="utf-8")
            cleanup = True
        else:
            raise ToolUnavailable("Provide `code` or `path`.")
        try:
            res = await self._run_process(
                [interpreter, *(["-B"] if no_bytecode else []), str(script_path), *argv_extra],
                cwd=workdir,
                timeout=max(0.5, min(float(timeout or 60), 300.0)),
            )
        finally:
            if cleanup and script_path is not None:
                try:
                    script_path.unlink()
                except OSError:
                    pass
        return res

    async def python_exec(
        self,
        *,
        code: Any = "",
        path: Any = "",
        args: Any = None,
        cwd: Any = "",
        timeout: Any = 60,
    ) -> dict[str, Any]:
        return await self._exec_script(
            code, path=path, args=args, cwd=cwd, timeout=timeout,
            interpreter=sys.executable, suffix=".py", no_bytecode=True,
        )

    async def node_exec(
        self,
        *,
        code: Any = "",
        path: Any = "",
        args: Any = None,
        cwd: Any = "",
        timeout: Any = 60,
    ) -> dict[str, Any]:
        node = shutil.which("node")
        if not node:
            raise ToolUnavailable("Node.js is not installed or not on PATH.")
        return await self._exec_script(
            code, path=path, args=args, cwd=cwd, timeout=timeout,
            interpreter=node, suffix=".mjs",
        )

    @staticmethod
    def _detect_test_command(cwd: Path) -> str:
        package = cwd / "package.json"
        if package.is_file():
            try:
                import json

                data = json.loads(package.read_text(encoding="utf-8", errors="replace"))
                if isinstance(data.get("scripts"), dict) and data["scripts"].get("test"):
                    return "npm test"
            except (OSError, ValueError):
                pass
        if (cwd / "pyproject.toml").is_file() or (cwd / "pytest.ini").is_file() or (cwd / "setup.cfg").is_file():
            return f'"{sys.executable}" -m pytest -q'
        if (cwd / "tests").is_dir() or any(cwd.glob("test_*.py")):
            return f'"{sys.executable}" -m pytest -q'
        if (cwd / "Cargo.toml").is_file():
            return "cargo test"
        if (cwd / "go.mod").is_file():
            return "go test ./..."
        if any(cwd.glob("*.sln")) or any(cwd.glob("*.csproj")):
            return "dotnet test"
        raise ToolUnavailable("Could not detect a test runner in this directory; pass `command` explicitly.")

    async def run_tests(self, *, command: Any = "", cwd: Any = "", timeout: Any = 180) -> dict[str, Any]:
        workdir = self.scope.path(cwd or ".")
        if not workdir.is_dir():
            raise ToolUnavailable(f"Working directory does not exist: {cwd}")
        cmd = str(command or "").strip() or self._detect_test_command(workdir)
        res = await self.shell.run(cmd, cwd=self.scope.relative(workdir), timeout_s=float(timeout or 180))
        stdout = str(res.get("stdout") or "")
        stderr = str(res.get("stderr") or "")
        combined = stdout + "\n" + stderr
        failures = [
            line.strip()
            for line in combined.splitlines()
            if re.match(r"^(?:FAILED|FAIL|ERROR|not ok|✕|×)\b", line.strip()) or " FAILED " in line
        ][:25]
        return {
            "command": cmd,
            "exit_code": res.get("exit_code"),
            "timed_out": bool(res.get("timed_out")),
            "stdout": _clip(stdout, 8000),
            "stderr": _clip(stderr, 4000),
            "failures": failures,
        }

    # ----------------------------------------------------------- shell session
    async def shell_session(
        self,
        *,
        action: Any = "run",
        session_id: Any = "default",
        command: Any = "",
        cwd: Any = "",
    ) -> dict[str, Any]:
        sid = str(session_id or "default").strip() or "default"
        act = str(action or "run").strip().lower()
        if act == "list":
            return {"sessions": [{"id": k, "cwd": v.get("cwd") or "."} for k, v in sorted(self._sessions.items())]}
        if act == "close":
            self._sessions.pop(sid, None)
            return {"session": sid, "closed": True}
        if act == "reset":
            self._sessions.pop(sid, None)
            return {"session": sid, "cwd": "."}
        state = self._sessions.setdefault(sid, {"cwd": ""})
        if str(cwd or "").strip():
            target = self.scope.path(cwd)
            if not target.is_dir():
                raise ToolUnavailable(f"Working directory does not exist: {cwd}")
            state["cwd"] = self.scope.relative(target)
        cmd = str(command or "").strip()
        if not cmd:
            raise ToolUnavailable("shell_session: command is required for action=run.")
        cd_match = re.match(r'^(?:cd|chdir|Set-Location)\s+(?:"([^"]+)"|\'([^\']+)\'|(\S+))\s*$', cmd, re.I)
        if cd_match:
            raw = next(g for g in cd_match.groups() if g)
            current = self.root / state["cwd"] if state["cwd"] else self.root
            target = (current / raw).resolve()
            if not target.is_relative_to(self.root):
                raise PermissionError("Refused: path is outside the workspace.")
            if not target.is_dir():
                raise ToolUnavailable(f"Not a directory: {raw}")
            state["cwd"] = self.scope.relative(target)
            return {"session": sid, "cwd": state["cwd"] or ".", "output": state["cwd"] or "."}
        res = await self.shell.run(cmd, cwd=state["cwd"])
        return {"session": sid, "cwd": state["cwd"] or ".", **res}


def _format_process(data: Any, heading: str = "") -> str:
    if not isinstance(data, dict):
        return str(data)
    parts: list[str] = []
    if heading:
        parts.append(heading)
    if "command" in data:
        parts.append(f"$ {data['command']}")
    if "session" in data:
        parts.append(f"session: {data['session']} (cwd: {data.get('cwd') or '.'})")
    stdout = str(data.get("stdout") or "").rstrip()
    stderr = str(data.get("stderr") or "").rstrip()
    if stdout:
        parts.append(stdout)
    if stderr:
        parts.append(f"[stderr]\n{stderr}")
    exit_code = data.get("exit_code", 0)
    if data.get("timed_out"):
        parts.append("[timed out]")
    elif exit_code not in (0, None):
        parts.append(f"[exit code {exit_code}]")
    failures = data.get("failures") or []
    if failures:
        parts.append("[failures]\n" + "\n".join(str(f) for f in failures))
    return "\n".join(parts) or "(no output)"


def code_specs(pack: CodePack) -> list[ToolSpec]:
    def handler(fn: Any) -> Any:
        async def wrapper(args: dict[str, Any], _ctx: ToolContext) -> Any:
            return await fn(args)
        return wrapper

    specs = [
        ToolSpec(
            name="glob",
            description="Find files by glob pattern inside the workspace (e.g. `src/**/*.ts`, `**/*.py`).",
            parameters={
                "type": "object",
                "properties": {
                    "pattern": {"type": "string", "description": "Glob pattern relative to `path`."},
                    "path": {"type": "string", "description": "Directory to search (default workspace root)."},
                    "max_results": {"type": "integer", "description": "Maximum matches to return."},
                },
                "required": ["pattern"],
            },
            handler=lambda a, _c: pack.glob(a.get("pattern"), path=a.get("path", "."), max_results=a.get("max_results", 200)),
            source="plugin:code",
            untrusted=True,
        ),
        ToolSpec(
            name="grep",
            description="Search file contents with regex (or literal text), with optional include/exclude globs and context lines.",
            parameters={
                "type": "object",
                "properties": {
                    "pattern": {"type": "string"},
                    "path": {"type": "string", "description": "File or directory to search."},
                    "include": {"type": "string", "description": "Comma-separated globs to include (e.g. `*.py,*.md`)."},
                    "exclude": {"type": "string", "description": "Comma-separated globs to exclude."},
                    "context": {"type": "integer", "description": "Lines of context around each match."},
                    "max_results": {"type": "integer"},
                    "regex": {"type": "boolean", "description": "Treat pattern as regex (default true)."},
                    "case_sensitive": {"type": "boolean"},
                },
                "required": ["pattern"],
            },
            handler=lambda a, _c: pack.grep(
                a.get("pattern"),
                path=a.get("path", "."),
                include=a.get("include"),
                exclude=a.get("exclude"),
                context=a.get("context", 0),
                max_results=a.get("max_results", 100),
                regex=a.get("regex", True),
                case_sensitive=a.get("case_sensitive", True),
            ),
            source="plugin:code",
            untrusted=True,
        ),
        ToolSpec(
            name="tree",
            description="Show a directory tree of the workspace with depth and entry limits.",
            parameters={
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "max_depth": {"type": "integer"},
                    "max_entries": {"type": "integer"},
                },
            },
            handler=lambda a, _c: pack.tree(a.get("path", "."), max_depth=a.get("max_depth", 3), max_entries=a.get("max_entries", 200)),
            source="plugin:code",
            untrusted=True,
        ),
        ToolSpec(
            name="read_lines",
            description="Read a slice of a text file with line numbers (1-based `start` and `limit`).",
            parameters={
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "start": {"type": "integer"},
                    "limit": {"type": "integer"},
                },
                "required": ["path"],
            },
            handler=lambda a, _c: pack.read_lines(a.get("path"), start=a.get("start", 1), limit=a.get("limit", 120)),
            source="plugin:code",
            untrusted=True,
        ),
        ToolSpec(
            name="apply_patch",
            description=(
                "Apply a unified diff patch (with `---`/`+++` and `@@` hunks) to one or more workspace files. "
                "All hunks are validated before any file is written; supports create, update and delete."
            ),
            parameters={
                "type": "object",
                "properties": {
                    "patch": {"type": "string", "description": "Unified diff text."},
                },
                "required": ["patch"],
            },
            handler=lambda a, _c: pack.apply_patch(a.get("patch", "")),
            mutating=True,
            source="plugin:code",
            risk="high",
            parallel_safe=False,
        ),
        ToolSpec(
            name="git_status",
            description="Show git working tree status (`git status --short --branch`).",
            parameters={"type": "object", "properties": {}},
            handler=lambda _a, _c: pack.git_status(),
            source="plugin:code",
            untrusted=True,
            parallel_safe=False,
        ),
        ToolSpec(
            name="git_diff",
            description="Show git diff for the working tree, optionally staged or against a ref/path.",
            parameters={
                "type": "object",
                "properties": {
                    "ref": {"type": "string"},
                    "path": {"type": "string"},
                    "staged": {"type": "boolean"},
                },
            },
            handler=lambda a, _c: pack.git_diff(ref=a.get("ref", ""), path=a.get("path", ""), staged=bool(a.get("staged"))),
            source="plugin:code",
            untrusted=True,
            parallel_safe=False,
        ),
        ToolSpec(
            name="git_log",
            description="Show recent git commits in one-line format.",
            parameters={
                "type": "object",
                "properties": {
                    "count": {"type": "integer"},
                    "path": {"type": "string"},
                },
            },
            handler=lambda a, _c: pack.git_log(count=a.get("count", 10), path=a.get("path", "")),
            source="plugin:code",
            untrusted=True,
            parallel_safe=False,
        ),
        ToolSpec(
            name="git_branch",
            description="List local and remote git branches with last commit info.",
            parameters={"type": "object", "properties": {}},
            handler=lambda _a, _c: pack.git_branch(),
            source="plugin:code",
            untrusted=True,
            parallel_safe=False,
        ),
        ToolSpec(
            name="git_commit",
            description="Stage changes (all files, or only the listed `paths`) and create a git commit.",
            parameters={
                "type": "object",
                "properties": {
                    "message": {"type": "string"},
                    "paths": {"type": "array", "items": {"type": "string"}},
                },
                "required": ["message"],
            },
            handler=lambda a, _c: pack.git_commit(a.get("message", ""), paths=a.get("paths")),
            mutating=True,
            source="plugin:code",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="git_checkout",
            description="Switch to an existing git branch or commit (`git checkout <name>`).",
            parameters={
                "type": "object",
                "properties": {"target": {"type": "string"}},
                "required": ["target"],
            },
            handler=lambda a, _c: pack.git_checkout(a.get("target", "")),
            mutating=True,
            source="plugin:code",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="git_stash",
            description="List, push, pop or apply git stashes.",
            parameters={
                "type": "object",
                "properties": {
                    "action": {"type": "string", "enum": ["list", "push", "pop", "apply"]},
                    "message": {"type": "string"},
                },
            },
            handler=lambda a, _c: pack.git_stash(a.get("action", "list"), message=a.get("message", "")),
            mutating=True,
            source="plugin:code",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="python_exec",
            description="Run Python code (`code` or a workspace script `path`) with optional arguments, cwd and timeout.",
            parameters={
                "type": "object",
                "properties": {
                    "code": {"type": "string"},
                    "path": {"type": "string"},
                    "args": {"type": "array", "items": {"type": "string"}},
                    "cwd": {"type": "string"},
                    "timeout": {"type": "number"},
                },
            },
            handler=handler(lambda a: pack.python_exec(
                code=a.get("code", ""), path=a.get("path", ""), args=a.get("args"),
                cwd=a.get("cwd", ""), timeout=a.get("timeout", 60),
            )),
            mutating=True,
            source="plugin:code",
            untrusted=True,
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="node_exec",
            description="Run Node.js code (`code` or a workspace script `path`) with optional arguments, cwd and timeout.",
            parameters={
                "type": "object",
                "properties": {
                    "code": {"type": "string"},
                    "path": {"type": "string"},
                    "args": {"type": "array", "items": {"type": "string"}},
                    "cwd": {"type": "string"},
                    "timeout": {"type": "number"},
                },
            },
            handler=handler(lambda a: pack.node_exec(
                code=a.get("code", ""), path=a.get("path", ""), args=a.get("args"),
                cwd=a.get("cwd", ""), timeout=a.get("timeout", 60),
            )),
            mutating=True,
            source="plugin:code",
            untrusted=True,
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="run_tests",
            description="Detect and run the project's test suite (pytest/npm/cargo/go/dotnet) or a custom `command`, returning failures.",
            parameters={
                "type": "object",
                "properties": {
                    "command": {"type": "string"},
                    "cwd": {"type": "string"},
                    "timeout": {"type": "number"},
                },
            },
            handler=lambda a, _c: pack.run_tests(command=a.get("command", ""), cwd=a.get("cwd", ""), timeout=a.get("timeout", 180)),
            mutating=True,
            source="plugin:code",
            untrusted=True,
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="shell_session",
            description="Run shell commands in a persistent session where `cd` persists between calls.",
            parameters={
                "type": "object",
                "properties": {
                    "action": {"type": "string", "enum": ["run", "reset", "close", "list"]},
                    "session_id": {"type": "string"},
                    "command": {"type": "string"},
                    "cwd": {"type": "string"},
                },
            },
            handler=lambda a, _c: pack.shell_session(
                action=a.get("action", "run"),
                session_id=a.get("session_id", "default"),
                command=a.get("command", ""),
                cwd=a.get("cwd", ""),
            ),
            mutating=True,
            source="plugin:code",
            untrusted=True,
            risk="medium",
            parallel_safe=False,
        ),
    ]
    # Attach a readable formatter for process results so models see plain stdout/stderr.
    formatted: list[ToolSpec] = []
    for spec in specs:
        if spec.name not in ("python_exec", "node_exec"):
            formatted.append(spec)
            continue
        original = spec.handler

        async def _formatted(
            args: dict[str, Any], ctx: ToolContext, _orig: Any = original, _name: str = spec.name
        ) -> str:
            data = await _orig(args, ctx)
            return _format_process(data, heading=_name)

        formatted.append(
            ToolSpec(
                name=spec.name,
                description=spec.description,
                parameters=spec.parameters,
                handler=_formatted,
                mutating=spec.mutating,
                source=spec.source,
                untrusted=spec.untrusted,
                risk=spec.risk,
                parallel_safe=spec.parallel_safe,
                timeout_s=spec.timeout_s,
            )
        )
    return formatted
