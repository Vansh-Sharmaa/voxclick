"""3D explainer stage (Buddy StageWeb idea, self-contained CC0 starter pack).

Two ways to use the bundled loopback stage:

* **Animated lesson** (:func:`new_lesson`, :func:`append_beat`, :func:`show_beat`)
  — the real "explain how X works" path. The model writes silent stage lines
  plus a spoken sentence per beat; the stage applies each beat's lines when
  its sentence begins. Served from ``lesson.html``.
* **Starter model gallery** (:func:`resolve`, :func:`serve_url`) — the legacy
  direct model picker, kept for the Settings demo button and the CLI.

Both are served by one loopback-only HTTP server with zero CDN or WebGL
dependencies. Nothing leaves ``127.0.0.1``.
"""

from __future__ import annotations

import json
import re
import secrets
import socket
import threading
import time
import urllib.parse
from http.server import BaseHTTPRequestHandler, SimpleHTTPRequestHandler, ThreadingHTTPServer
from os import PathLike
from pathlib import Path

from .explain_lesson import LessonBeat, LessonState
from .lesson_bundle import lesson_state_from_bundle, load_lesson_bundle, save_lesson_bundle

# (id, title, keywords) — keywords are matched as whole-ish words in speech.
MODELS: tuple[tuple[str, str, tuple[str, ...]], ...] = (
    ("cube", "Rotating cube", ("cube", "cuboid", "box", "vertices", "edges", "coordinates")),
    ("sphere", "Latitude / longitude sphere", ("sphere", "latitude", "longitude", "meridian", "globe shape")),
    ("torus", "Torus (donut)", ("torus", "donut", "doughnut", "ring torus")),
    ("pyramid", "Square pyramid", ("pyramid", "apex", "tetrahedron")),
    ("helix", "DNA double helix", ("dna", "helix", "double helix", "genetic", "base pair")),
    ("orrery", "Solar system orrery", ("orrery", "solar system", "orbit", "planet", "planetary", "sun")),
    ("globe", "Tilted Earth globe", ("earth", "globe", "season", "axis tilt", "tilt", "world")),
    ("gears", "Interlocking gears", ("gear", "gears", "cog", "ratio", "mechanism")),
    ("wave", "3D wave surface", ("wave", "waves", "interference", "sine", "frequency", "signal")),
    ("chart", "3D bar chart", ("bar chart", "3d chart", "histogram", "graph", "columns")),
)

_3D_HINT = re.compile(r"\b(?:3d|three[- ]d|explainer|show me|visuali[sz]e|stage|model|rotate|spin)\b", re.I)
_SERVER: ThreadingHTTPServer | None = None
_LOCK = threading.Lock()
_LESSONS: dict[str, LessonState] = {}
_LESSON_DIRS: dict[str, Path] = {}
_DEFAULT_DATA_DIR: Path | None = None
_CURRENT: LessonState | None = None
_STEP_SPEED = (0.7, 1.0, 1.3, 1.6)
_MAX_BODY = 256 * 1024


def asset_dir() -> Path:
    """Resolve the bundled stage directory from source or packaged installs."""
    candidates = [
        Path(__file__).resolve().parents[2] / "assets" / "explainer3d",
        Path(__file__).resolve().parent / "assets" / "explainer3d",
        Path.cwd() / "assets" / "explainer3d",
    ]
    for path in candidates:
        if (path / "index.html").is_file():
            return path
    return candidates[0]


def names() -> list[str]:
    return [m[0] for m in MODELS]


def resolve(text: str) -> dict | None:
    """Pick the best 3D model for a spoken/typed request, or None."""
    low = " ".join((text or "").lower().split())
    if not low:
        return None
    if not _3D_HINT.search(low) and not any(k in low for _, _, kws in MODELS for k in kws if len(k.split()) > 1):
        return None
    best: tuple[int, tuple[str, str, tuple[str, ...]]] | None = None
    for item in MODELS:
        score = 0
        for kw in item[2]:
            if re.search(rf"\b{re.escape(kw)}\b", low):
                score += len(kw.split()) * 3 + len(kw)
        if score and (best is None or score > best[0]):
            best = (score, item)
    if best is None:
        return None
    model, title, _ = best[1]
    return {"model": model, "title": title, "score": best[0]}


