# What DeepSeek Harness does, and what VoxClick should steal from it

Notes after reading `deepseek-ai/deepseek-harness` (Dec 2026, MIT, developer preview).
Written to answer one question: we are VoxClick, an open-source Skydive alternative —
what does this repo have that we don't, and what is worth porting?

## 1. First, calibration: DSH is not a Skydive clone

DeepSeek Harness (`dsh`) is an **agent runtime / harness for developers**, not a
consumer voice agent. It is a TypeScript/Electron app built on the Cordis plugin
framework ("everything is a plugin"), with a Web UI on `127.0.0.1:3080`, a session
log, subagents, terminal/shell/fs/LSP/browser tools, and model routing. Its README
calls itself a **developer preview with breaking changes** and its `SAFETY.md` says
plainly it has **not been security audited**.

"Controlling the whole computer" is one capability family inside it — `packages/computer-use`
(CUA) — not the product. What it does differently from raw automation is worth
studying; the rest (Cordis, Electron shell, IM adapters) is a different product
category and mostly not for us.

Still, three things in DSH are ahead of VoxClick today: **the CUA object model and
consent ladder**, **real OS-level sandboxing of shell commands**, and **programmatic
tool calling (`run_code`)**. Those are the port targets.

## 2. Side-by-side

| Capability | DeepSeek Harness | VoxClick today | Gap |
|---|---|---|---|
| Desktop control | App/window handles, AX tree, `invoke(id)`, pointer as last resort; 4-level escalation ladder | Background (AX `#N`), Drive (coords), Guide, Dry-run — chosen globally per session | Per-action escalation level + typed errors |
| Per-app consent | Saved allow/deny grants, session grants, subagent inherits root decision, "Ask again" without interrupting live sessions | Confirmation rules + per-app notes; no app-level capability grant | Per-app grant store |
| Shell sandbox | `read-only` / `workspace-write` / `danger-full-access`, enforced by bwrap/Landlock (Linux), Seatbelt (macOS), restricted token + ACL (Windows); one-time escalation approval | `tools/shell.py`: cwd check + regex denylist + env scrub + timeout. No OS enforcement | **Largest gap** — regex is bypassable |
| Programmatic tool calls | `cua_run_code` / `run_code`: model writes TS against retained `cua` objects, one process per agent, fresh process on release | One command per line, streamed (`brain/loop.py`) | A batch/REPL lane for long tasks |
| Session truth | Append-only log; model context is *derived* from it; `request/header` + `request/context` logged per attempt; fork at turn boundary | `tools/session_log.py` exists, plus separate `runs/*.jsonl` timing logs and `recovery.jsonl` | Make the session log the source of the prompt context |
| Loop guards | `repeat-tool-reminder` + `timeout-policy` shipped by default | Action timeout/retry added in the realtime refactor; no repeated-call detector | Cheap, high value |
| Subagents | Scoped tools per agent, shared task board, consent inheritance, fork/resume | `tools/subagents.py`: bounded background workers running a tool list | Scoped tools + grant inheritance |
| Error model | `WINDOW_CHANGED`, `SCREENSHOT_REQUIRED`, `INPUT_BUSY`, `APP_ACCESS_DENIED`, `NATIVE_TIMEOUT`, `POINTER_OUTSIDE_WINDOW`, `ABORTED` | Ad-hoc errors in `act/executor.py` | Typed errors the model can act on |
| Held input | Tracks held keys/buttons, releases on abort, appends a reminder to the model | Esc-twice releases keys; no "still holding X" reminder | Reliability fix |
| MCP | `cua-mcp` profile: each connection owns an Agent with retained app objects, no root turn recorded | `voxclick mcp`: stateless tools | Retained per-connection state |
| Safety posture | Honest: not audited, use least privilege, prefer a VM | README makes stronger safety claims | Copy the honesty |

## 3. What to build, in priority order

### P0 — Kernel-enforced sandbox for `tools/shell.py`

