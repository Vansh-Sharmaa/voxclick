# VoxClick health check — 2026-12-23

Read-only audit of the uncommitted work (74 modified files, +5834/−1663, ~44 untracked)
across Python brain/CLI, Rust clients, C# WinUI GUI and the protocol schema.
**No application code was changed.** Only this document was added.

Method: static reading of the diff + new files, full/partial test runs on all three
stacks, targeted reproduction scripts for suspected bugs, and a source-level review
of the C# GUI and Python diffs. The running GUI was **not** clicked through
interactively — GUI findings come from source + the C# unit tests.

---

## 1. Verdict at a glance

| Area | State |
|---|---|
| Rust workspace (`voxclick-protocol`, `voxclick-client-core`, `voxclick-windows`) | Tests pass (exit 0) |
| C# GUI build + tests | Release build: 0 warnings / 0 errors. Tests: **798 passed, 0 failed** |
| Python new-feature tests (10 new test files + touched suites) | **100 passed, 1 skipped** |
| Protocol spec tests | 8 passed, 2 skipped |
| Full Python suite | No functional failure found, but the suite takes > 7 min; capped run reached 3474/3653 with 4 environment-caused failures (see §6) and 1 timing flake that passes alone. The remaining voice/workflow/windows files: 174 passed, 13 skipped |
| Overall | Most new plumbing works and is tested, but there are several real logic bugs, two visibly broken C# features, and a sizeable amount of half-wired code |

The two things most worth fixing first:
1. **The email tool matcher hijacks normal requests** (drafting, compound tasks, non-email chat).
2. **Guide walkthrough (Guide mode) is effectively broken in the GUI**, and **every approval
   pops two confirmation UIs at once**.

---

## 2. Confirmed bugs (reproduced or directly visible in source)

### 2.1 Tool matcher misroutes email / draft / compound / chat requests — HIGH
`src/voxclick/tools/__init__.py:216-255`

The new sent-mail + Hinglish inbox matchers trigger on *any* occurrence of
`gmail|email|mail|message|inbox` together with a read verb (`check|read|show|get|list|dekh*|bata*|dikha*`),
unless the sentence is anchored at `send|email|mail`.

Reproduced with the repo's own `match_requests()`:

| Input | Result |
|---|---|
| `write an email to my boss and show it to me` | `ToolRequest(tool='email', query='latest', count=5, folder='inbox')` |
| `draft a message to my team about the release and check it for typos` | inbox `ToolRequest` |
| `check my calendar and email` | email inbox only (calendar dropped) |
| `show my emails and send one to Bob` | matches **sent** mail (`read_word` includes `show/read`, sent branch runs before the send check) |
| `check messages from 10am` | `count=10` (first `\b(\d{1,2})\b` is taken as the count) |

Related: `ToolRequest.as_dict()` (`tools/__init__.py:187-188`) omits the new `folder` field,
so diagnostics/telemetry cannot tell inbox from sent.

The existing tests in `tests/test_tools.py` only cover the positive phrasing, not these negatives.

### 2.2 Guide walkthrough cannot accumulate steps and ignores `step` shapes — HIGH
`clients/windows-gui/src/AppState.cs:4872-4878, 4922, 6598-6613`

- `StartGuideWalkthrough(steps)` calls `ExitGuideWalkthrough()` first, which clears
  `_pendingGuideSteps` (`:4922`). The handler at `:6607-6612` does
  `_pendingGuideSteps.Add(...); StartGuideWalkthrough(_pendingGuideSteps.ToArray());`
  so each incoming shape starts a fresh session containing only the latest shape.
  Multi-step guides never accumulate.
- The handler requires `w` and `h` for both `"step"` and `"highlight"` (`:6601-6604`),
  but the brain emits `step K X Y [label]` with **no** `w`/`h`
  (`src/voxclick/draw.py:10, 168, 326-331`). So `step` shapes never start the guide;
  only `highlight` (which does have `w`/`h`) can.
- `StartCircleWhileTalking` (`AppState.cs:4927`) has no callers.

### 2.3 Every approval shows two confirmation UIs — MEDIUM
- `Program.cs:190-191` always subscribes `ConfirmWindow.Show(...)`.
- `CommandBoxWindow.cs:59` sets `_state.InlineConfirmEnabled = true` and renders the
  inline approval card from `CurrentConfirm` (`CommandBoxWindow.cs:887-905`).
