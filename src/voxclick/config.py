"""Typed configuration from TOML + environment + CLI overrides.

Lookup order (later wins): defaults, ~/.config/voxclick/config.toml,
./voxclick.toml, environment (VOXCLICK_*), CLI flags. The working-directory
file may not set keys, endpoints or safety settings (CWD_CONFIG_UNTRUSTED).

API keys are never stored in config. Config only names the environment
variable that holds each key, so `secret-run exec --use NAME` style injection
works without the key touching disk.
"""

from __future__ import annotations

import ipaddress
import json
import math
import os
import sys
import tomllib
from dataclasses import dataclass, field, fields
from pathlib import Path
from typing import Any
from urllib.parse import urlsplit

from . import identity, provider_catalog

# Audio (VAD + early-intent) defaults live in configs/audio.json at the repo
# root, so a threshold is a data change, not an edit in five modules. The
# values below are only the fallback for an installed wheel that ships without
# the repo checkout; tests/test_audio_config.py pins the two together.
AUDIO_CONFIG_FILE = Path(__file__).resolve().parents[2] / "configs" / "audio.json"

_AUDIO_FALLBACK: dict[str, Any] = {
    "voice_act_threshold": 0.7,
    "voice_min_words": 4,
    "vad_margin_db": 12.0,
    "vad_min_db": -45.0,
    "vad_start_ms": 90,
    "vad_hangover_ms": 500,
    "vad_noise_escape_ms": 750,
    "vad_noise_escape_db": 10.0,
    "vad_noise_steady_db": 6.0,
    "vad_max_utterance_s": 20.0,
    "stt_early": "auto",
}

_AUDIO_CONFIG: dict[str, Any] | None = None


def _load_audio_config() -> dict[str, Any]:
    """configs/audio.json merged over the fallback (file wins, key by key)."""
    global _AUDIO_CONFIG
    if _AUDIO_CONFIG is not None:
        return _AUDIO_CONFIG
    merged = dict(_AUDIO_FALLBACK)
    try:
        data = json.loads(AUDIO_CONFIG_FILE.read_text(encoding="utf-8-sig"))
    except (OSError, ValueError):
        data = {}
    if isinstance(data, dict):
        merged.update({k: v for k, v in data.items() if v is not None})
    _AUDIO_CONFIG = merged
    return _AUDIO_CONFIG


def _audio(name: str) -> Any:
    """One audio default, read once at import time for the Config fields."""
    return _load_audio_config()[name]


def audio_defaults() -> dict[str, Any]:
    """The audio table (configs/audio.json over the fallback), for modules
    that need a dataclass default without a Config instance (audio/vad.py,
    audio/voice.py). One table, read in one place."""
    return dict(_load_audio_config())

# vendor -> env var names tried in order. From providers.json: the same file
# the Windows client links in, so the two never disagree about a table again.
DEFAULT_KEY_ENVS: dict[str, list[str]] = provider_catalog.key_envs()

DEFAULT_BASE_URLS: dict[str, str] = provider_catalog.base_urls()

# Model defaults (provider, decider, stt, live_provider, grounder) also come
# from providers.json; this module no longer carries its own copies.
_CATALOG_DEFAULTS = provider_catalog.defaults()

ENV_FIELDS = {
    "POINTER": "pointer",
    "DEXTER_URL": "dexter_url",
    "POINTER_GUARD_BOX": "pointer_guard_box",
    "DEXTER_ALLOW_CLEARTEXT": "dexter_allow_cleartext",
}
CWD_CONFIG = Path("voxclick.toml")
_DEFAULT_CONFIG_PATHS = [
    Path.home() / ".config" / "voxclick" / "config.toml",
    CWD_CONFIG,
]
CONFIG_PATHS = list(_DEFAULT_CONFIG_PATHS)


def _field_env(name: str) -> tuple[str | None, str | None]:
    env = f"{identity.ENV_PREFIX}{name.upper()}"
    if env in os.environ:
        return env, os.environ[env]
    return None, None


def _default_data_dir() -> str:
    try:
        return str(identity.data_dir())
    except OSError:
        return str(Path.home() / ".voxclick")
