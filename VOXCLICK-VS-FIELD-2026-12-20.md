# VoxClick vs the field — scorecard, work order, and the smarter upper layer

**Date:** 2026-12-20 · **Subject:** `D:\freefall\VoxClick` (ours) · **Status:** analysis only, no source changed

> **Re-check, 23:30.** Eight commits landed after this report was written (`74474cf` → `c24cc57`).
> §7 records what closed, what is still open, and one new regression found. The scorecard in §1 and
> the work order in §4 are superseded by §7 where they disagree.

**Field compared:** OpenSky 0.9.7, LINE, DeskDive, OpenSkydive-Windows, Jiwa, Hex.

**Method.** VoxClick claims were read from the tree today. Competitor claims come from the repo's
existing deep-read docs, which carry `file:line` into those repos: `VOXCLICK-GAP-ANALYSIS.md`,
`VOXCLICK-IMPROVEMENT-PLAN.md`, `VOXCLICK-BEAT-OPENSKY-LINE.md`, `VOXCLICK-BEAT-LINE.md`. The
sibling repos sit outside the working folder, so each competitor row is tagged with the doc it
came from. Rows marked **[stale]** were true when written and are disproved by the current tree;
the file that disproves them is named.

---

## 1. Scorecard — who wins each dimension

| Dimension | Winner | Margin | Evidence |
|---|---|---|---|
| Screen capture + understanding | **VoxClick** | clear | change-gated continuous capture, UIA `#N` element map, OCR click, Private single-app mode, HUD-excluded capture (`VOXCLICK-GAP-ANALYSIS.md` §3) |
| Targeting + execution modes | **VoxClick** | clear | 4 modes incl. Background without moving the pointer; LINE has no dry-run (`VOXCLICK-IMPROVEMENT-PLAN.md` §1) |
| Model support + decision lane | **VoxClick** | clear | 12+ providers, 3 realtime backends, ChatGPT-plan reuse, separate small-model decision lane (`VOXCLICK-GAP-ANALYSIS.md` §3) |
| Offline speech | **VoxClick** | clear | 4 SHA-pinned local models; LINE's self-hosted speech still `ready=False` (`VOXCLICK-IMPROVEMENT-PLAN.md` §2) |
| Safety mechanics | **VoxClick** | clear | gate on every command, approval presets, spoken yes/no, repeat guard, Esc×2, pointer tolerance (`VOXCLICK-GAP-ANALYSIS.md` §3) |
| Speed evidence | **DeskDive** (published) / VoxClick (instrumented) | narrow | VoxClick measures six clocks and renders `BENCHMARKS.md` from raw runs, but publishes no hardware-conditioned table (`BENCHMARKS.md`; `VOXCLICK-IMPROVEMENT-PLAN.md` §2) |
| Voice UX (Indic, code-mixed) | **LINE** | moderate | native-script transliteration + ambiguity flags; VoxClick has ASCII-skeleton phonetic keys and ITN (`VOXCLICK-IMPROVEMENT-PLAN.md` §3B) |
| Multi-request speech | **LINE** | slight | `_asked_for` guard + parallel opens; VoxClick splitter exists (`VOXCLICK-IMPROVEMENT-PLAN.md` §2) |
| Memory | **LINE** | moderate | bi-temporal history + local embeddings vs VoxClick SQLite FTS5/BM25 (`VOXCLICK-IMPROVEMENT-PLAN.md` §3C) |
| Tool breadth | **LINE** | moderate | 52 tools vs VoxClick ~6 tools + 7 workers (`VOXCLICK-IMPROVEMENT-PLAN.md` §2) |
| Dashboards / surfaces | **LINE** | moderate | Today / Activity / Trace / Evals web pages; VoxClick has `dashboard.py` + `today.py` + `quality.py` backends, no WinUI panels yet (`src/freefall/dashboard.py:1-14`) |
| Key UX | **LINE** | slight | Save-&-test live vs VoxClick save-then-restart (`VOXCLICK-IMPROVEMENT-PLAN.md` §2) |
| Distribution / install | **OpenSky** | clear | signed installer, notarized DMG, auto-update, start-at-login; VoxClick MSI unsigned, not one-click (`VOXCLICK-IMPROVEMENT-PLAN.md` §3D) |
| Phone companion | **LINE** | clear | LINE ships a floating-head Android app; VoxClick has a hub + a stub client (`clients/android/.../MainActivity.kt:62-77`) |
| i18n / docs reach | **OpenSky** | moderate | 74-language docs; VoxClick now has `Loc.cs` + `de.json` and `Loc.Get` in 10 GUI files, but no `.resw` and no shipped translations beyond the example |
| Tests / CI | **VoxClick** | clear | 187 `tests/test_*.py` files + eval floors; LINE has zero CI (`VOXCLICK-IMPROVEMENT-PLAN.md` §2) |
| Footprint | **DeskDive** | clear | ~17 MB single Rust binary vs Python + Rust + WinUI (`VOXCLICK-IMPROVEMENT-PLAN.md` §1) |
| Engineering health | **neither** | — | VoxClick carries a parallel C# agent loop, a duplicate provider table, and a thin CI; see §4 |

