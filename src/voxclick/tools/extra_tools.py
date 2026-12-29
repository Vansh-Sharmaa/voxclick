"""Additional power-profile tools: documents, PC care, 3D stage, webcam health."""

from __future__ import annotations

from typing import Any

from .registry import ToolContext, ToolSpec

_SCHEMA_OBJ = {"type": "object", "properties": {}, "additionalProperties": False}


def extra_specs() -> list[ToolSpec]:
    async def read_document(args: dict[str, Any], ctx: ToolContext) -> str:
        from ..documents import read

        path = str(args.get("path") or "")
        if not path:
            return "read_document needs a path"
        data = read(path)
        return (
            f"{data['title']} ({data['type']}, {data['items']} items, {data['chars']} chars"
            + (", truncated" if data["truncated"] else "")
            + "):\n"
            + data["text"]
        )

    async def pc_care(args: dict[str, Any], ctx: ToolContext) -> str:
        from ..pc_care import diagnose

        result = diagnose(str(args.get("question") or ""))
        snap = result["health"]
        parts = [f"OS: {snap['os']}"]
        for drive, info in snap["disks"].items():
            parts.append(f"Disk {drive}: {info['free_gb']} GB free of {info['total_gb']} GB ({info['used_pct']}% used)")
        if snap["memory"]:
            m = snap["memory"]
            parts.append(f"Memory: {m['free_gb']} GB free of {m['total_gb']} GB ({m['used_pct']}% used)")
        if snap["top_processes"]:
            top = ", ".join(f"{p['name']} {p['mem_mb']} MB" for p in snap["top_processes"])
            parts.append("Top processes: " + top)
        if result["links"]:
            parts.append("Settings links: " + ", ".join(f"{l['title']} = {l['uri']}" for l in result["links"]))
        return "\n".join(parts)

    async def explain3d(args: dict[str, Any], ctx: ToolContext) -> str:
        from .. import explain3d

        text = str(args.get("text") or "")
        hit = explain3d.resolve(text)
        model = str(args.get("model") or (hit["model"] if hit else "cube"))
        title = str(args.get("title") or (hit["title"] if hit else ""))
        url = explain3d.serve_url(model, title=title)
        return f"3D explainer stage opened for {model}: {url}"

    async def webcam_health(args: dict[str, Any], ctx: ToolContext) -> str:
        from ..webcam import health

        h = health(int(args.get("index") or 0))
        if not h["ok"]:
            return f"webcam unavailable: {h['error']}"
        return f"webcam ready: {h['width']}x{h['height']} ({h['bytes']} bytes, in memory only)"

    return [
        ToolSpec(
            "read_document",
            "Read a whole PDF, Word, Excel, PowerPoint, CSV, JSON or Markdown file (redacted, capped).",
            {
                "type": "object",
                "properties": {"path": {"type": "string"}},
                "required": ["path"],
                "additionalProperties": False,
            },
            read_document,
            untrusted=True,
        ),
        ToolSpec(
            "pc_care",
            "Read-only PC health: disk, memory, top processes and Windows Settings deep links.",
            {"type": "object", "properties": {"question": {"type": "string"}}, "additionalProperties": False},
            pc_care,
            untrusted=True,
        ),
        ToolSpec(
            "explain3d",
            "Open the bundled 3D explainer stage for a spoken 3D model (cube, sphere, torus, pyramid, DNA helix, orrery, globe, gears, wave, chart).",
            {"type": "object", "properties": {"text": {"type": "string"}, "model": {"type": "string"}, "title": {"type": "string"}}, "additionalProperties": False},
            explain3d,
        ),
        ToolSpec("webcam_health", "Check whether one in-memory webcam frame can be captured.", _SCHEMA_OBJ, webcam_health),
    ]
