# VoxClick — UI Screen & Component Inventory

This inventory documents every existing screen, window, panel, dialog, overlay, and major reusable component observed in `clients/web/src/` and `clients/windows-gui/src/`.

---

## 1. Web Frontend (`clients/web/src/`)

### 1.1 Entry & Shell
| Item | File Location | Purpose | Current Design & Interactions | Dependencies | Problems & Limitations | Potential Improvements |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Root Router** | `clients/web/src/main.tsx` | Switches between Studio (`App`) and Notch (`NotchApp`) via `?view=notch`. | Query-param check at mount. | `App.tsx`, `NotchApp.tsx`, `index.css` | Two separate React trees/states; no shared store or cross-window sync. | Unify state or synchronize via host broadcast + shared design tokens. |
| **Host Bridge** | `clients/web/src/bridge.ts` | Typed `StudioHostEvent` union and `postToHost(action, data)` over `window.chrome.webview.postMessage`. | Dispatches to `window.__voxclickDispatch`. | WebView2 runtime | No request/response correlation IDs; silent no-op outside WebView2. | Add typed RPC wrapper with optional dev mock mode. |
| **Notch Shell** | `clients/web/src/NotchApp.tsx` | Top-center Dynamic Island UI with 4 tabs (`Home`, `Chat`, `Jobs`, `Settings`), closed peek cards, approval cards, and toast. | Dark `#09090b` capsule (`DynamicIsland`), `DirectionAwareTabs`, `GooeyInput`, `SidePanel`, drag-to-resize handle in expanded mode. | `motion`, `react-use-measure`, `@remixicon/react`, `affectui/*`, `ui/*` | Hardcoded dark colors; `1803` lines in one file; `expandedWidth` resize not synced to host window; missing `Escape` to collapse. | Decompose into tab modules; bind to CSS theme tokens; sync exact dimensions to host. |
| **Studio Shell** | `clients/web/src/App.tsx` | Full 1240×800 workspace with collapsible sidebar, 12 routes, composer, slash commands, `Ctrl+K` `CommandMenu`, and `ViewerPane`. | CSS-variable themed (`dark`/`light`/`high-contrast`/accents), `2076` lines. | `Screens.tsx`, `Viewer.tsx`, `affectui/*`, `CommandMenu` | Overlaps heavily with `NotchApp` (`Chat`, `Jobs`, `Settings`) and native `SettingsWindow.cs`. | Position as the unified expanded Drawer/Workspace view or share components with Notch. |

### 1.2 Studio Screens (`clients/web/src/studio/Screens.tsx` & `Viewer.tsx`)
All 11 non-chat routes are rendered inside `Screens.tsx` (`2402` lines):
- **`inbox` (Agent HQ)**: Groups jobs by Needs You / Running / Done / Stopped; inline `ApprovalCard`s; Pause/Stop/Resume/View actions.
- **`runs` (Conversations & Runs)**: Displays `runs` and `activity` tables fetched via `fetch_data`.
- **`artifacts` (Artifacts)**: Lists deliverables across job workspaces; opens in `ViewerPane` or Explorer.
- **`skills` (Skills & Workflows)**: Install skills from URL (with preview), run/edit workflows, toggle `learnSkillsAuto`.
- **`schedules` (Schedules & Routines)**: CRUD for recurring routines (`add`, `edit`, `pause`, `resume`, `run`, `delete`).
- **`memory` (Memory & Lessons)**: Manage durable facts (`add`, `edit`, `accept`, `reject`, `delete`) and clear learned lessons.
- **`permissions` (Permissions & Autonomy)**: Autonomy dial, Blackout toggle, per-tool allow/ask, saved `ApprovalScope`s.
- **`models` (Models & Usage)**: Fast/reasoning model config, fallback chain, `UsageMeter` breakdown.
- **`integrations` (Integrations)**: MCP servers, browser bridge, email/calendar connectors.
- **`settings` (Settings)**: Voice, persona, notch behavior (`cuesOn`, `autoCollapse`), theme (`dark`/`light`), high-contrast, reduced motion, compact density, accent color, plus button to open native `SettingsWindow`.
- **`onboarding` (Setup Guide)**: Guided setup stepper inside Studio.
- **`ViewerPane` (`clients/web/src/studio/Viewer.tsx`)**: Resizable right-hand 3-tab pane (`Document` preview for markdown/code/images/media, `Job` detail inspector, `Lesson` live stage).

