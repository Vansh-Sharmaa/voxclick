"""User-authored single-file plugins (Torvis-inspired plugin kit).

A plugin is one UTF-8 ``.py`` file (max 512 KB) with a plain-value ``PLUGIN``
dict and a ``run(parameters)`` function::

    PLUGIN = {
        "name": "computer_uptime",
        "description": "Tells how long this computer has been on...",
        "parameters": {"type": "object", "properties": {}},
        "label": "Computer uptime",
        "summary": "Tells how long the computer has been on.",
        "risk": "Reads system boot time.",
    }

    def run(parameters: dict) -> str:
        ...

Safety contract (mirrors Torvis' plugin kit):

* ``PLUGIN`` is read with ``ast.literal_eval``: plugin top-level code is never
  executed just to inspect it.
* A plugin is added only after an explicit approval callback accepts it; its
  SHA-256 is pinned at that moment.
* Newly added plugins start **OFF**. A disabled plugin is never imported.
* If the file changes after approval, status becomes ``needs_review`` and the
  plugin is disabled until it is reviewed and approved again. Helper files
  (names starting with ``_``) are pinned alongside the plugin.
* A plugin cannot take the name of a built-in tool.
* ``run()`` executes on a worker thread with a 20-second timeout, catches all
  exceptions, and returns a short string. No ``pip`` install is attempted.
* Plugins run with the user's own permissions: only add code you wrote or
  fully trust. Approving a plugin is approving arbitrary local code.

Optional plugin API injected into the module namespace before ``run()``:

* ``ask(prompt, images=None)`` — ask the configured assistant model (when an
  ``ask_fn`` callback was supplied to :class:`UserPluginManager`).
* ``get_plugin_setting(key, default=None)`` — read a value from the plugin's
  ``PLUGIN_SETTINGS`` entry in ``plugin-settings.json``. Secret fields are
  never echoed in ``status()``.
* ``confirm(title, detail, action)`` — run ``action`` only after the session's
  approval callback says yes.
"""

from __future__ import annotations

import ast
import asyncio
import concurrent.futures
import hashlib
import importlib.util
import inspect
import json
import re
import shutil
import sys
import threading
import time
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Callable

from .registry import ToolContext, ToolSpec

NAME_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
FILE_RE = re.compile(r"^[A-Za-z0-9_]{1,64}\.py$")
MAX_BYTES = 512 * 1024
RUN_TIMEOUT_S = 20.0

STATUS_ACTIVE = "active"
STATUS_DISABLED = "disabled"
STATUS_NEEDS_REVIEW = "needs_review"
STATUS_ERROR = "error"

# Built-in and belt tool names reserved even when the manager is used outside
# build_pipeline (for example from the `voxclick plugins` CLI).
DEFAULT_RESERVED_NAMES = frozenset({
    "shell", "shell_list", "shell_output", "shell_stop",
    "read_file", "write_file", "edit_file", "list_files",
    "subagent_start", "subagent_result", "subagent_list", "subagent_stop",
    "web_search", "news", "fetch_url", "weather", "youtube_latest",
    "list_emails", "send_email", "calendar_events",
})


@dataclass
class UserPluginRecord:
    name: str
    file: str
    sha256: str
    enabled: bool = False
    label: str = ""
    summary: str = ""
    description: str = ""
    risk: str = ""
    added_at: float = field(default_factory=time.time)
    status: str = STATUS_DISABLED
    reason: str = ""
    helpers: dict[str, str] = field(default_factory=dict)

    def public(self) -> dict[str, Any]:
        """Safe-to-display metadata (never includes settings or secrets)."""
        return {
            "name": self.name,
            "file": self.file,
            "enabled": self.enabled,
            "label": self.label or self.name,
            "summary": self.summary,
            "risk": self.risk,
            "status": self.status,
            "reason": self.reason,
            "helps": len(self.helpers),
        }


