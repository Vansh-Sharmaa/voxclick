# VoxClick Deep Dive — "open WhatsApp" goes to the web + where the lag comes from

**Date:** 2026-12-20 · **Scope:** analysis only, no code changed.
**Subject:** `D:\freefall\VoxClick` · every claim below is cited to a file:line.

Two questions:

1. Why does "open WhatsApp" open **web.whatsapp.com** even when WhatsApp Desktop is installed — and how a lead engineer at a big-tech company would structure the fix **without hardcoding app names**.
2. Where does the **perceived lag** come from — the whole voice→action→reply budget, stage by stage, and what structural moves cut it.

---

## Part 1 — "Open WhatsApp" opens the web

### What actually happens (verified path)

Speak "open whatsapp" → the sentence never reaches a model. It is a **local fast route**:

1. `OpenPattern` = `^(open|launch|start|navigate...)\s+(.+)$` (`CommandRouter.cs:210`).
2. It becomes `Route("open", "whatsapp")` (`CommandRouter.cs:360-366`).
3. Every executor of an `open` step runs **browser first, apps second**:
   - `TryOpenAppAsync` → `TryBrowserNavigateAsync` (`AppState.cs:4897`) **before** `AppIndex.TryOpenOrFocus` (`AppState.cs:4909`).
   - Same order in the local-decision switch (`AppState.cs:4130` before `4138`), the vision/plan loop (`AppState.cs:2202` before `2215`), and the scheduler path.
4. `TryBrowserNavigateAsync` → `TryResolveBrowserOpenUrl` (`AppState.cs:4034`) → `CommandRouter.TryCommonSiteUrl` (`CommandRouter.cs:553`).
5. `TryCommonSiteUrl` looks in a **static dictionary** `CommonSites` (`CommandRouter.cs:166`) and finds:

```csharp
["whatsapp"] = "https://web.whatsapp.com",   // CommandRouter.cs:177
```

So a hardcoded name→URL table **outranks the installed-app index**. The app index never gets a vote. When WhatsApp Desktop *is* installed (Store/appx or classic), it would have been found — the resolution order just never asks it.

### Why this is a design flaw, not a typo

- The dictionary is the *destination authority* even though it contains zero evidence about the user's machine. It's a guess (web) spoken with the confidence of a fact.
- The same problem class exists for every entry: `spotify` → `open.spotify.com`, `netflix` → web, `chatgpt` → web… any user who has the desktop app installed still gets the website.
- There is a second, subtler layer: the planner prompt (`AppState.cs:3294-3304`) tells the model *"use YouTube/Spotify/search URLs for web requests"*. So even commands that fall through to the model are nudged toward web URLs for exactly these names.
- Third layer: if the app index *were* consulted, `AppIndex` builds itself from Start Menu `.lnk` files and `Get-StartApps` (`AppIndex.cs:658-709`). Packaged (Store/MSIX) apps come in through `Get-StartApps` as AppIDs — OK — but a **PWA "WhatsApp" shortcut** can also appear there, so "which WhatsApp" is genuinely ambiguous and something has to rank the candidates.

### How a lead engineer at a big-tech company would fix it (no hardcoding)

The rule: **destination resolution is an evidence-ranked resolver, not a lookup table.** A static name→URL table may exist, but only as the *weakest* signal, never the first.

Think of it as a single `DestinationResolver` with ranked evidence, highest first:

1. **Explicit user intent in the sentence** — "open whatsapp **in the browser**", a URL, "the app". Wording wins outright.
2. **Running window match** — if a window titled WhatsApp is already open, focus it (`WindowFocus.TryFocus` already exists). Zero ambiguity, zero launch cost.
3. **Installed app catalog** — exact name → near name → compact name match from the index (the scoring already exists: `FindBest`, `AppIndex.cs:253`). This is the vote the web table currently steals.
4. **OS protocol handlers / defaults** — the same mechanism Windows itself uses: `HKCU\Software\Classes\<scheme>\shell\open\command`. "open whatsapp" in Win+R works because the scheme is registered. Enumerate the registered handlers instead of naming apps.
5. **User's learned preference** — if the user has ever said "no, the app" after a web open (or corrected the other way), store `whatsapp → app` in memory and rank it above the default. This is the "never hardcode" part: the *user* teaches the resolver, then it generalizes. The memory store (`MemoryStore`) already exists for exactly this kind of fact.
6. **Web site table (`CommonSites`)** — now only reached when nothing above matched. It degrades to what it really is: a *fallback hint*, not the truth.
7. **Model** — only on genuine ambiguity (two plausible native apps), and its job is to *disambiguate*, not to invent a destination.

Properties this gives you:

- Correct by construction on machines that have the app, the web-first behavior only for machines that don't.
- Zero app-specific code paths — a new app is just "a row in the catalog", and the catalog is the OS, not our source tree.
- Self-correcting: a correction is one memory entry, and the resolver's score changes; no shipping a new build to fix one name.
- Testable as a pure function: given (sentence, fake catalog, fake windows, fake handler registry, fake memory) → destination. The `LatencyScenarios` harness shows the project already knows how to test resolution without launching anything.

One more guardrail: when evidence *conflicts* (app installed AND web table has a URL), pick the app **and tell the user what was chosen** ("Opened WhatsApp (app)"). Silence on ambiguity is what makes the current behavior feel broken.

---

## Part 2 — Where the lag comes from

The lag is not one delay; it is a **sum of fixed costs** on the happy path plus **two avoidable detours**. Stage order as it actually runs when you say "open X":

### The voice turn budget (fastest path, no model)

