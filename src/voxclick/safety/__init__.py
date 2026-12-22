"""Safety: allow/deny rules, decider risk scores, confirmations, kill switch."""

from .gate import SafetyGate, Verdict, terminal_confirm
from .killswitch import KillSwitch
from .targets import authorize_send, check_text, known_targets, user_typed_targets

__all__ = [
    "SafetyGate",
    "Verdict",
    "KillSwitch",
    "terminal_confirm",
    "authorize_send",
    "check_text",
    "known_targets",
    "user_typed_targets",
]
