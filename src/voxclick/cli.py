"""voxclick run | doctor | replay | bench | serve | mcp | update"""

from __future__ import annotations

import argparse
import asyncio
import errno
import json
import os
import sys
import time
from contextlib import aclosing
from pathlib import Path
from typing import TextIO

from . import __version__, provider_catalog
from .config import Config, ConfigError, load_config, split_spec


def _catalog_spec(provider_id: str) -> str:
    """vendor:default_model from providers.json (the one table all clients read)."""
    vendor = (provider_catalog.provider(provider_id) or {}).get("vendor") or provider_id
    model = provider_catalog.default_model(provider_id)
    return f"{vendor}:{model}" if model else str(vendor)


DEFAULT_PING_MODELS = {
    provider_id: _catalog_spec(provider_id)
    for provider_id in ("openai", "anthropic", "gemini", "openrouter", "deepseek")
}


# --------------------------------------------------------------------- helpers
def _apply_key_envs(cfg: Config, pairs: list[str] | None) -> None:
    for pair in pairs or []:
        vendor, sep, env = pair.partition("=")
        if not sep or not env:
            raise SystemExit(f"--key-env expects VENDOR=ENV_NAME, got {pair!r}")
        cfg.set_key_env(vendor.strip().lower(), env.strip())


def _config_from_args(args) -> Config:
    overrides = {
        "provider": getattr(args, "provider", None),
        "decider": getattr(args, "decider", None),
        "max_turns": getattr(args, "max_turns", None),
        "fps": getattr(args, "fps", None),
        "display": getattr(args, "display", None),
        "stt": getattr(args, "stt", None),
        "stt_language": getattr(args, "stt_language", None),
        "language": getattr(args, "language", None),
        "voice_profile": getattr(args, "voice_profile", None),
        "plans": getattr(args, "plans", None),
        "named_tools": getattr(args, "named_tools", None),
        "wake_word": (
            "" if getattr(args, "no_wake_word", False) else getattr(args, "wake_word", None)
        ),
        "runs_dir": getattr(args, "runs_dir", None),
        "pointer": getattr(args, "pointer", None),
        "approval_mode": getattr(args, "approval", None),
        "phone_port": getattr(args, "phone_port", None),
    }
    cfg = load_config(getattr(args, "config", None), overrides)
    from .audio.stt import normalize_language

    try:
        cfg.stt_language = normalize_language(cfg.stt_language)
    except ValueError as exc:
        raise SystemExit(str(exc)) from None
    if getattr(args, "exclude_app", None):
        cfg.exclude_bundle_ids = list(cfg.exclude_bundle_ids) + list(args.exclude_app)
    _apply_key_envs(cfg, getattr(args, "key_env", None))
    return cfg


def _key_vendor(spec: str) -> str | None:
    """The vendor whose key a spec needs (None = no key needed)."""
    vendor, rest = split_spec(spec)
    if vendor in {
        "local",
        "local-only",
        "local-live",
        "offline",
        "heuristic",
        "none",
        "fake",
        "nemotron",
        "ollama",
        "lmstudio",
        "vllm",
        "llama-local",
        "llama-cpp",
        "openai-compatible",
        "whisper-local",
        "chatgpt",
        "codex",
        "claude-plan",
        "claude-code",
        "parakeet",
        "canary",
        "whisper",
    }:
        return None
    if vendor == "structured":
        return _key_vendor(rest)
    if vendor in {"jev", "typesafe"} and rest.startswith("openrouter:"):
        return "openrouter"
    return {
        "openai-decisions": "openai",
        "decisions": "openai",
        "jev": "typesafe",
        "claude": "anthropic",
        "google": "gemini",
        "gemini-live": "gemini",
        "gemini-computer-use": "gemini",
        "openai-responses": "openai",
        "openai-realtime": "openai",
        "realtime": "openai",
        "qwen": "dashscope",
        "qwen-omni": "dashscope",
        "opencode": "opencode",
        "opencode-zen": "opencode",
        "zen": "opencode",
    }.get(vendor, vendor)


def _vendor_has_key(cfg: Config, spec: str) -> bool:
    key_vendor = _key_vendor(spec)
    return key_vendor is None or cfg.api_key(key_vendor) is not None


# ---------------------------------------------------------------------- doctor
def _perm_checks_windows() -> list[tuple[str, str, str]]:
    """Windows has no TCC-style permission prompts; report what applies."""
    rows = []
    try:
        import ctypes

        elevated = bool(ctypes.windll.shell32.IsUserAnAdmin())
    except Exception:
        elevated = False
    rows.append(("Screen capture", "ok", "capture (no permission prompt on Windows)"))
    rows.append(
        (
            "Input injection",
            "ok" if elevated else "limited",
            "--live" + ("" if elevated else " (elevated targets need running as administrator)"),
        )
    )
    try:
        import sounddevice  # noqa: F401

        rows.append(("Microphone", "ok", "--voice (optional extra installed)"))
    except Exception:
        rows.append(("Microphone", "not checked", "--voice needs pip install 'voxclick[voice]'"))
    return rows


def _perm_checks_macos() -> list[tuple[str, str, str]]:
    rows = []
    try:
        import Quartz as Q

        rows.append(("Screen Recording", "ok" if Q.CGPreflightScreenCaptureAccess() else "MISSING", "capture"))
        rows.append(
            (
                "Input Monitoring",
                "ok" if Q.CGPreflightListenEventAccess() else "MISSING",
                "user-input interrupt, Esc x2",
            )
        )
        rows.append(("Post events", "ok" if Q.CGPreflightPostEventAccess() else "MISSING", "--live injection"))
    except Exception as exc:
        rows.append(("Quartz", f"ERROR {exc}", ""))
    from .act.ax import is_trusted

    rows.append(("Accessibility", "ok" if is_trusted() else "MISSING", "AX inspect, --live injection"))
    try:
        import AVFoundation as AV

        status = AV.AVCaptureDevice.authorizationStatusForMediaType_(AV.AVMediaTypeAudio)
        names = {0: "not asked yet", 1: "restricted", 2: "DENIED", 3: "ok"}
        rows.append(("Microphone", names.get(int(status), str(status)), "--voice"))
    except Exception as exc:
        rows.append(("Microphone", f"unknown ({type(exc).__name__})", "--voice"))
    return rows


def _perm_checks() -> list[tuple[str, str, str]]:
    if sys.platform == "win32":
        return _perm_checks_windows()
    return _perm_checks_macos()


def _ping_specs(cfg: Config) -> list[str]:
    from .providers import VENDORS

    # Match adapters, not keys: Gemini Live shares a key with the text adapter.
    selected, _ = split_spec(cfg.provider)
    return [
        cfg.provider if VENDORS.get(selected) == VENDORS[vendor] else default
        for vendor, default in DEFAULT_PING_MODELS.items()
        if cfg.api_key(vendor)
    ]


async def _ping(spec: str, cfg: Config) -> tuple[bool, str]:
    from .providers import get_provider
    from .providers.base import Message

    try:
        p = get_provider(spec, cfg)
        t0 = time.perf_counter()
        first = None
        text = ""
        async for chunk in p.stream([Message("user", "Reply with the single word: ok")], max_tokens=20):
            if first is None:
                first = (time.perf_counter() - t0) * 1000
            text += chunk
        total = (time.perf_counter() - t0) * 1000
        if not text.strip():
            return False, "FAIL no text returned within the 20-token ping limit"
        return True, f"ok  first token {first or 0:.0f} ms, total {total:.0f} ms, reply {text.strip()[:20]!r}"
    except Exception as exc:
        return False, f"FAIL {type(exc).__name__}: {str(exc)[:160]}"


def _is_loopback(url: str) -> bool:
    import ipaddress
    from urllib.parse import urlparse

    host = (urlparse(url).hostname or "").strip().lower()
    if host in {"localhost", "::1"} or host.endswith(".localhost"):
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def _local_server_status(r, url: str) -> str:
    if r.status_code != 200:
        return f"HTTP {r.status_code} ({url})"
    try:
        payload = r.json()
    except Exception:
        return f"unexpected response ({url})"
    if not isinstance(payload, dict) or "data" not in payload:
        return f"unexpected response ({url})"
    data = payload["data"]
    if data is None:
        return f"reachable at {url} (0 models)"
    if not isinstance(data, list):
        return f"unexpected response ({url})"
    return f"reachable at {url} ({len(data)} models)"


async def _local_servers(cfg: Config, transport=None) -> list[tuple[str, str]]:
    import httpx

    out = []
    # Loopback servers skip HTTP(S)_PROXY: a proxy cannot reach this Mac's localhost.
    async with (
        httpx.AsyncClient(timeout=0.5, trust_env=False, transport=transport) as local_c,
        httpx.AsyncClient(timeout=0.5, transport=transport) as remote_c,
    ):
        for vendor in ("ollama", "lmstudio", "vllm"):
            try:
                url = cfg.base_url(vendor)
            except ValueError as exc:
                out.append((vendor, f"misconfigured: {exc}"))
                continue
            c = local_c if _is_loopback(url) else remote_c
            try:
                r = await c.get(f"{url}/models")
                out.append((vendor, _local_server_status(r, url)))
            except Exception:
                out.append((vendor, f"not running ({url})"))
    return out


LOCAL_SERVERS = {
    "ollama": ("Ollama", "ollama serve"),
    "lmstudio": ("LM Studio", "start the server in LM Studio"),
    "vllm": ("vLLM", "vllm serve <model>"),
}


def _local_up(local: list[tuple[str, str]]) -> set[str]:
    """Local servers that answered with at least one model: a server with none cannot run a turn."""
    return {v for v, s in local if s.startswith("reachable") and not s.endswith("(0 models)")}


KEY_ENV_FOR = {
    "openai": "OPENAI_API_KEY",
    "anthropic": "ANTHROPIC_API_KEY",
    "gemini": "GEMINI_API_KEY",
    "openrouter": "OPENROUTER_API_KEY",
    "deepseek": "DEEPSEEK_API_KEY",
    "vercel": "AI_GATEWAY_API_KEY",
}

# VoxClick.app: provider names in Settings -> brain vendor. Keys live in the
# login Keychain (service ai.voxclick.app, account = env var name) and reach
# only the brain the app starts, as that process's environment.
APP_ID = "ai.voxclick.app"
APP_PROVIDERS = {
    "openrouter": "openrouter",
    "openai": "openai",
    "anthropic": "anthropic",
    "gemini": "gemini",
    "deepseek": "deepseek",
    "vercel": "vercel",
    "vercel ai gateway": "vercel",
    "local": "ollama",
    "demo": "fake",
}
# Set by VoxClick.app on the brain it starts: the key env var names it supplied
# from the Keychain (names only, never values). Present = the app started us.
APP_KEYS_ENV = "VOXCLICK_APP_KEYS"


def app_keychain_service() -> str:
    return os.environ.get("VOXCLICK_KEYCHAIN_SERVICE") or APP_ID


def _run_quiet(argv: list[str]):
    import subprocess

    try:
        return subprocess.run(argv, capture_output=True, stdin=subprocess.DEVNULL, text=True, timeout=5)
    except (OSError, subprocess.SubprocessError):
        return None


def app_selection(run=_run_quiet) -> tuple[str | None, bool | None]:
    """(provider picked in VoxClick.app, is its key saved in the Keychain).

    Reads the app's settings and asks the Keychain whether an item exists
    (`security find-generic-password` without -g/-w: attributes only, the key
    is never read or printed, and there is no prompt)."""
    r = run(["/usr/bin/defaults", "read", APP_ID, "provider"])
    if r is None or r.returncode != 0 or not r.stdout.strip():
        return None, None
    name = r.stdout.strip()
    account = KEY_ENV_FOR.get(APP_PROVIDERS.get(name.lower(), ""))
    if account is None:
        return name, None
    k = run(["/usr/bin/security", "find-generic-password", "-s", app_keychain_service(), "-a", account])
    return name, (None if k is None else k.returncode == 0)


def selected_key_report(cfg: Config, app_provider: str | None, app_key_saved: bool | None) -> list[str]:
    """Plain words: the selected model, and whether its key is available. Never a key value."""
    lines = []
    key_vendor = _key_vendor(cfg.provider)
    if key_vendor is None:
        lines.append(f"Selected model: {cfg.provider} (needs no key)")
    else:
        env = " or ".join(cfg.key_envs.get(key_vendor, [])) or f"a {key_vendor} key"
        src = cfg.api_key_source(key_vendor)
        lines.append(
            f"Selected model: {cfg.provider}. Its key {env} is available here (from ${src})."
            if src
            else f"Selected model: {cfg.provider}. FAIL: its key {env} is NOT set in this terminal, so every "
            "request to a brain started here fails."
        )
    if app_provider:
        account = KEY_ENV_FOR.get(APP_PROVIDERS.get(app_provider.lower(), ""))
        if account is None:
            lines.append(f"VoxClick.app uses {app_provider}, which needs no key.")
        elif app_key_saved:
            lines.append(
                f"VoxClick.app uses {app_provider}. Its key {account} is saved in the Keychain and goes "
                "only to the brain the app starts. A brain you start here reads this terminal instead."
            )
        elif app_key_saved is False:
            lines.append(
                f"FAIL: VoxClick.app uses {app_provider}, but no {account} is saved in the app yet, so every "
                "request in the app fails. Paste it in VoxClick > Settings > Models."
            )
        else:
            lines.append(f"VoxClick.app uses {app_provider}; could not check the Keychain for {account}.")
    return lines


PERM_PANES = {
    "Screen Recording": (
        "Privacy_ScreenCapture",
        "Screen & System Audio Recording",
        "VoxClick cannot see the screen, so the model gets no frames.",
    ),
    "Accessibility": ("Privacy_Accessibility", "Accessibility", "VoxClick cannot press buttons or type in live mode."),
    "Input Monitoring": (
        "Privacy_ListenEvent",
        "Input Monitoring",
        "Esc twice (the stop key) and stop-on-touch do not work.",
    ),
    "Post events": ("Privacy_Accessibility", "Accessibility", "live mode cannot post clicks or keys."),
}


def _host_app() -> str:
    """Plain name of the app that owns this terminal's permissions."""
    term = os.environ.get("TERM_PROGRAM", "")
    return {
        "Apple_Terminal": "Terminal",
        "iTerm.app": "iTerm",
        "vscode": "Visual Studio Code (or Cursor)",
        "WezTerm": "WezTerm",
        "ghostty": "Ghostty",
        "WarpTerminal": "Warp",
    }.get(term, term or "your terminal app")


def doctor_fixes(
    perms: list[tuple[str, str, str]],
    key_vendors: set[str],
    local_up: set[str],
    cfg: Config,
    host_app: str = "your terminal app",
    app: tuple[str | None, bool | None] = (None, None),
) -> list[str]:
    """Plain-word fixes for what `doctor` found. Empty list = nothing to fix.

    `app` is app_selection(): the provider picked in VoxClick.app and whether
    its key is saved. A keyed provider with no key fails every request, so it
    is always a fix, never "All good"."""
    fixes: list[str] = []
    for name, status, _why in perms:
        if name == "Microphone":
            if status == "DENIED":
                fixes.append(
                    f"Microphone is blocked for {host_app}. Only needed for --voice. Turn it on in "
                    "System Settings > Privacy & Security > Microphone, then restart the app."
                )
            continue
        if status == "ok" or name not in PERM_PANES:
            continue
        pane, label, effect = PERM_PANES[name]
        fixes.append(
            f"{name} is off, so {effect} Open System Settings > Privacy & Security > {label}, turn on "
            f"{host_app}, then quit and reopen it. Shortcut: "
            f"open 'x-apple.systempreferences:com.apple.preference.security?{pane}'"
        )
    vendor, _ = split_spec(cfg.provider)
    usable = bool(key_vendors) or bool(local_up)
    if not usable and sys.platform == "win32":
        fixes.append(
            "No model is reachable. Set $env:OPENROUTER_API_KEY in PowerShell or start Ollama. "
            "For an offline demo run voxclick run --provider fake:demo --text hi"
        )
    elif not usable:
        fixes.append(
            "No model is reachable: no API key in the environment and no local server running. Pick one: "
            "export OPENROUTER_API_KEY=... (one key, many models), start Ollama (ollama serve), or "
            "use your ChatGPT plan: install the Codex CLI, run codex login, then --provider chatgpt:. "
            "Using the app instead? Paste the key in VoxClick.app > Settings > Models; the app hands it "
            "only to the brain it starts, not to this terminal. To try it with no model at all: "
            "voxclick run --provider fake:demo --text hi"
        )
    elif not _vendor_has_key(cfg, cfg.provider):
        # The key's vendor, not the spec's: claude:... and openai-responses:...
        # need the Anthropic and OpenAI keys the app's providers use.
        key_vendor = _key_vendor(cfg.provider) or vendor
        env = KEY_ENV_FOR.get(key_vendor, f"the {key_vendor} key")
        alt = next((DEFAULT_PING_MODELS[v] for v in DEFAULT_PING_MODELS if v in key_vendors), None)
        hint = f", or use a model you have a key for: --provider {alt}" if alt else ""
        fix = f"The configured model {cfg.provider} needs {env}, which is not set. Set {env} in your environment{hint}."
        app_name = app[0]
        if app_name and APP_PROVIDERS.get(app_name.lower()) != key_vendor:
            fix += f" This is only for a brain you start in this terminal: VoxClick.app uses {app_name}."
        fixes.append(fix)
    elif vendor in LOCAL_SERVERS and vendor not in local_up:
        name, start = LOCAL_SERVERS[vendor]
        try:
            where = f" at {cfg.base_url(vendor)}"
        except ValueError:
            where = ""
        alt = next((f"--provider {v}:<model>" for v in LOCAL_SERVERS if v in local_up), None)
        alt = alt or next(
            (f"--provider {DEFAULT_PING_MODELS[v]}" for v in DEFAULT_PING_MODELS if v in key_vendors), None
        )
        hint = f", or use a model that is ready: {alt}" if alt else ""
        fixes.append(
            f"The configured model {cfg.provider} runs on {name}, which is not serving any model{where}. "
            f"Start it ({start}) and load a model{hint}."
        )
    app_name, app_key_saved = app
    app_account = KEY_ENV_FOR.get(APP_PROVIDERS.get((app_name or "").lower(), ""))
    if app_name and app_account and app_key_saved is False:
        fixes.append(
            f"VoxClick.app uses {app_name}, which needs {app_account}, but none is saved in the app, so "
            f"every request in the app fails. Paste the key in VoxClick > Settings > Models, or pick "
            "Local there to use Ollama on this Mac with no key."
        )
    return fixes


def doctor_notes(cfg: Config) -> list[str]:
    """Things that work but could be better. Not problems."""
    notes = []
    if not _vendor_has_key(cfg, cfg.decider):
        notes.append(
            f"The safety checker {cfg.decider} has no key, so VoxClick uses the offline 'local' checker. "
            "That works; set OPENAI_API_KEY for a smarter one."
        )
    return notes


def pointer_check(cfg: Config, probe=None) -> tuple[str, str | None]:
    """(status line, fix or None) for the pointer lane. Sends no frames."""
    if not cfg.pointer or cfg.pointer.strip().lower() in ("off", "none"):
        return "off (optional: VOXCLICK_POINTER=dexter and VOXCLICK_DEXTER_URL=ws://host:port/ws)", None
    from .point import PointerError, pointer_url
    from .point.dexter import cleartext_remote
    from .point.dexter import probe as dexter_probe

    try:
        url = pointer_url(cfg.pointer, cfg)
    except PointerError as exc:
        return f"MISCONFIGURED: {exc}", f"The pointer lane is on but {exc}."
    try:
        status = asyncio.run((probe or dexter_probe)(url, cfg.api_key("dexter")))
    except PointerError as exc:
        return f"NOT REACHABLE: {exc}", (
            f"The pointer lane is on but no dexter-server answers at {url}. Start one (on a Mac: "
            "dexter-server serve --host 127.0.0.1 --port 8770 --device mlx), fix VOXCLICK_DEXTER_URL, "
            "or unset VOXCLICK_POINTER."
        )
    line = f"{url} ok, {status}"
    if cleartext_remote(url):
        line += " (WARNING: ws:// to another host sends app frames unencrypted; use wss:// or an SSH tunnel)"
    return line + ". Frames flow only from a client with a target app.", None


LOCAL_STT_START = (
    "whisper-server --host 127.0.0.1 --port 8178 --inference-path /v1/audio/transcriptions -l auto -m <model.bin>"
)