- `AppState.cs:6810-6815` raises `ConfirmRequested` **and** sets `CurrentConfirm`.
- `ConfirmWindow.Show` (`ConfirmWindow.cs:122-127`) receives only `(id, summary, countdown)`,
  so the standalone window cannot offer the new "Always allow" action; only the inline
  card has the scope info.

### 2.4 Dictation `TargetWindowLock` is not wired into production paste — MEDIUM
`src/voxclick/dictation.py:477-509, 514-531`, `src/voxclick/cli.py:3368`

- `paste_text(..., expected_lock=...)` implements the check, but the only production
  caller is `cli.py:3368`: `asyncio.run(paste_text(cfg, text, live=True))` —
  `TargetWindowLock.capture_foreground()` is never called in production. Only
  `tests/test_heynixi_upgrades.py:26` uses `expected_lock`.
- No C# code references `TargetWindowLock` / `paste_text` either.
- `TargetWindowLock.verify()` returns `True` when `self.hwnd == 0`
  (`dictation.py:498-500`), i.e. when window capture failed, so the "fail-closed"
  guarantee in the docstring does not hold in that case.

### 2.5 Provider change is silently ignored when a custom Base URL is set — HIGH (settings)
`clients/windows-gui/src/SettingsWindow.cs:3654-3686`

`ProviderCombo_SelectionChanged` only calls `AppState.ApplyConnectionSettings(provider, …)`
inside `if (_baseUrlBox != null && IsPresetOrEmptyBaseUrl(_baseUrlBox.Text))`.
With a custom base URL (e.g. 9Router/self-hosted), selecting a different provider updates
only `currentState.Model` and leaves the brain connected with the **old** provider + new model.

### 2.6 CLI `skills run <unknown>` crashes with a traceback — MEDIUM
`src/voxclick/cli.py:2165-2172`

`wf_store.expand(args.name, arg)` raises `WorkflowError` uncaught when the name is neither
an installed skill nor a workflow. Reproduced:

```
PYTHONPATH=src VOXCLICK_DATA_DIR=<tmp> python -m voxclick skills run nosuchskill
... voxclick.workflows.WorkflowError: no workflow named "nosuchskill"
```

Also: if a workflow and an installed skill share a name, `maybe_workflow` runs the workflow
first (`server/session.py:2430-2436`) while the CLI prints the installed skill's steps
(`cli.py:2171-2172`); a skill name containing `" with "` is re-parsed as `run workflow <name> with <arg>`.

### 2.7 CLI `routines run` prints a stale result — MEDIUM
`src/voxclick/cli.py:2081-2094`, `src/voxclick/schedules.py:627-628`

`store = ScheduleStore(...)` is created before the session runs; `ScheduleStore.get()` does
not reload, so after `session.run_routine_now()` writes via its own `ScheduleStore`,
`updated.last_result` is the snapshot from before the run.

### 2.8 CLI `activity` flags are overwritten by subcommand defaults — LOW
`src/voxclick/cli.py:1904-1919`

Parent parser and subparser define the same destinations (`--kind`, `--failed`, `--limit`).
`voxclick activity --kind mcp list` → the `list` subparser's defaults (`kind=None`, `failed=False`,
`limit=50`) overwrite the parent values.

### 2.9 Scheduled-task runner records refusals / no-model as "done" and can await a stale job — MEDIUM
`src/voxclick/server/session.py:3125-3175`

- `_run_scheduled_task` decides failure only by `task_id in self.stopped` or an exception
  (`:3152-3155`). `_refuse_lite` (`:2612-2627`) and `local_unavailable` (`:2629-2642`)
  return `describe(t)` with `state="refused"`/error but never add the id to `self.stopped`.
  Result: a routine refused in Lite mode, or skipped because the provider is local-only,
  is recorded with `last_status="done"` and an empty error, and the user is told
  "Routine …: done".
- `desc.get("state")` from `describe()` (`:1487-1499`) is never consulted.
- `job = self.job` (`:3142`) with `job = self.jobs.get(task_id) or job` (`:3148`) can fall
  back to an unrelated earlier planner task when the route did not create a job.
- Missed branch: `record_result(due.id, "missed", now)` (`:3100`) passes no `status=`, and
  `record_result` keeps the previous `last_status` when the kwarg is empty
  (`schedules.py:712-718`) → a missed routine can still show `last_status="done"`/`"failed"`.

### 2.10 Dictation self-repair can split a domain — LOW
`src/voxclick/dictation.py:291-302`