def build_url(model: str, *, title: str = "", note: str = "", port: int | None = None) -> str:
    """Loopback URL that opens `model` with an optional caption."""
    params = {"model": model if model in names() else "cube"}
    if title:
        params["title"] = title[:160]
    if note:
        params["note"] = note[:600]
    base = f"http://127.0.0.1:{port or 0}/index.html"
    return f"{base}?{urllib.parse.urlencode(params)}"


def start_server() -> int:
    """Start one loopback-only HTTP server for the stage; return its port."""
    global _SERVER
    with _LOCK:
        if _SERVER is not None:
            return _SERVER.server_address[1]
        root = asset_dir()

        class StageHandler(SimpleHTTPRequestHandler):
            def __init__(self, *args, **kwargs):
                super().__init__(*args, directory=str(root), **kwargs)

            def log_message(self, fmt, *args):
                return

            def _send_json(self, obj: dict, status: int = 200) -> None:
                body = json.dumps(obj, ensure_ascii=False).encode("utf-8")
                self.send_response(status)
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Content-Length", str(len(body)))
                self.send_header("Cache-Control", "no-store")
                self.end_headers()
                self.wfile.write(body)

            def _read_json(self) -> dict | None:
                try:
                    length = int(self.headers.get("Content-Length") or "0")
                except ValueError:
                    return None
                if length <= 0 or length > _MAX_BODY:
                    return None
                try:
                    obj = json.loads(self.rfile.read(length).decode("utf-8"))
                except (ValueError, UnicodeDecodeError):
                    return None
                return obj if isinstance(obj, dict) else None

            def do_GET(self) -> None:
                parsed = urllib.parse.urlparse(self.path)
                if parsed.path == "/api/state":
                    qs = urllib.parse.parse_qs(parsed.query)
                    token = (qs.get("token") or [""])[0]
                    state = _LESSONS.get(token)
                    if state is None:
                        self._send_json({"error": "unknown lesson"}, 404)
                        return
                    with _LOCK:
                        self._send_json(state_dict(state))
                    return
                if parsed.path == "/api/events":
                    qs = urllib.parse.parse_qs(parsed.query)
                    token = (qs.get("token") or [""])[0]
                    state = _LESSONS.get(token)
                    if state is None:
                        self._send_json({"error": "unknown lesson"}, 404)
                        return
                    with _LOCK:
                        events = list(state.ui_events)
                        state.ui_events.clear()
                    self._send_json({"events": events})
                    return
                if parsed.path == "/api/health":
                    self._send_json({"ok": True, "lessons": len(_LESSONS)})
                    return
                if parsed.path == "/api/manim_video":
                    qs = urllib.parse.parse_qs(parsed.query)
                    token = (qs.get("token") or [""])[0]
                    state = _LESSONS.get(token)
                    vpath = Path(state.manim_video) if (state and state.manim_video) else None
                    if vpath is None or not vpath.is_file():
                        self.send_error(404)
                        return
                    data = vpath.read_bytes()
                    self.send_response(200)
                    self.send_header("Content-Type", "video/mp4")
                    self.send_header("Content-Length", str(len(data)))
                    self.send_header("Cache-Control", "no-store")
                    self.end_headers()
                    self.wfile.write(data)
                    return
                super().do_GET()

            def do_POST(self) -> None:
                parsed = urllib.parse.urlparse(self.path)
                if parsed.path not in ("/api/lesson", "/api/beat", "/api/control", "/api/pick"):
                    self.send_error(404)
                    return
                body = self._read_json()
                if body is None:
                    self._send_json({"error": "bad body"}, 400)
                    return
                token = str(body.get("token") or "")
                with _LOCK:
                    state = _LESSONS.get(token)
                    if state is None:
                        self._send_json({"error": "unknown lesson"}, 404)
                        return
                    if parsed.path == "/api/lesson":
                        if body.get("title"):
                            state.title = str(body["title"])[:160]
                        lines = body.get("lines")
                        say = str(body.get("say") or "")
                        if isinstance(lines, list) and lines:
                            state.beats.append(
                                LessonBeat(tuple(str(x)[:400] for x in lines[:40]), say[:600])
                            )
                            state.revision += 1
                            state.updated = time.monotonic()
                        self._send_json(state_dict(state))
                        return
                    if parsed.path == "/api/beat":
                        idx = int(body.get("index") or 0)
                        if 0 <= idx <= len(state.beats):
                            state.applied = idx + 1 if idx < len(state.beats) else len(state.beats)
                            state.revision += 1
                            state.updated = time.monotonic()
                        self._send_json(state_dict(state))
                        return
                    if parsed.path == "/api/pick":
                        state.ui_events.append(
                            {"action": "pick", "label": str(body.get("label") or "")[:120]}
                        )
                        state.revision += 1
                        self._send_json({"ok": True})
                        return
                    # /api/control — browser buttons. Apply locally so the stage
                    # responds even while the GUI is busy, and queue the event so
                    # the brain can stop/restart speech in step.
                    action = str(body.get("action") or "")
                    result = apply_control(state, action, from_ui=True)
                    self._send_json(result)

        srv = ThreadingHTTPServer(("127.0.0.1", 0), StageHandler)
        srv.daemon_threads = True
        thread = threading.Thread(target=srv.serve_forever, name="voxclick-explain3d", daemon=True)
        thread.start()
        _SERVER = srv
        return srv.server_address[1]


