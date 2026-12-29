"""Desktop capability pack for Windows: screen, input, clipboard, windows,
media, notifications and Settings deep links.

Screen/input primitives reuse the existing ``act``, ``capture``, ``webcam``,
``windows_settings`` and ``open_links`` modules. Every action runs through
``ToolPipeline`` so mutating operations stay approval-gated; screen captures
and file outputs are confined to the workspace. Engine collaborators are
injectable so tests never touch the real desktop.
"""

from __future__ import annotations

import asyncio
import base64
import io
import math
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path
from typing import Any, Callable

from . import ToolUnavailable
from .registry import ToolSpec


def _default_grab_screen() -> tuple[Any, dict[str, int]]:
    try:
        import mss
    except ImportError as exc:
        raise ToolUnavailable("Screen capture needs the 'mss' package (pip install mss).") from exc
    from PIL import Image

    with mss.mss() as sct:
        monitor = sct.monitors[1]
        shot = sct.grab(monitor)
        img = Image.frombytes("RGB", shot.size, shot.bgra, "raw", "BGRX")
    info = {
        "left": int(monitor.get("left", 0)),
        "top": int(monitor.get("top", 0)),
        "width": int(monitor.get("width", img.width)),
        "height": int(monitor.get("height", img.height)),
    }
    return img, info


def _default_clipboard_get() -> str:
    try:
        import win32clipboard as cb
    except ImportError as exc:
        raise ToolUnavailable("Clipboard access needs pywin32.") from exc
    for _ in range(6):
        try:
            cb.OpenClipboard()
            break
        except Exception:
            time.sleep(0.03)
    else:
        raise ToolUnavailable("Could not open the Windows clipboard (it is busy).")
    try:
        if not cb.IsClipboardFormatAvailable(cb.CF_UNICODETEXT):
            return ""
        return str(cb.GetClipboardData(cb.CF_UNICODETEXT) or "")
    finally:
        try:
            cb.CloseClipboard()
        except Exception:
            pass


def _default_clipboard_set(text: str) -> None:
    try:
        import win32clipboard as cb
    except ImportError as exc:
        raise ToolUnavailable("Clipboard access needs pywin32.") from exc
    for _ in range(6):
        try:
            cb.OpenClipboard()
            break
        except Exception:
            time.sleep(0.03)
    else:
        raise ToolUnavailable("Could not open the Windows clipboard (it is busy).")
    try:
        cb.EmptyClipboard()
        cb.SetClipboardText(text, cb.CF_UNICODETEXT)
    finally:
        try:
            cb.CloseClipboard()
        except Exception:
            pass


def _default_list_windows() -> list[dict[str, Any]]:
    try:
        import win32gui
    except ImportError as exc:
        raise ToolUnavailable("Window enumeration needs pywin32.") from exc
    try:
        import win32process
    except ImportError:
        win32process = None  # type: ignore[assignment]
    foreground = win32gui.GetForegroundWindow()
    rows: list[dict[str, Any]] = []

    def _visit(hwnd: int, _extra: Any) -> bool:
        if len(rows) >= 200:
            return False
        if not win32gui.IsWindowVisible(hwnd):
            return True
        title = (win32gui.GetWindowText(hwnd) or "").strip()
        if not title:
            return True
        try:
            left, top, right, bottom = win32gui.GetWindowRect(hwnd)
        except Exception:
            left = top = right = bottom = 0
        pid = 0
        if win32process is not None:
            try:
                pid = int(win32process.GetWindowThreadProcessId(hwnd)[1])
            except Exception:
                pid = 0
        rows.append(
            {
                "hwnd": int(hwnd),
                "title": title[:200],
                "class": (win32gui.GetClassName(hwnd) or "")[:120],
                "pid": pid,
                "rect": [int(left), int(top), int(right), int(bottom)],
                "minimized": bool(win32gui.IsIconic(hwnd)),
                "foreground": hwnd == foreground,
            }
        )
        return True

    win32gui.EnumWindows(_visit, None)
    return rows


