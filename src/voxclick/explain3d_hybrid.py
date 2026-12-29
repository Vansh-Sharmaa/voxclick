"""Hybrid 3D Explainer router: automatic selection between the fast pre-loaded
stage (``explain3d.py``) and full LLM-generated Three.js scenes.

Automatically picks ``"stage"`` (sub-second, works offline/blackout, zero
external deps) or ``"threejs"`` (custom/DSA/algorithmic/imaginary 3D models)
based on the user's question and active provider/privacy settings.
"""

from __future__ import annotations

import hashlib
import json
import re
import shutil
import subprocess
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from .blackout import is_blackout
from .local_mode import is_local

MODE_STAGE = "stage"
MODE_THREEJS = "threejs"
MODE_MANIM = "manim"

_COMPLEX_3D_RE = re.compile(
    r"\b(?:"
    r"binary\s+(?:tree|search\s+tree)|bst|avl|red[- ]black\s+tree|b[- ]tree|trie"
    r"|linked\s+list|doubly\s+linked|stack|queue|heap|priority\s+queue|hash\s+table"
    r"|graph|dijkstra|bfs|dfs|a\*|shortest\s+path|topological\s+sort"
    r"|quicksort|quick\s+sort|mergesort|merge\s+sort|heapsort|bubble\s+sort|sorting\s+algorithm"
    r"|data\s+structure|algorithm|recursion|dynamic\s+programming"
    r"|neural\s+network|transformer|attention\s+mechanism|backpropagation|gradient\s+descent"
    r"|blockchain|merkle\s+tree|cpu\s+pipeline|cache\s+hierarchy|memory\s+layout"
    r"|molecular|molecule|crystal\s+lattice|protein\s+folding|quantum\s+circuit"
    r"|custom\s+3d|three\.?js|interactive\s+3d|imaginary\s+3d|3d\s+simulation"
    r")\b",
    re.IGNORECASE,
)

_FORBIDDEN_JS_RE = re.compile(
    r"\b(?:eval|Function|fetch|XMLHttpRequest|WebSocket|localStorage|sessionStorage|indexedDB|document\.cookie)\b"
)

THREEJS_SYSTEM_PROMPT = """You are VoxClick's interactive 3D study visualizer.
Generate a self-contained Three.js scene function body that explains the user's concept clearly in 3D.

Return ONLY a JSON object with:
- "title": short 2-6 word title
- "say": 1-2 short spoken sentences explaining the 3D visualization
- "code": JavaScript code that receives `(THREE, scene, camera, renderer, controls, setCaption)` and builds + animates the 3D model.

Rules for "code":
1. Use standard `THREE.*` classes (`BoxGeometry`, `SphereGeometry`, `CylinderGeometry`, `TorusGeometry`, `Line`, `MeshStandardMaterial`, `Group`, `Vector3`, `Raycaster`, etc.).
2. Add ambient + directional lighting.
3. Attach `mesh.userData = { name: "...", explanation: "..." }` to key parts so clicking them shows their explanation via `setCaption(name, explanation)`.
4. Animate smoothly with `window.__voxTick = (dt) => { ... }` (called every frame).
5. Keep code concise (under 140 lines), clean, and free of network calls (`fetch`, `eval`, etc. are forbidden).
"""


@dataclass(frozen=True)
class StageRoute:
    mode: str  # "stage" | "threejs"
    reason: str


def choose_stage_mode(
    question: str,
    *,
    cfg: Any = None,
    has_worked_lesson: bool = False,
) -> StageRoute:
    """Automatically choose between the fast pre-loaded stage, Three.js, and Manim."""
    pref = str(getattr(cfg, "animation_mode", "auto") or "auto").strip().lower() if cfg is not None else "auto"

    if cfg is not None:
        if is_blackout(cfg):
            return StageRoute(MODE_STAGE, "blackout_offline_only")
        provider = str(getattr(cfg, "provider", "") or "")
        if is_local(provider) or provider.startswith("fake:"):
            return StageRoute(MODE_STAGE, "local_or_scripted_provider")

    if pref == "fast":
        return StageRoute(MODE_STAGE, "user_selected_fast")
    if pref == "manim":
        return StageRoute(MODE_MANIM, "user_selected_manim")
    if pref == "threejs":
        return StageRoute(MODE_THREEJS, "user_selected_threejs")

    if has_worked_lesson:
        return StageRoute(MODE_STAGE, "worked_lesson_instant")

    q = " ".join((question or "").strip().split())
    if _COMPLEX_3D_RE.search(q):
        return StageRoute(MODE_THREEJS, "complex_or_algorithmic_3d")

    return StageRoute(MODE_STAGE, "fast_preloaded_stage")


