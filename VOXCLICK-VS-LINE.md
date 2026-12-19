# VoxClick vs Line — Analysis, Shared Strengths, and What to Add Next

**Date:** 2026-12-19 (refreshed after Sprint 4)
**Compared:** `D:\freefall\VoxClick` (ours) vs `D:\freefall\line` (PHANTOMNYT/line hackathon build)
**Method:** static read of both repos — module trees, line counts, key files. Neither app was run.

---

## 1. Short answer

- **VoxClick is a screen-control agent.** It sees the screen and acts inside any app with any model. Strengths: screen understanding (UIA + OCR), offline speech, provider breadth, safety modes, speed instrumentation, test depth.
- **Line is a personal-assistant harness.** One agent whose peers are your devices (PC bar + web + Android phone). Strengths: device graph (phone as equal peer), Indic voice polish, multi-request rewriting, Today/Evals dashboards, in-app key testing.
- **Both share the same good DNA:** no-model fast path (~1 ms), approvals enforced in code with silence-cancels, memory with citations, scheduled tasks, restart recovery, learned shortcuts, untrusted-data fencing.
- **Sprint 4 already closed big gaps:** the phone hub, LAN listener, browser worker, evals, watchdog and turn log now exist in VoxClick (uncommitted). The remaining gaps are narrower and mostly about *surface polish* and *Indic voice*.

---

## 2. Snapshot (verified today)

| | **VoxClick** | **Line** |
|---|---|---|
| Pitch | "Talk or type, it clicks" — open-source Skydive alternative | "Say it, your PC does it" — Skydive-style voice agent, Windows + Android |
| Stack | Python brain (`src/freefall/`, 113 modules), Rust engine (`clients/windows`), WinUI 3 GUI (130 files), Swift macOS app, Linux client | Python FastAPI backend (~14.7k LOC), React/Vite web, pywebview PC bar, Kotlin Android app (~4.2k LOC), LiveKit |
| Code size | 791 tracked files, 187 Python test files, 34 C# test files | 299 tracked files, 153 backend tests + eval corpora |
| Surfaces | WinUI tray app, macOS menu bar, CLI, MCP server | Web pages (Talk/Today/You/Activity/Trace/Evals), PC bar, Android floating bubble |
| Models | 14+ providers, 3 realtime backends, local models (Ollama/vLLM/LM Studio), on-device STT/TTS | OpenAI default, Bedrock, any OpenAI-compatible; speech only Sarvam/OpenAI (cloud) |
| Offline | Yes — Parakeet/Canary/Whisper STT, Kokoro TTS, local OCR, local planner | No — LLM and speech need cloud; memory is local |
| Git state | `436da25` + Sprint 4 working tree (phone hub, browser, evals, watchdog, turns uncommitted) | Clean hackathon snapshot |

---

## 3. What is very good in both apps (protect these)

| Strength | VoxClick | Line |
|---|---|---|
| No-model fast path | `instant.py` (915 lines): scroll/tab/zoom/open/type, chain splitting, partial mixed routing | `instant.py` + `tile_intent.py` + `chain.py`: same plus window tiling intents |
| Approvals in code, not in the model | `safety/gate.py` (838 lines) + presets smart/every/never + spoken yes/no + Esc×2 | `approvals.py` futures resolved only by user tap; silence cancels |
| Memory with citations | `memory/__init__.py` (1015 lines): facts/entities/commitments/profile/conflicts, FTS5/BM25, quarantine, abstain | SQLite + knowledge graph + user model, two-speed consolidation, cited answers |
| Scheduled tasks | `schedules.py`: reminder vs task kinds, weekdays, claim-before-run, missed-run notice | Same design (`schedules.py` 210 lines) |
| Restart recovery | `tasks/recovery.py` + run journal; replays safe steps once, never side effects | `recover.py`; same rule |
| Learned shortcuts | `shortcuts.py`: whole-sentence templates + use counts | Same idea, learned from confident model decisions |
| Untrusted-data fence | Fenced tool output, quarantined memory proposals, approval-gated sends | `policy.py`: untrusted text fills a body, never picks recipient/URL/payee |
| Wake + push-to-talk | `WakeWordListener.cs`, brain wake gate, utterance quality gates | "Hey Line/Friday" wake, mic auto-off when quiet |
| Language lock | `brain/lang.py`: two-way lock, pinned re-read, reply correction | `lang.py`: lock for mixed Telugu/Hindi/English |
| Live step feed | Feed v2, brand icons (`StepVisuals.cs`), per-step timings, inline approval card | Logos + brand colours across web/bar/phone |
| Window control | `WindowTiling.cs` + `WindowLayout.cs`: quarters, swap, multi-monitor, focus-existing | `windows_layout.py` + `tile_intent.py`: quarters + same-site reuse |
| Local-first, MIT, no telemetry | Keys in Credential Manager; tokens on loopback binds | Keys in `.env`/`keys.json`; data on your machine |

