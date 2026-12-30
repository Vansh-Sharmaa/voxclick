# VoxClick — Complete UI/UX & Architecture Audit

> **Scope**: Phase 1 read-only research and audit of `Vansh-Sharmaa/voxclick` (`clients/web`, `clients/windows-gui`, `src/voxclick`). No source code was modified.

## 1. Executive Summary

VoxClick has a strong underlying engine: a WinUI 3 / .NET Windows host (`clients/windows-gui`), a Python AI brain (`src/voxclick`), a Rust core/gate (`clients/core`, `clients/brain`), and a React 19 + Tailwind CSS v4 + `motion` v15 web UI (`clients/web`) hosted inside WebView2.

However, from a **user experience** perspective, the product currently feels **fragmented across three generations of UI** that coexist simultaneously:
1. **The WebView2 Notch (`NotchWebWindow.cs` → `NotchApp.tsx`)**: A top-center Dynamic Island pill/panel that serves as the primary ambient entry point.
2. **The WebView2 Studio (`StudioWindow.cs` → `App.tsx`)**: A 1240×800 full desktop app with 12 routes (`chat`, `inbox`, `runs`, `artifacts`, `skills`, `schedules`, `memory`, `permissions`, `models`, `integrations`, `settings`, `onboarding`) and a 3-pane Viewer.
3. **Legacy/Fallback Native WinUI 3 & Skia Windows**: `SettingsWindow.cs` (6,164 lines), `WorkspaceWindow.cs` (1,339 lines), `CommandBoxWindow.cs` (2,237 lines), `NotchDockWindow.cs` (1,330 lines), `VectorNotchWindow.cs` (4,708 lines), `VoiceOverlayWindow.cs` (1,437 lines), `ConfirmWindow.cs`, `OnboardingWindow.cs`, `TodayWindow.cs`, `RunHistoryWindow.cs`, and `ResultCardWindow.cs`.

Even when the web bundle (`clients/web/dist`) is present, **clicking "All settings" in the Notch or Studio opens the native WinUI `SettingsWindow.cs`** instead of the React `settings` route, and **approvals in `NotchWebWindow.cs` are currently disconnected** (echoing `approval_resolved` locally without calling `_state.AnswerConfirm(...)`).

---

## 2. UI/UX Evaluation

### 2.1 Typography
- **Web (`clients/web/src/index.css`)**: Uses `"Inter", "Segoe UI Variable Text", system-ui, -apple-system, sans-serif`. Clean hierarchy in `App.tsx` (`text-sm font-semibold`, `text-xs`, `text-[11px]`), while `NotchApp.tsx` leans heavily on micro-sizes (`text-[10px]`, `text-[11px]`, `text-[9px]` for `PRIVATE` badge).
- **Native WinUI (`UiTokens.cs` / `UiKit.cs`)**: Uses `Segoe UI Variable Text`, `Segoe UI Variable Display`, and `Cascadia Mono` with a well-defined scale (`Display 28/34`, `Title 20/28`, `Section 15/22`, `Body 14/20`, `Meta 12/18`, `Keycap 11/16`).
- **Issues**:
  - `NotchApp.tsx` overuses `10px`–`11px` text for primary interactive labels and body copy, reducing scannability on high-DPI Windows displays.
  - Font family mismatch between WebView2 (`Inter` fallback) and native WinUI (`Segoe UI Variable`) makes switching between Notch/Studio and `SettingsWindow` jarring.

### 2.2 Spacing, Alignment & Layout
- **Studio (`App.tsx`)**: Clean 3-column shell (collapsible sidebar + main view + optional `ViewerPane` right drawer). `[data-density="compact"]` scales `[data-screen]` to `0.92em`.
- **Notch (`NotchApp.tsx`)**: Uses fixed `max-h-[132px]` / `max-h-[145px]` / `max-h-[170px]` scroll containers inside `DynamicIsland`, which creates nested scrollbars inside a small floating capsule.
- **Host Window Sizing Mismatch**: `NotchWebWindow.cs` hardcodes discrete window sizes (`340×58`, `450×220`, `450×260`, `580×420/480`, `820×560`), whereas `NotchApp.tsx` animates `DynamicIsland` to `200`, `170`, `330`, `310`, `420`, `440`, `540`, or user-dragged `520..780` widths. Because `NotchWebWindow` ignores the user's dragged `expandedWidth`, resizing in expanded mode is clipped or surrounded by invisible hit-testable window padding.

### 2.3 Colors & Visual Hierarchy
- **Dual Palette Problem**:
  - `index.css` defines `--bg-full: #09090b`, `--bg-primary: #111114`, `--bg-secondary: #18181c`, `--accent: #3b82f6` (blue), plus `--aui-*` tokens and `[data-theme="light"]` / `[data-contrast="high"]` support.
  - `NotchApp.tsx` hardcodes Tailwind dark classes (`bg-[#09090b]/95`, `bg-zinc-900/85`, `text-zinc-100`, `border-white/10`, `bg-blue-600`) and ignores `data-theme="light"` and `data-accent`.
  - Native `ThemePalette.cs` is strictly monochrome (`#000000` canvas, `#FAFAFA` accent in Dark; `#FFFFFF` canvas, `#09090B` accent in Light).
- **Result**: Studio is dark-zinc + blue accent (with light mode); Notch is hardcoded dark-zinc + blue accent; Native Settings is pure-black/white monochrome.