def _sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def read_plugin_meta(path: Path) -> dict[str, Any]:
    """Extract the literal ``PLUGIN`` dict without executing plugin code."""
    try:
        raw = path.read_bytes()
    except OSError as exc:
        raise ValueError(f"cannot read plugin file: {exc}") from exc
    if len(raw) > MAX_BYTES:
        raise ValueError(f"plugin exceeds {MAX_BYTES // 1024} KB")
    try:
        source = raw.decode("utf-8")
    except UnicodeDecodeError as exc:
        raise ValueError("plugin must be UTF-8 text") from exc
    tree = ast.parse(source, filename=str(path))
    for node in tree.body:
        is_assign = isinstance(node, ast.Assign) and any(
            isinstance(t, ast.Name) and t.id == "PLUGIN" for t in node.targets
        )
        is_ann = isinstance(node, ast.AnnAssign) and isinstance(node.target, ast.Name) and node.target.id == "PLUGIN"
        if is_assign or is_ann:
            try:
                meta = ast.literal_eval(node.value)
            except (ValueError, TypeError, SyntaxError) as exc:
                raise ValueError("PLUGIN must contain plain literal values only") from exc
            if not isinstance(meta, dict):
                raise ValueError("PLUGIN must be a dict")
            return meta
    raise ValueError("PLUGIN dict not found")


def validate_meta(meta: dict[str, Any], *, reserved: set[str] | None = None) -> str:
    """Validate PLUGIN metadata; return the canonical tool name."""
    name = str(meta.get("name") or "").strip()
    if not NAME_RE.match(name):
        raise ValueError("PLUGIN['name'] must be letters, digits and _ starting with a letter or _")
    if reserved and name in reserved:
        raise ValueError(f"plugin name {name!r} conflicts with a built-in tool")
    desc = str(meta.get("description") or "").strip()
    if len(desc) < 10:
        raise ValueError("PLUGIN['description'] must clearly say when to use this tool")
    params = meta.get("parameters", {"type": "object", "properties": {}})
    if not isinstance(params, dict) or params.get("type") != "object":
        raise ValueError("PLUGIN['parameters'] must be a JSON object schema")
    return name


