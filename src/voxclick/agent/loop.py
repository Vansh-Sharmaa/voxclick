"""Native tool-calling agent loop.

Runs one autonomous job inside a durable ``JobWorkspace``: streams model
deltas as events, executes tool calls (in parallel when safe) through the
existing approval/blackout/redaction ``ToolPipeline``, checkpoints the
conversation after every step, guards against repeated identical calls, and
finalizes through the ``<ANSWER>/<ARTIFACTS>/<NEXT_ACTIONS>/<WAIT_FOR>``
result contract.
"""

from __future__ import annotations

import asyncio
import json
import re
import time
from pathlib import Path
from typing import Any, Callable, Sequence

from ..config import Config
from ..documents import DocumentError, read_document_structured
from ..job_session import JobSession
from ..job_workspace import JobWorkspace
from ..redact import sensitive_redact
from ..tools.pipeline import ToolPipeline
from ..types import ToolSpec
from .events import EventEmitter
from .llm import LLMMessage, ToolCall, complete_turn
from .verify import verification_summary, verify_artifacts

MAX_ATTACHMENT_CHARS = 16000
MAX_STEPS = 12
MAX_PARALLEL_TOOLS = 6
MAX_TOOL_OUTPUT_CHARS = 6000

AGENT_SYSTEM_PROMPT = """You are VoxClick's autonomous background worker on Windows (PowerShell).
You are working inside an isolated job workspace:
- Write final deliverables (Excel .xlsx, PDF, CSV, HTML, Markdown, reports) into `output/`.
- Put temporary scripts or scratch data into `tmp/`.
- Never invent facts, links, or numbers: use `web_search` / `fetch_url` or read attached files.

Call the provided tools through function calling when available. If a tool call
must be written as text, emit ONE line:
tool <tool_name> {"arg": "value"}

After a tool runs, you will receive its output.
If the task has multiple steps, you may emit a short plan before acting:
<PLAN>
["Gather inputs", "Produce deliverable", "Verify output"]
</PLAN>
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
_TAG_PLAN = re.compile(r"<PLAN>(.*?)</PLAN>", re.DOTALL | re.I)


class LoopGuard:
    """Stops the model from repeating the exact same tool call forever."""

    def __init__(self, max_repeats: int = 3) -> None:
        self.max_repeats = max(1, int(max_repeats))
        self._seen: dict[str, int] = {}

    def check(self, name: str, arguments: dict[str, Any] | None) -> str | None:
        signature = name + ":" + json.dumps(arguments or {}, sort_keys=True, ensure_ascii=False, default=str)
        count = self._seen.get(signature, 0)
        if count >= self.max_repeats:
            return (
                f"LoopGuard: {name} was already called with identical arguments "
                f"{count} times; change the approach or finish."
            )
        self._seen[signature] = count + 1
        return None


def _truncate(text: str, limit: int) -> str:
    if len(text) <= limit:
        return text
    return text[: limit - 1] + "…"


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
    match = pattern.search(text or "")
    if not match:
        return []
    raw = match.group(1).strip()
    try:
        parsed = json.loads(raw)
        if isinstance(parsed, list):
            return [str(x).strip() for x in parsed if str(x).strip()]
    except ValueError:
        pass
    return [line.strip("- •").strip() for line in raw.splitlines() if line.strip()]


def parse_final_response(text: str, workspace: JobWorkspace) -> dict[str, Any]:
    ans_match = _TAG_ANSWER.search(text or "")
    answer = ans_match.group(1).strip() if ans_match else (text or "").strip()
    raw_artifacts = _extract_tag_list(_TAG_ARTIFACTS, text or "")
    next_actions = _extract_tag_list(_TAG_NEXT, text or "")

    resolved_artifacts: list[str] = []
    missing_artifacts: list[str] = []
    for item in raw_artifacts:
        cand = Path(item).expanduser()
        if not cand.is_absolute():
            cand = (workspace.root / cand).resolve()
            if not cand.is_file():
                alt = (workspace.output_dir / item).resolve()
                if alt.is_file():
                    cand = alt
        if cand.is_file():
            resolved_artifacts.append(str(cand))
        else:
            missing_artifacts.append(item)
    if not resolved_artifacts and workspace.output_dir.is_dir():
        for child in sorted(workspace.output_dir.iterdir()):
            if child.is_file():
                resolved_artifacts.append(str(child.resolve()))

    wait_match = _TAG_WAIT.search(text or "")
    wait_for: Any = None
    if wait_match:
        raw_wait = wait_match.group(1).strip()
        try:
            wait_for = json.loads(raw_wait)
        except ValueError:
            wait_for = raw_wait

    return {
        "answer": answer,
        "artifacts": resolved_artifacts,
        "declared_artifacts": raw_artifacts,
        "missing_artifacts": [] if resolved_artifacts else missing_artifacts,
        "next_actions": next_actions,
        "waiting": wait_for,
    }


def _tool_summary(name: str, args: dict[str, Any] | None) -> str:
    if not isinstance(args, dict) or not args:
        return name
    for key in ("path", "url", "query", "command", "topic", "location", "channel", "goal", "prompt"):
        value = args.get(key)
        if isinstance(value, str) and value.strip():
            return _truncate(f"{name} {value.strip()}", 80)
    first = next(iter(args.values()))
    if isinstance(first, str) and first.strip():
        return _truncate(f"{name} {first.strip()}", 80)
    return name


def _spec_parallel_safe(pipeline: ToolPipeline, name: str) -> bool:
    spec = pipeline.registry.get(name)
    return bool(spec is not None and spec.parallel_safe and not spec.mutating)


def _result_artifacts(data: Any) -> list[str]:
    if not isinstance(data, dict):
        return []
    items = data.get("artifacts")
    if isinstance(items, list):
        return [str(item) for item in items if str(item).strip()]
    if data.get("ok") and data.get("path"):
        return [str(data["path"])]
    return []


async def _run_tool(
    tc: ToolCall,
    *,
    pipeline: ToolPipeline,
    session: JobSession,
    guard: LoopGuard,
) -> str:
    summary = _tool_summary(tc.name, tc.arguments)
    session.tool_event(tc.id, tc.name, "running", summary=summary, args=tc.arguments)
    guard_error = guard.check(tc.name, tc.arguments)
    if guard_error:
        session.tool_event(tc.id, tc.name, "error", summary=summary, error=guard_error, duration=0)
        return f"[{tc.name} result]\ntool_error: {guard_error}"
    started = time.monotonic()
    try:
        res = await pipeline.execute(tc.name, tc.arguments, approved=True, source="autonomous_job")
        output = res.output or "(ok)"
        duration = res.elapsed_ms if res.elapsed_ms is not None else int((time.monotonic() - started) * 1000)
        session.tool_event(
            tc.id,
            tc.name,
            "success",
            summary=summary,
            result=_truncate(output, 2000),
            duration=duration,
        )
        for raw_path in _result_artifacts(res.data):
            artifact_path = Path(raw_path).expanduser()
            if not artifact_path.is_absolute():
                artifact_path = (session.ws.root / artifact_path).resolve()
            if artifact_path.exists():
                session.emitter.emit(
                    "artifact",
                    path=str(artifact_path),
                    kind=artifact_path.suffix.lstrip(".").lower(),
                    title=artifact_path.name,
                )
        if isinstance(res.data, dict) and isinstance(res.data.get("waiting"), dict):
            session.waiting_request = dict(res.data["waiting"])
            session.emitter.emit(
                "phase",
                phase=f"Waiting for you: {session.waiting_request.get('step', '')}",
                done=False,
            )
        return f"[{tc.name} result]\n{_truncate(output, MAX_TOOL_OUTPUT_CHARS)}"
    except Exception as exc:
        error = str(exc)[:400]
        duration = int((time.monotonic() - started) * 1000)
        session.tool_event(tc.id, tc.name, "error", summary=summary, error=error, duration=duration)
        return f"[{tc.name} result]\ntool_error: {error}"


async def _execute_tool_calls(
    calls: Sequence[ToolCall],
    *,
    pipeline: ToolPipeline,
    session: JobSession,
    guard: LoopGuard,
) -> list[tuple[ToolCall, str]]:
    """Run safe tool calls concurrently in order-preserving batches."""
    results: list[tuple[ToolCall, str]] = []
    batch: list[ToolCall] = []

    async def flush() -> None:
        nonlocal batch
        if not batch:
            return
        chunk = batch
        batch = []
        outputs = await asyncio.gather(
            *(_run_tool(tc, pipeline=pipeline, session=session, guard=guard) for tc in chunk)
        )
        results.extend(zip(chunk, outputs))

    for tc in calls:
        if _spec_parallel_safe(pipeline, tc.name):
            batch.append(tc)
            if len(batch) >= MAX_PARALLEL_TOOLS:
                await flush()
        else:
            await flush()
            results.append((tc, await _run_tool(tc, pipeline=pipeline, session=session, guard=guard)))
    await flush()
    return results


def _remember_lesson(cfg: Config, *, trigger: str, fix: str, app: str = "autonomous_job") -> None:
    try:
        from ..memory import MemoryStore
        from ..reflection import Lesson, store_lesson

        store = MemoryStore(Path(cfg.data_dir) / "memory.db")
        try:
            store_lesson(store, Lesson(app=app, trigger=trigger, fix=fix, confidence=0.7))
        finally:
            store.close()
    except Exception:
        pass


def _lesson_hints(cfg: Config, *, limit: int = 5) -> str:
    try:
        db = Path(cfg.data_dir) / "memory.db"
        if not db.is_file():
            return ""
        from ..memory import MemoryStore
        from ..reflection import lessons_hint

        store = MemoryStore(db)
        try:
            return lessons_hint(store, app="autonomous_job", limit=limit)
        finally:
            store.close()
    except Exception:
        return ""


def _provider_model_ref(provider: Any) -> str:
    name = str(getattr(provider, "name", "") or "")
    vendor = str(getattr(provider, "vendor", "") or "")
    model = str(getattr(provider, "model", "") or "")
    if vendor and model:
        return f"{vendor}:{model}"
    return name or model


def _consume_steer_notes(root: Path) -> list[str]:
    """Read and clear mid-run steering notes queued by the desktop host."""
    path = root / ".clicky" / "steer.jsonl"
    if not path.exists():
        return []
    tmp = path.with_name(f"steer.{time.time_ns()}.tmp")
    try:
        path.replace(tmp)
    except OSError:
        return []
    notes: list[str] = []
    try:
        raw = tmp.read_text(encoding="utf-8", errors="replace")
    except OSError:
        raw = ""
    finally:
        try:
            tmp.unlink()
        except OSError:
            pass
    for line in raw.splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            obj = json.loads(line)
        except Exception:
            notes.append(line[:500])
            continue
        if isinstance(obj, dict):
            text = str(obj.get("text") or "").strip()
            if text:
                notes.append(text[:500])
    return notes


async def run_agent_job(
    goal: str,
    *,
    cfg: Config,
    ws: JobWorkspace,
    pipeline: ToolPipeline,
    provider: Any,
    attachments: list[str] | None = None,
    emitter: EventEmitter | None = None,
    on_delta: Callable[[str], None] | None = None,
    session: JobSession | None = None,
    max_steps: int = MAX_STEPS,
    max_seconds: float = 240.0,
    cancel_event: asyncio.Event | None = None,
    resume_messages: list[LLMMessage] | None = None,
    verify: bool = True,
    max_verify_retries: int = 1,
    max_cost_usd: float | None = None,
    fallback_providers: Sequence[Any] | None = None,
) -> dict[str, Any]:
    """Execute a job turn loop and return the ResultCard payload."""
    clean_goal = " ".join((goal or "").split()) or ws.objective
    title = clean_goal[:80]
    sess = session or JobSession(ws, emitter=emitter, max_steps=max_steps)
    subagents = getattr(pipeline, "subagents", None)
    if subagents is not None and getattr(subagents, "emitter", None) is None:
        subagents.emitter = sess.emitter
    sess.start(title, attachments=list(attachments or []))

    provider_tools = [
        ToolSpec(
            name=entry["function"]["name"],
            description=entry["function"].get("description") or "",
            parameters=entry["function"].get("parameters") or {},
        )
        for entry in pipeline.registry.specs()
    ]

    if resume_messages:
        messages = list(resume_messages)
    else:
        tool_names = ", ".join(pipeline.registry.names())
        raw_parts = [
            f"Goal: {clean_goal}",
            f"Workspace root: {ws.root}",
            f"Available tools: {tool_names}",
        ]
        attach_blocks = [_format_attachment(a) for a in (attachments or []) if str(a).strip()]
        if attach_blocks:
            raw_parts.append("\n\n".join(attach_blocks))
        hints = _lesson_hints(cfg)
        if hints:
            raw_parts.append(hints)
        messages = [LLMMessage(role="user", content="\n\n".join(raw_parts))]

    guard = LoopGuard()
    input_tokens = 0
    output_tokens = 0
    final_text = ""
    step = 0
    cancelled = False
    verify_retries_used = 0
    final_verification: dict[str, Any] | None = None
    budget_usd = float(max_cost_usd) if max_cost_usd is not None else float(getattr(cfg, "cost_budget_usd", 0.0) or 0.0)
    cost_usd = 0.0
    cost_known = False
    fallbacks = list(fallback_providers or [])
    deadline = time.monotonic() + max(1.0, max_seconds)

    try:
        for step in range(1, max(1, int(max_steps)) + 1):
            if cancel_event is not None and cancel_event.is_set():
                cancelled = True
                final_text = "Job cancelled."
                break
            if time.monotonic() > deadline:
                final_text = "Job timed out."
                break

            steer_notes = _consume_steer_notes(ws.root)
            if steer_notes:
                messages.append(
                    LLMMessage(
                        role="user",
                        content="User steering note (apply to the remaining work):\n- "
                        + "\n- ".join(steer_notes),
                    )
                )
                sess.emitter.emit("phase", phase="Applying user steer…", done=False)

            sess.begin_step(step, f"Step {step}")
            sess.emitter.emit("phase", phase=f"Thinking (step {step})…", done=False)
            while True:
                try:
                    turn = await complete_turn(
                        provider,
                        AGENT_SYSTEM_PROMPT,
                        messages,
                        tools=provider_tools,
                        on_delta=on_delta,
                        max_tokens=1200,
                    )
                    break
                except asyncio.CancelledError:
                    raise
                except Exception as exc:
                    if not fallbacks:
                        raise
                    provider = fallbacks.pop(0)
                    next_name = getattr(provider, "name", type(provider).__name__)
                    sess.emitter.emit(
                        "phase",
                        phase=f"Provider error ({type(exc).__name__}); falling back to {next_name}…",
                        done=False,
                    )
            turn_in = int(turn.input_tokens or 0)
            turn_out = int(turn.output_tokens or 0)
            input_tokens += turn_in
            output_tokens += turn_out
            try:
                from ..usage import estimate_cost

                turn_cost = estimate_cost(_provider_model_ref(provider), turn_in, turn_out)
                if turn_cost is not None:
                    cost_usd += float(turn_cost)
                    cost_known = True
            except Exception:
                pass
            messages.append(
                LLMMessage(
                    role="assistant",
                    content=turn.text,
                    tool_calls=list(turn.tool_calls),
                )
            )
            if budget_usd > 0 and cost_known and cost_usd > budget_usd:
                final_text = (
                    f"Cost budget reached (${cost_usd:.4f} > ${budget_usd:.4f}). "
                    "Stopping job before running more steps."
                )
                ws.log_step(step, "cost budget reached", status="cancelled", cost_usd=round(cost_usd, 6))
                cancelled = True
                break

            if not sess.plan_steps:
                planned = _extract_tag_list(_TAG_PLAN, turn.text or "")
                if planned:
                    sess.plan(planned[:8])

            if not turn.tool_calls:
                candidate = parse_final_response(turn.text, ws)
                if verify:
                    ver = verify_artifacts(
                        ws.root,
                        candidate["artifacts"],
                        missing=candidate.get("missing_artifacts") or [],
                    )
                    if not ver["ok"] and verify_retries_used < max(0, int(max_verify_retries)) and step < max_steps:
                        verify_retries_used += 1
                        sess.emitter.emit(
                            "verification",
                            ok=False,
                            attempt=verify_retries_used,
                            issues=list(ver["issues"]),
                            checked=len(ver["checked"]),
                            summary=verification_summary(ver),
                        )
                        feedback = (
                            "Artifact verification failed before finishing:\n"
                            + "\n".join(f"- {issue}" for issue in ver["issues"][:8])
                            + "\nFix or regenerate the missing/invalid output files inside output/ "
                            "and reply again with the same <ANSWER> and <ARTIFACTS> tags."
                        )
                        messages.append(LLMMessage(role="user", content=feedback))
                        sess.checkpoint(messages)
                        ws.log_step(step, "verification retry", status="active", issues=ver["issues"][:5])
                        continue
                    final_verification = ver
                    sess.emitter.emit(
                        "verification",
                        ok=ver["ok"],
                        attempt=verify_retries_used,
                        issues=list(ver["issues"]),
                        checked=len(ver["checked"]),
                        summary=verification_summary(ver),
                    )
                final_text = turn.text
                ws.log_step(step, "final response", status="completed")
                break

            sess.emitter.emit(
                "phase", phase=f"Running {len(turn.tool_calls)} tool(s)…", done=False
            )
            tool_results = await _execute_tool_calls(
                turn.tool_calls, pipeline=pipeline, session=sess, guard=guard
            )
            for tc, output in tool_results:
                messages.append(
                    LLMMessage(
                        role="tool",
                        content=output,
                        tool_call_id=tc.id,
                        name=tc.name,
                    )
                )
            sess.checkpoint(messages)
            if sess.waiting_request is not None:
                final_text = f"Waiting for user: {sess.waiting_request.get('step', '')}"
                ws.log_step(step, "waiting for user", status="waiting")
                break
            ws.log_step(step, "tool batch done", status="active", count=len(tool_results))
        else:
            final_text = "Reached maximum steps for this job."
    except asyncio.CancelledError:
        sess.fail("Job cancelled.")
        raise
    except Exception as exc:
        sess.fail(f"{type(exc).__name__}: {exc}")
        try:
            ws.finalize("failed", evidence=str(exc)[:200])
        except Exception:
            pass
        _remember_lesson(
            cfg,
            trigger=f"autonomous job raised {type(exc).__name__} while completing goal '{title[:80]}'",
            fix=f"handle error ({str(exc)[:100]}) and retry with smaller verified steps",
        )
        raise

    sess.emitter.emit(
        "model",
        provider=getattr(provider, "name", type(provider).__name__),
        input_tokens=input_tokens,
        output_tokens=output_tokens,
    )

    parsed = parse_final_response(final_text, ws)
    if verify:
        verification = verify_artifacts(
            ws.root,
            parsed["artifacts"],
            missing=parsed.get("missing_artifacts") or [],
        )
        if final_verification is None:
            sess.emitter.emit(
                "verification",
                ok=verification["ok"],
                attempt=verify_retries_used,
                issues=list(verification["issues"]),
                checked=len(verification["checked"]),
                summary=verification_summary(verification),
            )
    else:
        verification = {"ok": True, "checked": [], "issues": [], "skipped": True}
    if not verification["ok"]:
        _remember_lesson(
            cfg,
            trigger=f"artifact verification failed for goal '{title[:80]}'",
            fix="verify deliverables with spreadsheet/PDF/image readers before finishing; "
            f"issues: {'; '.join(verification['issues'][:2])[:160]}",
        )
    report_lines = [
        f"# {title}",
        "",
        f"Asked: {clean_goal}",
        "",
        parsed["answer"],
    ]
    if parsed["artifacts"]:
        report_lines.extend(["", "## Files", *[f"- {a}" for a in parsed["artifacts"]]])
    if verification["checked"] or verification["issues"]:
        report_lines.extend(["", "## Verification", *(
            [f"- {verification_summary(verification)}"]
            + [f"- Issue: {issue}" for issue in verification["issues"]]
        )])
    waiting = parsed.get("waiting")
    tool_wait = getattr(sess, "waiting_request", None)
    if waiting is None and isinstance(tool_wait, dict) and str(tool_wait.get("step") or "").strip():
        waiting = tool_wait
    if waiting is not None:
        final_status = "waiting"
    elif cancelled:
        final_status = "cancelled"
    else:
        final_status = "completed"
    if parsed["artifacts"]:
        ws.append_memory("Artifacts: " + ", ".join(parsed["artifacts"]))
    if waiting is not None and isinstance(waiting, dict):
        from ..result_protocol import record_wait

        try:
            waiting = record_wait(ws, waiting)
        except ValueError:
            waiting = None
            if final_status == "waiting":
                final_status = "completed"
    ws.finalize(final_status, evidence=parsed["answer"][:200], report="\n".join(report_lines))
    ws.log_event("job_finished", final_status, artifacts=parsed["artifacts"])
    sess.checkpoint(messages, extra={"status": final_status})

    result = {
        "job_id": ws.job_id,
        "title": title,
        "status": final_status,
        "answer": parsed["answer"],
        "artifacts": parsed["artifacts"],
        "next_actions": parsed["next_actions"],
        "waiting": waiting,
        "workspace": str(ws.root),
        "report": str(ws.report_path),
        "steps": step,
        "verification": verification,
        "cost_usd": round(cost_usd, 6) if cost_known else None,
        "usage": {"input_tokens": input_tokens, "output_tokens": output_tokens},
    }
    sess.finish(result, waiting=waiting)
    return result