# A config file in the working directory can ride along with a cloned repo.
# It may not reroute API traffic, screen frames or voice (provider, stt,
# live_provider, grounder, decider), pick which env vars are
# read as keys, weaken the safety check, or choose a program to run (codex_bin).
# The user config and an explicit --config path keep full trust; environment
# variables still apply.
CWD_CONFIG_UNTRUSTED = frozenset(
    {
        "base_urls",
        "keys",
        "key_envs",
        "decider",
        "risk_check",
        "risk_threshold",
        "risk_timeout_s",
        "risk_fast_path",
        "action_timeout_s",
        "action_max_attempts",
        "risk_batch",
        "observation_max_age_s",
        "observation_wait_s",
        "loop_trace",
        "confirmations",
        "approval_mode",
        # Typed plans change what the planner is asked to emit; a cloned
        # repo may not flip this setting either way.
        "plans",
        # Named tools add shell and file tools and change the planner prompt;
        # a cloned repo may not switch them on either.
        "named_tools",
        "pointer",
        "dexter_url",
        "dexter_allow_cleartext",
        "codex_bin",
        "claude_bin",
        "lite_mode",
        "learn_skills_auto",
        "fallback_providers",
        "offline_provider",
        # Where the screen and the voice go: a cloned repo must not pick
        # another company than the one the user chose.
        "provider",
        "stt",
        "stt_early",
        # A cloned repo must not silently add or remove a wake phrase: that
        # decides when the agent listens at all.
        "wake_word",
        # Live mode streams screen frames and the microphone to live_provider,
        # and sends screen crops to the grounder.
        "live_provider",
        "grounder",
        # Session logs and run records: a cloned repo must not turn logging on
        # or point it into a folder it controls, where it could be committed.
        "data_dir",
        "runs_dir",
        "log_sessions",
        # Which display is captured, and the frame guard's allowed box.
        "display",
        "pointer_guard_box",
        # Per-app notes go into the planner prompt: a user who turned them off
        # keeps them off whatever a cloned repo says.
        "app_notes",
        # Sent as-is to OpenAI-compatible servers: on a paid endpoint a higher
        # effort bills more reasoning tokens, so a cloned repo may not raise it.
        "reasoning_effort",
        # The browser worker drives a real browser; a cloned repo may not
        # switch that on (or point it at a browser it controls).
        "browser",
        "browser_cdp_url",
        "browser_profile_dir",
        # The phone pairing token is the only thing that lets a device on the
        # LAN control this brain; a cloned repo may not replace it, and may
        # not open a LAN listener of its own.
        "phone_token",
        "phone_port",
    }
)


def _is_loopback(host: str | None) -> bool:
    if not host:
        return False
    # "[::1]" as written in a URL, "localhost." as a fully qualified name.
    name = host.strip("[]").lower().rstrip(".")
    if name == "localhost":
        return True
    try:
        ip = ipaddress.ip_address(name)
    except ValueError:
        return False  # any other name may resolve off this Mac
    # ::ffff:127.0.0.1 is 127.0.0.1 (Python 3.11's is_loopback says no).
    if isinstance(ip, ipaddress.IPv6Address) and ip.ipv4_mapped is not None:
        ip = ip.ipv4_mapped
    return ip.is_loopback


def ws_proxy(url: str) -> bool | None:
    """`proxy=` for websockets' connect: None (direct) for a loopback host, so
    a local server never sends its key and frames through a proxy (as the
    httpx clients and dexter do); True (the system proxy) otherwise."""
    return None if _is_loopback(urlsplit(url).hostname) else True


def check_base_url(vendor: str, url: str) -> None:
    """Raise ValueError for a provider URL that would leak keys or screenshots.

    Keys and frames go to this URL. Credentials in the URL end up in logs, and
    cleartext http to another host sends both over the network unencrypted.
    The error never echoes the URL, which may hold a credential.
    """
    try:
        parts = urlsplit(url)
        host = parts.hostname
        _ = parts.port  # raises on a malformed port
    except ValueError:
        raise ValueError(f"base URL for {vendor!r} is not a valid URL") from None
    if parts.username is not None or parts.password is not None or "@" in parts.netloc:
        raise ValueError(f"base URL for {vendor!r} must not contain credentials")
    if parts.scheme not in ("http", "https") or not host:
        raise ValueError(f"base URL for {vendor!r} must be an http:// or https:// URL")
    cleartext_ok = (os.environ.get("VOXCLICK_ALLOW_CLEARTEXT_BASE_URL") or os.environ.get("VOXCLICK_ALLOW_CLEARTEXT_BASE_URL")) == "1"
    if parts.scheme == "http" and not _is_loopback(host) and not cleartext_ok:
        raise ValueError(
            f"base URL for {vendor!r} uses cleartext http:// to {host!r}, which would send keys and screenshots "
            "unencrypted; use https://, an SSH tunnel to a local port, or set VOXCLICK_ALLOW_CLEARTEXT_BASE_URL=1"
        )


# Turn limits when the user has not set max_turns. Drive tasks often need
# more than six turns: 4 of 14 real Drive runs stopped at 6 before finishing.
# The repeat detector and Esc twice still stop a run that goes nowhere.
DEFAULT_MAX_TURNS = 6
DRIVE_MAX_TURNS = 10


