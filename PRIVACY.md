# Privacy Policy & Data Handling

VoxClick is a local-first desktop agent. It has **no analytics, no telemetry endpoints, and no crash-reporting servers**. Nothing is sent anywhere unless you configure a cloud provider or tool that talks to an external service.

## 1. What is sent to which provider

| Data | Destination | When |
| --- | --- | --- |
| **Screen frames & accessibility elements** | Your configured planner provider (`provider` — e.g. OpenRouter, OpenAI, Anthropic, Google Gemini, DeepSeek, Vercel, OpenCode, or local Ollama / LM Studio / vLLM) | Once per planning turn. **Not sent** in `Lite mode`, `local` mode, or `fake:demo`. In **Private mode** (`capture = "app"`), only the selected target app's windows are captured (everything else is masked black) and only that app's accessibility elements are read. Password/secure field values are never read or sent. |
| **Safety risk check** | Your configured decider (`decider`, default `openai:gpt-6-luna`, or `local` heuristic) | On mutating actions (`click`, `type`, `press`, `open`, etc.) that do not pass the local fast path or hard-deny/always-confirm rules. |
| **Push-to-talk audio** | Your configured STT provider (`stt` — OpenAI, DeepSeek, Gemini, Deepgram, or local `whisper-local` / `onnx-asr` on `127.0.0.1`) | While you hold the talk shortcut (`Ctrl+Space` on Windows, `Ctrl+Space` on macOS). With `Voice stays on this PC` (`whisper-local` or on-device `parakeet:v3` / `canary:180m-flash` / `whisper:small` / `whisper:turbo`), audio never leaves your machine. |
| **Live mode audio & frames** | Your configured `live_provider` (Google Gemini Live, OpenAI Realtime, or DashScope) | Only while Live mode is explicitly turned on. Live mode is refused when `Voice stays on this PC` or `Lite mode` is on. |
| **Per-app notes** | Your configured planner provider | Only when `app_notes = true` (default) and that specific app is the target or frontmost app. |
| **Optional assistant tools** | Tavily (web search), configured IMAP/SMTP mail server, configured `.ics` calendar URL, Open-Meteo (weather), YouTube RSS/page | Only when you invoke a tool or ask a matching question, and only if you configured the corresponding key/URL. |

## 2. What stays local

- **Configuration**: `~/.config/voxclick/config.toml` (or `./voxclick.toml` with untrusted keys/endpoints ignored).
- **Data directory (`~/.voxclick/` or `VOXCLICK_DATA_DIR`)**:
  - `memory.db` — remembered facts, proposals, and conversation notes.
  - `schedules.json` — reminders and scheduled routines.
  - `app-notes.json` — per-app preferences.
  - `workflows.json` & `shortcuts.json` — saved workflows and learned shortcuts.
  - `skills.json` — URL-installed skills.
  - `connections.json` — external MCP server configs (owner-only; env var references instead of plaintext tokens where configured).
  - `usage.jsonl` — local-only per-turn token usage and cost estimates.
  - `approvals.json` — explicit scoped tool allowances (`Always allow`).
  - `activity.jsonl` — redacted local summary of tasks, routines, approvals, MCP calls, and fallbacks.
  - `runs/` — local timing/turn logs (when session logging is enabled; private memory hints and API keys are never written to run logs).
- **Windows GUI settings & logs**:
  - Registry key `HKCU\Software\VoxClick` (or `%LOCALAPPDATA%\VoxClick\settings.json` fallback).
  - `%LOCALAPPDATA%\VoxClick\` (local state, logs, downloaded local speech models such as Kokoro TTS or on-device ASR).
- **No telemetry**: `src/voxclick/telemetry.py` writes only local JSONL timing/run events on disk if enabled; there is no remote telemetry.

## 3. Where API keys and credentials live

- **Windows app**: Stored in **Windows Credential Manager** under `VoxClick/<ACCOUNT_NAME>` (for example `VoxClick/OPENAI_API_KEY`). Passed to the brain process only as process environment variables (`VOXCLICK_APP_KEYS`).
- **macOS app**: Stored in the user's **login Keychain**.
- **CLI / standalone brain**: Read from process environment variables (e.g. `OPENAI_API_KEY`, `ANTHROPIC_API_KEY`, `GEMINI_API_KEY`, `OPENROUTER_API_KEY`, `DEEPSEEK_API_KEY`).
- API keys are never written to `config.toml`, `settings.json`, or run logs, and `redact.py` scrubs known key values from provider error messages.

## 4. How to inspect and clear stored data

- **Inspect**:
  - Open `~/.voxclick/` (or `%USERPROFILE%\.voxclick\`) and `%LOCALAPPDATA%\VoxClick\` to view stored memory, schedules, app notes, workflows, and logs.
  - On Windows, open **Credential Manager > Windows Credentials** and look for entries starting with `VoxClick/`.
- **Clear**:
  - Remove individual keys from **Settings > Models** or Windows Credential Manager (`VoxClick/*`).
  - Delete `~/.voxclick/` (and `~/.config/voxclick/`) and `%LOCALAPPDATA%\VoxClick\` (plus `%APPDATA%\VoxClick\` if present) to wipe all local memory, schedules, settings, and downloaded models.
  - In **Settings > Privacy**, switch to **Private mode** (single app) or enable **Lite mode** (no screen capture or app control).
