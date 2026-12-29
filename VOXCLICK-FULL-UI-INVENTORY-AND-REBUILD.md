# VoxClick — Complete UI/UX Inventory & Component-by-Component Rebuild Blueprint

> **Purpose:** Exhaustive map of **every single UI surface, micro-widget, state, sound, overlay, and settings page** inside VoxClick (`clients/windows-gui/src/` + `assets/` + `src/voxclick/`), paired with the exact external component pattern (**Cult UI Dynamic Island**, **Alcove**, **affectUI**, **BoardUI**, **Prompt Kit**) that replaces or upgrades it.

---

## 0. Source Websites & Component References

| Library / Product | Website URL | Exact Components Used in VoxClick |
| --- | --- | --- |
| **Cult UI** | https://www.cult-ui.com/docs/components/dynamic-island · https://www.cult-ui.com/docs/components/floating-panel | `DynamicIsland` (`compact` / `medium` / `long` / `tall` / `large` morphing), `FloatingPanel` |
| **Alcove** | https://tryalcove.com | Zero-clutter idle pill, spring physics, auto-contextual Music / Live Activity pill |
| **HeyClicky** | https://www.heyclicky.com | 4-tab Notch (`Home` · `Chat` · `Jobs` · `Settings`), corner glow, working sweep, in-notch controls |
| **affectUI** | https://www.affectui.com | `thinking-loader`, `shimmer-loader`, `tool-call-card`, `decision-inbox`, `progress-tracker`, `change-summary`, `smart-recommendation`, `number-ticker` |
| **BoardUI** | https://www.boardui.com | `sidebar`, `settings-modal`, `stat-cards`, `data-table`, `agent-thinking`, `agent-progress`, `task-list`, `questionnaire`, `auth-card` |
| **Prompt Kit** | https://www.prompt-kit.com | Rich prompt composer, `/` slash commands, prompt suggestions, reasoning disclosure |
| **Vercel AI Elements** | https://ai-sdk.dev/elements | Tool execution states, chain-of-thought, message scroller & citations |
| **SmoothUI / 21st.dev** | https://smoothui.dev · https://21st.dev | Reduced-motion spring presets, floating prompt bar |

---

## 1. The Notch (`VectorNotchWindow.cs` + `NotchDockWindow.cs` + `NotchSprings.cs` + `NotchWindowShape.cs`)

### Every Tiny Thing Inside the Notch Today
1. **Morph States**:
   - `FloatingSliver` (idle resting pill)
   - `CompactPill` (active voice / music / timer / blackout)
   - `PeekSurface` (auto-sliding notification / reply strip)
   - `OpenIsland` (expanded multi-page panel — currently stuck on 6 legacy pages!)
2. **Legacy 6 Pages Currently Rendered (`VectorNotchWindow.cs:2402-2410`)**:
   - `Page 0` (`DrawActionsPage`): Greeting, Mascot boop, Mode (`Drive`/`Guide`), `Ctrl+Space` hint, Quick Action buttons.
   - `Page 1` (`DrawNowPlayingPage` + `NowPlayingService.cs` + `LyricsService.cs` + `SkiaLyricsRenderer.cs`): Active media track, album art, Play/Pause/Next/Prev, audio visualizer bars, live synced lyrics.
   - `Page 2` (`DrawRecentPage` + `RunHistoryStore.cs`): Recent voice runs & quick replay.
   - `Page 3` (`DrawTasksPage` + `NotchTaskStore.cs` + `NotchReminderParser.cs`): Quick tasks & natural-language reminders.
   - `Page 4` (`DrawShelfAndControlsPage` + `ShelfStore.cs`): Drag-and-drop file shelf + quick toggles (Capture, Blackout, Mic, Opacity).
   - `Page 5` (`DrawAgentJobsPage`): Background `JobWorkspace` / `GoalStore` runs.
3. **Micro-Visuals & Audio**:
   - `MascotFace.cs` / `CuteNixiFace` (eye tracking, blink, expressions, outfits)
   - `NotchCornerGlow` + `DrawWorkingSweep` (edge bloom & sweep)
   - `AudioCueBank.cs` (`whoosh`, `tuck`, `page-turn`, `sparkle`, `ding`, `nope`)
   - `PRIVATE` badge (when `blackout` is active)
   - `Timer` countdown (`_timerEndTick`)

### How We Rebuild the Notch (Alcove + Cult UI Dynamic Island + HeyClicky)
- **Pill Physics**: Smooth `Cult UI Dynamic Island` (`compact` → `medium` → `long` → `tall` → `large`) + `Alcove` spring curves (`1 - exp(-k * dt)`), **zero extra clutter when idle**.
- **Auto-Contextual Compact Pill**:
  - **Voice active** → `affectUI Thinking Loader` + Shimmer Phase Pill (`Listening` → `Reading screen` → `Clicking` → `Done ✓`).
  - **Music playing (when idle)** → Mini album dot + scrolling track/lyric snippet (auto-hides when paused).
  - **Blackout ON** → Crisp emerald `PRIVATE` pill.