The clause boundary is `max(rfind("."), rfind("!"), …)`. In
`"email example.com. Scratch that, send it to bob"` the period after `.com` is consumed
by the marker regex, and `rfind(".")` lands inside `example.com` → prefix becomes
`"email example."`. Two consecutive marker passes make this worse.

### 2.11 `confirm.reply` lost the `cmd_id` guard — LOW / robustness
`src/voxclick/server/session.py:1395-1403` (was `if d["confirm_id"] != cmd_id` at HEAD)

A `confirm.reply` whose `confirm_id` equals a pending `cmd_id` now resolves the
`computer.commands` future with a bool. `server/dispatch.py:556-558` then calls
`reply.get("ok")` → `AttributeError`. Needs a misrouted/malicious local client
(ids are random UUIDs), but the guard existed for a reason.

### 2.12 Claude Plan provider: child process has no timeout and is not killed on cancel — MEDIUM
`src/voxclick/providers/claude_plan.py:207-214`

`await proc.communicate(...)` has no timeout and no `kill()` on `CancelledError`.
The planner's outer `asyncio.timeout(cfg.max_seconds)` (`server/session.py:2296`) cancels
the coroutine, but a stalled `claude -p` child is left running as an orphan.

---

## 3. Feature wiring gaps (features exist but are not connected)

| Feature | Evidence |
|---|---|
| `providers/llama_local.py` (hardware detect, model recommendation, llama-server manager) | Untracked module with **zero** production imports; only `tests/test_heynixi_upgrades.py` references it |
| `LoopGuard` (agent harness) | No production call sites; `brain/harness.py` only |
| `GoalStore`, `MemoryDreamer`, `NotificationEvaluator` | Only the `harness` CLI subcommand (`cli.py:2382-2435`). Goals are not consulted by the planner; memory consolidation/dreaming is not scheduled |
| `schedules.should_notify_routine` (`schedules.py:732-737`) | Defined but never called; `_run_scheduled_task` emits routine output directly, so noise suppression is not applied |
| `routine_tool:` approval scopes (`approvals.py:4, 66`) | Never created anywhere: only `mcp_tool:` is passed (`session.py:662-665`); mail approval passes no `scope_key` (`session.py:2063`) |
| `NowPlayingService` (`clients/windows-gui/src/NowPlayingService.cs`) | Zero references in the GUI. Its header claims "no user/audio data sent", but `TryFetchLrclibAsync` sends track title/artist to `lrclib.net` (`:48-52`) |
| `AudioCueBank.TryPlayCue` (`AudioCueBank.cs:79-83`) | No callers; only `TryPlayPhrase` is wired (`AppState.cs:5681`) |
| `VoiceOverlayWindow.ShowTeleprompter` (`:707`), `IsFullscreenForegroundActive` (`:716`), `AppState.StartCircleWhileTalking` (`:4927`) | No callers |
| `SystemCheckService` (`SystemCheckService.cs:13, 36-39`) | Docstring says it checks hotkeys but there is no hotkey check; "Speech Engine" is hard-coded `Ok = true` (always green) |
| Localization of new settings | New settings pages use hardcoded English; new `de.json`/`hi.json` keys carry English values (agent review) |

---

## 4. Security / privacy notes

1. **Raw child-process logs persisted unredacted — MEDIUM**
   `StartupLog.Note` writes text verbatim (`Program.cs:376-380`) while `StartupLog.Transcript`
   redacts (`:390-393`). New code streams raw brain stdout/stderr (`BrainProcessManager.cs:206, 266`),
   engine stdout/stderr (`EngineProcessManager.cs:222, 233`) and engine log/unhandled events
   (`AppState.cs:6129, 6134`) through `Note`, so transcripts/model output can end up in
   `startup-error.log` despite `Transcript`'s policy.
2. **MCP `add-url` has no SSRF or transport validation — MEDIUM**
   `mcp/client.py:226-253, 306-331`: only checks the `http://`/`https://` prefix. Loopback /
   link-local targets are allowed, the URL is not re-validated at connect time, and a bearer
   token (`Authorization: Bearer …`, `:309-322`) is sent over plaintext HTTP. Contrast with
   `skills.py:39-55` (`safe_url`) and `skills.py:130-164` (redirect re-validation).
3. **CLI `connections call --yes` / `--always-allow` — MEDIUM/LOW**
   `cli.py:2258-2274`: executes mutating MCP tools with no safety-gate check; `--always-allow`
   persists the approval scope *before* the call and regardless of outcome; CLI path ignores
   `dry_run`, `lite_mode`, and `approval_mode == "every"`.
