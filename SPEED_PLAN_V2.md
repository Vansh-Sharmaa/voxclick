# VoxClick — Speed Plan V2 (Voice & Instant Action)

Goal: make VoxClick feel instant — press Ctrl+Space, speak ("open notepad", "open OpenCode", "focus Chrome", "click Send", "what's on my screen"), release, and the action happens with no perceptible wait. Same dynamic, non-hardcoded design as today.

---

## 1. Where the time actually goes today

### A. Voice command path (Ctrl+Space → action)

| Stage | Where | Est. cost | Notes |
|---|---|---|---|
| Stop key → WAV file | `CommandBoxWindow.StartLocalVoice` (MCI `open/record/stop/save/close`) | 80–250 ms | WinMM writes a WAV to `%TEMP%` on the UI-triggered background task |
| Park command box | `AppState.RunDynamicAiAction` (`ParkWindow` + `await Task.Delay(90)`) | 90–150 ms | Fixed blind wait |
| Capture screenshot | `AppState.CaptureJpeg` (GDI `CopyFromScreen` full screen + JPEG encode) | 40–150 ms | Full desktop, sync on task thread |
| SHA-256 hash | `RunDynamicAiAction` (`FromBase64String` then `HashData`) | 5–20 ms | Decodes the base64 it just encoded |
| UIA element dump | `UiaLocator.CollectClickable(80)` | **100–800 ms** | Fresh COM `IUIAutomation`, `FindAll(Descendants)` up to 1500 nodes, `GetCurrentPropertyValue` per node (slow cross-process COM). Chromium/Electron/Office are worst. |
| Payload build + upload | base64 image (~80–150 KB) + base64 WAV (48 KB/s → 5 s = 240 KB → 320 KB b64) | 80–400 ms | Audio dominates; 24 kHz PCM16 |
| Gemini round trip | `GeminiClient.CallJsonAsync` (`gemini-3.1-flash-lite`, SSE) | **500–1200 ms** | Audio + image + ~1.5–4k tokens of prompt/UIA in; JSON out |
| Route after transcript | `TryHandleVoiceLocalAsync` | 1–30 ms | Only *after* the model call — too late |
| Cosmetic waits | `Task.Delay(500)` before hide, 260 ms click ring, 900/1500 ms settle | 0.5–1.5 s | Fixed delays per step |

**Total for a spoken "open notepad": ~1.0–2.5 s**, sometimes more. The same command typed is ~20–50 ms because `CommandRouter.Route` sends it straight to `AppIndex.TryLaunch`.

### B. The core problem

Every voice command — even "open notepad" — pays for a full Gemini vision round trip because **transcription and action are fused in one call**. `CommandRouter` already routes simple text locally, but voice never reaches it until after the model has answered.

### C. Multi-step vision loop

Each step repeats: capture → UIA dump → model call → action → **fixed** `Task.Delay(900)` (or 1500 for `open`) → next capture. A 4-step task is 4 model round trips plus ~4 s of blind waits plus 4 × 260 ms click-ring delays.

### D. App launch

`AppIndex` is cached and prewarmed at startup (good), but:
- Launching a `.lnk` goes through the shell (`UseShellExecute`/explorer), which is slower than starting the resolved target directly.
- A newly installed app (e.g. OpenCode / OpenAI desktop installed after VoxClick started) isn't in the cached index until restart → local `open` misses → falls back to the slow vision call, or fails.

---

## 2. Target latency budgets

| Interaction | Today | Target |
|---|---|---|
| Ctrl+Space stop → local action starts (open app, focus, scroll, press, type, click label) | 1.0–2.5 s | **≤ 250 ms** |
| Ctrl+Space stop → first vision action (single step) | 1.2–3.0 s | **≤ 900 ms** |
| Each additional vision step (settle + model) | 1.5–3.0 s | **≤ 900 ms** |
| App launch process creation after decision | 100–800 ms | **≤ 50 ms** |
| Mic open → first captured frame | 50–150 ms | **≤ 20 ms** |

