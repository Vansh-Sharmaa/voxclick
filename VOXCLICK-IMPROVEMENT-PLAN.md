# VoxClick — Senior Improvement Plan (beat the whole field)

**Date:** 2026-12-20 · **Role:** senior / lead engineer, lead AI engineer
**Inputs:** fresh audits today of VoxClick (code + full test suite green), Line (`D:\freefall\line`, all 15 concept areas), and the Dec-19 field report on the sibling repos (`D:\freefall\COMPARISON-REPORT.md` — siblings unchanged since: DeskDive/OpenSkydive/opensky 2026-12-17, hex 12-18, jiwa/line 12-19).
**Companion docs:** `VOXCLICK-VS-LINE.md` (head-to-head, rewritten today), `D:\freefall\COMPARISON-REPORT.md` (field report), `VOXCLICK-BEAT-LINE.md` (strategy).

---

## 1. The field, in one line each

| App | What it is | Best-in-class at | Fatal weakness |
|---|---|---|---|
| **VoxClick** (ours) | Python brain + Rust engine + WinUI 3, "talk or type, it clicks" | Screen control depth, model freedom, offline speech, safety mechanics, measurement, test scale | Surfaces unfinished (no phone app, no Today/Quality GUI), distribution unsigned, engineering duplication (see §3E) |
| **Line** | FastAPI harness + React web + PC bar + Kotlin Android | Device graph (phone as peer), Indic voice, memory depth, tool breadth (52), dashboards, Save-&-test keys | Cloud-only speech, no dry-run, **no CI**, open-by-default local auth, 7–8 s live voice |
| **DeskDive** | Single ~17 MB Rust binary | Footprint, published benchmarks (hardware-conditioned), HUD-excluded capture, Esc×2 10.74 ms stop-ack, licensing hygiene | CLI/HUD-first UX, unsigned, macOS/Windows less lived-in |
| **Opensky** | Electron, 3 platforms | Distribution (signed installer, notarized DMG, auto-update, start-at-login), 74-language docs, parameterized workflows, gamepad tolerance | Electron weight, cloud-centric defaults |
| **OpenSkydive-Windows** | .NET 4.8 portable, Windows-only | Zero-model local mode (UIA + desktop speech, no screenshot/key/network), region crop, reference image, Office chart editing, app catalog | Every-click approval friction, unsigned, Windows-only |
| **Jiwa** | Electron, Hinglish voice-first | Hinglish UX ("YouTube kholo…"), natural-curve pointer with retry, mid-task follow-up queue, hands-free speed | Acts without asking by default, optional telemetry, small docs |
| **Hex** (adjacent) | Rust dictation app | Speech-model picker breadth (7+ models + custom GGUF), per-app Output pipeline, vocabulary, searchable history | Dictation only — not a screen agent |

**Senior takeaway:** nobody wins everything. VoxClick already owns the *control plane* (see, point, click, any model, offline, measurable). The field's remaining points are all in the *assistant plane* (phone, dashboards, memory depth, install) and *engineering hygiene* (duplication, distribution). Both are closable without surrendering any current lead.

---

## 2. Dimension winners (updated 2026-12-20)

| Dimension | Winner | Note vs Dec-19 |
|---|---|---|
| Screen capture/understanding | **VoxClick** | Unchanged |
| Targeting/execution + modes | **VoxClick** | Unchanged (Line still has no dry-run) |
| Model support | **VoxClick** | Unchanged |
| Offline speech | **VoxClick** | Line's self-hosted speech still `ready=False` |
| Wake word | **VoxClick** | OS listener vs Line's post-STT filter |
| Safety mechanics | **VoxClick** | Target allow-list now at parity; Line auth still open-by-default |
| Speed evidence | **DeskDive** (published table) / VoxClick (instrumentation) | VoxClick measures best, publishes least |
| Indic voice UX | **Line** | VoxClick ITN/names landed; Line still ahead on native scripts + ambiguity flags |
| Multi-request speech | **Line** (slightly) | VoxClick splitter exists; Line's `_asked_for` guard + parallel opens ahead |
| Memory | **Line** | Bi-temporal history + local embeddings vs VoxClick FTS5/BM25 |
| Tool breadth | **Line** | 52 tools + Groww finance vs VoxClick ~6 tools + 7 workers |
| Dashboards | **Line** | Today/Activity/Trace/Evals web pages; VoxClick backends exist, GUI doesn't |
| Key UX | **Line** | Save-&-test live vs VoxClick save-then-restart, no test |
| Distribution/install | **Opensky** (signed) / **Line** (install.ps1) | VoxClick MSI scaffold unsigned, not one-click |
| Phone companion | **Line** | VoxClick hub+bridge only, no client |
| i18n/docs reach | **Opensky** (74 langs) | VoxClick `.resw` count: 0 |
| Tests/CI | **VoxClick** | 185 test files + evals CI; Line has 182 functions, zero CI |
| Footprint | **DeskDive** (~17 MB) | VoxClick is Python+Rust+WinUI — will never win this; stops mattering if install is one-click |