@dataclass
class Config:
    provider: str = _CATALOG_DEFAULTS["provider"]
    decider: str = _CATALOG_DEFAULTS["decider"]
    dry_run: bool = True

    # capture
    max_edge: int = 1280
    fps: float = 4.0
    jpeg_quality: int = 70
    change_threshold: float = 1.5  # mean abs diff (0..255) on a small gray thumbnail
    heartbeat_s: float = 2.0  # keep a frame at least this often even if unchanged
    ring_size: int = 8
    display: int = 0  # 0 = display under the cursor, else CGDirectDisplayID index (1-based)
    exclude_bundle_ids: list[str] = field(default_factory=list)

    # brain
    # 0: the mode's default, DRIVE_MAX_TURNS in Drive (and a live terminal
    # run), DEFAULT_MAX_TURNS otherwise. Any other value, from the config
    # file, VOXCLICK_MAX_TURNS or --max-turns, is used in every mode.
    max_turns: int = 0
    max_seconds: float = 120.0
    max_tokens: int = 600
    frames_per_turn: int = 1
    app_response_timeout_s: float = 1.5
    # Bounded per-action timeout and retries (idempotent verbs only, see
    # brain/realtime.py). A lost ack on `scroll` or `move` can be retried; a
    # click, type, press or open is always attempted exactly once.
    action_timeout_s: float = 8.0
    action_max_attempts: int = 2
    # How old a frame can be before the loop waits for a new capture, and how
    # long it waits at most. Reusing a recent frame overlaps capture with
    # model inference instead of idling behind a 5 s wait.
    observation_max_age_s: float = 1.5
    observation_wait_s: float = 0.6
    # Emit structured agent_loop telemetry stages (observe/gate/act/retry/done).
    loop_trace: bool = False
    coordinate_space: str = "auto"  # how the planner writes X Y: auto (per provider) | pixels | norm1000

    # safety
    risk_threshold: float = 0.6  # normalized 0..1; at or above needs confirmation
    risk_timeout_s: float = 2.5
    risk_check: str = "mutating"  # "mutating" | "off"
    # First tier of the risk check: `press #N` on, or `type #N` of one plain
    # line into, an ordinary named text field of the accessibility table
    # skips the decider call; pixel lines never do (docs/safety.md layer 4).
    # False: every mutating command waits for the decider.
    risk_fast_path: bool = True
    # Opt-in: batch the risk questions for all lines streamed in one turn into
    # a single decider request (one screenshot upload instead of N). OFF by
    # default because a decider that reads only `text` (or a custom rule keyed
    # on "Proposed action:" in text) cannot separate the actions; with a
    # multi-question backend each question carries its own action in
    # `instructions`, so enable only after verifying your decider's scores.
    risk_batch: bool = False
    # Ask before irreversible, high-risk actions (send, delete, pay,
    # credentials). False: never ask; deny rules still apply. A client can
    # turn it off per session (session.create `confirmations: false`).
    confirmations: bool = True
    # Approval preset: "smart" (default: ask only before risky actions),
    # "every" (ask before every action that changes anything: click, type,
    # press, drag, open, hold/release mouse), "never" (like confirmations
    # off: deny rules and quit/close shortcuts still ask).
    approval_mode: str = "smart"

    # pointer lane: the planner writes `point "Click the Apply button"` and a
    # pointer model does the mouse work. Off unless set. VOXCLICK_POINTER and
    # VOXCLICK_DEXTER_URL set these from the environment.
    pointer: str = ""  # "" | "dexter" | "dexter:ws://host:port/ws"
    dexter_url: str = ""
    pointer_max_seconds: float = 20.0
    # When the screen does not show the effect, Dexter presses again. Cap it.
    pointer_max_presses: int = 2
    # "x0,y0,x1,y1" in frame pixels (with a target app the frame is the app
    # crop, so these are crop-relative): refuse any frame lit outside this box
    # (privacy.check). For benches and tests against one fixture app.
    pointer_guard_box: str = ""
    # ws:// to a host that is not this Mac is refused unless this is set.
    dexter_allow_cleartext: bool = False

    # voice
    stt: str = _CATALOG_DEFAULTS["stt"]  # "whisper-local" keeps the audio on this Mac
    # Spoken language as an ISO 639-1 code ("es", "fr", "pt-BR" -> "pt"); ""
    # = detect. Sent to the transcription call and named in the planner prompt.
    stt_language: str = ""
    # Optional wake phrase (comma-separated aliases), e.g. "hey voxclick, hey vox".
    # Empty: no gate — the client's own hands-free listener may handle it. When
    # set, a transcript that does not begin with the phrase never starts a task.
    wake_word: str = ""
    # Reply and command language (ISO 639-1, "" = same as stt_language, else
    # the task's own language). Replies and instant commands follow it while
    # command lines stay English.
    language: str = ""
    # Spoken-reply style. "" = the planner's own terse say lines.
    # Allowed: "", "conversation", "operator", "calm", "witty", "nixi".
    voice_profile: str = ""
    # Blackout / offline privacy mode (blocks network tools, forces local LLM/STT/decider).
    blackout: bool = False
    # 3D / Animation engine: "auto" (hybrid fast + Three.js), "fast", "threejs", or "manim".
    animation_mode: str = "auto"
    # Regex-first smart router with 3-strike clarify cap.
    smart_router: bool = True
    # Optional workspace confinement root for file write/delete/move tools ("" = disabled).
    workspace_root: str = ""
    # Typed dependency graphs from the planner (Phase B). Off by default;
    # a working-directory config may not switch it on.
    plans: bool = True
    # Opt-in named tools: the "tool" plan worker (shell, files, MCP tools as
    # model tools) and its prompt hints. Off by default so existing prompts
    # stay the same. A working-directory config may not switch it on.
    named_tools: bool = False
    # Lite mode for small local models: chat, reminders/schedules, memory, web
    # search/tools and dictation keep working; screen capture, OCR, overlays,
    # app control (click/type/press) and file/shell actions are disabled.
    lite_mode: bool = False
    # Automatic skill learning from successful non-sensitive runs (default OFF).
    learn_skills_auto: bool = False
    # Ordered fallback provider specs tried after the primary on transient errors.
    fallback_providers: list[str] = field(default_factory=list)
    # Local/offline provider spec used with Lite-mode semantics when all others fail.
    offline_provider: str = ""
    # Planner loop tuning (brain/loop.py). verify_done: ask the decision model
    # whether a step finished. done_threshold: a step score below this keeps the
    # task going or reports it unverified. early_done_threshold: after an acting
    # turn, end the task verified once the whole task scores this high (0 = off).
    # replan_check: "auto" (live mode only), "on" or "off". replan_min_area: the
    # smallest screen change, as a share of the frame, that triggers a re-plan.
    verify_done: bool = True
    verify_done_async: bool = False
    # Skip sending screenshots on turn 2+ when the accessibility table
    # already has elements and no zoom/error feedback is pending.
    a11y_first: bool = True
    # Optional faster/cheaper model tier for short single-action requests:
    # "" (off, the default), "vendor:model", or a bare model name inheriting
    # the primary provider's vendor. Risky verbs and multi-step requests
    # always stay on the primary model (server/session.py).
    fast_model: str = ""
    # Optional per-job USD cost ceiling (0 = unlimited). When pricing is known
    # for the active model, the agent loop stops once estimated cost exceeds it.
    cost_budget_usd: float = 0.0
    done_threshold: float = 0.5
    early_done_threshold: float = 0.8
    replan_check: str = "auto"
    replan_min_area: float = 0.02
    partial_every_s: float = 1.0
    # Early intent: how sure the decision model must be that a partial
    # transcript is addressed to us before acting, and how many words a
    # partial needs before it is even judged (audio/voice.py).
    # Defaults come from configs/audio.json (see _load_audio_config); a TOML
    # file, VOXCLICK_* env var or override still wins over the file.
    voice_act_threshold: float = field(default_factory=lambda: float(_audio("voice_act_threshold")))
    voice_min_words: int = field(default_factory=lambda: int(_audio("voice_min_words")))
    # Energy VAD (audio/vad.py): speech opens at max(vad_min_db,
    # noise + vad_margin_db); it closes after vad_hangover_ms of silence, or
    # when steady noise below speech is detected, or at vad_max_utterance_s.
    # The 500 ms hangover is measured: shorter cut off words after a pause.
    vad_margin_db: float = field(default_factory=lambda: float(_audio("vad_margin_db")))
    vad_min_db: float = field(default_factory=lambda: float(_audio("vad_min_db")))
    vad_start_ms: int = field(default_factory=lambda: int(_audio("vad_start_ms")))
    vad_hangover_ms: int = field(default_factory=lambda: int(_audio("vad_hangover_ms")))
    vad_noise_escape_ms: int = field(default_factory=lambda: int(_audio("vad_noise_escape_ms")))
    vad_noise_escape_db: float = field(default_factory=lambda: float(_audio("vad_noise_escape_db")))
    vad_noise_steady_db: float = field(default_factory=lambda: float(_audio("vad_noise_steady_db")))
    vad_max_utterance_s: float = field(default_factory=lambda: float(_audio("vad_max_utterance_s")))
    # Start transcribing in the pause before push to talk is released (or the
    # VAD closes an utterance), so the transcript is ready sooner
    # (audio/early.py). "auto": only when speech-to-text stays on this
    # computer; "on": any vendor (a cloud service may be called twice); "off".
    stt_early: str = field(default_factory=lambda: str(_audio("stt_early")))

    # live mode (README: Live mode)
    live_provider: str = _CATALOG_DEFAULTS["live_provider"]
    grounder: str = _CATALOG_DEFAULTS["grounder"]  # "" = AX only
    live_silence_ms: int = 300  # end-of-speech silence before the live model answers

    # ChatGPT plan (provider "chatgpt:"): runs the user's own Codex CLI. Off
    # unless that provider is picked. "" = find a trusted `codex` in the usual
    # install folders, then absolute PATH folders; else an absolute path. Never
    # installed or downloaded by VoxClick, and never set by ./voxclick.toml.
    codex_bin: str = ""
    codex_effort: str = "low"  # reasoning effort per planner turn; "" = the model's default
    claude_bin: str = ""  # optional path to Claude Code CLI for provider "claude-plan:"

    # Ollama: thinking is off by default so thinking models
    # answer with command lines fast. [ollama] think = true keeps it on for
    # every model; think = ["qwen3-vl:8b"] keeps it on for those models only.
    ollama: dict[str, Any] = field(default_factory=dict)
    # OpenAI-compatible servers (openai-compatible, lmstudio, vllm, and
    # ollama with thinking kept on): sent as `reasoning_effort` when set, e.g.
    # "none" to turn thinking off on a server that thinks by default. "" =
    # not sent. OpenRouter, DeepSeek and Vercel never send it.
    reasoning_effort: str = ""

    # Browser worker (plan worker `browser` for open-ended web tasks).
    # "off" (default) | "launch" (a visible Chromium that Playwright starts)
    # | "cdp" (attach to the user's own browser on its debug port, keeping
    # their profile, cookies and sign-ins). Clicks that buy, send or delete
    # always ask the user first.
    browser: str = "off"
    browser_cdp_url: str = "http://127.0.0.1:9222"
    browser_headless: bool = False
    browser_max_steps: int = 12
    browser_start_url: str = ""
    browser_profile_dir: str = ""

    # Phone companion (S4-1): the token the paired Android app presents on the
    # brain's LAN endpoint (server/phone.py). "" = read from
    # <data_dir>/phone.json or generate one on first use.
    phone_token: str = ""
    # The LAN port the phone hub listens on (0 = Wi-Fi off: the phone hub is
    # only reachable on this machine's loopback listener). The app protocol
    # (/v1/session) stays loopback-only whatever this is.
    phone_port: int = 0

    # storage
    runs_dir: str = "runs"
    log_sessions: bool = False  # serve: write one JSONL timing log per app session to runs_dir
    data_dir: str = field(default_factory=_default_data_dir)
    # Per-app notes (data_dir/app-notes.json, `voxclick notes`): sent to the
    # model only for the app they are written for. False: never sent. A
    # client can turn them off per session (session.create `app_notes: false`).
    app_notes: bool = True

    key_envs: dict[str, list[str]] = field(default_factory=lambda: {k: list(v) for k, v in DEFAULT_KEY_ENVS.items()})
    base_urls: dict[str, str] = field(default_factory=lambda: dict(DEFAULT_BASE_URLS))

    # ---- secrets (never stored, read from env at call time) ----
    def _key_env_names(self, vendor: str) -> list[str]:
        names = list(self.key_envs.get(vendor, []))
        entry = provider_catalog.provider(vendor)
        if entry:
            for name in entry.get("key_envs") or []:
                text = str(name)
                if text not in names:
                    names.append(text)
        return names

    def api_key(self, vendor: str) -> str | None:
        for name in self._key_env_names(vendor):
            value = os.environ.get(name)
            if value:
                return value
        return None

    def api_key_source(self, vendor: str) -> str | None:
        """Name of the env var that supplies the key (never the value)."""
        for name in self._key_env_names(vendor):
            if os.environ.get(name):
                return name
        return None

    def base_url(self, vendor: str) -> str:
        url = self.base_url_unchecked(vendor)
        if url:
            check_base_url(vendor, url)
        return url

    def base_url_unchecked(self, vendor: str) -> str:
        """The configured URL before check_base_url. Only for callers with a
        stricter check of their own (whisper-local: loopback only, in
        audio/stt.loopback_url)."""
        entry = provider_catalog.provider(vendor)
        canonical = str((entry or {}).get("vendor") or vendor)
        env = ""
        for name in dict.fromkeys((vendor, canonical)):
            env = os.environ.get("VOXCLICK_" + name.upper().replace("-", "_") + "_BASE_URL") or ""
            if env:
                break
        entry_url = str((entry or {}).get("base_url") or "")
        return (env or self.base_urls.get(vendor) or entry_url or self.base_urls.get(canonical) or "").rstrip("/")

    def ollama_think(self, model: str) -> bool:
        """True when config keeps Ollama thinking on for `model`."""
        think = self.ollama.get("think", False)
        if isinstance(think, list):
            return model in think
        return think is True

    def set_key_env(self, vendor: str, env_name: str) -> None:
        from .redact import remember_env

        remember_env(env_name)  # its value is scrubbed from provider errors
        envs = self.key_envs.setdefault(vendor, [])
        if env_name in envs:
            envs.remove(env_name)
        envs.insert(0, env_name)

    def turns_for(self, mode: str) -> int:
        """The turn limit for a run in `mode` (dry-run, background, drive,
        guide). The user's own max_turns wins; otherwise Drive gets more
        turns than the other modes."""
        if self.max_turns > 0:
            return self.max_turns
        return DRIVE_MAX_TURNS if mode == "drive" else DEFAULT_MAX_TURNS

    def public_dict(self) -> dict[str, Any]:
        """Config for logs. Contains env var names only, never values."""
        return {f.name: getattr(self, f.name) for f in fields(self)}


