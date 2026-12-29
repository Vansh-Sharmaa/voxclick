"""PC care diagnostics (OpenUltron-style, read-only and privacy-safe).

Reports disk space, memory, battery (where exposed by Windows), the top
processes by memory, and curated ``ms-settings:`` deep links for storage,
startup apps and Windows Update. Never deletes files or kills processes: those
stay behind the normal approval flow or the user's own hands.
"""

from __future__ import annotations

import ctypes
import os
import platform
import shutil
import subprocess
from dataclasses import dataclass


@dataclass(frozen=True)
class Link:
    title: str
    uri: str


CARE_LINKS: tuple[Link, ...] = (
    Link("Storage sense", "ms-settings:storagesense"),
    Link("Startup apps", "ms-settings:appsfeatures-start"),
    Link("Windows Update", "ms-settings:windowsupdate"),
    Link("Power & battery", "ms-settings:power"),
    Link("Taskbar", "ms-settings:taskbar"),
    Link("Apps", "ms-settings:appsfeatures"),
)


def _memory() -> dict:
    if platform.system() != "Windows":
        return {}
    try:
        class MEMORYSTATUSEX(ctypes.Structure):
            _fields_ = [
                ("dwLength", ctypes.c_ulong),
                ("dwMemoryLoad", ctypes.c_ulong),
                ("ullTotalPhys", ctypes.c_ulonglong),
                ("ullAvailPhys", ctypes.c_ulonglong),
                ("ullTotalPageFile", ctypes.c_ulonglong),
                ("ullAvailPageFile", ctypes.c_ulonglong),
                ("ullTotalVirtual", ctypes.c_ulonglong),
                ("ullAvailVirtual", ctypes.c_ulonglong),
                ("ullAvailExtendedVirtual", ctypes.c_ulonglong),
            ]

        m = MEMORYSTATUSEX()
        m.dwLength = ctypes.sizeof(MEMORYSTATUSEX)
        if not ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(m)):
            return {}
        return {
            "total_gb": round(m.ullTotalPhys / (1024 ** 3), 1),
            "free_gb": round(m.ullAvailPhys / (1024 ** 3), 1),
            "used_pct": int(m.dwMemoryLoad),
        }
    except Exception:
        return {}


def _top_processes(limit: int = 5) -> list[dict]:
    if platform.system() != "Windows":
        return []
    try:
        # CSV output of tasklist is locale-dependent in header names; parse by
        # column position from the standard /FO CSV /NH shape.
        out = subprocess.check_output(
            ["tasklist", "/FO", "CSV", "/NH"], text=True, encoding="utf-8", errors="replace", timeout=4
        )
        import csv
        from io import StringIO

        rows: list[dict] = []
        for row in csv.reader(StringIO(out)):
            if len(row) < 5:
                continue
            # tasklist prints e.g. "8 K" or "1,234,567 K"; some locales use
            # "." as the thousands separator. Keep only the numeric digits.
            mem = row[4].strip().upper().replace(",", "").replace(".", "").replace(" ", "")
            if mem.endswith("K"):
                mem = mem[:-1]
            if not mem.isdigit():
                continue
            kib = int(mem)
            rows.append({"name": row[0][:60], "mem_mb": round(kib / 1024, 1)})
        return sorted(rows, key=lambda r: r["mem_mb"], reverse=True)[:limit]
    except Exception:
        return []


def disk() -> dict[str, dict]:
    out: dict[str, dict] = {}
    for drive in ("C:\\", "D:\\"):
        if not os.path.exists(drive):
            continue
        try:
            usage = shutil.disk_usage(drive)
            out[drive[0]] = {
                "total_gb": round(usage.total / (1024 ** 3), 1),
                "free_gb": round(usage.free / (1024 ** 3), 1),
                "used_pct": round(100 * usage.used / max(usage.total, 1)),
            }
        except OSError:
            continue
    return out


def health() -> dict:
    """One read-only snapshot of the machine."""
    return {
        "os": f"{platform.system()} {platform.release()}",
        "disks": disk(),
        "memory": _memory(),
        "top_processes": _top_processes(),
        "links": [{"title": l.title, "uri": l.uri} for l in CARE_LINKS],
    }


def diagnose(question: str) -> dict:
    """Answer common PC-care questions with the right mix of numbers and links."""
    low = (question or "").lower()
    snap = health()
    want_link = any(w in low for w in ("where", "open", "settings", "change", "manage", "clear", "update", "startup"))
    links = snap["links"]
    if "storage" in low or "disk" in low or "space" in low:
        links = [l for l in links if l["title"] == "Storage sense"]
    elif "startup" in low or "boot" in low:
        links = [l for l in links if l["title"] == "Startup apps"]
    elif "update" in low:
        links = [l for l in links if l["title"] == "Windows Update"]
    elif "battery" in low or "power" in low:
        links = [l for l in links if l["title"] == "Power & battery"]
    return {"health": snap, "links": links if want_link else []}
