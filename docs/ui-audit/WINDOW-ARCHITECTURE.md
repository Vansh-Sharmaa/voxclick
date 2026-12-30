# VoxClick — Window Architecture Investigation

## 1. Current Window Landscape

VoxClick's Windows desktop client (`clients/windows-gui`) currently defines **20 `Window` subclasses** plus Win32/Skia layered windows (`VectorNotchWindow`, `ClickIndicatorWindow`, `EdgeGlowWindow`).

### How Startup Chooses Windows (`Program.cs`)
1. `SystemTrayManager` initializes the tray icon and global hotkeys (`Talk`, `Open`, `Stop`).
2. `OverlayManager` initializes `SkiaScreenOverlay` and `VoiceOverlayWindow` support.
3. **Notch**: If `StudioWindow.HasWebBundle()` is true (`clients/web/dist/index.html` exists), `Program.cs` calls `NotchWebWindow.EnsureShown(appState)`. Otherwise it falls back to `new NotchDockWindow(appState)` (which drives `VectorNotchWindow`).
4. **Onboarding**: `OnboardingManager.ShowIfNeeded()` opens native `OnboardingWindow` if not yet onboarded.
5. **Main Window**: If `!StudioWindow.HasWebBundle()` and not `--background`, `Program.cs` opens `CommandBoxWindow`. When the web bundle *is* present, **no main window opens at startup**—`NotchWebWindow` is already the intended unified entry point.

---

## 2. Relationship Between the Major Surfaces

```
┌─────────────────────────────────────────────────────────────────────────┐
│                        SystemTrayManager (Hotkeys)                      │
└───────────────┬─────────────────────────────────────────┬───────────────┘
                │                                         │
                ▼                                         ▼
┌───────────────────────────────┐         ┌───────────────────────────────┐
│   NotchWebWindow (WebView2)   │         │    OverlayManager (Native)    │
│   ?view=notch -> NotchApp.tsx │         │  - VoiceOverlayWindow (HUD)   │
│   Top-center Dynamic Island   │         │  - SkiaScreenOverlay (inks)   │
│   340x58 .. 820x560           │         │  - ClickIndicator / EdgeGlow  │
└───────┬───────────────┬───────┘         │  - AreaSnip / CircleLasso     │
        │               │                 └───────────────────────────────┘
        │ open_studio / │ open_native_settings
        │ open_artifact │
        ▼               ▼
┌───────────────────┐  ┌──────────────────────────────────────────────────┐
│ StudioWindow      │  │ SettingsWindow (Native WinUI 3, 860x620)         │
│ (WebView2)        │  │ 6,164 lines: Connection, Models, Voice, Shortcuts│
│ App.tsx (1240x800)│  │ PersonalCommands, Quality, Privacy, Updates      │
│ 12 Routes + Viewer│  └──────────────────────────────────────────────────┘
└───────────────────┘
```

### Why These Are Separate Today
1. **Historical Evolution (3 Eras)**:
   - **Era 1 (Native WinUI 3)**: `CommandBoxWindow`, `SettingsWindow`, `OnboardingWindow`, `TodayWindow`, `RunHistoryWindow`, `ConfirmWindow` were built first using `UiKit.cs` and `ThemePalette.cs`.
   - **Era 2 (Native Split + Skia Notch)**: `WorkspaceWindow`, `NotchDockWindow`, and `VectorNotchWindow` added a 3-pane workspace and a hardware-accelerated Dynamic Island with `MascotFace` and `NotchSprings`.
   - **Era 3 (WebView2 React)**: `StudioWindow` (`App.tsx`) and `NotchWebWindow` (`NotchApp.tsx`) were introduced to get modern React + Tailwind v4 + `motion` UI without rebuilding every WinUI control.
2. **Why `SettingsWindow.cs` Survived**: `SettingsWindow` contains deep native integrations (Windows `CredentialManager`, `ShortcutPickerWindow` key capture, `AudioEndpointControl` mic/speaker selection, `StartupRegistration`, `SettingsLivePreview`, `QualitySettingsPage`, `PersonalCommandsSettingsPage`) that were never fully migrated to `StudioWindow`'s `settings` route.
3. **Why `OverlayManager` & Screen Utilities Must Stay Native**:
   - `AreaSnipOverlay`, `CircleLassoWindow`, `RegionPickerWindow`, `ClickIndicatorWindow`, `EdgeGlowWindow`, and `SkiaScreenOverlay` require OS-level click-through (`WS_EX_TRANSPARENT`), multi-monitor virtual screen coordinates, and `WDA_EXCLUDEFROMCAPTURE`. WebView2 cannot render transparent click-through overlays across the entire desktop.