- **Auto-Peek Strip (`PeekSurface`)**:
  - **Approvals**: `affectUI Decision Inbox` (`Allow` / `Deny` / `Once` + countdown bar) — eliminates `ActionConfirmWindow` / `ConfirmWindow` popups.
  - **Short Replies**: Streamed 1–2 line answer + `Expand in Workspace` chip.
- **Consolidated 4-Tab `OpenIsland` (Replacing the Old 6 Pages)**:
  1. **`Home`**: Morning Briefing / Continuity card + **3 context-aware Starter Chips** (based on active foreground app) + mini Music/Timer bar (only when active) + Drop Shelf target.
  2. **`Chat`**: `Prompt-Kit` compact composer + mode pill (`Drive`/`Guide`/`Job`) + `/` commands + `affectUI Tool-Call Cards` + bottom resize grip.
  3. **`Jobs`**: `affectUI Progress Tracker` + `Number Ticker` (live `14s` timer, step count, 1-click **Open Output** / **Stop**).
  4. **`Settings`**: Full **In-Notch Settings** (`BoardUI Settings Modal` accordion style — Voice, Privacy/Blackout, Models/Keys, Notch & Mascot, Shortcuts) so opening Settings stays right inside the Notch!

---

## 2. Chat, Voice & Command Surfaces

| Current File | Tiny Features Inside | Problem Today | Rebuild With |
| --- | --- | --- | --- |
| `WorkspaceWindow.cs` | 3-pane layout (`Sidebar`, `Chat Stream`, `Right Viewer`), attachments, live job chip, `/` menu | Mixes old WinUI default controls with new cards | `BoardUI` (`Sidebar`, `AgentThinking`, `AgentLog`) + `affectUI` (`ProgressTracker`, `ToolCallCard`, `ChangeSummary`) + `Prompt-Kit` composer |
| `CommandBoxWindow.cs` | Standalone mini text box for typing commands | Redundant popup duplicating Notch `Chat` | **Retire popup** → route hotkey directly to Notch `Chat` tab |
| `VoiceOverlayWindow.cs` | Floating live STT partial transcript + mic level | Basic floating text box | `affectUI Thinking Loader` + `Shimmer` live partial-STT pill anchored cleanly near Notch/bottom |

---

## 3. Settings & Configuration (`SettingsWindow.cs` + Sub-Pages)

Every single tiny setting currently inside `SettingsWindow.cs`, `PersonalCommandsSettingsPage.cs`, `QualitySettingsPage.cs`, and `SettingsLivePreview.cs`:

1. **Voice & Persona**:
   - Voice Style preset (`Nixi`, `Operator`, `Calm`, `Witty`), TTS speed/rate, Voice Replies On/Off, STT engine (`Gemini Live`, `Whisper Local`, `Parakeet v3`), Language (`stt_language`), Mic device selector + live level bar.
   - `SettingsLivePreview` (interactive `MascotFace` preview + outfits: Shades, Headphones, Crown).
2. **Models & API Keys (`ProviderCatalog.cs`, `KeyProbe.cs`, `IntegrationRegistry.cs`)**:
   - Primary LLM provider & model, Fallback providers, Offline local model (`Ollama` / `llama-local`), API key inputs + live `Verify` probe.
3. **Privacy, Safety & Blackout**:
   - `Blackout Mode` toggle (blocks all network tools + forces local STT/LLM), `Workspace Root` confinement folder picker, `ActionPolicy` strictness, `Sent Audit` log viewer (`BuildSentAuditSection`), `Support Bundle` export (`BuildSupportBundleSection`).
4. **Memory, Diary & RAG**:
   - `Memory` viewer (`BuildMemorySection`), `Decay` trigger, `Lessons` list/clear, `Local Docs RAG` folder/file ingest.
5. **Notch & Appearance (`ThemeManager.cs`, `ThemePalette.cs`, `UiTokens.cs`)**:
   - Dark/Light/High-contrast theme, Notch opacity, Follow cursor display, Micro-SFX (`AudioCueBank`) toggle, Ambient auto-hide on fullscreen.
6. **Personal Commands & Shortcuts (`PersonalCommandsSettingsPage.cs`, `ShortcutPickerWindow.cs`)**:
   - Push-to-talk hotkey (`Ctrl+Space`), custom voice macros/phrases, `QualitySettingsPage` (vision resolution / fast-vs-accurate mode).

**Rebuild Plan**:
- **Primary**: Clean `BoardUI Settings Modal` + `affectUI SegmentedControl` & `Switch` inside the **Notch `Settings` tab** (5 collapsible sections + search filter).
- **Secondary**: `SettingsWindow.cs` restyled with exact `BoardUI` tokens (`BackgroundFull` → `Surface` → `SurfaceRaised`, 1px hairline borders, `16px` card radius) for power users who pop it out.

