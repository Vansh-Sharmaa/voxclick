"""Universal autonomous deliverable job runner for VoxClick.

Runs multi-step research, scripting, and file-generation tasks inside an
isolated ``JobWorkspace`` (``output/``, ``tmp/``, ``report.md``, ``WORK.md``)
with power tools (``shell``, ``read_file``, ``write_file``, ``edit_file``,
``list_dir``, ``web_search``, ``fetch_url``, ``docs_ask``) and optional
attached documents (PDF, DOCX, XLSX, CSV, Markdown, TXT).

Returns a structured ResultCard payload (``answer``, ``artifacts``,
``next_actions``, ``workspace``) so the GUI can display clickable deliverables
directly in ``WorkspaceWindow`` / ``DocumentViewerPanel``.
"""

from __future__ import annotations

import asyncio
import json
import re
from pathlib import Path
from typing import Any

from .blackout import effective_provider, is_blackout
from .config import Config
from .documents import DocumentError, read_document_structured
from .job_workspace import JobWorkspace
from .providers import get_provider
from .redact import sensitive_redact
from .tools import ToolBelt
from .tools.files import FileTools
from .tools.pipeline import ToolPipeline, build_pipeline
from .tools.shell import ShellTool

MAX_TURNS = 10
MAX_ATTACHMENT_CHARS = 16000

_SYSTEM_PROMPT = """You are VoxClick's autonomous background worker on Windows (PowerShell).
You are working inside an isolated job workspace:
- Write final deliverables (Excel .xlsx, PDF, CSV, HTML, Markdown, reports) into `output/`.
- Put temporary scripts or scratch data into `tmp/`.
- Never invent facts, links, or numbers: use `web_search` / `fetch_url` or read attached files.

To call a tool, emit ONE line:
tool <tool_name> {"arg": "value"}

Available tools will be listed in the prompt. After a tool runs, you will receive its output.
When you are finished (and have verified your deliverable exists in `output/`), reply with:
<ANSWER>
Concise summary of what you found or created.
</ANSWER>
<ARTIFACTS>
["output/filename.xlsx"]
</ARTIFACTS>
<NEXT_ACTIONS>
["Open output/filename.xlsx", "Refine filters"]
</NEXT_ACTIONS>
"""

_TAG_ANSWER = re.compile(r"<ANSWER>(.*?)</ANSWER>", re.DOTALL | re.I)
_TAG_ARTIFACTS = re.compile(r"<ARTIFACTS>(.*?)</ARTIFACTS>", re.DOTALL | re.I)
_TAG_NEXT = re.compile(r"<NEXT_ACTIONS>(.*?)</NEXT_ACTIONS>", re.DOTALL | re.I)
_TAG_WAIT = re.compile(r"<WAIT_FOR>(.*?)</WAIT_FOR>", re.DOTALL | re.I)
_TOOL_LINE = re.compile(r"^tool\s+([A-Za-z0-9_.-]+)\s*(\{.*\})?\s*$", re.MULTILINE)


def _format_attachment(path: str) -> str:
    p = Path(path).expanduser().resolve()
    if not p.is_file():
        return f"Attachment missing: {path}"
    try:
        data = read_document_structured(str(p), max_chars=MAX_ATTACHMENT_CHARS)
        snippet = json.dumps(data, ensure_ascii=False)
    except DocumentError:
        try:
            snippet = p.read_text(encoding="utf-8", errors="replace")[:MAX_ATTACHMENT_CHARS]
        except OSError as exc:
            return f"Attachment unreadable ({p.name}): {exc}"
    if len(snippet) > MAX_ATTACHMENT_CHARS:
        snippet = snippet[: MAX_ATTACHMENT_CHARS - 1] + "…"
    return f"Attached file `{p.name}` ({p}):\n{sensitive_redact(snippet)}"


def _extract_tag_list(pattern: re.Pattern[str], text: str) -> list[str]:
    m = pattern.search(text or "")
    if not m:
        return []
    raw = m.group(1).strip()
    try:
        parsed = json.loads(raw)
        if isinstance(parsed, list):
            return [str(x).strip() for x in parsed if str(x).strip()]
    except ValueError:
        pass
    return [ln.strip("- •").strip() for ln in raw.splitlines() if ln.strip()]


def _parse_final_response(text: str, workspace: JobWorkspace) -> dict[str, Any]:
    ans_m = _TAG_ANSWER.search(text or "")
    answer = ans_m.group(1).strip() if ans_m else (text or "").strip()
    raw_artifacts = _extract_tag_list(_TAG_ARTIFACTS, text or "")
    next_actions = _extract_tag_list(_TAG_NEXT, text or "")

    resolved_artifacts: list[str] = []
    for item in raw_artifacts:
        cand = Path(item)
        if not cand.is_absolute():
            cand = (workspace.root / cand).resolve()
        if cand.is_file():
            resolved_artifacts.append(str(cand))
    if not resolved_artifacts and workspace.output_dir.is_dir():
        for child in sorted(workspace.output_dir.iterdir()):
            if child.is_file():
                resolved_artifacts.append(str(child.resolve()))

    wait_m = _TAG_WAIT.search(text or "")
    wait_for: Any = None
    if wait_m:
        raw_wait = wait_m.group(1).strip()
        try:
            wait_for = json.loads(raw_wait)
        except ValueError:
            wait_for = raw_wait

    return {
        "answer": answer,
        "artifacts": resolved_artifacts,
        "next_actions": next_actions,
        "waiting": wait_for,
    }


