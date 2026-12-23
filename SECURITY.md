# Security Policy

## Reporting a Vulnerability

If you discover a security vulnerability in VoxClick, please **do not open a public GitHub issue**. Instead, report it privately to the maintainers via GitHub Security Advisories on the repository (`Vansh-Sharmaa/voxclick`) or contact the repository owner directly.

Please include:
- A description of the issue and potential impact.
- Steps to reproduce or a minimal proof of concept.
- The affected component (`src/voxclick/`, `clients/windows/`, `clients/windows-gui/`, etc.) and platform.

## Trust Boundaries

1. **Untrusted content (`fence_untrusted`)**:
   - Text from web pages, search results, emails, calendars, accessibility labels, screen OCR, and MCP tool outputs is untrusted data.
   - `src/voxclick/tools/__init__.py` wraps external content in `<untrusted-data source="...">` tags and strips embedded tag spoofing.
   - External content can never grant permissions, bypass confirmations, or choose email/message recipients (`src/voxclick/safety/targets.py` requires recipients to be known contacts in memory or explicitly typed by the user).
2. **Working-directory config (`./voxclick.toml`)**:
   - Because a cloned repository may contain a `voxclick.toml`, `src/voxclick/config.py` (`CWD_CONFIG_UNTRUSTED`) blocks `./voxclick.toml` from changing `provider`, `decider`, `stt`, `live_provider`, `grounder`, `keys`, `base_urls`, `confirmations`, `approval_mode`, `risk_check`, `risk_threshold`, `codex_bin`, `claude_bin`, `lite_mode`, `learn_skills_auto`, `fallback_providers`, `offline_provider`, or `dexter_allow_cleartext`.
   - **Scoped approvals (`approvals.json`)**: exact scope keys only (e.g. `mcp_tool:<name>`); no wildcards. Never overrides SafetyGate hard-deny rules, Lite mode refusals, dry-run, or `approval_mode = "every"`.
   - **Activity log (`activity.jsonl`)**: local-only, owner-only, and scrubbed via `redact.py`; never stores raw arguments, prompts, or secrets.
   - **Provider fallback**: screen data may be sent to configured cloud `fallback_providers` on transient errors; `offline_provider` is restricted to local/offline vendors and runs with Lite-mode semantics (no screen frames or app control).
3. **Loopback-only local servers & endpoints**:
   - The Python brain HTTP/WebSocket server and MCP server bind to `127.0.0.1` and require a per-process bearer token.
   - Local speech-to-text (`whisper-local`) and non-TLS `dexter` endpoints are restricted to loopback addresses (`127.0.0.1` / `::1` / `localhost`).
   - `safe_url()` in `src/voxclick/tools/__init__.py` blocks private, loopback, link-local, reserved, and multicast IPs for web fetches (SSRF protection).
4. **Hard-deny & safety gate (`src/voxclick/safety/gate.py`)**:
   - Every mutating command (`click`, `double`, `drag`, `type`, `press`, `hold`, `scroll`, `open`, `copy`, element actions) passes through `SafetyGate` before reaching the OS executor.
   - Hard-deny rules block dangerous shell patterns (e.g. `curl ... | sh`, `rm -rf /`, destructive PowerShell/cmd commands, typing into elevated prompts like `sudo`).
   - Even if `confirmations = false` or `approval_mode = "never"`, hard-deny rules still block and quit/close shortcuts still confirm.
   - `Esc` twice within 1 second triggers the kill switch and releases all held keys/mouse buttons.

## Confirmation Defaults

- **Mode**: `dry-run` is the default on the CLI (`dry_run = True`); `Drive` mode (real mouse/keyboard control) requires explicit user opt-in (`drive_consent`).
- **Approval mode**: `smart` by default — asks confirmation before irreversible or high-risk actions (sending messages/emails, deleting files, purchases/payments, entering credentials, quit/close shortcuts, or multi-line typed text). Can be set to `every` (confirm every mutating action) or `never` (still enforces deny rules and quit/close confirmations).

## Secrets Handling

- API keys are stored in **Windows Credential Manager** (`VoxClick/<ACCOUNT>`) on Windows or **macOS Keychain** on macOS, or supplied via environment variables.
- Keys are never persisted in `config.toml`, `settings.json`, or run logs.
- `src/voxclick/redact.py` scrubs registered API key values from error strings before display or logging.
- Data directories and sensitive config files are created with owner-only permissions where supported by the OS.
