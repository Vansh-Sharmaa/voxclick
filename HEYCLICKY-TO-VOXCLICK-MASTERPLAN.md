# HeyClicky → VoxClick Master Blueprint (UI/UX, Backend & Agent Architecture)

> **Purpose:** Complete reverse-engineered reference of **HeyClicky** (`HeyClickyApp\current\` + `HeyClicky\`) mapped onto **VoxClick** (`d:\freefall\VoxClick`) — covering every UI/UX detail, Notch micro-interaction, 2D/3D drawing engine, PDF/Excel/Markdown viewer, Two-Brain backend (`OneBrain` + `AgentHarness`), `BrowserBridge`, and where **VoxClick** already surpasses HeyClicky.

---

## 1. Where VoxClick Is Already Stronger Than HeyClicky

| Dimension | HeyClicky | VoxClick Advantage |
| --- | --- | --- |
| **Model & Privacy Lock-In** | Cloud-hosted (`gpt-6.2-sol` / `gpt-6-luna`), auth/billing gated | **100% BYO-key + Local-first**: OpenAI, Anthropic, Gemini Live, OpenRouter, Codex, Ollama, `llama-local`, plus one-toggle **Blackout Mode** (`blackout.py`) blocking all network tools & forcing local STT/LLM |
| **Speech Recognition** | Local/cloud fixed pipeline | **Parakeet v3 + Whisper-local + early-STT + multi-language (`stt_language`) + Voice ID** |
| **Safety & Reversibility** | `<WAIT_FOR>` + basic prompts | **ActionPolicy**, **Killswitch (`Esc`×2)**, **WorkspaceConfinement**, **sensitive_redact**, **ApprovalStore**, and **RCSAL (L0–L3 reversibility ladder)** |
| **Memory & Self-Learning** | Per-job `.clicky/memory.md` | **SQLite FTS5 + 45-day Temporal Decay with Immunity**, **Entity Continuity**, **ReflectionAgent** (learns from corrections & failures), **Daily Diary + Morning Briefing**, **Local Document RAG** |
| **3D Explanations** | `ThreeStage` / `FigureRenderer` | **Live 3D Lesson Stage (`explain3d.py` + `lesson.html` + `LessonStagePanel`)** with interactive orbit/zoom, live `CODE` panel, and replayable `LessonBundle`s |

---

## 2. HeyClicky Full Architecture Reference (Reverse-Engineered)

### 2.1 UI / UX & Notch Architecture (`.NET 9 + WinUI 3 + Win2D + DirectComposition`)
- **Code-built WinUI 3 (0 `.xbf` files)**: Instant startup, zero XAML reflection overhead.
- **Notch Shell (`NotchView`, `NotchGeometry`, `NotchSilhouette`)**:
  - 4-state morph: `FloatingSliver` (idle) → `CompactPill` → `PeekSurface` → `OpenIsland`.
  - **Multi-monitor follow**: `FollowCursorDisplay` + `MoveOpenNotchToHoveredDisplay`.
  - **In-Notch Tabs (`NotchTabSwitcher`)**: `Home` (`MorningDeckRolodex` + `StarterCards`), `Chat` (`NotchChatComposer` + `NotchFullReply` + `NotchChatResizeGrip`), `Jobs` (live background job chips), `Settings` (top-6 instant toggles).
  - **Corner Glow & Working Sweep (`NotchCornerGlow`, `NotchWorkingSweep`)**: Color-coded perimeter bloom (Listening blue, Working amber/cyan, Done/Private emerald, Error red).
  - **Micro-SFX (`AudioCueBank`)**: `whoosh`, `tuck`, `page-turn`, `sparkle`, `ding`, `nope` (<20ms cached WAVs).
- **Unified Workspace (`HeyClickyWindow`, `heyclicky-window.json`)**:
  - Single 3-pane window: `{sidebar, chat_stream, document: 520}` — eliminates scattered popup windows.
  - **Click-Through Screen Overlay (`SkiaScreenOverlay`)**: Catmull-Rom smooth `pen`/`marker`/`ring`/`box`/`arrow`/`label` marks with `StaleScreenWatch` (auto-clears on user click or scroll).

### 2.2 In-App Document, Excel & PDF Viewers
- **Custom zero-bloat parsers & renderers**:
  - **Excel / CSV / TSV**: Multi-sheet tabbed grid (`SpreadsheetGridLayout` / `DocumentViewerPanel.cs`).
  - **Markdown / DOCX**: Headings, tables, and fenced code blocks (`MarkdownViewerParser`).
  - **PDF**: Page-by-page extracted text cards + optional `WebView2` visual PDF toggle.

### 2.3 Two-Brain Backend (`OneBrain` + `AgentHarness`)
- **`OneBrain` (Voice/Screen Companion)**: Handles fast Q&A, screen guidance (`step(n); say("...");`), and calls `sessions_spawn` for heavy multi-step work.
- **`AgentHarness` (`JobWorkspace` + `AutonomousJobRunner`)**:
  - Isolated per-job folder: `<data_dir>/jobs/<slug>-<id>/` (`output/`, `tmp/`, `.clicky/memory.md`, `report.md`, `events.jsonl`, `steps.jsonl`, `WORK.md`).
  - **Parallel Tool Execution**: Multiple `web_search` / `fetch_url` / file calls in one turn execute concurrently (`asyncio.gather` / `Promise.allSettled`).
  - **Structured Output Contract**: `<ANSWER>`, `<ARTIFACTS>`, `<NEXT_ACTIONS>`, and `<WAIT_FOR>` (pauses cleanly for user login/input).

### 2.4 Live Chrome Control (`BrowserBridge`)
- **MV3 Chrome Extension + Native Messaging (`com.voxclick.browser`)**: Controls the user's already-signed-in Chrome tabs (`list_tabs`, `read_page`, `click_selector`, `type_selector`, `scroll`) without requiring `--remote-debugging-port`.

---

## 3. Implementation Status & Next Upgrades

### Already Implemented in VoxClick
- [x] `NotchSprings.cs`, `VectorNotchWindow.cs` (4 tabs, Rolodex, WorkingSweep, CornerGlow, ResizeGrip, FollowCursorDisplay, Blackout `PRIVATE` badge)
- [x] `AudioCueBank.cs` (synthesized micro-SFX)
- [x] `SkiaScreenOverlay.cs` + `OverlayManager.cs` (`pen`, `marker`, `ring`, `box`, `arrow`, `label`, `StaleScreenWatch`)
- [x] `WorkspaceWindow.cs` + `DocumentViewerPanel.cs` + `LessonStagePanel.cs` + `Attach` button
- [x] `SettingsLivePreview.cs` + `SettingsWindow.cs` (live `MascotFace` preview, `Blackout`, `VoiceStyle`, `FeatureRealtimeVision`, `Advanced` expanders)
- [x] `job_workspace.py`, `autonomous_job.py`, `lesson_bundle.py`, `documents.py` (`read_document_structured`)
- [x] `clients/chrome-extension/` + `browser_bridge.py` + `BrowserBridgeClient.cs`
- [x] `latency_roadmap.py` (`CAVIC`, `SDV`, `RCSAL`) + `RealtimeVisionSession.cs`

### Implemented (Final Polish Complete)
- [x] **Parallel Tool Execution + `<WAIT_FOR>` + `.clicky/memory.md` in `autonomous_job.py`** (concurrent `asyncio.gather` tool batches like HeyClicky's `Promise.allSettled`, plus durable job memory & wait state)
- [x] **Unified Popup Suppression in `AppState.cs` & `WorkspaceWindow.cs`**: When `WorkspaceWindow` is open, route `ResultCard` and `OpenDocumentViewer` strictly inside `WorkspaceWindow` (no redundant popup windows) and show a live running job chip that updates in place when complete.
