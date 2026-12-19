# VoxClick — Skydive-Class Real-Time Plan (Research Only, No Code Changed)

Prepared as a senior AI systems engineer review. Sources: OpenAI/ChatGPT Skydive reporting
(Dec 14–17, 2026), Voice Agent latency instrumentation literature, and the current VoxClick
source tree. Everything below is a **plan**. No files in `src/`, `app/`, or `clients/` were edited.

---

## 0. What we are actually chasing

"Skydive" is OpenAI's real-time computer-control feature in the macOS ChatGPT app (Dec 14, 2026),
built on **GPT-6.1 Terra**. Reported numbers:

| Metric | Reported Skydive value |
| --- | --- |
| Response after seeing a new screen, default | **17x** previous ChatGPT computer use |
| Response after seeing a new screen, fastest | **26x** |
| Peak click rate, fastest mode | **~300 clicks/min ≈ 5 clicks/s** |
| OSWorld 2.1 task time | ~**2 min** (previous approach ~11 min; human median ~1.6 h) |
| Accuracy | Roughly unchanged vs previous approach with the same model |
| Availability | macOS ChatGPT app, Pro / Business Premium only; **no public API**; Windows planned |

The important finding: **the speedup is reported to come from the architecture and the software
stack connecting the model to the computer, not from a newer model** (same GPT-6.1 Terra in both
comparisons). That is good news — the architecture is the part we can reproduce for free.

Skydive's architectural trick, in one line:

> Replace *screenshot -> think -> click -> screenshot* with **continuous desktop video +
> continuous audio tokens + continuous perception while acting**, with a redesigned low-latency
> inference path and real-time safety checks.

Our honest target: we cannot match a frontier model's generalization for free. We **can** match or
beat its *interface speed* on the 70–85% of desktop actions that are deterministic, by never
sending them to a model at all.

---

## 1. Two clocks, not one

Do not optimize "latency" as a single number. There are two distinct user-perceived clocks:

**Clock A — Speech-to-action**
From the first recognizable words ("open Brave...") to the first visible action.
Target: **p50 ≤ 150 ms, p95 ≤ 350 ms** from the *prefix*, not from sentence end.

**Clock B — Screen-to-click (the Skydive metric)**
From a screen change to the next dispatched click.
Target: **p50 ≤ 100 ms, p95 ≤ 250 ms**; sustain **120–300 CPM** on deterministic tasks.

Use the `t0–t8` span model for Clock A:

| Span | Meaning | VoxClick today (est.) | Target |
| --- | --- | --- | --- |
| t0→t1 | End-of-speech detection | 500 ms VAD hangover (`audio/vad.py`) | 150–250 ms semantic-confirmed |
| t1→t2 | ASR finalize | `audio/early.py` overlaps this | ~0 ms on fast path |
| t2→t3 | Routing/orchestration | local + possible process hop | < 2 ms local |
| t3→t4 | Model first token | network + inference | 0 ms (fast path) / 80–150 ms local SLM |
| t4→t5 | First speakable/actionable chunk | JSON buffering | dispatch on field completion |
| t5→t6 | First output/action | client round trip | ≤ 15 ms native dispatch |
| t6→t7 | Transport | WebSocket/local | ≤ 5 ms local |
| t7→t8 | Playback/visual confirmation | frame wait | event-driven, not polled |

Rule: **instrument first, optimize the dominant span second.** A 500 ms VAD hangover plus a
700 ms app-ready wait cannot be fixed by changing models.

---

## 2. The four principles (this is the whole plan)

1. **Never wait for the end of the sentence.** Act on committed prefixes and clauses.
2. **Never wait for a fresh full screenshot.** Keep continuous screen state, invalidate on events.
3. **Never serialize independent actions.** Execute a dependency DAG, not a queue.
4. **Never spend money or time on a model for a deterministic action.** Local compiler first.

Everything below is an application of these four.

---

## 3. Phase 0 — Measurement before optimization (no behavior change)

Goal: know which span is actually slow before touching anything.

- Extend `telemetry.py` / `clock.py` with a `trace_id` per utterance and ordered marks:
  `partial`, `intent`, `plan_sent`, `first_step`, `dispatch`, `window_ready`, `screen_changed`.
- Use monotonic high-resolution timing (`time.perf_counter_ns`), p50/p95/p99, and a
  **bottleneck hit count** (which span is slowest in N of 100 traces).
- Add a `CPM` metric to `bench_live.py`: actions successfully dispatched per wall-clock minute,
  reported separately for `local` vs `model`-sourced steps.
- Add three replay scenarios: single command; compound `"open A and open B and play X"`;
  unknown multi-step vision task. Run with mock executors so regressions are deterministic.

Exit criteria: a baseline report showing the top three bottlenecks by hit count. Do not proceed
to Phase 2+ if the top bottleneck is unknown.

---

