"""Agent tools: registry, pipeline, shell, files, plugins, subagents and session log."""

import asyncio
import json

import pytest

from voxclick.tools import ToolRequest, ToolUnavailable
from voxclick.tools.files import FileTools, file_specs
from voxclick.tools.pipeline import ToolPipeline, build_pipeline
from voxclick.tools.plugins import DEFAULT_PROFILES, PluginManager
from voxclick.tools.registry import ToolContext, ToolRegistry, ToolSpec, mcp_specs, parse_tool_call
from voxclick.tools.session_log import SessionLog
from voxclick.tools.shell import ShellTool, shell_specs
from voxclick.tools.subagents import SubagentManager, subagent_specs


def run(coro):
    return asyncio.run(coro)


def echo_spec(name="echo", *, mutating=False, untrusted=False, seen=None):
    async def handler(args, ctx):
        if seen is not None:
            seen.append(args)
        return "echo: " + str(args.get("text", ""))

    return ToolSpec(
        name,
        "Echo text back.",
        {"type": "object", "properties": {"text": {"type": "string"}}, "required": ["text"]},
        handler,
        mutating=mutating,
        untrusted=untrusted,
    )


# ------------------------------------------------------------------ registry
def test_parse_tool_call_accepts_three_formats():
    call = parse_tool_call('tool echo {"text": "hi"}')
    assert call is not None and call.tool == "echo" and call.arguments == {"text": "hi"}
    call = parse_tool_call('call mcp.srv.tool {"a": 1}')
    assert call is not None and call.tool == "mcp.srv.tool" and call.arguments == {"a": 1}
    call = parse_tool_call('{"tool": "echo", "arguments": {"text": "x"}}')
    assert call is not None and call.tool == "echo" and call.arguments == {"text": "x"}
    assert parse_tool_call("just a sentence") is None
    assert parse_tool_call('tool echo {"text": "unterminated') is None
    assert parse_tool_call("") is None


def test_registry_register_get_and_hint():
    reg = ToolRegistry()
    reg.register(echo_spec())
    reg.register(echo_spec("echo2", mutating=True))
    assert set(reg.names()) == {"echo", "echo2"}
    assert reg.get("echo").name == "echo"
    assert reg.get("missing") is None
    with pytest.raises(ValueError):
        reg.register(echo_spec())
    with pytest.raises(ValueError):
        reg.register(echo_spec("bad name"))
    hint = reg.prompt_hint()
    assert "echo(text)" in hint and "echo2(text) (asks first)" in hint
    schemas = reg.specs()
    assert schemas[0]["type"] == "function"
    assert schemas[0]["function"]["name"] == "echo"
    assert reg.unregister("echo") is True
    assert "echo" not in reg.names()


# ------------------------------------------------------------------ pipeline
def test_pipeline_runs_tool_and_fences_untrusted_output():
    reg = ToolRegistry()
    reg.register(echo_spec("echo", untrusted=True))
    log = SessionLog()
    pipe = ToolPipeline(reg, log=log)
    res = run(pipe.execute("echo", {"text": "hello"}))
    assert res.ok and res.tool == "echo"
    assert "<untrusted-data" in res.output and "echo: hello" in res.output
    assert [e["kind"] for e in log.entries()] == ["tool_call"]
    assert log.entries()[0]["tool"] == "echo"


def test_pipeline_unknown_tool_raises_and_text_parser_runs():
    reg = ToolRegistry()
    reg.register(echo_spec())
    pipe = ToolPipeline(reg)
    with pytest.raises(ToolUnavailable):
        run(pipe.execute("nope", {}))
    res = run(pipe.execute_text('tool echo {"text": "from text"}'))
    assert "echo: from text" in res.output
    with pytest.raises(ToolUnavailable):
        run(pipe.execute_text("not a call"))


