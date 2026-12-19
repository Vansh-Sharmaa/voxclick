# VoxClick — Android Companion Bridge Plan (P3)

## Goal
Allow voice commands spoken on your Windows PC (e.g., *"open Zomato on my phone"*, *"send a message on my phone"*) to route cleanly to an optional **VoxClick Android** companion app over your local Wi-Fi network.

---

## Minimal Architecture
1. **Windows Side (`VoxClick`):**
   - Detect phone-targeted intents (`"on my phone"`, `"on android"`) in `AppState.Ask` / `CommandRouter`.
   - POST a small JSON command (`{ "action": "open_app", "target": "zomato", "raw": "..." }`) over LAN HTTP/WebSocket to the paired phone endpoint configured in **Settings → Connection → Phone Bridge URL**.
   - Require a shared pairing token header (`X-VoxClick-Token`) so only your paired device can accept commands.

2. **Android Side (Companion App):**
   - Lightweight Kotlin foreground service / HTTP listener on LAN (`:8765`).
   - Resolves app names via `PackageManager` and launches them via `Intent`.
   - Uses Android AccessibilityService only when the user explicitly enables UI clicks/typing.
   - Prompts for confirmation before sending messages or performing sensitive actions.

3. **Security:**
   - Local-network only by default (no cloud relay required).
   - Pairing token stored locally on both devices; never committed to git.