## 4. Phase 1 — The free fast path (biggest immediate win, zero model cost)

Roughly 70–85% of desktop voice commands are deterministic. They should never reach a model.

- Build a **local intent compiler** in `decide/local.py` (pure Python, target < 2 ms):
  verbs (`open`, `go to`, `search`, `play`, `type`, `press`, `click`, `focus`, `media`),
  conjunctions, and site/app aliases. Unknown spans go to the model; known ones do not.
- **App alias cache** (`AppIndex`): pre-resolve `.lnk` targets and top-N app paths at idle
  startup; `launch-or-focus` checks running processes/windows first and activates the existing
  window instead of spawning a second instance.
- **URL/command template table** (data, not code) for site navigation and `play <anything>`:
  `navigate(site, query)` from a template, no model call and no screenshot.
- **Persistent browser CDP executor** (`BrowserAutomation`): attach once over localhost
  DevTools protocol; expose `navigate`, `click(selector/text)`, `type`, `press`, `readPage`.
  This replaces screenshot→model→click loops with tens-of-milliseconds DOM operations.
  Keep UIA/vision as fallback for non-browser apps.
- Route every local step through `NativeInput`/`SendInput` — no shell spawning, no extra hops.

Expected effect: `"open Brave"` and `"play <query>"` become ~10–80 ms operations with
**zero API spend**. This alone can move CPM more than any model swap.

---

## 5. Phase 2 — Continuous perception (kill the screenshot loop)

This is the part Skydive specifically redesigned.

- Keep `capture/ring.py` as the source of truth, but make it **event-driven**: invalidate a
  cached UIA/screen fingerprint on foreground/window/focus events (`SetWinEventHook`) instead of
  on a timer.
- Capture **changed regions / active window** at 720p JPEG (~60–80 KB), not the full desktop PNG.
- Reuse UIA element bounds and `Grounding` output across steps; resolve `#N` element refs against
  a cached table that is only rebuilt when the frame identity changes.
- Replace `WaitForAppReadyAsync`-style fixed sleeps (120 ms URLs / 700 ms apps, 350 ms foreground
  grace) with **`WindowReady` completion sources** with optimistic short timeouts. Dependents
  subscribe to an event; they never poll a fixed delay.
- Goal: Clock B p50 ≤ 100 ms because the next step already has a fresh-enough frame.

---

## 6. Phase 3 — Stream, speculate, and act while speaking

- Stream STT in 20–30 ms audio frames; produce **committed prefixes** (not just final transcripts).
- Clause boundary detection on `"and"`, `"then"`, or a 300–350 ms micro-pause. Clause 1 dispatches
  while clause 2 is still being spoken.
- **Speculative planning**: as soon as a prefix looks non-local, send one short planning request;
  debounce 60–80 ms; cancel/merge on transcript revision; dedupe by `(utterance_id, step_fingerprint,
  revision)`. Never execute the same step twice.
- **Eager end-of-turn**: replace the fixed 500 ms `EnergyVAD.hangover_ms` with a two-stage gate:
  fast energy hangover of ~180–250 ms, then a cheap semantic/ASR-confidence confirmation before
  committing. Note: the repo already recorded that a bare hangover below 500 ms cut off words
  after short pauses — so **do not simply lower the number**; pair it with the early-transcript
  machinery already in `audio/early.py`.
- **Barge-in**: new speech cancels the pending queue via `CancellationTokenSource`; already-dispatched
  native actions cannot be un-sent, so cancellation applies to queued and speculative steps.
- Dispatch **each complete JSON field/tool call as it streams** instead of waiting for the whole
  response and trailing explanation.

---

## 7. Phase 4 — Dependency-DAG scheduler (unblocks compound commands)

The repo's `SPEED_PLAN_V4.md` already specifies this correctly; adopt it.

- Represent every command as typed steps: `id`, `action`, `target`, `dependsOn`, `risk`, `source`.
- Independent steps run in parallel; only real focus/data dependencies create edges:
  - `open Brave` and `open YouTube` → parallel (reuse one browser process).
  - `open notepad -> type hello -> press enter` → ordered A→B→C.
  - Keyboard/mouse input defaults to ordered when focus is involved.
- Event-driven waiting via channels/completion sources; no `Task.Delay` loops in the voice pump.
- `ActionGate` / `ActionPolicy` still evaluates **every** step before dispatch; risky steps still
  prompt. Safety must not become the serial bottleneck — tier the gate so safe steps fast-path.

Target: next independent step starts within 10 ms of the previous dispatch (p95 30 ms).

---

## 8. Phase 5 — Free model strategy (three tiers)

