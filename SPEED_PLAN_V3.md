# VoxClick Speed Plan — V3 (Real-Time Voice + Action Latency)

Goal: make VoxClick feel as immediate as a live voice agent. The user should be
able to say "open notepad and type hello", watch the app open while they are
still talking, and see each action start within a few hundred milliseconds of
finishing the phrase.

## Where the time goes today (baseline)

Streaming voice already fires commands mid-sentence (`StreamingVoiceSession` →
`StreamingCommandExtractor`), but every turn still pays:

| Stage | Cost today | Why |
| --- | --- | --- |
| Key-down → mic open | ~80–250 ms | Fresh `AudioGraph` + device enumeration every turn |
| Mic → recognizer ready | ~300–1200 ms | New WebSocket + Gemini Live `setup` handshake every turn |
| Speech end → turn end | ~1200 ms + poll | Fixed `SilenceAutoStopMs` + 150 ms polling loop, transcript-only detection |
| Local action settle | 90–250 ms fixed | Click ring delay, open ready wait, scroll/press/type sleeps |
| Vision step | 0.8–2 s/step | Full-desktop capture, fresh UIA tree, one action per model round-trip, parse only after full SSE stream |
| Reply to user | after action | `say` waits, TTS queued behind action |

## Phase 0 — Measure first (done in this pass)
- `LatencyTrace` marks from key-down through `mic`, `audio`, `recog`, `hyp`, `fire`, `cmd`, `exec`, `stop` and logs one summary line (`voice-stream`).
- Opt-in disk logging via `VOXCLICK_LATENCY=1`; `LatencyTrace.LastSummary` for diagnostics.

## Phase 1 — Remove per-turn startup latency (done in this pass)
1. **Hot microphone** (`WarmMic`): one long-lived `StreamingMicCapture` kept open between turns, with a 4-chunk (~320 ms) pre-roll ring replayed to a new session so the first word is never clipped. Falls back to a private capture if the warm one is unavailable.
2. **Hot recognizer** (`WarmLiveRecognizer`): a pre-connected Gemini Live transcribe WebSocket (setup complete, idle) is handed to the next session instantly, and a replacement is pre-warmed in the background. Falls back to a fresh connection on failure.
3. **VAD endpointing**: `VoiceActivityDetector` runs on every 80 ms PCM chunk (confirmed speech after 120 ms, 450 ms trailing silence), the outer loop polls at 40 ms instead of 150 ms, and the turn ends right after the silence instead of a fixed 1200 ms wait. Final flush still runs so the last words act.
4. **Opt-in hands-free wake word**: "Hands-free wake word (\"hey Vox\")" in Preferences. When on, `WarmMic` is released and `WakeWordListener` (System.Speech, confidence 0.78) listens continuously; wake pauses the listener, runs the voice turn, then resumes it. When off (default), the wake listener is stopped and hot mic/recognizer stay warm.

## Phase 2 — Faster local actions (next)
- Replace fixed action sleeps in `AppState.RunLocalDecisionAsync` with event-driven waits: `WaitForAppReadyAsync` returns on main window + focus, scroll/press/type use UIA when available and tiny 25–40 ms settle only.
- Keep click ring visual-only (no 90 ms block before `NativeInput.Click`).
- Start TTS reply in parallel with the last action instead of after it.
- Batch multi-action local segments ("open notepad, type hello, press enter") into one plan without per-segment dispatch overhead.

## Phase 3 — Streaming vision actions (next)
- Parse partial JSON tool calls from the Gemini SSE stream and dispatch the first complete action before the stream finishes; start screen capture for the next step while the model is still talking.
- Dedupe captures by hashed downscaled frame; cache UIA trees for 400–600 ms; keep 1 fps live-view gating off the critical path.

## Phase 4 — Fast-path agent routing
- Pin the vision model to the lowest-latency flash-lite variant; keep a small local index of recently focused apps/windows so "focus chrome", "switch to slack" resolve without a model call.
- Expand `CommandRouter` local grammar (media keys, window controls, scroll amounts, common URL/search open) with unit tests.

## Phase 5 — Local/offline acceleration
- Optional pre-warmed local pointing/OCR model (UI element grounding) for clicks when the cloud is slow or offline; use confidence ≥ 0.78 shortcut to click without a model round-trip.
- Local Whisper sidecar for zero-network transcription fallback (already wired as batch fallback).

## Phase 6 — Polish and guardrails
- Latency regression test harness: scripted wave files through the router/extractor asserting end-to-end budgets.
- Keep mic permission indicator honest: hot mic stops in hands-free mode, on shutdown, and if the device disappears.
- Settings: expose hot mic toggle if any user reports device contention.

## Expected result after Phase 0–1
- Key-down → recognizer streaming: ~50–150 ms instead of ~0.5–1.5 s (hot path) or ~80–250 ms + ~0.5 s on fallback.
- Speech end → final command fired: ~0.45–0.6 s instead of ~1.2–1.5 s.
- First app open fires while the user is still talking.

---

## Addendum: techniques from reference repos in `D:/freefall`

Useful, verified ideas worth folding into Phases 2–5:

- **opensky**: early STT during silence pause; live frame gating at 1 fps with data-URL dedupe; streaming tool execution as args arrive; UIA `InvokePattern` clicks before coordinate clicks.
- **hex**: stable vs tentative streaming transcripts with adaptive release tail (confirms quickly when stable, waits slightly when changing).
- **OpenSkydive**: System.Speech `EndSilenceTimeout` 430/770 ms — matches the 450 ms VAD endpoint target.
- **DeskDive**: ROI hash verification of click target before clicking; local instant-command table; prewarmed caches.
- **Measured reference numbers**: 1080p capture 5.74 ms p50; 49 ms/step loop overhead; local Qwen3-VL 2B pointing ~1.14 s; cloud TTFT ~1.36 s; System.Speech end-of-speech → screen change 1.08–1.49 s (our streaming path targets well under that).