class UserPluginManager:
    """Approval-pinned registry of user-authored plugin files."""

    def __init__(
        self,
        directory: Path | str | None = None,
        *,
        approve: Callable[[str], Any] | None = None,
        ask_fn: Callable[[str, list[bytes] | None], str] | None = None,
        reserved_names: set[str] | None = None,
    ) -> None:
        self.directory = Path(directory) if directory else Path.home() / ".voxclick" / "user-plugins"
        self.manifest_path = self.directory / "manifest.json"
        self.settings_path = self.directory / "plugin-settings.json"
        self.approve = approve
        self.ask_fn = ask_fn
        self.reserved_names = set(DEFAULT_RESERVED_NAMES) | set(reserved_names or ())
        self._lock = threading.RLock()
        self._records: dict[str, UserPluginRecord] = {}
        self._modules: dict[str, Any] = {}
        self._load()

    # ------------------------------------------------------------- storage
    def _load(self) -> None:
        self.directory.mkdir(parents=True, exist_ok=True)
        with self._lock:
            try:
                data = json.loads(self.manifest_path.read_text(encoding="utf-8"))
                entries = data.get("plugins", {}) if isinstance(data, dict) else {}
            except (OSError, ValueError):
                entries = {}
            for name, item in entries.items():
                if not isinstance(item, dict):
                    continue
                try:
                    rec = UserPluginRecord(
                        name=str(name),
                        file=str(item.get("file") or ""),
                        sha256=str(item.get("sha256") or ""),
                        enabled=bool(item.get("enabled", False)),
                        label=str(item.get("label") or ""),
                        summary=str(item.get("summary") or ""),
                        description=str(item.get("description") or ""),
                        risk=str(item.get("risk") or ""),
                        added_at=float(item.get("added_at") or 0),
                        helpers={str(k): str(v) for k, v in (item.get("helpers") or {}).items()},
                    )
                    self._records[name] = rec
                except (TypeError, ValueError):
                    continue
            for rec in self._records.values():
                if rec.enabled:
                    self._verify(rec)
                    self._save()

    def _save(self) -> None:
        with self._lock:
            payload = {"schema": 1, "plugins": {k: vars(v) for k, v in self._records.items()}}
            tmp = self.manifest_path.with_suffix(".json.tmp")
            tmp.write_text(json.dumps(payload, indent=2, ensure_ascii=False), encoding="utf-8")
            tmp.replace(self.manifest_path)

    # ----------------------------------------------------------- approval
    def _approved(self, prompt: str) -> bool:
        if self.approve is None:
            return False
        try:
            result = self.approve(prompt)
            if inspect.isawaitable(result):
                # Async session approval cannot be awaited from the sync add()
                # path; fail closed rather than silently approving.
                close = getattr(result, "close", None)
                if close is not None:
                    close()
                return False
            return result is True
        except Exception:
            return False

    @staticmethod
    def _helper_names(source: str) -> list[str]:
        """Names of local top-level ``import _helper`` modules."""
        try:
            tree = ast.parse(source)
        except SyntaxError:
            return []
        names: set[str] = set()
        for node in ast.walk(tree):
            if isinstance(node, ast.Import):
                for alias in node.names:
                    if alias.name.startswith("_"):
                        names.add(alias.name.split(".")[0])
            elif isinstance(node, ast.ImportFrom) and node.module and node.module.startswith("_"):
                names.add(node.module.split(".")[0])
        return sorted(names)

    def add(self, source_path: Path | str, *, force: bool = False) -> UserPluginRecord:
        """Add a plugin file after explicit approval, pinning its SHA-256."""
        src = Path(source_path)
        if not src.is_file():
            raise ValueError("plugin file does not exist")
        if not FILE_RE.match(src.name):
            raise ValueError("plugin file name may use only letters, digits and _ and end in .py")
        meta = read_plugin_meta(src)
        name = validate_meta(meta, reserved=self.reserved_names)
        raw = src.read_bytes()
        digest = _sha256(raw)
        source = raw.decode("utf-8")
        helpers: dict[str, str] = {}
        for helper in self._helper_names(source):
            hpath = src.parent / f"{helper}.py"
            if hpath.is_file() and len(hpath.read_bytes()) <= MAX_BYTES:
                helpers[f"{helper}.py"] = _sha256(hpath.read_bytes())
            else:
                raise ValueError(f"helper {helper}.py is missing (add it next to the plugin)")

        risk = str(meta.get("risk") or "").strip()
        with self._lock:
            existing = self._records.get(name)
            if existing and existing.sha256 == digest and not force:
                return existing
            prompt = (
                f"Add user plugin '{name}' ({src.name})?\n"
                f"{str(meta.get('summary') or meta.get('description'))[:240]}\n"
                f"This file runs on your computer with your permissions. Only approve code you trust."
            )
            if not self._approved(prompt):
                raise PermissionError("plugin approval was declined")

            dest = self.directory / src.name
            # Re-approving an already-installed plugin (the normal "review and
            # add it again" path after a hash change) must not copy a file
            # onto itself: Windows locks the destination and raises WinError 32.
            try:
                if src.resolve() != dest.resolve():
                    shutil.copy2(src, dest)
                for h in helpers:
                    hsrc = src.parent / h
                    hdest = self.directory / h
                    if hsrc.resolve() != hdest.resolve():
                        shutil.copy2(hsrc, hdest)
            except OSError as exc:
                raise ValueError(f"could not copy plugin into {self.directory}: {exc}") from exc

            rec = UserPluginRecord(
                name=name,
                file=src.name,
                sha256=digest,
                enabled=False,  # always starts OFF
                label=str(meta.get("label") or name),
                summary=str(meta.get("summary") or ""),
                description=str(meta.get("description") or ""),
                risk=risk,
                helpers=helpers,
                status=STATUS_DISABLED,
            )
            self._records[name] = rec
            self._modules.pop(name, None)
            self._save()
            return rec

    def set_enabled(self, name: str, enabled: bool) -> UserPluginRecord:
        with self._lock:
            rec = self._records.get(name)
            if rec is None:
                raise ValueError(f"unknown user plugin {name!r}")
            if enabled:
                self._verify(rec)
            if enabled and rec.status != STATUS_ACTIVE:
                raise ValueError(f"plugin cannot be enabled: {rec.reason or rec.status}")
            rec.enabled = bool(enabled)
            if not rec.enabled:
                self._modules.pop(name, None)
            self._save()
            return rec

    def remove(self, name: str) -> bool:
        with self._lock:
            rec = self._records.pop(name, None)
            if rec is None:
                return False
            self._modules.pop(name, None)
            for fname in [rec.file, *rec.helpers]:
                try:
                    (self.directory / fname).unlink(missing_ok=True)
                except OSError:
                    pass
            self._save()
            return True

    def _verify(self, rec: UserPluginRecord) -> None:
        """Recompute hash; changed files are disabled until reviewed."""
        path = self.directory / rec.file
        if not path.is_file():
            rec.status, rec.reason = STATUS_ERROR, "plugin file is missing"
            rec.enabled = False
            return
        try:
            raw = path.read_bytes()
        except OSError as exc:
            rec.status, rec.reason = STATUS_ERROR, str(exc)
            rec.enabled = False
            return
        if _sha256(raw) != rec.sha256:
            rec.status = STATUS_NEEDS_REVIEW
            rec.reason = "file changed after approval; review and add it again"
            rec.enabled = False
            return
        for hfile, hdigest in rec.helpers.items():
            hp = self.directory / hfile
            if not hp.is_file() or _sha256(hp.read_bytes()) != hdigest:
                rec.status = STATUS_NEEDS_REVIEW
                rec.reason = f"helper {hfile} changed after approval"
                rec.enabled = False
                return
        rec.status, rec.reason = STATUS_ACTIVE, ""
        try:
            rec.description = str(read_plugin_meta(path).get("description") or rec.description)
        except ValueError:
            pass

    def status(self) -> list[dict[str, Any]]:
        with self._lock:
            for rec in self._records.values():
                if rec.status == STATUS_ACTIVE:
                    self._verify(rec)
            return [rec.public() for rec in sorted(self._records.values(), key=lambda r: r.name)]

    # ----------------------------------------------------------- execution
    def get_setting(self, plugin_name: str, key: str, default: Any = None) -> Any:
        try:
            data = json.loads(self.settings_path.read_text(encoding="utf-8"))
            return (data.get(plugin_name) or {}).get(key, default)
        except (OSError, ValueError):
            return default

    def set_settings(self, plugin_name: str, values: dict[str, Any]) -> None:
        try:
            data = json.loads(self.settings_path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            data = {}
        data[plugin_name] = values
        self.settings_path.write_text(json.dumps(data, indent=2), encoding="utf-8")

    def _api(self, rec: UserPluginRecord) -> dict[str, Any]:
        def ask(prompt: str, images: list[bytes] | None = None) -> str:
            if self.ask_fn is None:
                raise RuntimeError("ask() is unavailable: no model callback configured")
            return self.ask_fn(str(prompt), images)

        def get_plugin_setting(key: str, default: Any = None) -> Any:
            return self.get_setting(rec.name, key, default)

        def confirm(title: str, detail: str, action: Callable[[], Any]) -> str:
            if not self._approved(f"{title}\n{detail}"):
                return "result=cancelled"
            return str(action())

        return {"ask": ask, "get_plugin_setting": get_plugin_setting, "confirm": confirm}

    def _load_module(self, rec: UserPluginRecord) -> Any:
        with self._lock:
            cached = self._modules.get(rec.name)
            if cached is not None:
                return cached
            path = self.directory / rec.file
            for h in rec.helpers:
                hpath = self.directory / h
                spec = importlib.util.spec_from_file_location(h[:-3], hpath)
                mod = importlib.util.module_from_spec(spec)
                sys.modules[h[:-3]] = mod
                try:
                    spec.loader.exec_module(mod)
                except Exception:
                    sys.modules.pop(h[:-3], None)
                    raise
            spec = importlib.util.spec_from_file_location(f"vc_user_plugin_{rec.name}", path)
            mod = importlib.util.module_from_spec(spec)
            if spec.loader is None:
                raise ValueError("cannot load plugin module")
            spec.loader.exec_module(mod)
            for key, fn in self._api(rec).items():
                setattr(mod, key, fn)
            self._modules[rec.name] = mod
            return mod

    def call(self, name: str, parameters: dict[str, Any] | None = None) -> str:
        with self._lock:
            rec = self._records.get(name)
            if rec is None or not rec.enabled:
                raise ValueError(f"user plugin {name!r} is not enabled")
            self._verify(rec)
            if rec.status != STATUS_ACTIVE:
                raise ValueError(rec.reason or rec.status)
            try:
                mod = self._load_module(rec)
            except Exception as exc:
                rec.status, rec.reason, rec.enabled = STATUS_ERROR, f"load failed: {type(exc).__name__}: {exc}", False
                self._save()
                return f"result=failed reason={type(exc).__name__}: {exc}"
            fn = getattr(mod, "run", None)
            if not callable(fn):
                return "result=failed reason=missing run()"

        args = parameters if isinstance(parameters, dict) else {}
        # Do not use `with ThreadPoolExecutor(...)`: its __exit__ waits for the
        # worker thread, which would make RUN_TIMEOUT_S meaningless for a slow
        # plugin. Shut down without waiting on timeout instead.
        pool = concurrent.futures.ThreadPoolExecutor(max_workers=1)
        try:
            future = pool.submit(fn, args)
            try:
                value = future.result(timeout=RUN_TIMEOUT_S)
            except concurrent.futures.TimeoutError:
                future.cancel()
                pool.shutdown(wait=False, cancel_futures=True)
                return f"result=failed reason=timeout after {RUN_TIMEOUT_S:g}s"
            except Exception as exc:
                pool.shutdown(wait=False, cancel_futures=True)
                return f"result=failed reason={type(exc).__name__}: {exc}"
            finally:
                pass
        finally:
            # Normal completion already finished the only worker.
            pool.shutdown(wait=False, cancel_futures=True)
        text = value if isinstance(value, str) else json.dumps(value, ensure_ascii=False, default=str)
        return text if len(text) <= 2000 else text[:1999] + "…"


def user_plugin_specs(manager: UserPluginManager) -> list[ToolSpec]:
    """Model-visible tool specs for enabled, hash-verified user plugins."""
    specs: list[ToolSpec] = []
    for rec in manager._records.values():
        if not rec.enabled:
            continue
        manager._verify(rec)
        if rec.status != STATUS_ACTIVE:
            continue
        params = {"type": "object", "properties": {}, "required": [], "additionalProperties": True}
        desc = rec.description or rec.summary or rec.name
        mutating = False
        try:
            meta = read_plugin_meta(manager.directory / rec.file)
            p = meta.get("parameters")
            if isinstance(p, dict) and p.get("type") == "object":
                params = p
            desc = str(meta.get("description") or desc)
            mutating = bool(meta.get("mutating", False))
        except ValueError:
            pass

        def make(name: str):
            async def handler(args: dict[str, Any], ctx: ToolContext) -> str:
                if ctx.dry_run:
                    return f"[dry-run] skipped user plugin {name}"
                return await asyncio.to_thread(manager.call, name, args)

            return handler

        specs.append(
            ToolSpec(
                name=rec.name,
                description=desc,
                parameters=params,
                handler=make(rec.name),
                mutating=mutating,
                source="user-plugin",
                untrusted=True,
            )
        )
    return specs


def create_plugin_draft(
    directory: str | os.PathLike,
    name: str,
    description: str = "",
) -> Path:
    """Write a reviewable plugin template into ``<directory>/drafts/<name>.py``.

    Never executes or enables the draft; installation still requires explicit
    approval and SHA-256 pinning through ``UserPluginManager``.
    """
    clean_name = re.sub(r"[^A-Za-z0-9_]+", "_", str(name or "").strip()).strip("_").lower()
    if not clean_name or not NAME_RE.match(clean_name):
        raise ValueError(f"Invalid plugin draft name: {name!r}")
    if clean_name in DEFAULT_RESERVED_NAMES:
        raise ValueError(f"Cannot draft plugin using reserved tool name: {clean_name!r}")
    desc = " ".join(str(description or f"Custom plugin {clean_name}").split())[:240]
    drafts_dir = Path(directory) / "drafts"
    drafts_dir.mkdir(parents=True, exist_ok=True)
    target = drafts_dir / f"{clean_name}.py"
    template = (
        '"""Reviewable VoxClick plugin draft (not active until explicitly approved)."""\n\n'
        "PLUGIN = {\n"
        f'    "name": {clean_name!r},\n'
        f'    "description": {desc!r},\n'
        '    "parameters": {"type": "object", "properties": {}, "required": []},\n'
        f'    "label": {clean_name.replace("_", " ").title()!r},\n'
        f'    "summary": {desc!r},\n'
        '    "risk": "Review before approving.",\n'
        "}\n\n\n"
        "def run(parameters: dict) -> str:\n"
        f'    raise NotImplementedError("Implement {clean_name} before approving.")\n'
    )
    target.write_text(template, encoding="utf-8")
    return target