DSH's model: every command runs under one of three policies —
`read-only`, `workspace-write` (default), `danger-full-access` — enforced by the OS,
not by string matching. A denied call can be retried only through a user-approved
one-time escalation, and enforcement fails closed.

VoxClick's `shell.py` only checks cwd, runs `DENY_TEXT` regexes, scrubs env vars and
caps timeout/output. Anything not matching a regex runs with full user privileges:
`python -c "import shutil; shutil.rmtree(...)"`, `cmd /c del /s /q ...`, a script
written to disk then executed, base64-encoded PowerShell, `curl ... | python`. The
regex is a speed bump, not a sandbox.

Do:
- Add `sandbox.py` with a policy enum and per-platform backends:
  macOS `sandbox-exec` (Seatbelt profile: read-only, or write under workspace + temp);
  Windows restricted token + job object (ACL limiting writes to workspace + private temp);
  Linux `bwrap` if present, else Landlock.
- Default `workspace-write`. `read-only` for anything that does not declare writes.
- One-time escalation: denied command returns a typed `SANDBOX_DENIED` with the path
  it needed; pipeline asks once; approval is scoped to that command, not sticky.
- Tests: a command that writes outside the workspace must fail even though it does
  not match `DENY_TEXT`.

### P0 — Typed errors, preflight, held-input tracking

Before an action, observe what DSH calls native state: Windows desktop lock, capture
availability, elevation status; macOS accessibility/screen-recording state and
pointer position. Return a structured error rather than a silent miss:

- `WINDOW_CHANGED` / `STALE_ELEMENT` — re-read the tree, do not retry blindly.
- `SCREENSHOT_REQUIRED` — absolute coordinates after a resize are refused until a
  new frame is captured.
- `INPUT_BUSY` — a button is held from a previous call with mismatched options.
- `APP_ACCESS_DENIED` / `APP_APPROVAL_UNAVAILABLE` (subagent asked for an app the
  root never approved).
- `ELEVATED_TARGET` — Windows window runs elevated; UIA input will not land.
- `POINTER_OUTSIDE_WINDOW` — system-input move refused before it starts.

And: every `hold` records what is held; on abort/cancel/error, release it and append
a one-line "still held: X" notice to the next model turn (DSH does exactly this for
`cua_run_code` programs).

### P1 — Escalation ladder instead of four global modes

Keep the modes as presets, but give the model a per-step level and make it climb
only when the lower level fails:

| Level | Mechanism | VoxClick equivalent |
|---|---|---|
| 4 | AX tree + `invoke`/`setValue`, no focus, no pointer | Background, `press #N` / `type #N` / `focus #N` |
| 3 | restore a minimized window in background | (missing — add) |
| 2 | activate the target app | (Background deliberately avoids this) |
| 1 | system mouse/keyboard | Drive |

- Default every step to the lowest level that can succeed; climb on a typed failure,
  not on the model's guess.
- Tie "allow system input" to a setting that **removes level 1 from the tool schema
  when off** (DSH: with the switch off the model cannot even see `useSystemInput`),
  so we do not spend tokens and turns on an option the gate will refuse.
- Guide stays what it is — it is our differentiator, DSH has no equivalent.

### P1 — Per-app consent store