### 2.4 Component Consistency
- Icons are mixed across three icon sets: `@remixicon/react` (used in `App.tsx`, `NotchApp.tsx`, `Screens.tsx`, `Viewer.tsx`), `lucide-react` (in `package.json`), and custom `AppIcons.cs` / Segoe Fluent Icons in WinUI.
- `NotchApp.tsx` uses `GooeyInput` (pill input) and `DirectionAwareTabs`, while `App.tsx` uses a standard `<textarea>` composer and `CommandMenu`.
- `NotchApp.tsx` and `App.tsx` duplicate message lists, tool cards, approval cards, and job lists with slightly different props and state shapes.

### 2.5 Navigation & Information Architecture
- **Split Brain**: Users encounter the Notch at top-center, Studio as a separate 1240×800 window, and `SettingsWindow` as a third 860×620 native window.
- **Settings Duplication**: `App.tsx` already has a `settings` route (plus `permissions`, `models`, `integrations`, `skills`, `schedules`, `memory`), yet `NotchApp.tsx` has an `"All settings"` button wired to `open_native_settings` (`SettingsWindow.cs`), and `App.tsx` also exposes `open_native_settings`.
- **No Unified Command Palette in Notch**: `CommandMenu` (`Ctrl+K`) exists only in `App.tsx`, not in `NotchApp.tsx` where users spend most of their time.

### 2.6 States: Loading, Empty, Error, Hover, Focus
- **Loading**: `ThinkingLoader` in `affectui` and `Loading` spinner in `Screens.tsx` work well, but `NotchApp` Home tab shows static `"Click Refresh to load today's briefing."` on first open before `fetch_briefing` returns, with no skeleton state.
- **Empty**: `Jobs` tab has a clean empty card; `ViewerPane` has a centered empty state.
- **Error**: `NotchApp.tsx` shows an error banner in the header pill for 5 seconds (`nowTick - lastErrorAt < 5000`) and appends a chat message, which is easy to miss if the pill is collapsed.
- **Hover & Focus**: `index.css` sets a global `:focus-visible` outline (`2px solid var(--accent)`). However, `NotchWebWindow.cs` sets `WsExNoActivate` (`0x08000000`) on the Win32 window and never clears it when `open === true`, which interferes with native window activation and keyboard focus when clicking into `GooeyInput`.

### 2.7 Keyboard Interactions & Accessibility
- **Global Hotkeys**: Managed in `SystemTrayManager.cs` (`RegisterHotKey` for Talk, Open, Stop).
- **Notch**: Header pill has `role="button"` and `tabIndex={0}` with `Enter`/`Space` handling, and buttons have `aria-label`. Missing: `Escape` key to collapse an open Notch, `Ctrl+K` quick switcher, and focus trapping/restoration when expanding.
- **Reduced Motion**: `index.css` honors `@media (prefers-reduced-motion: reduce)` and `[data-reduced-motion="true"]` for CSS transitions, **but** `DynamicIsland`, `DirectionAwareTabs`, `SidePanel`, and `GooeyInput` use `motion/react` spring animations without wrapping the tree in `<MotionConfig reducedMotion="user">` (or toggling based on `uiPrefs.reducedMotion`).

---

## 3. Competitor Research (Public Patterns)

| Product | Primary Entry Pattern | Key UX Strengths | Takeaways for VoxClick |
| :--- | :--- | :--- | :--- |
| **Raycast AI** (macOS / Windows Beta) | Global hotkey → centered command bar (`Alt+Space` / `⌘+Space`) | Instant keyboard-first fuzzy search; seamless transition from launcher → AI Chat → inline actions without spawning new windows; consistent `Escape` back-navigation. | Make the Notch/Command surface keyboard-first (`Escape` to step back/collapse, `Ctrl+K` or `/` for actions) and keep AI chat + quick tools in one continuous surface. |
| **Alcove** (macOS) | Top-center Dynamic Island | Native-feeling spring physics; glanceable Live Activities; gesture/hover-friendly without clutter; strict restraint on what lives in the collapsed pill vs expanded card. | Keep the resting Notch pill ultra-calm and glanceable; reserve dense controls for the expanded state or docked drawer. |
| **NotchNook** (macOS) | Top-center Notch with expandable tray | Combines media, file drop shelf ("Tray"), and quick utilities in one top-edge surface; works on notchless displays via a subtle handle. | VoxClick's `Home` tab already has a Drop Shelf + Media + Briefing; polish its drag-and-drop visual feedback and file-tray persistence. |

---

## 4. Top UI/UX Problems Summary

1. **Fragmented Multi-Window Experience**: Notch (`NotchWebWindow`), Studio (`StudioWindow`), and Native Settings (`SettingsWindow`) feel like three separate apps with different themes, fonts, and navigation models.
2. **Broken/Incomplete Bridge Wiring in Notch**: `NotchWebWindow.cs` does not forward `approval_respond` to `_state.AnswerConfirm(...)` and does not handle `decision_reply` at all.
3. **Win32 Focus & Activation Conflict (`WsExNoActivate`)**: `NotchWebWindow` keeps `WsExNoActivate` set even when expanded for text input, harming typing reliability and focus management.
4. **Hardcoded Window Dimensions vs Dynamic Content**: `NotchWebWindow.ResizeAndCenter` uses 5 fixed sizes that don't match `DynamicIsland` widths or the user's dragged `expandedWidth`.
5. **Theme & Token Drift**: `NotchApp.tsx` is hardcoded dark-only, `App.tsx` supports dark/light/high-contrast/accents, and `SettingsWindow.cs` is monochrome WinUI.
6. **Motion Accessibility Gap**: `motion/react` spring animations bypass `[data-reduced-motion="true"]` because `<MotionConfig reducedMotion=...>` is not configured.
