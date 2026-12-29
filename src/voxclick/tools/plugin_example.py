"""Example user plugin for VoxClick: how long this computer has been on.

Copy this file to ~/.voxclick/user-plugins/ (or anywhere), review and approve
it in the plugin manager, then switch it ON. Ask: "how long has my computer
been on?" Switching it OFF unregisters the tool.

Safety: a plugin runs with your own permissions. Only add code you wrote or
fully trust. The file's SHA-256 is pinned when you approve it: if you edit it
later, it is disabled until you review and approve the new version.
"""
import time

PLUGIN = {
    "name": "computer_uptime",
    "description": (
        "Tells how long this computer has been switched on since it last "
        "started (its uptime), and when it started. Use when the user asks "
        "how long the computer has been on or running."
    ),
    "parameters": {"type": "object", "properties": {}},
    "label": "Computer uptime",
    "summary": "Tells how long this computer has been on.",
    "risk": "Reads the system boot time only.",
    "mutating": False,
}


def run(parameters: dict) -> str:
    try:
        import psutil

        booted = psutil.boot_time()
    except Exception:
        # Fallback without third-party dependencies.
        try:
            import ctypes

            ms = ctypes.windll.kernel32.GetTickCount64()
            booted = time.time() - ms / 1000.0
        except Exception as exc:
            return f"result=failed reason={type(exc).__name__}"

    minutes = int((time.time() - booted) // 60)
    started = time.strftime("%Y-%m-%d %H:%M", time.localtime(booted))
    return (
        f"result=done uptime_hours={minutes // 60} "
        f"uptime_minutes={minutes % 60} started={started!r}"
    )
