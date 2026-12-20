# VoxClick vs Line — Concept-by-Concept Comparison (rewritten)

**Date:** 2026-12-20 · **Compared:** `D:\freefall\VoxClick` (ours, HEAD `4d3d072` + working tree) vs `D:\freefall\line` (Line Agent, hackathon build)
**Method:** static audit of both repos (module trees, counts, key files) + VoxClick's full test suite run green today. Neither app was run end-to-end against Line; Line was not executed.

---

## 1. Short answer

- **VoxClick is the deeper screen-control engine.** Change-gated streaming capture, UIA element addressing, local OCR, four user-control modes, 14+ model providers, on-device speech, an MCP *server*, six-clock latency instrumentation, and a test suite an order of magnitude larger.
- **Line is the more finished personal assistant.** A real Android companion app, visible Today/Activity/Trace/Evals dashboards, save-&-test key management applied live, a 52-tool belt with a finance vertical, and the deepest memory subsystem of the two.
- **The Dec-19 gap list is mostly closed.** Target allow-list, Indic ITN, phonetic names, compound splitter, Today *backend*, and the evals CI workflow all landed in VoxClick after that doc. What remains is mostly **surfaces and polish**, not brain capability.
- **Score across the 18 concepts below: VoxClick 8 · Line 7 · Tie 3.** VoxClick wins the control plane; Line wins the assistant plane.

---

## 2. Scale snapshot (verified today)

