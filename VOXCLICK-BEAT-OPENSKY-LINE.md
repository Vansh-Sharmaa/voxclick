# VoxClick > OpenSky & LINE — deep-read findings and ranked plan

**Date:** 2026-12-20
**Subject:** `D:\freefall\VoxClick` (ours)
**Compared:** OpenSky `0.9.7` @ `0d42ee6` (clean tree), LINE @ `D:\freefall\line`
**Method:** every claim below was read in the other repos' source and in ours, with file:line.

---

## 1. What OpenSky 0.9.7 actually enforces

| Mechanism | Where | Why it matters |
| --- | --- | --- |
| One observation per screenshot | `app/controls/guard.js:435-474` | A step planned against frame A is refused if a newer frame replaced it (`stale()` → "Paused · The target changed. Ask again."). A step cannot spend a frame twice except within 180 ms. |
| Pre-click re-resolution | `guard.js:388,392`; `controls/windows.js:171-224` | Live probe: `WindowFromPoint` → root must equal the bound hwnd → `AutomationElement.FromPoint` → identity compare → re-read rect, hit-test, compare id/role/name/rect/state. |
| Exactly one match or nothing | `controls/map.js:108-147` | Two controls containing the point ⇒ no target ⇒ approval required, cost "unknown". Never guesses. |
| Post-action verdicts | `guard.js:786-956` | Three outcomes — `changed` / `uncertain` (with click variant) / `unconfirmed` (expected state not reached → remaining actions skipped). |
| No-repeat | `guard.js:45-65,504-514` | Same action within ±5 px after no visible effect is refused outright. |
| Tiered approval | `guard.js:13-41`; `controls/cost.js:4-210` | Clicks, risky keys, type/record/copy_region always reviewed; `matters|all|never`; 24 s timeout = no; "Allow" = one step on that exact target. |
| Deadband | `app/input-guard.js`; `main.js:1478-1487` | `GetAsyncKeyState` polled every 10 ms while busy; any real input aborts the whole batch ("You took control"). |
| Workflow states | `app/workflows.js:31-272` | `wait for` / `expect` + `checked/unchecked/selected/unselected/expanded/collapsed`, unique name required, re-checked before input and after approval, 8-step cap, skip remaining on failure. |
| Start at login | `app/login.js:67-113`; `main.js:631` | `setLoginItemSettings`; toggle reads the OS back. |

Their own stated weaknesses (from the deep read): PowerShell cold start inside the input deadline, a 10-adjective pixel-patch heuristic for "did it work", whole-batch abort with no partial report, a hand-maintained multilingual risk lexicon, and UI localization stuck at 3 languages behind a "75 locales" claim.

## 2. What VoxClick already has (verified, do not rebuild)

- Rust element actions re-read the control before acting: role/name/label/placeholder/id + rect ±1 px, else `stale_target` (`clients/core/src/session.rs:622-664`).
- Takeover exists in the Rust session: LL hooks → `poll_user` before every queued command (`clients/windows/src/hooks.rs:2`, `clients/core/src/session.rs:450,587`).
- Stale-frame check for coordinate lines (`src/freefall/server/dispatch.py:56-78`).
- Evidence-ranked `open` resolution: spoken intent → learned → running window → installed app → web table (`clients/windows-gui/src/DestinationResolver.cs:311-334`). The old "web table wins" gap is closed.
- Workflow control steps parse (`wait`, `wait for`, `expect <state>`): `src/freefall/workflows.py:41-74`, executed in `brain/loop.py:2251-2338`.
- Recent-action journal in prompts (`brain/prompt.py:369`), start-at-login (`StartupRegistration.cs`), Today/Quality pages, eval floors at 127 cases.

## 3. Verified gaps (ranked, this is the work order)

### P0 — workflow trust (OpenSky 0.9.7 parity, their headline)

1. **`wait for <state> <name>` is unparsed.** `_WAIT_FOR_STEP` (`workflows.py:42`) captures the whole tail, so `wait for selected Page 1` looks for a control literally named "selected Page 1". DONE — `workflow_control` now splits the state word on `wait for` too; `tests/test_workflows.py::test_workflow_wait_for_takes_a_state_prefix`.
2. **Name matching is fuzzy and non-unique.** `_find_named_element` (`loop.py:256-284`) returns the best-scoring element; two controls with the same name silently pick one. OpenSky fails closed. DONE — returns `(el, reason)`, and two equally good matches yield no target; `test_find_named_element_requires_a_single_match`.
3. **No re-check between `expect` and the next input.** `run_lines` (`loop.py:2231-2290`) checks the condition, then dispatches the next line against whatever frame is newest. DONE — `_recheck_conditions` re-verifies each pending condition on the newest table before the next mutating line; `test_expect_is_rechecked_before_the_next_input`.
4. **No control state in either element table.** GUI `UiaElementInfo` (`UiaLocator.cs:8-17`) has no checked/selected/expanded; Rust `uia.rs:117-142` has role/title/label/id/value/enabled only. So `expect checked X` always fails with "does not expose checked state". RUST DONE — `UiaElement.checked/selected/expanded` read from TogglePattern/SelectionItemPattern/ExpandCollapsePattern only on control types that have them (`uia::tracks`), forwarded through `AxNode` to the wire row and declared in `protocol/freefall-protocol.v1.json`; `cargo test -p freefall-windows` 57 passed. GUI side still OPEN.

### P1 — verification and avoidance

