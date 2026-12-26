# OpenSky 0.9.17 review — what's new and what VoxClick should take

Read on 2026-12-27 against `github.com/saadkamal/opensky` (`main` = `7df710b`, tag
`v0.9.17`) and compared with the local clone at `D:/freefall/opensky`
(`0d42ee6`, `v0.9.7`, 2026-12-20).

**Delta:** 542 commits, 360 files, +42,329 / −3,883. Releases v0.9.8 → v0.9.17.

---

## 1. What is actually new in OpenSky (v0.9.8 → v0.9.17)

Grouped by area; only the parts that matter to VoxClick's feature set.

### Workflows (the big one for us)

- **Learn a workflow by doing it** (`app/workflow-learning.js`, new):
  `learn workflow <name>` → do the steps → `review workflow` shows a draft
  `save workflow <name> ["...", "..."]` → `cancel workflow`. Steps are templated:
  typed text becomes `{{text}}` / `{{text2}}`, a clicked control becomes
  `{{control}}`, navigation keys / open / wait stay literal. Unsupported,
  interrupted or unverified steps discard the whole draft. Cap: 8 steps.
- **Named inputs in workflow templates** (`app/workflows.js` `compile()` / `bind()`):
  - `save workflow <name> ["step", "step"]` JSON-list form;
  - `type "{{text}}"`, `click {{control}}`, `type "{{text}}" into {{control}}`;
  - placeholders must be a whole input (mixed `Hello {{name}}` is refused);
  - one input: `with <value>`; several inputs: `with {"text": "...", "control": "..."}`;
  - `click <control name>` / `wait for <name>` / `expect ... <name>` resolve
    against the live accessibility table at replay time, never saved ids/coords.
