"""Scoped approval persistence (`approvals.json`).

Stores exact, revocable user-granted allowances (e.g. ``mcp_tool:mcp.demo.send_note``
or ``routine_tool:1:mcp.demo.send_note``). No wildcards are supported.
Never overrides SafetyGate hard-denies, Lite mode refusals, dry-run, or
``approval_mode == "every"``.
"""

from __future__ import annotations

import json
import os
import tempfile
import time
import uuid
from pathlib import Path
from typing import Any

from .redact import error_text

APPROVALS_FILE = "approvals.json"


def _owner_only(path: Path) -> None:
    try:
        os.chmod(path, 0o600)
    except OSError:
        pass


class ApprovalStore:
    """Owner-only JSON store for explicit scoped allowances."""

    def __init__(self, data_dir: str | Path) -> None:
        self.path = Path(data_dir) / APPROVALS_FILE

    def _load(self) -> list[dict[str, Any]]:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return []
        if not isinstance(raw, list):
            return []
        return [r for r in raw if isinstance(r, dict) and r.get("id") and r.get("key")]

    def _save(self, rows: list[dict[str, Any]]) -> None:
        self.path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".approvals-", suffix=".tmp", dir=str(self.path.parent))
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(rows, fh, indent=2)
            os.replace(tmp, self.path)
            _owner_only(self.path)
        except BaseException:
            try:
                os.unlink(tmp)
            except OSError:
                pass
            raise

    @staticmethod
    def valid_scope_key(key: str) -> bool:
        k = (key or "").strip()
        if not k or "*" in k or "?" in k:
            return False
        return k.startswith("mcp_tool:") or k.startswith("routine_tool:")

    def has_active(self, scope_key: str, *, now: float | None = None) -> dict[str, Any] | None:
        if not self.valid_scope_key(scope_key):
            return None
        t = time.time() if now is None else now
        for row in self._load():
            if row.get("key") != scope_key:
                continue
            exp = row.get("expires_at")
            if exp is not None and float(exp) <= t:
                continue
            return row
        return None

    def grant(
        self,
        kind: str,
        key: str,
        label: str = "",
        *,
        expires_at: float | None = None,
        now: float | None = None,
    ) -> dict[str, Any]:
        if not self.valid_scope_key(key):
            raise ValueError(f"Invalid scope key {key!r}: exact scope required, wildcards disallowed.")
        t = time.time() if now is None else now
        rows = self._load()
        clean_label = " ".join(error_text(str(label or key)).split())[:180]
        for i, existing in enumerate(rows):
            if existing.get("key") == key:
                updated = {
                    **existing,
                    "kind": str(kind or existing.get("kind") or "tool"),
                    "label": clean_label,
                    "expires_at": expires_at,
                }
                rows[i] = updated
                self._save(rows)
                return updated
        entry = {
            "id": uuid.uuid4().hex[:12],
            "kind": str(kind or "tool")[:40],
            "key": key,
            "label": clean_label,
            "created_at": round(t, 3),
            "expires_at": expires_at,
        }
        rows.append(entry)
        self._save(rows)
        return entry

    def list(self) -> list[dict[str, Any]]:
        return self._load()

    def revoke(self, entry_id: str) -> bool:
        rows = self._load()
        kept = [r for r in rows if r.get("id") != entry_id and r.get("key") != entry_id]
        if len(kept) == len(rows):
            return False
        self._save(kept)
        return True

    def clear(self) -> None:
        try:
            if self.path.exists():
                self.path.unlink()
        except OSError:
            pass
