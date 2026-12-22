"""One product identity for every part of VoxClick.

Names, folder locations and environment prefixes live here so the brain and
its clients never disagree about who they are.
"""

from __future__ import annotations

import os
from pathlib import Path

APP_NAME = "VoxClick"
APP_SERVICE = "ai.voxclick.app"

ENV_PREFIX = "VOXCLICK_"


def env(name: str, default: str | None = None) -> str | None:
    """An environment value under the VoxClick prefix."""
    value = os.environ.get(ENV_PREFIX + name)
    return value if value else default


def data_dir() -> Path:
    """The user's data folder (``~/.voxclick``)."""
    return Path.home() / ".voxclick"


def config_dir() -> Path:
    """The user's config folder (``~/.config/voxclick``)."""
    return Path.home() / ".config" / "voxclick"