---

## 4. Where VoxClick leads (do not trade away)

| Area | VoxClick | Line |
|---|---|---|
| Screen understanding | Change-gated capture, UIA `#N` elements, OCR click, Background mode (pointer never moves), Guide drawings, Private single-app capture | Windows-MCP + one-shot screenshot look-and-click; no plan-act-observe loop |
| User control modes | Dry-run / Background / Drive / Guide + pointer tolerance + mouse takeover | No dry-run or background mode |
| Model freedom | 14+ adapters, Gemini Live / OpenAI Realtime / Computer Use, ChatGPT-plan via Codex, local models | OpenAI-family only effectively |
| Offline capability | On-device STT/TTS/OCR today | None; cloud speech required |
| Speed engineering | Line-by-line streaming, decision lane, six clocks, `replay`, `bench`, speculative planner | Rules path fast; docs report 7–8 s voice round trip |
| Safety depth | Esc×2 everywhere, approval presets, spoken approvals, private mode | Approval gate good; no dry-run; PC token listed as unfinished in their own docs |
| Extensibility | MCP **server** (stdio + HTTP token), brain WebSocket, `doctor`, agent-install skill | MCP tools served only to its own agent |
| Platforms | Windows + macOS + Linux preview | Windows + Android |
| Test depth | ~3× the test suite of Line (Python + C# + Rust) | 153 tests + eval results |

---

## 5. Where Line still leads (verified gaps in VoxClick today)

| Gap | Line has | VoxClick today |
|---|---|---|
| **Android companion** | Full Kotlin app (`android/`, 4.2k LOC): floating bubble service, hold-to-talk, phone-hands via accessibility, notifications, offline queue, QR pairing (`pair.py`, `devices.py`) | Brain hub (`server/phone.py`, 538 lines) + PC forwarder (`AndroidBridge.cs`). **No `android/` directory in the repo** — the hub has nothing to pair with yet |
| **Indic voice polish** | `indic_itn.py` (267): spoken money/dates/units → digits; `names.py` (157): phonetic contact matching; `recent_names.py` repair list | `brain/numbers.py` (172) covers basic numbers/times only. No phonetic names, no money/date ITN |
| **Multi-request rewriter** | `multi.py` (236): one fast model call splits "open YouTube, open GitHub and calculator, then 35×44" into ordered commands; opens parallel, screen actions serial | Chain splitting for *known* commands + opt-in typed plans; no always-on rewriter for open-ended mixed speech |
| **Target allow-list** | `policy.py` (68): every email/phone/URL target must be a known contact or user-typed | Untrusted fence + memory quarantine + approval gate, but no explicit recipient/URL allow-list check |
| **Today dashboard** | React `Today.jsx`: next calendar event, reminders due, pending tasks, facts needing confirmation, approval cards | Native GUI has no home/Today screen; state lives in CLI + run history window |
| **Visible eval scores** | `Evals.jsx` Quality page reading `backend/eval/results/*.json` | `evals.py` (441, 7 suites, all 100%) exists but **no UI shows it**; no CI workflow file (`.github/workflows` missing) |
| **In-app key testing** | `keystore.py` (274): paste key → **Save & test** with a real tiny call → applied live, no restart; add any OpenAI-compatible server by URL/model | Settings > Models writes to Credential Manager; verification only via CLI `doctor --ping`; changes need brain restart |
| **One-step install** | `install.ps1`: creates venvs, web build, Desktop shortcut, starts app | `run-voxclick.bat` + `package-portable.ps1`; MSI unsigned, source users need Python + Rust toolchain |
| **Role-agent breadth** | 9 role agents (browser/comms/document/email/memory/phone/reminder/research/webjob) with real per-role tools | Plan scheduler has worker roles desktop/browser/verifier/reporter with command-level tools |
| **Vertical tools** | 49-tool MCP belt incl. Gmail, Calendar, Tavily, YouTube, Groww (broker, off by default + capped) | Toolbelt: web/news/page/weather/YouTube/email/calendar; no finance vertical |

---

## 6. What to add to VoxClick — ranked backlog

### P0 — commit the Sprint 4 tree, then the two highest-value surfaces

1. **Commit Sprint 4 working tree.** 34 modified/untracked files currently hold the phone hub, browser worker, evals, watchdog, turns, restart guard, Settings > Phone page. Everything below builds on it. *(Effort: S)*

2. **Android companion v1 — the app itself.** The LAN listener and pairing tokens exist (`freefall phone pair --lan-port`); what's missing is the client. Minimal Kotlin app:
   - connect with the pairing token to `/phone/session` (WebSocket) or poll `/phone/poll`
   - hold-to-talk + text box that posts a request into the shared session
   - render pending approvals as Yes/No cards and command results as short cards
   - foreground service with floating bubble; offline queue; notifications
   - This is the single sentence Line sells — "open Zomato on my phone" — and VoxClick already has 80% of the server side. *(Effort: L, Value: highest)*

3. **"Today" home panel in the WinUI app.** Line's `Today.jsx` proves that a consolidated view (next reminder, scheduled tasks due, commitments open, facts awaiting confirmation, recent runs) is what makes an assistant feel owned. VoxClick already has every data source: `schedules.py`, `memory.list_commitments()`, activity feed, `RunHistoryStore`. *(Effort: M, Value: high)*

### P1 — voice and safety parity

4. **Indic ITN + phonetic names.** Port the ideas (not code) from `indic_itn.py` and `names.py`:
   - "five hundred rupees" → ₹500, "tomorrow at 6 pm" → datetime, "thirty five into forty" → 35×40 (partially done in S1-2)
   - match spoken contact names by sound against memory entities + a recent-names repair list
   - feed contact names as STT hints when the request mentions "call/message/send"
   *(Effort: M, Value: high — this is why Indian users pick Line)*

5. **Always-on multi-request rewriter.** Line's `multi.py` shape fits VoxClick cleanly: cheap model call splits the sentence → open-only commands run in parallel → screen actions serialize → each part re-enters the normal instant/tool/planner route so the safety gate is unchanged. Reuse `instant.py` chain infrastructure. *(Effort: M, Value: medium-high)*

6. **Target allow-list in the safety gate.** Add Line's `policy.py` rule to `safety/gate.py`: an email/phone/URL target that came from untrusted text (mail body, web page, notification) must match a known contact or a value the user typed this turn. Add red-team tests with injected instructions in English + Hindi. *(Effort: S–M, Value: high)*

### P2 — assistant finishing touches

7. **Quality page in Settings.** `evals.py` already produces pass rates for intent/chain/routing/numbers/language/memory/safety with floors at 100%. Add a read-only page (or a "Run evals" button in Advanced) and a `.github/workflows/evals.yml` (the `scripts/ci/gate.py` and Makefile `ci-*` targets exist; the workflow file does not). *(Effort: S, Value: medium)*

8. **"Save & test" for model keys.** Each saved key gets a Test button that makes one tiny real call (same logic as `doctor --ping`) and shows pass/fail in plain words; support adding a custom OpenAI-compatible server by URL + model. Line proves no-restart application is possible; VoxClick can at minimum make the restart silent. *(Effort: S, Value: high)*

9. **One-click install.** A signed MSI or an `install.ps1`-style script that bundles the Python brain + signed engine + creates the shortcut, so a user never touches a Rust toolchain. Also wire `UpdateService` into settings (the daily-check setting is currently dead). *(Effort: M, Value: medium)*

10. **Memory extras.** A "What VoxClick knows" screen (edit/delete facts, entities, profile) and a "do all pending commitments" action that ranks and runs each through the normal gate — `memory.list_commitments()` and `complete_commitment()` already exist. *(Effort: M, Value: medium)*

---

## 7. What not to copy from Line

- **No auth on the PC server** — listed as a gap in Line's own docs. VoxClick's loopback binds + tokens + untrusted-config hardening are ahead; keep them.
- **Cloud-only speech** — VoxClick's on-device STT/TTS/OCR is a clear lead. Don't regress to a cloud path.
- **No dry-run/background modes** — Line acts directly. VoxClick's mode model is safer; keep it.
- **Multi-user accounts / cloud deploy stacks** — Line's roadmap, not built. Stay local-first.
- **Groww-style broker orders** — only if you target those users, and only off-by-default, capped, approval-gated like Line does (`GROWW_ORDERS_ENABLED=0`).
- **Calendar editing** — Line is read-only. If VoxClick adds it later, route through the approval gate.

---

## 8. Bottom line

VoxClick wins on **screen control, model freedom, offline voice, safety mechanics, speed measurement and test depth**. Line wins on **the phone as a real device, Indic voice polish, open-ended multi-request handling, a Today dashboard, in-app key testing and visible quality scores**.

The shortest path to "better than Line" is: commit Sprint 4, ship the Android app against the hub that already exists, add the Today panel using data you already store, port Indic ITN/names, and surface the eval scores you already compute. Every Line idea is MIT-licensed; all of these are re-implementable without copying code.