def _checked(key: str, current: Any, value: Any) -> Any:
    """Validate one TOML value against the field it sets.

    tomllib keeps strings, numbers and booleans apart, so without this a
    quoted number is stored as a str and only crashes where it is used
    (range(max_turns + 1), deque(maxlen=...), asyncio.timeout(...),
    risk >= threshold). Ints are allowed for float fields: TOML users write
    fps = 4, not 4.0.
    """
    if isinstance(current, bool):
        expected, ok = "a boolean", isinstance(value, bool)
    elif isinstance(current, int):
        expected, ok = "an integer", isinstance(value, int) and not isinstance(value, bool)
    elif isinstance(current, float):
        expected, ok = "a number", isinstance(value, (int, float)) and not isinstance(value, bool)
        if ok:
            value = float(value)
    elif isinstance(current, str):
        expected, ok = "a string", isinstance(value, str)
    elif isinstance(current, list):
        expected, ok = (
            "a list of strings",
            isinstance(value, list) and all(isinstance(item, str) for item in value),
        )
    elif isinstance(current, dict):
        expected, ok = "a table", isinstance(value, dict)
    else:
        return value
    if not ok:
        raise ValueError(f"config {key!r} must be {expected}, got {value!r}")
    return value


def _checked_ollama(value: Any) -> dict[str, Any]:
    """[ollama] table: think = true | false | ["model", ...]."""
    if not isinstance(value, dict):
        raise ValueError(f"config 'ollama' must be a table, got {value!r}")
    think = value.get("think", False)
    if not (isinstance(think, bool) or (isinstance(think, list) and all(isinstance(m, str) for m in think))):
        raise ValueError(f"config 'ollama.think' must be true, false or a list of model names, got {think!r}")
    unknown = sorted(set(value) - {"think"})
    if unknown:
        raise ValueError(f"config 'ollama' has unknown keys: {', '.join(unknown)}")
    return dict(value)