| Tier | Stack | Cost | Use |
| --- | --- | --- | --- |
| A — Local, always on | `faster-whisper` tiny/base for STT; `Kokoro-82M` (Apache-2.0, ~54 ms first audio) or Piper for TTS; `Qwen3-VL` / `Holo2-4B` / `UI-TARS` via llama.cpp for grounding | **$0** | Default for STT, TTS, and most grounding |
| B — Free cloud quotas | Gemini API free tier / Gemini Live (free tier rate-limited), OpenRouter free models, existing `9Router` localhost endpoint with multi-model fallback | **$0** within quota | Hard reasoning tasks and fallback |
| C — Paid, rare | One strong multimodal model call | only on fallback | Unknown desktop tasks that tiers A/B cannot handle |

Concrete free-tier notes from current research:
- **Fish Audio Realtime1-Mini** open weights (Thinker 35B MoE, ~3B active per token; ATD turn
  detector, 320 ms analysis, 85.3–92.8% end-of-turn F1; full-duplex, tool calling, OpenAI-Realtime-
  compatible WebSocket). On one B200 with SGLang persistent sessions, Thinker first token was
  77–85 ms. Self-hosting = free after hardware.
- **Kokoro-82M**: Apache-2.0, 82M params, CPU-capable, ONNX, streaming first-audio latency
  reported at 54 ms.
- **Gemini Live** is free on mobile in supported regions and has a rate-limited API free tier;
  newer Live models support multi-task execution while talking and background continuation —
  conceptually the same "act while speaking" pattern.
- **MOSS-Live 1.1** had a limited-time free API window (Dec 14–20) with persistent sessions and
  semantic turn detection — worth checking whether it is still free.

Additional free speed techniques regardless of tier:
- **Persistent WebSocket sessions** — never pay connection/TLS handshake per turn.
- **Prompt/context caching + KV-cache reuse** — prefill the system prompt once; reuse the
  grounding prefix across steps.
- **Smaller model for routing**; frontier model only for the irreducible reasoning slice.
- Local models let `audio/early.py` run in `"auto"` mode with no vendor cost for discarded runs.

---

## 9. Phase 6 — Safety at 300 CPM

At ~5 clicks/s a human cannot review each action. Design for it now:

- Real-time pre-dispatch check of every action (the architecture Skydive itself uses).
- Hard confirmation for: sending messages, permanent deletion, purchases/payments, credentials.
- Fast-path approval for clearly safe actions (focus, navigate, scroll, read) — these must not wait.
- Instant user takeover: mouse movement, double-Esc, or a stop button cancels all queued work.
- Keep `runs/` logs local and owner-only (already true in `telemetry.py`).

---

## 10. Phase 7 — Validation

- CPM harness: 20 deterministic tasks, measure actions/min and p50/p95 per span.
- Regression tests: partial-prefix execution, stale-speculation cancellation, DAG ordering,
  duplicate-step rejection, kill-switch correctness.
- A/B: local fast path vs model path; fixed VAD vs semantic-confirmed VAD; screenshot loop vs
  event-driven ring.
- Gate targets: 90% of commands on Tier A/B, Clock A p50 ≤ 150 ms, Clock B p50 ≤ 100 ms,
  sustained ≥ 120 CPM on deterministic tasks, zero paid calls in that path.

---

## 11. What NOT to do

- Do not try to reproduce Skydive's model — it is not publicly available and is not free.
- Do not put a paid always-on audio stream in the default path; that is exactly the expensive
  part of Skydive (quota is consumed even while it just listens).
- Do not lower VAD hangover below 500 ms without semantic confirmation — already proven to clip words.
- Do not add a screenshot→model round trip per click. That is the loop Skydive eliminated.
- Do not measure only averages; use p50/p95 and bottleneck hit counts.

---

## 12. Suggested order of work

1. Phase 0 instrumentation (1–2 days) — unlocks everything else.
2. Phase 1 local fast path (biggest CPM jump, $0).
3. Phase 2 continuous perception.
4. Phase 3 streaming/speculative + Phase 4 DAG scheduler (these two together).
5. Phase 5 free model tiers.
6. Phase 6 safety at speed, Phase 7 benchmarks, then iterate on the measured bottleneck.

---

### Sources consulted
- OpenAI Skydive reports: Zhihu (Dec 15, 2026), Juejin RTE daily (Dec 16, 2026), Sina/36Kr (Dec 17, 2026), Baidu Baike entry.
- Voice Agent t0–t8 latency instrumentation and bottleneck-hit-count method (CSDN, Jul 2026).
- Fish Audio Realtime1-Mini / ATD open-weight release and latency figures (Juejin, Dec 16, 2026).
- Kokoro-82M / faster-whisper local stack figures (Baidu Baike, CSDN 2026).
- Existing in-repo plans: `SPEED_PLAN_V4.md`, `REALTIME_STREAMING_PLAN.md`, `MILLISECOND_REALTIME_PLAN.md`, `CPM_BOOST_PLAN.md`.
- Current source: `audio/vad.py`, `audio/early.py`, `server/dispatch.py`, `telemetry.py`, `capture/ring.py`, `brain/loop.py`.