**Headline:** VoxClick already owns the control plane (capture, targeting, models, safety, offline
speech, tests). It loses the assistant plane (phone, surfaces, memory, voice breadth) and the
release plane (signed install, published numbers). Both are closable without giving up any current
lead.

---

## 2. Where VoxClick already wins

- **Model breadth + decision lane.** 12+ providers, 3 realtime backends, ChatGPT-plan reuse, and a
  separate small-model lane for routing decisions (`VOXCLICK-GAP-ANALYSIS.md` §3).
- **Capture + targeting.** Change-gated continuous capture, UIA `#N` element map, OCR click,
  Private single-app mode, HUD-proof capture (`VOXCLICK-GAP-ANALYSIS.md` §3).
- **Safety depth.** Gate on every command, approval presets, spoken yes/no, repeat guard, Esc×2
  stop, pointer tolerance (`VOXCLICK-GAP-ANALYSIS.md` §3).
- **Eval-gated CI.** Fixed corpora with per-suite floors wired into `freefall quality` / `evals`
  (`VOXCLICK-GAP-ANALYSIS.md` §3; `tests/` has 187 test files).
- **Proactivity with real stores.** Schedules with claim-before-run, commitments, recovery reports,
  `today` aggregation (`VOXCLICK-GAP-ANALYSIS.md` §3).
- **Phone hub (brain side).** Token auth, offline queue, result futures, history already
  implemented (`src/freefall/server/phone.py`; `tests/test_phone.py`).

---

## 3. Where VoxClick still loses — and what the old docs got wrong

### 3.1 Corrections to the repo's own gap docs

| Old claim | Where it was written | What the tree says today |
|---|---|---|
| "No Kotlin client exists" | `VOXCLICK-GAP-ANALYSIS.md` §2 #1 | **Stub exists.** `clients/android/app/src/main/java/com/voxclick/MainActivity.kt` is 216 lines. `loadToken()` returns `""` (62-66), `connectWebSocket` is a TODO (68-77), brain URL hardcoded `127.0.0.1` (50), port hardcoded `8765` (79-82). `MainActivity.java` duplicates it. `build.gradle.kts` pins `com.android.application` 33.0.0 and `compileSdk 33` — both stale against a current AGP line. Real gap: **stub, not wired**, not "no client". |
| "No HKCU Run anywhere" | `VOXCLICK-GAP-ANALYSIS.md` §2 #2 | **Implemented.** `clients/windows-gui/src/StartupRegistration.cs` writes `HKCU\...\Run\VoxClick` with `--background`, reads the registry back, and is removed by the MSI on uninstall. |
| "GUI strings are English-only literals" | `VOXCLICK-GAP-ANALYSIS.md` §2 #5 | **Mechanism exists and is spreading.** `clients/windows-gui/src/Loc.cs` + `Assets/Loc/de.json`; `Loc.Get`/`Loc.Format` appear in 10 GUI `.cs` files (`CommandBoxWindow`, `ConfirmWindow`, `RunHistoryWindow`, `SettingsWindow`, `TodayWindow`, …). No `.resw` — true, but "English-only" is no longer accurate. |
| "No HTTP page routes" | `VOXCLICK-GAP-ANALYSIS.md` §2 #3 | **Dashboard exists.** `src/freefall/dashboard.py` (183 lines), loopback-only, GET-only, `freefall serve --dashboard`; `tests/test_dashboard.py` present. |
| "282 dirty entries uncommitted" | `VOXCLICK-IMPROVEMENT-PLAN.md` §3E24 | **41 entries today** (`git status --porcelain`). The restructure was largely committed; the remaining tree is small enough to review in one pass. |
| "`AppState.cs` 6,868 lines" | `VOXCLICK-IMPROVEMENT-PLAN.md` §3E22 | **6,257 lines** measured today. Still a god object, but the number moved. |
| "No Android source in the repo" | `VOXCLICK-BEAT-OPENSKY-LINE.md` §3 #11 | Same as row 1: source exists, it is a stub. |

