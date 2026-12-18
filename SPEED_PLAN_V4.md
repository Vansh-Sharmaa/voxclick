# VoxClick Speed Plan — V4 (Instant Multi-Step Execution)

Goal: the time between the first recognizable words and visible action should be
measured in milliseconds, including compound requests such as "open Brave and
then open YouTube and play any singer song". Local actions must start before the
sentence ends, independent steps must not wait on each other, and the model must
be used only for the part that genuinely needs reasoning.

## 1. Where the time goes today

The pipeline is already streaming, but compound commands re-serialize it:

| Stall | Current behavior | Effect |
| --- | --- | --- |
| Sequential command pump | `CommandBoxWindow.RunStreamingVoiceAsync` awaits `_state.ExecuteVoiceSegmentAsync` in one `await foreach` loop before reading the next segment | Every later action starts only after the previous one fully returns |
| Sequential local sequence | `ExecuteVoiceSegmentAsync` / `RunLocalSequenceAsync` loop `await RunLocalDecisionAsync` one part at a time | "open A, open B, open C" waits for each launch and settle |
| Post-open wait | `WaitForAppReadyAsync` blocks 120 ms for URLs and up to 700 ms for apps; `TryOpenAppAsync` waits after launch | The browser command queue is held until a possibly unrelated window settles |
| Coarse route split | `StreamingCommandExtractor.SplitSegments` emits leading local chunks, but the first non-local chunk and the entire rest of the sentence become one model task | "open YouTube and play X" waits for the final transcript, then a full model round-trip |
| One action per model step | Vision loop sends screenshot + UIA, streams JSON, executes one action, repeats | Multi-step web tasks pay 0.8–2 s per step |
| No browser-native control | Site actions are done through screenshots/UIA clicks | Fragile and slow even for deterministic navigation like play/search |
| Polling intervals | `WaitForAppReadyAsync` polls every 20 ms and accepts foreground change only after 350 ms unless the title matches | Fixed latency padding on app launch |
| Engine fallback | Non-local commands go to the Python brain/engine over TCP when vision is unavailable | Extra process/network hop before any action |

There is also a structural issue: the queue separates *recognition* from
*execution*, so the recognizer cannot influence scheduling. The fix is to make
execution a scheduler with a dependency graph, not a blocking consumer.

## 2. Target architecture

```
mic -> streaming STT -> semantic intent compiler (local, <5 ms)
                                  |
                                  +-> ready local Action(s) ----+
                                  |                             v
                                  +-> speculative model call -> ActionPlan -> Scheduler
                                                                              |
                                                         independent actions run in parallel
                                                         dependent actions wait only on their prerequisite
                                                         browser/CDP + native/UIA executors as tools
```

### Core concepts

1. **ActionPlan IR**: every command becomes a list of typed steps with
   `id`, `action` (open/url/click/type/key/scroll/media/query/ask), `target`,
   `dependsOn`, `risk`, and `source` (`local` or `model`). Local routing and
   model tool calls both produce this same structure.
2. **Speculative planning**: as soon as a hypothesis contains a non-local chunk,
   start one model request with the partial text and a short "plan prefix"
   system prompt. If more words arrive, update/cancel the request; if the emitted
   plan steps are still valid for the later transcript, keep them (do not wait
   for the final transcript). Debounce sends by ~60–80 ms of transcript change so
   one sentence does not spam requests.
3. **Early local dispatch**: local-only intents (open app, navigate to site,
   search, play/search query, media controls, focus, launch URL) fire from the
   recognized prefix immediately. "open Brave" launches while "and then" is
   still being spoken.
4. **Parallel scheduler**: independent steps run concurrently; only real data or
   focus dependencies create edges. Examples:
   - `open Brave` (step A) and `open YouTube URL` (step B) can be launched in
     parallel by reusing/launching one browser process and opening the URL.
   - `open notepad` -> `type hello` -> `press enter` has edges A->B->C.
   - `open Brave` -> `navigate YouTube` -> `play query` can navigate/play via
     browser automation once the browser is reachable; no full 700 ms settle wait.
   Default rule: actions on separate apps/browser tabs run in parallel; keyboard
   input waits for the target foreground/window only when necessary.
5. **Non-blocking readiness**: replace `WaitForAppReadyAsync` blocking with a
   `WindowReady` event / completion source registered by the scheduler. Launch
   returns as soon as the process is spawned; dependents subscribe to readiness
   with a short timeout and proceed optimistically. Remove the 350 ms

   foreground grace delay and the 120/700 ms constants.
