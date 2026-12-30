# VoxClick — Animation & Motion Inventory

## 1. Web Animations (`clients/web/src/`)

The web client uses **`motion` (`v15.0.3`, `motion/react`)** + **`react-use-measure` (`v2.1.7`)** + CSS animations (`index.css`).

| Component / File | Mechanism | Parameters / Physics | Purpose | Issues / Gaps |
| :--- | :--- | :--- | :--- | :--- |
| **`DynamicIsland`** (`components/ui/dynamic-island.tsx`) | `motion.div` animating `width` & `borderRadius` | `type: "spring"`, `stiffness: 380`, `damping: 34`, `mass: 0.8` | Morphs Notch capsule across 8 sizes (`default`, `compact`, `compactLong`, `medium`, `long`, `tall`, `large`, `workspace`). | Height is not animated smoothly by `DynamicIsland` itself (depends on children); `MotionConfig reducedMotion` is not set globally. |
| **`DirectionAwareTabs`** (`components/ui/direction-aware-tabs.tsx`) | `motion.span` `layoutId="notch-tab-bubble"` + `AnimatePresence` `mode="popLayout"` + `useMeasure` | Tab pill: `spring`, `bounce: 0.19`, `duration: 0.38`. Content slide: `x: ±160`, `scale: 0.985`, `duration: 0.35`, `bounce: 0.18`. | Directional horizontal tab transitions (`Home` ↔ `Chat` ↔ `Jobs` ↔ `Settings`) with auto-height container. | `isAnimating` lock can swallow rapid clicks if exit animation is interrupted; `x: ±160` can clip if container is narrow. |
| **`SidePanel`** (`components/ui/side-panel.tsx`) | `MotionConfig` tween + `useMeasure` spring height + `AnimatePresence` | Height: `spring`, `bounce: 0.04`, `duration: 0.5`; inner `y: -4 → 0`, `duration: 0.2`. | Collapsible media/quick-controls tray inside Notch Home tab. | Nested `useMeasure` inside `DirectionAwareTabs`'s `useMeasure` can cause two-frame height lag. |
| **`GooeyInput`** (`components/ui/gooey-input.tsx`) | `motion.div layout` + `AnimatePresence mode="wait"` | `spring`, `stiffness: 460`, `damping: 30`. | Expands pill button into full text input with animated send button. | Requires extra click to expand before typing when Notch opens; in a Notch Chat tab, an always-ready input is faster. |
| **Voice Waveform** (`NotchApp.tsx` lines 1511-1521) | CSS `animate-pulse` + `transition-[height] duration-150 ease-out` | 5 bars, `animationDelay: idx * 90ms`, height driven by `micLevel`. | Live listening indicator in collapsed Notch pill. | Only updates on `listening` events; no smooth decay interpolation when audio pauses. |
| **Auto-collapse Timer** (`NotchApp.tsx` lines 605-614) | `window.setTimeout(..., 1800)` | 1.8s after `machine === "done"` (when `!expanded && !hasApprovals`). | Tucks Notch away after task completion. | No visual countdown/progress indicator before collapsing. |
| **Reduced Motion** (`index.css` lines 91-108) | `@media (prefers-reduced-motion: reduce)` & `[data-reduced-motion="true"]` | Forces `0.001ms` CSS animation/transition duration. | Accessibility. | **Gap**: Does NOT disable JS-driven `motion/react` springs! Must wrap app root in `<MotionConfig reducedMotion={uiPrefs.reducedMotion ? "always" : "user"}>`. |

---

## 2. Native Windows Animations (`clients/windows-gui/src/`)

| System / File | Mechanism | Parameters / Physics | Purpose | Status |
| :--- | :--- | :--- | :--- | :--- |
| **`NotchSprings.cs`** (`SpringValue2`, `SpringRect`) | Semi-implicit Euler damped spring (120Hz substep, 50ms clamp) | `stiffness: 290`, `damping: 26.5` (`NotchSpringPresets.Open`, `Tab`). | Drives `VectorNotchWindow` width, height, corner radius, and tab thumb. | Active only for legacy/fallback `VectorNotchWindow`. |
| **`SpringMotion.cs`** (`SwiftSpring`, `SpringCurve`) | Closed-form damped harmonic oscillator | Response (s) + DampingFraction. | Frame-rate independent spring evaluation. | Used by `HudMotion.cs`. |
| **`HudMotion.cs`** | `EaseOutCubic`, `EaseInOutCubic`, `EaseOutBack`, `SpringProgress` | `PillEnterMs: 360`, `PillExitMs: 240`, `PillResizeMs: 300`, `ClickTotalMs: 340`. | Click indicator ripples (`ClickIndicatorWindow`) and `VoiceOverlayWindow` pill morphs. | Active for native overlays. |
| **`UiTokens.cs`** | Tokenized durations | `MotionFastMs: 120`, `MotionBaseMs: 180`, `MotionEmphasizedMs: 240`, `MotionExitMs: 140`. | Consistent WinUI transitions. | Active in `UiKit` windows. |

---

## 3. Motion Recommendations
1. **Wrap React root (`main.tsx` / `App.tsx` / `NotchApp.tsx`) in `<MotionConfig reducedMotion=...>`** so `motion/react` springs honor both OS and user reduced-motion preferences.
2. **Synchronize WebView2 window resize with `DynamicIsland` spring**: Grow the host window *before* or *with* the expand spring, and delay shrink only on collapse (already partially done at 280ms in `NotchWebWindow.cs`, but should match exact measured bounds).
3. **Eliminate nested `useMeasure` jitter**: Let `NotchApp` measure its outer `DynamicIsland` once with `ResizeObserver` instead of nesting `SidePanel` `useMeasure` inside `DirectionAwareTabs` `useMeasure`.