- `press next` in a saved workflow stays Page Down (only spoken/typed "press
  next" became a button click) — #844.

### Desktop control / verification

- **Scroll verification by pixel motion** (`app/controls/outcome.js`, 317 lines):
  column-sampled motion voting around the wheel; distinguishes a real scroll
  from clocks/carets/hover; returns null when it can't tell. `scroll-limit`
  stops comparing after 250 ms.
- **Click effect elsewhere in the window** (`effect-elsewhere`): a click can
  count when the rest of the window changed and settled (calculator display,
  next month) even if the area around the click didn't.
- **Wait for a dialog to close** after a press on Windows (`win-dialog`),
  **main mouse button when Windows has swapped buttons** (`swapped-buttons`),
  **don't wait before every Windows screenshot** (`windows-pace`).
- **One window only** (`app/window-only.js`, new): privacy pin to the exact
  focused native window; every driver call re-checks pid+frame+display; only
  typing, navigation keys and verified buttons are allowed. `use this window`.
- **`check my computer`** (`app/diagnostics.js`, new): local probes for capture,
  display size/scale, focus, pointer, voice — no clicks/recordings.
- **Native Windows UIA helper** (`app/controls/windows-helper.cs`, new) replacing
  the PowerShell UIA path; Windows ARM64 helper builds.
- **Named click guard** (`named-click`): don't click the mouse position when an
  AI names a target without a place.
- **Self-correction** (`live-correction`, `second-correction`): after a plan that
  can't run or an empty reply, the AI can correct repeatedly instead of stopping.
- **"Look again"** (`look-again`): re-inspect the result without new input.
- **Longer model thinking** (`long-thinking`): streamed reply cap raised to
  16 MB total / 1 MB per event (was ~3,700 chunks) — a reply with long thinking
  was being dropped.
- **Ask less** (`ask-less`): cookie-consent "Accept all"/"Allow all cookies" no
  longer trips the "agree/terms" approval classifier.

### Input / language / voice

- **Number words** (`click three dots` ≠ numbered selection) — `numbers.js`.
- **Time/number in numbered controls** (`click 10:30 AM` matches the label).
- **Stop in 60+ languages** (`stop-in-every-language`) in `phrases.json`.
- **Local punctuation** (`local-punctuation`), **typed text vs line**
  (`typed-text`), **spoken workflow** (`spoken-workflow`).
- **Screen reader labels** for replies (`screen-reader`).

### Networking / reliability

- **System proxy discovery** (`app/proxy.js`, new): asks the OS where each
  address goes, follows VPN/proxy tools; HTTPS only via proxy, loopback direct.
- **Own server** (`own-server`): HTTP allowed on private IPs and `.local`,
  model list is tested lazily, clearer wording for the server's own errors.
- **Certificate errors named** (`certificates.js`, `certificate-words`,
  `system-certificates`): say when it's the certificate, not the network.
- **Durable file writes** (`save-file.js`, new): fsync before rename so a power
  cut can't leave a zero-filled settings/workflow file.
- **Download carries on**, **settings survive power cut**, **login after update**.
- **Why it stopped** (`why-it-stopped`): say the real cause (AI refused, quota,
  busy server) instead of "check your internet or sign in".
- **Idle detection** (`idle.js`, `x11-idle.js`) for X11 idle tracking.

### Platform work (Mac / Linux) — not portable to VoxClick's Windows focus

- Mac: button-in-sheet presses, swapped-button fix, window-only, crash guard.
- Linux: X11 keys/capture/idle, GTK4/Qt AT-SPI, PipeWire portal, Hyprland.
- Windows: ARM64, signed helper, remote-desktop key note, UIA helper.

---

## 2. Already covered in VoxClick (nothing to port)

| OpenSky 0.9.17 | VoxClick today |
|---|---|
| `check my computer` | `voxclick doctor` (`cli.py`) + `VOXCLICK-HEALTH-CHECK.md` |
| Saved workflows + `wait` / `wait for` / `expect` controls | `workflows.py` (OpenSky 0.9.7 parity) |
| Remember a successful run (`remember how to do this`) | `session._remember_last_run`, `skills.py` |
| Numbered elements / accessibility table | `elements.py`, `press #N` |
| Approval presets, per-app notes, target allow-list | `safety/gate.py`, `app_notes.py`, `safety/targets.py` |
| System proxy for HTTP | Python `httpx` honours `HTTP(S)_PROXY` / `NO_PROXY` already |
| Certificate / error wording | `redact.py`, `providers/_http.py` (separate wording, not this diff) |
| Repeated-click / no-effect skip | `brain/loop.py` repeat guard (lines ~1215–1248) |

## 3. Ported into VoxClick in this pass

### A. Workflow learning + named-input templates (OpenSky 0.9.8+ `workflow-learning.js` + `workflows.js`)

New module `src/voxclick/workflow_learning.py`:

- `learning_command(text)` — `learn workflow <name>`, `review workflow`,
  `cancel workflow`; malformed variants return `invalid` and are answered
  locally (never sent to a model). Optional `voxclick,` / `please` prefix and
  trailing punctuation are tolerated.
- `WorkflowLesson` — turns executed command lines into template steps:
  - `type "..."` → `type "{{text}}"` (`{{text2}}`, …)
  - `click <control>` → `click {{control}}`
  - `type "<text>" into <control>` → `type {{text}} into {{control}}`
  - `press` only for navigation keys/combos (tabs, address bar, zoom, arrows,
    page up/down, enter, escape, select-all …)
  - `open "..."`, `wait <ms>` literal
  - any other action (pointer click, scroll with coordinates, drag, unknown
    key combo, hover) discards the whole draft; cap 8 steps; wait-only drafts
    produce no draft.

`src/voxclick/workflows.py`:

- Named inputs `{{field}}` (plus legacy `{{arg}}` as a field named `arg`).
  One input → `with <value>`; several → `with {"text": "...", "control": "..."}`
  (exact keys, non-empty text, ≤ 5000 chars, no line breaks).
  Typed values are re-quoted with `quote()`; control values must be a plain
  visible name (1–96 chars, not an id/number/coordinate).
- Placeholders are only valid as a whole input; `type "Hello {{name}}"` and
  mixed lines are refused ("use a separate input such as type {{query}}").
- `save workflow <name> ["step", ...]` JSON-list form, stored canonically as
  `step; step` (steps in JSON form may not contain `;`).
- New control-by-name steps: `click <name>`, `type "<text>" into <name>`
  (validated; resolved at run time).
- `WorkflowStore._write` now flushes + fsyncs before `os.replace` (power-cut
  fix from `save-file.js`).

`src/voxclick/brain/loop.py`:

- `_resolve_named_step(line, table)` rewrites `click <name>` → `press #N` and
  `type "<text>" into <name>` → `type #N "<text>"` against the turn's element
  table just before parsing. Missing or ambiguous names fail closed (no
  pointer fallback, no input sent).

`src/voxclick/server/session.py`:

- `self.lesson` state; `maybe_learn_workflow` handles learn/review/cancel and
  emits a `say` notice (review shows the `save workflow …` draft to edit/save).
- `_lesson_lines` / `_lesson_observe` record executed steps from the timing
  log of every route (instant, local, planner), ignoring replies/notes/
  drawings, mapping element ids back to visible control names via
  `timing.extra["element_name"]`, and discarding on any failed/unverified step.
- Saving the matching workflow clears the lesson; running a saved workflow
  while learning discards the draft; `stop()` clears the lesson.
- New tests: `tests/test_workflow_learning.py` (26 tests) — grammar, lesson
  rules, expansion/binding, named-step runner resolution (click / type-into /
  fail-closed), session learn→review→save flow, discard-on-failure, cancel.

Usage:

```text
learn workflow find-text
press cmd+f
type ferry tickets
review workflow
save workflow find-text ["press cmd+f", "type {{text}}", "press return"]   ← edit & send
run workflow find-text with train times
```

## 4. Worth doing next (not done in this pass)

1. **`check my computer` as a chat command** — VoxClick only has the CLI
   `doctor`; a bar command needs the client to run the probes (capture, display,
   focus, pointer, voice) and report rows. Medium effort, needs Rust/C# + protocol.
2. **Scroll verification by pixel motion** (`outcome.js`) — port the column
   sampling/voting to Python in `capture/ring.py` or the Rust engine. High value
   for "scroll did nothing" cases; the reference is 317 lines of dense JS.
3. **One window only** — the biggest new privacy feature, but it touches
   capture, the Rust engine, the protocol and the GUI; should be its own pass.
4. **Streamed-reply cap audit** — check VoxClick's provider stream buffers for a
   per-reply cap that long thinking could hit (`long-thinking` bug class).
5. **fsync-before-rename everywhere** — `shortcuts.py`, `skills.py`,
   `guide_walkthroughs.py`, `approvals.py`, `app_notes.py` still use plain
   `os.replace`; reuse the same 4-line flush pattern.
6. **Cookie-consent approval exception** — evaluate against VoxClick's
   `safety/gate.py` classifier ("ask before accepting cookies" false positive).