`~/.voxclick/app_permissions.json` (or reuse the notes store's pattern):
`{app_id: {allow|deny, scope: session|always, granted_at, capabilities: [read, click, type]}}`.

Rules to copy from DSH:
- Consent precedes launch, observation, capture and input.
- Subagents/plan steps share the root session's decision; an app the root never
  approved fails with `APP_APPROVAL_UNAVAILABLE` instead of prompting in the middle
  of a background job.
- Approval times out (30 s default) → typed error, **no denial cached**, no replay.
- "Ask again" revokes an always-allow without interrupting a session already using it;
  revocation takes effect on the next call.
- Changing the grant invalidates retained target handles.

### P1 — `run_code`: programmatic lane for long tasks

This is the "do everything like Skydive" part, done the DSH way. The planner stops
being limited to one command per line: it can emit one `run_code` block (TS or Python,
scoped REPL) against bindings that expose our existing verbs — `cua.getApp`,
`window.getScreenshot`, `click`, `type`, `press`, `wait_for(condition)`, `tools.shell`.

- One inference for "for each of these 20 rows: open, edit, save, verify" instead of
  20 round trips. Verification becomes `await expect(...)` inside the program.
- Retained process per task/agent; memory dies with the process; a fresh process on
  release; abort kills the process and releases held input.
- Output capped; every underlying action still goes through `safety/gate.py` and
  the tool pipeline — the program is a transport, not a bypass.
- Register it as a `ToolSpec` in `tools/registry.py` so MCP clients get it too.
- This is also the answer to DSH's `ptc-runtime` without adopting Cordis.

### P2 — Session log as the single source of model-visible context

`tools/session_log.py` already exists; the brain loop does not derive its prompt
context from it. DSH's invariant is "model-visible means logged": every model request
is reconstructable from the log, `request/header` + `request/context` are appended per
attempt, history is derived (`deriveMessages`), and a turn can be forked.

Do: route `brain/loop.py`'s `build_context` through the session log; log the exact
frame hash, prompt sections and tool schemas sent per attempt; make `recovery.jsonl`
a projection of the log rather than a parallel file. This turns `VoxClick replay`,
snapshot tests and bug reports (see `VOICE-PIPELINE-DIAGNOSIS.md`) into exact
reproductions instead of timing tables.

### P2 — Loop guards

- **Repeat reminder**: hash `(tool, args, frame_id)`; on the third identical call,
  inject "same action failed twice, try another approach or ask" instead of burning
  tokens. DSH ships this as `repeat-tool-reminder`.
- **Timeout policy**: every tool declares a limit; on expiry return a clear
  `TOOL_TIMEOUT` result to the model rather than stalling the turn. We have
  `action_timeout_s` now; extend it to the registry.

### P3 — Smaller, still worth it

- **Scoped subagents**: `tools/subagents.py` workers get an explicit tool subset and
  inherit the parent's app grants; results land on the shared task board that
  `task add/activate/done` already writes to.
- **MCP retained state**: `voxclick mcp` keeps a per-connection target app/task handle
  so Claude Code can say "click the thing you just saw" without re-selecting.
- **Preflight in the Windows engine** (`clients/windows`): report desktop-locked,
  no-capture and elevated-window conditions before dispatch.
- **Honest safety doc**: adopt DSH's `SAFETY.md` tone — no audit, no guarantee,
  least privilege, prefer a VM for untrusted tasks — and soften README claims that
  imply the gate is a security boundary.

## 4. What not to copy

- **Cordis / everything-is-a-plugin**: our `tools/registry.py` + `plugins.py` already
  give the seam we need. Rewriting the brain as a TypeScript plugin tree buys nothing
  for a voice agent and costs the Python ML stack.
- **Electron desktop shell**: we have native WinUI 3 + Swift + Rust; DSH's Electron
  app is the heavier path.
- **Web-UI-first onboarding**: our tray + push-to-talk flow is the product.
- **IM adapters** (Telegram/QQ/Lark): interesting as a remote-control feature later,
  not a harness concern; a remote channel that can click on a home desktop also needs
  its own threat model first.
- **Their tool breadth** (LSP, browser, terminal, team board): we already have
  shell/files/subagents; breadth is not the gap, enforcement and reliability are.

## 5. The one-paragraph version

DSH is a developer harness, not a Skydive competitor, but its computer-use layer is
a cleaner design than ours: app handles instead of coordinates, a least-disruptive
escalation ladder, per-app consent that subagents inherit, typed errors, held-input
tracking, and a scoped REPL so the model can write a program instead of issuing one
command at a time. Its sandbox is the real thing — OS-enforced read-only /
workspace-write / full-access with one-time escalation — while our shell tool is a
regex and a cwd check. Port the sandbox first (it is a security hole today), then the
error model and escalation ladder, then the consent store and `run_code` lane; make
the session log the source of prompt context and add the two loop guards. Do not
port the plugin framework or the Electron shell.
