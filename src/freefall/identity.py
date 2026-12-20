"""One product identity for every part of VoxClick.

Names, folder locations and environment prefixes live here so the brain and
its clients stop disagreeing about who they are. Old ``freefall`` folders are
copied forward once (never moved or deleted) so existing notes, keys and
models keep working after the rename.
"""

from __future__ import annotations

import os
import shutil
from pathlib import Path

APP_NAME = "VoxClick"
APP_SERVICE = "ai.voxclick.app"
LEGACY_APP_NAME = "Freefall"
LEGACY_APP_SERVICE = "ai.freefall.app"

ENV_PREFIX = "VOXCLICK_"
LEGACY_ENV_PREFIX = "FREEFALL_"


def env(name: str, default: str | None = None) -> str | None:
    """An environment value under the current prefix, then the legacy one."""
    for prefix in (ENV_PREFIX, LEGACY_ENV_PREFIX):
        value = os.environ.get(prefix + name)
        if value:
            return value
    return default


def _migrate(legacy: Path, current: Path) -> None:
    if current.exists() or not legacy.is_dir():
        return
    try:
        shutil.copytree(legacy, current)
    except OSError:
        # A file-by-file copy can fail on a locked file; keep whatever copied
        # and let the app create what it still needs.
        try:
            current.mkdir(parents=True, exist_ok=True)
        except OSError:
            pass


def data_dir() -> Path:
    """The user's data folder (``~/.voxclick``), migrating old data first."""
    current = Path.home() / ".voxclick"
    _migrate(Path.home() / ".freefall", current)
    return current


def config_dir() -> Path:
    """The user's config folder, migrated from the legacy one on first use."""
    current = Path.home() / ".config" / "voxclick"
    _migrate(Path.home() / ".config" / "freefall", current)
    return current
