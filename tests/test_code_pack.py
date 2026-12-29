from __future__ import annotations

import asyncio
import shutil

import pytest

from voxclick.tools import ToolUnavailable
from voxclick.tools.code_pack import CodePack
from voxclick.tools.pipeline import build_pipeline


def _run(coro):
    return asyncio.run(coro)


def test_search_and_read_tools(tmp_path):
    (tmp_path / "src").mkdir()
    (tmp_path / "src" / "app.py").write_text("def hello():\n    return 'world'\n\n# TODO fix\n", encoding="utf-8")
    (tmp_path / "src" / "util.js").write_text("export const x = 1;\n", encoding="utf-8")
    (tmp_path / "README.md").write_text("# Demo\nTODO: docs\n", encoding="utf-8")
    (tmp_path / "node_modules").mkdir()
    (tmp_path / "node_modules" / "skip.py").write_text("TODO ignored\n", encoding="utf-8")
    pack = CodePack(tmp_path)

    found = pack.glob("**/*.py")
    assert [m["path"] for m in found["matches"]] == ["src/app.py"]

    hits = pack.grep("TODO")
    assert {m["path"] for m in hits["matches"]} == {"README.md", "src/app.py"}
    assert hits["matches"][0]["line"] == 4 or hits["matches"][0]["line"] == 2

    scoped = pack.grep("TODO", include="*.js")
    assert scoped["matches"] == []

    literal = pack.grep("x = 1", regex=False, path="src")
    assert literal["matches"][0]["path"] == "src/util.js"

    tree = pack.tree(max_depth=2)
    assert "src/" in tree["text"]
    assert "node_modules" not in tree["text"]

    lines = pack.read_lines("src/app.py", start=2, limit=2)
    assert lines["start"] == 2 and lines["end"] == 3
    assert "return 'world'" in lines["text"]
    assert lines["total_lines"] == 4


def test_path_confinement(tmp_path):
    pack = CodePack(tmp_path)
    with pytest.raises(PermissionError):
        pack.read_lines("../escape.txt")
    with pytest.raises(PermissionError):
        pack.glob("../../*")


def test_apply_patch_create_update_delete_and_atomic_failure(tmp_path):
    pack = CodePack(tmp_path)
    create = (
        "--- /dev/null\n"
        "+++ b/notes.txt\n"
        "@@ -0,0 +1,2 @@\n"
        "+hello\n"
        "+world\n"
    )
    assert pack.apply_patch(create)["files"][0]["action"] == "create"
    assert (tmp_path / "notes.txt").read_text(encoding="utf-8") == "hello\nworld\n"

    update = (
        "--- a/notes.txt\n"
        "+++ b/notes.txt\n"
        "@@ -1,2 +1,2 @@\n"
        " hello\n"
        "-world\n"
        "+there\n"
    )
    assert pack.apply_patch(update)["files"][0]["action"] == "update"
    assert (tmp_path / "notes.txt").read_text(encoding="utf-8") == "hello\nthere\n"

    (tmp_path / "keep.txt").write_text("original\n", encoding="utf-8")
    bad = (
        "--- a/keep.txt\n"
        "+++ b/keep.txt\n"
        "@@ -1 +1 @@\n"
        "-original\n"
        "+changed\n"
        "--- a/keep.txt\n"
        "+++ b/keep.txt\n"
        "@@ -1 +1 @@\n"
        "-WRONG\n"
        "+other\n"
    )
    with pytest.raises(ToolUnavailable):
        pack.apply_patch(bad)
    assert (tmp_path / "keep.txt").read_text(encoding="utf-8") == "original\n"

    delete = (
        "--- a/notes.txt\n"
        "+++ /dev/null\n"
        "@@ -1,2 +0,0 @@\n"
        "-hello\n"
        "-there\n"
    )
    assert pack.apply_patch(delete)["files"][0]["action"] == "delete"
    assert not (tmp_path / "notes.txt").exists()


def test_git_tools(tmp_path):
    if not shutil.which("git"):
        pytest.skip("git not available")
    import subprocess

    subprocess.run(["git", "init", "-q"], cwd=tmp_path, check=True)
    subprocess.run(["git", "config", "user.email", "test@example.com"], cwd=tmp_path, check=True)
    subprocess.run(["git", "config", "user.name", "Test User"], cwd=tmp_path, check=True)
    (tmp_path / "a.txt").write_text("one\n", encoding="utf-8")
    pack = CodePack(tmp_path)
    _run(pack.git_commit("initial commit"))
    assert (tmp_path / "a.txt").is_file()

    log = _run(pack.git_log(count=5))
    assert "initial commit" in log["output"]
    status = _run(pack.git_status())
    assert "##" in status["output"]

    (tmp_path / "a.txt").write_text("one\ntwo\n", encoding="utf-8")
    diff = _run(pack.git_diff())
    assert "+two" in diff["output"]
    _run(pack.git_commit("add two", paths=["a.txt"]))
    log2 = _run(pack.git_log(count=5))
    assert "add two" in log2["output"]

    branch = _run(pack.git_branch())
    assert "master" in branch["output"] or "main" in branch["output"]

    (tmp_path / "a.txt").write_text("three\n", encoding="utf-8")
    _run(pack.git_stash("push", message="wip"))
    stash_list = _run(pack.git_stash("list"))
    assert "wip" in stash_list["output"]
    _run(pack.git_stash("pop"))
    assert (tmp_path / "a.txt").read_text(encoding="utf-8") == "three\n"


