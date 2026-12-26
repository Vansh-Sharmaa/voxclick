"""File tools limited to a workspace root: read, list, write and edit."""

from __future__ import annotations

import os
from pathlib import Path
from typing import Any

from . import ToolUnavailable
from .registry import ToolContext, ToolSpec


class FileTools:
    def __init__(
        self,
        root: str | os.PathLike | None = None,
        *,
        max_read: int = 100_000,
        max_write: int = 200_000,
        max_lines: int = 400,
    ) -> None:
        base = root if root is not None else (os.environ.get("VOXCLICK_WORKSPACE") or os.getcwd())
        self.root = Path(base).expanduser().resolve()
        self.max_read = int(max_read)
        self.max_write = int(max_write)
        self.max_lines = int(max_lines)

    def _path(self, path: Any, *, must_exist: bool = False) -> Path:
        raw = str(path or "").strip()
        if not raw:
            raise ToolUnavailable("A file path is required.")
        p = Path(raw).expanduser()
        target = (p if p.is_absolute() else self.root / p).resolve()
        if not target.is_relative_to(self.root):
            raise PermissionError("Refused: the path is outside the workspace.")
        if must_exist and not target.is_file():
            raise ToolUnavailable(f"No such file: {raw}")
        return target

    def read_file(self, path: Any, *, start: int = 1, limit: int | None = None) -> dict[str, Any]:
        target = self._path(path, must_exist=True)
        data = target.read_bytes()
        truncated = len(data) > self.max_read
        text = data[: self.max_read].decode("utf-8", errors="replace")
        lines = text.splitlines()
        first = max(1, int(start or 1))
        count = min(self.max_lines, int(limit)) if limit else self.max_lines
        if count <= 0:
            count = self.max_lines
        chunk = lines[first - 1 : first - 1 + count]
        return {
            "path": target.relative_to(self.root).as_posix(),
            "start": first,
            "end": first - 1 + len(chunk),
            "total_lines": len(lines),
            "text": "\n".join(chunk),
            "truncated": truncated or first - 1 + len(chunk) < len(lines),
        }

    def write_file(self, path: Any, content: str = "", *, append: bool = False) -> dict[str, Any]:
        target = self._path(path)
        body = str(content if content is not None else "")
        if len(body.encode("utf-8")) > self.max_write:
            raise ToolUnavailable(f"Refused: the text is larger than {self.max_write} bytes.")
        target.parent.mkdir(parents=True, exist_ok=True)
        with target.open("a" if append else "w", encoding="utf-8") as fh:
            fh.write(body)
        return {"path": target.relative_to(self.root).as_posix(), "bytes": len(body.encode("utf-8")), "append": bool(append)}

    def edit_file(self, path: Any, old: str, new: str = "") -> dict[str, Any]:
        target = self._path(path, must_exist=True)
        if not str(old or ""):
            raise ToolUnavailable("edit_file needs the text to replace.")
        text = target.read_text(encoding="utf-8", errors="replace")
        if old not in text:
            raise ToolUnavailable("The text to replace was not found in the file.")
        updated = text.replace(old, str(new if new is not None else ""), 1)
        target.write_text(updated, encoding="utf-8")
        return {"path": target.relative_to(self.root).as_posix(), "replaced": 1, "bytes": len(updated.encode("utf-8"))}

    def list_dir(self, path: Any = ".") -> dict[str, Any]:
        target = self._path(path or ".")
        if not target.is_dir():
            raise ToolUnavailable(f"Not a folder: {path or '.'}")
        entries = []
        for child in sorted(target.iterdir(), key=lambda p: (not p.is_dir(), p.name.lower()))[:200]:
            size = 0
            if child.is_file():
                try:
                    size = child.stat().st_size
                except OSError:
                    size = 0
            entries.append({"name": child.name, "type": "dir" if child.is_dir() else "file", "bytes": size})
        return {"path": target.relative_to(self.root).as_posix() or ".", "entries": entries}


def file_specs(files: FileTools) -> list[ToolSpec]:
    async def read_file(args: dict[str, Any], ctx: ToolContext) -> str:
        out = files.read_file(args.get("path"), start=int(args.get("start") or 1), limit=args.get("limit"))
        more = " (more lines follow)" if out.get("truncated") else ""
        return f"{out['path']} lines {out['start']}-{out['end']} of {out['total_lines']}{more}\n{out['text']}"

    async def write_file(args: dict[str, Any], ctx: ToolContext) -> str:
        out = files.write_file(args.get("path"), args.get("content", ""), append=bool(args.get("append")))
        return f"Wrote {out['bytes']} bytes to {out['path']}" + (" (appended)" if out["append"] else "")

    async def edit_file(args: dict[str, Any], ctx: ToolContext) -> str:
        out = files.edit_file(args.get("path"), args.get("old", ""), args.get("new", ""))
        return f"Edited {out['path']}: replaced 1 match"

    async def list_files(args: dict[str, Any], ctx: ToolContext) -> str:
        out = files.list_dir(args.get("path") or ".")
        if not out["entries"]:
            return f"{out['path']} is empty."
        rows = [f"{e['type']} {e['name']}" + (f" ({e['bytes']} bytes)" if e["type"] == "file" else "") for e in out["entries"]]
        return f"{out['path']}:\n" + "\n".join(rows)

    return [
        ToolSpec(
            "read_file",
            "Read a text file from the workspace (line range with start and limit).",
            {
                "type": "object",
                "properties": {"path": {"type": "string"}, "start": {"type": "integer"}, "limit": {"type": "integer"}},
                "required": ["path"],
            },
            read_file,
            source="plugin:files",
            untrusted=True,
        ),
        ToolSpec(
            "list_files",
            "List files and folders in the workspace.",
            {"type": "object", "properties": {"path": {"type": "string"}}},
            list_files,
            source="plugin:files",
        ),
        ToolSpec(
            "write_file",
            "Write text to a file in the workspace (ask first).",
            {
                "type": "object",
                "properties": {"path": {"type": "string"}, "content": {"type": "string"}, "append": {"type": "boolean"}},
                "required": ["path", "content"],
            },
            write_file,
            mutating=True,
            source="plugin:files",
        ),
        ToolSpec(
            "edit_file",
            "Replace the first occurrence of old text with new text in a workspace file (ask first).",
            {
                "type": "object",
                "properties": {"path": {"type": "string"}, "old": {"type": "string"}, "new": {"type": "string"}},
                "required": ["path", "old", "new"],
            },
            edit_file,
            mutating=True,
            source="plugin:files",
        ),
    ]
