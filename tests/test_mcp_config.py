"""Agent-install surface: `mcp --print-config` and the shipped skill file."""

import json
from pathlib import Path

from voxclick import cli


def test_print_config_all_clients(capsys):
    assert cli.main(["mcp", "--print-config"]) == 0
    data = json.loads(capsys.readouterr().out)
    assert data["server"] == "voxclick"
    assert data["args"] == ["mcp"]
    assert data["command"]
    clients = data["clients"]
    assert set(clients) == {"claude-code", "cursor", "codex"}
    for name in ("claude-code", "cursor"):
        entry = clients[name]["mcpServers"]["voxclick"]
        assert entry == {"command": data["command"], "args": ["mcp"]}
    assert clients["codex"]["mcp_servers"]["voxclick"] == {"command": data["command"], "args": ["mcp"]}


def test_print_config_single_client_and_http(capsys):
    assert cli.main(["mcp", "--print-config", "--client", "codex", "--http", "127.0.0.1:8766"]) == 0
    data = json.loads(capsys.readouterr().out)
    entry = data["mcp_servers"]["voxclick"]
    assert entry["args"] == ["mcp", "--http", "127.0.0.1:8766"]


def test_print_config_unknown_client(capsys):
    import pytest

    with pytest.raises(SystemExit):
        cli.main(["mcp", "--print-config", "--client", "bogus"])
    assert "invalid choice" in capsys.readouterr().err


def test_skill_file_exists_and_documents_setup():
    skill = Path(__file__).resolve().parents[1] / "skills" / "voxclick" / "SKILL.md"
    text = skill.read_text(encoding="utf-8")
    assert text.startswith("---\nname: voxclick")
    assert "doctor --json" in text
    assert "mcp --print-config" in text
    assert "voxclick_observe" in text
