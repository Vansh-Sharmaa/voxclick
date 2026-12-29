"""Windows Settings deep-link index (inspired by Buddy's SettingsIndex).

"Where do I turn on Night Shift?" / "open Windows settings for Bluetooth" ->
the exact ``ms-settings:`` page, so the assistant can open the right pane and
point at the control instead of giving a multi-step recipe.
"""

from __future__ import annotations

import re
from difflib import SequenceMatcher

# (title, keywords, ms-settings URI)
SETTINGS: tuple[tuple[str, tuple[str, ...], str], ...] = (
    ("Display", ("display", "screen", "resolution", "scale"), "ms-settings:display"),
    ("Night light", ("night light", "night shift", "blue light", "warm screen"), "ms-settings:display-nightlight"),
    ("Brightness", ("brightness", "dim screen"), "ms-settings:display-brightness"),
    ("Notifications", ("notification", "notifications", "alerts", "do not disturb", "focus assist"), "ms-settings:notifications"),
    ("Focus", ("focus", "focus assist", "do not disturb"), "ms-settings:focus"),
    ("Sound", ("sound", "volume", "audio", "speaker", "output device"), "ms-settings:sound"),
    ("Bluetooth", ("bluetooth", "pair", "headphones", "wireless"), "ms-settings:bluetooth"),
    ("Devices", ("devices", "mouse", "touchpad", "keyboard", "printer"), "ms-settings:devices"),
    ("Mouse", ("mouse", "pointer", "pointer speed", "scroll wheel"), "ms-settings:mousetouchpad"),
    ("Touchpad", ("touchpad", "trackpad", "tap to click"), "ms-settings:devices-touchpad"),
    ("Keyboard", ("keyboard", "typing", "key repeat", "sticky keys"), "ms-settings:keyboard"),
    ("Network & internet", ("network", "internet", "wi-fi", "wifi", "ethernet", "vpn", "proxy"), "ms-settings:network"),
    ("Wi-Fi", ("wi-fi", "wifi", "wireless network", "hotspot"), "ms-settings:network-wifi"),
    ("VPN", ("vpn", "virtual private network"), "ms-settings:network-vpn"),
    ("Apps", ("apps", "installed apps", "uninstall", "app permissions"), "ms-settings:appsfeatures"),
    ("Startup", ("startup", "start up", "autostart", "run at login"), "ms-settings:appsfeatures-start"),
    ("Accounts", ("account", "accounts", "sign in", "profile", "microsoft account"), "ms-settings:accounts"),
    ("Sign-in options", ("sign in", "password", "pin", "windows hello", "face", "fingerprint"), "ms-settings:signinoptions"),
    ("Privacy & security", ("privacy", "security", "permissions", "camera access", "microphone access"), "ms-settings:privacy"),
    ("Camera privacy", ("camera permission", "camera access", "let apps use camera"), "ms-settings:privacy-webcam"),
    ("Microphone privacy", ("microphone permission", "microphone access", "let apps use microphone"), "ms-settings:privacy-microphone"),
    ("Location", ("location", "gps", "location permission"), "ms-settings:privacy-location"),
    ("Windows Update", ("windows update", "updates", "update windows"), "ms-settings:windowsupdate"),
    ("System", ("system", "about", "device name", "specs"), "ms-settings:system"),
    ("About", ("about", "device name", "windows version", "specs"), "ms-settings:about"),
    ("Power", ("power", "sleep", "hibernate", "battery", "power mode"), "ms-settings:power"),
    ("Battery", ("battery", "battery saver", "battery health"), "ms-settings:power"),
    ("Storage", ("storage", "disk space", "free space", "clean up"), "ms-settings:storagesense"),
    ("Colors", ("colors", "theme", "dark mode", "light mode", "accent color", "transparency"), "ms-settings:colors"),
    ("Personalization", ("personalization", "wallpaper", "background", "theme", "lock screen"), "ms-settings:personalization"),
    ("Lock screen", ("lock screen", "screensaver", "wallpaper"), "ms-settings:lockscreen"),
    ("Taskbar", ("taskbar", "start menu", "task view", "tray", "system tray"), "ms-settings:taskbar"),
    ("Multitasking", ("multitasking", "snap windows", "snap layouts", "virtual desktops"), "ms-settings:multitasking"),
    ("Time & language", ("time", "date", "language", "region", "keyboard layout"), "ms-settings:time"),
    ("Date & time", ("date", "time", "time zone", "clock"), "ms-settings:dateandtime"),
    ("Language", ("language", "languages", "add language", "spelling"), "ms-settings:regionlanguage"),
    ("Ease of Access", ("accessibility", "ease of access", "narrator", "magnifier", "text size"), "ms-settings:easeofaccess"),
    ("Narrator", ("narrator", "screen reader"), "ms-settings:easeofaccess-narrator"),
    ("Gaming", ("gaming", "game bar", "game mode", "captures"), "ms-settings:gaming"),
    ("Phone", ("phone", "phone link", "linked phone"), "ms-settings:mobile-devices"),
    ("Devices & printers", ("printer", "printers", "scanner"), "ms-settings:printers"),
    ("Discord / Voice", ("voice", "speech", "voice typing", "text to speech"), "ms-settings:speech"),
)

_QUESTION_RE = re.compile(
    r"^\s*(?:where\s+(?:do\s+i|can\s+i|is|are)|"
    r"how\s+(?:do\s+i|can\s+i)\s+(?:turn\s+on|turn\s+off|enable|disable|change|set|find)|"
    r"show\s+me\s+where|take\s+me\s+to)\b",
    re.I,
)
_EXPLICIT_RE = re.compile(r"^\s*open\s+windows\s+settings\s+(?:for|to|page)\b", re.I)
# A compound request ("open settings and turn on dark mode") needs the model,
# not a single deep link: it must actually change the toggle.
_COMPOUND_RE = re.compile(r"\b(?:and|then|but|so|after|before)\b|[,;:!]", re.I)
_TOPIC_WORDS = frozenset(
    kw for _, keywords, _ in SETTINGS for kw in keywords if len(kw) >= 3
)


def is_settings_lookup(text: str) -> bool:
    """Whether the user is asking where a Windows setting lives (not changing it)."""
    low = " ".join((text or "").lower().split())
    if not low or _COMPOUND_RE.search(low):
        return False
    if "ms-settings:" in low or _EXPLICIT_RE.match(low):
        return True
    if not _QUESTION_RE.match(low):
        return False
    return "setting" in low or any(kw in low for kw in _TOPIC_WORDS)


def resolve(query: str) -> tuple[str, str, float] | None:
    """Return ``(title, uri, confidence)`` for the best matching Settings page."""
    q = (query or "").lower()
    if not q:
        return None
    best: tuple[str, str, float] | None = None
    for title, keywords, uri in SETTINGS:
        score = 0.0
        for kw in keywords:
            if kw in q:
                score = max(score, 0.6 + 0.4 * (len(kw) / max(len(q), 1)))
                if len(kw.split()) >= 2 and kw in q:
                    score += 0.15
        title_score = SequenceMatcher(None, q, title.lower()).ratio()
        score = max(score, title_score)
        if score >= 0.55 and (best is None or score > best[2]):
            best = (title, uri, round(score, 3))
    return best