**Limitations of `Screens.tsx`**: Monolithic 2,402-line file; all screens share a single `data` dictionary without per-screen error boundaries or optimistic updates.

### 1.3 Reusable Web Components (`clients/web/src/components/`)
| Category | Components | File Location | Notes |
| :--- | :--- | :--- | :--- |
| **UI Primitives** | `DynamicIsland`, `DirectionAwareTabs`, `SidePanel`, `GooeyInput`, `CommandMenu`, `Markdown`, `CodeBlock` | `clients/web/src/components/ui/` | Built with `motion` + `react-use-measure` + Tailwind v4. `CommandMenu` has full keyboard navigation (`ArrowUp`/`Down`/`Enter`/`Escape`) but no focus trap. |
| **affectUI** | `ThinkingLoader`, `ToolCallCard` / `ToolCallGroup`, `DecisionInbox`, `ApprovalCard`, `AgentPlan`, `ProgressTracker`, `ChangeSummary`, `SmartRecommendation`, `ArtifactChip`, `UsageMeter`, `SegmentedControl`, `Switch`, `ActivityLog`, `ToastStack` | `clients/web/src/components/affectui/*-clean.tsx` | Self-contained, clean components using `--aui-*` CSS tokens. Note: `NotchApp.tsx` overrides dark surfaces around them rather than letting `--aui-*` drive everything uniformly. |

---

## 2. Windows GUI Native Windows & Overlays (`clients/windows-gui/src/`)