def voice_check(cfg: Config, probe=None) -> tuple[str, str | None]:
    """(status line, fix or None) for speech-to-text. Sends no audio."""
    from .audio import local_speech
    from .audio.stt import LOCAL_VENDOR, language_name, probe_local

    vendor, _ = split_spec(cfg.stt)
    lang = f", language {language_name(cfg.stt_language)}" if cfg.stt_language else ", language auto"
    if vendor == "fake":
        return f"{cfg.stt} (scripted, no audio is sent anywhere){lang}", None
    if local_speech.is_local(cfg.stt):
        # Built-in on-device model: check the runtime and the weights, nothing is sent.
        issue = local_speech.problem(cfg.stt)
        status = "ready" if issue is None else "not ready"
        return f"{cfg.stt}, audio stays on this device: {status}{lang}", issue
    if vendor != LOCAL_VENDOR:
        where = "sent to " + (cfg.base_url(vendor) or vendor)
        key = _key_vendor(cfg.stt)
        missing = key is not None and cfg.api_key(key) is None
        line = f"{cfg.stt}, audio is {where}{lang}" + (" (key missing)" if missing else "")
        fix = None
        if missing:
            fix = (
                f"Voice uses {cfg.stt}, which needs {KEY_ENV_FOR.get(key, 'a ' + key + ' key')}. Set it, or keep "
                "the voice on this Mac with a local Whisper server: --stt whisper-local (README: Voice that stays on your Mac)."
            )
        return line, fix
    base = cfg.base_url_unchecked(LOCAL_VENDOR)
    status = asyncio.run((probe or probe_local)(base))
    line = f"{cfg.stt}, audio stays on this Mac: {status}{lang}"
    if status.startswith("answers"):
        return line, None
    if status.startswith("REFUSED"):
        return line, (
            f"The local speech-to-text URL is not on this Mac ({base}). Set "
            "VOXCLICK_WHISPER_LOCAL_BASE_URL=http://127.0.0.1:8178/v1."
        )
    return line, (
        f"Voice is set to stay on this Mac, but no local Whisper server answers at {base}. "
        f"Start one (README: Voice that stays on your Mac): {LOCAL_STT_START}"
    )


def chatgpt_plan_check(cfg: Config, find=None, status=None) -> tuple[str, str | None]:
    """(status line, fix or None) for "Use my ChatGPT plan". Runs only
    `codex login status` and reports its category: never a token, never the
    CLI's own output, and Codex's credential files are never opened."""
    from .providers import chatgpt

    codex = (find or chatgpt.find_codex)(cfg)
    selected = split_spec(cfg.provider)[0] in ("chatgpt", "codex")
    if not codex:
        if chatgpt.ownership_issue():
            line = "Codex CLI lookup skipped (file ownership checks unavailable on this platform)"
            fix = "VoxClick cannot verify Codex CLI file ownership. Choose another provider."
            return line, fix if selected else None
        return (
            "Codex CLI not found (optional: lets VoxClick use your ChatGPT plan, provider chatgpt:)",
            chatgpt.INSTALL_HINT if selected else None,
        )
    state = (status or chatgpt.login_status)(codex)
    words = {
        "chatgpt": "signed in with ChatGPT",
        "api-key": "signed in with an API key (not a ChatGPT plan)",
        "signed-out": "not signed in",
        "unknown": "sign-in state unknown",
    }[state]
    line = f"Codex CLI at {codex}, {words}" + ("; selected" if selected else "; use it with --provider chatgpt:")
    fix = None
    if selected and state in ("signed-out", "unknown"):
        fix = f"The ChatGPT plan is selected but the Codex CLI is {words}. {chatgpt.SIGN_IN_HINT}"
    return line, fix


def agent_accounts_check(detect=None) -> list[str]:
    """`codex login status`, `claude auth status` and `agy login --status`, at
    once, each with a deadline; categories only, no credential file opened."""
    from . import accounts

    return accounts.summary((detect or accounts.detect)())


def _port_open(host: str, port: int) -> bool:
    import socket

    with socket.socket() as s:
        s.settimeout(0.3)
        return s.connect_ex((host, port)) == 0


def cmd_doctor(args) -> int:
    cfg = _config_from_args(args)
    as_json = bool(getattr(args, "json", False))
    report: dict = {
        "version": __version__,
        "platform": sys.platform,
        "permissions": [],
        "displays": None,
        "keys": {},
        "local_servers": {},
        "configured": {
            "provider": cfg.provider,
            "decider": cfg.decider,
            "stt": cfg.stt,
            "fallback_providers": list(getattr(cfg, "fallback_providers", []) or []),
            "offline_provider": getattr(cfg, "offline_provider", "") or "",
        },
        "selected_key": [],
        "brain": {"host": "127.0.0.1", "port": 8765, "running": False},
        "ping": [],
        "pointer": {},
        "voice": {},
        "chatgpt_plan": {},
        "agent_accounts": [],
        "notes": [],
        "fixes": [],
        "ok": True,
    }
    if not as_json:
        print(f"voxclick {__version__} doctor\n")
        print("Permissions (granted to the app that runs this terminal):")
    perms = _perm_checks()
    for name, status, why in perms:
        report["permissions"].append({"name": name, "status": status, "detail": why})
        if not as_json:
            print(f"  {name:<17} {status:<14} {why}")
    displays: dict = {"displays": [], "cursor": None}
    try:
        from .capture.displays import cursor_position, list_displays

        unit = "px" if sys.platform == "win32" else "pt"
        if not as_json:
            print("\nDisplays:")
        for d in list_displays():
            displays["displays"].append(
                {
                    "id": d.display_id,
                    "main": bool(d.is_main),
                    "origin": [d.x, d.y],
                    "width": d.width_pt,
                    "height": d.height_pt,
                    "unit": unit,
                    "scale": d.scale,
                }
            )
            if not as_json:
                main = " main" if d.is_main else ""
                print(
                    f"  id {d.display_id}{main}: origin ({d.x:.0f},{d.y:.0f}) {d.width_pt:.0f}x{d.height_pt:.0f} {unit} @{d.scale:g}x"
                )
        cx, cy = cursor_position()
        displays["cursor"] = [cx, cy]
        if not as_json:
            print(f"  cursor at ({cx:.0f},{cy:.0f})")
    except Exception as exc:
        displays["error"] = str(exc)
        if not as_json:
            print(f"\nDisplays: error {exc}")
    report["displays"] = displays
    if not as_json:
        print("\nProvider keys (env var names only, values never printed):")
    for vendor in (
        "openai",
        "anthropic",
        "gemini",
        "openrouter",
        "deepseek",
        "vercel",
        "openai-compatible",
        "typesafe",
        "deepgram",
    ):
        src = cfg.api_key_source(vendor)
        envs = list(cfg.key_envs.get(vendor, []))
        report["keys"][vendor] = {"present": bool(src), "source": src, "env_vars": envs}
        if not as_json:
            status = f"found in ${src}" if src else "missing (" + " | ".join(envs) + ")"
            print(f"  {vendor:<18} {status}")
    if not as_json:
        print("\nLocal OpenAI-compatible servers:")
    local = asyncio.run(_local_servers(cfg))
    for vendor, status in local:
        report["local_servers"][vendor] = status
        if not as_json:
            print(f"  {vendor:<18} {status}")
    if not as_json:
        print(f"\nConfigured: provider={cfg.provider} decider={cfg.decider} stt={cfg.stt}")
    selection = (None, None) if sys.platform == "win32" else app_selection()
    report["selected_key"] = selected_key_report(cfg, *selection)
    if not as_json:
        for line in report["selected_key"]:
            print(line)
    brain_up = _port_open("127.0.0.1", 8765)
    report["brain"]["running"] = bool(brain_up)
    if not as_json:
        if sys.platform == "win32":
            how = "start with voxclick serve"
        else:
            how = "VoxClick.app starts one by itself; by hand: voxclick serve"
        print("Brain on 127.0.0.1:8765: " + ("running" if brain_up else f"not running ({how})"))
    failed_pings = []
    if args.ping:
        if not as_json:
            print("\nPing (tiny text requests, provider charges may apply):")
        specs = args.ping_spec or _ping_specs(cfg)
        for spec in specs:
            ok, message = asyncio.run(_ping(spec, cfg))
            report["ping"].append({"spec": spec, "ok": bool(ok), "message": message})
            if not as_json:
                print(f"  {spec:<40} {message}")
            if not ok:
                failed_pings.append(spec)
    point_line, point_fix = pointer_check(cfg)
    report["pointer"] = {"line": point_line, "fix": point_fix}
    if not as_json:
        print(f"Pointer lane: {point_line}")
    voice_line, voice_fix = voice_check(cfg)
    report["voice"] = {"line": voice_line, "fix": voice_fix}
    if not as_json:
        print(f"Voice (speech-to-text): {voice_line}")
    plan_line, plan_fix = chatgpt_plan_check(cfg)
    report["chatgpt_plan"] = {"line": plan_line, "fix": plan_fix}
    if not as_json:
        print(f"ChatGPT plan: {plan_line}")
        print("Agent CLIs signed in on this Mac (their own status command only):")
    report["agent_accounts"] = agent_accounts_check()
    if not as_json:
        for line in report["agent_accounts"]:
            print(f"  {line}")
    keys = {v for v in KEY_ENV_FOR if cfg.api_key(v)}
    up = _local_up(local)
    if "signed in with ChatGPT" in plan_line:
        up.add("chatgpt")  # the user's ChatGPT plan is a usable model with no key
    fixes = doctor_fixes(perms, keys, up, cfg, _host_app(), selection)
    if failed_pings:
        fixes.append(f"Check the ping results above for {', '.join(failed_pings)}. Verify the model name and access.")
    if point_fix:
        fixes.append(point_fix)
    if voice_fix:
        fixes.append(voice_fix)
    if plan_fix:
        fixes.append(plan_fix)
    notes = doctor_notes(cfg)
    report["fixes"] = list(fixes)
    report["notes"] = list(notes)
    report["ok"] = not fixes
    if as_json:
        print(json.dumps(report, indent=1))
        return 0
    for note in notes:
        print(f"\nNote: {note}")
    if not fixes:
        print('\nAll good. Try a safe dry run: voxclick run --text "open the Downloads folder"')
    else:
        print(f"\nTo fix ({len(fixes)}):")
        for i, fix in enumerate(fixes, 1):
            print(f"  {i}. {fix}")
    return 0


# ------------------------------------------------------------------------- run
def watch_user_input(brain, executor, loop):
    """Connect the CLI input monitor to the brain. Returns the monitor's
    on_user_input hook: each event goes to brain.interrupt on the loop. A
    type line stops only on a takeover the brain did not ignore (not on the
    keys that answer a terminal confirmation, which the raw monitor count
    would include)."""
    executor.user_event_count = lambda: brain.takeovers

    def on_user_input(kind, keycode=None, at=None):
        # `at`: when the monitor saw the key (UserInputMonitor.handle), else
        # now, on the monitor's thread. The loop may be busy and handle it
        # much later (Brain._answers_prompt).
        loop.call_soon_threadsafe(brain.interrupt, f"user {kind}", keycode, time.monotonic() if at is None else at)

    return on_user_input


async def _run_async(args, cfg: Config) -> int:
    from .act.backend import make_input_backend
    from .act.executor import Executor
    from .brain import Brain, BrainConfig, Printer, timing_table
    from .brain.lang import LanguageLock
    from .capture.backends import make_backend
    from .capture.capturer import Capturer
    from .capture.displays import cursor_position, pick_display
    from .capture.gate import ChangeGate
    from .capture.ring import FrameRing
    from .clock import SessionClock
    from .decide import get_decider
    from .providers import get_provider
    from .providers._http import aclose_all
    from .safety import KillSwitch, SafetyGate, terminal_confirm
    from .tasks import TaskStore
    from .telemetry import Telemetry

    live = bool(args.live)
    clock = SessionClock()
    out = Printer(clock)
    tele = Telemetry(cfg.runs_dir, clock)
    mode = "LIVE" if live else "dry-run (nothing is injected)"
    out(f"voxclick {__version__} | mode={mode} | session {tele.session_id}")

    provider = get_provider(cfg.provider, cfg)
    decider_spec = cfg.decider
    if not _vendor_has_key(cfg, decider_spec):
        out(f"decider {decider_spec}: key missing, using offline 'local' decider")
        decider_spec = "local"
    decider = get_decider(decider_spec, cfg)
    out(f"provider={provider.name} decider={getattr(decider, 'name', decider_spec)}")
    tele.event(
        "session",
        version=__version__,
        live=live,
        provider=provider.name,
        decider=decider_spec,
        config={k: v for k, v in cfg.public_dict().items() if k not in {"key_envs", "base_urls"}},
    )

    try:
        display = pick_display(cfg.display)
        backend = make_backend(args.capture_backend, cfg.exclude_bundle_ids)
    except Exception as exc:
        out(f"capture unavailable: {exc}")
        tele.close()
        return 2
    killswitch = KillSwitch()
    exec_backend = make_input_backend(live)
    executor = Executor(exec_backend, clock, killswitch, live=live)
    call_soon = asyncio.get_running_loop().call_soon_threadsafe

    def capture_lost() -> None:
        # Block new input immediately. Release held input on the planner
        # thread even if the model never sends another token.
        killswitch.trigger("screen capture failed")
        call_soon(executor.release_all)

    ring = FrameRing(cfg.ring_size)
    capturer = Capturer(
        backend,
        display,
        clock,
        ring,
        fps=cfg.fps,
        max_edge=cfg.max_edge,
        jpeg_quality=cfg.jpeg_quality,
        gate=ChangeGate(cfg.change_threshold, cfg.heartbeat_s),
        on_capture_lost=capture_lost,
    )
    unit = "px" if sys.platform == "win32" else "pt"
    out(
        f"capture: {backend.name} display {display.display_id} {display.width_pt:.0f}x{display.height_pt:.0f} {unit} "
        f"@{display.scale:g}x, <= {cfg.max_edge} px, {cfg.fps:g} fps max, change-gated"
    )
    capturer.start()

    gate = SafetyGate(
        decider,
        threshold=cfg.risk_threshold,
        timeout_s=cfg.risk_timeout_s,
        mode=cfg.risk_check,
        confirm=terminal_confirm,
        live=live,
        confirmations=cfg.confirmations and not getattr(args, "no_confirm", False),
        approval_mode=cfg.approval_mode,
        fast_path=cfg.risk_fast_path,
    )
    tasks = TaskStore(Path(cfg.data_dir) / "tasks.sqlite", session=tele.session_id)
    from .schedules import ScheduleStore
    from .tasks.recovery import RunJournal

    schedules = ScheduleStore(Path(cfg.data_dir) / "schedules.json")
    journal = RunJournal(Path(cfg.runs_dir) / "recovery.jsonl")
    from .act.ax import element_chain

    brain = Brain(
        provider=provider,
        decider=decider,
        ring=ring,
        executor=executor,
        gate=gate,
        clock=clock,
        telemetry=tele,
        tasks=tasks,
        killswitch=killswitch,
        printer=out,
        cursor=cursor_position,
        ax_chain=None if sys.platform == "win32" else element_chain,
        config=BrainConfig(
            max_turns=cfg.turns_for("drive" if live else "dry-run"),
            max_seconds=cfg.max_seconds,
            max_tokens=cfg.max_tokens,
            frames_per_turn=cfg.frames_per_turn,
            app_response_timeout_s=cfg.app_response_timeout_s,
            verify_done=cfg.verify_done,
            verify_done_async=cfg.verify_done_async,
            done_threshold=cfg.done_threshold,
            early_done_threshold=cfg.early_done_threshold or None,
            replan_check={"auto": None, "on": True, "off": False}.get(cfg.replan_check),
            replan_min_area=cfg.replan_min_area,
            coordinate_space=cfg.coordinate_space,
            language=cfg.language or cfg.stt_language,
            voice_profile=cfg.voice_profile,
            language_lock=LanguageLock.from_config(cfg),
            plans=cfg.plans,
            named_tools=cfg.named_tools,
            schedules=schedules,
            journal=journal,
            dry_run=not live,
            show_events=not args.quiet,
        ),
    )

    monitor = None
    if not args.no_tap:
        from .act.interrupt import UserInputMonitor

        loop = asyncio.get_running_loop()
        on_user_input = watch_user_input(brain, executor, loop)
        monitor = UserInputMonitor(
            killswitch,
            on_user_input=on_user_input if live else None,
            on_kill=lambda: loop.call_soon_threadsafe(out, "KILL SWITCH: Esc x2, stopping"),
        ).start()
        brain.user_idle = monitor.idle_for
        if monitor.error:
            out(f"warning: {monitor.error}; Esc x2 and user-input interruption are OFF")
            if live:
                out("refusing --live without the input monitor")
                monitor.stop()
                tasks.close()
                tele.close()
                await aclose_all()
                capturer.stop()
                return 2
        else:
            out(
                "input tap on: Esc twice within 1 s stops everything"
                + ("; your input pauses the agent" if live else "")
            )

    task_text = args.text
    voice_task = None
    try:
        if args.voice or args.voice_file:
            from .audio.voice import TranscriptionFailed, VoiceDecisionFailed

            try:
                task_text = await _voice_start(args, cfg, decider, brain, out)
            except TranscriptionFailed as exc:
                out(
                    f"speech-to-text failed: {exc}; check the speech-to-text service, its key and the network. Nothing to do"
                )
                return 3
            except VoiceDecisionFailed as exc:
                out(f"{exc}; check --decider and its key, then try again")
                return 3
            except Exception as exc:
                out(f"voice input unavailable: {exc}")
                return 2
            if task_text is None:
                out("no utterance addressed to the agent; nothing to do")
                return 1
            voice_task = brain._voice_task  # type: ignore[attr-defined]
        if not task_text:
            out("nothing to do: pass --text or --voice/--voice-file")
            return 2
        # The database outlives this process. A new request owns its notes,
        # even if a previous command left an unfinished task active.
        from .workflows import WorkflowError, WorkflowStore, parse_command

        wf = parse_command(task_text)
        if wf is not None:
            action, name, value = wf
            store = WorkflowStore(cfg.data_dir)
            try:
                if action == "save":
                    key = store.save(name, value)
                    out(f'workflow "{key}" saved. Run it with: run workflow {key}')
                    tele.close()
                    tasks.close()
                    return 0
                if action == "delete":
                    if not store.delete(name):
                        raise WorkflowError(f'no workflow named "{name}"')
                    out(f'workflow "{name}" deleted')
                    tele.close()
                    tasks.close()
                    return 0
                if action == "list":
                    items = store.list()
                    out("; ".join(f"{k}: {v}" for k, v in items) if items else "no workflows saved")
                    tele.close()
                    tasks.close()
                    return 0
                lines = store.expand(name, value)
            except WorkflowError as exc:
                out(f"error: {exc}")
                tele.close()
                tasks.close()
                return 2
            request = tasks.add(task_text, activate=True)
            brain.note_task_id = request.id
            out(f"workflow {name}: {len(lines)} step(s)")
            result = await brain.run_lines(lines, title=f"Workflow: {name}")
        else:
            request = tasks.add(task_text, activate=True)
            brain.note_task_id = request.id
            out(f"task: {task_text}")
            result = await brain.run(task_text)
    except KeyboardInterrupt:
        killswitch.trigger("Ctrl+C")
        raise
    else:
        # The planner can activate another task or finish this one explicitly.
        if result.status == "done" and (record := tasks.get(request.id)) and record.status != "done":
            tasks.done(request.id)
    finally:
        executor.release_all()
        capturer.stop()
        if monitor:
            monitor.stop()
        if voice_task:
            voice_task.cancel()
        await aclose_all()

    if result.status == "unverified":
        out(
            f"result: unverified after {result.turns} turn(s), {result.commands} command(s); "
            f"model claimed: {result.summary}"
        )
        out(f"  why: {result.error}")
    else:
        out(
            f"result: {result.status} after {result.turns} turn(s), {result.commands} command(s)"
            + (f": {result.summary}" if result.summary else "")
            + (f" [{result.error}]" if result.error else "")
        )
    print(
        "\nPer-action clocks (ms): obs=observation net=transport inf=inference line=writing the line "
        "disp=dispatch app=app response fb=feedback"
    )
    print(timing_table(result.timings))
    cs = capturer.stats
    print(
        f"\ncapture: {cs['grabs']} grabs, {cs['kept']} kept by change gate, last grab {cs['grab_ms']} ms, "
        f"encode {cs['encode_ms']} ms" + (f", errors {cs['errors']} ({capturer.last_error})" if cs["errors"] else "")
    )
    print(f"log: {tele.path}")
    tele.close()
    tasks.close()
    ok = {"done", "asked", "max_turns"} | ({"unverified"} if not live else set())  # dry-run cannot verify
    return 0 if result.status in ok else 1