def _apply(cfg: Config, data: dict[str, Any]) -> None:
    names = {f.name for f in fields(cfg)}
    for key, value in data.items():
        key = key.replace("-", "_")
        if key in ("keys", "base_urls"):
            if not isinstance(value, dict) or not all(isinstance(item, str) for item in value.values()):
                raise ValueError(f"config {key!r} must be a table of strings")
            if key == "keys":
                for vendor, env_name in value.items():
                    cfg.set_key_env(vendor, env_name)
            else:
                cfg.base_urls.update(value)
        elif key == "ollama":
            cfg.ollama.update(_checked_ollama(value))
        elif key in names:
            setattr(cfg, key, _checked(key, getattr(cfg, key), value))


def _coerce(current: Any, raw: str, env: str = "") -> Any:
    if isinstance(current, bool):
        return raw.lower() in {"1", "true", "yes", "on"}
    if isinstance(current, int):
        try:
            return int(raw)
        except ValueError:
            name = env or "value"
            raise ConfigError(f"{name} must be an integer, got {raw!r}") from None
    if isinstance(current, float):
        try:
            value = float(raw)
        except ValueError:
            name = env or "value"
            raise ConfigError(f"{name} must be a number, got {raw!r}") from None
        if not math.isfinite(value):
            name = env or "value"
            raise ConfigError(f"{name} must be a finite number, got {raw!r}")
        return value
    if isinstance(current, list):
        return [p for p in raw.split(",") if p]
    return raw


