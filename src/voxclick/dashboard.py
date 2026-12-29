"""Read-only web dashboard over data the brain already keeps (P2 #9).

`serve` exposes one loopback page: today's schedule and commitments, the
quality page's eval scores, recent turns and approval decisions. Every panel
reads the same shapes `voxclick today`, `voxclick evals` and `voxclick turns`
print, so the page and the CLI cannot disagree.

Nothing here acts, writes or calls a model. The server binds loopback only and
answers GET: a page that could POST would be a second control channel, and the
brain already has one with a token (`server.Hub.control`).

Usage: `voxclick serve --dashboard` (port chosen like the brain's, written to
`dashboard-<port>.json` in `~/.voxclick`, same owner-only rules).
"""

from __future__ import annotations

import json
import os
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any
from urllib.parse import urlparse

from . import quality as quality_module
from .perf import performance
from .telemetry import iter_run
from .today import snapshot
from .turns import TurnLog

APPROVALS_SCAN = 400  # approval records kept per run file
RUN_FILES = 10
TURNS_LIMIT = 40
QUALITY_TTL_S = 300  # the evals are a corpus run, not a page render
_quality_cache: tuple[float, dict[str, Any]] | None = None
# Both caches are keyed by the directory they read: two configs (a test's
# tmp_path, a second profile) must never see each other's rows.
_turns_cache: dict[str, tuple[float, list[dict[str, Any]]]] = {}
_TURNS_CACHE_TTL_S = 60  # turns cached for 1 minute
_approvals_cache: dict[str, tuple[float, list[dict[str, Any]]]] = {}
_APPROVALS_CACHE_TTL_S = 120  # approvals cached for 2 minutes


def quality(now: float | None = None) -> dict[str, Any]:
    """The quality page, cached for a few minutes: a refresh must not rerun
    every eval corpus."""
    global _quality_cache
    now = time.time() if now is None else now
    if _quality_cache and now - _quality_cache[0] < QUALITY_TTL_S:
        return _quality_cache[1]
    view = quality_module.quality()
    _quality_cache = (now, view)
    return view


def approvals(cfg, limit: int = 20) -> list[dict[str, Any]]:
    """The newest approval answers, read from the run logs' `approval_decision`
    events. Nothing is written: an empty list means none were asked."""
    runs = Path(cfg.runs_dir)
    key = str(runs.resolve())
    hit = _approvals_cache.get(key)
    if hit and time.time() - hit[0] < _APPROVALS_CACHE_TTL_S:
        return hit[1]
    if not runs.is_dir():
        return []
    files = sorted(runs.glob("*.jsonl"), key=lambda p: p.stat().st_mtime, reverse=True)[:RUN_FILES]
    found: list[dict[str, Any]] = []
    for path in files:
        try:
            for event in iter_run(path):
                if event.get("type") == "approval_decision":
                    found.append({
                        "t": event.get("t"),
                        "summary": event.get("summary"),
                        "cmd": event.get("cmd"),
                        "approved": event.get("approved"),
                    })
        except (OSError, ValueError):
            pass  # a torn tail: the rows read before it still count, nothing is repaired
    found.sort(key=lambda row: row.get("t") or 0, reverse=True)
    result = found[:limit]
    _approvals_cache[key] = (time.time(), result)
    return result


def turns(cfg, limit: int = TURNS_LIMIT) -> list[dict[str, Any]]:
    """The newest completed turns: the same rows `voxclick turns` shows."""
    key = str(Path(cfg.data_dir).resolve())
    hit = _turns_cache.get(key)
    if hit and time.time() - hit[0] < _TURNS_CACHE_TTL_S:
        return hit[1]
    rows = TurnLog(cfg.data_dir).recent(max(1, limit * 4))
    ends = {row.get("task_id") for row in rows if row.get("phase") == "end"}
    shown = [row for row in rows if row.get("phase") == "end" or row.get("task_id") not in ends]
    result = shown[-max(1, limit):]
    _turns_cache[key] = (time.time(), result)
    return result


def views(cfg) -> dict[str, Any]:
    """Every panel in one dict, built from the same calls the CLI makes."""
    now = time.time()
    today = snapshot(cfg, now=now)
    return {
        "now": now,
        "due": today.get("due", []),
        "commitments": today.get("commitments", []),
        "recovery": today.get("recovery", []),
        "turns": turns(cfg),
        "approvals": approvals(cfg),
        "quality": quality(now),
        "performance": performance(cfg),
    }


def _json_default(value: Any) -> Any:
    if isinstance(value, Path):
        return str(value)
    raise TypeError(f"not serializable: {type(value).__name__}")


def dumps(view: dict[str, Any]) -> str:
    return json.dumps(view, ensure_ascii=False, default=_json_default)