def _offline_fallback_decider(cfg: Config, decider):
    """The offline decider to use when the configured one cannot be reached.

    A key that is missing is already handled before the run starts. This covers
    the other failure: the endpoint is down, so every decision waits ~2.5 s and
    then drops the utterance.
    """
    name = getattr(decider, "name", "") or ""
    if split_spec(name)[0] in {"local", "heuristic", "none"}:
        return None
    try:
        from .decide import get_decider

        return get_decider("local", cfg)
    except Exception:
        return None


async def _voice_start(args, cfg: Config, decider, brain, out):
    """Start the voice pipeline; return the first utterance addressed to us
    (possibly a partial, before the user finished speaking)."""
    from .audio import VoicePipeline, make_stt, mic_chunks, wav_chunks
    from .audio.stt import missing_key
    from .brain.lang import LanguageLock
    from .audio.voice import TranscriptionFailed, VoiceDecisionFailed
    from .audio.early import early_enabled

    try:
        stt = make_stt(cfg.stt, cfg)
    except ValueError as exc:  # unknown spec, or a local STT URL that is not loopback
        raise SystemExit(f"speech-to-text: {exc}") from None
    if missing_key(stt):
        # Listening without a key turns every utterance into a failure that a
        # live microphone never reports: refuse before recording anything.
        vendor = split_spec(stt.name)[0]
        raise SystemExit(
            f"No key for speech to text {stt.name}, so nothing was recorded. Set "
            f"{KEY_ENV_FOR.get(vendor, 'an API key for ' + vendor)}, pick another --stt, or run voxclick doctor."
        )
    first: asyncio.Future = asyncio.get_running_loop().create_future()
    from . import instant

    def stage(line: str) -> None:
        """Voice pipeline trace: every stage, stamped, on stderr.

        The turn is unreadable otherwise: a dropped transcript and a quiet
        room look the same when nothing is printed.
        """
        print(f"voice stage {line.strip()}", file=sys.stderr, flush=True)

    def on_intent(text: str) -> None:
        out(f"voice intent: {text!r}")
        brain.task_from_partial = True
        if not first.done():
            first.set_result(text)

    def on_final(text: str) -> None:
        out(f"voice final: {text!r}")
        brain.add_utterance(text)

    pipe = VoicePipeline(
        stt,
        decider,
        partial_every_s=cfg.partial_every_s,
        act_threshold=cfg.voice_act_threshold,
        min_words_for_intent=cfg.voice_min_words,
        vad_margin_db=cfg.vad_margin_db,
        vad_min_db=cfg.vad_min_db,
        vad_start_ms=cfg.vad_start_ms,
        vad_hangover_ms=cfg.vad_hangover_ms,
        vad_noise_escape_ms=cfg.vad_noise_escape_ms,
        vad_noise_escape_db=cfg.vad_noise_escape_db,
        vad_noise_steady_db=cfg.vad_noise_steady_db,
        vad_max_utterance_s=cfg.vad_max_utterance_s,
        on_intent=on_intent,
        on_final=on_final,
        early=early_enabled(cfg),
        wake_word=getattr(cfg, "wake_word", ""),
        language_lock=LanguageLock.from_config(cfg),
        trace=stage,
        fallback_decider=_offline_fallback_decider(cfg, decider),
        instant_ready=lambda text: instant.match_early_partial(text) is not None,
    )
    source = wav_chunks(args.voice_file, realtime=True) if args.voice_file else mic_chunks()
    out(f"voice: {'file ' + args.voice_file if args.voice_file else 'microphone'} -> VAD -> {stt.name}")

    async def mic_with_feedback():
        # A microphone has no end of file. Report each kind of final failure
        # once while waiting for the first request, then let the user retry.
        warned_stt = warned_decision = False
        async for chunk in source:
            yield chunk
            if first.done():
                continue
            if not warned_stt and pipe.stt_failures:
                out(f"speech-to-text failed ({pipe.stt_failures[-1]}). Check --stt. Still listening.")
                warned_stt = True
            if not warned_decision and pipe.had_final_decision_failure:
                why = ", ".join(dict.fromkeys(pipe.decision_errors)) or "no answer"
                out(
                    f"voice decision failed ({why}). VoxClick could not tell if you were addressing it. "
                    "Check --decider and its key. Still listening."
                )
                warned_decision = True

    async def run_pipe() -> None:
        try:
            async with aclosing(source):
                await pipe.run(source if args.voice_file else mic_with_feedback())
        except asyncio.CancelledError:
            first.cancel()
            raise
        except Exception as exc:
            if not first.done():
                first.set_exception(exc)
            elif not first.cancelled():
                out(f"voice input stopped: {exc}")
        else:
            if not first.done():
                if pipe.stt_failures:
                    # Speech was heard and could not be transcribed: not the
                    # same as silence (public issue #166).
                    n, reasons = len(pipe.stt_failures), ", ".join(dict.fromkeys(pipe.stt_failures))
                    first.set_exception(
                        TranscriptionFailed(
                            f"{stt.name} could not transcribe {n} utterance{'s' if n > 1 else ''} ({reasons})"
                        )
                    )
                elif pipe.had_final_decision_failure:
                    why = ", ".join(dict.fromkeys(pipe.decision_errors)) or "no answer"
                    first.set_exception(
                        VoiceDecisionFailed(
                            f"voice decision failed ({why}). Speech was transcribed, but the model "
                            "could not tell whether you were addressing VoxClick"
                        )
                    )
                else:
                    first.set_result(None)

    worker = asyncio.create_task(run_pipe())
    brain._voice_task = worker  # type: ignore[attr-defined]
    try:
        return await first
    except asyncio.CancelledError:
        worker.cancel()
        await asyncio.gather(worker, return_exceptions=True)
        raise


def cmd_run(args) -> int:
    cfg = _config_from_args(args)
    if args.voice or args.voice_file:
        from .audio import local_speech

        if local_speech.is_local(cfg.stt) and (why := local_speech.problem(cfg.stt)):
            print(f"error: {why}", file=sys.stderr)
            return 2
    if args.live:
        if split_spec(cfg.provider)[0] == "fake":
            print(
                f"refusing --live: {cfg.provider} is a scripted model that does not look at the screen, "
                "so it runs in dry-run only. Pick a real model for --live."
            )
            return 2
        if sys.platform == "win32" and args.no_tap:
            print("Windows live input requires the Esc and user-input hooks. Remove --no-tap.")
            return 2
    # Before the live confirmation and before capture starts.
    if not (args.voice or args.voice_file or (args.text or "").strip()):
        print("nothing to do: pass --text or --voice/--voice-file")
        return 2
    if args.live:
        cfg.dry_run = False
        if not args.yes_live:
            print("LIVE mode moves your mouse and types on this computer. Esc twice stops it.")
            try:
                answer = input("Type 'live' to continue: ")
            except EOFError:
                print("aborted: no terminal to type the confirmation in; use --yes-live to skip it")
                return 2
            if answer.strip() != "live":
                print("aborted")
                return 2
    try:
        return asyncio.run(_run_async(args, cfg))
    except KeyboardInterrupt:
        print("\nstopped (Ctrl+C); held keys released")
        return 130


# ---------------------------------------------------------------------- replay
def cmd_replay(args) -> int:
    from .brain import timing_table
    from .clock import ActionTiming
    from .telemetry import RunRecordError, iter_run

    def emit(text: str, *, file: TextIO = sys.stdout) -> None:
        # Redirected Windows streams may use a code page that can't represent the log.
        try:
            print(text, file=file)
        except UnicodeEncodeError:
            safe = text.encode(file.encoding, errors="backslashreplace").decode(file.encoding)
            print(safe, file=file)

    path = Path(args.run)
    if path.is_dir():
        latest = max(
            (entry for entry in path.glob("*.jsonl") if entry.is_file()),
            key=lambda entry: (entry.stat().st_mtime_ns, entry.name),
            default=None,
        )
        if latest is None:
            emit(f"no runs in {path}")
            return 1
        path = latest
    events = []
    incomplete = False
    try:
        for event in iter_run(path):
            events.append(event)
    except RunRecordError as exc:
        if not exc.unterminated or not events:
            emit(f"cannot replay {path}: {exc}", file=sys.stderr)
            return 1
        incomplete = True
        emit(
            f"warning: {path}: {exc} at the end of the log; showing complete records only",
            file=sys.stderr,
        )
    except OSError as exc:
        emit(f"cannot replay {path}: {exc.strerror}", file=sys.stderr)
        return 1
    timings = []
    emit(f"replay {path}")
    for ev in events:
        kind = ev["type"]
        if kind == "session":
            emit(f"session: provider={ev.get('provider')} decider={ev.get('decider')} live={ev.get('live')}")
        elif kind == "turn":
            emit(f"[{ev['t']:7.3f}] turn {ev['turn']} frame #{ev['frame_seq']}")
        elif kind == "turn_done":
            for line in (ev.get("text") or "").splitlines():
                if line.strip():
                    emit(f"           | {line}")
        elif kind == "timing":
            fields = {k: ev.get(k) for k in ActionTiming.__dataclass_fields__}
            timings.append(ActionTiming(**fields))
        elif kind == "run_done":
            emit(f"[{ev['t']:7.3f}] {ev['status']}: {ev.get('summary', '')}")
    if timings:
        emit("\n" + timing_table(timings))
    return 1 if incomplete else 0