---

## 3. The plan (ranked by impact)

### P0 — 1. Measure before optimizing
Add a lightweight `LatencyTrace` (Stopwatch stages: `recordStop→pcm`, `stt`, `capture`, `uia`, `payload`, `ttfb`, `fullResponse`, `actionExec`, `settle`, `total`).
- Log one line per request; optional "latency" debug toggle in the pill.
- Never on by default beyond a ring buffer (zero allocations on hot path).
- This tells us which numbers above are real on the user's machine (e.g. how slow UIA actually is on their foreground apps).

### P0 — 2. Local-first voice pipeline (biggest single win: 1–2 s → ~150–300 ms for common commands)

Replace the fused "audio → Gemini" default with **transcribe locally → route locally → Gemini only if needed**:

1. **In-memory capture instead of MCI**
   - Use the existing AudioGraph capture path (`VoiceAudio.cs` / `HandsFreeVoiceRecorder` pattern) into a `MemoryStream` of PCM16; on stop, wrap with `VoiceWav.FromPcm16` in memory.
   - Removes MCI open/record/save/close and the temp file. Pre-open/warm the AudioGraph at startup so start is <20 ms.
   - Downsample to **16 kHz mono** (speech only) — halves the payload if it ever goes to Gemini, and local STT models expect 16 kHz.
   - Keep toggle semantics: press Ctrl+Space to start, press again to stop. No wake word, no auto-VAD (paused per user request).

2. **Local transcription (free, on-device)**
   - Primary: the brain already ships on-device ONNX STT — `src/freefall/audio/local_speech.py`: `parakeet:v3` (default, 25 languages), `canary:180m-flash`, `whisper:small`, `whisper:turbo`; plus `whisper-local` server support (`127.0.0.1:8178`). The engine (Rust) is already connected to the GUI; expose a local `stt.transcribe` request/response (PCM in → text out) over the existing IPC, or load the ONNX model in-process in the GUI if a managed runtime is preferred.
   - Keep the model warm in memory (first load once at startup, background) so per-utterance transcription is ~80–250 ms for 3–5 s of speech (Parakeet/Canary on CPU; faster with DirectML/GPU).
   - Zero-setup fallback when no on-device model is downloaded: in-process Windows `System.Speech` `SpeechRecognitionEngine` with a dynamic grammar built from the live app index + command verbs ("open …", "focus …", "click …") — no PowerShell spawn, no process, ~50–150 ms. Accuracy is lower for free-form dictation, so use it only for command-style phrases and fall back to Gemini audio when confidence is low.
   - Store the last transcript in the pill so the user sees what was heard.

3. **Route locally before any network call**
   - Feed the local transcript into the existing `CommandRouter.Route(...)`.
   - `Local` intents (`open`, `focus`, `click` via UIA, `scroll`, `press`, `type`, `personal`, `stop`, `read screen`) execute immediately — 0 API calls.
   - `Vision` intents (screen questions, compound/multi-step) go to `RunDynamicAiAction(text, audioWav: null)` — the model gets the **text** (not audio), so the payload is smaller and there is no audio prefill.
   - If local STT returns empty/low confidence and a Gemini key exists, fall back to today's single-call audio path.
   - Dynamic, not hardcoded: local routes are derived from `CommandRouter` patterns + `AppIndex` + personal commands, same as today.

4. **Overlap work while transcribing**
   - Start screen capture (and a *cached/bounded* UIA snapshot) **in parallel** with local STT, so if the route is `Vision` the screenshot is already ready when the transcript arrives. If the route turns out `Local`, discard it (capture is cheap).
   - Don't park the command box before knowing the route: parking is only needed for vision screenshots; the pill is already capture-excluded.

