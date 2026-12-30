# VoxClick — Interaction Map & Bridge Contracts

## 1. End-to-End Communication Topology

```
[React UI: NotchApp.tsx / App.tsx]
        │  window.chrome.webview.postMessage({ action, ... })
        ▼
[WebView2 Host: NotchWebWindow.cs / StudioWindow.cs]
        │  Calls AppState methods / BrainCli.RunAsync / EngineClient
        ▼
[C# Core: AppState.cs]
   ├──► [EngineClient.cs] ──(Loopback TCP NDJSON)──► VoxClick-windows.exe --serve (Rust)
   └──► [BrainCli.cs]     ──(Subprocess / JSONL)───► python -B -m voxclick.cli (Python)
        │
        ▼  Events back to UI:
        window.__voxclickDispatch({ type, ... })
```

---

## 2. Web → Host (`postToHost`) Action Inventory

### Actions Supported by `NotchWebWindow.cs`
| Action | Payload | Host Behavior | Gaps / Bugs Found |
| :--- | :--- | :--- | :--- |
| `notch_ready` | `{}` | Sets `_ready = true`, logs paint trace, calls `PushHostState()`. | None. |
| `notch_resize` | `{ open, expanded, hasDecision, hasPeek, sideOpen, activeTab }` | Snaps to 5 hardcoded sizes (`340×58`, `450×220`, `450×260`, `580×420/480`, `820×560`). | Ignores `expandedWidth` from drag-resize; 280ms fixed delay on close. |
| `submit_prompt` | `{ text, mode }` | Attaches `_pendingAttachments`, calls `_state.RoutePromptAsync(...)`. | None. |
| `attach_upload` / `remove` / `clear` | `{ name, dataBase64 }` | Saves/deletes files in `AppPaths.DataDirectory/attachments`. | Duplicates code in `StudioWindow.cs`. |
| `fetch_briefing` / `fetch_continuity` | `{}` | Runs `BrainCli.RunAsync("briefing")` / `("memory", "continuity")`. | Fired every time user switches to Home tab (`activeTab === 0`). |
| `set_exec_mode` | `{ mode }` | Maps to `InputMode` (`DryRun`, `Background`, `Guide`, `Drive`). | None. |
| `job_pause` / `job_stop` / `job_resume` | `{ id }` | Calls `_state.CancelActiveJob(...)` / `_state.ResumeAutonomousJob(id)`. | None. |
| `approval_respond` | `{ id, decision }` | Dispatches `approval_resolved` back to Notch. | **BUG**: Does NOT call `_state.AnswerConfirm(id, accept, always)`! (Unlike `StudioWindow.cs` lines 363-373). |
| `decision_reply` | `{ id, answer }` | **NOT HANDLED** in `NotchWebWindow.cs`! | Sent by `DecisionInbox` in `NotchApp.tsx` (line 1705), silently dropped by host. |
| `update_setting` | `{ key, value }` | Updates `blackout`, `voiceOn`, `voiceStyle`, `cuesOn`, `autoCollapse`, pushes state to Notch & Studio. | Missing `liteMode`, `learnSkillsAuto`, `approvalMode`, etc. |
| `open_studio` | `{}` | Calls `StudioWindow.EnsureShown(_state)`. | None. |
| `open_native_settings` | `{}` | Opens `SettingsWindow(_state)`. | Fragments UX away from Web UI. |
| `open_artifact` | `{ path, title }` | Opens via `StudioWindow.OpenArtifact` if file exists, else `Process.Start`. | None. |
| `ask_screen` | `{}` | Opens `AreaSnipOverlay`. | Callback `(_, _) => {}` is empty in `NotchWebWindow.cs` line 418! |
| `toggle_voice` | `{}` | Toggles `_state.VoiceOn`. | None. |
| `media_play_pause` / `media_next` | `{}` | Sends `VK_MEDIA_PLAY_PAUSE` (`0xB3`) / `VK_MEDIA_NEXT_TRACK` (`0xB0`). | No `media_prev` or volume/seek. |
| `play_cue` | `{ name }` | Calls `_state.PlayCue(name)`. | None. |

### Additional Actions Supported Only by `StudioWindow.cs`
- `studio_ready`, `complete_onboarding`, `reveal_artifact`, `print_artifact`, `view_job`, `view_artifact`, `fetch_data` (`runs`, `activity`, `artifacts`, `skills`, `schedules`, `memory`, `lessons`, `approvals`, `connections`, `privacy`, `usage`), `routine_action`, `skill_action`, `memory_action`, `approval_action`, `connection_action`, `open_external`.

---

## 3. Host → Web (`__voxclickDispatch`) Event Inventory

| Event `type` | Handled in `NotchApp.tsx` | Handled in `App.tsx` | Notes |
| :--- | :--- | :--- | :--- |
| `state` | Yes | Yes | Syncs `blackout`, `voiceOn`, `voiceStyle`, `captureMode`, `coreMode`, `jobs`, `cuesOn`, `autoCollapse`, etc. |
| `phase` | Yes | Yes | Updates `ThinkingLoader` phase text and done state. |
| `message` | Yes | Yes | Appends chat message (`You` / `VoxClick`). |
| `token` | Yes | Yes | Streams text delta; triggers closed `peek` in Notch when `!open`. |
| `result` | Yes | Yes | Finalizes message, artifacts, waiting state, toast. |
| `route` | Yes | Yes | Shows intent → execution routing pill; initializes `liveJob` if `execution === "job"`. |
| `plan` / `job` | Yes | Yes | Updates `AgentPlan` steps and `hostState.jobs`. |
| `artifact` | Yes | Yes | Adds to `liveArtifacts` and shows saved toast. |
| `approval` / `approval_resolved` | Yes | Yes | Shows/clears `ApprovalCard` with 60s deadline. |
| `decision` | Yes | Yes | Shows `DecisionInbox` card. |
| `listening` | Yes | No | Drives Notch mic waveform (`active`, `level`). |
| `peek` | Yes | No | Shows closed-Notch notification card. |
| `model` | Yes | Yes | Updates `UsageMeter` (`provider`, `input_tokens`, `output_tokens`). |
| `tool` | Yes | Yes | Updates `ToolCallCard` status (`running`, `success`, `error`). |
| `subagent` / `verification` / `viewer` / `job_detail` / `data` / `action_result` / `lesson` | No | Yes | Studio-only rich inspection events. |
| `error` / `done` | Yes | Yes | Updates status machine and timestamps. |

---

## 4. Keyboard & Pointer Interaction Gaps

1. **No `Escape` to collapse Notch**: Pressing `Escape` inside `NotchApp.tsx` only collapses `GooeyInput` (if focused), not the Notch itself.
2. **No `Ctrl+K` in Notch**: `CommandMenu` is only mounted in `App.tsx`.
3. **Click-through / Focus Trap**: Because `NotchWebWindow` has `WsExNoActivate`, clicking the Notch text input does not reliably bring OS keyboard focus to WebView2 unless the window is explicitly activated.
4. **Drag-to-Resize Mismatch**: Dragging the resize handle in expanded Chat (`startChatResize`) updates React state `expandedWidth`, which is not communicated to `NotchWebWindow.cs`.
