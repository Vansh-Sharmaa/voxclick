# VoxClick Speed Audit — why it feels slow, and the structural fixes

**Date:** 2026-12-20 · **Scope:** analysis only, zero code changed.
**Subject:** `D:\freefall\VoxClick`
**Method:** every claim cites the file:line where I read it. No READMEs trusted.

This supersedes nothing — `VOXCLICK-DEEP-DIVE-OPEN-AND-LATENCY.md` covers the
WhatsApp bug in depth; this doc is the *systemic* view: what to fix, in what
order, and what "lead engineer" quality looks like for each.

---

## 1. The two symptoms, one root cause

| Symptom | You said | Real mechanism |
|---|---|---|
| "open WhatsApp" goes to web | "I never told it Brave or web" | A hardcoded site table (`CommonSites`) is consulted **before** the installed-app index, in every open path |
| "sort of lag" | "slower than talking to you" | ~450 ms fixed endpoint + a CDP browser probe + serial Azure TTS + (sometimes) a full model round-trip |

Both come from the same design smell: **our own source tree ranks higher than the user's machine**.
We ship a list of sites and a fixed timing constant, and the resolver believes them over
the evidence sitting on the laptop. A lead engineer at a big tech company inverts that.

---

## 2. The WhatsApp bug — verified path (not a typo)

Spoken "open whatsapp" never reaches a model. Local route only:

1. `OpenPattern` matches → `Route("open", "whatsapp")` — `CommandRouter.cs:210`, `:360`.
2. Every executor does **browser first, apps second**:
   - `AppState.cs:4897` (TryOpenAppAsync) → `:4909` (TryOpenOrFocus)
   - `AppState.cs:4130` (local decision) → `:4138`
   - `AppState.cs:2202` (plan loop) → `:2215`
3. `TryBrowserNavigateAsync` → `TryResolveBrowserOpenUrl` → `CommandRouter.TryCommonSiteUrl`
4. Found in a **static dictionary**: `["whatsapp"] = "https://web.whatsapp.com"` — `CommandRouter.cs:177`.

The installed WhatsApp Desktop would have been found by `AppIndex.FindBest`
(`AppIndex.cs:253`). The resolution order just never asks it. Same defect for
spotify, netflix, chatgpt, instagram, facebook, twitch — every row in
`CommandRouter.cs:166-192`.

**This is not a WhatsApp fix.** It is an ordering bug. Fixing WhatsApp by hand is
exactly the hardcoding you told me not to do.

---

## 3. The lag stack — measured or code-verified

Latency as actually spent on "open X", fastest path (no model):

