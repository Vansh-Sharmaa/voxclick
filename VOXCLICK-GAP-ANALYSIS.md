# VoxClick vs the Field — Gap Analysis

**Date:** 2026-12-20 · **Subject:** `D:\freefall\VoxClick` (ours)
**Field compared:** Line, Opensky, OpenSkydive-Windows, DeskDive, Jiwa, Hex (all under `D:\freefall\`)
**Method:** every claim below was verified against code in the listed files, not against READMEs or the older `COMPARISON-REPORT.md` (that report has stale rows; this file supersedes it for §1–§3).

---

## 1. What we have improved so far (built and verified)

| Area | What works today | Where |
| --- | --- | --- |
| Routing | routines → shortcuts → memory intents → schedules → toolbelt → instant → compound → planner; safety gate per command | `src/freefall/brain/loop.py` |
| Voice | wake gate (single owner), push-to-talk, streaming live sessions, barge-in on wake, spoken yes/no approvals, wrong-script reply rewrite | `clients/windows-gui/src/AppState.cs`, `brain/loop.py` `_check_reply_language` |
| TTS | Azure script-matched voices (hi/bn/te/mr/…), Kokoro, SystemSpeech; Mac picks voice by reply script | `CloudSpeech.cs`, `app/Sources/FreefallClient/Speech.swift` |
| Languages | language lock (en/hi), Indic numbers/ITN, phonetic name matching | `brain/lang.py`, `brain/numbers.py`, `brain/names.py` |
| Screen work | continuous change-gated capture, UIA `#N` elements, OCR click, Private single-app mode, HUD excluded from capture | `AppState.cs`, `LocalOcr.cs`, `WinUICompat.cs` |
| Execution | 4 modes; Background clicks without moving the pointer; window choreography (slots, multi-monitor, move-and-swap) | `AppState.cs`, `WindowLayout.cs`, `AppIndex.cs` |
| Memory | SQLite memory, commitments, two-speed context, app notes | `memory/`, `app_notes.py` |
| Proactivity | schedules (reminder/task) with claim-before-run, recurring, spoken due items | `schedules.py`, `brain/loop.py` |
| Reliability | run journal + restart recovery card, `turns.jsonl`, hang watchdog, repeat guard on confirms | `tasks/recovery.py`, `turns.py`, `server/dispatch.py` |
| Quality gates | 10 eval suites at 100% floors (127 cases) + `freefall evals` / `quality` / `today` read pages | `evals.py`, `quality.py`, `today.py` |
| Extensibility | MCP server (stdio/HTTP/token), brain WS protocol, CLI, agent skill, `mcp --print-config`, workflows | `mcp/`, `workflows.py`, `cli.py` |
| Phone | brain-side phone hub: pair token, polling, offline queue, result futures, history, `/phone/session` WS | `server/phone.py` |
| Models | 12+ providers, 3 realtime backends, decision-model lane, ChatGPT-plan reuse, local Ollama/LM Studio | `providers/`, `decide/` |
| Updates | updater verifies manifest + installer SHA-256 before keeping a file | `UpdateService.cs` |

---

## 2. Where we are still behind (verified gaps, ranked)

Effort: S ≈ half a day, M ≈ 1–3 days, L ≈ a week+.

### P0 — biggest visible gaps

| # | Gap | Evidence in our tree | Source app | Effort |
| --- | --- | --- | --- | --- |
| 1 | **Android companion app.** Brain side is ready (`/phone/pair`, `/phone/poll`, `/phone/command`, `/phone/result`, `/phone/history`, `/phone/session` WS) but no Kotlin client exists. Line ships a floating-head app sharing one agent + memory via QR pairing. | no `*.kt`/`build.gradle` under `clients/` | Line | L |
| 2 | **Start at login (Windows).** No `HKCU\...\Run` or `StartupTask` anywhere; the tray toggle only auto-starts the brain, not the app. | no hits in `clients/windows-gui/src` | Opensky | S |
| 3 | **Web dashboard.** `today` / `quality` shapes exist but are only CLI/Session. Line and Jiwa both give a browser surface (Today / Activity / Trace). | `src/freefall/server/` has no HTTP page routes | Line, Jiwa | M |
| 4 | **Meeting / long-form transcription + searchable history.** Dictation mode exists; there is no meeting capture, speaker note, or searchable transcript store like Hex's. | no meeting module under `src/freefall/` | Hex | L |
| 5 | **UI i18n resources.** Brain languages are done; GUI strings are English-only (no `.resw`, no `.strings`). Opensky ships UI en/ko/zh + 74-language docs. | no resource files under `clients/` | Opensky | M |

### P1 — safety + targeting polish (cheap, high trust value)

| # | Gap | Our status | Source app | Effort |
| --- | --- | --- | --- | --- |
| 6 | **Destination-bound approval.** Confirmation names the action but is not bound to the exact rect/OCR label; if the UI moved since planning, we do not refuse before clicking. | confirm gate exists (`WireGate.ask`), no target re-check | Jiwa `controls/guard.js`, DeskDive `control/gate.rs::recheck` | S–M |
| 7 | **Physical takeover deadband.** Esc×2 and "takeover" text exist, but a real mouse/keys grab mid-run does not pause execution automatically. | `AppState.cs` mentions takeover only for stop wording | DeskDive `control/owner.rs` | S |
| 8 | **Stale-frame fencing.** No `observation_id`/`scene_revision` envelope: steps act on whatever frame the plan saw, not on a re-validated scene. | not present | DeskDive `control/mod.rs` | M |
| 9 | **Recent-action journal in prompts.** Plan prompts do not carry "last N actions in the last 30 min"; recovery state is only read after a crash. | `RunJournal` exists, not injected | Jiwa `journal.js` | S |
| 10 | **App catalog surface.** Engine `winlist.rs` exists; no "Show apps / Store apps / restore minimized" command surface. | partial | OpenSkydive-Win | M |
| 11 | **Speech-model picker breadth.** 4 SHA-pinned models; Hex offers 7+. | `local_speech.py` | Hex | M |
| 12 | **Local zero-model fallback ladder.** Local-only mode exists; no explicit "OS predicate → visual verify" ladder deciding when to skip the model. | partial (`local_mode.py`) | DeskDive, OpenSkydive | M |

### P2 — release engineering + reach

| # | Gap | Our status | Source app | Effort |
| --- | --- | --- | --- | --- |
| 13 | Single-download MSI bundling the Python brain (python-build-standalone) | scaffolded behind `FREEFALL_PY_URL`/`SHA256` | Opensky/DeskDive | L |
| 14 | Authenticode signing + Mac notarization | unsigned | Opensky/Hex | release task |
| 15 | Hardware-conditioned latency table published from `bench --json` runs | `BENCHMARKS.md` renders raw runs only | DeskDive/Opensky | S–M |
| 16 | Office chart editing by voice | absent | OpenSkydive-Win | skip (niche) |
| 17 | Vertical finance tools (Groww-style) | absent | Line | optional |

---

## 3. What we already do better than every app in the field

- **Model breadth + decision lane** — 12+ providers, 3 realtime backends, ChatGPT-plan reuse; nobody else has a separate small-model lane for routing decisions.
- **Capture + targeting** — change-gated continuous capture, UIA `#N` element map, OCR click, private-app mode, HUD-proof capture; DeskDive is the only close rival and its binary is CLI-first.
- **Safety depth** — safety gate on every command, approval presets, spoken yes/no, repeat guard, Esc×2 stop, pointer tolerance; we combine local + voice confirmation which Jiwa explicitly refuses (voice cannot approve) and DeskDive lacks (CLI accept only).
- **Eval-gated CI** — fixed corpora with per-suite floors wired into `freefall quality` / `evals`; Line has corpora but no floor gate, and no other app publishes reproducible pass rates.
- **Proactivity with real stores** — schedules claim-before-run, commitments, recovery reports, `today` aggregation; Opensky/DeskDive/Jiwa have none.
- **Phone hub (brain side)** — token auth, offline queue, result futures, history already implemented; Line's equivalent ships without a PC access token.

---

## 4. Fix order (agreed next work)

1. **Start at login** (`StartupRegistration.cs`: HKCU Run → relaunch minimized; honest toggle; cleared on uninstall) — S.
2. **Destination-bound approval + takeover deadband** — bind confirm to the target rect/label, re-check before acting, pause on real user input — S–M.
3. **Web dashboard (read-only)** — serve `today`, `quality`, recent turns and pending confirms as one page from the brain's HTTP port — M.
4. **Recent-action journal into prompts** — last N actions with outcomes, 30-min window — S.
5. **Android companion v1** — QR from `/phone/pair`, foreground service, open-app/share/notification, offline queue — L (start after 1–4).
6. **UI i18n + meeting transcription** — resource files first, then Hex-style meeting capture — M/L.
7. Release engineering (MSI bundle, signing, latency table) before wide distribution.

Rule: every item lands with tests in `tests/` (and the GUI test project where it touches C#), and no item may regress the eval floors.

---

## 5. Evidence index

- VoxClick: `src/freefall/{evals,quality,today,schedules,workflows,local_mode,dictation}.py`, `src/freefall/server/{phone,session,dispatch}.py`, `clients/windows-gui/src/{AppState,RegionPickerWindow,UpdateService,LocalOcr,WindowLayout}.cs`, `app/Sources/FreefallClient/Speech.swift`, `tests/` (190 files), `python -m freefall.cli evals` → 127/127.
- Line: `backend/app/voice.py` (Sarvam mixed Indic), `chain.py` wake, `supervisor.py` role graph, `approvals.py`, `policy.py`, `devices.py`/`pair.py`, `backend/eval/`.
- Opensky: `app/realtime.js` (barge-in, 266 ms scroll), `app/i18n.js` + `docs/languages/` (150 locales), `app/controls/review.js` (pixel diff), signed installers.
- OpenSkydive-Windows: `src/Session.cs` (local UIA + SAPI), `OfficeFlow.cs`, `ReferenceImage.cs`, `AppFlow.cs`.
- DeskDive: `control/gate.rs` (readback + repeat guard), `control/owner.rs` (deadband, Esc×2), `models/verify/` ladder, `bench/`.
- Hex: `src/dictation.rs` (PTT/tap, pre-roll), `src/meeting/{detection,radar,watcher}.rs`, `updater.rs` (signed staged update), `history.rs`.
- Jiwa: `app/wake.ps1` (local Windows wake), `app/hinglish.js`, `controls/guard.js` (target check), `pointing.js` (label→box→center), `journal.js`.