6. **Event-driven wait**: no `Task.Delay(40)` loop in the voice pump; use a
   channel with `WaitToReadAsync` and scheduler completion signals.

## 3. Fast paths that are general, not hard-coded

These are semantic patterns, not a list of specific requests:

- **App alias/index cache**: `AppIndex` already indexes shortcuts; pre-resolve
  `.lnk` targets for the top N apps during idle startup and cache
  `(normalizedName -> exePath, arguments)`. Launch via `ShellExecuteEx` or
  `Process.Start(UseShellExecute=true)` directly. Also cache recently used
  executables and running process/window map for launch-or-focus in one lookup.
- **Launch or focus in one step**: if the target app is already running, activate
  its existing window immediately instead of spawning a second instance; this is
  the common fast case for "open Brave" and "open YouTube".
- **URL/command grammar**: `CommandRouter` already maps common sites; generalize
  site aliases and query templates (YouTube search/play, Spotify search, Google,
  maps, etc.) into a small data table. "play <anything>" on a site with a
  search/play URL becomes `navigate(site, query)` with no model call. Keep the
  table editable and derived from site metadata, not per-song code.
- **Browser tool executor**: attach to the user's existing browser through a
  persistent warm automation session (CDP/Playwright `connectOverCDP` or
  Chrome DevTools protocol over an already-open debugging port) with a small
  local sidecar or in-process WebSocket client. This gives deterministic
  `navigate`, `click(selector/text)`, `type`, `press`, `read_text`, `screenshot`
  in tens of milliseconds instead of screenshot->model->click loops. Keep UIA
  and vision as fallback for non-browser apps and site-native players that
  cannot be driven by DOM. If a browser is not running, launch it with remote
  debugging enabled in a managed profile or use the existing profile's port.
- **Streaming tool/function calls**: for tasks that need reasoning, use a
  low-latency realtime function-calling model (Gemini Live API or the existing
  streaming SSE planner) with tool schemas for the same action IR. Dispatch each
  complete tool call as it streams instead of waiting for the full JSON
  response. Use the existing hot `GeminiLiveTranscriber` socket where practical
  to avoid a second connection setup.
- **Ambient context**: cache UIA snapshots and foreground window fingerprints;
  reuse them across steps (already partially done in the vision loop) and
  invalidate on foreground/focus events rather than timer expiry.

## 4. Latency budgets (targets)

| Point | Target p50 | Target p95 |
| --- | --- | --- |
| First partial "open Brave" -> Brave process spawned | <= 120 ms | <= 300 ms |
| "open YouTube" after browser is warm -> navigation started | <= 80 ms | <= 250 ms |
| "play <query>" on supported site -> search/play action started | <= 200 ms | <= 600 ms |
| Next independent local step starts after previous dispatch | <= 10 ms | <= 30 ms |
| Dependent step after prerequisite ready event | <= 40 ms | <= 120 ms |
| Local intent route decision | < 2 ms | < 5 ms |
| Speculative model dispatch after non-local prefix | first token request sent <= 100 ms after prefix recognition | <= 250 ms |
| Vision/browser fallback step | <= 500 ms p50 | <= 1.5 s |

Measure end-to-end with `LatencyTrace` marks added at: `partial`, `intent`,
`dispatch`, `spawn`, `window_ready`, `browser_ready`, `step_start`, `step_done`.
Add a regression test that replays recorded timing traces through the scheduler
and asserts graph ordering and parallelism.

## 5. Implementation phases

### Phase A — Instrument and unblock the pipeline (high impact, low risk)
1. Add per-step scheduler/IR types (pure types under `src/ActionPlan.cs`) and
   unit tests for dependency ordering, parallelism, cancellation, and stale-plan
   rejection.
2. Refactor `CommandBoxWindow.RunStreamingVoiceAsync` pump: do not await full
   execution before reading the next segment. Submit segments to an
   `ActionScheduler` (`src/ActionScheduler.cs`) and await scheduler completion
   only at session end or when a segment explicitly depends on a previous one.
3. Split `ExecuteVoiceSegmentAsync` into `PlanVoiceSegmentAsync` (returns steps)
   and submission to the scheduler. Keep existing behavior as fallback.
4. Make local `open` non-blocking for the pump: launch, register a readiness
   task, return immediately. Dependents subscribe instead of calling
   `WaitForAppReadyAsync`. Replace the polling 20 ms/350 ms wait with a WinEvent
   hook (`SetWinEventHook` EVENT_SYSTEM_FOREGROUND) or `WindowFocus` completion
   source plus timeout.