def _balanced_delimiters(code: str) -> bool:
    pairs = {"(": ")", "[": "]", "{": "}"}
    closing = {v: k for k, v in pairs.items()}
    stack: list[str] = []
    in_str: str | None = None
    escape = False
    for ch in code:
        if escape:
            escape = False
            continue
        if ch == "\\" and in_str is not None:
            escape = True
            continue
        if in_str is not None:
            if ch == in_str:
                in_str = None
            continue
        if ch in ("'", '"', "`"):
            in_str = ch
            continue
        if ch in pairs:
            stack.append(ch)
        elif ch in closing:
            if not stack or stack[-1] != closing[ch]:
                return False
            stack.pop()
    return in_str is None and not stack


def parse_threejs_response(raw: str) -> dict[str, str] | None:
    """Parse and validate LLM JSON output for a Three.js lesson."""
    import json

    match = re.search(r"\{.*\}", raw or "", re.DOTALL)
    if not match:
        return None
    try:
        data = json.loads(match.group(0))
    except ValueError:
        return None
    if not isinstance(data, dict):
        return None
    code = str(data.get("code") or "").strip()
    if not validate_threejs_code(code):
        return None
    return {
        "title": str(data.get("title") or "Interactive 3D Model").strip()[:120],
        "say": str(data.get("say") or "").strip()[:600],
        "code": code,
    }


def validate_threejs_code(code: str) -> bool:
    """Safety & syntax sanity check before sending Three.js code to the stage."""
    if not code or len(code) < 20 or len(code) > 20_000:
        return False
    if _FORBIDDEN_JS_RE.search(code):
        return False
    if "THREE." not in code:
        return False
    return _balanced_delimiters(code)


# ---- Manim video generator (optional, slower high-detail MP4 mode) --------

MANIM_SYSTEM_PROMPT = """You are VoxClick's 3Blue1Brown-style Manim educational animation generator.
Write a visually rich, smooth Manim Community Edition Python scene explaining the user's topic in the signature 3Blue1Brown style.

Return ONLY a JSON object with:
- "title": short 2-6 word title
- "say": 1-2 short spoken sentences summarizing the animation
- "code": Python code defining `class VoxClickLesson(Scene):` (or `class VoxClickLesson(ThreeDScene):` for 3D concepts) with `def construct(self):`.

3Blue1Brown Visual & Animation Rules:
1. Start with `from manim import *` and set `self.camera.background_color = "#0b1117"` (or `set_camera_orientation(phi=65*DEGREES, theta=-45*DEGREES)` + `begin_ambient_camera_rotation(rate=0.25)` for `ThreeDScene`).
2. Use the signature 3B1B palette: `BLUE_C` (`#58C4DD`), `YELLOW` (`#FFFF00`), `TEAL_C` (`#5CD0B3`), `MAROON_C` (`#C55F73`), `GOLD_C` (`#F0AC5F`), and `WHITE`.
3. Morph smoothly: use `Write()`, `Create()`, `GrowArrow()`, `LaggedStart(..., lag_ratio=0.15)`, `Transform()`, `ReplacementTransform()`, `Indicate()`, `Circumscribe(..., color=YELLOW)`, and `SurroundingRectangle(..., color=YELLOW, buff=0.15)` instead of abrupt cuts.
4. Keep clean spatial layout: pin a concise `Text(..., font_size=34, color=BLUE_C).to_edge(UP)` title, arrange diagrams with `VGroup(...).arrange(...)` and `next_to(...)` so nothing overlaps or clips.
5. For coordinate/graph/algorithm scenes, add a subtle `NumberPlane(background_line_style={"stroke_opacity": 0.2})` or clear labeled nodes and arrows.
6. Keep the animation concise (~8-12 seconds) so it renders quickly.
7. NEVER use `Tex()` or `MathTex()` (no LaTeX). Use `Text()` for all labels and formulas so it renders reliably on any PC.
8. Do NOT import os, subprocess, sys, socket, urllib, requests, httpx, pathlib, or shutil, and do NOT read/write files or use eval/exec.
"""

_FORBIDDEN_MANIM_RE = re.compile(
    r"\b(?:os\.|subprocess|sys\.|socket|urllib|requests|httpx|pathlib|shutil|eval\s*\(|exec\s*\(|open\s*\(|__import__)\b"
)