| | **VoxClick** | **Line** |
|---|---|---|
| Brain/backend | Python, 123 files / ~35.8k lines (`src/freefall/`) | Python FastAPI, 126 files / ~19k lines backend |
| Other surfaces | WinUI 3 GUI (C#), Rust engine, CLI, MCP server | React web, pywebview PC bar, Kotlin Android (~4.2k LOC) |
| Tests | 185 test files (Python) + C# + Rust suites; full suite green 2026-12-20 | 35 files / 182 test functions |
| CI | `.github/workflows/evals.yml` (evals + pytest on push/PR) | **None** — no `.github/` at all |

---

## 3. Concept by concept

| # | Concept | VoxClick | Line | Winner |
|---|---|---|---|---|
| 1 | **Screen understanding** | Continuous change-gated screen stream, timestamped frames, Retina/multi-display, UIA `#N` element table re-checked before acting, local OCR click lane, pointer (Dexter) lane | One-shot front-window screenshot → vision model → refine-crop → click; Windows-MCP UIA snapshots via `uvx windows-mcp` subprocess | **VoxClick** — streaming + element addressing vs per-request screenshots |
| 2 | **Control modes** | Dry-run / Background (pointer never moves) / Drive / Guide + Private single-app capture + pointer tolerance | Visible vs headless browser only; **no dry-run exists** (approval card substitutes) | **VoxClick** |
| 3 | **Model freedom** | 14+ providers (OpenAI, Anthropic, Gemini + Live + Computer Use, OpenRouter, DeepSeek, Ollama/LM Studio/vLLM, ChatGPT-plan via Codex), realtime backends, local deciders | OpenAI default, Bedrock fallback, any OpenAI-compatible endpoint; local LLM supported but admittedly "not run here" | **VoxClick** |
| 4 | **Offline capability** | On-device STT (Parakeet/Canary/Whisper), Kokoro TTS, local OCR, local planner, offline Demo — works with no network/key | Memory/embeddings local; **speech is cloud-only** (Sarvam/OpenAI; self-hosted Whisper/Kokoro listed `ready=False`); no-key mode covers UI/rules only | **VoxClick** |
| 5 | **Speed engineering** | Line-by-line streaming dispatch, decision-model lane, instant no-model path, six clocks, `replay`/`bench` offline benchmarks | Rule path ~1 ms claims; measured open-ended request ≈8 s; live voice 7–8 s to first audio (their own docs) | **VoxClick** |
| 6 | **Safety mechanics** | Approval presets (smart/every/never), Esc×2 kill-switch, spoken approvals, untrusted-config blocklist, loopback+tokens, dry-run default in CLI | Approval futures (tap-only, silence cancels — elegant), target allow-list, Groww caps; but **empty token = fully open**, binds `0.0.0.0`, CORS `*` | **VoxClick** (depth); Line's silence-cancels is the nicer primitive |
| 7 | **Target allow-list** | `safety/targets.py` in both send paths; unknown emails/phones/URLs from untrusted text blocked; URLs from untrusted text always blocked | `policy.py` — same rule, same placement | **Tie** (parity achieved Dec-20) |
| 8 | **Android companion** | Hub + pairing + PC bridge exist (`server/phone.py`, `AndroidBridge.cs`); **zero Kotlin in repo** — commands queue with no consumer | Real Kotlin app: floating bubble, hold-to-talk, accessibility phone-hands, offline queue, QR pairing (manual Gradle build, no committed APK) | **Line** — the single biggest remaining gap |
| 9 | **Indic voice (ITN)** | `brain/numbers.py`: lakh/crore, Hindi/Telugu numerals, dedh/dhai/sava fractions, ₹ Indian grouping, kal/parso tense resolution; hooked into instant path | `indic_itn.py`: same coverage **plus** native-script (Te/Hi/Ta/Ka/Ml/Bn) transliteration and explicit ambiguity flags | **Line** (slightly) — scripts + ambiguity flags |
| 10 | **Phonetic names** | `brain/names.py`: consonant-skeleton key over memory entities; repairs transcript **and** feeds matched contacts back as STT hints for the next utterance | `names.py`: script-agnostic transliteration, honorific/suffix stripping, ambiguity reported; contact hints were tried in STT and **removed** after measured hallucination | **Tie** — different strengths; VoxClick's hint loop is the bolder bet (watch hallucination data) |
| 11 | **Multi-request splitting** | `brain/multi.py`: heuristic detector → cheap model call → parts re-enter the normal route per-part (gate intact); always-on when compound; falls back to whole-plan on failure | Three layers: rule chain, LLM rewrite with an explicit `_asked_for` guard dropping hallucinated steps, parallel opens + serial screen actions | **Line** (slightly) — the asked-for guard + parallel-open semantics |
| 12 | **Memory** | Facts/entities/commitments/profile/conflicts, FTS5/BM25, quarantine, abstain; proposals gated | Bi-temporal facts (full supersession history), RRF fusion with **local multilingual embeddings**, two-speed consolidation, attention queue | **Line** — deeper subsystem |
| 13 | **Tool breadth** | Toolbelt: web/news/read/weather/YouTube/email/calendar; 7 plan workers; MCP *server* for other agents | **52 first-party tools** + dynamic Windows-MCP `pc_*` + external MCP servers; finance vertical (Groww: portfolio/orders, off-by-default, ₹25k cap) | **Line** |
| 14 | **Dashboards / visibility** | Rich native GUI (tray, command box, activity feed v2, settings) but no Today home, no Quality page; `today.py` backend exists **untracked**, no GUI panel; Trace = CLI `replay` | Web Today (up-next, "Needs you" queue), Activity, Trace with flag-and-correct, Evals page reading stored results | **Line** |
| 15 | **Key management UX** | Keys in Credential Manager; Save restarts brain silently; **no Test button**; model-only change doesn't restart brain; verify via CLI `doctor --ping` | **Save & test** (real call before storing, refused keys never saved), applied live with no restart, custom OpenAI-compatible servers in-app | **Line** |
| 16 | **Install story** | `run-voxclick.bat` + portable zip; MSI scaffold exists but needs manual Python URL/hash params, **unsigned, not one-click** | `install.ps1`: idempotent, venvs, web build if Node present, shortcut, launches and opens key page; still needs pre-installed Python + Gradle for Android | **Line** (for the desktop core) |
| 17 | **Wake word** | Real OS-level wake listener (`WakeWordListener.cs`) + brain wake gate + utterance quality gates | Push-to-talk + post-STT "Hey Line" edit-distance filter (also still answers to legacy "Hey Friday"); no always-on detector | **VoxClick** |
| 18 | **Tests / CI / quality** | 185 Python test files + C# + Rust; evals workflow in CI; pinned deps; parity tests Python↔Rust gate | 182 test functions in 35 files (well-targeted), small-n eval suites (memory/safety/intent/decisions), **no CI at all**; several stale doc numbers (151 tests, 49 tools) | **VoxClick** |

**Not scored (both good, protect these):** no-model instant fast path, approvals enforced in code, scheduled tasks with claim-before-run, restart recovery that never replays side effects, learned shortcuts, untrusted-data fencing, language lock, window tiling, local-first storage, MIT/no telemetry.

---

## 4. What changed since the Dec-19 comparison

Closed in VoxClick since 2026-12-19:

- Target allow-list (`safety/targets.py`, both send paths) — was gap #6
- Indic ITN money/lakh/crore/fractions/dates (`brain/numbers.py`) — was gap #4
- Phonetic names + STT hint loop (`brain/names.py`, `session.py`) — was gap #4
- Always-on compound splitter (`brain/multi.py`) — was gap #5
- Phone hub + PC bridge (Sprint 4) — half of gap #1 (server side)
- Evals CI workflow (`.github/workflows/evals.yml`) — half of gap #7
- Today *backend* (`today.py` + `freefall today` CLI) — half of gap #6 in the old numbering

Still open (all surface/polish, full list in §5): the Android *app*, Today/Quality *GUI panels*, key Save-&-test, one-click install, memory embeddings/bi-temporal history, finance vertical.

Also learned from Line's audit — things **not** to envy: no CI, open-by-default local auth (`0.0.0.0` + empty token), cloud-only speech, no dry-run, 7–8 s live-voice latency, and doc numbers that drifted from code (151→182 tests, 49→52 tools, Hindi in the default language set on paper but not in config).

---

## 5. Backlog to beat Line everywhere (ranked)

### P0 — finish the surfaces whose backends already exist

1. **Android companion v1 (the app).** Server side is done (pairing tokens, `/phone/session`, confirmation gate). Minimal Kotlin client: connect with token → hold-to-talk/text → approval cards → command-result cards → floating bubble + offline queue. This is Line's headline feature and VoxClick's only empty surface. *(Effort: L, Value: highest)*
2. **Commit `today.py` + `quality.py` and ship the GUI panels.** Backends and CLIs exist today; both are untracked. Add a Today panel (next reminder/task, open commitments, facts awaiting confirmation, recent runs) and a read-only Quality page in Settings calling the existing `quality` session op. *(Effort: S–M, Value: high)*
3. **Key Save & test + model-change restart.** One tiny real call per saved key (reuse `doctor --ping` logic), pass/fail in plain words; restart brain on model-only change too (provider change already restarts). Line proves no-restart is possible; silent restart + a test result closes 90% of the UX gap. *(Effort: S, Value: high)*

### P1 — capability parity

4. **Memory depth: bi-temporal history + local embeddings.** Line's supersession chain (`invalid_at`/`superseded_by`) and RRF-fused local multilingual embeddings are the deepest memory design in either repo. VoxClick's FTS5/BM25 base is good; add version history + optional fastembed-style local embeddings behind the existing interfaces. *(Effort: M–L, Value: medium-high)*
5. **Multi-splitter hardening.** Audit VoxClick's `multi.py` against Line's `_asked_for` guard (drop steps the user never asked for) and parallel-opens/serial-actions semantics; add the hallucinated-step red-team cases to evals. *(Effort: S–M, Value: medium-high)*
6. **Indic polish:** native-script transliteration (Telugu/Devanagari/Tamil/Kannada/Malayalam/Bengali) in the phonetic key, and ambiguity flags (`ambiguous=True` when tense cues don't resolve "kal") propagated to the planner instead of silent picks. *(Effort: M, Value: medium)*
7. **Trace-style correction loop.** Line's Trace "Flag · correct this" saves a correction as a persistent user-model rule. VoxClick has `replay` + turn logs; surface them in the GUI activity feed with a correct-this action feeding the existing memory/shortcut learning. *(Effort: M, Value: medium)*

### P2 — finishing touches

8. **One-click install:** `install.ps1` alongside `run-voxclick.bat` (venv + deps + shortcut + launch), and finish the signed-MSI path so source users never touch a Rust toolchain. *(Effort: M)*
9. **Finance vertical (only if wanted):** a single-broker read-mostly tool, off by default, hard-capped, approval-gated exactly like Line's Groww discipline. No broker orders without that triple lock. *(Effort: M)*
10. **Schedules:** repeat kinds beyond daily/weekdays/weekly (Line is also limited here — monthly/cron would be a differentiator, not parity). *(Effort: S)*

---

## 6. What not to copy from Line

- **Open-by-default server auth** (empty token = open, `0.0.0.0` bind, wildcard CORS). VoxClick's loopback + tokens + untrusted-config hardening stay.
- **Cloud-only speech.** On-device STT/TTS/OCR is a VoxClick lead; do not regress.
- **No dry-run/background modes.** VoxClick's mode model is a safety differentiator; keep it.
- **Windows-MCP via `uvx` subprocess** as the screen-control layer — VoxClick's own Rust/C# engine is deeper and auditable.
- **Stale doc numbers.** Both repos drift here; generate counts (tests/tools) from code in CI, as VoxClick's evals gate now can.
- **Broker orders** unless off-by-default, capped, and approval-gated (see P2-9).

---

## 7. Bottom line

VoxClick wins **screen control, model freedom, offline voice, wake word, safety depth, speed measurement, CI and test depth** (8 concepts, several by a wide margin). Line wins **the Android device, dashboards, key-management UX, install story, memory depth, tool breadth and Indic script polish** (7 concepts, mostly surface). The remaining work is not "catch up" — it is **finishing surfaces whose engines already exist**: ship the Android app against the hub, commit and surface Today/Quality, add key testing. After P0, VoxClick would lead on essentially every concept except memory depth and tool breadth — which P1 closes without giving up any current lead.

*All mechanisms referenced are MIT-licensed in both repos; re-implement the ideas, don't copy the code.*