5. Run independent steps in `TrySplitLocal`/`RunLocalSequenceAsync` concurrently
   when no dependency exists; preserve spoken order for `click`, `type`, `key`,
   and anything requiring focus.

### Phase B — Speculative and streaming action planning
1. Feed partial hypotheses into the planner when the prefix is non-local; add
   a short debounce and cancel/merge logic keyed by utterance id and transcript
   generation. Never execute a speculative step twice (dedupe by step
   fingerprint + plan revision).
2. Extend `GeminiClient`/`DynamicAgent` to stream JSON arrays of steps or tool
   calls and emit a step completion event; schedule each completed step
   immediately while the rest of the response streams.
3. Add a fast local semantic parser for compound command grammar:
   verbs (`open`, `navigate`, `go to`, `search`, `play`, `type`, `press`,
   `click`, `scroll`, `focus`, `media`), conjunctions, and destination aliases.
   Unrecognized spans go to the speculative model planner.
4. Add tests for partial-prefix execution, stale-speculation cancellation, and
   ordering/parallelism in `Tests/`.

### Phase C — Browser-native fast executor
1. Add a browser tool adapter (`src/BrowserAutomation.cs` or a small local
   sidecar) that connects over CDP to the user's browser (with a managed
   debugging-enabled launch path when no session exists). Expose:
   `navigate(url)`, `search(site, query)`, `click(text/selector)`,
   `type(text)`, `press(key)`, `readPage`, `screenshot`, `play(query)`.
   Keep Playwright/CDP as a replaceable backend; no per-site hard-coding beyond
   a data table of search/player URL templates.
2. Connect `CommandRouter` site templates and `play <anything>` intents to the
   browser adapter. On failure, fall back to the current UIA/vision loop.
3. Warm the browser connection during idle (or when the app starts) and keep
   one persistent context; reuse existing tabs when the target site is already
   open.
4. Measure and add UIA/vision fallbacks with the same timeouts so failures are
   bounded.

### Phase D — Fast app launch and focus
1. Pre-resolve `AppIndex` entries for the top apps in the background, cache
   launch targets, and use `ShellExecuteEx`/`Process.Start` directly.
2. Add launch-or-focus: match running processes/windows first, then launch;
   return immediately and let the scheduler wait on an event.
3. Optimize `AppIndex.FindBest` (normalized prefix/hash map) so lookup is
   constant-time for common app names; keep the fallback scorer for fuzzy names.

### Phase E — Realtime model/speech and verification
1. Evaluate/prefer the Gemini Live API with function calling for the planner so
   audio -> transcript -> tool call happens over one persistent session instead
   of per-turn HTTP + separate transcription. Keep the current hot transcriber
   path as fallback and A/B benchmark both.
2. Add latency harness scenarios: single open, open+type, open app + open site
   + play query, unknown multi-step task, browser fallback. Run in CI-like test
   mode with mock executors to catch serialization regressions.
3. Add kill switches/feature flags for browser automation, speculative planner,
   and parallel scheduler; defaults can be enabled per risk level after
   benchmarks.

## 6. Risks and guardrails

- **Ordering safety**: typing/clicking shortcuts must never race with app open.
  Encode explicit dependencies in the plan IR and default to ordered execution
  for keyboard/mouse inputs.
- **Duplicate execution**: speculative plans can overlap final plans; use a
  dedupe key and revision numbers per utterance, and cancel stale streams.
- **Approval stays intact**: `ActionGate` / `ActionPolicy` must evaluate each
  step before dispatch; risky steps still prompt regardless of parallelism.
- **Browser security**: use a dedicated debugging port only on localhost, never
  expose credentials in URLs or logs; read-only page inspection by default.
- **Fallbacks**: any browser/automation failure falls back to UIA/vision with
  bounded timeout; no silent swallowing of cancelled steps.

## 7. Expected result

- "open Brave" launches during the utterance, not after the sentence ends.
- Independent actions dispatch immediately and run in parallel; the queue never
  blocks on a settled foreground window.
- "open YouTube and play X" becomes a direct navigate + query using the browser
  tool path (no screenshot/model loop), with vision/model as fallback for
  anything the structured path does not understand.
- Multi-step arbitrary tasks pay one streaming model round-trip to produce an
  action plan, then execute steps as their arguments arrive with minimal
  per-step overhead.