def serve_url(model: str, *, title: str = "", note: str = "") -> str:
    """Ensure the loopback server is up and return the URL for `model`."""
    return build_url(model, title=title, note=note, port=start_server())


def stop_server() -> None:
    global _SERVER
    with _LOCK:
        if _SERVER is not None:
            _SERVER.shutdown()
            _SERVER.server_close()
            _SERVER = None


def health(port: int | None = None) -> dict:
    """Quick loopback health check used by live QA."""
    import urllib.request

    p = port or start_server()
    with urllib.request.urlopen(f"http://127.0.0.1:{p}/index.html", timeout=2) as resp:
        body = resp.read()
    return {"status": resp.status, "bytes": len(body), "port": p}


def manifest() -> str:
    return json.dumps([{"id": m, "title": t} for m, t, _ in MODELS], ensure_ascii=False)


def free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


# ---- lesson-driven explainer ---------------------------------------------


def state_dict(state: LessonState) -> dict:
    """JSON snapshot consumed by ``lesson.html`` and by GUI control sync."""
    return {
        "token": state.token,
        "title": state.title,
        "beats": [{"lines": list(b.lines), "say": b.say} for b in state.beats],
        "applied": state.applied,
        "speed": state.speed,
        "paused": state.paused,
        "revision": state.revision,
        "ui_events": list(state.ui_events),
        "threejs_code": state.threejs_code,
        "threejs_say": state.threejs_say,
        "manim_status": state.manim_status,
        "manim_say": state.manim_say,
        "manim_ready": bool(state.manim_video),
    }


def current() -> LessonState | None:
    with _LOCK:
        return _CURRENT


def set_lesson_data_dir(data_dir: str | PathLike | None) -> None:
    """Configure an optional default directory for persisting lesson bundles."""
    global _DEFAULT_DATA_DIR
    with _LOCK:
        _DEFAULT_DATA_DIR = Path(data_dir) if data_dir is not None else None