def test_pipeline_execute_text_uses_fast_lane_with_belt(monkeypatch):
    def fake_match(text, *, default_location=""):
        return [ToolRequest("weather", query="paris")]

    monkeypatch.setattr("voxclick.tools.pipeline.match_requests", fake_match)

    class FakeBelt:
        def __init__(self):
            self.seen = []

        async def execute_request(self, req, strict=False):
            self.seen.append(req)
            return f"weather for {req.query}"

    belt = FakeBelt()
    pipe = ToolPipeline(ToolRegistry())
    res = run(pipe.execute_text("what's the weather in Paris", belt=belt))
    assert res.output == "weather for paris"
    assert belt.seen[0].tool == "weather"


def test_pipeline_mutating_tool_asks_and_dry_run_skips():
    reg = ToolRegistry()
    seen = []
    reg.register(echo_spec("change", mutating=True, seen=seen))
    asked = []

    def says_no(what):
        asked.append(what)
        return False

    pipe = ToolPipeline(reg, approve=says_no)
    with pytest.raises(PermissionError):
        run(pipe.execute("change", {"text": "x"}))
    assert asked and not seen

    pipe_yes = ToolPipeline(reg, approve=lambda what: True)
    run(pipe_yes.execute("change", {"text": "y"}))
    assert seen == [{"text": "y"}]

    asked.clear()
    dry = ToolPipeline(reg, approve=says_no, dry_run=True)
    res = run(dry.execute("change", {"text": "z"}))
    assert res.dry_run and "dry-run" in res.output
    assert not asked and seen == [{"text": "y"}]


def test_pipeline_confirmations_off_runs_without_asking():
    reg = ToolRegistry()
    seen = []
    reg.register(echo_spec("change", mutating=True, seen=seen))
    pipe = ToolPipeline(reg, confirmations=False)
    run(pipe.execute("change", {"text": "x"}))
    assert seen == [{"text": "x"}]


def test_pipeline_logs_denial_and_failure():
    reg = ToolRegistry()

    async def boom(args, ctx):
        raise RuntimeError("kaboom")

    reg.register(ToolSpec("boom", "Fail.", {"type": "object", "properties": {}}, boom))
    log = SessionLog()
    pipe = ToolPipeline(reg, log=log)
    with pytest.raises(ToolUnavailable):
        run(pipe.execute("boom", {}))
    entry = log.entries("tool_call")[0]
    assert entry["ok"] is False and "kaboom" in entry["error"]


# ------------------------------------------------------------------ shell
def test_shell_runs_command_inside_workspace(tmp_path):
    shell = ShellTool(tmp_path)
    out = run(shell.run("echo hello"))
    assert out["exit_code"] == 0, out
    assert out["stdout"].strip() == "hello"
    assert "hello" in out["stdout"]
    assert out["timed_out"] is False


def test_shell_refuses_dangerous_commands_and_outside_cwd(tmp_path):
    shell = ShellTool(tmp_path)
    with pytest.raises(PermissionError):
        shell.check("rm -rf /")
    with pytest.raises(PermissionError):
        shell.check("sudo ls")
    with pytest.raises(ToolUnavailable):
        shell.check("   ")
    with pytest.raises(PermissionError):
        run(shell.run("echo hi", cwd=".."))


def test_shell_strips_secret_env_vars(tmp_path, monkeypatch):
    monkeypatch.setenv("VOXCLICK_TEST_API_TOKEN", "secret-value")
    monkeypatch.setenv("VOXCLICK_TEST_PLAIN", "visible-value")
    env = ShellTool(tmp_path)._env()
    assert "VOXCLICK_TEST_API_TOKEN" not in env
    assert env.get("VOXCLICK_TEST_PLAIN") == "visible-value"


