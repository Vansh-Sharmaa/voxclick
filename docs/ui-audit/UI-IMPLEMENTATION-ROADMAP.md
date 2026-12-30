# VoxClick — UI Implementation Roadmap & Risk Register

## 1. Phased Implementation Plan

### Phase 2: Bridge Fixes & Notch-First Stabilization (High Impact, Low Risk)
- **Fix broken Notch host wiring** in `NotchWebWindow.cs`:
  - Forward `approval_respond` to `_state.AnswerConfirm(id, accept, always)`.
  - Handle `decision_reply` and forward to `_state`.
  - Wire `ask_screen` (`AreaSnipOverlay`) callback so snipped region attaches to Notch prompt.
- **Fix Win32 focus/activation** in `NotchWebWindow.cs`:
  - Keep `WsExNoActivate` when collapsed (`!open`), remove it and call `Activate()` when `open === true`, restore on collapse.
- **Exact Geometry Sync**:
  - Replace hardcoded 5-size `ResizeAndCenter` table with `ResizeObserver`-driven `{ width, height }` from `NotchApp.tsx` (clamped to display work area).
- **Keyboard Ergonomics**:
  - Add `Escape` to collapse Notch, `Ctrl+K` command menu inside Notch, and `<MotionConfig reducedMotion=...>` at React root.

### Phase 3: Design System Unification & Notch Polish
- Refactor `NotchApp.tsx` out of its 1,803-line monolith into modular tab components (`NotchHeader`, `HomeTab`, `ChatTab`, `JobsTab`, `SettingsTab`, `PeekSurface`).
- Replace hardcoded dark Tailwind classes in `NotchApp.tsx` with `index.css` semantic CSS tokens (`--bg-primary`, `--aui-*`, `--accent`) so Light, Dark, High Contrast, and Accent themes apply identically to Notch and Studio.
- Raise sub-11px Notch typography to desktop-legible `11px–13px` and remove nested scrollbars where possible.
- Consolidate icon usage to one library (`@remixicon/react` or `lucide-react`).

### Phase 4: Unified Workspace & Settings Convergence
- **Eliminate duplicate Voice HUD**: Suppress `VoiceOverlayWindow` when `NotchWebWindow` is active so voice listening/transcripts/answers render natively inside the Notch.
- **Shared State Sync**: Ensure `NotchApp` and `StudioWindow` (`App.tsx`) stay synchronized on active conversation, jobs, and `uiPrefs`.
- **Migrate Native Settings**: Move remaining native-only controls from `SettingsWindow.cs` (audio device picker, global hotkey recorder, startup toggle) into `StudioWindow` (`settings` route) via WebView2 bridge actions, making `"All settings"` open Studio's `settings` view instead of a third native window.
- **Decommission Legacy UI**: Keep `NotchDockWindow`, `CommandBoxWindow`, `WorkspaceWindow`, and `SettingsWindow` strictly as `--no-web` / missing-bundle fallbacks (or archive after verification).

---

## 2. Files That Must Not Be Changed Casually (High-Risk Seams)

| File | Why It Is Critical | Guardrail |
| :--- | :--- | :--- |
| `clients/windows-gui/src/AppState.cs` | 10,277-line central state machine orchestrating voice, engine TCP, Python CLI, approvals, and job execution. | Only add/fix clean bridge hooks; never refactor core voice/routing state machines casually. |
| `clients/windows-gui/src/EngineClient.cs` | Loopback TCP NDJSON protocol to Rust `VoxClick-windows.exe --serve`. | Do not alter message schemas or reconnect/backoff logic. |
| `clients/windows-gui/src/BrainCli.cs` | Spawns Python `voxclick.cli` with resolved provider credentials and env vars. | Preserve `BuildEnvironment` and `CreateStartInfo` contracts. |
| `clients/windows-gui/src/OverlayManager.cs` & `SkiaScreenOverlay.cs` | Win32 `WS_EX_LAYERED \| WS_EX_TRANSPARENT` click-through screen annotations and `WdaExcludeFromCapture`. | Never replace with WebView2; keep native Win32/Skia. |
| `clients/windows-gui/src/SystemTrayManager.cs` | Global Win32 `RegisterHotKey` (`Talk`, `Open`, `Stop`) and tray icon lifecycle. | Preserve hotkey registration and `ShowSignal` single-instance activation. |
| `clients/windows-gui/src/Program.cs` | Single-instance mutex, `DispatcherQueue` bootstrap, and `--doctor` diagnostics. | Keep startup sequence and fallback checks intact. |
| `src/voxclick/cli.py` & `src/voxclick/*.py` | Python AI brain, routing, jobs, memory, routines, and safety gates. | Do not break CLI JSON/JSONL output schemas consumed by `BrainCli` and `StudioWindow`. |