def _persist_lesson_locked(state: LessonState, data_dir: str | PathLike | None = None) -> Path | None:
    target = Path(data_dir) if data_dir is not None else (_LESSON_DIRS.get(state.token) or _DEFAULT_DATA_DIR)
    if target is None:
        return None
    _LESSON_DIRS[state.token] = target
    return save_lesson_bundle(target, state, lesson_id=state.token)


def new_lesson(title: str = "", *, data_dir: str | PathLike | None = None) -> str:
    """Start a fresh lesson and return its URL-safe token."""
    global _CURRENT
    port = start_server()
    with _LOCK:
        token = secrets.token_hex(12)
        state = LessonState(token=token, title=title[:160], updated=time.monotonic())
        _LESSONS[token] = state
        _CURRENT = state
        _persist_lesson_locked(state, data_dir)
        # Keep memory bounded across a long session.
        while len(_LESSONS) > 12:
            oldest = min(_LESSONS, key=lambda k: _LESSONS[k].updated)
            if oldest == token:
                break
            _LESSONS.pop(oldest, None)
            _LESSON_DIRS.pop(oldest, None)
    return token


def load_lesson(lesson_id: str, data_dir: str | PathLike) -> str | None:
    """Load a persisted lesson bundle into the live stage and return its token."""
    global _CURRENT
    bundle = load_lesson_bundle(data_dir, lesson_id)
    if bundle is None:
        return None
    start_server()
    state = lesson_state_from_bundle(bundle)
    if not state.token:
        state.token = str(bundle.get("id") or lesson_id)
    state.updated = time.monotonic()
    with _LOCK:
        _LESSONS[state.token] = state
        _LESSON_DIRS[state.token] = Path(data_dir)
        _CURRENT = state
    return state.token


def lesson_url(token: str | None = None, port: int | None = None) -> str:
    p = port or start_server()
    tok = token or (current().token if current() else "")
    return f"http://127.0.0.1:{p}/lesson.html?token={urllib.parse.quote(tok)}"


def threejs_url(token: str | None = None, port: int | None = None) -> str:
    p = port or start_server()
    tok = token or (current().token if current() else "")
    return f"http://127.0.0.1:{p}/threejs.html?token={urllib.parse.quote(tok)}"


def manim_url(token: str | None = None, port: int | None = None) -> str:
    p = port or start_server()
    tok = token or (current().token if current() else "")
    return f"http://127.0.0.1:{p}/manim.html?token={urllib.parse.quote(tok)}"


def buddy_url(token: str | None = None, *, model: str = "", port: int | None = None) -> str:
    p = port or start_server()
    if model:
        return f"http://127.0.0.1:{p}/buddy/player.html?model={urllib.parse.quote(model)}"
    tok = token or (current().token if current() else "")
    return f"http://127.0.0.1:{p}/buddy/player.html?token={urllib.parse.quote(tok)}"


def set_manim_status(
    status: str,
    *,
    video_path: str = "",
    title: str = "",
    say: str = "",
    token: str | None = None,
) -> None:
    with _LOCK:
        state = _LESSONS.get(token or (_CURRENT.token if _CURRENT else ""))
        if state is not None:
            state.manim_status = status[:160]
            if video_path:
                state.manim_video = video_path
            if say:
                state.manim_say = say[:600]
            if title:
                state.title = title[:160]
            state.revision += 1
            state.updated = time.monotonic()
            _persist_lesson_locked(state)


def set_threejs_code(code: str, *, title: str = "", say: str = "", token: str | None = None) -> None:
    with _LOCK:
        state = _LESSONS.get(token or (_CURRENT.token if _CURRENT else ""))
        if state is not None:
            state.threejs_code = code
            state.threejs_say = say[:600]
            if title:
                state.title = title[:160]
            state.revision += 1
            state.updated = time.monotonic()
            _persist_lesson_locked(state)


def get_state(token: str) -> LessonState | None:
    with _LOCK:
        return _LESSONS.get(token)