| Window / Class | File Location | Purpose | Current Design & Interactions | Dependencies | Status / Overlap |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`NotchWebWindow`** | `NotchWebWindow.cs` (703L) | Primary WebView2 host for `NotchApp.tsx` (`?view=notch`). | Transparent, borderless, topmost, `WsExToolWindow \| WsExNoActivate`, `WdaExcludeFromCapture`. | `AppState`, `StudioWindow`, `BrainCli` | **Active primary**. Has `WsExNoActivate` focus issue & missing `approval_respond` wiring. |
| **`StudioWindow`** | `StudioWindow.cs` (1416L) | Primary WebView2 host for `App.tsx` (`1240×800`). | Standard WinUI 3 window hosting React Studio + full CLI data bridge. | `AppState`, `BrainCli`, `SettingsWindow` | **Active**. Overlaps with `WorkspaceWindow` & `SettingsWindow`. |
| **`SettingsWindow`** | `SettingsWindow.cs` (6164L) | Native WinUI 3 settings window (`860×620`) with sidebar + Save/Cancel footer. | Monochrome `UiKit` / `ThemePalette` design; custom titlebar drag region. | `AppState`, `SettingsManager`, `ThemeManager` | **Active** (launched by `"All settings"` in Notch & Studio). Duplicates `App.tsx` Settings/Models/Permissions/Integrations. |
| **`NotchDockWindow`** | `NotchDockWindow.cs` (1330L) | Native WinUI 3 Dynamic Island fallback when web bundle is absent. | Drives `VectorNotchWindow` on VSync; 4 native tabs. | `VectorNotchWindow`, `NotchTaskStore` | **Fallback** (only instantiated in `Program.cs` if `!StudioWindow.HasWebBundle()`). |
| **`VectorNotchWindow`** | `VectorNotchWindow.cs` (4708L) | Pure Win32 `UpdateLayeredWindow` + SkiaSharp vector notch. | Per-pixel alpha, mascot visor, spring physics (`NotchSprings.cs`), lyrics/music. | `SkiaSharp`, `NotchSprings`, `SkiaLyricsRenderer` | **Mixed**: Still called by `AppState.cs` (`SetBlackout`, `SetToolStatus`) and `VoiceOverlayWindow.cs` even when `NotchWebWindow` is active! |
| **`WorkspaceWindow`** | `WorkspaceWindow.cs` (1339L) | Native WinUI 3 3-pane split workspace (`1320×820`). | Sidebar + conversation + `DocumentViewerPanel`/`LessonStagePanel`. | `DocumentViewerPanel`, `LessonStagePanel` | **Fallback** when `StudioWindow.HasWebBundle()` is false. |
| **`CommandBoxWindow`** | `CommandBoxWindow.cs` (2237L) | Native WinUI 3 command palette (`720×560`). | Mode pills, inline confirmation, recent tasks, live steps. | `AppState`, `UiKit` | **Fallback** when web bundle is absent. |
| **`VoiceOverlayWindow`** | `VoiceOverlayWindow.cs` (1437L) | Always-on-top monochrome voice/answer HUD pill. | Click-through (`WS_EX_TRANSPARENT`), `MascotFace`, 11-bar waveform, answer card. | `OverlayManager`, `VectorNotchWindow` | **Active** via `OverlayManager` during voice turns. |
| **`ConfirmWindow`** | `ConfirmWindow.cs` (189L) | Modal-like native approval dialog (`480×360`) with countdown. | Shown when `InlineConfirmEnabled == false`. | `AppState`, `UiKit` | **Fallback** for background mode. |
| **`ActionConfirmWindow`** | `ActionConfirmWindow.cs` | Native action confirmation popup. | Lightweight confirm prompt. | `UiKit` | Legacy/utility. |
| **`OnboardingWindow`** | `OnboardingWindow.cs` (1293L) | 8-step native onboarding wizard (`560×720`). | `MascotFace`, numbered progress rail, permissions/models/voice/shortcuts. | `OnboardingManager`, `AppState` | **Active** on first run (`OnboardingManager.ShowIfNeeded()`), even though `App.tsx` also has an `onboarding` route! |
| **`TodayWindow`** | `TodayWindow.cs` (212L) | Read-only daily briefing snapshot (`640×640`). | Fetches `today.py` over local control channel. | `AppState` | Legacy/fallback (launched from `CommandBoxWindow`). |
| **`RunHistoryWindow`** | `RunHistoryWindow.cs` | Native run history viewer. | Reads `RunHistoryStore`. | `AppState` | Legacy/fallback (launched from `CommandBoxWindow`). |
| **`DocumentViewerWindow`** | `DocumentViewerWindow.cs` | Standalone window wrapping `DocumentViewerPanel`. | Hosts `DocumentViewerPanel`. | `DocumentViewerPanel` | Legacy/fallback. |
| **`LessonStageWindow`** | `LessonStageWindow.cs` | Standalone window wrapping `LessonStagePanel`. | Hosts `LessonStagePanel`. | `LessonStagePanel` | Legacy/fallback. |
| **`AppCatalogWindow`** | `AppCatalogWindow.cs` | Native app catalog browser. | Displays `AppCatalog`. | `AppCatalog` | Legacy/fallback (launched from `CommandBoxWindow`). |
| **`ResultCardWindow`** | `ResultCardWindow.cs` (244L) | Standalone structured result card (`560×620`). | Fallback when neither `StudioWindow` nor `NotchWebWindow` is open. | `UiKit` | **Fallback**. |
| **`AreaSnipOverlay`** | `AreaSnipOverlay.cs` | Fullscreen region snip selector. | Triggered by `ask_screen` from Notch & Studio. | WinUI 3 Window | **Active utility**. |
| **`CircleLassoWindow`** | `CircleLassoWindow.cs` | Circle-to-search/select overlay. | Triggered by `StartCircleWhileTalking`. | WinUI 3 Window | **Active utility**. |
| **`RegionPickerWindow`** | `RegionPickerWindow.cs` | Screen region picker. | Screen coordinate selection. | `RegionMath` | **Active utility**. |
| **`ShortcutPickerWindow`** | `ShortcutPickerWindow.cs` | Global hotkey recorder dialog. | Captures key + modifiers. | `SettingsWindow` | **Active utility**. |
| **`OverlayManager`** | `OverlayManager.cs` (609L) | Manages `VoiceOverlayWindow`, `SkiaScreenOverlay`, `ClickIndicatorWindow`, `EdgeGlowWindow`. | Click-through visual feedback (click rings, edge glow, voice HUD). | `AppState`, `SkiaScreenOverlay` | **Active** visual feedback layer. |