4. **CLI `--env KEY=VALUE` stored in plaintext** in `connections.json` (`cli.py:1876`, `mcp/client.py:212-222`).
5. **Skill fetch reads the entire body before the 64 KB check** (`skills.py:160-162`) — a
   hostile URL can force a large in-memory download before rejection.
6. **New CLI commands start the session reminder loop** (`cli.py:2084, 2173` → `Session(cfg)`,
   `session.py:643-648, 775-789, 3067-3115`): any CLI run lasting > 1 s will `claim_due()`
   due reminders/tasks; with `ws=None` the "say" output is silently dropped
   (`emit` only sends when `ws is not None`, `:777-789`), consuming the reminder, and due
   tasks are run inside the short-lived CLI process.
7. **Non-atomic trims / no cross-process lock**: `UsageStore._trim` and `ActivityStore` trim via
   `write_text` on init (`usage.py:81-97`, `activity.py:47-57`) while another process may be
   appending; `ApprovalStore` and `MCPConnectionManager` load-modify-save without cross-process
   locking, so CLI and a live session can clobber each other's grants/servers.

---

## 5. Verified working (good news)

- **Rust**: `cargo test -p voxclick-client-core -p voxclick-protocol -p voxclick-windows` → exit 0, all pass.
  `ConfirmReply.always_allow` / `ConfirmRequest.scope_key|scope_label` are in the protocol,
  `serve.rs` forwards confirm data untouched and validates `approval.set`, `confirm.reply`
  passes `always_allow` through.
- **C#**: `dotnet build -c Release -r win-x64` → 0 warnings, 0 errors.
  `dotnet test` → 798 passed, 0 failed, 0 skipped (includes 7 new test files).
- **Always-allow approval plumbing** is consistent end-to-end in code: protocol JSON →
  Rust `session.rs` → `serve.rs` → GUI (`AppState.cs:6777-6778`, `EngineClient.cs:174`,
  `CommandBoxWindow.cs:980`) → Python (`session.py:1395-1403`, `834-909`).
- **Lite mode**: GUI toggle persists and restarts the brain with `VOXCLICK_LITE_MODE` (`AppState.cs:690-693`, `BrainProcessManager.cs:145`);
  Python enforces one-way in `session.py:984-989`; planner lite prompt, verb/worker gates and
  frame suppression are in place; CLI/doctor mention it.
- **Provider fallback / offline Lite**: retry loop and transient classification wired in
  `brain/loop.py` (+ `brain/fallback.py`), config validates fallback/offline specs,
  `claude-plan`/`claude-code` registered and model-less.
- **Usage + activity + privacy/support bundle**: CLI subcommands ran cleanly in a temp
  `VOXCLICK_DATA_DIR`; `export_support_bundle` redacts secrets; unknown model prices render
  as `unknown`.
- **Skills install flow**: preview-by-default, `--yes` required, SKILL.md parsing, redirect
  SSRF re-validation, atomic store.
- **Scheduled routines**: pause/resume/run-now, missed handling, redacted errors, activity
  + status recording exist; tests in `tests/test_scheduled_routines.py` pass.
- **MCP connection manager**: stdio env whitelist, tool allow-list, mutating-tool detection
  (name regex + annotations; verified the installed `mcp` SDK dumps camelCase `readOnlyHint`/`destructiveHint`),
  approval callback for mutating tools, fenced untrusted output.
- **Dictation**: `apply_spoken_repairs`, `preserve_protected_tokens`, `postprocess` and
  `cleanup` wiring work as tested; target-window check logic exists (just not wired, §2.4).
- **C# voice assets**: `Assets/voice/manifest.json` + 4 WAVs are included via
  `<Content Include="assets\voice\**\*">` and present in the Release output directory.
- **Startup**: last startup log reached `running`; two benign `cdp unavailable: browser unavailable` entries.
- **Protocol spec tests**: 8 passed, 2 skipped; the previously failing
  `test_brain_receives_exactly_the_client_events` (approval.set) now passes.

---

## 6. Test & build results (exact)