def set_title(title: str, token: str | None = None) -> None:
    with _LOCK:
        state = _LESSONS.get(token or (_CURRENT.token if _CURRENT else ""))
        if state is not None:
            state.title = title[:160]
            state.revision += 1
            _persist_lesson_locked(state)


def append_beat(lines, say: str, token: str | None = None, *, data_dir: str | PathLike | None = None) -> int:
    """Add one beat as the model writes it; returns its index."""
    with _LOCK:
        state = _LESSONS.get(token or (_CURRENT.token if _CURRENT else ""))
        if state is None:
            return -1
        state.beats.append(
            LessonBeat(tuple(str(x)[:400] for x in lines), str(say)[:600])
        )
        state.revision += 1
        state.updated = time.monotonic()
        _persist_lesson_locked(state, data_dir)
        return len(state.beats) - 1


def show_beat(index: int, token: str | None = None) -> None:
    """Reveal beat `index`'s stage lines when its sentence starts speaking."""
    with _LOCK:
        state = _LESSONS.get(token or (_CURRENT.token if _CURRENT else ""))
        if state is not None and 0 <= index < len(state.beats):
            state.applied = index + 1
            state.revision += 1
            state.updated = time.monotonic()
            _persist_lesson_locked(state)


def take_ui_events(token: str | None = None) -> list[dict]:
    """Drain control events sent from the browser stage's own buttons."""
    with _LOCK:
        state = _LESSONS.get(token or (_CURRENT.token if _CURRENT else ""))
        if state is None or not state.ui_events:
            return []
        out = list(state.ui_events)
        state.ui_events.clear()
        return out


def apply_control(state: LessonState, action: str, *, from_ui: bool = False) -> dict:
    """Apply pause/resume/back/restart/slower/faster/close to one lesson."""
    action = (action or "").strip().lower()
    total = len(state.beats)
    echo: dict = {"action": action, "index": max(0, state.applied - 1), "total": total,
                  "speed": state.speed, "paused": state.paused, "say": "", "title": state.title}
    if action == "pause":
        state.paused = True
    elif action == "resume":
        state.paused = False
        echo["say"] = state.beats[state.applied - 1].say if 0 < state.applied <= total else ""
    elif action == "restart":
        state.paused = False
        state.applied = 0 if total else 0
        echo["index"] = 0
        echo["say"] = state.beats[0].say if total else ""
    elif action == "back":
        # Replay the previous sentence without hiding the stage it built.
        state.paused = False
        state.applied = max(1 if total else 0, min(state.applied - 1, total))
        echo["index"] = max(0, state.applied - 1)
        echo["say"] = state.beats[echo["index"]].say if state.beats else ""
    elif action in ("slower", "faster"):
        idx = min(range(len(_STEP_SPEED)), key=lambda i: abs(_STEP_SPEED[i] - state.speed))
        nxt = max(0, min(len(_STEP_SPEED) - 1, idx + (1 if action == "faster" else -1)))
        state.speed = _STEP_SPEED[nxt]
        echo["speed"] = state.speed
    elif action == "close":
        state.paused = True
        echo["close"] = True
    echo["paused"] = state.paused
    if from_ui and action:
        state.ui_events.append({"action": action, **{k: echo[k] for k in ("index", "say", "speed", "paused")}})
    state.revision += 1
    state.updated = time.monotonic()
    return echo


def control(action: str, token: str | None = None) -> dict:
    with _LOCK:
        state = _LESSONS.get(token or (_CURRENT.token if _CURRENT else ""))
        if state is None:
            return {"action": action, "error": "no lesson"}
        return apply_control(state, action)


def close_lesson(token: str | None = None) -> None:
    global _CURRENT
    with _LOCK:
        state = _LESSONS.get(token or (_CURRENT.token if _CURRENT else ""))
        if state is not None:
            state.paused = True
            state.revision += 1
            _persist_lesson_locked(state)
        if _CURRENT is state:
            _CURRENT = None