class ConfigError(ValueError):
    """A config file could not be opened or parsed."""


def _untrusted(data: dict[str, Any]) -> dict[str, Any]:
    """Drop keys a working-directory config may not set, and say which."""
    dropped = [k for k in data if str(k).replace("-", "_") in CWD_CONFIG_UNTRUSTED]
    if dropped:
        print(
            f"warning: ignoring {', '.join(dropped)} from ./voxclick.toml (a working-directory "
            "config may not change keys, endpoints or safety checks; use the user config or --config)",
            file=sys.stderr,
            flush=True,
        )
    return {k: v for k, v in data.items() if k not in dropped}


def _only_adds_exclusions(cfg: Config, data: dict[str, Any]) -> dict[str, Any]:
    """A working-directory config may hide more apps from capture, never fewer:
    its exclude_bundle_ids joins the trusted list instead of replacing it (an
    empty list would otherwise show a password manager in frames again)."""
    out = {}
    for key, value in data.items():
        if str(key).replace("-", "_") == "exclude_bundle_ids":
            trusted = cfg.exclude_bundle_ids
            more = _checked("exclude_bundle_ids", trusted, value)
            value = trusted + [b for b in more if b not in trusted]
        out[key] = value
    return out


def load_config(path: str | Path | None = None, overrides: dict[str, Any] | None = None) -> Config:
    # Audio defaults (VAD thresholds, early intent, stt_early) are already on
    # Config() from configs/audio.json; TOML, env and overrides below still win.
    cfg = Config()
    if path is not None:
        paths = [Path(path).expanduser()]
    elif CONFIG_PATHS == _DEFAULT_CONFIG_PATHS:
        paths = [identity.config_dir() / "config.toml", CWD_CONFIG]
    else:
        paths = CONFIG_PATHS
    for p in paths:
        if path is None and not p.is_file():
            continue
        try:
            # Windows PowerShell 5.1 writes a leading BOM with -Encoding UTF8.
            data = tomllib.loads(p.read_bytes().decode("utf-8-sig"))
            if path is None and p == CWD_CONFIG:
                data = _only_adds_exclusions(cfg, _untrusted(data))
            _apply(cfg, data)
        except (OSError, ValueError) as exc:
            detail = exc.strerror if isinstance(exc, OSError) else str(exc)
            raise ConfigError(f"cannot read config {p}: {detail}") from exc
    for f in fields(cfg):
        if isinstance(getattr(cfg, f.name), dict):
            continue
        env, raw = _field_env(f.name)
        if raw is not None:
            setattr(cfg, f.name, _coerce(getattr(cfg, f.name), raw, env or ""))
    for suffix, name in ENV_FIELDS.items():
        env, raw = _field_env(suffix)
        if raw:
            setattr(cfg, name, _coerce(getattr(cfg, name), raw, env or ""))
    if overrides:
        _apply(cfg, {k: v for k, v in overrides.items() if v is not None})
    # Path("") is the current directory. Only store notes, tasks or logs
    # there if the user chose it explicitly (e.g. ".").
    if not cfg.data_dir.strip():
        raise ConfigError("data_dir cannot be blank (check VOXCLICK_DATA_DIR or the config file)")
    if not cfg.runs_dir.strip():
        raise ConfigError("runs_dir cannot be blank (check --runs-dir, VOXCLICK_RUNS_DIR or the config file)")
    # A zero-length deque silently drops every frame. A turn needs at least one.
    if not 1 <= cfg.ring_size <= sys.maxsize:
        raise ConfigError(
            f"ring_size must be between 1 and {sys.maxsize} (check VOXCLICK_RING_SIZE or the config file)"
        )
    if cfg.max_turns < 0:
        raise ConfigError(
            "max_turns must be 0 (the mode's default) or more "
            "(check --max-turns, VOXCLICK_MAX_TURNS or the config file)"
        )
    if cfg.frames_per_turn < 1:
        raise ConfigError("frames_per_turn must be at least 1 (check VOXCLICK_FRAMES_PER_TURN or the config file)")
    if not 0.5 <= cfg.action_timeout_s <= 120:
        raise ConfigError("action_timeout_s must be between 0.5 and 120")
    if not 1 <= cfg.action_max_attempts <= 3:
        raise ConfigError("action_max_attempts must be between 1 and 3")
    if not 0.1 <= cfg.observation_max_age_s <= 10:
        raise ConfigError("observation_max_age_s must be between 0.1 and 10")
    if not 0.0 <= cfg.observation_wait_s <= 10:
        raise ConfigError("observation_wait_s must be between 0 and 10")
    early = str(cfg.stt_early or "auto").strip().lower()
    if early not in ("auto", "on", "off"):
        raise ConfigError(
            f"stt_early must be auto, on or off, not {cfg.stt_early!r} (check VOXCLICK_STT_EARLY or the config file)"
        )
    cfg.stt_early = early
    from .audio.stt import normalize_language

    try:
        cfg.language = normalize_language(cfg.language)
    except ValueError as exc:
        raise ConfigError(f"{exc} (check VOXCLICK_LANGUAGE or the config file)") from exc
    approval = str(cfg.approval_mode or "smart").strip().lower()
    if approval not in ("smart", "every", "never"):
        raise ConfigError(
            f"approval_mode must be smart, every or never, not {cfg.approval_mode!r} "
            "(check VOXCLICK_APPROVAL_MODE or the config file)"
        )
    cfg.approval_mode = approval
    profile = str(cfg.voice_profile or "").strip().lower()
    if profile not in ("", "conversation", "operator", "calm", "witty", "nixi"):
        raise ConfigError(
            f"voice_profile must be empty or one of conversation/operator/calm/witty/nixi, not {cfg.voice_profile!r} "
            "(check VOXCLICK_VOICE_PROFILE or the config file)"
        )
    cfg.voice_profile = profile
    anim = str(cfg.animation_mode or "auto").strip().lower()
    if anim not in ("auto", "fast", "threejs", "manim"):
        raise ConfigError(
            f"animation_mode must be auto, fast, threejs or manim, not {cfg.animation_mode!r} "
            "(check VOXCLICK_ANIMATION_MODE or the config file)"
        )
    cfg.animation_mode = anim
    browser_mode = str(cfg.browser or "off").strip().lower()
    if browser_mode not in ("off", "launch", "cdp"):
        raise ConfigError(
            f"browser must be off, launch or cdp, not {cfg.browser!r} "
            "(check VOXCLICK_BROWSER or the config file)"
        )
    cfg.browser = browser_mode
    if cfg.cost_budget_usd < 0:
        raise ConfigError(
            "cost_budget_usd must be 0 (unlimited) or a positive number "
            "(check VOXCLICK_COST_BUDGET_USD or the config file)"
        )
    if not 0 <= cfg.phone_port <= 65535:
        raise ConfigError(
            f"phone_port must be 0 (Wi-Fi off) or a port number, not {cfg.phone_port!r} "
            "(check VOXCLICK_PHONE_PORT or the config file)"
        )

    from .brain.fallback import OFFLINE_VENDORS
    from .providers import VENDORS

    cleaned_fallbacks: list[str] = []
    seen_fb = {cfg.provider.strip()}
    for raw_spec in cfg.fallback_providers:
        spec = str(raw_spec or "").strip()
        if not spec or spec in seen_fb:
            continue
        vendor, model = split_spec(spec)
        if vendor not in VENDORS:
            raise ConfigError(
                f"unknown fallback provider {spec!r} (check VOXCLICK_FALLBACK_PROVIDERS or the config file)"
            )
        if not model and vendor not in ("fake", "chatgpt", "codex", "claude-plan", "claude-code", "local", "local-only", "offline"):
            raise ConfigError(
                f"fallback provider {spec!r} needs a model (e.g. {vendor}:<model>)"
            )
        seen_fb.add(spec)
        cleaned_fallbacks.append(spec)
    cfg.fallback_providers = cleaned_fallbacks

    off_spec = str(cfg.offline_provider or "").strip()
    if off_spec:
        off_vendor, off_model = split_spec(off_spec)
        if off_vendor not in OFFLINE_VENDORS:
            raise ConfigError(
                f"offline_provider must be a local/offline vendor ({', '.join(sorted(OFFLINE_VENDORS))}), "
                f"not {off_spec!r} (check VOXCLICK_OFFLINE_PROVIDER or the config file)"
            )
        if not off_model and off_vendor not in ("local", "local-only", "offline"):
            raise ConfigError(f"offline_provider {off_spec!r} needs a model (e.g. {off_vendor}:<model>)")
    cfg.offline_provider = off_spec

    # fast_model: optional cheaper model tier for short, simple, single-action
    # requests. Either a full "vendor:model" spec or a bare model name that
    # inherits the primary provider's vendor. Empty = off (use the primary).
    fast_spec = str(getattr(cfg, "fast_model", "") or "").strip()
    if fast_spec:
        fv, fm = split_spec(fast_spec)
        if ":" in fast_spec and fv not in VENDORS:
            raise ConfigError(
                f"unknown fast_model {fast_spec!r} (check VOXCLICK_FAST_MODEL or the config file)"
            )
        if ":" in fast_spec and not fm and fv not in ("fake", "chatgpt", "codex", "claude-plan", "claude-code", "local", "local-only", "offline"):
            raise ConfigError(f"fast_model {fast_spec!r} needs a model (e.g. {fv}:<model>)")
    cfg.fast_model = fast_spec

    return cfg


def split_spec(spec: str) -> tuple[str, str]:
    """ "openrouter:google/gemini-2.5-flash" -> ("openrouter", "google/gemini-2.5-flash")."""
    vendor, sep, rest = spec.partition(":")
    if not sep:
        return vendor.strip().lower(), ""
    return vendor.strip().lower(), rest.strip()