# ----------------------------------------------------------------------- bench
def cmd_bench(args) -> int:
    if args.target == "live" and sys.platform == "win32":
        print("bench live requires the macOS app", file=sys.stderr)
        return 2
    if args.target == "live":
        from .bench_live import bench_live

        cfg = _config_from_args(args)
        try:
            return asyncio.run(bench_live(args, cfg))
        except KeyboardInterrupt:
            return 130
    from .capture.backends import make_backend
    from .capture.displays import pick_display
    from .capture.gate import encode_jpeg

    cfg = _config_from_args(args)
    try:
        display = pick_display(cfg.display)
        backend = make_backend(args.capture_backend, cfg.exclude_bundle_ids)
    except Exception as exc:
        print(f"capture unavailable: {exc}", file=sys.stderr)
        return 2
    grabs, encs, sizes = [], [], []
    for _ in range(args.n):
        t0 = time.perf_counter()
        img = backend.grab(display, cfg.max_edge)
        t1 = time.perf_counter()
        jpeg = encode_jpeg(img, cfg.jpeg_quality)
        t2 = time.perf_counter()
        grabs.append((t1 - t0) * 1000)
        encs.append((t2 - t1) * 1000)
        sizes.append(len(jpeg))
    med = lambda xs: sorted(xs)[len(xs) // 2]  # noqa: E731

    def stats(xs):
        ordered = sorted(xs)
        return {
            "min": round(ordered[0], 3),
            "median": round(ordered[len(ordered) // 2], 3),
            "max": round(ordered[-1], 3),
        }

    pings = []
    if args.provider:
        for _ in range(args.provider_n):
            ok, message = asyncio.run(_ping(args.provider, cfg))
            pings.append({"spec": args.provider, "ok": bool(ok), "message": message})
    if args.json is not None:
        report = {
            "kind": "capture",
            "backend": backend.name,
            "platform": sys.platform,
            "width": img.width,
            "height": img.height,
            "runs": args.n,
            "grab_ms": stats(grabs),
            "jpeg_ms": stats(encs),
            "jpeg_quality": cfg.jpeg_quality,
            "jpeg_bytes": stats(sizes),
            "provider": pings,
        }
        print(json.dumps(report, indent=1))
        return 0
    print(
        f"capture {backend.name}: {img.width}x{img.height}, grab median {med(grabs):.1f} ms, "
        f"jpeg q{cfg.jpeg_quality} median {med(encs):.1f} ms, {med(sizes) // 1024} KB"
    )
    for p in pings:
        print(f"{p['spec']}: {p['message']}")
    return 0


# ---------------------------------------------------------------------- models
def cmd_models(args) -> int:
    """Public model list of OpenRouter or Vercel AI Gateway, no key sent."""
    from . import catalog

    cfg = _config_from_args(args)
    try:
        cat = catalog.load(args.catalog_vendor, cfg, refresh=args.refresh)
    except (catalog.CatalogError, ValueError) as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 1
    models = cat.filtered(vision=args.vision, tools=args.tools)
    if args.json:
        print(json.dumps(catalog.to_json(cat, models), indent=1))
        return 0
    wants = " and ".join(w for w, on in (("take images", args.vision), ("call tools", args.tools)) if on)
    print(
        f"{cat.vendor} models{' that ' + wants if wants else ''}: {len(models)} of {len(cat.models)} "
        f"(catalog from {cat.date}, {cat.source})"
    )
    for m in models:
        mark = "  tested with VoxClick" if m.tested else ""
        caps = ",".join(c for c, on in (("images", m.vision), ("tools", m.tools)) if on) or "-"
        print(f"  {cat.vendor}:{m.id:<48} {caps:<13}{mark}")
    if not args.vision or not args.tools:
        print(f"VoxClick needs both: voxclick models --provider {cat.vendor} --vision --tools")
    return 0


# ------------------------------------------------------------------------ main
STT_LANGUAGE_HELP = (
    "spoken language as an ISO 639-1 code (es, fr, de, pt-BR, ar, hi, zh, ja, ko, ru ...) "
    "or auto (default): sent to speech-to-text and named in the planner prompt"
)


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        prog="voxclick",
        description="Voice-and-screen computer-use agent for macOS and Windows",
    )
    p.add_argument("--version", action="version", version=f"voxclick {__version__}")
    sub = p.add_subparsers(dest="cmd", required=True)

    def common(sp):
        sp.add_argument("--config", help="TOML config path")
        sp.add_argument(
            "--key-env",
            action="append",
            metavar="VENDOR=ENV",
            help="read VENDOR's key from env var ENV (e.g. anthropic=MY_CLAUDE_KEY)",
        )
        sp.add_argument("--display", type=int, help="0 = display under cursor (default), N = Nth display")
        sp.add_argument(
            "--exclude-app", action="append", metavar="BUNDLE_ID", help="hide an app from capture (macOS only)"
        )
        sp.add_argument("--capture-backend", default="auto", choices=["auto", "sck", "mss"])

    r = sub.add_parser("run", help="run the agent loop")
    common(r)
    r.add_argument("--provider", help="vendor:model, e.g. openrouter:google/gemini-3.1-flash-lite")
    r.add_argument("--decider", help="local | openai:gpt-6-luna | structured:<provider> | jev | nemotron")
    r.add_argument("--text", help="task text")
    r.add_argument("--voice", action="store_true", help="listen on the microphone")
    r.add_argument("--voice-file", help="use a 16-bit WAV file as the microphone")
    r.add_argument(
        "--stt",
        help="speech-to-text spec, e.g. openai:gpt-4o-mini-transcribe, deepseek:asr, or parakeet:v3 or "
        "whisper-local to keep the audio on this Mac (setup: the README section Voice that stays on your Mac)",
    )
    r.add_argument("--stt-language", metavar="CODE", help=STT_LANGUAGE_HELP)
    r.add_argument(
        "--language",
        metavar="CODE",
        help="reply and command language (ISO 639-1, e.g. hi, es, zh, fr): replies and instant commands "
        "follow it; default: same as --stt-language, else the task's own language",
    )
    r.add_argument(
        "--voice-profile",
        choices=["conversation", "operator", "calm", "witty", "nixi"],
        help="spoken-reply style: conversation, operator, calm, witty or nixi",
    )
    r.add_argument(
        "--plans",
        action=argparse.BooleanOptionalAction,
        default=None,
        help="let the planner emit typed dependency graphs with worker roles for compound requests (default: on)",
    )
    r.add_argument(
        "--named-tools",
        action=argparse.BooleanOptionalAction,
        default=None,
        help="opt in: let plan steps call named tools (shell, files, MCP) with a worker \"tool\" (default: off)",
    )
    mode = r.add_mutually_exclusive_group()
    mode.add_argument("--dry-run", action="store_true", default=True, help="print commands, inject nothing (default)")
    mode.add_argument("--live", action="store_true", help="inject real input")
    r.add_argument("--yes-live", action="store_true", help="skip the interactive live-mode confirmation")
    r.add_argument("--max-turns", type=int, help="turn limit (default: 10 with --live, 6 in dry-run)")
    r.add_argument("--fps", type=float)
    r.add_argument("--runs-dir")
    r.add_argument("--no-tap", action="store_true", help="disable the input monitor (dry-run only on Windows)")
    r.add_argument(
        "--no-confirm", action="store_true", help="never ask before sending, deleting, paying or entering credentials"
    )
    r.add_argument(
        "--approval",
        choices=["smart", "every", "never"],
        help="approval preset: smart (default: ask before risky actions), every (ask before every action), never",
    )
    r.add_argument("--quiet", action="store_true", help="hide mapped OS events")
    r.set_defaults(func=cmd_run)

    d = sub.add_parser("doctor", help="check permissions, keys and providers")
    common(d)
    d.add_argument("--ping", action="store_true", help="send a tiny request to each provider with a key")
    d.add_argument("--ping-spec", action="append", help="provider spec to ping (repeatable)")
    d.add_argument("--stt", help="check this speech-to-text spec instead of the configured one (e.g. whisper-local)")
    d.add_argument("--stt-language", metavar="CODE", help=STT_LANGUAGE_HELP)
    d.add_argument("--json", action="store_true", help="machine-readable JSON report on stdout")
    d.set_defaults(func=cmd_doctor)

    m = sub.add_parser("models", help="list a provider's public models (OpenRouter, Vercel AI Gateway); no key is sent")
    m.add_argument("--config", help="TOML config path")
    m.add_argument("--provider", dest="catalog_vendor", required=True, choices=["openrouter", "vercel"])
    m.add_argument("--vision", action="store_true", help="only models that take images")
    m.add_argument("--tools", action="store_true", help="only models that call tools")
    m.add_argument("--json", action="store_true", help="machine-readable output (for the app's model picker)")
    m.add_argument("--refresh", action="store_true", help="fetch now instead of using the cache (24 h)")
    m.set_defaults(func=cmd_models)

    rp = sub.add_parser("replay", help="print a recorded run (JSONL) with its timing table")
    rp.add_argument("run", nargs="?", default="runs", help="run file or runs/ directory (latest)")
    rp.set_defaults(func=cmd_replay)

    tr = sub.add_parser("turns", help="recent turns: what was asked, the route, tools, timing and any error")
    tr.add_argument("-n", "--limit", type=int, default=20, help="how many turns to show (default 20)")
    tr.add_argument("--json", action="store_true", help="machine-readable output")
    tr.add_argument("--failed", action="store_true", help="only turns that ended in an error")
    tr.add_argument("--config", help="TOML config path")
    tr.set_defaults(func=cmd_turns)

    b = sub.add_parser("bench", help="measure capture and provider latency, or Live mode vs the planner (bench live)")
    common(b)
    b.add_argument("target", nargs="?", default="capture", choices=["capture", "live"])
    b.add_argument("-n", type=int, default=10)
    b.add_argument("--provider", help="also ping this provider")
    b.add_argument("--provider-n", type=int, default=3)
    lb = b.add_argument_group("bench live (FixtureApp, background mode, scripted WAV request)")
    lb.add_argument("--runs", type=int, default=10)
    lb.add_argument("--modes", default="live,planner", help="comma list: live, planner")
    lb.add_argument(
        "--clients",
        default="headless",
        help="comma list: headless, overlay (the client with the companion overlay the app shows)",
    )
    lb.add_argument("--live-provider", default=provider_catalog.defaults()["live_provider"])
    lb.add_argument(
        "--planner", default=provider_catalog.defaults()["grounder"], help="provider for the planner loop"
    )
    lb.add_argument("--decider", help="decider for the safety gate and check (default from config)")
    lb.add_argument("--stt", help="speech-to-text for the planner path")
    lb.add_argument("--voxclick", help="path to the native client (default app/build/voxclick-client)")
    lb.add_argument("--fixture", help="path to FixtureApp.app (default app/build/FixtureApp.app)")
    lb.add_argument("--wav", help="request WAV (16-bit mono); default: generated with `say`")
    lb.add_argument("--timeout", type=float, default=40.0, help="seconds per run")
    lb.add_argument("--pause", type=float, default=2.0, help="seconds between runs")
    lb.add_argument("--out-dir", help="logs and results.json (default: a temp dir)")
    lb.add_argument(
        "--json",
        nargs="?",
        const="",
        metavar="PATH",
        help="machine-readable JSON on stdout, or copy results.json to PATH (bench live)",
    )
    b.set_defaults(func=cmd_bench)
    serve = sub.add_parser("serve", help="listen for v1 app sessions")
    serve.add_argument("--host", default="127.0.0.1")
    serve.add_argument(
        "--port",
        type=int,
        default=provider_catalog.brain_default_port(),
        help="0 picks a free port and writes it to the brain discovery file",
    )
    for key in ("provider", "decider", "stt", "config"):
        serve.add_argument("--" + key)
    serve.add_argument("--stt-language", metavar="CODE", help=STT_LANGUAGE_HELP)
    serve.add_argument(
        "--language", metavar="CODE", help="reply and command language (ISO 639-1); default: same as --stt-language"
    )
    serve.add_argument(
        "--voice-profile",
        choices=["conversation", "operator", "calm", "witty", "nixi"],
        help="spoken-reply style: conversation, operator, calm, witty or nixi",
    )
    serve.add_argument(
        "--plans",
        action=argparse.BooleanOptionalAction,
        default=None,
        help="let the planner emit typed dependency graphs with worker roles for compound requests (default: on)",
    )
    serve.add_argument(
        "--named-tools",
        action=argparse.BooleanOptionalAction,
        default=None,
        help="opt in: let plan steps call named tools (shell, files, MCP) with a worker \"tool\" (default: off)",
    )
    serve.add_argument(
        "--wake-word",
        help="spoken wake phrase alias list; empty disables the brain gate (default from config)",
    )
    serve.add_argument(
        "--no-wake-word",
        action="store_true",
        help="disable the brain wake-word gate (the client listener owns wake)",
    )
    serve.add_argument("--runs-dir", help="write a JSONL timing log per app session here (local only)")
    serve.add_argument("--pointer", help="pointer lane for `point` lines: dexter or dexter:ws://host:port/ws")
    serve.add_argument(
        "--phone-port",
        type=int,
        default=None,
        help="LAN port for the phone companion (0 = Wi-Fi off; the app session stays loopback-only)",
    )
    serve.add_argument(
        "--approval", choices=["smart", "every", "never"], help="approval preset (default from config: smart)"
    )
    serve.set_defaults(func=cmd_serve)
    speech = sub.add_parser("speech-model", help="on-device speech-to-text: download, check or remove the model")
    speech.add_argument("action", choices=["install", "status", "remove", "catalog"])
    speech.add_argument("model", nargs="?", default="parakeet:v3", metavar="SPEC")
    speech.add_argument("--json", action="store_true", help="machine-readable status (status/catalog actions)")
    speech.set_defaults(func=cmd_speech_model)
    wf = sub.add_parser("workflow", help="saved workflows: list, save, delete, or print the steps of one to run")
    wf.add_argument("--config", help="TOML config path")
    wsub = wf.add_subparsers(dest="action", required=True)
    wl = wsub.add_parser("list", help="show saved workflows")
    wl.add_argument("--json", action="store_true", help="machine-readable output")
    ws = wsub.add_parser("save", help='save a workflow: workflow save <name> "<step 1>; <step 2>"')
    ws.add_argument("name")
    ws.add_argument("body", nargs="+")
    wd = wsub.add_parser("delete", help="delete a saved workflow")
    wd.add_argument("name")
    wr = wsub.add_parser("run", help="print the expanded steps (execute with: run --text 'run workflow ...')")
    wr.add_argument("name")
    wr.add_argument("--arg", default="", help="value for {{arg}} in the workflow")
    wr.add_argument("--json", action="store_true", help="machine-readable output")
    wf.set_defaults(func=cmd_workflow)
    sc = sub.add_parser("shortcuts", help="learned whole-sentence shortcuts: list or delete one")
    sc.add_argument("--config", help="TOML config path")
    ssub = sc.add_subparsers(dest="action", required=True)
    sl = ssub.add_parser("list", help="show learned shortcuts")
    sl.add_argument("--json", action="store_true", help="machine-readable output")
    sd = ssub.add_parser("delete", help="delete a learned shortcut by sentence or template")
    sd.add_argument("template")
    sc.set_defaults(func=cmd_shortcuts)
    dc = sub.add_parser("dictate", help="dictation mode: transcribe audio or text, apply vocabulary, paste at the cursor")
    dc.add_argument("text", nargs="?", help="text to normalize and store (no audio)")
    dc.add_argument("--config", help="TOML config path")
    dc.add_argument("--stt", help="speech-to-text spec (e.g. whisper-local, parakeet:v3, openai:...)")
    dc.add_argument("--stt-language", metavar="CODE", help=STT_LANGUAGE_HELP)
    dc.add_argument("--provider", help="provider used by --cleanup (default from config)")
    dc.add_argument("--voice-file", metavar="WAV", help="16-bit PCM WAV file to transcribe")
    dc.add_argument("--record", type=float, metavar="SECONDS", help="record from the microphone for SECONDS")
    dc.add_argument("--app", default="", help="app name recorded in history")
    dc.add_argument("--cleanup", action="store_true", help="fix punctuation with the configured model (off by default)")
    dc.add_argument("--paste", action="store_true", help="type the result at the cursor")
    dc.add_argument("--last", action="store_true", help="use the last dictation again (with --paste: paste it again)")
    dc.add_argument("--history", nargs="?", const="", metavar="QUERY", help="show or search transcript history")
    dc.add_argument("--clear-history", action="store_true", help="delete transcript history")
    dc.add_argument("--json", action="store_true", help="machine-readable output")
    dc.set_defaults(func=cmd_dictate)
    voc = sub.add_parser("vocabulary", help="dictation vocabulary: terms speech-to-text should spell right")
    voc.add_argument("--config", help="TOML config path")
    vsub = voc.add_subparsers(dest="vaction", required=True)
    vl = vsub.add_parser("list", help="show vocabulary terms")
    vl.add_argument("--json", action="store_true", help="machine-readable output")
    va = vsub.add_parser("add", help="add one or more terms")
    va.add_argument("terms", nargs="+")
    vr = vsub.add_parser("remove", help="remove a term")
    vr.add_argument("term")
    vsub.add_parser("clear", help="remove every term")
    voc.set_defaults(func=cmd_vocabulary)
    mcp = sub.add_parser("mcp", help="expose local brain tools over stdio or HTTP")
    mcp.add_argument("--http", metavar="127.0.0.1:8766")
    mcp.add_argument(
        "--print-config",
        action="store_true",
        help="print ready-to-merge JSON config for Claude Code, Codex and Cursor; starts nothing",
    )
    mcp.add_argument(
        "--client",
        choices=["claude-code", "cursor", "codex"],
        help="with --print-config: print only this client's config object",
    )
    mcp.set_defaults(func=cmd_mcp)
    plugins = sub.add_parser("plugins", help="manage user-authored single-file plugins")
    psub = plugins.add_subparsers(dest="plugins_cmd")
    psub.add_parser("list", help="show approved plugins and their status (the default)")
    pa = psub.add_parser("add", help="review and approve a plugin .py file")
    pa.add_argument("path")
    pa.add_argument("--yes", action="store_true", help="confirm the safety warning")
    pa.add_argument("--enable", action="store_true", help="enable immediately after approval")
    for verb in ("enable", "disable", "remove"):
        pv = psub.add_parser(verb, help=f"{verb} a user plugin")
        pv.add_argument("name")
    pdraft = psub.add_parser("draft", help="write a reviewable plugin template into drafts/")
    pdraft.add_argument("description")
    pdraft.add_argument("--name", required=True, help="snake_case plugin name")
    plugins.set_defaults(func=cmd_plugins)
    from .update import add_parser as add_update_parser

    add_update_parser(sub)  # voxclick update check|download (design: src/voxclick/update.py)

    notes = sub.add_parser("notes", help="per-app notes: instructions the model follows in one app only")
    notes.add_argument("--config", help="TOML config path")
    notes.add_argument("--json", action="store_true", help="one JSON object (VoxClick.app reads it)")
    nsub = notes.add_subparsers(dest="notes_cmd")
    nsub.add_parser("list", help="show every app's notes (the default)")
    na = nsub.add_parser("add", help='add a note for an app: voxclick notes add Mail "Sign emails with Best, Sam"')
    na.add_argument("app")
    na.add_argument("text")
    nr = nsub.add_parser("remove", help="forget every note for an app")
    nr.add_argument("app")
    nsub.add_parser("clear", help="forget all notes for all apps")
    notes.set_defaults(func=cmd_notes)

    remind = sub.add_parser("remind", help="reminders and scheduled tasks: list, add, edit, remove")
    remind.add_argument("--config", help="TOML config path")
    remind.add_argument("--json", action="store_true", help="one JSON object (VoxClick.app reads it)")
    rsub = remind.add_subparsers(dest="remind_cmd")
    rsub.add_parser("list", help="show active reminders and scheduled tasks (the default)")
    ra = rsub.add_parser("add", help='add a reminder: voxclick remind add "buy milk" "at 18:00"')
    ra.add_argument("text")
    ra.add_argument("when")
    ra.add_argument("--task", action="store_true", help="run the text as a task at that time")
    ra.add_argument("--instruction", default="", help="with --task: request sent to the brain")
    re_ = rsub.add_parser("edit", help="edit a reminder or scheduled task")
    re_.add_argument("id", type=int)
    re_.add_argument("--text")
    re_.add_argument("--when", help="new time phrase, e.g. 'every weekday at 8'")
    re_.add_argument("--instruction")
    re_.add_argument("--kind", choices=["reminder", "task"])
    rr = rsub.add_parser("remove", help="remove a reminder by id")
    rr.add_argument("id", type=int)
    for leaf in rsub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="machine-readable output")
    remind.set_defaults(func=cmd_remind)

    recover = sub.add_parser("recover", help="restart recovery: inspect or replay safe plan steps")
    recover.add_argument("--config", help="TOML config path")
    recover.add_argument("--live", action="store_true", help="inject the resumed lines (default: dry run)")
    rsub2 = recover.add_subparsers(dest="recover_cmd")
    rsub2.add_parser("list", help="show recorded runs and what can be resumed (the default)")
    rr2 = rsub2.add_parser("run", help="replay the safe steps of a run")
    rr2.add_argument("run_id")
    recover.set_defaults(func=cmd_recover)

    mem = sub.add_parser("memory", help="long-term memory: list, add, search, ask, edit or delete facts")
    mem.add_argument("--config", help="TOML config path")
    mem.add_argument("--json", action="store_true", help="machine-readable output")
    msub = mem.add_subparsers(dest="memory_cmd")
    msub.add_parser("list", help="show active facts (the default)")
    msub.add_parser("proposals", help="show facts proposed by tasks/sessions awaiting confirmation")
    msub.add_parser("quarantine", help="show untrusted facts held back from answers")
    ma = msub.add_parser("add", help='add a fact: voxclick memory add "my dentist is Dr Rao"')
    ma.add_argument("text")
    ms = msub.add_parser("search", help="search memory")
    ms.add_argument("query")
    ma2 = msub.add_parser("ask", help="answer a question from memory with citations")
    ma2.add_argument("query")
    me = msub.add_parser("edit", help="replace a fact with corrected text")
    me.add_argument("id")
    me.add_argument("text")
    md = msub.add_parser("delete", help="delete a fact by id")
    md.add_argument("id")
    mok = msub.add_parser("accept", help="accept a proposed fact")
    mok.add_argument("id")
    mno = msub.add_parser("reject", help="reject a proposed fact")
    mno.add_argument("id")
    mdec = msub.add_parser("decay", help="apply 45-day confidence decay to eligible active facts")
    mdec.add_argument("--dry-run", action="store_true", help="preview decay without writing")
    msub.add_parser("continuity", help="show entity continuity hints")
    for leaf in msub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="machine-readable output")
    mem.set_defaults(func=cmd_memory)

    ph = sub.add_parser("phone", help="Android companion pairing: show the QR/URL or rotate the token")
    ph.add_argument("--config", help="TOML config path")
    ph.add_argument("--json", action="store_true", help="machine-readable output")
    ph.add_argument("--host", default="127.0.0.1", help="brain bind address (default 127.0.0.1)")
    ph.add_argument("--port", type=int, default=8765, help="brain port (default 8765)")
    ph.add_argument(
        "--lan-port",
        type=int,
        default=None,
        help="LAN port the phone hub listens on (default: config phone_port; 0 = Wi-Fi off)",
    )
    psub = ph.add_subparsers(dest="phone_cmd")
    psub.add_parser("pair", help="show the pairing URL (and QR matrix when qrcode is installed)")
    psub.add_parser("rotate", help="forget the paired phone and issue a new token")
    ph.set_defaults(func=cmd_phone)

    ev = sub.add_parser("evals", help="run the fixed-corpus evals and print pass rates per suite")
    ev.add_argument("names", nargs="*", help="which evals (default: all: intent chain routing numbers language memory safety)")
    ev.add_argument("--json", action="store_true", help="machine-readable output")
    ev.add_argument("--floor", action="store_true", help="exit 1 when any eval is below its floor (CI gate)")
    ev.set_defaults(func=cmd_evals)

    td = sub.add_parser("today", help="what is due, owed and unfinished, plus the last few turns")
    td.add_argument("--json", action="store_true", help="machine-readable output")
    td.add_argument("--config", help="TOML config path")
    td.set_defaults(func=cmd_today)

    ql = sub.add_parser("quality", help="eval pass rates per suite, read-only (the Quality page)")
    ql.add_argument("--json", action="store_true", help="machine-readable output")
    ql.set_defaults(func=cmd_quality)

    mt = sub.add_parser("meeting", help="meetings and long-form transcripts: list, search, notes or export")
    mt.add_argument("--config", help="TOML config path")
    mt.add_argument("--json", action="store_true", help="machine-readable output")
    mtsub = mt.add_subparsers(dest="meeting_cmd")
    mtl = mtsub.add_parser("list", help="list meetings (the default)")
    mtl.add_argument("query", nargs="?", default="", help="optional filter")
    mts = mtsub.add_parser("search", help="search transcripts, notes and speakers")
    mts.add_argument("query")
    mtn = mtsub.add_parser("new", help="start a meeting transcript")
    mtn.add_argument("title")
    mtshow = mtsub.add_parser("show", help="print one meeting")
    mtshow.add_argument("id")
    mtnote = mtsub.add_parser("note", help="add a session note")
    mtnote.add_argument("id")
    mtnote.add_argument("text")
    mtre = mtsub.add_parser("rename", help="rename a meeting or a speaker")
    mtre.add_argument("id")
    mtre.add_argument("value")
    mtre.add_argument("--speaker", metavar="OLD", help="rename this speaker to VALUE instead")
    mte = mtsub.add_parser("end", help="mark a meeting finished")
    mte.add_argument("id")
    mtd = mtsub.add_parser("delete", help="delete a meeting")
    mtd.add_argument("id")
    mtx = mtsub.add_parser("export", help="export a meeting as Markdown")
    mtx.add_argument("id")
    mtx.add_argument("--out", help="write to this file instead of stdout")
    for leaf in mtsub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="machine-readable output")
    mt.set_defaults(func=cmd_meeting)

    db = sub.add_parser("dashboard", help="read-only loopback page: today, turns, approvals, quality, performance")
    db.add_argument("--host", default="127.0.0.1", help="bind address (loopback only by default)")
    db.add_argument("--port", type=int, default=0, help="0 picks a free port (the URL is printed)")
    db.add_argument("--config", help="TOML config path")
    db.set_defaults(func=cmd_dashboard)

    pf = sub.add_parser("perf", help="performance budget dashboard: startup, first token, turns, tools, jobs")
    pf.add_argument("--json", action="store_true", help="machine-readable output")
    pf.add_argument("--config", help="TOML config path")
    pf.set_defaults(func=cmd_perf)

    us = sub.add_parser("usage", help="token usage and estimated cost (local-only)")
    us.add_argument("--session", help="filter to a specific session id")
    us.add_argument("--clear", action="store_true", help="clear recorded usage history")
    us.add_argument("--json", action="store_true", help="machine-readable output")
    us.add_argument("--config", help="TOML config path")
    us.set_defaults(func=cmd_usage)

    cs = sub.add_parser("claude-status", help="check Claude Code CLI subscription sign-in status")
    cs.add_argument("--json", action="store_true", help="machine-readable output")
    cs.add_argument("--config", help="TOML config path")
    cs.set_defaults(func=cmd_claude_status)

    rt = sub.add_parser("routines", help="scheduled agent jobs: list, add, run, pause, resume, edit, delete")
    rtsub = rt.add_subparsers(dest="routines_cmd")
    rtsub.add_parser("list", help="list routines (the default)")
    rta = rtsub.add_parser("add", help='add a routine: routines add "Morning digest" "check weather" "every day at 08:00"')
    rta.add_argument("title")
    rta.add_argument("instruction")
    rta.add_argument("when")
    rte = rtsub.add_parser("edit", help="edit a routine")
    rte.add_argument("id", type=int)
    rte.add_argument("--title", help="new title")
    rte.add_argument("--instruction", help="new instruction")
    rte.add_argument("--when", help="new schedule")
    for name in ("pause", "resume", "delete", "run"):
        leaf = rtsub.add_parser(name, help=f"{name} a routine by id")
        leaf.add_argument("id", type=int)
        if name == "run":
            leaf.add_argument("--dry-run", action="store_true", help="run in dry-run mode")
    rtsub.add_parser("recover", help="recover routine runs interrupted by a restart")
    for leaf in rtsub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="machine-readable output")
        leaf.add_argument("--config", default=argparse.SUPPRESS, help="TOML config path")
    rt.add_argument("--json", action="store_true", help="machine-readable output")
    rt.add_argument("--config", help="TOML config path")
    rt.set_defaults(func=cmd_routines)

    sk = sub.add_parser("skills", help="unified skills: list workflows, shortcuts, and URL-installed skills")
    sksub = sk.add_subparsers(dest="skills_cmd")
    sksub.add_parser("list", help="list all skills (the default)")
    ski = sksub.add_parser("install", help="install a skill from a SKILL.md or workflow JSON URL")
    ski.add_argument("url")
    ski.add_argument("--preview", action="store_true", help="fetch and preview without installing")
    ski.add_argument("--yes", action="store_true", help="confirm installation")
    skr = sksub.add_parser("remove", help="remove an installed skill, workflow, or shortcut")
    skr.add_argument("name")
    skrun = sksub.add_parser("run", help="run an installed skill or workflow")
    skrun.add_argument("name")
    skrun.add_argument("--arg", default="", help="optional {{arg}} value")
    skrun.add_argument("--dry-run", action="store_true", help="run in dry-run mode")
    sked = sksub.add_parser("edit", help="edit a saved workflow")
    sked.add_argument("name")
    sked.add_argument("body", help="semicolon-separated steps")
    for leaf in sksub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="machine-readable output")
        leaf.add_argument("--config", default=argparse.SUPPRESS, help="TOML config path")
    sk.add_argument("--json", action="store_true", help="machine-readable output")
    sk.add_argument("--config", help="TOML config path")
    sk.set_defaults(func=cmd_skills)

    cn = sub.add_parser("connections", help="external MCP servers: add, inspect, enable/disable tools, call")
    cnsub = cn.add_subparsers(dest="connections_cmd")
    cnsub.add_parser("list", help="list configured MCP servers (the default)")
    cns = cnsub.add_parser("add-stdio", help="add a stdio MCP server")
    cns.add_argument("name")
    cns.add_argument("command")
    cns.add_argument("args", nargs="*")
    cns.add_argument("--env", action="append", default=[], help="KEY=VALUE or KEY=env:VAR")
    cnu = cnsub.add_parser("add-url", help="add an HTTP/SSE/streamable-HTTP MCP server")
    cnu.add_argument("name")
    cnu.add_argument("url")
    cnu.add_argument("--transport", default="streamable_http", choices=("streamable_http", "sse", "http"))
    cnu.add_argument("--token-env", default="", help="env var name holding bearer token")
    for leaf_name in ("enable", "disable", "remove", "inspect"):
        leaf = cnsub.add_parser(leaf_name, help=f"{leaf_name} an MCP server")
        leaf.add_argument("name")
    for leaf_name in ("enable-tool", "disable-tool"):
        leaf = cnsub.add_parser(leaf_name, help=f"{leaf_name.replace('-', ' ')} on an MCP server")
        leaf.add_argument("server")
        leaf.add_argument("tool")
    cnc = cnsub.add_parser("call", help="call an enabled MCP tool (mcp.<server>.<tool>)")
    cnc.add_argument("tool")
    cnc.add_argument("--args", default="{}", help="JSON arguments object")
    cnc.add_argument("--yes", action="store_true", help="confirm mutating/sending tool calls")
    cnc.add_argument("--always-allow", action="store_true", help="persist exact tool approval scope")
    for leaf in cnsub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="machine-readable output")
        leaf.add_argument("--config", default=argparse.SUPPRESS, help="TOML config path")
    cn.add_argument("--json", action="store_true", help="machine-readable output")
    cn.add_argument("--config", help="TOML config path")
    cn.set_defaults(func=cmd_connections)

    act = sub.add_parser("activity", help="local activity log: list or clear")
    actsub = act.add_subparsers(dest="activity_cmd")
    actl = actsub.add_parser("list", help="list recent activity")
    # SUPPRESS keeps the parent parser's --kind/--failed/--limit values: plain
    # argparse defaults would otherwise overwrite them with None/False/50.
    actl.add_argument("--kind", default=argparse.SUPPRESS, help="filter by kind (task, routine, approval, mcp, fallback)")
    actl.add_argument("--failed", action="store_true", default=argparse.SUPPRESS, help="show only failed/denied/timed-out entries")
    actl.add_argument("--limit", type=int, default=argparse.SUPPRESS, help="maximum entries to show")
    actsub.add_parser("clear", help="clear activity log")
    for leaf in actsub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="machine-readable output")
        leaf.add_argument("--config", default=argparse.SUPPRESS, help="TOML config path")
    act.add_argument("--kind", help="filter by kind")
    act.add_argument("--failed", action="store_true", help="show only failed entries")
    act.add_argument("--limit", type=int, default=50, help="maximum entries to show")
    act.add_argument("--json", action="store_true", help="machine-readable output")
    act.add_argument("--config", help="TOML config path")
    act.set_defaults(func=cmd_activity)

    ap = sub.add_parser("approvals", help="scoped tool approvals: list, revoke, clear")
    apsub = ap.add_subparsers(dest="approvals_cmd")
    apsub.add_parser("list", help="list saved Always-allow scopes")
    aprev = apsub.add_parser("revoke", help="revoke a saved scope by id or key")
    aprev.add_argument("id")
    apsub.add_parser("clear", help="clear all saved scopes")
    for leaf in apsub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="machine-readable output")
        leaf.add_argument("--config", default=argparse.SUPPRESS, help="TOML config path")
    ap.add_argument("--json", action="store_true", help="machine-readable output")
    ap.add_argument("--config", help="TOML config path")
    ap.set_defaults(func=cmd_approvals)

    pr = sub.add_parser("privacy", help="memory & privacy center: inspect local data and destinations")
    prsub = pr.add_subparsers(dest="privacy_cmd")
    prsub.add_parser("report", help="print read-only privacy & local data summary")
    prsub.add_parser("open", help="print the local data directory path")
    sb = prsub.add_parser("support-bundle", help="export a secret-redacted diagnostic support zip")
    sb.add_argument("--out", default="", help="output zip path (defaults to Desktop/voxclick-support.zip)")
    for leaf in prsub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="machine-readable output")
        leaf.add_argument("--config", default=argparse.SUPPRESS, help="TOML config path")
    pr.add_argument("--json", action="store_true", help="machine-readable output")
    pr.add_argument("--config", help="TOML config path")
    pr.set_defaults(func=cmd_privacy)

    hr = sub.add_parser("harness", help="agent harness: durable goals, memory dream, and notification gate")
    hrsub = hr.add_subparsers(dest="harness_cmd")
    hg = hrsub.add_parser("goal", help="manage durable agent goals")
    hg.add_argument("--set", dest="set_obj", default="", help="create/replace active goal objective")
    hg.add_argument("--complete", default="", help="complete goal by id")
    hg.add_argument("--block", default="", help="mark goal id as blocked")
    hg.add_argument("--reason", default="", help="evidence or block reason")
    hg.add_argument("--list", action="store_true", help="list all goals")
    hrsub.add_parser("dream", help="consolidate memory facts using retention tags")
    he = hrsub.add_parser("evaluate", help="evaluate whether a background response should notify")
    he.add_argument("text", help="response text to evaluate")
    he.add_argument("--kind", default="routine", choices=["routine", "reminder"], help="notification kind")
    he.add_argument("--error", action="store_true", help="treat as an error alert")
    for leaf in hrsub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="machine-readable output")
        leaf.add_argument("--config", default=argparse.SUPPRESS, help="TOML config path")
    hr.add_argument("--json", action="store_true", help="machine-readable output")
    hr.add_argument("--config", help="TOML config path")
    hr.set_defaults(func=cmd_harness)

    e3 = sub.add_parser("explain3d", help="open the bundled loopback 3D explainer stage")
    e3.add_argument("text", nargs="?", default="", help="spoken phrase, e.g. 'show me a 3D DNA helix'")
    e3.add_argument("--model", default="", help="model id (cube, sphere, torus, pyramid, helix, orrery, globe, gears, wave, chart)")
    e3.add_argument("--title", default="")
    e3.add_argument("--url-only", action="store_true", help="print the URL without launching a browser")
    e3.add_argument("--lesson", action="store_true", help="open a live lesson instead of a starter model")
    e3.add_argument("--json", action="store_true")
    e3.set_defaults(func=cmd_explain3d)

    wc = sub.add_parser("webcam", help="one-frame webcam vision: health check or ask with one camera frame")
    wc.add_argument("--ask", default="", help="question to send with one in-memory frame")
    wc.add_argument("--ws", default="ws://127.0.0.1:8765/v1/session")
    wc.add_argument("--index", type=int, default=0)
    wc.add_argument("--json", action="store_true")
    wc.set_defaults(func=cmd_webcam)

    vi = sub.add_parser("voice-id", help="local speaker enrollment and verification")
    vsub = vi.add_subparsers(dest="voice_id_cmd")
    for verb in ("status", "enroll", "verify", "reset"):
        leaf = vsub.add_parser(verb, help=f"{verb} the stored speaker voiceprint")
        leaf.add_argument("--file", action="append", default=[], help="PCM16/WAV sample (enroll needs 3, verify needs 1)")
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS)
    vi.add_argument("--json", action="store_true")
    vi.set_defaults(func=cmd_voice_id)

    jb = sub.add_parser("job", help="job workspaces: list, show, record structured results, resume waits")
    jb.add_argument("--config", help="TOML config path")
    jsub = jb.add_subparsers(dest="job_action")
    jl = jsub.add_parser("list", help="list job workspaces (newest first)")
    jl.add_argument("--json", action="store_true")
    js = jsub.add_parser("show", help="show one job workspace")
    js.add_argument("job_id")
    js.add_argument("--json", action="store_true")
    jr = jsub.add_parser("record", help="record an agent message with structured blocks")
    jr.add_argument("job_id")
    jr.add_argument("--text", default="", help="agent message text")
    jr.add_argument("--file", help="read the agent message from a markdown file")
    jr.add_argument("--no-finalize", action="store_true")
    jr.add_argument("--json", action="store_true")
    jres = jsub.add_parser("resume", help="resolve a WAIT_FOR when a URL matches")
    jres.add_argument("job_id")
    jres.add_argument("--url", default="")
    jres.add_argument("--json", action="store_true")
    jrun = jsub.add_parser("run", help="run an autonomous deliverable job inside an isolated workspace")
    jrun.add_argument("goal")
    jrun.add_argument("--attach", action="append", default=[], help="attached file path (PDF/CSV/XLSX/MD)")
    jrun.add_argument("--resume", metavar="JOB_ID", default="", help="resume a job from its checkpoint")
    jrun.add_argument("--events", action="store_true", help="stream JSONL events (phase/tool/token/result/done) to stdout")
    jrun.add_argument("--json", action="store_true")
    jb.set_defaults(func=cmd_job)

    rt = sub.add_parser("route", help="classify a prompt into chat/desktop/job/schedule with the model router")
    common(rt)
    rt.add_argument("text", help="prompt text to classify")
    rt.add_argument("--provider", help="override provider spec for routing")
    rt.add_argument("--json", action="store_true", default=True, help="print a JSON route decision")
    rt.set_defaults(func=cmd_route)

    dc = sub.add_parser("document", help="read a whole PDF, Word, Excel, PowerPoint or text file (redacted)")
    dc.add_argument("path")
    dc.add_argument("--structured", action="store_true", help="return structured sheets/pages/sections")
    dc.add_argument("--json", action="store_true")
    dc.set_defaults(func=cmd_document)

    pc = sub.add_parser("pc-care", help="read-only PC health: disk, memory, processes and Settings links")
    pc.add_argument("question", nargs="?", default="")
    pc.add_argument("--json", action="store_true")
    pc.set_defaults(func=cmd_pc_care)

    wn = sub.add_parser("whats-new", help="release notes for the features in this build")
    wn.add_argument("--json", action="store_true")
    wn.add_argument("--html", action="store_true")
    wn.set_defaults(func=cmd_whats_new)

    bo = sub.add_parser("blackout", help="offline privacy mode: on, off, or status")
    bo.add_argument("action", nargs="?", default="status", choices=["on", "off", "status"])
    bo.add_argument("--config", help="TOML config path")
    bo.add_argument("--json", action="store_true")
    bo.set_defaults(func=cmd_blackout)

    ls = sub.add_parser("lessons", help="reflection lessons: list or clear")
    ls.add_argument("action", nargs="?", default="list", choices=["list", "clear"])
    ls.add_argument("--app", default="", help="filter by foreground app")
    ls.add_argument("--config", help="TOML config path")
    ls.add_argument("--json", action="store_true")
    ls.set_defaults(func=cmd_lessons)

    dy = sub.add_parser("diary", help="deterministic daily markdown diary")
    dy.add_argument("--recent", type=int, default=7)
    dy.add_argument("--date", default="", help="YYYY-MM-DD")
    dy.add_argument("--config", help="TOML config path")
    dy.add_argument("--json", action="store_true")
    dy.set_defaults(func=cmd_diary)

    br = sub.add_parser("briefing", help="deterministic morning/daily briefing")
    br.add_argument("--config", help="TOML config path")
    br.add_argument("--json", action="store_true")
    br.set_defaults(func=cmd_briefing)

    docs = sub.add_parser("docs", help="local document RAG: ingest or ask")
    docs.add_argument("--config", help="TOML config path")
    docs.add_argument("--json", action="store_true")
    dsub = docs.add_subparsers(dest="docs_cmd")
    di = dsub.add_parser("ingest", help="ingest a local document into RAG")
    di.add_argument("path")
    da = dsub.add_parser("ask", help="query local ingested documents")
    da.add_argument("question")
    for leaf in dsub.choices.values():
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS)
    docs.set_defaults(func=cmd_docs)

    bb = sub.add_parser("browser-bridge", help="Chrome Native Messaging host and loopback HTTP bridge")
    bb.add_argument("--config", help="TOML config path")
    bb.add_argument("--json", action="store_true")
    bsub = bb.add_subparsers(dest="browser_bridge_cmd")
    bbh = bsub.add_parser("host", help="run the Native Messaging host + loopback HTTP bridge")
    bbh.add_argument("--host", default="127.0.0.1")
    bbh.add_argument("--port", type=int, default=62223)
    bbh.add_argument("--token", default=None)
    bbm = bsub.add_parser("manifest", help="print or install the Chrome Native Messaging host manifest")
    bbm.add_argument("--extension-id", required=True, help="Chrome extension ID")
    bbm.add_argument("--host-path", default="", help="path to the native host executable/script")
    bbm.add_argument("--output", default="", help="custom manifest file path")
    bbm.add_argument("--install", action="store_true", help="write manifest and register on Windows")
    bbm.add_argument("--no-registry", action="store_true", help="skip Windows HKCU registry registration")
    bbs = bsub.add_parser("status", help="query the running browser bridge status")
    bbs.add_argument("--host", default="127.0.0.1")
    bbs.add_argument("--port", type=int, default=62223)
    bbs.add_argument("--token", default=None)
    for leaf in bsub.choices.values():
        leaf.add_argument("--config", help="TOML config path", default=argparse.SUPPRESS)
        leaf.add_argument("--json", action="store_true", default=argparse.SUPPRESS)
    bb.set_defaults(func=cmd_browser_bridge)
    return p