5. Post-action verdict beyond "screen changed": `_settle` answers yes/no (`loop.py:1778`), but no per-step `changed|uncertain|unconfirmed` is fed back into the model prompt. DONE — `_settle` returns `changed|uncertain|unconfirmed|none`, appends one per-step line to `feedback` (which the prompt carries), and the done-check reads `unconfirmed` explicitly; `test_settle_reports_a_verdict_for_the_last_acting_line`, `test_settle_calls_other_acting_lines_uncertain`.
6. Retry signature: no per-step no-repeat guard beyond the global repeat guard on confirmations. DONE — `_pointer_repeat` refuses the same click (verb + button + spot within 5 px) when the ring counted no change since the previous one; scoped to one turn so the existing three-strike turn policy still applies, and a change in between frees the next click (`test_the_same_click_twice_in_one_turn_is_posted_once_without_a_change`, `test_a_change_between_two_same_clicks_lets_the_second_run`).
7. Takeover deadband numbers: Windows hooks exist; no documented deadband/pause policy for GUI-driven actions. DONE — the numbers are now a written contract in `clients/core/src/safety.rs` (Esc twice 1.0 s; takeover only while busy, never Background/Guide; 3 moves in 0.25 s; tagged agent input never counts; NACK-and-release with no auto-resume) and pinned by `takeover_deadband_contract_holds`. No queue-level pause was added: existing tests encode that Background never waits and a retried batch runs at once.

### P2 — reach (LINE parity)

8. Mixed-clause partial routing has eval and session-level coverage. DONE — the greedy-tail rule moved out of `match_instant` into `session.greedy_remainder` so `evals._route` scores exactly what the session decides; `ROUTES` gained two `mixed` sentences and three `planner` sentences whose tail (`search`/`type`/`play`) the prefix cannot own, and `tests/test_instant_chain.py` pins that the prefix runs, the private-target session refuses the split, and `continue_with_remainder` hands the planner only the tail (`test_the_planner_is_handed_the_tail_not_the_whole_sentence`). Eval floors 131/131, full Python suite green.
9. Read-only web dashboard over `today`/`quality`/turns/approvals. DONE — `src/freefall/dashboard.py` binds loopback only and answers GET (`/`, `/index.html`, `/views.json`; anything else 404, POST 501 by the stdlib handler), with panels built from `today.snapshot`, `TurnLog.recent` (the same filter `freefall turns` applies) and `quality.quality()` cached 300 s so a refresh cannot rerun every eval corpus. The page embeds the views as JSON in the HTML and has no `fetch` at all, so it is a page, not a second control channel. Approvals had no durable record, so `dispatch.py` now writes one `approval_decision` telemetry event at the answer point (`summary`, `cmd`, `approved` incl. `None` for timeout) and `approvals()` reads only those events from the newest 10 run logs, keeping the rows before a torn tail. `freefall dashboard [--host --port]` prints the URL and writes `dashboard-<port>.json` into `data_dir` (owner-only dir, same convention as the control file). `tests/test_dashboard.py` covers every route, the decision-only filter, the torn-log skip, the quality TTL and the published address.
10. GUI i18n: no resource mechanism existed; the text lived as literals in 14 files (SettingsWindow 65, CommandBoxWindow 24, AppState 17, the rest small). DONE IN PART — the mechanism is in and two windows are converted; the remaining files are mechanical follow-up.
    `Loc.cs` carries the English map in code and loads `Assets/Loc/<culture>.json` (a flat key→string map) for any other language; a missing key, an unknown language or a broken file falls back to English, never to an empty label. The culture tag is validated before it becomes a file name (`IsLanguageTag`: ascii letters, one optional dash, no separators or dots), and the lookup stays inside the app's own `Assets/Loc`. `Program.cs` picks the reply language from settings, else the OS UI culture, before the first window is built. ConfirmWindow and TodayWindow now read every label through `Loc.Get`/`Loc.Format`; `Assets/Loc/de.json` ships as the worked example. `Tests/LocTests.cs` pins the English map's shape, the fallback chain, the broken-file path, the tag validation, and that every shipped `*.json` has exactly the English key set (so a translation cannot silently miss a label). NOT COMPILED HERE (runtime 8.0 only, no SDK): verify with `dotnet test` on Windows. Remaining: SettingsWindow, CommandBoxWindow, RunHistoryWindow, ShortcutPickerWindow, AppCatalogWindow, QualitySettingsPage, OnboardingWindow, PersonalCommandsSettingsPage.
11. Android companion: brain hub ready, no client. OPEN — client spec written, code not started.
    The brain side is done and tested (`server/phone.py`, `tests/test_phone.py`): LAN listener token-gated, `GET /phone/health` open for discovery, `/phone/pair|poll|result|outcome|history|messages|request|command`, and a `/phone/session` WebSocket (`phone.pair` → `phone.paired`, then `phone.command` frames in, `phone.result` out; `phone.poll`/`phone.ping` for a dead socket). The client must therefore: read the pairing URL (`ws://<lan>:<port>/phone/session?token=…`), hold the socket with a poll fallback, execute `open_app|open_url|share|notify|command` through `PackageManager`/`Intent`, and prefer the `AccessibilityService` only when enabled. Unspecified here because no Android source exists in the repo: the module skeleton under `clients/android/`, the Kotlin sources, a JVM test for the wire format, and the Gradle build.

## 4. Execution order

1. Workflow control semantics + tests (P0 #1-#3). Python, verifiable now.
2. Control state in the Rust element table (P0 #4). `cargo test` verifiable now.
3. Same state fields in the Windows GUI element table (P0 #4). DONE IN CODE — `UiaElementInfo`/`CollectClickable` read ToggleState/SelectionItem/ExpandCollapse by property id on the same control types, and `BuildElementsJson` forwards them. NOT COMPILED HERE (no .NET SDK): verify with `dotnet build` on Windows.
4. Per-step verdict into the prompt (P1 #5).
5. Web dashboard DONE (#9). Next i18n, then Android (P2).

Rule: every item lands with tests, eval floors never drop, and nothing is committed without an explicit ask.