async def run_autonomous_job(
    goal: str,
    *,
    cfg: Config,
    attachments: list[str] | None = None,
    provider: Any = None,
    belt: ToolBelt | None = None,
    max_turns: int = MAX_TURNS,
) -> dict[str, Any]:
    """Execute an autonomous deliverable job inside an isolated ``JobWorkspace``."""
    clean_goal = " ".join((goal or "").split())
    if not clean_goal:
        raise ValueError("job goal cannot be empty")

    ws = JobWorkspace.create(cfg.data_dir, clean_goal)
    ws.log_event("job_started", clean_goal, attachments=list(attachments or []))
    ws.append_memory(f"Goal: {clean_goal}")

    shell = ShellTool(ws.root)
    files = FileTools(ws.root)
    used_belt = belt if belt is not None else ToolBelt.from_env()
    pipe: ToolPipeline = build_pipeline(
        used_belt,
        shell=shell,
        files=files,
        profile="power",
        confirmations=False,
    )

    if provider is None:
        spec = effective_provider(cfg) if is_blackout(cfg) else cfg.provider
        provider = get_provider(spec, cfg)

    tool_names = ", ".join(pipe.registry.names())
    attach_blocks = [_format_attachment(a) for a in (attachments or []) if str(a).strip()]
    user_prompt_parts = [
        f"Goal: {clean_goal}",
        f"Workspace root: {ws.root}",
        f"Available tools: {tool_names}",
    ]
    if attach_blocks:
        user_prompt_parts.append("\n\n".join(attach_blocks))

    transcript: list[str] = ["\n\n".join(user_prompt_parts)]
    final_text = ""

    try:
        for turn in range(1, max(1, max_turns) + 1):
            ws.log_step(turn, "turn started", status="active")
            prompt_text = "\n\n".join(transcript)
            reply_obj = await provider.complete(_SYSTEM_PROMPT, prompt_text)
            reply = str(getattr(reply_obj, "text", reply_obj) or "").strip()

            tool_matches = list(_TOOL_LINE.finditer(reply))
            if not tool_matches or _TAG_ANSWER.search(reply) or _TAG_WAIT.search(reply):
                final_text = reply
                ws.log_step(turn, "final response", status="completed")
                break

            async def _run_one(m: re.Match[str]) -> str:
                t_name = m.group(1).strip()
                raw_args = m.group(2) or "{}"
                try:
                    args = json.loads(raw_args)
                    if not isinstance(args, dict):
                        args = {}
                except ValueError:
                    args = {}
                try:
                    res = await pipe.execute(t_name, args, approved=True, source="autonomous_job")
                    out_str = res.output or "(ok)"
                    ws.log_event("tool_ok", t_name, ms=res.elapsed_ms)
                except Exception as exc:
                    out_str = f"tool_error: {exc}"
                    ws.log_event("tool_error", t_name, error=str(exc)[:240])
                return f"[{t_name} result]\n{out_str}"

            # Run tool calls in the same turn concurrently (Promise.allSettled style).
            tool_outputs = list(await asyncio.gather(*(_run_one(m) for m in tool_matches[:6])))

            transcript.append(f"Assistant:\n{reply}\n\n" + "\n\n".join(tool_outputs))
            ws.log_step(turn, "tool batch done", status="active", count=len(tool_outputs))
        else:
            final_text = final_text or "Reached maximum turns for this job."
    finally:
        await pipe.aclose()

    parsed = _parse_final_response(final_text, ws)
    report_lines = [
        f"# {clean_goal[:80]}",
        "",
        f"Asked: {clean_goal}",
        "",
        parsed["answer"],
    ]
    if parsed["artifacts"]:
        report_lines.extend(["", "## Files", *[f"- {a}" for a in parsed["artifacts"]]])
    final_status = "waiting" if parsed.get("waiting") else "completed"
    if parsed["artifacts"]:
        ws.append_memory("Artifacts: " + ", ".join(parsed["artifacts"]))
    ws.finalize(final_status, evidence=parsed["answer"][:200], report="\n".join(report_lines))
    ws.log_event("job_finished", final_status, artifacts=parsed["artifacts"])

    return {
        "job_id": ws.job_id,
        "title": clean_goal[:80],
        "status": final_status,
        "answer": parsed["answer"],
        "artifacts": parsed["artifacts"],
        "next_actions": parsed["next_actions"],
        "waiting": parsed.get("waiting"),
        "workspace": str(ws.root),
        "report": str(ws.report_path),
    }


def run_autonomous_job_sync(
    goal: str,
    *,
    cfg: Config,
    attachments: list[str] | None = None,
    provider: Any = None,
    belt: ToolBelt | None = None,
) -> dict[str, Any]:
    return asyncio.run(
        run_autonomous_job(
            goal,
            cfg=cfg,
            attachments=attachments,
            provider=provider,
            belt=belt,
        )
    )