### 3.2 Gaps that still stand (verified this turn)

- **Android companion is not wired.** Token persistence, WebSocket client, pairing URL, offline
  queue, approval cards: all missing or TODO (`MainActivity.kt:62-77`).
- **Today + Quality WinUI panels are missing.** Backends exist (`today.py`, `quality.py`,
  `dashboard.py`); no WinUI consumer.
- **Trace with "correct this"** is missing; `replay`/turn logs are CLI-only.
- **Memory v2** (bi-temporal supersession + local embeddings) is missing; BM25 only.
- **Splitter hardening** (`_asked_for` guard, parallel opens, hallucinated-step evals) is missing.
- **Distribution**: unsigned MSI, no `install.ps1`, no published hardware-conditioned latency table.
- **CI is thin**: `.github/workflows/` contains only `evals.yml`; Rust and GUI targets are not
  gated.
- **Safety duplication**: `AppState.cs` runs a parallel agent loop (`RunDynamicAiAction` at
  `AppState.cs:1588,1641,3127`) with its own regex policy, never parity-tested against Python's
  `SafetyGate`. Rust↔Python parity has a known-laxer list (`clients/brain/gate/tests/pending_rust.json`).
- **Provider catalog divergence**: `src/freefall/providers.json` exists, but
  `clients/windows-gui/src/BrainLaunch.cs` still carries its own table (e.g. line 137
  `"Gemini · gemini-3.5-flash-lite" = "gemini:gemini-3.5-flash-lite"`).
- **Speed stalls** (`SPEED_PLAN_V4.md` §1): sequential command pump, 120–700 ms post-open wait,
  coarse route split, one action per model step, no browser-native control.

---

## 4. Ranked improvement list (the work order)

Effort: S ≈ half a day, M ≈ 1–3 days, L ≈ a week+.

### P0 — trust and correctness (do first)

| # | Item | Effort | Target file(s) |
|---|---|---|---|
| 1 | **Single safety gate.** C# parallel loop routes through the brain or is deleted; one shared parity corpus across Python/Rust/C#; burn down `pending_rust.json`. | M–L | `clients/windows-gui/src/AppState.cs:1588-1641`, `clients/brain/gate/tests/pending_rust.json`, `src/freefall/safety/gate.py` |
| 2 | **One provider catalog.** C# reads `providers.json`; delete the `BrainLaunch.cs` table; brain URL from the discovery file instead of hardcoded `8765`. | S–M | `clients/windows-gui/src/BrainLaunch.cs:137`, `src/freefall/providers.json` |
| 3 | **Commit or revert the remaining 41 dirty entries** as one reviewed commit; commit the in-flight features with their acceptance tests. | S | working tree |
| 4 | **Gate Rust + GUI in CI** (Windows runner), not just evals. | S | `.github/workflows/evals.yml` → add `rust.yml`, `gui.yml` |
| 5 | **Key Save & test** button (reuse `doctor --ping`); restart brain on model-only change. | S | `SettingsWindow.cs` |

### P1 — assistant plane (the "beat the market" layer)

| # | Item | Effort | Target file(s) |
|---|---|---|---|
| 6 | **Android companion wired for real**: SharedPreferences token, real WebSocket client, pairing URL from QR, offline queue, approval cards. Fix `MainActivity.java`/`.kt` duplication and the AGP/compileSdk pins. | L | `clients/android/app/src/main/java/com/voxclick/MainActivity.kt:62-82`, `clients/android/build.gradle.kts` |
| 7 | **Today + Quality panels in WinUI** over `today.py` / `quality.py`; Trace with "correct this" → learning rule. | M | `clients/windows-gui/src/TodayWindow.cs`, `QualitySettingsPage.cs`, `RunHistoryWindow.cs`; `src/freefall/dashboard.py` |
| 8 | **Memory v2**: bi-temporal supersession + optional local embeddings behind the current store interface. | L | `src/freefall/memory/` |
| 9 | **Splitter hardening**: `_asked_for` guard, parallel opens, hallucinated-step red-team evals. | M | `src/freefall/brain/multi.py`, `src/freefall/evals.py` |
| 10 | **App catalog surface** (Show apps / restore minimized) from engine `winlist`. | M | `clients/windows-gui/src/AppCatalogWindow.cs`, `clients/windows/src/winlist.rs` |