def cmd_usage(args) -> int:
    from .usage import UsageStore

    cfg = _config_from_args(args)
    store = UsageStore(cfg.data_dir)
    if getattr(args, "clear", False):
        store.clear()
        if getattr(args, "json", False):
            print(json.dumps({"cleared": True}))
        else:
            print("Usage history cleared.")
        return 0
    summary = store.summary(session=getattr(args, "session", None))
    if getattr(args, "json", False):
        print(json.dumps(summary, indent=2))
        return 0
    total = summary["total"]
    print(
        f"All-time: {total['turns']} turn(s), {total['input_tokens']} in / {total['output_tokens']} out "
        f"({total['total_tokens']} total), est. cost: {total['cost_display']}"
    )
    if summary.get("session"):
        sess = summary["session"]
        print(
            f"Session:  {sess['turns']} turn(s), {sess['input_tokens']} in / {sess['output_tokens']} out "
            f"({sess['total_tokens']} total), est. cost: {sess['cost_display']}"
        )
    by_provider = summary.get("by_provider") or {}
    if by_provider:
        print("\nBy provider:")
        for vendor, row in by_provider.items():
            print(
                f"  {vendor}: {row['turns']} turn(s), {row['input_tokens']} in / {row['output_tokens']} out, "
                f"est. cost: {row['cost_display']}"
            )
    return 0


def cmd_claude_status(args) -> int:
    from .providers.claude_plan import detect_claude

    cfg = _config_from_args(args)
    status = detect_claude(cfg)
    if getattr(args, "json", False):
        print(json.dumps(status, indent=2))
        return 0
    print(status["detail"])
    return 0 if status["signed_in"] else 1


def cmd_routines(args) -> int:
    from .schedules import ScheduleStore, format_when
    from .server.session import Session

    cfg = _config_from_args(args)
    store = ScheduleStore(Path(cfg.data_dir) / "schedules.json")
    sub = getattr(args, "routines_cmd", None) or "list"
    as_json = bool(getattr(args, "json", False))

    def dump(item) -> dict:
        d = item.as_dict()
        d["next_run"] = format_when(item.due_at) if not item.done else "done"
        d["last_run"] = format_when(item.last_run_at) if item.last_run_at else "never"
        return d

    if sub == "recover":
        from .routine_runner import recover_routine_jobs

        recovered = recover_routine_jobs(cfg)
        if as_json:
            print(json.dumps({"recovered": recovered}, indent=2))
        else:
            print(f"Recovered {len(recovered)} interrupted routine job(s)." if recovered else "No interrupted routine runs.")
        return 0
    if sub == "list":
        rows = [dump(r) for r in store.routines(include_done=True)]
        if as_json:
            print(json.dumps(rows, indent=2))
            return 0
        if not rows:
            print("No routines.")
            return 0
        for r in rows:
            state = "paused" if r["paused"] else ("done" if r["done"] else "active")
            print(
                f"[{r['id']}] {r['text']} ({state}, {r['repeat'] or 'once'}, next: {r['next_run']}, "
                f"last: {r['last_run']} {r['last_result']})"
            )
        return 0
    if sub == "add":
        item = store.add_phrase(args.title, args.when, kind="task", instruction=args.instruction)
        if as_json:
            print(json.dumps(dump(item), indent=2))
        else:
            print(f"Added routine [{item.id}] {item.text} (next: {format_when(item.due_at)})")
        return 0
    if sub == "pause":
        item = store.pause(args.id)
        if item is None:
            print(f"Routine {args.id} not found.", file=sys.stderr)
            return 1
        print(json.dumps(dump(item), indent=2) if as_json else f"Paused routine [{item.id}] {item.text}")
        return 0
    if sub == "resume":
        item = store.resume(args.id)
        if item is None:
            print(f"Routine {args.id} not found.", file=sys.stderr)
            return 1
        print(json.dumps(dump(item), indent=2) if as_json else f"Resumed routine [{item.id}] {item.text}")
        return 0
    if sub == "edit":
        item = store.update(args.id, text=args.title, instruction=args.instruction, when=args.when)
        if item is None:
            print(f"Routine {args.id} not found.", file=sys.stderr)
            return 1
        print(json.dumps(dump(item), indent=2) if as_json else f"Updated routine [{item.id}] {item.text}")
        return 0
    if sub == "delete":
        ok = store.remove(args.id)
        if not ok:
            print(f"Routine {args.id} not found.", file=sys.stderr)
            return 1
        print(json.dumps({"deleted": args.id}) if as_json else f"Deleted routine {args.id}.")
        return 0
    if sub == "run":
        if getattr(args, "dry_run", False):
            cfg.dry_run = True
        session = Session(cfg)
        ok = asyncio.run(session.run_routine_now(args.id))
        if not ok:
            print(f"Routine {args.id} not found.", file=sys.stderr)
            return 1
        updated = ScheduleStore(Path(cfg.data_dir) / "schedules.json").get(args.id)
        if as_json:
            print(json.dumps(dump(updated) if updated else {"id": args.id, "ran": True}, indent=2))
        else:
            print(f"Ran routine [{args.id}]: {updated.last_result if updated else 'done'}")
        return 0
    return 1


def cmd_skills(args) -> int:
    from .shortcuts import ShortcutStore
    from .skills import SkillError, SkillStore, fetch_skill
    from .workflows import WorkflowError, WorkflowStore

    cfg = _config_from_args(args)
    data_dir = Path(cfg.data_dir)
    wf_store = WorkflowStore(data_dir)
    sc_store = ShortcutStore(data_dir)
    sk_store = SkillStore(data_dir)
    sub = getattr(args, "skills_cmd", None) or "list"
    as_json = bool(getattr(args, "json", False))

    if sub == "list":
        payload = {
            "workflows": [{"name": k, "body": v} for k, v in wf_store.list()],
            "shortcuts": sc_store.list(),
            "installed": [s.as_dict() for s in sk_store.list()],
            "learn_skills_auto": bool(getattr(cfg, "learn_skills_auto", False)),
        }
        if as_json:
            print(json.dumps(payload, indent=2))
            return 0
        print(f"Workflows ({len(payload['workflows'])}), Shortcuts ({len(payload['shortcuts'])}), Installed ({len(payload['installed'])})")
        for w in payload["workflows"]:
            print(f"  [workflow] {w['name']}: {w['body']}")
        for s in payload["shortcuts"]:
            print(f"  [shortcut] {s.get('template', '')}")
        for i in payload["installed"]:
            print(f"  [installed] {i['name']}: {i['description']} ({len(i['steps'])} step(s))")
        return 0
    if sub == "install":
        try:
            preview = fetch_skill(args.url)
        except SkillError as exc:
            print(f"Skill fetch failed: {exc}", file=sys.stderr)
            return 1
        if getattr(args, "preview", False) or not getattr(args, "yes", False):
            if as_json:
                print(json.dumps({"preview": preview, "installed": False}, indent=2))
            else:
                print(f"Skill: {preview['name']}\nDescription: {preview['description']}\nSteps:")
                for idx, step in enumerate(preview["steps"], 1):
                    print(f"  {idx}. {step}")
                print("\nRe-run with --yes to confirm installation.")
            return 0 if getattr(args, "preview", False) else 1
        saved = sk_store.install(preview, confirmed=True)
        print(json.dumps({"installed": True, "skill": saved.as_dict()}, indent=2) if as_json else f"Installed skill {saved.name!r}.")
        return 0
    if sub == "remove":
        removed = sk_store.remove(args.name)
        if not removed:
            try:
                removed = wf_store.delete(args.name)
            except WorkflowError:
                removed = False
        if not removed:
            removed = sc_store.delete(args.name)
        if not removed:
            print(f"Skill {args.name!r} not found.", file=sys.stderr)
            return 1
        print(json.dumps({"removed": args.name}) if as_json else f"Removed {args.name!r}.")
        return 0
    if sub == "edit":
        saved = wf_store.save(args.name, args.body)
        print(json.dumps({"name": saved, "body": args.body}) if as_json else f"Updated workflow {saved!r}.")
        return 0
    if sub == "run":
        from .server.session import Session
        from .workflows import WorkflowError

        if getattr(args, "dry_run", False):
            cfg.dry_run = True
        arg = getattr(args, "arg", "")
        installed = sk_store.get(args.name)
        try:
            lines = installed.steps if installed is not None else wf_store.expand(args.name, arg)
        except WorkflowError:
            print(f"Skill or workflow {args.name!r} not found.", file=sys.stderr)
            return 1
        session = Session(cfg)
        phrase = f"run workflow {args.name}" + (f" with {arg}" if arg else "")

        async def _run_skill():
            desc = await session.maybe_workflow(phrase, mode="dry-run" if cfg.dry_run else None)
            if session.job is not None:
                await session.job
            return desc

        desc = asyncio.run(_run_skill())
        task_id = desc.get("task_id") if isinstance(desc, dict) else None
        notes = session.tasks.notes(task_id) if task_id is not None else []
        failed = task_id in session.stopped
        if as_json:
            print(json.dumps({"ran": args.name, "ok": not failed, "steps": lines, "notes": notes, "task": desc}, indent=2, default=str))
        else:
            print(f"Ran skill {args.name!r} ({len(lines)} step(s)): {'; '.join(notes) or ('failed' if failed else 'done')}")
        return 1 if failed else 0
    return 1