---

## 4. Onboarding & First-Run (`OnboardingWindow.cs` + `OnboardingManager.cs`)

### Tiny Features Inside Today
- Welcome screen, User name & "How should Nixi call you?", Persona/Gender/Voice Style picker, Mic permission & live test, Shortcut setup, Skip/Next flow.

### Rebuild With
- **`BoardUI AuthCard` + `Questionnaire`** style:
  - 4-step clean dark card wizard with animated progress dots, interactive `MascotFace` reacting live as you type your name & pick voice style, live mic waveform check, and a 1-click **"Try saying: Open Settings"** interactive finale.

---

## 5. Approvals, Results, History & Today Popups

| Current File | Tiny Features Inside | Rebuild Strategy |
| --- | --- | --- |
| `ActionConfirmWindow.cs` & `ConfirmWindow.cs` | Action summary, risk level, countdown timer, Allow / Deny / Always buttons | **`affectUI Decision Inbox`** inside Notch `PeekSurface` (modal fallback only if Notch disabled) |
| `ResultCardWindow.cs` | Answer text, artifact file links, Next-action buttons | **Suppressed when Workspace open**; renders inside Notch `Peek` or Workspace `affectUI ChangeSummaryCard` |
| `RunHistoryWindow.cs` + `RunHistoryStore.cs` | Past voice commands, timestamps, status, replay | **`BoardUI DataTable`** inside Workspace Sidebar / Notch `Jobs` history drawer |
| `TodayWindow.cs` | Morning briefing, diary excerpt, due reminders, weather/news | **`BoardUI StatCards`** inside Notch `Home` Morning Deck |
| `AppCatalogWindow.cs` | Installed integrations/plugins/apps list | Clean **`BoardUI` grid cards** with status pills inside Settings → Integrations |

---

## 6. Document, Spreadsheet & 3D Lesson Viewers

| Current File | Tiny Features Inside | Rebuild With |
| --- | --- | --- |
| `DocumentViewerPanel.cs` & `DocumentViewerWindow.cs` | Multi-sheet Excel/CSV grid, Markdown/DOCX formatted reader, PDF page text + WebView2 visual toggle | `BoardUI` hairline sheet tabs + `DataTable` styling for CSV/Excel rows + clean reader typography |
| `LessonStagePanel.cs` & `LessonStageWindow.cs` & `lesson.html` | Interactive Three.js 3D stage, orbit/zoom, beat playback controls (`Back`/`Pause`/`Restart`/`Slower`/`Faster`), `CODE` sync panel | `BoardUI` pill control bar + live `PhasePill` beat indicator + clean split `3D Stage` / `Code` tabs |

---

## 7. Transparent Screen Overlays (Keep Native Win2D/Skia, Sync Tokens)

- `SkiaScreenOverlay.cs` + `OverlayManager.cs` (`pen`, `marker`, `ring`, `box`, `arrow`, `label`, `StaleScreenWatch`)
- `EdgeGlowWindow.cs` (screen-edge reactive glow)
- `ClickIndicatorWindow.cs` (click ripple)
- `CircleLassoWindow.cs` + `RegionPickerWindow.cs` + `AreaSnipOverlay.cs` (region selection)
- `ActiveWindow.cs` (target window highlight)
- **Upgrade**: Sync all overlay colors directly to `ThemePalette` / `BoardUI` semantic tokens (`Accent`, `Success`, `Danger`) and ensure `WDA_EXCLUDEFROMCAPTURE` + `WS_EX_NOACTIVATE` on every surface.

---

## 8. Recommended Rebuild Order (Clean, Zero-Breakage Phases)

1. **Phase 1 — Notch Consolidation (`VectorNotchWindow.cs`)**: Replace the 6 legacy pages with the clean **4-tab Notch (`Home`, `Chat`, `Jobs`, `Settings`)** + contextual Music/Blackout compact pill + `affectUI` Thinking Loader & Decision Inbox.
2. **Phase 2 — In-Notch Full Settings + `SettingsWindow.cs` Restyle**: Move all 7 settings groups into clean `BoardUI` accordions inside Notch `Settings` (with pop-out option).
3. **Phase 3 — Workspace & Popup Elimination (`WorkspaceWindow.cs`)**: Absorb `CommandBox`, `RunHistory`, `Today`, and `ResultCard` into Workspace + Notch, styled with `BoardUI` (`Sidebar`, `DataTable`, `AgentThinking`) + `affectUI` (`ProgressTracker`, `ToolCallCard`, `ChangeSummary`).
4. **Phase 4 — Onboarding & Voice Overlay (`OnboardingWindow.cs`, `VoiceOverlayWindow.cs`)**: Rebuild Onboarding as a `BoardUI Questionnaire` wizard with live `MascotFace` & mic waveform, and upgrade `VoiceOverlayWindow` to a sleek `affectUI` shimmer pill.