| Command | Result |
|---|---|
| `cd clients && cargo test -p voxclick-client-core -p voxclick-protocol -p voxclick-windows` | exit 0 — all pass (`voxclick-gate` not run) |
| `dotnet build clients/windows-gui/VoxClick.Windows.csproj -c Release -r win-x64` | Build succeeded, 0 warnings, 0 errors |
| `dotnet test clients/windows-gui/VoxClick.Windows.Tests.csproj -c Release -r win-x64` | 798 passed, 0 failed, 0 skipped |
| Targeted Python new-feature tests (`-o addopts="" -q`) | 100 passed, 1 skipped (41.2 s) |
| `tests/test_protocol_spec.py` | 8 passed, 2 skipped |
| Full Python suite (capped at 420 s) | Reached 3474 / 3653 tests (95 %). 4 failures + 1 failure (details below) |
| Remaining voice/windows/workflow files (17 files, 187 tests) | 174 passed, 13 skipped, 0 failed (46.8 s) |

Details:
- The full suite is **not hanging** — it just exceeds 7 minutes.
  `tests/test_voice_file_stt_errors.py` alone takes ~28.5 s (18 CLI round-trips); it passed
  completely when run with enough time (18 passed).
- The 4 failures were `tests/test_doctor_ping.py::{test_ping_uses_configured_model_even_with_alias[gemini:selected],
  [google:selected], test_shared_key_does_not_turn_a_text_ping_into_a_live_session,
  test_only_selected_adapter_replaces_its_default}`. Cause: this machine has a real
  `ANTHROPIC_API_KEY` environment variable; `Config.api_key()` (`config.py:425-440`) also
  reads catalog env names, so `_ping_specs` includes `anthropic:…`. With
  `env -u ANTHROPIC_API_KEY` the file is **9 passed**. Not a regression from the diff; the
  tests are just non-hermetic.
- The 1 other failure was `tests/test_safety_tasks_capture.py::test_downloaded_script_check_stays_fast_at_the_type_cap`
  (a timing assertion that failed under full-suite load); it passes when rerun.
- Previously documented pre-existing failures were not re-litigated here; in the tail run
  `tests/test_windows_policy.py` passed (0 failed in that batch).

---

## 7. Housekeeping

- `.perch/` is untracked (contains `PERCH.md`, `mcp.json`, `rules/`) — looks like tool/agent
  scaffolding rather than app content; decide whether to keep or ignore before committing.
- 118 git-status entries total; six old root analysis docs are deleted as part of the diff
  (`VOXCLICK-BEAT-LINE.md`, `-DEEP-DIVE-…`, `-GAP-ANALYSIS.md`, `-IMPROVEMENT-PLAN.md`,
  `-SPEED-AUDIT.md`, `-VS-LINE.md`). `PRIVACY.md`, `SECURITY.md`, `THIRD_PARTY_NOTICES.md`
  are new and untracked.
- The repo is still on `main` with no commit made for any of this work.

---

## 8. Suggested fix order (for when you're ready)

1. **Email matcher** (`tools/__init__.py:216-255`): require an anchored read-only inbox/sent
   intent, reject compound/draft/calendar sentences, take the count only from an explicit
   "last/latest N …" phrase, and add the negative test cases from §2.1.
2. **C# Guide walkthrough** (`AppState.cs:4872-4878, 4922, 6598-6613`): accumulate steps before
   starting the session, don't clear them from `StartGuideWalkthrough`, and accept `step`
   shapes without `w`/`h` (use a point + default size, matching `draw.py`).
3. **One confirmation UI**: disable the standalone `ConfirmWindow` when the inline card is
   active (or hide the inline card when `ConfirmRequested` is handled), and decide where
   "Always allow" lives.
4. **Wire `TargetWindowLock`** into `cli.py:3368` (capture at recording start, pass as
   `expected_lock`) and make `verify()` fail closed when `hwnd == 0`.
5. **Settings provider with custom base URL** (`SettingsWindow.cs:3654-3686`): always call
   `ApplyConnectionSettings` for the provider; only the base URL should be conditional.
6. **Smaller fixes**: `skills run` unknown-name handling + `routines run` reload + `activity`
   argparse dest collision; scheduled-task status from `desc["state"]` and `status="missed"` on
   missed; domain-safe repair boundary; restore the `confirm.reply` guard; kill/timeout the
   `claude -p` child; redact `StartupLog.Note` for child output; validate/re-validate MCP
   URLs (and reject `http://` for bearer tokens).
7. **Decide on the half-wired features**: either integrate `llama_local`, `LoopGuard`,
   `GoalStore`/`MemoryDreamer`/`NotificationEvaluator`, `routine_tool:` scopes and
   `NowPlayingService`/`TryPlayCue`/teleprompter, or remove them from the product surface
   until they are wired.