| # | Stage | Where | Typical cost | Notes |
|---|---|---|---|---|
| 1 | End-of-speech detection | `StreamingVoiceSession.SilenceAutoStopMs = 450` (`StreamingVoiceSession.cs:35`) | **~450 ms, every turn, fixed** | Waits for trailing silence before finalizing. |
| 2 | STT finalization | live session | 100–400 ms | Streaming partials help; the final segment still settles. |
| 3 | Local route | `CommandRouter.Route` | < 1 ms | Pure regex + dictionaries. Not the problem. |
| 4 | Confirm gate | `ActionGate.Evaluate` → `ActionPolicy.NeedsConfirmation` (`DynamicAgent.cs:932`) | 0 in "smart" mode | `Changing` risk in *every* mode is what pops the confirm window — that's the "why did it ask?" lag, not smart mode. |
| 5 | **Browser-first detour** | `TryBrowserNavigateAsync` → CDP `ConnectCore` (`BrowserAutomation.cs:490`) | **ms to 900 ms** (op timeouts: 300 ms endpoint probe, 900 ms default op in `BrowserAutomation.cs:283`) | Even for pure app opens: attempts a Chrome DevTools connection that will fail, then falls back. Normally fails in ~1 ms, but under load / half-open ports it can eat the full timeout. |
| 6 | App index lookup + launch | `AppIndex.FindBest` / `Process.Start` | 1–30 ms | Index is prewarmed at startup (`AppState.cs:286`). |
| 7 | App-ready wait | `RegisterAppReady` (`AppState.cs:4368`) | **0 (not awaited)** | Runs in background; only chained commands wait (`WaitPendingAppReadyAsync`). Good already. |
| 8 | Reply speech starts | Azure TTS first sentence | **200–500 ms** | See "TTS" below. |

So an ideal "open Brave" turn is ~450 + ~250 + ~30 + TTS ≈ **0.8–1.2 s to audible** — and that's the *floor*. Whatever you feel beyond that is items 5 or the model path.

### The model path (when the local route misses)

9. Speculative/live planner (`SpeedFlags.cs:16-19`: speculative **on**, live planner **off** by default) → fallback planner call (`AppState.cs:3294` prompt) → in the observed lag, a real LLM round-trip of **0.5–2.5 s** dominates everything else.
10. Anything sent to the brain (`_engine.SendInputText`, `AppState.cs:3095`) adds a WS hop GUI→brain, the brain's pipeline (`loop.py`), and step-by-step events back — each step is another round trip in the plan loop.

### TTS: sentence-sequential synthesis

`CloudSpeech.DrainAsync` (`CloudSpeech.cs:154`) synthesizes **one sentence at a time, awaiting each full REST response** before playing (`CloudSpeech.cs:191`, `ResponseContentRead` at `:244`). The first sentence's HTTP round-trip is on the critical path between "reply text arrived" and "first audio". The Swift side already streams PCM chunks (`Speech.swift:232`); the C# engine does not. Fallback engines (Kokoro/SystemSpeech) start faster but sound different — engine choice also reads as "lag" if the model reply is ready but the voice isn't.

### The three real lag multipliers (ranked by payoff)

1. **Browser-first resolution for app opens** (item 5). This is the same defect behind the WhatsApp bug — and it also *taxes every app open* with a doomed CDP probe. Moving app/window evidence ahead of the web path removes both the wrong destination *and* a fixed detour in one change.
2. **Fixed 450 ms endpointing + serial TTS start.** Endpoint can be adaptive (energy/VAD-driven instead of a constant), and TTS can pipeline: start synthesizing sentence 1 while the rest of the reply is still arriving, synthesize sentence N+1 while N plays (Azure supports streaming output; the Swift engine proves the pattern).
3. **Model round-trip on anything non-local.** Already mitigated by the local router + speculative planner; the remaining levers are prompt size (the planner prompt is long: `AppState.cs:3294-3304`), the decision-model lane, and keeping the routing table ahead of the planner — never the reverse.

### How to *see* the numbers yourself (already built in)

- Each finished turn records wall time in `turns.jsonl` (`ms` field, `src/freefall/turns.py`) — `freefall today` prints the recent rows ("recent (5)" section).
- `VOXCLICK_LATENCY=1` turns on stage logs (`LatencyTrace.cs:16`), producing lines like `mic-start 38ms | record 1240ms | stt 96ms | ... | browser_ready 3ms`.
- `bench --json` renders the latency scenarios (`LatencyScenarios.cs`) — CI-style, no real apps launched.
- Gap #15 in the gap analysis (publish a hardware latency table) is the honest way to compare against Line/Opensky's published numbers.

### What "fast" looks like when the above is done

~450 → adaptive ~250 ms endpoint, no CDP probe on app opens, TTS first audio under ~150 ms after reply text — the same turn goes from ~1.0 s to **~0.4–0.6 s to first audible confirmation**, with the model path unchanged but *never* entered for "open <installed app>".

---

## Summary

- **WhatsApp → web** is an ordering defect: a hardcoded site dictionary (`CommandRouter.cs:177`) is consulted before the installed-app catalog, in every open path. The lead-engineer fix is an evidence-ranked resolver (utterance intent → running window → app catalog → OS protocol handlers → learned preference → web table last), plus a correction loop into memory — no app-specific code.
- **The lag** is a fixed tax stack: 450 ms endpoint + CDP probe per open + serial Azure TTS + (when routed there) a planner round-trip. The largest single win is the same change that fixes WhatsApp: **resolve destinations from local evidence first** — it removes a wrong destination and a dead-end network detour in one move.