| # | Stage | Where | Cost | Fixed? |
|---|---|---|---|---|
| 1 | End-of-speech detection | `SilenceAutoStopMs = 450` — `StreamingVoiceSession.cs:35` | ~**450 ms every turn** | constant, not adaptive |
| 2 | STT finalization | live session final | 100–400 ms | streaming partials already help |
| 3 | Local route | `CommandRouter.Route` | < 1 ms | fine |
| 4 | Confirm gate | `ActionGate.Evaluate` → `NeedsConfirmation` — `DynamicAgent.cs:932` | 0 in "smart" mode | fine (Changing doesn't confirm in smart mode) |
| 5 | **Browser-first detour** | `TryBrowserNavigateAsync` → CDP `ConnectCore` — `BrowserAutomation.cs:490`, op timeout `900 ms` — `:283` | **1–900 ms** | a doomed probe on every **app** open |
| 6 | App index lookup + launch | `AppIndex.FindBest` / `Process.Start` | 1–30 ms | prewarmed at startup (`AppState.cs:286`) |
| 7 | App-ready wait | `RegisterAppReady` — `AppState.cs:4368` | 0 (not awaited) | good |
| 8 | Reply speech starts | Azure TTS first sentence | **200–500 ms** | see §3b |

Floor for a perfect "open Brave" turn: ~450 + ~250 + ~30 + TTS ≈ **0.8–1.2 s to audible**.
Everything above the floor is item 5 (the CDP probe) or the model path.

### 3b. TTS is serial, sentence by sentence

`CloudSpeech.DrainAsync` (`CloudSpeech.cs:154`) synthesizes one sentence per turn,
awaiting the full REST response (`ResponseContentRead` — `:244`) before playing the next
(`:191`, `:196`). The first sentence's HTTP round-trip sits between "reply text arrived"
and "first audio out". The Mac side already streams PCM (`Speech.swift:232`) — the
C# engine does not. Azure supports streaming output; the pattern already exists in the repo.

### 3c. The model path (when the local route misses)

Speculative planner is **on**, live planner is **off** by default (`SpeedFlags.cs:16-19`).
A real LLM round-trip is 0.5–2.5 s (`RealtimePlanner` responseTimeout 2500 ms — `:434`;
`ModelClient` stream timeout 60 s — `:115`). This dominates everything else when entered,
and should **never** be entered for "open <installed app>".

---

## 4. The lead-engineer framing (why, not just what)

The rule you implied: **don't hardcode, resolve from evidence.**
That applies to more than the open path. Three structural principles:

1. **Evidence-ranked resolution, never a lookup table.**
   A static site table is the *weakest* signal. Rank, highest first:
   running window → installed app catalog → explicit utterance intent ("in the browser") →
   OS protocol handlers (`HKCU\Software\Classes\<scheme>`) → **user's learned preference** → web table last → model only to disambiguate.
   The Rust engine already does this well: `Launch::open` checks URL → file/folder →
   **running window** → index → suggestions (`clients/windows/src/win/launch.rs:459-502`).
   The C# GUI path is the one out of order.

2. **Learn from corrections, don't ship a patch per name.**
   When the user says "no, the app" after a web open, store `whatsapp → app` in
   `MemoryStore` (`MemoryStore.cs`, already instantiated in `AppState.cs:246`).
   The fix generalizes; no rebuild needed. Right now `MemoryStore` is created but
   **never used for resolution** (`grep MemoryStore. *.cs` → only the instance line).

3. **Never tax the fast path for a speculative path.**
   The CDP probe on every app open is exactly that — a background capability
   (browser automation) charged to a foreground action (open an app) that doesn't need it.

---

## 5. What else a user feels, beyond "open"

Ranked by user-perceived payoff (all evidence-backed in this tree):

### P0 — feels slow or wrong every single turn
| # | Issue | Evidence | Move |
|---|---|---|---|
| A | **Wrong destination (WhatsApp/web)** | §2 | Evidence-ranked resolver; web table last |
| B | **Doomed CDP probe per app open** | §3 row 5 | App/window evidence first; probe only for real URLs |
| C | **450 ms fixed endpoint** | `StreamingVoiceSession.cs:35` | Adaptive, VAD-driven endpoint; min-speech ends the turn on key release |
| D | **Serial Azure TTS** | `CloudSpeech.cs:154-196` | Pipeline: synth sentence N+1 while N plays; stream the REST body |

### P1 — feels "dumb" (not wrong, just slow/awkward)
| # | Issue | Evidence | Move |
|---|---|---|---|
| E | **Model entry for things the machine already knows** | §3c | Route table must *precede* planner, not be a fallback behind it |
| F | **Confirm window on "open" in every mode feels like lag** | confirm gate is fine, but the *window* is the perceived delay when it does appear | Bind approval to the target rect/label (gap #6 in GAP-ANALYSIS) so it's a real safety step, not friction |
| G | **Warm-mic gate at idle** | `WarmMic` exists but release/regrab logic (`_releaseWhenIdle`) can add device-open cost | Keep hot mic, but expose "always hot" honestly and never release mid-conversation (already `hotMic=true` default — verify it stays on across turns) |
| H | **App index blocking wait** | `AppIndex.EnsureIndex` → `warm.Wait(600)` — `AppIndex.cs:530` | If a query misses the fast index, we can stall **up to 600 ms** before the first open. Prewarm is large; make first-open never wait: return a miss immediately, resolve async |

### P2 — "it does the right thing slower than a human would"
| # | Issue | Evidence | Move |
|---|---|---|---|
| I | **Planner prompt is long** | `AppState.cs:3294-3304`, `PlannerSystemInstruction` | Split into a tiny router prompt + a richer planner; keep router tokens minimal |
| J | **Step-level open doesn't check browser-vs-app consistently** | step `open` (`AppState.cs:3873`) skips `TryBrowserNavigateAsync` and goes straight to `AppIndex` — inconsistent with the local route which browser-firsts | Unify: one resolver, one order, everywhere |
| K | **`Task.Run` wrapping isn't consistently off the UI thread** | `ExecutePlanStepAsync` — `AppState.cs:3434` | Audit dispatcher hops; `AppIndex` and `Process.Start` are cheap but focus calls can block |

---

## 6. Where we already do it right (don't touch)

- **Rust launcher resolution** (`launch.rs:459-502`) — already evidence-first: running window → index → suggestions. Reuse this logic as the *reference* for the C# side.
- **Parallel step scheduler** (`ActionScheduler.cs`) — dependency-aware, dedupes by fingerprint, supersedes older revisions. Good.
- **App index prewarm** (`AppState.cs:286`) — background thread, TTL refresh, FileSystemWatcher. Good; just don't let first-open block on it.
- **Barge-in on talk key** (`AppState.cs:5054-5056`) — instant StopSpeaking. Good.
- **Latency instrumentation** — `LatencyTrace`, `turns.jsonl`, `bench --json`. You already have the instruments; use them to prove the wins.

---

## 7. Concrete fix order (smallest change, biggest feel)

1. **S3.1 — Invert open order (A + B + J).** Single `DestinationResolver` used by *all*
   open paths. Order: explicit URL → running window → installed app → web table → model.
   The same change removes the wrong WhatsApp destination **and** the per-open CDP probe.
   Effort: S–M. Test: `LatencyScenarios` already exists; add "app installed, web table has entry → app wins".
2. **S3.2 — Never block first-open on the index warm (H).**
   `EnsureIndex` returns immediately on miss; resolve async. Effort: S.
3. **S3.3 — Adaptive endpoint (C).** Replace the 450 ms constant with VAD-driven end-of-speech
   (reuse `VoiceActivity.SilenceStopMs` logic which is already adaptive at `VoiceActivity.cs:34`).
   Effort: S–M.
4. **S3.4 — Pipelined TTS (D).** Stream Azure response body; prep sentence N+1 during N.
   Effort: M. First-audio target < 150 ms after reply text.
5. **S3.5 — Learned-correction loop (§4.2).** On a "no, the app/web" correction, write to
   `MemoryStore` and rank it without a rebuild. Effort: S once resolver exists.
6. **Then** the P1/P2 items from GAP-ANALYSIS (destination-bound approval, action journal
   into prompts, i18n, meeting transcription) — those are *features*, not the lag.

---

## 8. What "fast" looks like when 1–4 land

Turn "open Brave": ~450 → adaptive ~250 ms endpoint, **no CDP probe**, TTS first audio
< 150 ms after reply text. Same turn: **~1.0 s → ~0.4–0.6 s to first audible confirmation**,
model path unchanged but *never* entered for "open <installed app>".

Perceived "dumbness" (P1) is mostly **wrong order**, not missing intelligence: the
machine already knew WhatsApp was installed; we just asked the dictionary first. Fix the
order and the app feels like it's paying attention, without adding a single feature.

---

## 9. Evidence index (file:line)

- Open ordering: `AppState.cs:2202,2215 / 4130,4138 / 4897,4909 / 3873`
- Site table: `CommandRouter.cs:166-192` (whatsapp `:177`)
- Rust evidence-first launcher: `clients/windows/src/win/launch.rs:459-502`
- Endpoint constant: `StreamingVoiceSession.cs:35`; adaptive VAD: `VoiceActivity.cs:34`
- CDP probe/timeouts: `BrowserAutomation.cs:283,490`; navigator fallback: `:432-458`
- Serial TTS: `CloudSpeech.cs:154,191,196,244`
- Index blocking wait: `AppIndex.cs:530`; prewarm: `AppState.cs:286`
- Planner prompt: `AppState.cs:3294-3304`; model timeouts: `RealtimePlanner.cs:434`, `ModelClient.cs:115`
- Confirm gate: `DynamicAgent.cs:932`; MemoryStore unused for resolution: `AppState.cs:246`
- Scheduler: `ActionScheduler.cs`; barge-in: `AppState.cs:5054-5056`

**Comparison references verified on disk:** DeskDive `gate.rs:210` (recheck), `owner.rs:378` (deadband);
Opensky `app/realtime.js` (interrupt); Hex `src/application_catalog/`; Jiwa `app/*.js`.
