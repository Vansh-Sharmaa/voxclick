"""Read-only Memory & Privacy Center aggregation (`collect_report`).

Summarizes everything VoxClick knows, sends, and stores locally under
``cfg.data_dir`` without ever exposing API keys, env var values, bearer tokens,
or Credential Manager entries.
"""

from __future__ import annotations

import json
import platform
import time
import zipfile
from pathlib import Path
from typing import Any

from .activity import ActivityStore
from .app_notes import AppNotes
from .approvals import ApprovalStore
from .config import Config
from .mcp.client import MCPConnectionManager
from .memory import MemoryStore
from .redact import redact
from .schedules import ScheduleStore
from .shortcuts import ShortcutStore
from .skills import SkillStore
from .usage import UsageStore
from .workflows import WorkflowStore

LOCAL_DATA_FILES = (
    "memory.db",
    "schedules.json",
    "app-notes.json",
    "workflows.json",
    "shortcuts.json",
    "skills.json",
    "connections.json",
    "usage.jsonl",
    "approvals.json",
    "activity.jsonl",
)


def _safe_file_info(name: str, path: Path) -> dict[str, Any]:
    try:
        exists = path.exists()
        size = path.stat().st_size if exists and path.is_file() else 0
    except OSError:
        exists = False
        size = 0
    return {"name": name, "path": str(path), "exists": exists, "bytes": size}


def collect_report(cfg: Config) -> dict[str, Any]:
    """Build a read-only, secret-free privacy & local-data report."""
    data_dir = Path(cfg.data_dir)
    now = time.time()

    # 1. Memory
    facts: list[dict[str, Any]] = []
    proposals_count = 0
    quarantine_count = 0
    db_path = data_dir / "memory.db"
    if db_path.is_file():
        try:
            mem = MemoryStore(db_path)
            raw_facts = mem.list_facts(status="active", limit=200)
            for f in raw_facts:
                raw_text = str(f.get("content") or f.get("text") or "")
                facts.append(
                    {
                        "id": f.get("id"),
                        "text": redact(raw_text)[:300] if raw_text else "",
                        "source": str(f.get("source") or ""),
                    }
                )
            proposals_count = len(mem.list_facts(status="proposed", limit=500))
            quarantine_count = len(mem.list_facts(status="quarantined", limit=500))
        except Exception:
            pass

    # 2. App notes (never logged to activity; shown in Privacy Center)
    app_notes: dict[str, list[str]] = {}
    try:
        raw_notes = AppNotes.in_data_dir(data_dir).all()
        for app, lines in raw_notes.items():
            app_notes[str(app)] = [redact(str(ln))[:240] for ln in lines]
    except Exception:
        pass

    # 3. Routines
    routines_info = {"total": 0, "due": 0, "paused": 0, "failed": 0}
    try:
        routines = ScheduleStore(data_dir / "schedules.json").routines(include_done=True)
        routines_info["total"] = len(routines)
        routines_info["due"] = sum(1 for r in routines if not r.done and not r.paused and r.due_at <= now)
        routines_info["paused"] = sum(1 for r in routines if r.paused)
        routines_info["failed"] = sum(1 for r in routines if r.last_status == "failed")
    except Exception:
        pass

    # 4. Skills
    skills_info = {"workflows": 0, "shortcuts": 0, "installed": 0}
    try:
        skills_info["workflows"] = len(WorkflowStore(data_dir).list())
    except Exception:
        pass
    try:
        skills_info["shortcuts"] = len(ShortcutStore(data_dir).list())
    except Exception:
        pass
    try:
        skills_info["installed"] = len(SkillStore(data_dir).list())
    except Exception:
        pass

    # 5. MCP Connections (metadata only — NEVER env values, tokens, or command secrets)
    mcp_servers: list[dict[str, Any]] = []
    try:
        for srv in MCPConnectionManager(data_dir).list_servers():
            mcp_servers.append(
                {
                    "name": srv.name,
                    "transport": srv.transport,
                    "enabled": srv.enabled,
                    "tool_count": len(srv.allowed_tools),
                }
            )
    except Exception:
        pass

    # 6. Usage, Activity, Approvals
    usage_total: dict[str, Any] = {}
    try:
        usage_total = UsageStore(data_dir).summary().get("total") or {}
    except Exception:
        pass
    activity_count = 0
    try:
        activity_count = ActivityStore(data_dir).count()
    except Exception:
        pass
    approvals_count = 0
    try:
        approvals_count = len(ApprovalStore(data_dir).list())
    except Exception:
        pass

    # 7. Destinations & blackout state
    from .blackout import get_blackout_status

    blackout_status = get_blackout_status(cfg)
    destinations = {
        "provider": cfg.provider,
        "decider": cfg.decider,
        "fallback_providers": list(getattr(cfg, "fallback_providers", []) or []),
        "offline_provider": getattr(cfg, "offline_provider", "") or "",
        "lite_mode": bool(getattr(cfg, "lite_mode", False)),
        "blackout": bool(blackout_status.get("enabled", False)),
        "app_notes": bool(getattr(cfg, "app_notes", True)),
        "approval_mode": getattr(cfg, "approval_mode", "smart"),
    }

    # 8. Local paths
    paths = [{"name": "data_dir", "path": str(data_dir), "exists": data_dir.exists(), "bytes": 0}]
    for fname in LOCAL_DATA_FILES:
        paths.append(_safe_file_info(fname, data_dir / fname))

    return {
        "memory": {
            "active_count": len(facts),
            "facts": facts,
            "proposals_count": proposals_count,
            "quarantine_count": quarantine_count,
        },
        "blackout": blackout_status,
        "app_notes": app_notes,
        "routines": routines_info,
        "skills": skills_info,
        "mcp_servers": mcp_servers,
        "usage": usage_total,
        "activity_count": activity_count,
        "approvals_count": approvals_count,
        "destinations": destinations,
        "local_paths": paths,
    }


def export_support_bundle(cfg: Config, dest_zip: str | Path) -> Path:
    """Export a secret-redacted diagnostic support zip (privacy report, system info, redacted logs)."""
    out_path = Path(dest_zip)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    report = collect_report(cfg)
    sys_info = {
        "os": platform.platform(),
        "python": platform.python_version(),
        "provider": cfg.provider,
        "stt": cfg.stt,
    }
    log_chunks: list[str] = []
    logs_dir = Path(cfg.data_dir) / "logs"
    if logs_dir.is_dir():
        for log_file in sorted(logs_dir.glob("*.log"))[-3:]:
            try:
                lines = log_file.read_text(encoding="utf-8", errors="replace").splitlines()[-200:]
                log_chunks.append(f"=== {log_file.name} ===\n" + "\n".join(redact(ln) for ln in lines))
            except OSError:
                continue

    with zipfile.ZipFile(out_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("privacy_report.json", json.dumps(report, indent=2, ensure_ascii=False))
        zf.writestr("system_info.json", json.dumps(sys_info, indent=2, ensure_ascii=False))
        zf.writestr("logs_redacted.txt", "\n\n".join(log_chunks) if log_chunks else "(no logs)")
    return out_path