def cmd_connections(args) -> int:
    from .mcp.client import MCPConnectionManager

    cfg = _config_from_args(args)
    mgr = MCPConnectionManager(cfg.data_dir)
    sub = getattr(args, "connections_cmd", None) or "list"
    as_json = bool(getattr(args, "json", False))

    if sub == "list":
        servers = [s.as_dict() for s in mgr.list_servers()]
        if as_json:
            print(json.dumps({"servers": servers, "enabled_tools": mgr.enabled_tools()}, indent=2))
            return 0
        if not servers:
            print("No MCP connections configured.")
            return 0
        for s in servers:
            state = "enabled" if s["enabled"] else "disabled"
            print(f"[{s['name']}] {s['transport']} ({state}) allowed_tools={len(s['allowed_tools'])}")
        return 0
    if sub == "add-stdio":
        env_map: dict[str, str] = {}
        for pair in getattr(args, "env", []) or []:
            if "=" in pair:
                k, _, v = pair.partition("=")
                env_map[k.strip()] = v.strip()
        item = mgr.add_stdio(args.name, args.command, args.args, env_map)
        print(json.dumps(item.as_dict(), indent=2) if as_json else f"Added stdio MCP server {item.name!r}.")
        return 0
    if sub == "add-url":
        item = mgr.add_url(args.name, args.url, transport=args.transport, token_env=args.token_env)
        print(json.dumps(item.as_dict(), indent=2) if as_json else f"Added {item.transport} MCP server {item.name!r}.")
        return 0
    if sub in ("enable", "disable"):
        item = mgr.set_server_enabled(args.name, sub == "enable")
        if item is None:
            print(f"MCP server {args.name!r} not found.", file=sys.stderr)
            return 1
        print(json.dumps(item.as_dict(), indent=2) if as_json else f"{sub.title()}d {item.name!r}.")
        return 0
    if sub == "remove":
        ok = mgr.remove_server(args.name)
        if not ok:
            print(f"MCP server {args.name!r} not found.", file=sys.stderr)
            return 1
        print(json.dumps({"removed": args.name}) if as_json else f"Removed {args.name!r}.")
        return 0
    if sub == "inspect":
        info = asyncio.run(mgr.inspect_server(args.name))
        if as_json:
            print(json.dumps(info, indent=2))
        else:
            print(f"{info['name']}: {info['status']}" + (f" ({info['error']})" if info.get("error") else ""))
            for t in info.get("tools", []):
                state = "enabled" if t["enabled"] else "disabled"
                print(f"  {t['namespaced']} [{state}] - {t['description']}")
        return 0 if info["status"] in ("connected", "disabled") else 1
    if sub in ("enable-tool", "disable-tool"):
        item = mgr.set_tool_enabled(args.server, args.tool, sub == "enable-tool")
        if item is None:
            print(f"MCP server {args.server!r} not found.", file=sys.stderr)
            return 1
        print(json.dumps(item.as_dict(), indent=2) if as_json else f"Updated {args.server}.{args.tool}.")
        return 0
    if sub == "call":
        from .approvals import ApprovalStore

        parsed_args = json.loads(args.args or "{}")
        scope_key = f"mcp_tool:{args.tool}"
        approvals = ApprovalStore(cfg.data_dir)

        def _approve(_w: str) -> bool:
            if approvals.has_active(scope_key):
                return True
            if getattr(args, "always_allow", False):
                approvals.grant("mcp_tool", scope_key, args.tool)
                return True
            return bool(args.yes)

        out = asyncio.run(mgr.call_tool(args.tool, parsed_args, approve=_approve))
        print(json.dumps({"tool": args.tool, "output": out}, indent=2) if as_json else out)
        return 0
    return 1


def cmd_activity(args) -> int:
    from .activity import ActivityStore

    cfg = _config_from_args(args)
    store = ActivityStore(cfg.data_dir)
    sub = getattr(args, "activity_cmd", None) or "list"
    as_json = bool(getattr(args, "json", False))
    if sub == "clear":
        store.clear()
        print(json.dumps({"cleared": True}) if as_json else "Activity cleared.")
        return 0
    rows = store.list(
        kind=getattr(args, "kind", None),
        failed=bool(getattr(args, "failed", False)),
        limit=int(getattr(args, "limit", 50) or 50),
    )
    if as_json:
        print(json.dumps(rows, indent=2))
        return 0
    if not rows:
        print("No activity recorded.")
        return 0
    for r in rows:
        err = f" ({r['error']})" if r.get("error") else ""
        print(f"[{r.get('kind')}] {r.get('status')}: {r.get('summary')}{err}")
    return 0


def cmd_approvals(args) -> int:
    from .approvals import ApprovalStore

    cfg = _config_from_args(args)
    store = ApprovalStore(cfg.data_dir)
    sub = getattr(args, "approvals_cmd", None) or "list"
    as_json = bool(getattr(args, "json", False))
    if sub == "list":
        rows = store.list()
        if as_json:
            print(json.dumps(rows, indent=2))
            return 0
        if not rows:
            print("No saved approvals.")
            return 0
        for r in rows:
            print(f"[{r['id']}] {r['key']} ({r.get('label', '')})")
        return 0
    if sub == "revoke":
        ok = store.revoke(args.id)
        if not ok:
            print(f"Approval {args.id!r} not found.", file=sys.stderr)
            return 1
        print(json.dumps({"revoked": args.id}) if as_json else f"Revoked {args.id}.")
        return 0
    if sub == "clear":
        store.clear()
        print(json.dumps({"cleared": True}) if as_json else "Approvals cleared.")
        return 0
    return 1


def cmd_privacy(args) -> int:
    from .privacy_center import collect_report, export_support_bundle

    cfg = _config_from_args(args)
    sub = getattr(args, "privacy_cmd", None) or "report"
    as_json = bool(getattr(args, "json", False))
    if sub == "open":
        print(json.dumps({"data_dir": str(cfg.data_dir)}) if as_json else str(cfg.data_dir))
        return 0
    if sub == "support-bundle":
        raw_out = str(getattr(args, "out", "") or "").strip()
        dest = Path(raw_out) if raw_out else (Path.home() / "Desktop" / "voxclick-support.zip")
        saved = export_support_bundle(cfg, dest)
        print(json.dumps({"path": str(saved)}) if as_json else f"Support bundle saved to: {saved}")
        return 0
    report = collect_report(cfg)
    if as_json:
        print(json.dumps(report, indent=2))
        return 0
    dest = report["destinations"]
    print(
        f"Provider: {dest['provider']} | Decider: {dest['decider']} | "
        f"Lite mode: {dest['lite_mode']} | App notes: {dest['app_notes']}"
    )
    if dest["fallback_providers"]:
        print(f"Fallback providers: {', '.join(dest['fallback_providers'])}")
    if dest["offline_provider"]:
        print(f"Offline fallback: {dest['offline_provider']} (Lite mode)")
    print(
        f"Memory: {report['memory']['active_count']} active, "
        f"{report['memory']['proposals_count']} proposed, "
        f"{report['memory']['quarantine_count']} quarantined"
    )
    print(
        f"Routines: {report['routines']['total']} | Skills: {report['skills']} | "
        f"MCP servers: {len(report['mcp_servers'])} | Activity: {report['activity_count']} | "
        f"Approvals: {report['approvals_count']}"
    )
    return 0


def cmd_harness(args) -> int:
    from dataclasses import asdict
    from .brain.harness import GoalStore, MemoryDreamer, NotificationEvaluator
    from .memory import MemoryStore

    cfg = _config_from_args(args)
    sub = getattr(args, "harness_cmd", None) or "goal"
    as_json = bool(getattr(args, "json", False))

    if sub == "goal":
        store = GoalStore(cfg.data_dir)
        try:
            if getattr(args, "set_obj", ""):
                g = store.create(args.set_obj, replace=True)
                print(json.dumps(asdict(g), indent=2) if as_json else f"Goal {g.id}: {g.objective}")
                return 0
            if getattr(args, "complete", ""):
                g = store.complete(args.complete, evidence=getattr(args, "reason", ""))
                print(json.dumps(asdict(g), indent=2) if as_json else f"Completed {g.id}")
                return 0
            if getattr(args, "block", ""):
                g = store.block(args.block, reason=getattr(args, "reason", "") or "blocked")
                print(json.dumps(asdict(g), indent=2) if as_json else f"Blocked {g.id}")
                return 0
        except (KeyError, ValueError) as exc:
            print(json.dumps({"error": str(exc)}) if as_json else str(exc), file=sys.stderr)
            return 1
        if getattr(args, "list", False):
            items = [asdict(g) for g in store.list()]
            print(json.dumps(items, indent=2) if as_json else "\n".join(f"{g['id']} [{g['status']}] {g['objective']}" for g in items) or "No goals.")
            return 0
        active = store.active()
        print(json.dumps(asdict(active) if active else None, indent=2) if as_json else (f"{active.id}: {active.objective}" if active else "No active goal."))
        return 0

    if sub == "dream":
        db_path = Path(cfg.data_dir) / "memory.db"
        if not db_path.is_file():
            out = {"kept": [], "dropped": 0, "deduplicated": 0}
            print(json.dumps(out) if as_json else "No memory.db found.")
            return 0
        mem = MemoryStore(db_path)
        res = MemoryDreamer().consolidate_store(mem)
        out = {"kept": len(res.kept), "dropped": res.dropped, "deduplicated": res.deduplicated}
        print(json.dumps(out) if as_json else f"Dreamed memory: kept={out['kept']}, dropped={out['dropped']}, deduped={out['deduplicated']}")
        return 0

    if sub == "evaluate":
        decision = NotificationEvaluator().evaluate(
            args.text,
            kind=getattr(args, "kind", "routine"),
            is_error=bool(getattr(args, "error", False)),
        )
        out = {"notify": decision.notify, "reason": decision.reason}
        print(json.dumps(out) if as_json else f"notify={decision.notify} ({decision.reason})")
        return 0

    return 1


def _running_apps() -> list[tuple[str, str]]:
    """(bundle file name, name macOS shows) for each running app; empty off
    macOS or without AppKit."""
    if sys.platform != "darwin":
        return []
    try:
        from AppKit import NSWorkspace
    except Exception:
        return []
    out = []
    for running in NSWorkspace.sharedWorkspace().runningApplications():
        shown, url = running.localizedName(), running.bundleURL()
        if shown and url is not None:
            out.append((str(url.lastPathComponent()), str(shown)))
    return out


def cmd_recover(args) -> int:
    from .tasks.recovery import RunJournal

    cfg = _config_from_args(args)
    journal = RunJournal(Path(cfg.runs_dir) / "recovery.jsonl")
    action = getattr(args, "recover_cmd", None) or "list"
    if action == "list":
        ids = journal.run_ids()
        if not ids:
            print("no recorded runs")
            return 0
        for run_id in ids:
            print(journal.recover(run_id).summary())
        return 0

    report = journal.recover(args.run_id)
    for record in report.abandoned:
        print(f"not replaying side-effecting step {record.step_id}: {record.line}")
    if not report.resume:
        print("no safe steps to resume")
        return 1

    from .act.executor import Executor
    from .act.quartz import DryRunBackend
    from .brain import Brain, BrainConfig
    from .capture.ring import FrameRing
    from .clock import SessionClock
    from .decide.fake import FakeDecider
    from .providers.fake import FakeProvider
    from .safety.gate import SafetyGate
    from .safety.killswitch import KillSwitch
    from .tasks import TaskStore
    from .types import Frame

    clock = SessionClock()
    ring = FrameRing(cfg.ring_size)
    ring.push(Frame(b"\xff\xd8jpeg", 1280, 720, clock.now()))
    killswitch = KillSwitch()
    decider = FakeDecider({"risk": 0, "step_done": 0.9})
    backend = DryRunBackend()
    executor = Executor(backend, clock, killswitch, live=bool(getattr(args, "live", False)))
    brain = Brain(
        provider=FakeProvider(script=""),
        decider=decider,
        ring=ring,
        executor=executor,
        gate=SafetyGate(decider, live=bool(getattr(args, "live", False))),
        clock=clock,
        killswitch=killswitch,
        tasks=TaskStore(),
        config=BrainConfig(dry_run=not getattr(args, "live", False), max_seconds=cfg.max_seconds),
        printer=lambda msg: print(msg),
    )
    for record in report.resume:
        journal.mark_resumed(args.run_id, record.step_id, record.action, record.line)
    result = asyncio.run(brain.run_lines(report.lines, title=f"recover {args.run_id}"))
    print(f"recovery: {result.status} — {result.summary or f'{result.commands} command(s)'}")
    return 0 if result.status in ("done", "ok") else 1


def _format_schedule_line(item, when: str) -> str:
    kind = " [task]" if item.kind == "task" else ""
    line = f"#{item.id}:{kind} {item.text} at {when}"
    if item.repeat:
        line += f" ({item.repeat})"
    if item.last_result:
        line += f" [last: {item.last_result}]"
    return line


def cmd_remind(args) -> int:
    from .schedules import ScheduleStore, format_when

    cfg = _config_from_args(args)
    store = ScheduleStore(Path(cfg.data_dir) / "schedules.json")
    action = getattr(args, "remind_cmd", None) or "list"
    as_json = bool(getattr(args, "json", False))
    try:
        if action == "add":
            reminder = store.add_phrase(
                args.text,
                args.when,
                kind="task" if getattr(args, "task", False) else "reminder",
                instruction=getattr(args, "instruction", "") or (args.text if getattr(args, "task", False) else ""),
            )
            if as_json:
                print(json.dumps({"ok": True, "reminder": reminder.as_dict()}))
            else:
                print(_format_schedule_line(reminder, format_when(reminder.due_at)))
        elif action == "edit":
            try:
                reminder = store.update(
                    args.id,
                    text=args.text,
                    when=args.when,
                    instruction=args.instruction,
                    kind=getattr(args, "kind", None),
                )
            except ValueError as exc:
                print(f"error: {exc}", file=sys.stderr)
                return 2
            if reminder is None:
                print(f"no reminder #{args.id}", file=sys.stderr)
                return 1
            if as_json:
                print(json.dumps({"ok": True, "reminder": reminder.as_dict()}))
            else:
                print(_format_schedule_line(reminder, format_when(reminder.due_at)))
        elif action == "remove":
            if not store.remove(args.id):
                print(f"no reminder #{args.id}", file=sys.stderr)
                return 1
            if as_json:
                print(json.dumps({"ok": True, "removed": args.id}))
            else:
                print(f"removed reminder #{args.id}")
        else:
            items = store.list()
            if as_json:
                print(json.dumps({"reminders": [item.as_dict() for item in items]}))
                return 0
            if not items:
                print("no reminders yet: voxclick remind add \"buy milk\" \"at 18:00\"")
            for item in items:
                print(_format_schedule_line(item, format_when(item.due_at)))
            print(f"(stored in {store.path})")
    except ValueError as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


def cmd_notes(args) -> int:
    from .app_notes import MAX_APPS, MAX_CHARS, MAX_LINES, AppNotes, AppNotesError, shown_name_hint

    try:
        cfg = _config_from_args(args)
    except ConfigError as exc:
        if not getattr(args, "json", False):
            raise
        # VoxClick.app shows this line in Settings instead of a silent failure.
        message = f"The brain's config file has an error, so notes cannot be read or changed until it is fixed: {exc}"
        print(json.dumps({"ok": False, "error": message, "app": None, "apps": {}, "enabled": True}))
        return 2
    store = AppNotes.in_data_dir(cfg.data_dir)
    if getattr(args, "json", False):
        return _notes_json(args, cfg, store)
    try:
        match args.notes_cmd or "list":
            case "add":
                app, lines = store.add(args.app, args.text)
                print(f"{app}: {len(lines)} of {MAX_LINES} notes")
                if shown := shown_name_hint(app, _running_apps()):
                    print(
                        f'note: macOS shows this app as "{shown}" here, and notes are matched by that name, '
                        f'so these will not be used. Add them under it: voxclick notes add "{shown}" "..."',
                        file=sys.stderr,
                    )
            case "remove":
                app = store.remove(args.app)
                if app is None:
                    print(f"no notes for {args.app.strip()}")
                    return 1
                print(f"removed the notes for {app}")
            case "clear":
                store.clear()
                print("removed all app notes")
            case _:
                notes = store.all()
                if not notes:
                    print('no app notes yet: voxclick notes add <App> "<note>"')
                for app, lines in notes.items():
                    print(f"{app}:")
                    for line in lines:
                        print(f"  - {line}")
                print(
                    f"(up to {MAX_APPS} apps, {MAX_LINES} notes each, {MAX_CHARS} characters per note; "
                    f"stored in {store.path})"
                )
                if not cfg.app_notes:
                    print("note: app_notes is off in the config, so these are not sent to the model")
    except AppNotesError as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


def _notes_json(args, cfg, store) -> int:
    """One JSON object for VoxClick.app (Settings > Privacy): the outcome, the
    app name the notes are stored under, every app's notes, and whether notes
    are sent at all. Exit 0 when the action worked. ASCII only (\\u escapes,
    which Swift decodes): the output survives any locale's stdout encoding."""
    from .app_notes import AppNotesError

    out = {"ok": True, "error": None, "app": None, "apps": {}, "enabled": bool(cfg.app_notes)}
    try:
        match args.notes_cmd or "list":
            case "add":
                out["app"], _ = store.add(args.app, args.text)
            case "remove":
                out["app"] = store.remove(args.app)
                if out["app"] is None:
                    out.update(ok=False, error=f"no notes for {args.app.strip()}")
            case "clear":
                store.clear()
    except AppNotesError as exc:
        out.update(ok=False, error=str(exc))
    try:
        out["apps"] = store.all()  # what is stored now, also after a refused change
    except AppNotesError as exc:
        out.update(ok=False, error=out["error"] or str(exc))
    print(json.dumps(out, ensure_ascii=True))
    return 0 if out["ok"] else 1


def serve_notes(cfg: Config) -> list[str]:
    """Adjust cfg for an unattended brain and say what changed, in plain words."""
    notes = []
    if not _vendor_has_key(cfg, cfg.decider):
        notes.append(f"safety checker {cfg.decider} has no key, using the offline 'local' checker")
        cfg.decider = "local"
    if (
        not _vendor_has_key(cfg, cfg.stt)
        and _key_vendor(cfg.provider) == "deepseek"
        and _vendor_has_key(cfg, cfg.provider)
    ):
        # Only when DeepSeek is the planner: it already gets the screen, so
        # voice never goes to a company the app did not name.
        notes.append(f"speech-to-text {cfg.stt} has no key, using deepseek:asr")
        cfg.stt = "deepseek:asr"
    from_app = os.environ.get(APP_KEYS_ENV)
    key_vendor = _key_vendor(cfg.provider)
    if not _vendor_has_key(cfg, cfg.provider):
        env = KEY_ENV_FOR.get(key_vendor or "", f"a {key_vendor} key")
        if from_app is not None:
            notes.append(
                f"model {cfg.provider} needs {env}, which is not saved in VoxClick.app: tasks will fail "
                "until you paste it in Settings > Models or pick another model"
            )
        else:
            notes.append(
                f"model {cfg.provider} needs {env}, which is not set: tasks will fail until you export "
                f"{env}=... before starting this brain, or pick another model. Keys saved in "
                "VoxClick.app reach only the brain the app starts"
            )
    elif key_vendor is not None:
        src = cfg.api_key_source(key_vendor)
        supplied = set(filter(None, (from_app or "").split(",")))
        where = "from VoxClick.app (Keychain)" if src in supplied else "from this environment"
        notes.append(f"model {cfg.provider} uses {src}, {where}")
    from .audio.stt import LOCAL_VENDOR, LocalURLError, language_name, loopback_url

    if split_spec(cfg.stt)[0] == LOCAL_VENDOR:
        try:
            notes.append(
                f"speech-to-text {cfg.stt} at {loopback_url(cfg.base_url_unchecked(LOCAL_VENDOR))}: "
                "audio stays on this Mac"
            )
        except LocalURLError as exc:
            notes.append(f"speech-to-text {cfg.stt} is refused: {exc}")
    if cfg.stt_language:
        notes.append(f"spoken language: {language_name(cfg.stt_language)} ({cfg.stt_language})")
    if cfg.lite_mode:
        notes.append(
            "lite mode is on: chat, reminders, memory, web tools and dictation work; "
            "screen capture, OCR, overlays, app control and file/shell actions are disabled"
        )
    return notes


