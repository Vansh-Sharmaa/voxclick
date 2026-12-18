# VoxClick — Millisecond Real-Time Execution Plan
*(Dynamic, Zero-Hardcode Architecture — OpenAI Systems Engineering Perspective)*

## 1. Speed Comparison (Current vs. Target)

| Stage | Current VoxClick | OpenAI Skydive / Live Target |
| :--- | :--- | :--- |
| **Wake / Mic Ready** | ~50–150ms (`WarmMic` / `WakeWordListener`) | ~0ms (always-warm ring buffer) |
| **Speech-to-Action Start** | ~400–1,200ms (turn/clause end) | ~150–300ms (streaming delta) |
| **Local UI / App Action** | **<15ms** (`NativeInput` + `UiaLocator` + `AppIndex`) | <15ms |
| **Screen-Aware AI Step** | ~600–1,800ms (capture + vision call) | ~250–500ms (persistent duplex stream) |

---

## 2. How to Close the Gap (100% Dynamic, Zero Hardcoding)

### A. Continuous Duplex Audio + Delta Streaming
- Keep `WarmMic` + `GeminiLiveTranscriber` / `WarmLiveRecognizer` permanently open during an active conversation so there is **0ms connection or mic-open latency**.
- Process **partial transcript deltas** through `RealtimePlanner` + `SpeculativePlanner` while the user is still speaking:
  - Speculatively prepare the screenshot, UIA tree, and foreground window context *before* the user finishes the sentence.
  - Execute complete clauses immediately (`ActionScheduler`) without waiting for a full-sentence pause.

### B. Zero-Copy Screen & Hybrid Grounding Pipeline
- Capture only changed screen regions (or active window) at 720p JPEG (~60–80 KB) instead of full desktop PNGs.
- Always fuse **live UIA element bounds** (`Grounding.cs`) with the visual frame so the model returns exact element IDs/coordinates in a single **strict JSON schema** response (`responseMimeType: "application/json"`).
- **Dynamic, never hardcoded:** the model sees *any* app, *any* browser tab, and *any* user phrasing via `ConversationContext` + `Grounding`.

### C. Streaming Action Dispatch & 9Router Fallback
- Stream model output via **SSE / WebSocket** and dispatch the first valid action the instant its JSON field completes—don't wait for the full response or trailing explanation.
- Route through **9Router (`http://localhost:20128/v1`)** with multi-model fallback combos so rate limits never stall or break a live session.

### D. Measure Every Millisecond
- Use `LatencyTrace.cs` to record `t_mic`, `t_first_token`, `t_action_dispatch`, and `t_screen_changed` on every turn so every future optimization is driven by real numbers.