def _default_focus_window(hwnd: int) -> str:
    try:
        import win32con
        import win32gui
    except ImportError as exc:
        raise ToolUnavailable("Window focus needs pywin32.") from exc
    if not win32gui.IsWindow(hwnd):
        raise ToolUnavailable(f"No window exists with hwnd {hwnd}.")
    if win32gui.IsIconic(hwnd):
        win32gui.ShowWindow(hwnd, win32con.SW_RESTORE)
    try:
        win32gui.SetForegroundWindow(hwnd)
    except Exception:
        win32gui.BringWindowToTop(hwnd)
        win32gui.SetForegroundWindow(hwnd)
    return (win32gui.GetWindowText(hwnd) or "").strip()


def _default_open(target: str) -> None:
    os.startfile(target)  # type: ignore[attr-defined]


def _default_notify(title: str, message: str) -> None:
    def _q(value: str) -> str:
        return "'" + value.replace("'", "''") + "'"

    script = (
        "Add-Type -AssemblyName System.Windows.Forms;"
        "Add-Type -AssemblyName System.Drawing;"
        "$n = New-Object System.Windows.Forms.NotifyIcon;"
        "$n.Icon = [System.Drawing.SystemIcons]::Information;"
        "$n.Visible = $true;"
        f"$n.ShowBalloonTip(4000, {_q(title)}, {_q(message)}, [System.Windows.Forms.ToolTipIcon]::Info);"
        "Start-Sleep -Milliseconds 4500;"
        "$n.Dispose();"
    )
    encoded = base64.b64encode(script.encode("utf-16-le")).decode("ascii")
    creation = 0x08000000 if sys.platform == "win32" else 0
    proc = subprocess.run(
        ["powershell", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand", encoded],
        capture_output=True,
        timeout=10,
        check=False,
        creationflags=creation,
    )
    if proc.returncode != 0:
        err = proc.stderr.decode("utf-8", errors="replace").strip()[:200]
        raise ToolUnavailable(f"Windows notification failed: {err or 'powershell error'}")


class DesktopTools:
    def __init__(
        self,
        root: Any,
        *,
        backend: Any = None,
        screen_grab: Callable[[], Any] | None = None,
        clipboard_get: Callable[[], str] | None = None,
        clipboard_set: Callable[[str], None] | None = None,
        window_lister: Callable[[], list[dict[str, Any]]] | None = None,
        focus_window: Callable[[int], str] | None = None,
        opener: Callable[[str], None] | None = None,
        notifier: Callable[[str, str], None] | None = None,
        webcam_grab: Callable[..., Any] | None = None,
    ) -> None:
        self.root = Path(root).expanduser().resolve()
        self.root.mkdir(parents=True, exist_ok=True)
        self._backend = backend
        self._screen_grab = screen_grab or _default_grab_screen
        self._clipboard_get = clipboard_get or _default_clipboard_get
        self._clipboard_set = clipboard_set or _default_clipboard_set
        self._window_lister = window_lister or _default_list_windows
        self._focus_window = focus_window or _default_focus_window
        self._opener = opener or _default_open
        self._notifier = notifier or _default_notify
        self._webcam_grab = webcam_grab

    # --------------------------------------------------------------- helpers
    def _require_windows(self, feature: str) -> None:
        if sys.platform != "win32":
            raise ToolUnavailable(f"{feature} is only available on Windows.")

    def _input(self) -> Any:
        self._require_windows("Desktop input control")
        if self._backend is None:
            from ..act.windows import WindowsBackend

            self._backend = WindowsBackend()
        return self._backend

    def _emit(self, *events: Any) -> None:
        backend = self._input()
        for event in events:
            backend.post(event)

    def _path(self, raw: str, default_rel: str) -> str:
        text = str(raw or "").strip().replace("\\", "/")
        if not text:
            text = default_rel
        elif text.endswith("/") or text in (".", "tmp", "output"):
            text = text.rstrip("/") + "/" + Path(default_rel).name
        elif "/" not in text and not text.startswith("."):
            text = "tmp/" + text
        candidate = Path(text).expanduser()
        target = (candidate if candidate.is_absolute() else self.root / candidate).resolve()
        if not target.is_relative_to(self.root):
            raise PermissionError("Refused: path is outside the workspace.")
        if target.exists() and target.is_dir():
            target = target / Path(default_rel).name
        target.parent.mkdir(parents=True, exist_ok=True)
        return target.relative_to(self.root).as_posix()

    @staticmethod
    def _xy(x: Any, y: Any) -> tuple[float, float]:
        try:
            fx = float(x)
            fy = float(y)
        except (TypeError, ValueError) as exc:
            raise ToolUnavailable("x and y must be numbers in screen pixels.") from exc
        if not math.isfinite(fx) or not math.isfinite(fy):
            raise ToolUnavailable("x and y must be finite coordinates.")
        return fx, fy

    def _persist_image(self, raw: bytes, path: str, default_rel: str) -> dict[str, Any]:
        rel = self._path(path, default_rel)
        target = (self.root / rel).resolve()
        target.write_bytes(raw)
        return {
            "ok": True,
            "path": rel,
            "bytes": len(raw),
            "artifacts": [rel] if rel.startswith("output/") else [],
        }

    # --------------------------------------------------------------- actions
    async def screenshot(self, path: str = "") -> dict[str, Any]:
        self._require_windows("Desktop screenshot")
        from PIL import Image

        grabbed = await asyncio.to_thread(self._screen_grab)
        if isinstance(grabbed, tuple) and len(grabbed) == 2:
            image, info = grabbed
        else:
            image, info = grabbed, {}
        if not isinstance(image, Image.Image):
            raise ToolUnavailable("Screen capture did not return an image.")
        rel = self._path(path, "tmp/desktop-screenshot.jpg")
        target = (self.root / rel).resolve()
        fmt = "PNG" if target.suffix.lower() == ".png" else "JPEG"
        buffer = io.BytesIO()
        if fmt == "JPEG":
            image.convert("RGB").save(buffer, format="JPEG", quality=82, optimize=True)
        else:
            image.save(buffer, format="PNG", optimize=True)
        data = buffer.getvalue()
        if len(data) > 20 * 1024 * 1024:
            raise ToolUnavailable("Screenshot exceeded the 20 MB limit; use a smaller region or PNG/JPEG path.")
        target.write_bytes(data)
        result: dict[str, Any] = {
            "ok": True,
            "path": rel,
            "bytes": len(data),
            "width": image.width,
            "height": image.height,
            "artifacts": [rel] if rel.startswith("output/") else [],
            "message": f"Saved screen capture to {rel} ({image.width}x{image.height}).",
        }
        if info:
            result["monitor"] = info
        return result

    def click(self, x: Any, y: Any, *, button: str = "left", clicks: Any = 1) -> dict[str, Any]:
        fx, fy = self._xy(x, y)
        btn = str(button or "left").lower()
        if btn not in ("left", "right", "middle"):
            raise ToolUnavailable("button must be left, right or middle.")
        try:
            count = max(1, min(int(clicks or 1), 5))
        except (TypeError, ValueError):
            count = 1
        from ..act.events import OSEvent

        events: list[OSEvent] = [OSEvent(kind="mouse_move", x=fx, y=fy)]
        for _ in range(count):
            events.append(OSEvent(kind="mouse_down", x=fx, y=fy, button=btn))
            events.append(OSEvent(kind="mouse_up", x=fx, y=fy, button=btn))
            events.append(OSEvent(kind="sleep", ms=40))
        self._emit(*events)
        return {"ok": True, "action": "click", "x": fx, "y": fy, "button": btn, "clicks": count}

    def move(self, x: Any, y: Any) -> dict[str, Any]:
        fx, fy = self._xy(x, y)
        from ..act.events import OSEvent

        self._emit(OSEvent(kind="mouse_move", x=fx, y=fy))
        return {"ok": True, "action": "move", "x": fx, "y": fy}

    def drag(
        self,
        x1: Any,
        y1: Any,
        x2: Any,
        y2: Any,
        *,
        duration_ms: Any = 450,
        button: str = "left",
    ) -> dict[str, Any]:
        sx, sy = self._xy(x1, y1)
        ex, ey = self._xy(x2, y2)
        btn = str(button or "left").lower()
        if btn not in ("left", "right", "middle"):
            raise ToolUnavailable("button must be left, right or middle.")
        try:
            duration = max(0, min(int(duration_ms or 450), 5000))
        except (TypeError, ValueError):
            duration = 450
        from ..act.events import OSEvent

        steps = max(2, min(24, duration // 30 or 2))
        events: list[OSEvent] = [OSEvent(kind="mouse_move", x=sx, y=sy), OSEvent(kind="mouse_down", x=sx, y=sy, button=btn)]
        for i in range(1, steps + 1):
            t = i / steps
            events.append(OSEvent(kind="mouse_move", x=sx + (ex - sx) * t, y=sy + (ey - sy) * t))
            if duration:
                events.append(OSEvent(kind="sleep", ms=max(1, duration // steps)))
        events.append(OSEvent(kind="mouse_up", x=ex, y=ey, button=btn))
        self._emit(*events)
        return {"ok": True, "action": "drag", "from": [sx, sy], "to": [ex, ey], "button": btn, "duration_ms": duration}

    def scroll(
        self,
        *,
        direction: str = "down",
        amount: Any = 3,
        x: Any = None,
        y: Any = None,
        selector: str = "",
    ) -> dict[str, Any]:
        if str(selector or "").strip():
            raise ToolUnavailable("Desktop scroll uses screen coordinates, not a browser CSS selector.")
        from ..act.events import OSEvent

        try:
            lines = max(1, min(int(amount or 3), 50))
        except (TypeError, ValueError):
            lines = 3
        fx = float(x) if x is not None and str(x) != "" else None
        fy = float(y) if y is not None and str(y) != "" else None
        if fx is not None and fy is not None:
            self._xy(fx, fy)
        direct = str(direction or "down").lower()
        dx = 0
        dy = 0
        if direct == "up":
            dy = lines
        elif direct == "down":
            dy = -lines
        elif direct == "left":
            dx = lines
        elif direct == "right":
            dx = -lines
        else:
            raise ToolUnavailable("direction must be up, down, left or right.")
        self._emit(OSEvent(kind="scroll", x=fx, y=fy, dx=dx, dy=dy))
        return {"ok": True, "action": "scroll", "direction": direct, "lines": lines, "x": fx, "y": fy}

    def type_text(self, text: Any) -> dict[str, Any]:
        payload = "" if text is None else str(text)
        if not payload:
            raise ToolUnavailable("desktop_type requires non-empty text.")
        if len(payload) > 20000:
            raise ToolUnavailable("desktop_type text is limited to 20000 characters.")
        from ..act.events import OSEvent

        self._emit(OSEvent(kind="unicode", text=payload))
        return {"ok": True, "action": "type", "length": len(payload)}

    def _tap_key(self, key: str) -> None:
        from ..act.events import OSEvent
        from ..act.keys import KEY_CODES

        self._emit(
            OSEvent(kind="key_down", key=key, keycode=int(KEY_CODES.get(key, 0))),
            OSEvent(kind="key_up", key=key, keycode=int(KEY_CODES.get(key, 0))),
        )

    def hotkey(self, combo: Any) -> dict[str, Any]:
        raw = str(combo or "").strip()
        if not raw:
            raise ToolUnavailable("hotkey requires a key combo such as 'ctrl+s' or 'enter'.")
        from ..act.events import OSEvent
        from ..act.keys import KEY_CODES, parse_combo

        keys = parse_combo(raw)
        if not keys:
            raise ToolUnavailable(f"Unknown key combo: {raw!r}. Examples: ctrl+s, alt+tab, cmd+r, enter.")
        down = [
            OSEvent(kind="key_down", key=k, keycode=int(KEY_CODES.get(k, 0)))
            for k in keys
        ]
        up = [
            OSEvent(kind="key_up", key=k, keycode=int(KEY_CODES.get(k, 0)))
            for k in reversed(keys)
        ]
        self._emit(*down, *up)
        return {"ok": True, "action": "hotkey", "keys": keys}

    def clipboard_get(self) -> dict[str, Any]:
        self._require_windows("Clipboard access")
        text = str(self._clipboard_get() or "")
        return {"ok": True, "text": text, "length": len(text)}

    def clipboard_set(self, text: Any) -> dict[str, Any]:
        self._require_windows("Clipboard access")
        payload = "" if text is None else str(text)
        if len(payload) > 200000:
            raise ToolUnavailable("Clipboard text is limited to 200000 characters.")
        self._clipboard_set(payload)
        return {"ok": True, "action": "clipboard_set", "length": len(payload)}

    def windows(self, query: str = "") -> dict[str, Any]:
        self._require_windows("Window enumeration")
        rows = list(self._window_lister() or [])
        clean = str(query or "").strip().lower()
        if clean:
            rows = [
                row
                for row in rows
                if clean in str(row.get("title", "")).lower() or clean in str(row.get("class", "")).lower()
            ]
        return {"windows": rows[:100], "count": len(rows)}

    def focus(self, *, hwnd: Any = None, title: str = "") -> dict[str, Any]:
        self._require_windows("Window focus")
        target_hwnd: int | None = None
        window_title = ""
        if hwnd is not None and str(hwnd) != "":
            try:
                target_hwnd = int(hwnd)
            except (TypeError, ValueError) as exc:
                raise ToolUnavailable("hwnd must be an integer window handle.") from exc
        else:
            needle = str(title or "").strip().lower()
            if not needle:
                raise ToolUnavailable("desktop_focus requires hwnd or a title substring.")
            matches = [w for w in (self._window_lister() or []) if needle in str(w.get("title", "")).lower()]
            if not matches:
                raise ToolUnavailable(f"No open window title contains {title!r}.")
            preferred = next((w for w in matches if w.get("foreground") is False), matches[0])
            target_hwnd = int(preferred["hwnd"])
            window_title = str(preferred.get("title", ""))
        focused_title = str(self._focus_window(target_hwnd) or window_title)
        return {"ok": True, "action": "focus", "hwnd": target_hwnd, "title": focused_title}

    def launch(self, target: Any) -> dict[str, Any]:
        self._require_windows("Launching apps and links")
        raw = str(target or "").strip()
        if not raw:
            raise ToolUnavailable("desktop_launch requires a URL, ms-settings URI, file/folder path or executable.")
        from .. import open_links

        resolved = raw
        path = Path(raw).expanduser()
        if path.exists() and not raw.lower().startswith(("http://", "https://", "mailto:")):
            resolved = str(path.resolve())
        elif "://" in raw or raw.startswith(("ms-settings:", "mailto:")):
            err = open_links.link_error(raw)
            if err:
                raise ToolUnavailable(err)
        elif open_links.SCHEME.match(raw) and not (len(raw) >= 3 and raw[1] == ":" and raw[0].isalpha()):
            err = open_links.link_error(raw)
            if err:
                raise ToolUnavailable(err)
        else:
            explicit = open_links.instant_link(raw)
            if explicit and explicit.startswith(("http://", "https://")):
                err = open_links.link_error(explicit)
                if err:
                    raise ToolUnavailable(err)
                resolved = explicit
            else:
                found = shutil.which(raw)
                if not found:
                    raise ToolUnavailable(
                        f"Nothing to launch for {raw!r}: not an existing path, executable on PATH, or URL."
                    )
                resolved = found
        self._opener(resolved)
        return {"ok": True, "action": "launch", "target": resolved}

    def media(self, action: Any) -> dict[str, Any]:
        key_map = {
            "play_pause": "mediaplaypause",
            "playpause": "mediaplaypause",
            "play": "mediaplaypause",
            "pause": "mediaplaypause",
            "next": "medianext",
            "previous": "mediaprev",
            "prev": "mediaprev",
            "stop": "mediastop",
        }
        key = key_map.get(str(action or "").strip().lower().replace("-", "_").replace(" ", "_"))
        if not key:
            raise ToolUnavailable("desktop_media action must be play_pause, next, previous or stop.")
        self._tap_key(key)
        return {"ok": True, "action": "media", "command": str(action)}

    def volume(self, *, action: Any = "up", steps: Any = 2) -> dict[str, Any]:
        kind = str(action or "up").strip().lower()
        if kind not in ("up", "down", "mute"):
            raise ToolUnavailable("desktop_volume action must be up, down or mute.")
        if kind == "mute":
            self._tap_key("mute")
            return {"ok": True, "action": "volume", "command": "mute"}
        try:
            count = max(1, min(int(steps or 2), 20))
        except (TypeError, ValueError):
            count = 2
        vk = "volumeup" if kind == "up" else "volumedown"
        for _ in range(count):
            self._tap_key(vk)
        return {"ok": True, "action": "volume", "command": kind, "steps": count}

    def open_settings(self, query: Any) -> dict[str, Any]:
        self._require_windows("Windows Settings deep links")
        from .. import windows_settings

        clean = str(query or "").strip()
        if not clean:
            raise ToolUnavailable("desktop_open_settings requires a setting topic like 'Bluetooth' or 'display'.")
        match = windows_settings.resolve(clean)
        if match is None:
            raise ToolUnavailable(
                f"No Windows Settings page matched {clean!r}. Try display, sound, bluetooth, wi-fi, privacy or updates."
            )
        title, uri, confidence = match
        err = None
        from .. import open_links

        err = open_links.link_error(uri)
        if err:
            raise ToolUnavailable(err)
        self._opener(uri)
        return {"ok": True, "action": "open_settings", "title": title, "uri": uri, "confidence": round(float(confidence), 2)}

    async def notify(self, title: Any, message: Any = "") -> dict[str, Any]:
        self._require_windows("Windows notifications")
        clean_title = " ".join(str(title or "").split())[:120]
        clean_message = " ".join(str(message or "").split())[:400]
        if not clean_title and not clean_message:
            raise ToolUnavailable("desktop_notify requires a title or message.")
        if not clean_title:
            clean_title = "VoxClick"
        await asyncio.to_thread(self._notifier, clean_title, clean_message)
        return {"ok": True, "action": "notify", "title": clean_title, "message": clean_message}

    async def webcam_snapshot(
        self,
        *,
        index: Any = 0,
        mirror: Any = True,
        width: Any = 960,
        path: str = "",
    ) -> dict[str, Any]:
        try:
            cam_index = max(0, min(int(index or 0), 9))
            cam_width = max(320, min(int(width or 960), 1920))
        except (TypeError, ValueError):
            raise ToolUnavailable("index and width must be integers.") from None
        grab = self._webcam_grab
        if grab is None:
            from .. import webcam

            grab = webcam.grab
        try:
            frame = await asyncio.to_thread(grab, cam_index, width=cam_width, mirror=bool(mirror))
        except Exception as exc:
            name = type(exc).__name__
            if name == "WebcamError":
                raise ToolUnavailable(str(exc)) from exc
            raise
        raw = getattr(frame, "jpeg", None)
        if not raw:
            raise ToolUnavailable("Webcam returned no JPEG frame.")
        rel = self._path(path, "tmp/webcam-snapshot.jpg")
        target = (self.root / rel).resolve()
        target.write_bytes(raw)
        return {
            "ok": True,
            "path": rel,
            "bytes": len(raw),
            "width": int(getattr(frame, "width", 0) or 0),
            "height": int(getattr(frame, "height", 0) or 0),
            "artifacts": [rel] if rel.startswith("output/") else [],
            "message": f"Saved webcam snapshot to {rel}.",
        }


def desktop_specs(tools: DesktopTools) -> list[ToolSpec]:
    return [
        ToolSpec(
            name="desktop_screenshot",
            description="Capture the primary Windows desktop screen and save it inside the workspace (default tmp/desktop-screenshot.jpg).",
            parameters={
                "type": "object",
                "properties": {
                    "path": {"type": "string", "description": "Workspace path; ends with .png for PNG or .jpg for JPEG."},
                },
            },
            handler=lambda a, _c: tools.screenshot(path=a.get("path", "")),
            mutating=True,
            source="plugin:desktop",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_click",
            description="Move the mouse and click at screen pixel coordinates on Windows.",
            parameters={
                "type": "object",
                "properties": {
                    "x": {"type": "number"},
                    "y": {"type": "number"},
                    "button": {"type": "string", "description": "left|right|middle."},
                    "clicks": {"type": "integer", "description": "1-5 clicks (2 = double-click)."},
                },
                "required": ["x", "y"],
            },
            handler=lambda a, _c: tools.click(a.get("x"), a.get("y"), button=a.get("button", "left"), clicks=a.get("clicks", 1)),
            mutating=True,
            source="plugin:desktop",
            risk="high",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_move",
            description="Move the mouse cursor to screen pixel coordinates on Windows.",
            parameters={
                "type": "object",
                "properties": {"x": {"type": "number"}, "y": {"type": "number"}},
                "required": ["x", "y"],
            },
            handler=lambda a, _c: tools.move(a.get("x"), a.get("y")),
            mutating=True,
            source="plugin:desktop",
            risk="low",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_drag",
            description="Press and drag the mouse between two screen pixel coordinates.",
            parameters={
                "type": "object",
                "properties": {
                    "x1": {"type": "number"},
                    "y1": {"type": "number"},
                    "x2": {"type": "number"},
                    "y2": {"type": "number"},
                    "duration_ms": {"type": "integer"},
                    "button": {"type": "string"},
                },
                "required": ["x1", "y1", "x2", "y2"],
            },
            handler=lambda a, _c: tools.drag(
                a.get("x1"),
                a.get("y1"),
                a.get("x2"),
                a.get("y2"),
                duration_ms=a.get("duration_ms", 450),
                button=a.get("button", "left"),
            ),
            mutating=True,
            source="plugin:desktop",
            risk="high",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_scroll",
            description="Scroll the mouse wheel at optional screen coordinates (up/down/left/right).",
            parameters={
                "type": "object",
                "properties": {
                    "direction": {"type": "string", "description": "up|down|left|right."},
                    "amount": {"type": "integer", "description": "Wheel lines (default 3)."},
                    "x": {"type": "number"},
                    "y": {"type": "number"},
                },
            },
            handler=lambda a, _c: tools.scroll(
                direction=a.get("direction", "down"),
                amount=a.get("amount", 3),
                x=a.get("x"),
                y=a.get("y"),
                selector=a.get("selector", ""),
            ),
            mutating=True,
            source="plugin:desktop",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_type",
            description="Type Unicode text into the currently focused window (supports emoji and newlines).",
            parameters={
                "type": "object",
                "properties": {"text": {"type": "string"}},
                "required": ["text"],
            },
            handler=lambda a, _c: tools.type_text(a.get("text", "")),
            mutating=True,
            source="plugin:desktop",
            risk="high",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_hotkey",
            description="Press a key or hotkey combo like 'enter', 'ctrl+s', 'alt+tab', 'cmd+r', 'ctrl+shift+esc'.",
            parameters={
                "type": "object",
                "properties": {"combo": {"type": "string"}},
                "required": ["combo"],
            },
            handler=lambda a, _c: tools.hotkey(a.get("combo", "")),
            mutating=True,
            source="plugin:desktop",
            risk="high",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_clipboard_get",
            description="Read Unicode text from the Windows clipboard.",
            parameters={"type": "object", "properties": {}},
            handler=lambda _a, _c: tools.clipboard_get(),
            source="plugin:desktop",
            untrusted=True,
            risk="low",
            parallel_safe=True,
        ),
        ToolSpec(
            name="desktop_clipboard_set",
            description="Replace the Windows clipboard with Unicode text.",
            parameters={
                "type": "object",
                "properties": {"text": {"type": "string"}},
                "required": ["text"],
            },
            handler=lambda a, _c: tools.clipboard_set(a.get("text", "")),
            mutating=True,
            source="plugin:desktop",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_windows",
            description="List visible top-level Windows windows (hwnd, title, class, pid, rect, minimized, foreground), optionally filtered.",
            parameters={
                "type": "object",
                "properties": {"query": {"type": "string", "description": "Filter by title or class substring."}},
            },
            handler=lambda a, _c: tools.windows(a.get("query", "")),
            source="plugin:desktop",
            untrusted=True,
            risk="low",
            parallel_safe=True,
        ),
        ToolSpec(
            name="desktop_focus",
            description="Restore and bring a window to the foreground by hwnd or title substring.",
            parameters={
                "type": "object",
                "properties": {
                    "hwnd": {"type": "integer"},
                    "title": {"type": "string", "description": "Title substring used when hwnd is omitted."},
                },
            },
            handler=lambda a, _c: tools.focus(hwnd=a.get("hwnd"), title=a.get("title", "")),
            mutating=True,
            source="plugin:desktop",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_launch",
            description="Open an http(s)/mailto URL, validated ms-settings page, existing file/folder path, or executable on PATH.",
            parameters={
                "type": "object",
                "properties": {"target": {"type": "string"}},
                "required": ["target"],
            },
            handler=lambda a, _c: tools.launch(a.get("target", "")),
            mutating=True,
            source="plugin:desktop",
            risk="medium",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_media",
            description="Control system media playback: play_pause, next, previous, stop.",
            parameters={
                "type": "object",
                "properties": {"action": {"type": "string"}},
                "required": ["action"],
            },
            handler=lambda a, _c: tools.media(a.get("action", "")),
            mutating=True,
            source="plugin:desktop",
            risk="low",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_volume",
            description="Adjust system volume: up, down (by steps) or mute toggle.",
            parameters={
                "type": "object",
                "properties": {
                    "action": {"type": "string", "description": "up|down|mute."},
                    "steps": {"type": "integer", "description": "Volume key presses (1-20, default 2)."},
                },
            },
            handler=lambda a, _c: tools.volume(action=a.get("action", "up"), steps=a.get("steps", 2)),
            mutating=True,
            source="plugin:desktop",
            risk="low",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_open_settings",
            description="Open the matching Windows Settings page (ms-settings deep link) for a topic like Bluetooth, display or sound.",
            parameters={
                "type": "object",
                "properties": {"query": {"type": "string"}},
                "required": ["query"],
            },
            handler=lambda a, _c: tools.open_settings(a.get("query", "")),
            mutating=True,
            source="plugin:desktop",
            risk="low",
            parallel_safe=False,
        ),
        ToolSpec(
            name="desktop_notify",
            description="Show a Windows desktop notification balloon with a title and message.",
            parameters={
                "type": "object",
                "properties": {
                    "title": {"type": "string"},
                    "message": {"type": "string"},
                },
                "required": ["title"],
            },
            handler=lambda a, _c: tools.notify(a.get("title", ""), a.get("message", "")),
            mutating=True,
            source="plugin:desktop",
            risk="low",
            parallel_safe=False,
        ),
        ToolSpec(
            name="webcam_snapshot",
            description="Capture one frame from the webcam and save a JPEG inside the workspace.",
            parameters={
                "type": "object",
                "properties": {
                    "index": {"type": "integer", "description": "Camera index (default 0)."},
                    "mirror": {"type": "boolean"},
                    "width": {"type": "integer"},
                    "path": {"type": "string", "description": "Workspace path (default tmp/webcam-snapshot.jpg)."},
                },
            },
            handler=lambda a, _c: tools.webcam_snapshot(
                index=a.get("index", 0),
                mirror=a.get("mirror", True),
                width=a.get("width", 960),
                path=a.get("path", ""),
            ),
            mutating=True,
            source="plugin:desktop",
            risk="medium",
            parallel_safe=False,
        ),
    ]