5. **Expand the local route set (dynamically, no hardcoded apps)**
   - Split simple compound local commands: `"open X and open Y"`, `"open X and focus Y"` → execute locally in sequence instead of one vision round trip. `CommandRouter.IsCompound` currently forces all of these to Vision; add a small local splitter that only accepts segments that each route `Local`; anything else still goes to Vision.
   - Common OS actions that need no model: media keys, volume up/down/mute, lock, minimize all, open Settings page, "open <website>" via default browser if it looks like a URL/domain (AppIndex already supports URL/domain shorthand).
   - "click <label>" already uses UIA → keep as local first, OCR/vision fallback.

### P0 — 3. Kill fixed waits and serialize less (every step, every command)

| Current | Change |
|---|---|
| `ParkWindow` + `Task.Delay(90)` | Wait for the actual "parked + one frame rendered" signal (or capture with the box excluded), typically 10–25 ms |
| Click ring `await Task.Delay(260)` before `NativeInput.Click` | Make the ring non-blocking: start ring animation, click at ~90–110 ms, or make it opt-in; total click latency ≤ 120 ms |
| Post-action `Task.Delay(900)` / `Task.Delay(1500)` | Adaptive settle: poll active-window title + screenshot hash every 40–60 ms and continue as soon as the screen changes (or timeout at 900/1500 ms). Typical settle 80–250 ms. |
| `Task.Delay(500)` before hiding pill after local voice command | Hide on a short 150–200 ms timer or when TTS starts; no need to block the next command |
| `CaptureJpeg` sync before UIA | Run capture and UIA collection concurrently (`Task.WhenAll`), each with its own timeout |
| SHA-256 of `Convert.FromBase64String(imgB64)` | Hash the raw JPEG bytes before base64; no decode/alloc |
| Fresh `IUIAutomation` + `FindAll(Descendants)` per step | Keep one UIA instance per thread; use `CacheRequest` (`FindAllBuildCache`) or the Control view walker; hard timeout ~80–120 ms with partial results; cache per `(hwnd, title)` for ~1 s across steps |
| Full-desktop screenshot | Capture the active window bounds (plus a little margin) for normal tasks; full desktop only for screen questions. 1280×720 is fine, JPEG quality 60–70. |

### P1 — 4. Trim the model payload (vision path)

- Move the long static instructions ("You are VoxClick… action.type is one of…") into Gemini's `systemInstruction` field instead of repeating in the user prompt; keep the user turn short (goal + active window + step + history).
- Send only the relevant slice of UIA elements: when the goal is known (text path or after local STT), rank elements by name similarity to the goal and send the top 15–25 instead of all 80; compact field names (`i,n,r,x,y,w,h`).
- Image size per step: 1024×576 or active-window crop for "do this" steps; keep 1280×720 for dense reading/screen questions.
- Cap output: `maxOutputTokens` ~150–200 (reply + action object), and disable/limit thinking if the chosen model supports `thinkingConfig`/`thinkingBudget: 0` — verify it doesn't hurt grounding accuracy.
- Benchmark `gemini-3.1-flash-lite` vs `gemini-2.5-flash-lite` (and any newer flash-lite) on real payloads for TTFT; let the model be selectable and auto-fallback if one is slow/rate-limited.

### P1 — 5. Instant app launch + new-software compatibility

The user's point: saying "open <any software>" — including newly installed ones like OpenCode / OpenAI desktop — must open instantly.

- **Live index freshness**
  - Watch `%APPDATA%\Microsoft\Windows\Start Menu\Programs` and `%ProgramData%\Microsoft\Windows\Start Menu\Programs` with `FileSystemWatcher`; debounce and update the in-memory `AppIndex` incrementally (no full rescan).
  - On a local `open` miss, do a **targeted refresh** (re-scan `.lnk` + `Get-StartApps`, ~50–150 ms, cached) before falling back to vision; also catch UWP apps installed while running.
  - Keep the index persisted to disk so startup prewarm is a fast load, not a full enumeration.
