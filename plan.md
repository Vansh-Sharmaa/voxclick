# VoxClick — High-Impact Plan & Engineering Roadmap
*(Ranked from highest impact at the top)*

## 🥇 P0 — Highest Impact (Instant Speed & Zero Misclicks)
1. **Single-Call Audio + 720p JPEG + UIA Grounding**
   - Combine voice transcription + 720p JPEG (~80 KB) + clickable Windows UIA elements into **one** pre-warmed `gemini-3.1-flash-lite` call (`responseMimeType: "application/json"`).
   - Cuts latency by **2x–3x** (~400–800ms total) and eliminates coordinate misclicks.
2. **Sub-15ms Native UIA Fast-Path + Cached App Index**
   - Cache Start Menu `.lnk` + `Get-StartApps` at startup and handle `open <app>`, `focus <window>`, `click <button>`, and `scroll` locally via Windows UI Automation with **0 API calls**.
3. **Instant Barge-In (`CancellationTokenSource`)**
   - Pressing `Ctrl+Space` mid-task immediately cancels the active loop and listens to your new command.

## 🥈 P1 — High Impact (Skydive Live Feel & Visual Trust)
4. **Gemini Live WebSocket Auto-Reconnect + Smart Frame Gating**
   - Auto-resume on `Invalid event or busy session` / 2-minute video cap; stream frames only while driving so free-tier sessions last up to 15 minutes.
5. **Animated Target / Drop Cursor Overlay**
   - Show a brief (~250ms) animated ring at `(x, y)` before clicking so users see where VoxClick is about to act.

## 🥉 P2 — Polish & Offline Power
6. **Local Offline Vision + STT (`Ollama qwen2.5-vl` + `whisper.cpp`)**
   - 100% offline, zero-API-key mode for privacy and unlimited usage.
7. **Safety Confirmation Pill + Auto-Updater**
   - 1-click Confirm/Cancel for destructive commands and GitHub Releases auto-update (`UpdateService.cs`).