def validate_manim_code(code: str) -> bool:
    """Safety & structure check for LLM-generated Manim scenes."""
    if not code or len(code) < 30 or len(code) > 20_000:
        return False
    if _FORBIDDEN_MANIM_RE.search(code):
        return False
    if not re.search(r"class\s+VoxClickLesson\s*\(\s*(?:Scene|ThreeDScene)\s*\)", code):
        return False
    if "def construct(self" not in code:
        return False
    return True


def parse_manim_response(raw: str) -> dict[str, str] | None:
    """Parse and validate LLM JSON output for a Manim lesson."""
    import json

    match = re.search(r"\{.*\}", raw or "", re.DOTALL)
    if not match:
        return None
    try:
        data = json.loads(match.group(0))
    except ValueError:
        return None
    if not isinstance(data, dict):
        return None
    code = str(data.get("code") or "").strip()
    if not validate_manim_code(code):
        return None
    return {
        "title": str(data.get("title") or "Manim Animation").strip()[:120],
        "say": str(data.get("say") or "").strip()[:600],
        "code": code,
    }


def manim_available() -> bool:
    """Return True if the `manim` CLI is available on PATH."""
    return bool(shutil.which("manim"))


def manim_cache_key(question: str) -> str:
    norm = " ".join((question or "").strip().lower().split())
    slug = re.sub(r"[^a-z0-9]+", "-", norm).strip("-")[:36] or "lesson"
    digest = hashlib.sha256(norm.encode("utf-8")).hexdigest()[:10]
    return f"{slug}-{digest}"


def get_cached_manim_video(question: str, cache_dir: str | Path) -> dict[str, str] | None:
    """Return cached `{video_path, title, say}` if a rendered MP4 exists."""
    root = Path(cache_dir)
    key = manim_cache_key(question)
    mp4 = root / f"{key}.mp4"
    meta_file = root / f"{key}.json"
    if not mp4.is_file():
        return None
    title, say = "Manim Animation", ""
    if meta_file.is_file():
        try:
            meta = json.loads(meta_file.read_text(encoding="utf-8"))
            title = str(meta.get("title") or title)
            say = str(meta.get("say") or "")
        except (OSError, ValueError):
            pass
    return {"video_path": str(mp4), "title": title, "say": say}


def store_cached_manim_video(
    question: str,
    video_path: str | Path,
    cache_dir: str | Path,
    *,
    title: str = "",
    say: str = "",
) -> Path:
    """Copy a rendered MP4 + metadata into the Manim topic cache."""
    src = Path(video_path)
    root = Path(cache_dir)
    root.mkdir(parents=True, exist_ok=True)
    key = manim_cache_key(question)
    dest = root / f"{key}.mp4"
    if src.resolve() != dest.resolve():
        shutil.copy2(src, dest)
    meta_file = root / f"{key}.json"
    meta_file.write_text(
        json.dumps({"title": title, "say": say}, ensure_ascii=False),
        encoding="utf-8",
    )
    return dest


def render_manim_video(code: str, out_dir: str | Path, *, timeout_s: float = 90.0) -> Path:
    """Render a validated Manim scene to MP4 in ``out_dir`` using `-ql` (fast quality)."""
    if not validate_manim_code(code):
        raise ValueError("Invalid or unsafe Manim scene code.")
    manim_bin = shutil.which("manim")
    if not manim_bin:
        raise RuntimeError("Manim is not installed on this PC (pip install manim).")
    work_dir = Path(out_dir).resolve()
    work_dir.mkdir(parents=True, exist_ok=True)
    script_path = work_dir / "lesson_scene.py"
    script_path.write_text(code, encoding="utf-8")

    cmd = [manim_bin, "-ql", "--media_dir", str(work_dir), str(script_path), "VoxClickLesson"]
    proc = subprocess.run(
        cmd,
        cwd=str(work_dir),
        capture_output=True,
        text=True,
        timeout=timeout_s,
    )
    if proc.returncode != 0:
        raise RuntimeError(f"Manim render failed: {(proc.stderr or proc.stdout or '')[-300:]}")
    videos = sorted(work_dir.rglob("VoxClickLesson.mp4"), key=lambda p: p.stat().st_mtime, reverse=True)
    if not videos:
        raise RuntimeError("Manim finished without producing VoxClickLesson.mp4.")
    return videos[0]