---

## 3. What VoxClick is lacking — verified today

### A. Product surfaces (Line's lead)
1. **Android client — missing.** Hub (`server/phone.py`) + PC bridge (`AndroidBridge.cs`) + pairing exist; zero Kotlin in repo. Commands queue forever with no consumer. *Severity: highest — it's Line's headline.*
2. **Today + Quality GUI panels — missing.** Backends exist (`today.py`, `quality.py` — both still **untracked**), CLIs work, zero GUI consumers. Line's Today ("Needs you" queue) is what makes an assistant feel owned.
3. **Trace with correction — missing.** Line's Trace lets you flag a step and save a correction as a persistent user-model rule. VoxClick has `replay`/turn logs in CLI only.
4. **Web dashboard — missing** (lower priority; native GUI is our surface bet — see §6).

### B. Voice & language (Line/Jiwa/Hex leads)
5. **Indic script breadth.** Our phonetic key is ASCII-skeleton; Line transliterates Telugu/Devanagari/Tamil/Kannada/Malayalam/Bengali. No ambiguity flags ("kal" resolved silently here).
6. **Hinglish mixed-sentence UX** (Jiwa): language lock exists; code-mixed wake/replies as a first-class mode doesn't.
7. **Speech-model picker breadth** (Hex): we pin 4 SHA-checked models (correct security posture, narrow menu). Hex offers 7+ incl. custom GGUF.
8. **Per-app Output pipeline** (Hex dictation): vocabulary + history exist; per-app replacement/cleanup steps don't.

### C. Assistant depth (Line lead)
9. **Memory v2.** No bi-temporal supersession history, no local embeddings (BM25 only). Line: full fact history + RRF fusion + attention queue.
10. **Multi-splitter hardening.** No `_asked_for`-style hallucination guard, no documented parallel-opens semantics audit.
11. **Finance vertical.** None (Line: Groww, off-by-default, ₹25k cap, approval-gated). Optional — see §6.
12. **Schedules:** no monthly/cron repeats (Line is equally limited — a differentiator opportunity, not parity).

### D. Distribution (Opensky/DeskDive leads)
13. **Unsigned, not one-click.** MSI scaffold needs manual Python URL/hash; no `install.ps1`; source build needs Python + Rust toolchains.
14. **Start-at-login** — `StartupRegistration.cs` exists but **untracked/unverified**; needs commit + sign-out/in acceptance test.
15. **Auto-update scheduling** — updater wired; daily-check firing unverified.
16. **Region crop + reference image** — `RegionPickerWindow.cs` exists untracked; needs wiring verification (OpenSkydive-Win has this shipped).
17. **App catalog surface** (Show apps / Store apps / restore minimized) — engine `winlist` exists, no GUI surface.
18. **Published latency table** — `bench --json` + six clocks exist; no hardware-conditioned public table (DeskDive/Opensky publish theirs).