def interpreter_line(executable: str | None = None, prefix: str | None = None, base_prefix: str | None = None) -> str:
    """One startup line naming the Python that runs this brain, so a log shows
    whether the app used its bundled runtime, a venv, or another Python."""
    import platform

    exe = executable or sys.executable
    prefix = prefix or sys.prefix
    base_prefix = base_prefix or sys.base_prefix
    p = Path(prefix)
    if p.name == "python" and p.parent.name == "brain" and (p.parent / "manifest.json").exists():
        origin = "bundled in VoxClick.app"
    elif prefix != base_prefix:
        origin = f"venv {prefix}"
    else:
        origin = "not bundled"
    return f"brain python: {exe} (Python {platform.python_version()}, {origin})"


def exit_with_app(stdin=None) -> None:
    """VoxClick.app keeps our stdin open; when the app goes away (even a crash
    or force quit) stdin closes and the brain it started exits with it, so a
    stale brain with old keys never outlives the app."""
    import signal
    import threading

    stream = stdin or sys.stdin.buffer

    def watch():
        try:
            while stream.read(4096):
                pass
        except (OSError, ValueError):
            pass
        os.kill(os.getpid(), signal.SIGTERM)

    threading.Thread(target=watch, name="exit-with-app", daemon=True).start()


def cmd_serve(args):
    from .server import serve

    cfg = _config_from_args(args)
    if getattr(args, "runs_dir", None):
        cfg.log_sessions = True
    print(interpreter_line(), flush=True)
    for note in serve_notes(cfg):
        print(f"note: {note}", flush=True)
    if os.environ.get("VOXCLICK_EXIT_WITH_APP") == "1":
        exit_with_app()
    from .audio import local_speech

    if local_speech.is_local(cfg.stt):
        if why := local_speech.problem(cfg.stt):
            print(f"note: push to talk will not work yet. {why}", flush=True)
        local_speech.preload(cfg.stt)
    if cfg.pointer and cfg.pointer.strip().lower() not in ("off", "none"):
        from .point import PointerError, pointer_url

        try:
            print(
                f"pointer lane: {cfg.pointer} at {pointer_url(cfg.pointer, cfg)} "
                "(used only by clients with a target app)",
                flush=True,
            )
        except PointerError as exc:
            print(f"error: {exc}", file=sys.stderr)
            return 2
    print(
        f"brain listening on ws://{args.host}:{args.port}/v1/session (provider={cfg.provider} decider={cfg.decider})",
        flush=True,
    )
    try:
        asyncio.run(serve(args.host, args.port, cfg))
    except OSError as exc:
        # 48 on macOS, 98 on Linux; Windows sockets report WSAEADDRINUSE (10048).
        if exc.errno in (errno.EADDRINUSE, getattr(errno, "WSAEADDRINUSE", None)):
            check = f"netstat -ano | findstr :{args.port}" if sys.platform == "win32" else f"lsof -i :{args.port}"
            print(
                f"error: port {args.port} is already in use. Another brain may be running "
                f"(check with: {check}), or pass --port.",
                file=sys.stderr,
            )
            return 2
        raise
    except KeyboardInterrupt:
        return 0


def cmd_speech_model(args):
    """Short lines VoxClick.app reads. status: "unavailable" (wrong Python), or
    "needs-runtime" if the local-stt extra is missing, then "<spec>
    ready|missing" per model. install: "progress 0.42" lines, then "ready"
    or "error <why>". The local-stt extra ships with the brain; nothing here
    installs Python packages."""
    import signal
    import threading

    from .audio import local_speech

    try:
        local_speech.ensure_catalog()
    except local_speech.LocalSpeechError as exc:
        print(f"error {exc}", flush=True)
        return 1
    if args.action == "remove":
        try:
            local_speech.remove(args.model)
        except local_speech.LocalSpeechError as exc:
            print(f"error {exc}", flush=True)
            return 1
        print("missing", flush=True)
        return 0
    if args.action == "catalog":
        if getattr(args, "json", False):
            print(json.dumps({"models": local_speech.catalog()}, indent=1), flush=True)
        else:
            for item in local_speech.catalog():
                extra = " (custom)" if not item["builtin"] else ""
                print(f"{item['spec']}{extra} {'installed' if item['installed'] else 'missing'}", flush=True)
        return 0
    runtime = local_speech.runtime_available()
    if args.action == "status":
        if getattr(args, "json", False):
            payload = {
                "python_supported": local_speech.python_supported(),
                "runtime": bool(runtime),
                "models": {
                    spec: ("ready" if runtime and local_speech.installed(spec) else "missing")
                    for spec in local_speech.MODELS
                },
            }
            if not local_speech.python_supported():
                payload["error"] = local_speech.UNSUPPORTED
            elif not runtime:
                payload["error"] = local_speech.NO_RUNTIME
            print(json.dumps(payload, indent=1), flush=True)
            return 0
        if not local_speech.python_supported():
            print("unavailable", flush=True)
            print(local_speech.UNSUPPORTED, file=sys.stderr)
            return 0
        if not runtime:
            print("needs-runtime", flush=True)
        for spec in local_speech.MODELS:
            print(spec, "ready" if runtime and local_speech.installed(spec) else "missing", flush=True)
        return 0
    # Cancel in the app is a SIGTERM: exit through the cleanup, which deletes
    # the partial file.
    if threading.current_thread() is threading.main_thread():
        signal.signal(signal.SIGTERM, lambda *_: sys.exit(143))
    shown = -1

    def progress(p):
        nonlocal shown
        if int(p * 100) > shown:
            shown = int(p * 100)
            print(f"progress {p:.2f}", flush=True)

    try:
        if not local_speech.python_supported():
            raise local_speech.LocalSpeechError(local_speech.UNSUPPORTED)
        if not runtime:
            raise local_speech.LocalSpeechError(local_speech.NO_RUNTIME)
        local_speech.install(args.model, progress)
    except local_speech.LocalSpeechError as exc:
        print(f"error {exc}", flush=True)
        return 1
    print("ready", flush=True)
    return 0


def cmd_workflow(args) -> int:
    """Saved workflows in the brain's data dir (`workflows.json`). `run`
    prints the expanded command lines; to execute a workflow, run
    `voxclick run --text "run workflow <name> [with <arg>]"`."""
    from .workflows import WorkflowError, WorkflowStore

    cfg = _config_from_args(args)
    store = WorkflowStore(cfg.data_dir)
    try:
        if args.action == "list":
            items = store.list()
            if args.json:
                print(json.dumps({"workflows": [{"name": k, "steps": v} for k, v in items]}, indent=1))
            elif not items:
                print("no workflows saved")
            else:
                for k, v in items:
                    print(f"{k}: {v}")
            return 0
        if args.action == "save":
            body = " ".join(args.body)
            key = store.save(args.name, body)
            print(f'workflow "{key}" saved')
            return 0
        if args.action == "delete":
            if not store.delete(args.name):
                print(f'error: no workflow named "{args.name}"', file=sys.stderr)
                return 1
            print(f'workflow "{args.name}" deleted')
            return 0
        lines = store.expand(args.name, args.arg or "")
    except WorkflowError as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    if args.json:
        print(json.dumps({"workflow": args.name, "lines": lines}, indent=1))
    else:
        for line in lines:
            print(line)
    return 0


def cmd_memory(args) -> int:
    """Long-term memory in the brain's data dir (SQLite)."""
    from .memory import MemoryStore

    cfg = _config_from_args(args)
    store = MemoryStore(Path(cfg.data_dir) / "memory.db")
    action = getattr(args, "memory_cmd", None) or "list"
    try:
        if action == "add":
            row = store.remember(args.text, source="user", confidence=1.0)
            if row["status"] == "quarantined":
                print(f"error: that text was quarantined as unsafe ({row['id']})", file=sys.stderr)
                return 1
            payload = {"ok": True, "fact": row}
        elif action == "search":
            found = store.search(args.query)
            payload = {"query": args.query, "facts": found}
            if not args.json:
                if not found:
                    print("nothing found in memory")
                for f in found:
                    print(f"{f['id']}: {f['content']} (source: {f['source']}, score: {f.get('score', 0):.2f})")
                return 0
        elif action == "ask":
            ans = store.answer(args.query)
            payload = ans
            if not args.json:
                print(ans["text"])
                return 0
        elif action == "edit":
            try:
                edited = store.update(args.id, args.text, source="user")
            except KeyError:
                print(f"error: no fact {args.id}", file=sys.stderr)
                return 1
            payload = {"ok": True, "fact": edited}
        elif action == "delete":
            removed = store.delete(args.id)
            payload = {"ok": removed, "id": args.id}
            if not args.json:
                print(f"deleted {args.id}" if removed else f"error: no fact {args.id}", file=sys.stdout if removed else sys.stderr)
                return 0 if removed else 1
        elif action == "accept":
            try:
                resolved = store.resolve_proposal(args.id, accept=True)
            except KeyError:
                print(f"error: no proposal {args.id}", file=sys.stderr)
                return 1
            payload = {"ok": True, "fact": resolved}
        elif action == "reject":
            try:
                resolved = store.resolve_proposal(args.id, accept=False)
            except KeyError:
                print(f"error: no proposal {args.id}", file=sys.stderr)
                return 1
            payload = {"ok": True, "fact": resolved}
        elif action == "decay":
            dry = bool(getattr(args, "dry_run", False))
            res = store.decay(dry_run=dry)
            payload = res
            if not args.json:
                print(
                    f"decay (dry_run={dry}): checked={res['checked']} decayed={res['decayed']} "
                    f"immune={res['immune']} below_threshold={res['below_threshold']}"
                )
                return 0
        elif action == "continuity":
            lines = store.continuity()
            payload = {"continuity": lines}
            if not args.json:
                if not lines:
                    print("no continuity hints yet")
                for ln in lines:
                    print(ln)
                return 0
        else:
            if action == "proposals":
                items = store.proposals()
            elif action == "quarantine":
                items = store.quarantined()
            else:
                items = store.list_facts("active")
            payload = {"facts": items}
            if not args.json:
                if not items:
                    print("no facts in memory yet" if action == "list" else f"no {action} facts")
                for f in items:
                    extra = f" ({f['fact_key']})" if f.get("fact_key") else ""
                    print(f"{f['id']}: {f['content']}{extra} [source: {f['source']}]")
                return 0
        if args.json:
            print(json.dumps(payload, indent=1))
        else:
            fact = payload.get("fact")
            if fact:
                print(f"{fact['id']}: {fact['content']} [{fact['status']}]")
            elif action == "add":
                print(f"remembered: {args.text}")
        return 0
    finally:
        store.close()


def cmd_phone(args) -> int:
    """Pairing for the Android companion (server/phone.py)."""
    from .server.phone import PhoneHub

    cfg = _config_from_args(args)
    lan_port = getattr(args, "lan_port", None)
    if lan_port is None:
        lan_port = getattr(cfg, "phone_port", 0) or 0
    hub = PhoneHub(cfg.data_dir, token=getattr(cfg, "phone_token", ""), host=args.host, port=args.port, lan_port=lan_port)
    action = getattr(args, "phone_cmd", None) or "pair"
    if action == "rotate":
        hub.rotate_token()
        if args.json:
            print(json.dumps({"ok": True, "rotated": True}, indent=1))
        else:
            print("paired phone forgotten: the next pairing shows a new token")
        return 0
    payload = hub.pair_payload()
    if args.json:
        print(json.dumps({"ok": True, **payload}, indent=1))
        return 0
    print("Open the VoxClick Android app, choose Pair, and scan this URL (or type it):")
    print(f"  {payload['url']}")
    if not payload.get("reachable"):
        print("  Wi-Fi is off: start the brain with --phone-port 8766 (or set phone_port) so the phone can reach it")
    if payload.get("qr") is None:
        print("  (install the optional qrcode package to print a QR in the terminal)")
    else:
        print("  QR data is in --json; the Windows app draws the code in Settings > Phone")
    return 0


def cmd_meeting(args) -> int:
    from .meetings import MeetingError, MeetingStore

    cfg = _config_from_args(args)
    store = MeetingStore(Path(cfg.data_dir) / "meetings.json")
    action = getattr(args, "meeting_cmd", None) or "list"
    as_json = bool(getattr(args, "json", False))
    try:
        if action == "new":
            meeting = store.create(args.title)
            if as_json:
                print(json.dumps(meeting))
            else:
                print(f"{meeting['id']}  {meeting['title']}")
            return 0
        if action == "note":
            note = store.add_note(args.id, args.text)
            if as_json:
                print(json.dumps(note))
            else:
                print(f"added note {note['id']} to {args.id}")
            return 0
        if action == "rename":
            if getattr(args, "speaker", None):
                meeting = store.rename_speaker(args.id, args.speaker, args.value)
            else:
                meeting = store.rename(args.id, args.value)
            if as_json:
                print(json.dumps(meeting))
            else:
                print(f"{meeting['id']}  {meeting['title']}")
            return 0
        if action == "end":
            meeting = store.end(args.id)
            if as_json:
                print(json.dumps(meeting))
            else:
                print(f"ended {meeting['id']}")
            return 0
        if action == "delete":
            if not store.delete(args.id):
                print(f"error: no meeting {args.id}", file=sys.stderr)
                return 1
            if as_json:
                print(json.dumps({"ok": True, "deleted": args.id}))
            else:
                print(f"deleted {args.id}")
            return 0
        if action == "export":
            text = store.export_markdown(args.id)
            if args.out:
                Path(args.out).write_text(text, encoding="utf-8")
                if as_json:
                    print(json.dumps({"ok": True, "out": str(args.out)}))
                return 0
            sys.stdout.write(text)
            return 0
        if action == "search":
            hits = store.search(args.query)
            if as_json:
                print(json.dumps({"hits": hits}))
            elif not hits:
                print("no matching meetings")
            else:
                for hit in hits:
                    print(f"{hit['meeting']}  {hit['title']}  ({len(hit['matches'])} matches)")
                    for match in hit["matches"]:
                        where = match.get("speaker") or match.get("kind", "")
                        print(f"  [{match.get('kind', '')}] {where}: {match.get('text', '')}")
            return 0
        if action == "show":
            meeting = store.get(args.id)
            if meeting is None:
                print(f"error: no meeting {args.id}", file=sys.stderr)
                return 1
            if as_json:
                print(json.dumps(meeting))
            else:
                sys.stdout.write(store.export_markdown(args.id))
            return 0
        items = store.list(query=getattr(args, "query", "") or "")
        if as_json:
            print(json.dumps({"meetings": items}))
        elif not items:
            print("no meetings yet: voxclick meeting new \"Weekly sync\"")
        else:
            for meeting in items:
                segments = len(meeting.get("segments") or [])
                notes = len(meeting.get("notes") or [])
                print(f"{meeting['id']}  {meeting['title']}  ({segments} segments, {notes} notes)")
        return 0
    except MeetingError as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2


def cmd_today(args) -> int:
    """Today, read-only: due items, open commitments, unfinished runs, recent turns."""
    from . import today as today_view

    view = today_view.snapshot(_config_from_args(args))
    if args.json:
        print(json.dumps(view, indent=1, default=str))
        return 0
    print("\n".join(today_view.format_lines(view)))
    return 0


def cmd_quality(args) -> int:
    """Quality, read-only: the same evals CI gates on, one line per suite."""
    from . import quality as quality_view

    view = quality_view.quality()
    if args.json:
        print(json.dumps(view, indent=1))
    else:
        print("\n".join(quality_view.format_lines(view)))
    return 0 if view["ok"] else 1


def cmd_perf(args) -> int:
    """Performance budget dashboard, read-only from local logs."""
    from . import perf as perf_view

    cfg = _config_from_args(args)
    view = perf_view.performance(cfg)
    if args.json:
        print(json.dumps(view, indent=1))
    else:
        print("\n".join(perf_view.format_lines(view)))
    return 0 if view["ok"] else 1