### P2 — reach and release

| # | Item | Effort | Target file(s) |
|---|---|---|---|
| 11 | **`install.ps1`** (venv + deps + brain + shortcut + launch; idempotent). | M | repo root |
| 12 | **Signed MSI** bundling the Python brain; Authenticode. | L | `clients/windows/packaging/build-msi.ps1`, `Freefall.wxs` |
| 13 | **Published latency table** (hardware, OS, rerun commands, raw runs committed). | S–M | `BENCHMARKS.md`, `benchmarks/` |
| 14 | **Indic script transliteration + ambiguity flags**; speech-model picker breadth; monthly/cron schedules. | M–L | `src/freefall/brain/lang.py`, `names.py`, `audio/local_speech.py`, `schedules.py` |
| 15 | **Finish i18n**: remaining GUI windows through `Loc.Get`; ship a second translation. | M | `clients/windows-gui/src/*.cs`, `Assets/Loc/` |

### Deliberately not copied

Electron rewrite (OpenSky/Jiwa), cloud-only speech (LINE), open-by-default servers (LINE),
Office chart editing (OpenSkydive-Windows), 74-language docs (OpenSky), multi-tenant cloud deploy.

---

## 5. The smarter upper layer

VoxClick already owns the control plane: it can see, point, click, run any model, work offline, and
prove it with tests. "Smarter than the field" is not a bigger model. It is the assistant plane
stacked on top of that control plane:

1. **It knows what you were doing.** Memory v2 (bi-temporal supersession + local embeddings) plus a
   Trace view where a wrong step becomes a persistent correction rule. LINE leads here today; this
   is the single highest-leverage steal.
2. **It meets you on the phone.** The hub is already built and tested (`server/phone.py`). Wiring
   the Android client turns a dead endpoint into a second surface with the same safety gate and
   target allow-list — something LINE's phone app does not have.
3. **It shows its work.** Today (needs-you queue, due reminders, open commitments) and Quality
   (eval scores, run evals) as WinUI panels over the existing `today.py` / `quality.py` /
   `dashboard.py` backends. The data exists; the surface does not.
4. **It is provably safe and fast.** One safety gate enforced in the brain (C# loop routed through
   it or deleted), one provider catalog, and a published hardware-conditioned latency table.

**The bet:** be the only desktop agent that is *measurably* trustworthy — every claim backed by an
eval floor, a parity fixture, or a benchmark with hardware attached. The field can copy features.
Copying a published, reproducible trust record is harder.

---

## 6. Top five, in order

