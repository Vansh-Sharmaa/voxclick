# VoxClick — Unified Design System Plan

## 1. Current Fragmentation

VoxClick currently has **three** disconnected visual languages:
1. **Studio (`App.tsx` + `index.css`)**: Tokenized via CSS variables (`--bg-full`, `--bg-primary`, `--bg-secondary`, `--bg-hover`, `--border-subtle`, `--border-strong`, `--text-primary`, `--text-secondary`, `--text-muted`, `--accent`) + `--aui-*` tokens. Supports `dark`, `light`, `high-contrast`, `compact` density, and accent color selection (`[data-accent]`).
2. **Notch (`NotchApp.tsx`)**: Hardcoded dark palette (`bg-[#09090b]/95`, `bg-zinc-900/85`, `border-white/10`, `text-zinc-100`, `bg-blue-600`). Ignores `data-theme="light"`, `data-contrast="high"`, and `data-accent`.
3. **Native WinUI (`ThemePalette.cs` + `UiTokens.cs`)**: Strictly monochrome (`#000000` / `#FFFFFF` canvas, `#FAFAFA` / `#09090B` accent) using `Segoe UI Variable`.

---

## 2. Target Unified Token Architecture

All web surfaces (Notch and Studio) should consume **one shared semantic token layer** in `clients/web/src/index.css`, with WinUI `ThemePalette` aligned to the same surface hierarchy.

### 2.1 Color & Surface Tokens
- **Canvas / Base**: `--bg-full` (Studio window) / `--notch-bg` (translucent frosted dark `#09090b/92` or light `#ffffff/92` with `backdrop-blur-xl`).
- **Elevated Surfaces**: `--bg-primary` (cards), `--bg-secondary` (nested panels, inputs), `--bg-hover` (interactive hover).
- **Borders**: `--border-subtle` (1px hairline), `--border-strong` (focused/active/elevated borders).
- **Text**: `--text-primary`, `--text-secondary`, `--text-muted`.
- **Semantic Status**:
  - Info / Active: `--accent` (default `#3b82f6`, user-configurable)
  - Success / Done: Emerald (`#10b981`)
  - Warning / Needs You: Amber (`#f59e0b`)
  - Danger / Error / Stop: Rose (`#f43f5e`)
- **affectUI Bridge**: Keep `--aui-bg`, `--aui-surface`, `--aui-fg`, `--aui-muted`, `--aui-border`, `--aui-accent` mapped directly to the semantic tokens above.

### 2.2 Typography Scale (Desktop-Legible)
Unify around `Segoe UI Variable Text` / `Inter` / `system-ui` and `Cascadia Mono` / `ui-monospace`:
- **Notch Minimum Readable Size**: Raise micro-labels from `9px–10px` to `11px` (`text-[11px]`) for metadata/badges and `12px–13px` (`text-xs` / `text-[13px]`) for body copy and interactive controls.
- **Studio Scale**: `Title 18–20px`, `Section 14px`, `Body 13px`, `Meta 11–12px`.

### 2.3 Radius, Spacing & Elevation
- **Notch Capsule**: `999px` (collapsed pill) → `22px–26px` (expanded island), inner cards `12px` (`rounded-xl`), buttons/chips `999px` (`rounded-full`) or `10px` (`rounded-lg`).
- **Studio**: Cards `16px` (`rounded-2xl`), inputs/buttons `10px–12px`, consistent `4px` spacing grid (`p-3`, `p-4`, `gap-2`, `gap-3`).

### 2.4 Focus, Contrast & Motion Rules
- **Focus**: Preserve global `:focus-visible` (`2px solid var(--accent)`, `outline-offset: 2px`) across all buttons, tabs, and inputs.
- **High Contrast**: `[data-contrast="high"]` must apply to both Notch and Studio.
- **Reduced Motion**: Sync `uiPrefs.reducedMotion` across both WebView2 windows via `localStorage` / host state and pass to `<MotionConfig reducedMotion=...>`.

### 2.5 Iconography Standard
Standardize on **`@remixicon/react`** (already used across `App.tsx`, `NotchApp.tsx`, `Screens.tsx`, `Viewer.tsx`) or migrate cleanly if adopting `lucide-react`—**never mix two icon libraries in the same surface**. Currently `@remixicon/react` is the dominant library in VoxClick's web codebase, while `lucide-react` is installed in `package.json` but unused in `App.tsx`/`NotchApp.tsx`.