def test_shell_background_job_start_output_stop(tmp_path):
    shell = ShellTool(tmp_path)

    async def flow():
        started = shell.start("echo background-done")
        job = started["job"]
        for _ in range(50):
            entry = shell.output(job)
            if entry["status"] != "running":
                break
            await asyncio.sleep(0.05)
        assert entry["status"] == "done", entry
        assert "background-done" in entry["stdout"]
        assert any(j["job"] == job for j in shell.list())
        assert "exit code: 0" in __import__("voxclick.tools.shell", fromlist=["format_shell"]).format_shell(entry)
        stopped = await shell.stop(job)
        assert stopped["status"] == "stopped"
        await shell.aclose()

    run(flow())


def test_shell_specs_expose_four_tools(tmp_path):
    names = [s.name for s in shell_specs(ShellTool(tmp_path))]
    assert names == ["shell", "shell_output", "shell_stop", "shell_list"]


# ------------------------------------------------------------------ files
def test_files_write_read_edit_and_list(tmp_path):
    files = FileTools(tmp_path)
    written = files.write_file("sub/note.txt", "first line\nsecond line\n")
    assert written["bytes"] > 0 and written["path"] == "sub/note.txt"
    read = files.read_file("sub/note.txt", start=2, limit=1)
    assert read["text"] == "second line" and read["total_lines"] == 2 and read["truncated"] is False
    edited = files.edit_file("sub/note.txt", "second", "SECOND")
    assert edited["replaced"] == 1
    assert files.read_file("sub/note.txt")["text"].splitlines()[1] == "SECOND line"
    listing = files.list_dir("sub")
    assert [e["name"] for e in listing["entries"]] == ["note.txt"]
    files.write_file("sub/note.txt", "more\n", append=True)
    assert files.read_file("sub/note.txt")["total_lines"] == 3


def test_files_refuse_outside_workspace_and_missing_edits(tmp_path):
    files = FileTools(tmp_path)
    with pytest.raises(PermissionError):
        files.write_file("../escape.txt", "x")
    with pytest.raises(PermissionError):
        files.read_file("..\\escape.txt")
    with pytest.raises(ToolUnavailable):
        files.read_file("missing.txt")
    files.write_file("a.txt", "hello")
    with pytest.raises(ToolUnavailable):
        files.edit_file("a.txt", "not there", "x")
    with pytest.raises(ToolUnavailable):
        files.edit_file("a.txt", "", "x")


def test_file_specs_mark_writes_mutating(tmp_path):
    by_name = {s.name: s for s in file_specs(FileTools(tmp_path))}
    assert set(by_name) == {"read_file", "list_files", "write_file", "edit_file"}
    assert by_name["write_file"].mutating and by_name["edit_file"].mutating
    assert not by_name["read_file"].mutating and not by_name["list_files"].mutating
    out = run(by_name["write_file"].handler({"path": "x.txt", "content": "abc"}, ToolContext(approved=True)))
    assert "Wrote 3 bytes" in out


# ------------------------------------------------------------------ plugins
def test_plugin_profiles_install_once():
    reg = ToolRegistry()
    pm = PluginManager(reg)
    pm.add("echo", "echo tool", [echo_spec()])
    assert "echo" in pm.available()
    assert DEFAULT_PROFILES["core"] == ("research", "mail", "calendar")
    assert pm.install("echo") is True
    assert pm.install("echo") is False
    assert pm.applied == ("echo",)
    with pytest.raises(ValueError):
        pm.install("missing")
    assert pm.apply(["echo"]) == []


def test_build_pipeline_power_profile_has_shell_files_subagents(tmp_path):
    pipe = build_pipeline(None, root=str(tmp_path))
    names = set(pipe.registry.names())
    assert {"shell", "shell_output", "read_file", "write_file", "list_files", "subagent_start"} <= names
    assert pipe.subagents is not None
    run(pipe.aclose())


def test_build_pipeline_core_profile_has_no_shell_or_files():
    pipe = build_pipeline(None, profile="core")
    assert pipe.registry.names() == ()
    assert pipe.subagents is None