1. Single safety gate + parity corpus (P0 #1).
2. One provider catalog, delete the `BrainLaunch.cs` table (P0 #2).
3. Commit the remaining 41 dirty entries and gate Rust + GUI in CI (P0 #3–4).
4. Wire the Android companion for real (P1 #6).
5. Today + Quality WinUI panels + Trace-and-correct (P1 #7).

**Scope note:** this document is analysis only. No source files were modified and nothing was
committed.

---

## 7. Re-check, 23:30 — what the eight new commits closed

Eight commits landed after §1–§6 were written (`74474cf` → `c24cc57`, 16:20–17:34 local).
The tree was re-read and the Python suite was run.

### Closed since the report

| Item | Commit | What landed |
|---|---|---|
| P0 #2 One provider catalog | `74474cf` | `ProviderCatalog.cs` reads `src/freefall/providers.json`; `BrainLaunch.cs` delegates to it (`BrainLaunch.cs:9,45-59`). The duplicated model table is gone. `BrainLaunch.cs` still holds the speech-engine list (`SpeechEngines`, line 132) — that is a speech list, not the provider table. |
| P0 #5 Key Save & test | `3ff9b81` | `KeyProbe.cs` + `SettingsWindow` test a key before saving; brain restarts on model change. |
| P0 config-ify | `8992763`, `339fb3a` | VAD/voice thresholds and planner-loop tuning moved into `Config`; prices are data with explicit unknown (`pricing.json`, `pricing.py`). |
| P1 #7 Today + Quality + Trace | `3784ec9`, `4c8ea7e` | `TodayWindow.cs` (208 lines), `QualitySettingsPage.cs` (124 lines), `BrainControl.cs` (127 lines) over the brain control channel; `RunHistoryWindow` gets "correct this" → `session.py:2930-2941` stores a `user-correction` memory; `tests/test_memory_correct.py`. |
| P1 #10 App catalog | `c24cc57` | `AppCatalog.cs` + `AppCatalogWindow.cs` + `AppCatalogTests.cs`; tray + command box entries. |
| P2 #15 i18n | working tree | `Loc.Get`/`Loc.Format` now in 10 GUI files; `de.json` has 36 keys (was 18). |
| P1 #8 Memory v2 | working tree | `memory/__init__.py` now has `superseded_by` version chain, `embeddings` table, optional embedder, conflict/proposal/quarantine paths (lines 6-13, 74, 120, 212). |

### Still open (verified this turn)

- **P0 #1 Single safety gate** — `RunDynamicAiAction` / `StartDynamicAiAction` still in
  `AppState.cs:1588,1641,1643,3127,3705`; `pending_rust.json` unchanged (4,300 bytes).
- **P0 #3 Dirty tree** — 45 entries (`git status --porcelain`), 35 files with 957 insertions /
  75 deletions uncommitted.
- **P0 #4 CI** — `.github/workflows/` still only `evals.yml`.
- **P1 #6 Android** — still a stub: `MainActivity.kt` 194 lines, `MainActivity.java` 203 lines,
  `loadToken()` returns `""` (line 65), WebSocket is a TODO (line 73), port hardcoded `8765`
  (line 80). `COMPARE-VoxClick-vs-Other.md:7` calls this a "Full Android skeleton" — it is a
  skeleton, not a working client.
- **P1 #9 Splitter hardening** — no `_asked_for` or parallel-opens guard in `brain/multi.py`.
- **P2 #11 `install.ps1`** — absent; only `package-portable.ps1` at the root.
- **P2 #13 Published latency table** — `BENCHMARKS.md` still renders raw runs only; no
  hardware-conditioned table.

### New regression found this turn

**`tests/test_dashboard.py::test_a_torn_run_log_does_not_hide_the_rest` fails in the suite.**
It passes alone; it fails when `test_approvals_read_only_the_decision_events` runs first.
Cause: `approvals()` caches results in module globals `_APPROVALS_CACHE` /
`_APPROVALS_CACHE_TIME` (`src/freefall/dashboard.py:40-42,60-62,82-83`) with a 120 s TTL and no
`cfg` key, so the first test's rows are returned for the second test's `tmp_path` config.
The same pattern is on `turns()` (`:37-39,89-97`). Fix: key the cache by `cfg.runs_dir` (or
`cfg.data_dir`) and reset it on a new path; add a test that two configs do not share rows.
The rest of the Python suite is green: `pytest tests -q --ignore=tests/test_dashboard.py`
passes (187 test files, 0 failures).

### Revised top five

1. Fix the `approvals()` / `turns()` cache keying bug and get the suite fully green (new).
2. Single safety gate + parity corpus (still open, P0 #1).
3. Commit the 45 dirty entries and gate Rust + GUI in CI (still open, P0 #3–4).
4. Wire the Android companion for real (still open, P1 #6).
5. Splitter hardening + `install.ps1` (still open, P1 #9 / P2 #11).

**Note on the GUI:** `dotnet` is not installed on this machine, so the C# commits
(`ProviderCatalog`, `BrainControl`, `TodayWindow`, `QualitySettingsPage`, `AppCatalog`) were
not compiled here. They need `dotnet build` / `dotnet test` on a machine with the .NET SDK.

**Rust:** `cargo test --manifest-path clients\Cargo.toml -p freefall-windows` is green:
57 unit + 1 `brain_platform` + 4 `e2e_windows` = 62 passed, 0 failed, exit 0.