def _page(view: dict[str, Any]) -> str:
    """One static page: the views above as JSON, rendered client-side. No
    script fetches anything but /views.json, so the page never acts."""
    safe = dumps(view).replace("</", "<\\/")
    return f"""<!doctype html>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>VoxClick dashboard</title>
<style>
 body {{ font: 14px/1.5 system-ui, sans-serif; margin: 2rem auto; max-width: 60rem; padding: 0 1rem; color: #1c1c1e; }}
 @media (prefers-color-scheme: dark) {{ body {{ background: #1c1c1e; color: #f2f2f7; }} td, th {{ border-color: #3a3a3c; }} }}
 h1 {{ font-size: 1.2rem; }} h2 {{ font-size: 1rem; margin-top: 2rem; }}
 table {{ border-collapse: collapse; width: 100%; }} th, td {{ text-align: left; padding: .3rem .5rem; border-bottom: 1px solid #d1d1d6; }}
 .ok {{ color: #1b7a3d; }} .bad {{ color: #b3261e; }}
</style>
<h1>VoxClick · read-only</h1>
<div id="view">loading…</div>
<script id="views" type="application/json">{safe}</script>
<script>
const view = JSON.parse(document.getElementById('views').textContent);
const esc = (s) => String(s ?? '').replace(/[&<>"']/g, c => ({{'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}})[c]);
const table = (head, rows) => `<table><tr>${{head.map(h => `<th>${{esc(h)}}</th>`).join('')}}</tr>${{rows.map(r => `<tr>${{r.map(c => `<td>${{c}}</td>`).join('')}}</tr>`).join('')}}</table>`;
const parts = [];
parts.push('<h2>Due</h2>' + (view.due.length ? table(['when','item','kind'], view.due.map(r => [esc(r.when), esc(r.text), esc(r.kind)])) : '<p>nothing scheduled</p>'));
parts.push('<h2>Commitments</h2>' + (view.commitments.length ? '<ul>' + view.commitments.map(r => `<li>${{esc(r.content)}}</li>`).join('') + '</ul>' : '<p>none open</p>'));
parts.push('<h2>Approvals</h2>' + (view.approvals.length ? table(['summary','answer'], view.approvals.map(r => [esc(r.summary), r.approved === true ? '<span class="ok">yes</span>' : r.approved === false ? '<span class="bad">no</span>' : 'no answer'])) : '<p>none asked</p>'));
parts.push('<h2>Turns</h2>' + (view.turns.length ? table(['heard','route','status','ms'], view.turns.map(r => [esc(r.heard), esc(r.route), esc(r.status || (r.phase === 'start' ? 'started' : '')), esc(r.ms)])) : '<p>no turns recorded</p>'));
const q = view.quality;
parts.push('<h2>Quality <span class="' + (q.ok ? 'ok' : 'bad') + '">' + esc((q.overall * 100).toFixed(1)) + '%</span></h2>' + table(['suite','passed','floor','ok'], q.suites.map(s => [esc(s.name), esc(s.passed + '/' + s.total), esc((s.floor * 100).toFixed(0) + '%'), s.ok ? '<span class="ok">ok</span>' : '<span class="bad">fail</span>'])));
const p = view.performance;
const ms = (v) => v == null ? '-' : esc(v.toFixed(0) + ' ms');
parts.push('<h2>Performance <span class="' + (p.ok ? 'ok' : 'bad') + '">' + (p.ok ? 'within budget' : 'over budget') + '</span></h2>' + table(['metric','p50','p95','budget p95','samples','status'], p.metrics.map(m => [esc(m.label), ms(m.p50), ms(m.p95), esc(m.budget_p95 + ' ms'), esc(m.samples), m.ok ? '<span class="ok">ok</span>' : '<span class="bad">over</span>'])));
document.getElementById('view').innerHTML = parts.join('');
</script>"""


class _Handler(BaseHTTPRequestHandler):
    cfg = None  # set by make_server

    def do_GET(self):  # noqa: N802 - http.server's name
        path = urlparse(self.path).path
        view = views(self.cfg)
        if path == "/views.json":
            body, kind = dumps(view).encode(), "application/json; charset=utf-8"
        elif path in ("/", "/index.html"):
            body, kind = _page(view).encode(), "text/html; charset=utf-8"
        else:
            body, kind = b'{"error":"not found"}', "application/json; charset=utf-8"
        self.send_response(200 if path in ("/", "/index.html", "/views.json") else 404)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Quality-Overall", str(view["quality"]["overall"]))
        self.send_header("X-Quality-Passed", str(view["quality"]["passed"]))
        self.send_header("X-Quality-Total", str(view["quality"]["total"]))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):  # the brain's log stays readable
        return


def make_server(cfg, host: str = "127.0.0.1", port: int = 0) -> ThreadingHTTPServer:
    """A loopback-only read-only server. Port 0 picks a free one."""
    handler = type("DashboardHandler", (_Handler,), {"cfg": cfg})
    return ThreadingHTTPServer((host, port), handler)


def discovery_file(cfg, port: int) -> Path:
    """Where the page's address is published, in the brain's own data dir so a
    client reading `today` from the same config finds it."""
    from .identity import data_dir

    root = Path(getattr(cfg, "data_dir", "") or data_dir())
    return root / f"dashboard-{port}.json"


def publish(server: ThreadingHTTPServer, cfg) -> Path:
    host, port = server.server_address[:2]
    path = discovery_file(cfg, port)
    path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    path.write_text(json.dumps({"url": f"http://{host}:{port}/", "pid": _pid()}), encoding="utf-8")
    return path


def _pid() -> int:
    return os.getpid()