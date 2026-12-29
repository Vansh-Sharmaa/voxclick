"""Model tier planning and provider fallback chains.

Centralises which provider spec serves which job tier:
- fast: routing / quick single-action helpers (``cfg.fast_model``).
- reasoning: multi-step autonomous jobs and tool loops (primary provider).
- local: offline-only provider (forced during Blackout).

Candidates are ordered primary -> fast (when relevant) -> configured fallback
providers -> offline provider, with Blackout filtering out every remote vendor.
"""

from __future__ import annotations

from typing import Any

from ..blackout import effective_provider, is_blackout
from ..brain.fallback import OFFLINE_VENDORS
from ..config import Config, split_spec
from ..providers import get_provider

PURPOSES = ("fast", "route", "reasoning", "job", "local")


def is_local_spec(spec: str) -> bool:
    vendor, _ = split_spec(str(spec or "").strip())
    return vendor in OFFLINE_VENDORS


def candidate_specs(cfg: Config, purpose: str = "reasoning") -> list[dict[str, str]]:
    """Return ordered ``{spec, tier}`` candidates for a purpose."""
    wanted = (purpose or "reasoning").strip().lower()
    primary = str(getattr(cfg, "provider", "") or "").strip()
    fast = str(getattr(cfg, "fast_model", "") or "").strip()
    fallbacks = [str(s or "").strip() for s in (getattr(cfg, "fallback_providers", []) or []) if str(s or "").strip()]
    offline = str(getattr(cfg, "offline_provider", "") or "").strip()

    ordered: list[tuple[str, str]] = []

    def add(spec: str, tier: str) -> None:
        clean = spec.strip()
        if not clean:
            return
        if any(existing == clean for existing, _ in ordered):
            return
        ordered.append((clean, tier))

    if wanted == "local":
        add(effective_provider(cfg) if is_blackout(cfg) else (offline or "local"), "local")
        add(offline, "local")
    elif is_blackout(cfg):
        # Blackout: never include any remote spec, even if configured.
        local_pref = fast if fast and is_local_spec(fast) else ""
        add(effective_provider(cfg), "local")
        add(local_pref, "fast")
        add(offline, "local")
        add(primary if is_local_spec(primary) else "", "local")
    elif wanted in ("fast", "route"):
        add(fast, "fast")
        add(primary, "reasoning")
        for item in fallbacks:
            add(item, "fallback" if not is_local_spec(item) else "local")
        add(offline, "local")
    else:
        add(primary, "reasoning")
        for item in fallbacks:
            add(item, "fallback" if not is_local_spec(item) else "local")
        add(offline, "local")

    if is_blackout(cfg):
        ordered = [(spec, tier) for spec, tier in ordered if is_local_spec(spec) or split_spec(spec)[0] in ("local", "local-only", "offline")]
    return [{"spec": spec, "tier": tier} for spec, tier in ordered]


def instantiate_candidates(cfg: Config, purpose: str = "reasoning") -> tuple[list[dict[str, Any]], str]:
    """Instantiate ordered candidates, skipping unavailable ones.

    Returns ``(candidates, error_text)`` where candidates are dicts with
    ``provider``, ``spec`` and ``tier``.
    """
    candidates: list[dict[str, Any]] = []
    errors: list[str] = []
    for entry in candidate_specs(cfg, purpose):
        spec = entry["spec"]
        try:
            provider = get_provider(spec, cfg)
        except Exception as exc:
            errors.append(f"{spec}: {exc}")
            continue
        candidates.append({"provider": provider, "spec": spec, "tier": entry["tier"]})
    if not candidates:
        detail = "; ".join(errors) if errors else "no provider configured"
        return [], f"provider unavailable: {detail}" if errors else detail
    return candidates, ""


def resolve_provider(
    cfg: Config,
    purpose: str = "reasoning",
    provider: Any = None,
) -> tuple[Any | None, str, str, str]:
    """Return ``(provider, spec, tier, error)`` for the first usable candidate."""
    if provider is not None:
        return provider, "", "explicit", ""
    candidates, error = instantiate_candidates(cfg, purpose)
    if not candidates:
        return None, "", "", error
    first = candidates[0]
    return first["provider"], first["spec"], first["tier"], ""
