# How VoxClick Beats Line and the Rest of `D:\freefall`

**Date:** 2026-12-19 · **Role:** lead engineer / lead AI engineer
**Inputs:** verified read of `D:\freefall\VoxClick`, `D:\freefall\line`, and the sibling apps in `D:\freefall` (DeskDive, OpenSkydive-Windows, opensky, jiwa, hex).
**Companion docs:** `VOXCLICK-VS-LINE.md` (detailed gap table), `VOXCLICK-LINE-COMPARISON.md` (capability inventory).

---

## 1. The one-sentence strategy

VoxClick already wins the **control plane** (screen understanding, any model, offline speech, safety mechanics, measurement). Line wins the **assistant plane** (device graph, Indic voice polish, open-ended multi-request handling, visible state). Beat Line by taking its four cheap, high-signal assistant mechanisms into the Python brain — the target allow-list, Indic ITN, phonetic names and the multi-request rewriter — and then beat *everyone* with what none of the siblings has: a measured, local-first agent that is both safe by construction and auditable.

## 2. Where the siblings stand (what to beat)

| App | Language | What it does well | Where VoxClick must not lose |
|---|---|---|---|
| **Line** | Python + React + Kotlin | Device graph (phone as peer), Indic voice (ITN, phonetic names), multi-request rewriting, Today/Evals dashboards, policy allow-list | Voice UX for Indian users; one-sentence multi-command speech; recipient/URL taint rules |
| **DeskDive** | Rust | 17 MB binary, millisecond clicks, tray-resident | Speed and footprint: VoxClick's instant path must stay ~1 ms and the GUI must stay quiet |
| **OpenSkydive-Windows** | .NET Fx 4.8 | "Click here" pointer/region references, Office-aware | Region/reference-image requests: VoxClick has no region picker yet |
| **opensky** | mixed | 74 languages, fully offline with Ollama + Whisper | Offline breadth: VoxClick is offline-capable but single-locale-ish |
| **jiwa** | Python | Hindi/English/Hinglish voice | Hinglish command routing and number forms ("dedh sau") |
| **hex** | local | Dictation quality (Qwen3-ASR, output steps, vocabulary) | Dictation polish and vocabulary-driven recognition |

The common lesson: **the winners are the ones whose voice layer understands how people actually speak** — mixed-language, money, dates, fractions, names — and whose state is visible. VoxClick's screen control is already deeper than all of them; the voice and assistant surfaces are where the remaining points are.

## 3. The ranked plan (Python brain first)

### P0 — safety: the target allow-list (Line `policy.py`)

Untrusted text (mail body, web page, notification, tool output) may fill a message **body**, but it must never choose **where** an action goes: recipient, phone number, URL, payee. Line enforces this outside the model. VoxClick today fences untrusted text and quarantines memory proposals, but a send to an address scraped from a page still only meets the approval gate.

**Implement:** `src/freefall/safety/targets.py` — known contacts from `memory.list_entities("person")` identifiers (email/phone) plus profile email; `check_text(text, user_typed)` marking unknown emails/phones/URLs; `authorize_send(recipients, user_typed)`. Hook into the two send paths (`Session._run_send_request`, the email worker in `brain/loop.py`). URLs from untrusted text are never a destination. Approval still applies on top.

**Why this beats Line:** Line's rule is a sentinel; VoxClick adds the same rule *and* the existing approval gate + untrusted fence, which Line's own docs admit is incomplete on the PC server.

### P0 — Indic ITN: money, dates, units (extend `brain/numbers.py`)

Extend `numbers_to_digits` with the words Indian users actually say:
- Hindi/Telugu numerals: ek/do/teen…, oka/rendu/moodu…, plus English digits mixed in Hinglish.
- Scales: **lakh = 1,00,000**, **crore = 1,00,00,000** (Indian grouping, ₹1,50,000).
- Currency: "five hundred rupees" → ₹500, "dedh lakh rupees" → ₹1,50,000.
- Fractions: dedh = 1.5, dhai = 2.5, sava = 1.25, saadhe = +0.5.
- Dates/days: today/tomorrow/day after, weekdays, and the Hindi "kal" resolved by verb tense (past → yesterday, future → tomorrow).

**Implement:** new `_INDIAN_*` tables and a `money_to_digits`, `normalize_when` (wrapping `normalize_schedule_phrase`) in `numbers.py`; use them in the remind/calculate/scheduled-task matchers. Indian grouping formatter `inr()`.

**Why this beats Line:** Line's ITN exists but its spellings are Sarvam-flavoured; VoxClick's parsing runs *before* any model, so the numbers land in the instant path at ~1 ms.

### P0 — phonetic names (new `brain/names.py`)

Port the idea, not the code: a `phon()` key (transliterate to ASCII, fold aa/ee→i, collapse doubles, drop trailing a) over `memory.list_entities("person")` names + aliases, matching 1–2 word spans in a transcript, with a stopword list so "and kit" → "Ankit" but common words don't collide. Return the corrected transcript + hits (ambiguous flagged).

**Hook:** when the request mentions "call/message/send/email", add matched contact names to the STT vocabulary for the next utterance (recognition hints) and correct the transcript before the planner sees it.

**Why this beats Line:** VoxClick's vocabulary file already feeds the recognizer's prompt; Line only repairs after the fact.

### P1 — always-on multi-request rewriter (`brain/multi.py`)

Line splits "open YouTube, open GitHub and calculator, then 35×44" with one cheap model call. VoxClick has chain splitting for *known* commands only. Add `looks_compound(text)` (heuristic, no model) + a prompt template that returns ordered standalone commands; each part re-enters the normal `Session.start` route (instant → tools → planner), so the safety gate is untouched. Opens run in parallel, screen actions serialize.

**Why this beats Line:** the splitter is a pre-router; it never bypasses VoxClick's gate, so multi-command speech inherits the deepest safety path in the space.

### P1 — eval corpora + CI (visible quality)

Add corpora to `evals.py` for: money/date ITN, phonetic names, target policy (red-team with injected instructions in English + Hindi), compound splitting. Keep floors at 100%. Add `.github/workflows/evals.yml` running `make ci-python` + `python -m freefall.cli evals` — `scripts/ci/gate.py` and the Makefile `ci-*` targets already exist; the workflow file does not.

### P2 — assistant surfaces (data already stored)

"Today" panel (schedules due, commitments open, facts awaiting confirmation, recent runs) and a read-only Quality page reading eval results. Both are pure data already available (`schedules.py`, `memory.list_commitments()`, `RunHistoryStore`, `evals.run()`); native pages can follow the Python endpoints.

## 4. What we deliberately do not copy

- Cloud-only speech (VoxClick is ahead: on-device STT/TTS/OCR).
- No dry-run/background modes (VoxClick's mode model is safer).
- Multi-tenant accounts / cloud deploy stacks (stay local-first).
- Broker orders unless off-by-default, capped and approval-gated.

## 5. Execution order in this pass

1. `safety/targets.py` + gate/send hooks + tests + red-team eval cases.
2. `brain/numbers.py` ITN extension + tests + eval cases.
3. `brain/names.py` + memory/STT-hint hook + tests + eval cases.
4. `brain/multi.py` splitter + tests + eval cases.
5. `evals.py` corpus extension and `.github/workflows/evals.yml`.

Each step ships with pytest coverage and keeps every eval at 100%.
