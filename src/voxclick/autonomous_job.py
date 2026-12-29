"""Universal autonomous deliverable job runner for VoxClick.

Runs multi-step research, scripting, and file-generation tasks inside an
isolated ``JobWorkspace`` (``output/``, ``tmp/``, ``report.md``, ``WORK.md``)
using the native tool-calling agent loop (``agent/loop.py``) with power tools
(``shell``, ``read_file``, ``write_file``, ``edit_file``, ``list_files``,
``web_search``, ``fetch_url``, ``docs_ask``) and optional attached documents.

Returns a structured ResultCard payload (``answer``, ``artifacts``,
``next_actions``, ``workspace``) so the GUI can display clickable deliverables
directly in ``WorkspaceWindow`` / ``DocumentViewerPanel``.
"""

from __future__ import annotations

import asyncio
from typing import Any, Callable

from .agent.events import EventEmitter
from .agent.loop import (
    AGENT_SYSTEM_PROMPT,
    MAX_ATTACHMENT_CHARS,
    MAX_STEPS,
    parse_final_response,
    run_agent_job,
)
from .blackout import effective_provider, is_blackout
from .config import Config
from .job_session import JobSession
from .job_workspace import JobWorkspace
from .providers import get_provider
from .tools import ToolBelt
from .tools.files import FileTools
from .tools.pipeline import build_pipeline
from .tools.shell import ShellTool

MAX_TURNS = 10

__all__ = [
    "MAX_ATTACHMENT_CHARS",
    "MAX_TURNS",
    "AGENT_SYSTEM_PROMPT",
    "run_autonomous_job",
    "run_autonomous_job_sync",
    "parse_final_response",
]


async def run_autonomous_job(
    goal: str,
    *,
    cfg: Config,
    attachments: list[str] | None = None,
    provider: Any = None,
    belt: ToolBelt | None = None,
    max_turns: int = MAX_TURNS,
    emitter: EventEmitter | None = None,
    on_delta: Callable[[str], None] | None = None,
    resume_job_id: str | None = None,
    cancel_event: asyncio.Event | None = None,
    max_seconds: float = 240.0,
) -> dict[str, Any]:
    """Execute an autonomous deliverable job inside an isolated ``JobWorkspace``."""
    clean_goal = " ".join((goal or "").split())
    resume_messages = None
    if resume_job_id:
        ws = JobWorkspace.open(cfg.data_dir, resume_job_id)
        if ws is None:
            raise ValueError(f"job workspace not found: {resume_job_id}")
        resume_messages = JobSession(ws).load_messages()
        from .result_protocol import clear_waiting, waiting as pending_wait

        if pending_wait(ws) is not None:
            clear_waiting(ws)
            ws.update_status("active", "resumed manually")
        if not clean_goal:
            clean_goal = ws.objective or ws.root.name
    else:
        if not clean_goal:
            raise ValueError("job goal cannot be empty")
        ws = JobWorkspace.create(cfg.data_dir, clean_goal)
        ws.append_memory(f"Goal: {clean_goal}")

    shell = ShellTool(ws.root)
    files = FileTools(ws.root)
    used_belt = belt if belt is not None else ToolBelt.from_env()
    pipe = build_pipeline(
        used_belt,
        shell=shell,
        files=files,
        profile="power",
        confirmations=False,
    )

    fallback_providers = None
    if provider is None:
        from .agent.model_router import instantiate_candidates

        candidates, error = instantiate_candidates(cfg, "job")
        if not candidates:
            spec = effective_provider(cfg) if is_blackout(cfg) else cfg.provider
            provider = get_provider(spec, cfg)
        else:
            provider = candidates[0]["provider"]
            fallback_providers = [item["provider"] for item in candidates[1:]]

    try:
        return await run_agent_job(
            clean_goal,
            cfg=cfg,
            ws=ws,
            pipeline=pipe,
            provider=provider,
            attachments=attachments,
            emitter=emitter,
            on_delta=on_delta,
            max_steps=max(1, int(max_turns or MAX_STEPS)),
            max_seconds=max_seconds,
            cancel_event=cancel_event,
            resume_messages=resume_messages,
            fallback_providers=fallback_providers,
        )
    finally:
        await pipe.aclose()


def run_autonomous_job_sync(
    goal: str,
    *,
    cfg: Config,
    attachments: list[str] | None = None,
    provider: Any = None,
    belt: ToolBelt | None = None,
    emitter: EventEmitter | None = None,
    on_delta: Callable[[str], None] | None = None,
    resume_job_id: str | None = None,
    max_turns: int = MAX_TURNS,
) -> dict[str, Any]:
    return asyncio.run(
        run_autonomous_job(
            goal,
            cfg=cfg,
            attachments=attachments,
            provider=provider,
            belt=belt,
            max_turns=max_turns,
            emitter=emitter,
            on_delta=on_delta,
            resume_job_id=resume_job_id,
        )
    )
