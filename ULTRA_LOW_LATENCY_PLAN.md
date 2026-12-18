# VoxClick — Ultra-Low-Latency Execution Plan

## Goal
Eliminate redundant screen capture, encoding, and settle overhead so **VoxClick** reacts in **~250–500 ms** on cloud turns and **<10 ms** locally—with zero hardcoding.

## Phases
1. **Frame Ring Buffer / Short-TTL Cache (`AppState.cs`) — Executing Now**
   - Cache the latest encoded `1280×720` JPEG (`bounds`, `base64`, `raw`, `tick`) for `400ms` so rapid consecutive checks and speculative prefetches reuse the in-RAM frame in **0ms**.
2. **Adaptive Screen-Change Wait (`WaitForScreenChangeAsync`) — Implemented**
   - 80ms pixel-hash polling capped at `1200ms` instead of fixed sleeps.
3. **Speculative Context Prep on Partial Speech (`WarmLiveRecognizer` + `UiaLocator`) — Next**
   - Pre-warm foreground window metadata and UIA bounds while the user is still speaking.
4. **Two-Tier Dynamic Model Routing (`9Router`) — Next**
   - Route routine steps to the fastest vision model; escalate only when a step leaves the screen unchanged.
5. **Duplex Audio-to-Action (Live WebSocket) — Next**
   - Bypass separate STT round-trips when streaming through a multimodal Live endpoint.