def test_python_exec_and_shell_session(tmp_path):
    (tmp_path / "workspace" / "sub").mkdir(parents=True)
    pack = CodePack(tmp_path)
    res = _run(pack.python_exec(code="import sys; print('hi', sys.argv[1] if len(sys.argv)>1 else '')", args=["there"]))
    assert res["exit_code"] == 0
    assert "hi there" in res["stdout"]

    out = _run(pack.shell_session(session_id="s1", command="cd workspace/sub"))
    assert out["cwd"] == "workspace/sub"
    listed = _run(pack.shell_session(action="list"))
    assert listed["sessions"] == [{"id": "s1", "cwd": "workspace/sub"}]
    echo = _run(pack.shell_session(session_id="s1", command="echo session-ok"))
    assert "session-ok" in (echo.get("stdout") or "")
    _run(pack.shell_session(action="close", session_id="s1"))
    assert _run(pack.shell_session(action="list"))["sessions"] == []


def test_node_exec_when_installed(tmp_path):
    if not shutil.which("node"):
        pytest.skip("node not available")
    pack = CodePack(tmp_path)
    res = _run(pack.node_exec(code="console.log('node-ok')"))
    assert res["exit_code"] == 0
    assert "node-ok" in res["stdout"]


def test_run_tests_detects_pytest(tmp_path):
    (tmp_path / "pyproject.toml").write_text("[tool.pytest.ini_options]\n", encoding="utf-8")
    (tmp_path / "test_ok.py").write_text("def test_ok():\n    assert True\n", encoding="utf-8")
    pack = CodePack(tmp_path)
    res = _run(pack.run_tests(timeout=60))
    assert "pytest" in res["command"]
    assert res["exit_code"] == 0
    assert res["failures"] == []


def test_power_pipeline_registers_packs_and_tool_search(tmp_path):
    pipe = build_pipeline(root=tmp_path, profile="power")
    names = set(pipe.registry.names())
    assert {
        "glob", "grep", "tree", "read_lines", "apply_patch", "git_status", "git_diff",
        "git_log", "git_branch", "git_commit", "git_checkout", "git_stash",
        "python_exec", "node_exec", "run_tests", "shell_session",
        "create_xlsx", "create_csv", "create_docx", "create_pdf", "create_chart",
        "create_markdown", "create_html", "create_zip",
        "crawl", "download_file", "tool_search",
    } <= names
    res = _run(pipe.execute("tool_search", {"query": "spreadsheet excel"}))
    assert any(t["name"] == "create_xlsx" for t in res.data["tools"])
    formatted = _run(pipe.execute("python_exec", {"code": "print('via-pipeline')"}, approved=True))
    assert "via-pipeline" in formatted.output


def test_git_diff_rejects_option_injection(tmp_path):
    pack = CodePack(tmp_path)
    for ref in ("--output=escaped.txt", "-p", "HEAD\n--output=x", "HEAD\x00x"):
        with pytest.raises(ToolUnavailable, match="must be a commit"):
            _run(pack.git_diff(ref=ref))
    assert not (tmp_path / "escaped.txt").exists()


@pytest.mark.parametrize("kind", ["glob", "grep", "tree"])
def test_search_tools_skip_symlinks_outside_workspace(tmp_path, kind):
    ws = tmp_path / "ws"
    ws.mkdir()
    outside = tmp_path / "secret.txt"
    outside.write_text("TOP_SECRET_VALUE\n", encoding="utf-8")
    link = ws / "leak.txt"
    try:
        link.symlink_to(outside)
    except (OSError, NotImplementedError):
        pytest.skip("symlinks not available on this platform")
    pack = CodePack(ws)
    if kind == "glob":
        assert "leak.txt" not in [m["path"] for m in pack.glob("**/*")["matches"]]
    elif kind == "grep":
        assert "TOP_SECRET_VALUE" not in str(pack.grep("TOP_SECRET"))
    else:
        assert "leak.txt" not in pack.tree()["text"]
