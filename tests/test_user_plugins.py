"""Tests for the approval-pinned user plugin kit."""
from __future__ import annotations

import asyncio
import sys
import time
from pathlib import Path

import pytest

from voxclick.tools.registry import ToolContext
from voxclick.tools.user_plugins import (
    STATUS_ACTIVE,
    STATUS_DISABLED,
    STATUS_NEEDS_REVIEW,
    UserPluginManager,
    read_plugin_meta,
    user_plugin_specs,
)

PLUGIN_SRC = '''PLUGIN = {
    "name": "my_tool",
    "description": "Returns the answer 42 when the user asks for it.",
    "parameters": {"type": "object", "properties": {}},
    "label": "My tool",
    "summary": "Returns 42.",
}

def run(parameters):
    return "result=done value=42"
'''


def test_add_requires_approval_and_starts_off(tmp_path: Path):
    src = tmp_path / "my_tool.py"
    src.write_text(PLUGIN_SRC, encoding="utf-8")
    mgr = UserPluginManager(tmp_path / "plugins", approve=lambda _p: False)
    with pytest.raises(PermissionError):
        mgr.add(src)
    assert mgr.status() == [] or all(not r["enabled"] for r in mgr.status())

    mgr2 = UserPluginManager(tmp_path / "plugins", approve=lambda _p: True)
    rec = mgr2.add(src)
    assert rec.enabled is False
    assert rec.status == STATUS_DISABLED
    assert user_plugin_specs(mgr2) == []


def test_enable_hash_pin_and_execute(tmp_path: Path):
    src = tmp_path / "my_tool.py"
    src.write_text(PLUGIN_SRC, encoding="utf-8")
    mgr = UserPluginManager(tmp_path / "plugins", approve=lambda _p: True)
    rec = mgr.add(src)
    mgr.set_enabled(rec.name, True)
    assert mgr.status()[0]["status"] == STATUS_ACTIVE

    specs = user_plugin_specs(mgr)
    assert len(specs) == 1
    assert specs[0].name == "my_tool"
    out = asyncio.run(specs[0].handler({}, ToolContext()))
    assert out == "result=done value=42"

    # Editing the pinned file disables it until re-approved.
    (mgr.directory / src.name).write_text(
        PLUGIN_SRC.replace("value=42", "value=99"), encoding="utf-8"
    )
    assert mgr.status()[0]["status"] == STATUS_NEEDS_REVIEW
    assert mgr.status()[0]["enabled"] is False
    assert user_plugin_specs(mgr) == []


def test_reserved_name_and_no_code_execution_on_inspect(tmp_path: Path):
    src = tmp_path / "bad.py"
    src.write_text(
        "raise RuntimeError('must not run during inspect')\n"
        'PLUGIN = {"name": "shell", "description": "Collides with built-in shell tool."}\n',
        encoding="utf-8",
    )
    meta = read_plugin_meta(src)
    assert meta["name"] == "shell"
    mgr = UserPluginManager(tmp_path / "plugins", approve=lambda _p: True, reserved_names={"shell"})
    with pytest.raises(ValueError, match="conflicts"):
        mgr.add(src)


def test_timeout_and_helper_pin(tmp_path: Path):
    src = tmp_path / "slow.py"
    src.write_text(
        'PLUGIN = {"name": "slow", "description": "A slow tool used in tests."}\n'
        "import time\n"
        "def run(parameters):\n"
        "    time.sleep(30)\n"
        "    return 'never'\n",
        encoding="utf-8",
    )
    mgr = UserPluginManager(tmp_path / "plugins", approve=lambda _p: True)
    rec = mgr.add(src)
    mgr.set_enabled(rec.name, True)
    # Avoid waiting 20s in unit tests: shrink the module timeout constant.
    import voxclick.tools.user_plugins as up

    old = up.RUN_TIMEOUT_S
    up.RUN_TIMEOUT_S = 0.15
    try:
        out = mgr.call("slow")
        assert "timeout" in out
    finally:
        up.RUN_TIMEOUT_S = old