def cmd_dashboard(args) -> int:
    """The read-only web page: serve GET over the same stores `today`,
    `turns` and `quality` read. Nothing on it acts or writes."""
    from . import dashboard as dashboard_page

    cfg = _config_from_args(args)
    server = dashboard_page.make_server(cfg, args.host, args.port)
    url = f"http://{args.host}:{server.server_address[1]}/"
    print(f"dashboard (read-only): {url}", flush=True)
    print(f"note: address written to {dashboard_page.publish(server, cfg)}", flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()
    return 0


def cmd_evals(args) -> int:
    """Fixed-corpus evals: pass rate per suite (S4-4)."""
    from . import evals

    names = list(args.names or [])
    unknown = [n for n in names if n not in evals.EVALS]
    if unknown:
        print(f"error: unknown eval {unknown[0]!r} (choose from {', '.join(evals.EVALS)})", file=sys.stderr)
        return 2
    results = evals.run(names or None)
    if args.json:
        print(
            json.dumps(
                {
                    "results": [
                        {
                            "name": r.name,
                            "passed": r.passed,
                            "total": r.total,
                            "rate": round(r.rate, 4),
                            "floor": evals.FLOORS.get(r.name, 0.0),
                            "failures": r.failures,
                        }
                        for r in results
                    ],
                    "ok": evals.passes(results),
                },
                indent=1,
            )
        )
    else:
        print(evals.format_report(results))
    if args.floor and not evals.passes(results):
        return 1
    return 0


def cmd_turns(args) -> int:
    """The per-turn log: the fastest answer to "why didn't that work?"."""
    from .turns import TurnLog

    cfg = _config_from_args(args)
    log = TurnLog(cfg.data_dir)
    turns = log.recent(max(1, args.limit * 4))
    # A start and an end record share a task, so a turn ends when the file
    # says so: drop start records whose end is present, and keep a start
    # without an end (the task died or the brain restarted).
    ends = {row.get("task_id") for row in turns if row.get("phase") == "end"}
    shown = []
    for row in turns:
        if row.get("phase") == "start":
            ended = row.get("task_id") in ends
            if ended:
                continue
        if args.failed and row.get("status") not in (None, "error", "timeout"):
            continue
        shown.append(row)
    shown = shown[-max(1, args.limit) :]
    if args.json:
        print(json.dumps({"turns": shown}, indent=1))
        return 0
    if not shown:
        print("no turns recorded yet")
        return 0
    for row in shown:
        heard = (row.get("heard") or "")[:90]
        route = row.get("route") or "?"
        status = row.get("status") or ("started" if row.get("phase") == "start" else "")
        tools = ",".join(row.get("tools") or [])
        ms = row.get("ms")
        head = f"#{row.get('task_id')} [{status or '?'}] {heard}"
        print(head)
        bits = [f"route={route}"]
        if tools:
            bits.append(f"tools={tools}")
        if ms:
            bits.append(f"{ms / 1000.0:.2f}s")
        if row.get("error"):
            bits.append(f"error={row['error']}")
        print("   " + "  ".join(bits))
        if row.get("reply"):
            print(f"   reply: {row['reply'][:120]}")
    return 0


def cmd_shortcuts(args) -> int:
    """Learned whole-sentence shortcuts in the brain's data dir."""
    from .shortcuts import ShortcutStore

    cfg = _config_from_args(args)
    store = ShortcutStore(cfg.data_dir)
    if args.action == "list":
        items = store.list()
        if args.json:
            print(json.dumps({"shortcuts": items}, indent=1))
        elif not items:
            print("no shortcuts learned yet")
        else:
            for item in items:
                print(f"{item['template']}  ({item['uses']} use{'s' if item['uses'] != 1 else ''})")
                for line in item["lines"]:
                    print(f"  {line}")
        return 0
    if not store.delete(args.template):
        print(f'error: no shortcut matching "{args.template}"', file=sys.stderr)
        return 1
    print(f'shortcut "{args.template}" deleted')
    return 0


def cmd_dictate(args) -> int:
    """Dictation mode: transcribe audio (or text), apply vocabulary, store
    history, optionally clean up and paste at the cursor. No agent loop."""
    from .dictation import Dictation, DictationError, DictationHistory, paste_text, TargetWindowLock

    cfg = _config_from_args(args)
    # Capture the target window before any transcription/recording: typing into
    # whatever window happens to be foreground seconds later is unsafe.
    expected_lock = TargetWindowLock.capture_foreground() if args.paste else None
    history = DictationHistory(cfg.data_dir)
    if args.clear_history:
        history.clear()
        if args.json:
            print(json.dumps({"cleared": True}))
        else:
            print("dictation history cleared")
        return 0
    if args.history is not None:
        items = history.entries(query=args.history or "")
        if args.json:
            print(json.dumps(items, indent=1))
        else:
            for item in items:
                print(f"{item.get('t', '')}  {item['text']}")
            if not items:
                print("no dictation history")
        return 0
    if args.last:
        text = history.last()
        if not text:
            print("error: no dictation history yet", file=sys.stderr)
            return 1
    else:

        async def run() -> str:
            dictation = Dictation(cfg)
            if args.voice_file:
                from .audio.sources import read_wav

                pcm, rate = read_wav(args.voice_file)
                return await dictation.transcribe(pcm, rate, app=args.app, cleanup=args.cleanup)
            if args.record is not None:
                from .audio.sources import mic_chunks

                if args.record <= 0:
                    raise DictationError("--record needs seconds greater than 0")
                buf = bytearray()
                rate = 16000
                async for chunk, r in mic_chunks():
                    rate = r
                    buf.extend(chunk)
                    if len(buf) >= int(rate * 2 * args.record):
                        break
                return await dictation.transcribe(bytes(buf), rate, app=args.app, cleanup=args.cleanup)
            if args.text is not None:
                return await dictation.accept(args.text, app=args.app, cleanup=args.cleanup)
            raise DictationError("nothing to dictate: pass TEXT, --voice-file, --record, --last or --history")

        try:
            text = asyncio.run(run())
        except Exception as exc:
            print(f"error: {exc}", file=sys.stderr)
            return 2
    pasted = False
    if args.paste:
        try:
            asyncio.run(paste_text(cfg, text, live=True, expected_lock=expected_lock))
            pasted = True
        except Exception as exc:
            print(f"error: {exc}", file=sys.stderr)
            return 1
    if args.json:
        print(json.dumps({"text": text, "pasted": pasted}, indent=1))
    else:
        print(text)
    return 0


def cmd_vocabulary(args) -> int:
    from .dictation import Vocabulary

    cfg = _config_from_args(args)
    vocab = Vocabulary(cfg.data_dir)
    if args.vaction == "list":
        terms = vocab.list()
        if args.json:
            print(json.dumps(terms, indent=1))
        else:
            for term in terms:
                print(term)
            if not terms:
                print("vocabulary is empty")
        return 0
    if args.vaction == "add":
        try:
            vocab.add(*args.terms)
        except ValueError as exc:
            print(f"error: {exc}", file=sys.stderr)
            return 2
        print(f"vocabulary: {len(vocab.list())} term(s)")
        return 0
    if args.vaction == "remove":
        if not vocab.remove(args.term):
            print(f'error: no vocabulary term "{args.term}"', file=sys.stderr)
            return 1
        print(f'vocabulary term "{args.term}" removed')
        return 0
    vocab.clear()
    print("vocabulary cleared")
    return 0


def mcp_config(client: str | None = None, http: str | None = None) -> dict:
    """Ready-to-merge MCP client config for VoxClick's stdio server."""
    import shutil

    exe = shutil.which("voxclick") or shutil.which("VoxClick") or "voxclick"
    args = ["mcp"] + (["--http", http] if http else [])
    server = {"command": exe, "args": args}
    snippets = {
        "claude-code": {"mcpServers": {"voxclick": dict(server)}},
        "cursor": {"mcpServers": {"voxclick": dict(server)}},
        "codex": {"mcp_servers": {"voxclick": dict(server)}},
    }
    if client:
        if client not in snippets:
            raise ValueError(f"unknown client {client!r}: use one of {', '.join(snippets)}")
        return snippets[client]
    return {
        "server": "voxclick",
        "command": exe,
        "args": args,
        "clients": snippets,
    }


def cmd_mcp(args):
    if getattr(args, "print_config", False):
        try:
            print(json.dumps(mcp_config(getattr(args, "client", None), args.http), indent=2))
        except ValueError as exc:
            print(f"error: {exc}", file=sys.stderr)
            return 2
        return 0
    from .mcp import run

    run(args.http)


def cmd_plugins(args):
    """Manage user-authored plugins: voxclick plugins list|add|enable|disable|remove."""
    from .tools.user_plugins import UserPluginManager

    cmd = getattr(args, "plugins_cmd", None) or "list"
    approved = bool(getattr(args, "yes", False))
    mgr = UserPluginManager(approve=lambda _p: approved)
    try:
        if cmd == "list":
            rows = mgr.status()
            if not rows:
                print("No user plugins. Copy src/voxclick/tools/plugin_example.py and run: voxclick plugins add <file> --yes")
                return 0
            for r in rows:
                print(f"{r['name']:24s} {r['status']:14s} enabled={r['enabled']}  {r['summary']}")
                if r["reason"]:
                    print(f"    reason: {r['reason']}")
            return 0
        if cmd == "add":
            rec = mgr.add(args.path)
            if getattr(args, "enable", False):
                mgr.set_enabled(rec.name, True)
            print(f"Added '{rec.name}' (off by default). Status: {rec.status}")
            if getattr(args, "enable", False):
                print(f"Enabled '{rec.name}'.")
            return 0
        if cmd in ("enable", "disable"):
            rec = mgr.set_enabled(args.name, cmd == "enable")
            print(f"{args.name}: enabled={rec.enabled} status={rec.status}")
            return 0
        if cmd == "remove":
            ok = mgr.remove(args.name)
            print(f"{args.name}: {'removed' if ok else 'not found'}")
            return 0
        if cmd == "draft":
            from .tools.user_plugins import create_plugin_draft

            draft_path = create_plugin_draft(mgr.directory, args.name, args.description)
            print(f"Draft written to {draft_path}. Review it before running: voxclick plugins add {draft_path} --yes")
            return 0
            return 0 if ok else 1
    except (ValueError, PermissionError) as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


def cmd_explain3d(args) -> int:
    from . import explain3d
    from .explain_lesson import LessonParser, lesson_book

    if getattr(args, "lesson", False):
        book = lesson_book()
        worked = book.lesson_for(args.text) if args.text else None
        if worked is None and book.lessons:
            worked = book.lessons[0]
        if worked is None:
            print("no worked lessons installed")
            return 1
        token = explain3d.new_lesson(worked.question)
        for i, beat in enumerate(LessonParser.beats(worked.script)):
            explain3d.append_beat(beat.lines, beat.say, token)
            explain3d.show_beat(i, token)
        url = explain3d.lesson_url(token)
        if not getattr(args, "url_only", False):
            import webbrowser
            webbrowser.open(url)
        if getattr(args, "json", False):
            print(json.dumps({"mode": "lesson", "title": worked.question, "url": url, "token": token}, indent=2))
        else:
            print(url)
        return 0

    hit = explain3d.resolve(args.text) if args.text else None
    model = args.model or (hit["model"] if hit else "cube")
    title = args.title or (hit["title"] if hit else "")
    url = explain3d.serve_url(model, title=title)
    if not getattr(args, "url_only", False):
        import webbrowser

        webbrowser.open(url)
    if getattr(args, "json", False):
        print(json.dumps({"model": model, "title": title, "url": url, "models": explain3d.names()}, indent=2))
    else:
        print(url)
    return 0


def cmd_webcam(args) -> int:
    from . import webcam

    as_json = bool(getattr(args, "json", False))
    if not args.ask:
        result = webcam.health(int(args.index))
    else:
        try:
            result = asyncio.run(webcam.ask(args.ws, args.ask, index=int(args.index)))
        except webcam.WebcamError as exc:
            result = {"ok": False, "error": str(exc)}
    if as_json:
        print(json.dumps(result, indent=2))
    else:
        if result.get("ok") is False or result.get("error"):
            print(f"webcam: {result.get('error', 'unavailable')}", file=sys.stderr)
            return 1
        if "frame" in result:
            print(f"webcam frame {result['frame'][0]}x{result['frame'][1]} sent; events: {len(result['events'])}")
        else:
            print(f"webcam ready: {result['width']}x{result['height']} ({result['bytes']} bytes, in memory only)")
    return 0 if result.get("ok") is not False and not result.get("error") else 1


def _wav_to_pcm(path: str, sr: int = 16000) -> bytes:
    import wave

    with wave.open(path, "rb") as w:
        pcm = w.readframes(w.getnframes())
        if w.getframerate() != sr or w.getnchannels() != 1 or w.getsampwidth() != 2:
            import numpy as np

            x = np.frombuffer(pcm, dtype="<i2").astype(np.float32)
            if w.getnchannels() > 1:
                x = x.reshape(-1, w.getnchannels()).mean(axis=1)
            if w.getframerate() != sr:
                n = max(1, round(x.size * sr / w.getframerate()))
                x = np.interp(np.linspace(0, x.size - 1, n), np.arange(x.size), x)
            pcm = np.clip(x, -32768, 32767).astype("<i2").tobytes()
        return pcm


def cmd_voice_id(args) -> int:
    from .audio.voice_id import VoiceId, VoiceIdError

    cmd = getattr(args, "voice_id_cmd", None) or "status"
    as_json = bool(getattr(args, "json", False))
    mgr = VoiceId()
    try:
        if cmd == "status":
            out = mgr.status()
        elif cmd == "reset":
            mgr.reset()
            out = {"enrolled": False, "reset": True}
        elif cmd == "enroll":
            if len(args.file) < 3:
                print("voice-id enroll needs at least three --file WAV samples", file=sys.stderr)
                return 2
            out = mgr.enroll([_wav_to_pcm(f) for f in args.file])
        elif cmd == "verify":
            if len(args.file) < 1:
                print("voice-id verify needs one --file WAV sample", file=sys.stderr)
                return 2
            out = mgr.verify(_wav_to_pcm(args.file[0]))
        else:
            return 2
    except (VoiceIdError, OSError, ValueError) as exc:
        print(f"voice-id: {exc}", file=sys.stderr)
        return 2
    if as_json:
        print(json.dumps(out, indent=2))
    else:
        print(json.dumps(out))
    return 0


def cmd_route(args) -> int:
    """Classify a prompt into chat/desktop/job/schedule with the model router."""
    from .agent.router import route_request_sync

    cfg = _config_from_args(args)
    provider = None
    spec = getattr(args, "provider", None)
    if spec:
        from .providers import get_provider

        provider = get_provider(spec, cfg)
    decision = route_request_sync(args.text, cfg=cfg, provider=provider)
    print(json.dumps(decision.to_dict(), ensure_ascii=False))
    return 0


def cmd_job(args) -> int:
    """Job workspaces: list, show, record structured agent output, resume waits."""
    from .job_workspace import JobWorkspace
    from .result_protocol import record_output, resume_check, waiting

    cfg = _config_from_args(args)
    action = getattr(args, "job_action", None) or "list"
    if action == "run":
        from .agent.events import EventEmitter, JsonlEventSink
        from .autonomous_job import run_autonomous_job_sync

        emitter = EventEmitter(JsonlEventSink(sys.stdout)) if getattr(args, "events", False) else None
        res = run_autonomous_job_sync(
            args.goal,
            cfg=cfg,
            attachments=list(getattr(args, "attach", []) or []),
            emitter=emitter,
            resume_job_id=(getattr(args, "resume", "") or None),
        )
        if getattr(args, "events", False):
            return 0
        if getattr(args, "json", False):
            print(json.dumps(res, ensure_ascii=False, indent=2))
        else:
            print(res["answer"])
            for art in res.get("artifacts") or []:
                print(f"artifact: {art}")
        return 0
    jobs_dir = Path(cfg.data_dir) / "jobs"

    def _list() -> list[dict]:
        if not jobs_dir.is_dir():
            return []
        rows = []
        for entry in jobs_dir.iterdir():
            if not entry.is_dir():
                continue
            jid = entry.name.rsplit("-", 1)[-1]
            ws = JobWorkspace.open(cfg.data_dir, jid)
            if ws is None:
                continue
            title = ws.objective or entry.name
            try:
                first = ws.report_path.read_text(encoding="utf-8").splitlines()[0].lstrip("# ").strip()
                if first:
                    title = first
            except (OSError, IndexError):
                pass
            wait = waiting(ws)
            rows.append({
                "id": ws.job_id,
                "title": title,
                "status": "waiting" if wait else ws.status,
                "path": str(ws.root),
                "waiting": wait,
                "mtime": entry.stat().st_mtime,
            })
        rows.sort(key=lambda r: r["mtime"], reverse=True)
        for row in rows:
            row.pop("mtime", None)
        return rows

    if action == "list":
        rows = _list()
        if args.json:
            print(json.dumps({"jobs": rows}, indent=2))
        elif not rows:
            print("no job workspaces")
        else:
            for row in rows:
                flag = " [waiting]" if row["waiting"] else ""
                print(f"{row['id']}  {row['title']}  ({row['status']}){flag}")
        return 0

    ws = JobWorkspace.open(cfg.data_dir, args.job_id)
    if ws is None:
        print(f"job: no workspace for {args.job_id}", file=sys.stderr)
        return 2

    if action == "show":
        wait = waiting(ws)
        payload = {
            "id": ws.job_id,
            "path": str(ws.root),
            "status": "waiting" if wait else ws.status,
            "objective": ws.objective,
            "events": ws.read_events(),
            "steps": ws.read_steps(),
            "waiting": wait,
            "report": ws.report_path.read_text(encoding="utf-8") if ws.report_path.is_file() else "",
        }
        if args.json:
            print(json.dumps(payload, indent=2))
        else:
            print(f"{payload['id']}  {payload['objective']}  ({payload['status']})")
            print(payload["path"])
            if wait:
                print(f"waiting: {wait.get('step', '')}")
        return 0

    if action == "record":
        if args.file:
            text = Path(args.file).expanduser().read_text(encoding="utf-8")
        else:
            text = args.text or ""
        if not text.strip():
            print("job record: empty text (use --text or --file)", file=sys.stderr)
            return 2
        parsed = record_output(ws, text, finalize=not bool(args.no_finalize))
        if args.json:
            print(json.dumps(parsed.to_dict(), indent=2))
        else:
            card = parsed.result_card(title=ws.objective)
            print(card.get("outcome", ""))
            for row in card.get("list", []):
                print(f"  - {row.get('text', '')} {row.get('detail', '')}".rstrip())
            for item in card.get("next_actions", []):
                print(f"  next: {item}")
            print(f"workspace: {ws.root}")
        return 0

    if action == "resume":
        ok = resume_check(ws, args.url)
        if args.json:
            print(json.dumps({"resumed": ok, "id": ws.job_id}, indent=2))
        else:
            print("resumed" if ok else "no matching WAIT_FOR")
        return 0 if ok else 1

    print(f"job: unknown action {action}", file=sys.stderr)
    return 2


def cmd_document(args) -> int:
    from .documents import DocumentError, read, read_document_structured

    try:
        data = read_document_structured(args.path) if getattr(args, "structured", False) else read(args.path)
    except DocumentError as exc:
        print(f"document: {exc}", file=sys.stderr)
        return 2
    if getattr(args, "json", False) or getattr(args, "structured", False):
        print(json.dumps(data, ensure_ascii=False, indent=2))
    else:
        print(f"{data['title']} ({data['type']}, {data['items']} items, {data['chars']} chars"
              + (", truncated" if data["truncated"] else "") + "):")
        print(data["text"])
    return 0


def cmd_pc_care(args) -> int:
    from .pc_care import diagnose

    result = diagnose(args.question)
    if getattr(args, "json", False):
        print(json.dumps(result, indent=2))
    else:
        snap = result["health"]
        print(f"OS: {snap['os']}")
        for drive, info in snap["disks"].items():
            print(f"Disk {drive}: {info['free_gb']} GB free of {info['total_gb']} GB ({info['used_pct']}% used)")
        if snap["memory"]:
            m = snap["memory"]
            print(f"Memory: {m['free_gb']} GB free of {m['total_gb']} GB ({m['used_pct']}% used)")
        for proc in snap["top_processes"]:
            print(f"  {proc['name']}: {proc['mem_mb']} MB")
        for link in result["links"]:
            print(f"Setting: {link['title']} -> {link['uri']}")
    return 0


def cmd_whats_new(args) -> int:
    from . import whats_new

    if getattr(args, "html", False):
        print(whats_new.render_html())
    elif getattr(args, "json", False):
        print(whats_new.notes(json_ready=True))
    else:
        print(whats_new.render_text())
    return 0


def cmd_blackout(args) -> int:
    from .blackout import get_blackout_status, set_blackout

    cfg = _config_from_args(args)
    action = getattr(args, "action", "status")
    if action == "on":
        status = set_blackout(True, cfg=cfg)
    elif action == "off":
        status = set_blackout(False, cfg=cfg)
    else:
        status = get_blackout_status(cfg)
    if getattr(args, "json", False):
        print(json.dumps(status, indent=2))
    else:
        state = "ON" if status["enabled"] else "OFF"
        print(f"blackout: {state} (source: {status['source']})")
    return 0


def cmd_lessons(args) -> int:
    from .memory import MemoryStore
    from .reflection import clear_lessons, list_lessons

    cfg = _config_from_args(args)
    store = MemoryStore(Path(cfg.data_dir) / "memory.db")
    try:
        action = getattr(args, "action", "list")
        if action == "clear":
            count = clear_lessons(store)
            if getattr(args, "json", False):
                print(json.dumps({"cleared": count}))
            else:
                print(f"cleared {count} lesson(s)")
            return 0
        items = list_lessons(store, app=getattr(args, "app", "") or "")
        if getattr(args, "json", False):
            print(json.dumps({"lessons": items}, indent=2))
        else:
            if not items:
                print("no learned lessons yet")
            for item in items:
                print(f"- {item['content']} (conf={item['confidence']:.2f})")
        return 0
    finally:
        store.close()


def cmd_diary(args) -> int:
    from .diary import DiaryStore

    cfg = _config_from_args(args)
    store = DiaryStore(cfg.data_dir)
    day_str = str(getattr(args, "date", "") or "").strip()
    if day_str:
        text = store.read(day_str)
        if getattr(args, "json", False):
            print(json.dumps({"date": day_str, "text": text}, indent=2))
        else:
            print(text or f"no diary entry for {day_str}")
        return 0
    recent = store.recent(n=int(getattr(args, "recent", 7) or 7))
    if getattr(args, "json", False):
        print(json.dumps({"recent": recent}, indent=2))
    else:
        if not recent:
            print("no diary entries yet")
        for r in recent:
            print(f"{r['date']}: {r['excerpt']}")
    return 0


def cmd_briefing(args) -> int:
    from .briefing import generate_briefing
    from .tools import ToolBelt

    cfg = _config_from_args(args)
    belt = ToolBelt.from_env()
    res = generate_briefing(cfg, belt=belt)
    if getattr(args, "json", False):
        print(json.dumps(res, indent=2))
    else:
        print(res["text"])
    return 0


def cmd_docs(args) -> int:
    from .rag import LocalRAGStore

    cfg = _config_from_args(args)
    store = LocalRAGStore(Path(cfg.data_dir) / "rag.db")
    cmd = getattr(args, "docs_cmd", None)
    if cmd == "ingest":
        res = store.ingest_file(args.path)
        if getattr(args, "json", False):
            print(json.dumps(res, indent=2))
        else:
            print(f"ingested {res['title']}: {res['chunks']} chunk(s)")
        return 0
    if cmd == "ask":
        res = store.ask(args.question)
        if getattr(args, "json", False):
            print(json.dumps(res, indent=2))
        else:
            print(res["answer"])
        return 0
    print("usage: voxclick docs {ingest <path> | ask <question>}", file=sys.stderr)
    return 2


def cmd_browser_bridge(args) -> int:
    from .browser_bridge import (
        install_native_host_manifest,
        native_host_manifest,
        query_bridge_status,
        run_native_host,
    )

    cfg = _config_from_args(args)
    cmd = getattr(args, "browser_bridge_cmd", None)
    if cmd == "host":
        return run_native_host(
            host=args.host,
            port=args.port,
            token=args.token,
            data_dir=cfg.data_dir,
        )
    if cmd == "manifest":
        host_path = args.host_path or sys.executable
        manifest = native_host_manifest(args.extension_id, host_path)
        if args.install:
            installed = install_native_host_manifest(
                args.extension_id,
                host_path,
                manifest_path=args.output or None,
                data_dir=cfg.data_dir,
                register_windows_registry=not args.no_registry,
            )
            if getattr(args, "json", False):
                print(json.dumps({"installed": str(installed), "manifest": manifest}, indent=2))
            else:
                print(f"installed native host manifest: {installed}")
            return 0
        print(json.dumps(manifest, indent=2))
        return 0
    if cmd == "status":
        res = query_bridge_status(
            host=args.host,
            port=args.port,
            token=args.token,
            data_dir=cfg.data_dir,
        )
        if getattr(args, "json", False):
            print(json.dumps(res, indent=2))
        elif res.get("ok"):
            print(f"browser-bridge running on {res.get('host')}:{res.get('port')} (connected={res.get('connected')})")
        else:
            print(f"browser-bridge unavailable: {res.get('error', 'unknown error')}")
        return 0 if res.get("ok") else 1
    print("usage: voxclick browser-bridge {host | manifest | status}", file=sys.stderr)
    return 2


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        return int(args.func(args) or 0)
    except ConfigError as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