### E. Engineering health (our own debt — senior priority)
19. **🔴 Safety duplication + bypass.** The stated invariant is "the brain owns every safety-critical decision," but the C# GUI runs a *parallel agent loop* (`AppState.cs`, 6,842 lines, `RunDynamicAiAction`) calling models directly with its own weaker regex policy, never parity-tested against Python's `SafetyGate`. Safety logic now lives in Python + Rust + C#. Rust↔Python parity has a known-laxer list (`pending_rust.json`). *This is the single largest correctness risk in the repo.*
20. **🔴 Provider catalog divergence.** `providers.json` is now the single source for Python, but C# `BrainLaunch.cs` carries its own table that has *already drifted* (GUI Gemini Live → `gemini-2.5-flash-live` vs catalog `gemini-4-live`; OpenRouter default differs; `ws://127.0.0.1:8765` hardcoded 5× instead of the brain discovery file).
21. **Hardcoded values everywhere else** (today's audit): ~40 call-site timeouts, VAD/voice thresholds, safety wordlists + all prompts as code, prices baked with a 2026-12-14 date (unknown model = silently ₹0), model-name fallbacks scattered across providers/deciders/live. Config core (`config.py`) is good; the edges bypass it.
22. **God objects.** `AppState.cs` 6,842 lines, `server/session.py` ~2,900, `brain/loop.py` ~2,300. Every change is a regression lottery.
23. **Naming/path drift.** `freefall` vs `VoxClick` identifiers, env vars, and paths (`~/.freefall` vs `~/.voxclick`); `identity.py` exists but is dead code — modules reinvent paths.
24. **Uncommitted restructure.** 282 dirty entries (244 deletions: Swift app, Linux client, docs, assets). Tree is neither old nor new product; bisect/revert impossible until committed as a reviewed unit.
25. **CI thinness.** Only `evals.yml` runs in GitHub; Rust and GUI targets exist in the Makefile but aren't gated in-tree. Brain WS is loopback-trusted with no auth (any local process can drive it).

---

## 4. Steal-list per sibling (mechanisms, not code)

| Source | Steal | Why / where it lands |
|---|---|---|
| **Line** | Android companion (bubble, phone-hands, QR pairing, offline queue) | §3A1 — client against existing hub |
| **Line** | Today "Needs you" queue + Trace flag-and-correct | §3A2/A3 — GUI panels over existing backends |
| **Line** | Save-&-test keys, live apply | §3A/B — Settings > Models buttons |
| **Line** | `_asked_for` guard + parallel opens in splitter | §3C10 — `brain/multi.py` hardening |
| **Line** | Bi-temporal memory + local embeddings | §3C9 — memory v2 |
| **Line** | Silence-cancels approval primitive | Future approval UX polish (ours: countdown exists) |
| **DeskDive** | Hardware-conditioned public benchmark table + rerun commands | §3D18 — publish from existing bench |
| **DeskDive** | HUD-excluded capture verification | ✅ already done (`WinUICompat.cs`) — keep, publish the proof |
| **DeskDive** | Licensing hygiene (NOTICE, THIRD_PARTY_LICENSES, signing policy) | Repo hygiene sprint |
| **Opensky** | Signed installer + auto-update ask-before-restart + start-at-login | §3D13–15 — release engineering |
| **Opensky** | Parameterized saved workflows ("ask me each time") | ✅ workflows exist — surface parameterization in GUI |
| **Opensky** | Multilingual instant commands + `.resw` i18n | §3B6/D — lower priority for IN-first audience |
| **OpenSkydive-Win** | Region crop Ctrl+R + reference image (first frame only) | §3D16 — finish untracked picker |
| **OpenSkydive-Win** | Zero-model local mode (UIA + OS speech, no screenshot) | ✅ `local_mode.py` exists — surface it in onboarding |
| **OpenSkydive-Win** | App catalog (Show apps/Store/restore) | §3D17 |
| **Jiwa** | Hinglish voice-first mode, mid-task follow-up queue | §3B6; queue exists partially — verify |
| **Jiwa** | Natural-curve pointer landing mid-control + retry-on-miss | Drive-mode polish |
| **Hex** | Speech picker breadth (data-catalog driven, keep SHA pins) | §3B7 |
| **Hex** | Per-app Output pipeline for dictation | §3B8 |

---

## 5. Execution plan (sprints, ranked by value × risk)

### Sprint A — Stabilize & unify (days, S–M each) 🔴
1. **Commit or revert the restructure** (282 entries) as one reviewed commit; update README/protocol docs to match. Unblocks everything.
2. **Commit the untracked in-flight features:** `today.py`, `quality.py`, `StartupRegistration.cs`, `RegionPickerWindow.cs` (+ tests). Verify each with its acceptance test.
3. **Kill the provider-table divergence:** C# reads `providers.json` (link/copy at build), deletes `BrainLaunch.cs` table; GUI brain URL from discovery file, no more 5× `8765` literals. Acceptance: GUI Gemini Live default == catalog default.
4. **Key Save & test** button (reuse `doctor --ping`); restart brain on model-only change. Acceptance: bad key refused in-app with plain words.
5. **Config-ify the top hardcoded clusters:** provider/decider/browser timeouts, VAD thresholds, prices → dated JSON (unknown = "unknown", never 0). Acceptance: no timeout literals outside `config.py` defaults in providers/deciders.

### Sprint B — Surfaces (week(s), M each)
6. **Today panel** in WinUI (next up, due reminders, open commitments, pending facts, recent runs) over `today.py`.
7. **Quality page** (read-only eval scores + Run evals) over the `quality` op; make daily auto-update actually schedule.
8. **Trace in GUI:** activity feed entries expandable with timings; "correct this" → memory/shortcut learning rule.
9. **App catalog surface** (Show apps / restore minimized) from engine `winlist`.

### Sprint C — Moats (weeks, L each)
10. **Android companion v1** against the existing hub (pairing, bubble, hold-to-talk, approval cards, offline queue). *Bigger than Line's: ships against our safety gate + targets allow-list.*
11. **Memory v2:** bi-temporal supersession + optional local embeddings behind current MemoryStore interface.
12. **Splitter hardening:** `_asked_for` guard, parallel-opens/serial-actions, hallucinated-step red-team evals at 100% floor.
13. **Indic scripts:** native-script transliteration in phonetic key; ambiguity flags propagated to planner.

### Sprint D — Distribution (release-eng, M–L)
14. **`install.ps1`** (venv + deps + brain + shortcut + launch; idempotent like Line's).
15. **Signed MSI** (Authenticode) bundling Python brain (python-build-standalone); notarization only if macOS returns.
16. **Published latency table** (DeskDive-style: hardware, OS, rerun commands, raw runs committed).

### Sprint E — Depth & polish (as demanded)
17. Speech picker: models as signed data catalog (keep pins); per-app Output pipeline.
18. Finance read-mostly vertical — only off-by-default, capped, approval-gated; else skip.
19. `.resw` i18n for GUI strings; monthly/cron schedule repeats (differentiator).

### Engineering track (parallel, continuous) 🔴
20. **One safety gate.** Brain is the only enforcing side: C# parallel loop either routes through the brain or is deleted; generate Python/Rust/C# gate fixtures from one shared corpus; burn down `pending_rust.json`.
21. **Split the god objects** (`AppState.cs` → agent loop / engine client / confirmation queue modules; likewise `session.py`).
22. **Cross-language correlation IDs** (C# → Rust → Python → model) joining the three latency traces into the six-clock model.
23. **Finish the rename:** one identity (`identity.py` actually used), retire `freefall` identifiers or alias them deliberately; path/env consolidation.
24. **Gate Rust + GUI in CI** (Windows runner), not just evals.

---

## 6. Deliberately skip / do-not-copy

- **Electron rewrite** (Opensky/Jiwa) — native WinUI 3 + Rust is a footprint/auditability advantage.
- **Cloud-only speech** (Line) and **hands-free-no-asking default** (Jiwa) — both regress VoxClick leads.
- **Open-by-default servers** (Line: empty token = open, `0.0.0.0`, wildcard CORS) — keep loopback + tokens.
- **`uvx` subprocess screen layer** (Line) — our engine is deeper and owned.
- **Office chart editing** (OpenSkydive-Win) — niche, high-maintenance COM surface.
- **Multi-tenant accounts / cloud deploy** (Line roadmap) — stay local-first.
- **Per-user anything in the cloud**, **broker orders without the triple lock** (off + capped + approved).
- **74-language docs** — i18n the *product* where users are (en/hi/te…), not the manual into 74 locales.

## 7. Principles for every sprint

1. **Brain owns safety.** No second policy in any client; parity fixtures prove it.
2. **Data over code for anything that changes:** models, prices, prompts, wordlists, timeouts → versioned data + config.
3. **Local-first, offline-capable.** Every cloud feature needs an offline path or an explicit, honest degradation.
4. **Measured or it didn't happen:** evals floor stays 100%, bench numbers publish with hardware, claims match code counts (generate them).
5. **No silent fallbacks:** unknown price, ambiguous name, missing client — say so in plain words.

## 8. First five tasks (ready to execute)

- [ ] Sprint A1: commit/revert restructure + docs sync
- [ ] Sprint A2: commit `today.py`/`quality.py`/`StartupRegistration.cs`/`RegionPickerWindow.cs` with tests green
- [ ] Sprint A3: C# consumes `providers.json`; kill `BrainLaunch.cs` duplicate table
- [ ] Sprint A4: Save-&-test key button + model-change restart
- [ ] Engineering 20 (design doc first): single-safety-gate unification plan with shared parity corpus

*All sibling mechanisms referenced are MIT-licensed; re-implement the ideas, don't copy code.*