- **Faster launch**
  - At prewarm, resolve each `.lnk`'s target path + arguments once. Launch Win32 apps directly (`Process.Start` with `UseShellExecute=false` on the resolved exe, correct working directory), falling back to shell only for URLs/documents/shortcuts that need the shell.
  - For UWP/Store apps use `IApplicationActivationManager::ActivateApplication` directly instead of `explorer.exe shell:AppsFolder\…`.
  - Initialize the activation COM object once at startup.
- **Faster matching**
  - Precompute normalized names/aliases (already in `AppIndex.MatchScore`) into a dictionary + token index; keep MRU/frequency boost so repeated apps resolve on the first exact/prefix hit.
  - Never hardcode app names: everything comes from OS discovery, as today.

### P1 — 6. Multi-step vision loop speed

- Adaptive settle (above) removes most of the 900/1500 ms dead time.
- Cache the UIA snapshot for the current `(hwnd, title)` for ~1 s; invalidate on title change or after an action that changes UI.
- While an action executes, immediately begin the next screenshot capture after a short 100 ms delay; if the screen hasn't settled, keep polling instead of a fixed sleep.
- Only re-send full UIA when the foreground window changed; otherwise send a compact diff (new elements only) or none.
- Consider optional **Live streaming loop** later (existing `Live` / `gemini-live` support in the engine): one persistent WebSocket where frames + audio stream continuously and actions come back with no per-step HTTPS setup; keep turn-based flash-lite as the default because it is cheaper and more predictable.

### P2 — 7. Optional voice streaming (if the user wants "talking feels instant")

- Keep push-to-talk toggle as the default.
- Optional push-to-talk **release-to-send** (key-up ends recording immediately) — zero extra keypress.
- Optional local streaming STT (Parakeet/Whisper streaming or `whisper-local` server) that transcribes while the user speaks, so the transcript is ready the moment they stop.
- Do **not** re-enable wake-word/VAD hands-free until explicitly requested; it is paused.

---

## 4. Expected impact (cumulative)

| Change | Saves (voice local command) |
|---|---|
| Local STT + router before Gemini | ~900–1500 ms (eliminates the model call entirely) |
| In-memory capture (no MCI/temp WAV) | ~80–200 ms |
| Remove park delay + parallel capture/UIA | ~60–150 ms |
| UIA cache/timeout (for vision path) | ~100–500 ms per step |
| Adaptive settle instead of 900/1500 ms | ~600–1200 ms per extra step |
| Non-blocking click ring | ~150 ms per click |
| Payload trimming (text instead of audio, smaller prompt/image) | ~100–300 ms TTFT on vision calls |

Net: spoken local commands go from ~1–2.5 s to **~150–300 ms**; vision steps from ~1.5–3 s to **~0.6–0.9 s**.

---

## 5. Suggested implementation order

1. **LatencyTrace** instrumentation + baseline numbers on the user's PC (30 min).
2. **In-memory capture + local STT path** (Parakeet via engine IPC, System.Speech fallback) → `CommandRouter` → local execution; Gemini only for Vision (biggest win).
3. **Remove fixed waits**: park signal, click ring, adaptive settle, pill hide delay.
4. **Capture/UIA speed**: parallel, cache, timeout, raw-bytes hash, active-window crop.
5. **AppIndex**: watcher + on-miss refresh + direct exe/UWP activation.
6. **Payload trim + model benchmark**.
7. **Compound local splitter** + extra local OS actions.
8. Optional: release-to-send, streaming STT, Live loop.

---

## 6. Constraints to keep

- No hardcoded app lists or command tables — keep OS discovery (`AppIndex`), dynamic router patterns, personal commands.
- Keep user-facing branding as **VoxClick**.
- Keep `RunDynamicAiAction` and `StartLocalVoice` (build on them, don't remove).
- Wake word / hands-free VAD stays paused.
- No speculative app pre-launching (false launches feel broken); only speculative capture/UIA (side-effect free).
