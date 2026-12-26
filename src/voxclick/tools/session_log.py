"""Append-only session log: the source of truth for resume, fork and replay.

Every entry is one JSON line with a monotonic ``seq`` and a ``kind``. Entries
are only added, never changed: a reader can rebuild the session state by
replaying them, and a fork copies the entries so far into a new file.

Writes open the file with ``O_APPEND`` so two processes never overwrite each
other's lines. A failed write is ignored: the log must never break a task.
"""

from __future__ import annotations

import json
import os
import threading
import time
from collections.abc import Iterator
from pathlib import Path
from typing import Any


class SessionLog:
    def __init__(self, path: str | os.PathLike | None = None, *, fsync: bool = False, max_memory: int = 20_000) -> None:
        self.path = Path(path) if path else None
        self.fsync = bool(fsync)
        self.max_memory = max(100, int(max_memory))
        self._lock = threading.Lock()
        self._entries: list[dict[str, Any]] = []
        self._seq = 0
        if self.path is not None:
            self.path.parent.mkdir(parents=True, exist_ok=True)
            self._entries = list(self._read_file(self.path))
            if self._entries:
                self._seq = int(self._entries[-1].get("seq") or len(self._entries))

    def append(self, kind: str, **fields: Any) -> dict[str, Any]:
        """Add one entry and return it. Thread-safe and never raises on a write error."""
        with self._lock:
            self._seq += 1
            entry: dict[str, Any] = {"seq": self._seq, "t": round(time.time(), 3), "kind": str(kind)}
            entry.update(fields)
            self._entries.append(entry)
            if len(self._entries) > self.max_memory:
                del self._entries[: len(self._entries) - self.max_memory]
            if self.path is not None:
                try:
                    self._write(entry)
                except OSError:
                    pass
            return entry

    def entries(self, kind: str | None = None) -> list[dict[str, Any]]:
        """In-memory entries, oldest first (the last ``max_memory`` of them)."""
        with self._lock:
            items = list(self._entries)
        if kind is not None:
            items = [e for e in items if e.get("kind") == kind]
        return items

    def replay(self, *, since: int = 0) -> Iterator[dict[str, Any]]:
        """All persisted entries with ``seq > since``, in order."""
        source = list(self._read_file(self.path)) if self.path is not None else self.entries()
        for entry in source:
            try:
                seq = int(entry.get("seq") or 0)
            except (TypeError, ValueError):
                continue
            if seq > since:
                yield entry

    def fork(self, new_path: str | os.PathLike) -> SessionLog:
        """Copy the entries so far into a new file and return a log for it."""
        target = Path(new_path)
        target.parent.mkdir(parents=True, exist_ok=True)
        with target.open("w", encoding="utf-8") as fh:
            for entry in self.replay():
                fh.write(json.dumps(entry, ensure_ascii=False, default=str) + "\n")
        return SessionLog(target, fsync=self.fsync, max_memory=self.max_memory)

    @staticmethod
    def _read_file(path: Path) -> Iterator[dict[str, Any]]:
        try:
            with path.open("r", encoding="utf-8") as fh:
                for line in fh:
                    line = line.strip()
                    if not line:
                        continue
                    try:
                        entry = json.loads(line)
                    except ValueError:
                        continue  # a torn last line is skipped, never fatal
                    if isinstance(entry, dict):
                        yield entry
        except OSError:
            return

    def _write(self, entry: dict[str, Any]) -> None:
        assert self.path is not None
        data = (json.dumps(entry, ensure_ascii=False, default=str) + "\n").encode("utf-8")
        fd = os.open(self.path, os.O_WRONLY | os.O_CREAT | os.O_APPEND, 0o600)
        try:
            os.write(fd, data)
            if self.fsync:
                os.fsync(fd)
        finally:
            os.close(fd)