---

## 3. Critical Architectural Friction Points

1. **Duplicate State & Desynchronized React Instances**:
   - `NotchWebWindow` and `StudioWindow` each run their own WebView2 process/context (`NotchApp.tsx` vs `App.tsx`) with separate React state (`messages`, `tools`, `approvals`, `liveJob`).
   - `AppState.cs` manually fans out events to *both* `NotchWebWindow.Instance?.DispatchRawJson(...)` and `StudioWindow.Instance?.DispatchRawJson(...)`, plus `VectorNotchWindow` and `WorkspaceWindow`.
2. **Window Activation & Input Bug in `NotchWebWindow.cs`**:
   - `NotchWebWindow` sets `WsExNoActivate` permanently in `ConfigureNotchWindow()`. While good for a non-intrusive resting pill, it prevents normal window activation when the user clicks into `GooeyInput` to type.
3. **Discrete Host Resizing**:
   - `NotchWebWindow.ResizeAndCenter` snaps to 5 hardcoded sizes (`340×58`, `450×220`, `450×260`, `580×420/480`, `820×560`), fighting against `NotchApp.tsx`'s fluid `DynamicIsland` springs and drag-to-resize width (`520..780`).
4. **Redundant Voice HUD**:
   - During voice turns, `VoiceOverlayWindow` (native top-center capsule) AND `NotchWebWindow` (top-center capsule) compete for the exact same top-center screen real estate! (`VoiceOverlayWindow` suppresses `NotchDockWindow` and `VectorNotchWindow`, **not** `NotchWebWindow`.)

---

## 4. Proposed Unified Interface Architecture

**Core Principle**: Keep native Win32/Skia for **OS-level screen overlays** (`AreaSnipOverlay`, `ClickIndicatorWindow`, `EdgeGlowWindow`, `SkiaScreenOverlay`), and unify all **interactive UI** around the **Notch-first WebView2 shell** (`NotchWebWindow` + `StudioWindow` sharing one design system and one state model).

### Target Architecture
1. **Tier 1 — Primary Entry: The Unified Notch (`NotchWebWindow`)**
   - Always-present top-center capsule (resting, listening, tool/job progress, media, peek cards, inline approvals).
   - **Dynamic Activation**: Keep `WsExNoActivate` when `open == false`, and clear `WsExNoActivate` + activate when `open == true` (restoring it on collapse).
   - **Exact Geometry Sync**: `NotchApp.tsx` measures its rendered `DynamicIsland` container (via `ResizeObserver`) and sends `{ width, height }` to `NotchWebWindow`, eliminating clipping and dead transparent hit-targets.
   - **Absorbs `VoiceOverlayWindow` Visuals**: When `NotchWebWindow` is active, voice waveform/listening/answer peeks render *inside* the Notch rather than spawning a competing top-center `VoiceOverlayWindow`.
2. **Tier 2 — Expanded Workspace & Configuration (`StudioWindow` as Docked/Popout Companion)**
   - Triggered seamlessly from Notch ("Expand to Workspace", opening a complex artifact/3D lesson, or "All Settings").
   - Shares the **exact same React component library, theme tokens, and chat/job state** (synced via `AppState` / WebView2 message bus or SharedWorker/localStorage+host events).
   - **Retires `SettingsWindow.cs` gradually**: Migrate remaining native-only settings (audio device picker, hotkey recorder, credential status) into `StudioWindow`'s `settings`/`models`/`permissions` routes via `StudioWindow` bridge actions, keeping `SettingsWindow.cs` only as a hidden/fallback escape hatch until parity is 100%.
3. **Tier 3 — Native OS Overlays (Retained)**
   - `AreaSnipOverlay`, `CircleLassoWindow`, `RegionPickerWindow`, `ClickIndicatorWindow`, `EdgeGlowWindow`, `SkiaScreenOverlay`, and `SystemTrayManager` remain native C#/Win32.
   - Legacy fallbacks (`NotchDockWindow`, `CommandBoxWindow`, `WorkspaceWindow`, `ResultCardWindow`, `TodayWindow`, `RunHistoryWindow`) remain untouched for `--no-web` / missing-bundle resilience, but are never shown when the web bundle is active.