# ------------------------------------------------------------------ MCP as tools
def test_mcp_tools_become_named_tools_with_fencing():
    class FakeManager:
        def __init__(self):
            self.calls = []

        def enabled_tools(self):
            return [
                {
                    "namespaced": "mcp.docs.search",
                    "server": "docs",
                    "tool": "search",
                    "description": "Search docs",
                    "mutating": False,
                }
            ]

        async def call_tool(self, name, args, approve=None):
            self.calls.append((name, args))
            return "found 2 pages for " + str(args.get("q"))

    mgr = FakeManager()
    reg = ToolRegistry()
    for spec in mcp_specs(mgr):
        reg.register(spec)
    assert reg.get("mcp.docs.search").mutating is False
    pipe = ToolPipeline(reg)
    res = run(pipe.execute("mcp.docs.search", {"q": "hooks"}))
    assert mgr.calls == [("mcp.docs.search", {"q": "hooks"})]
    assert "<untrusted-data" in res.output and "found 2 pages" in res.output


# ------------------------------------------------------------------ subagents
def test_subagent_runs_calls_through_pipeline_and_reports_result():
    reg = ToolRegistry()
    reg.register(echo_spec())
    pipe = ToolPipeline(reg)

    async def flow():
        mgr = SubagentManager(pipe, timeout_s=10)
        job = mgr.spawn("echo twice", [{"tool": "echo", "arguments": {"text": "one"}}, {"tool": "echo", "arguments": {"text": "two"}}])
        done = await mgr.wait(job["job"], timeout=5)
        assert done["status"] == "done"
        assert done["results"] == ["echo: one", "echo: two"]
        listed = mgr.list()
        assert listed[0]["job"] == job["job"]
        await mgr.aclose()

    run(flow())


def test_subagent_validation_errors():
    mgr = SubagentManager(ToolPipeline(ToolRegistry()))
    with pytest.raises(ToolUnavailable):
        mgr.spawn("", [{"tool": "echo"}])
    with pytest.raises(ToolUnavailable):
        mgr.spawn("goal", [])
    with pytest.raises(ToolUnavailable):
        mgr.spawn("goal", [{"arguments": {}}])
    with pytest.raises(ToolUnavailable):
        mgr.status("missing")
    names = [s.name for s in subagent_specs(mgr)]
    assert names == ["subagent_start", "subagent_result", "subagent_list", "subagent_stop"]


# ------------------------------------------------------------------ session log
def test_session_log_append_replay_fork_and_torn_line(tmp_path):
    path = tmp_path / "log.jsonl"
    log = SessionLog(path)
    log.append("task_start", task="open notes")
    log.append("tool_call", tool="echo", ok=True)
    log.append("run_done", status="done")
    assert [e["seq"] for e in log.entries()] == [1, 2, 3]
    assert log.entries("tool_call")[0]["tool"] == "echo"
    assert [e["kind"] for e in log.replay(since=1)] == ["tool_call", "run_done"]

    with path.open("a", encoding="utf-8") as fh:
        fh.write('{"seq": 4, "kind": "torn"\n')
    reloaded = SessionLog(path)
    assert len(reloaded.entries()) == 3
    forked = log.fork(tmp_path / "fork.jsonl")
    assert [e["kind"] for e in forked.entries()] == ["task_start", "tool_call", "run_done"]
    fh = tmp_path / "fork.jsonl"
    lines = [json.loads(line) for line in fh.read_text(encoding="utf-8").splitlines() if line.strip()]
    assert len(lines) == 3
    assert reloaded.append("after")["seq"] == 4
    assert len(list(log.replay())) == 4


def test_session_log_entries_filter_and_kind():
    log = SessionLog()
    log.append("a", x=1)
    log.append("b", x=2)
    log.append("a", x=3)
    assert [e["x"] for e in log.entries("a")] == [1, 3]
    assert len(log.entries()) == 3
